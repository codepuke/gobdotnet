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
/// value to its property's type. This is the reflection path, which trimming can break
/// and NativeAOT cannot run: its entry points, <see cref="GetterFor"/> and
/// <see cref="Create"/>, throw when <see cref="GobReflection.IsEnabled"/> is off.
/// A marshaled value the decoder could not decode by name (Go sends some unnamed)
/// converts with the one codec of its kind whose <see cref="IGobCodec.ValueType"/> is
/// the property's type.
/// </summary>
internal static class Poco
{
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> s_properties = new();

    /// <summary>Reads an instance's fields by Go name, or throws if the reflection path is off.</summary>
    internal static Func<string, object?> GetterFor(object instance)
    {
        if (!GobReflection.IsEnabled || GobReflection.OffForThisThread)
            throw GobReflection.EncodeDisabled(instance.GetType());
        return FieldGetter(instance);
    }

    /// <summary>Creates and fills an instance (see <see cref="Populate"/>), or throws if the reflection path is off.</summary>
    internal static object Create(Type type, IEnumerable<KeyValuePair<string, object?>> fields,
        IReadOnlyCollection<IGobCodec> codecs)
    {
        if (!GobReflection.IsEnabled || GobReflection.OffForThisThread)
            throw GobReflection.DecodeDisabled(type);
        return Populate(type, fields, codecs);
    }

    /// <summary>
    /// A class's wire properties by Go field name, honouring <c>[GobField(Name)]</c>
    /// and <c>[GobField(Ignore)]</c>.
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    internal static Dictionary<string, PropertyInfo> PropertiesByGoName(Type type) =>
        s_properties.GetOrAdd(type, static t =>
        {
            var byName = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            foreach (var (name, prop) in GobFieldTypeHelper.GobProperties(t))
                byName.TryAdd(name, prop);
            return byName;
        });

    /// <summary>Reads an instance's field by Go name; a name with no property reads as null.</summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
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
    /// naming the property and both types. <paramref name="codecs"/> are the
    /// decoder's, for marshaled values (see <see cref="TryDecodeMarshaled"/>).
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    internal static object Populate(Type type, IEnumerable<KeyValuePair<string, object?>> fields,
        IReadOnlyCollection<IGobCodec> codecs)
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
            if (!TryConvert(value, prop.PropertyType, codecs, out var converted, out string? why))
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
    /// dictionaries, a <see cref="GobObject"/> to a class, element by element, and a
    /// <see cref="GobEncoded"/> through the codec that produces the target type.
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    private static bool TryConvert(object? value, Type target, IReadOnlyCollection<IGobCodec> codecs,
        out object? result, out string? why)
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
            return TryConvert(value, underlying, codecs, out result, out why);

        switch (value)
        {
            // An interface value decoded with WrapInterfaces: the property wants what it holds.
            case GobInterface iface:
                return TryConvert(iface.Value, target, codecs, out result, out why);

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
                result = Populate(target, obj, codecs);
                return true;

            case IList list when value is List<object?> or object[]:
                return TryConvertList(list, target, codecs, out result, out why);

            case Dictionary<object, object?> map:
                return TryConvertMap(map, target, codecs, out result, out why);

            case GobEncoded encoded:
                return TryDecodeMarshaled(encoded, target, codecs, out result, out why, out _);
        }
        return false;
    }

    /// <summary>
    /// Decodes a marshaled value the decoder left as a <see cref="GobEncoded"/>, by the
    /// type it is going into. Go sends a marshaler type without its name in many places
    /// (a pointer, a map key or value, an array element), so a codec registered by name
    /// never sees those values; the destination type names the codec instead. The
    /// candidates are the codecs of the value's kind whose
    /// <see cref="IGobCodec.ValueType"/> equals <paramref name="target"/>, exactly
    /// (never a base type or interface, so an <c>object</c> or <c>IComparable</c>
    /// target never guesses). One candidate decodes the value, with its own validation;
    /// none, or more than one, fails, as does a codec that rejects the bytes or cannot
    /// represent the value. <paramref name="matched"/> says whether any codec was a
    /// candidate.
    /// </summary>
    internal static bool TryDecodeMarshaled(GobEncoded encoded, Type target, IReadOnlyCollection<IGobCodec> codecs,
        out object? result, out string? why, out bool matched)
    {
        result = null;
        why = null;
        var candidates = codecs
            .Where(c => c.MarshalerType == encoded.Kind && c.ValueType == target)
            .Distinct(ReferenceEqualityComparer.Instance)
            .Cast<IGobCodec>()
            .ToList();
        matched = candidates.Count > 0;
        string what = encoded.TypeName.Length == 0
            ? $"a \"{encoded.Kind}\" marshaled value Go sent without its type name"
            : $"the \"{encoded.Kind}\" marshaled value of Go type \"{encoded.TypeName}\"";

        if (candidates.Count == 0)
        {
            why = codecs.Count == 0
                ? $"it is {what}, and no codecs were given; pass one whose MarshalerType is " +
                  $"\"{encoded.Kind}\" and whose ValueType is {Describe(target)}, such as " +
                  $"{nameof(DefaultCodecs)}.{nameof(DefaultCodecs.All)} for time.Time and UUIDs"
                : $"it is {what}, and none of the {codecs.Count} codecs given has MarshalerType " +
                  $"\"{encoded.Kind}\" and ValueType {Describe(target)}";
            return false;
        }
        if (candidates.Count > 1)
        {
            why = $"it is {what}, and {candidates.Count} codecs given decode \"{encoded.Kind}\" values to " +
                  $"{Describe(target)} ({string.Join(", ", candidates.Select(c => c.GetType().Name))}), so " +
                  "which one applies is ambiguous";
            return false;
        }

        var codec = candidates[0];
        try
        {
            result = codec.DecodeObject(encoded.Data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            why = $"it is {what}, and {codec.GetType().Name} rejected its {encoded.Data.Length} bytes: {ex.Message}";
            return false;
        }
        if (result is null)
        {
            why = $"it is {what}, which {codec.GetType().Name} cannot represent as {Describe(target)}";
            return false;
        }
        return true;
    }

    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    private static bool TryConvertList(IList items, Type target, IReadOnlyCollection<IGobCodec> codecs,
        out object? result, out string? why)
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
            if (!TryConvert(items[i], elem, codecs, out var item, out string? inner))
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

    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    private static bool TryConvertMap(Dictionary<object, object?> map, Type target, IReadOnlyCollection<IGobCodec> codecs,
        out object? result, out string? why)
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
            if (!TryConvert(key, args[0], codecs, out var k, out string? inner) || k is null)
            {
                why = $"key {key} ({Describe(key.GetType())}) cannot become {Describe(args[0])}" +
                      (inner is null ? "" : $": {inner}");
                return false;
            }
            if (!TryConvert(value, args[1], codecs, out var v, out inner))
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
