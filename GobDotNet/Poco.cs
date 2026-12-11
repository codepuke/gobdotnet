using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace GobDotNet;

/// <summary>
/// Reads and writes the properties of plain C# classes by Go field name: the encoder
/// reads a <c>[GobStruct]</c> instance's fields through it, and the decoder fills a
/// class registered with <see cref="GobDecoder.Register{T}"/>, converting each decoded
/// value to its property's type. This is the reflection path; it is not NativeAOT-safe.
/// </summary>
internal static class Poco
{
    private const string ReflectionJustification =
        "Reflection fallback path for plain C# classes. AOT users decode to GobObject " +
        "and get schemas from the source generator.";

    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> s_properties = new();

    /// <summary>
    /// A class's wire properties by Go field name, honouring <c>[GobField(Name)]</c>
    /// and <c>[GobField(Ignore)]</c>.
    /// </summary>
    internal static Dictionary<string, PropertyInfo> PropertiesByGoName(Type type) =>
        s_properties.GetOrAdd(type, static t =>
        {
            var byName = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            foreach (var (name, prop) in GobFieldTypeHelper.GobProperties(t))
                byName.TryAdd(name, prop);
            return byName;
        });

    /// <summary>Reads an instance's field by Go name; a name with no property reads as null.</summary>
    internal static Func<string, object?> FieldGetter(object instance)
    {
        var props = PropertiesByGoName(instance.GetType());
        return name => props.TryGetValue(name, out var p) ? p.GetValue(instance) : null;
    }

    /// <summary>
    /// Creates an instance of <paramref name="type"/> and sets each property from the
    /// decoded field of the same Go name. A field the class has no property for is
    /// skipped, as Go skips fields its struct lacks, and so is a nil value. A value
    /// that cannot become its property's type is a <see cref="GobDecodeException"/>
    /// naming the property and both types.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = ReflectionJustification)]
    internal static object Populate(Type type, IEnumerable<KeyValuePair<string, object?>> fields)
    {
        object instance;
        try
        {
            instance = Activator.CreateInstance(type)
                ?? throw new GobDecodeException($"Cannot create an instance of {Describe(type)}.");
        }
        catch (MissingMethodException ex)
        {
            throw new GobDecodeException($"Cannot create an instance of {Describe(type)}: it has no public parameterless constructor.", ex);
        }

        var props = PropertiesByGoName(type);
        foreach (var (name, value) in fields)
        {
            if (value is null || !props.TryGetValue(name, out var prop) || !prop.CanWrite) continue;
            if (!TryConvert(value, prop.PropertyType, out var converted, out string? why))
                throw new GobDecodeException(
                    $"Cannot set {Describe(type)}.{prop.Name}, of type {Describe(prop.PropertyType)}, " +
                    $"from the gob field \"{name}\", which decoded as {Describe(value.GetType())}" +
                    (why is null ? "." : $": {why}."));
            prop.SetValue(instance, converted);
        }
        return instance;
    }

    /// <summary>
    /// Converts a decoded value to <paramref name="target"/>: integers to any integer
    /// type they fit, <c>double</c> to <c>float</c>, Go's <c>time.Duration</c>
    /// nanoseconds to <see cref="TimeSpan"/>, slices to arrays and lists, maps to
    /// dictionaries, and a <see cref="GobObject"/> to a class, element by element.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2062", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = ReflectionJustification)]
    private static bool TryConvert(object? value, Type target, out object? result, out string? why)
    {
        result = null;
        why = null;
        if (value is null)
            return !target.IsValueType || Nullable.GetUnderlyingType(target) != null;
        if (target.IsInstanceOfType(value))
        {
            result = value;
            return true;
        }
        if (Nullable.GetUnderlyingType(target) is { } underlying)
            return TryConvert(value, underlying, out result, out why);

        switch (value)
        {
            case long or ulong when IsInteger(target):
                try
                {
                    result = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                    return true;
                }
                catch (OverflowException)
                {
                    why = $"{value} is out of its range";
                    return false;
                }

            case long nanoseconds when target == typeof(TimeSpan):
                result = TimeSpan.FromTicks(nanoseconds / 100);
                return true;

            case double d when target == typeof(float):
                result = (float)d;
                return true;

            case GobObject obj when target.IsClass && !target.IsAbstract:
                result = Populate(target, obj);
                return true;

            case IList list when value is List<object?> or object[]:
                return TryConvertList(list, target, out result, out why);

            case Dictionary<object, object?> map:
                return TryConvertMap(map, target, out result, out why);

            case GobEncoded encoded:
                why = $"no codec decoded the \"{encoded.TypeName}\" value; register one, such as {nameof(DefaultCodecs)}.{nameof(DefaultCodecs.All)}";
                return false;
        }
        return false;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2062", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = ReflectionJustification)]
    private static bool TryConvertList(IList items, Type target, out object? result, out string? why)
    {
        result = null;
        why = null;
        Type? elem = null;
        IList? list = null;
        if (target.IsArray && target.GetArrayRank() == 1)
        {
            elem = target.GetElementType()!;
            list = Array.CreateInstanceFromArrayType(target, items.Count);
        }
        else if (target.IsGenericType)
        {
            var def = target.GetGenericTypeDefinition();
            elem = target.GetGenericArguments()[0];
            if (def == typeof(List<>))
                list = (IList)Activator.CreateInstance(target, items.Count)!;
            else if (def == typeof(IList<>) || def == typeof(ICollection<>) || def == typeof(IEnumerable<>)
                     || def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>))
                list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elem), items.Count)!;
        }
        if (list is null || elem is null) return false;

        for (int i = 0; i < items.Count; i++)
        {
            if (!TryConvert(items[i], elem, out var item, out string? inner))
            {
                why = $"element {i} ({Describe(items[i]?.GetType())}) cannot become {Describe(elem)}" +
                      (inner is null ? "" : $": {inner}");
                return false;
            }
            if (list.IsFixedSize) list[i] = item;
            else list.Add(item);
        }
        result = list;
        return true;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = ReflectionJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = ReflectionJustification)]
    private static bool TryConvertMap(Dictionary<object, object?> map, Type target, out object? result, out string? why)
    {
        result = null;
        why = null;
        if (!target.IsGenericType) return false;
        var def = target.GetGenericTypeDefinition();
        var args = target.GetGenericArguments();
        IDictionary dict;
        if (def == typeof(Dictionary<,>))
            dict = (IDictionary)Activator.CreateInstance(target)!;
        else if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
            dict = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(args))!;
        else
            return false;

        foreach (var (key, value) in map)
        {
            if (!TryConvert(key, args[0], out var k, out string? inner) || k is null)
            {
                why = $"key {key} ({Describe(key.GetType())}) cannot become {Describe(args[0])}" +
                      (inner is null ? "" : $": {inner}");
                return false;
            }
            if (!TryConvert(value, args[1], out var v, out inner))
            {
                why = $"the value at key {key} ({Describe(value?.GetType())}) cannot become {Describe(args[1])}" +
                      (inner is null ? "" : $": {inner}");
                return false;
            }
            dict[k] = v;
        }
        result = dict;
        return true;
    }

    private static bool IsInteger(Type t) =>
        t == typeof(long) || t == typeof(int) || t == typeof(short) || t == typeof(sbyte)
        || t == typeof(ulong) || t == typeof(uint) || t == typeof(ushort) || t == typeof(byte);

    /// <summary>A type's C# name, with generic arguments: <c>List&lt;Int64&gt;</c>.</summary>
    private static string Describe(Type? t)
    {
        if (t is null) return "null";
        if (t.IsArray) return Describe(t.GetElementType()) + "[]";
        if (!t.IsGenericType) return t.Name;
        string name = t.Name[..t.Name.IndexOf('`')];
        return $"{name}<{string.Join(", ", t.GetGenericArguments().Select(Describe))}>";
    }
}
