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

    /// <summary>
    /// Why a type cannot be decoded into: GOB005's reason, given by the generated path
    /// and the reflection path alike.
    /// </summary>
    internal const string NotConstructible =
        "it has no public parameterless constructor, and no single public constructor whose parameters all " +
        "match its properties by name and type. It can be encoded, not decoded into.";

    /// <summary>
    /// Reads an instance's fields by Go name: through its generated reader, or else by
    /// reflection, which throws when the reflection path is off.
    /// </summary>
    internal static Func<string, object?> GetterFor(object instance)
    {
        if (GobGenerated.TryGet(instance.GetType(), out var entry))
            return entry.Reader(instance);
        if (!GobReflection.IsEnabled || GobReflection.OffForThisThread)
            throw GobReflection.EncodeDisabled(instance.GetType());
        return FieldGetter(instance);
    }

    /// <summary>
    /// The error for an exception from a type's own code while decoding into it: its
    /// constructor (<paramref name="property"/> null) or a property's setter. The
    /// original is the inner exception (a reflection call's
    /// <see cref="TargetInvocationException"/> unwrapped), so an
    /// <see cref="EndOfStreamException"/> it throws can never pass for the end of the
    /// stream. The generated path and the reflection path give the same message.
    /// </summary>
    internal static GobDecodeException UserCodeFailed(Type type, string? goStruct, string? property, string? goField, Exception ex)
    {
        var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        string into = goStruct is null ? Describe(type) : $"{Describe(type)}, from the Go struct {goStruct}";
        string doing = property is null
            ? "its constructor"
            : $"the setter of {property} (the gob field \"{goField}\")";
        return new GobDecodeException(
            $"Decoding into {into}: {doing} threw {cause.GetType().Name}: {cause.Message}", cause);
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
    /// How a type is constructed for decoding: with its public parameterless
    /// constructor (a struct with no public constructor has one), or else its one
    /// public constructor, whose parameters each match a wire property by name, case
    /// ignored, and type. <see cref="Unconstructible"/> says why neither applies.
    /// </summary>
    private sealed record ConstructionPlan(
        ConstructorInfo? Constructor, (ParameterInfo Parameter, string GoName, PropertyInfo Property)[] Arguments,
        string? Unconstructible);

    private static readonly ConcurrentDictionary<Type, ConstructionPlan> s_plans = new();

    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    private static ConstructionPlan PlanFor(Type type) => s_plans.GetOrAdd(type, static t =>
    {
        var none = new ConstructionPlan(null, [], null);
        var constructors = t.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        if (constructors.Any(c => c.GetParameters().Length == 0) || (t.IsValueType && constructors.Length == 0))
            return none;
        if (constructors.Length == 1)
        {
            var wire = GobFieldTypeHelper.GobProperties(t);
            var arguments = new List<(ParameterInfo, string, PropertyInfo)>();
            foreach (var parameter in constructors[0].GetParameters())
            {
                var matches = wire.Where(w => string.Equals(w.Property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1 || matches[0].Property.PropertyType != parameter.ParameterType || parameter.ParameterType.IsByRef)
                    break;
                arguments.Add((parameter, matches[0].Name, matches[0].Property));
            }
            if (arguments.Count == constructors[0].GetParameters().Length)
                return new ConstructionPlan(constructors[0], [.. arguments], null);
        }
        return none with { Unconstructible = NotConstructible };
    });

    /// <summary>
    /// Creates an instance of <paramref name="type"/> and sets each property from the
    /// decoded field of the same Go name. A field the class has no property for is
    /// skipped, as Go skips fields its struct lacks, and so is a nil value. A type with
    /// no public parameterless constructor is built with its one public constructor
    /// whose parameters match its properties (a positional record): a parameter whose
    /// field is missing or nil gets its default value. A value that cannot become its
    /// property's type is a <see cref="GobDecodeException"/> naming the property and
    /// both types. <paramref name="codecs"/> are the decoder's, for marshaled values
    /// (see <see cref="TryDecodeMarshaled"/>).
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    internal static object Populate(Type type, IEnumerable<KeyValuePair<string, object?>> fields,
        IReadOnlyCollection<IGobCodec> codecs)
    {
        var plan = PlanFor(type);
        if (plan.Unconstructible is { } reason)
            throw new GobDecodeException($"Cannot decode into {Describe(type)}: {reason}");

        var decoded = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in fields) decoded[name] = value;

        string? goStruct = type.GetCustomAttribute<GobStructAttribute>()?.GoTypeName;
        object instance;
        HashSet<PropertyInfo>? viaConstructor = null;
        if (plan.Constructor is null)
        {
            try
            {
                instance = Activator.CreateInstance(type)
                    ?? throw new GobDecodeException($"Cannot create an instance of {Describe(type)}.");
            }
            catch (TargetInvocationException ex)
            {
                throw UserCodeFailed(type, goStruct, null, null, ex);
            }
        }
        else
        {
            viaConstructor = [];
            var arguments = new object?[plan.Arguments.Length];
            for (int i = 0; i < arguments.Length; i++)
            {
                var (parameter, goName, property) = plan.Arguments[i];
                viaConstructor.Add(property);
                arguments[i] = decoded.TryGetValue(goName, out var value) && value is not null
                    ? Converted(type, property, goName, value, codecs)
                    : parameter.HasDefaultValue ? parameter.DefaultValue : null;
            }
            try
            {
                instance = plan.Constructor.Invoke(arguments);
            }
            catch (TargetInvocationException ex)
            {
                throw UserCodeFailed(type, goStruct, null, null, ex);
            }
        }

        var props = PropertiesByGoName(type);
        foreach (var (name, value) in decoded)
        {
            if (value is null || !props.TryGetValue(name, out var prop) || !GobFieldTypeHelper.Settable(prop, type)) continue;
            if (viaConstructor?.Contains(prop) == true) continue;
            var converted = Converted(type, prop, name, value, codecs);
            try
            {
                prop.SetValue(instance, converted);
            }
            catch (TargetInvocationException ex)
            {
                throw UserCodeFailed(type, goStruct, prop.Name, name, ex);
            }
        }
        return instance;
    }

    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    private static object? Converted(Type type, PropertyInfo prop, string name, object value,
        IReadOnlyCollection<IGobCodec> codecs) =>
        TryConvert(value, prop.PropertyType, codecs, out var converted, out string? why)
            ? converted
            : throw new GobDecodeException(
                $"Cannot set {Describe(type)}.{prop.Name}, of type {Describe(prop.PropertyType)}, " +
                $"from the gob field \"{name}\", which decoded as {Describe(value.GetType())}" +
                (why is null ? "." : $": {why}."));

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
        if (TryConvertValue(value, target, codecs, out result, out why) is bool done)
            return done;

        // A struct, slice or map, perhaps in an interface value: built by reflection.
        target = Nullable.GetUnderlyingType(target) ?? target;
        switch (value)
        {
            case GobInterface iface:
                return TryConvert(iface.Value, target, codecs, out result, out why);

            case GobObject obj when (target.IsClass && !target.IsAbstract) || IsGobStructValueType(target):
                result = GobGenerated.TryGet(target, out var entry)
                    ? entry.Create(obj, codecs)
                    : Populate(target, obj, codecs);
                return true;

            case IList list when value is List<object?> or object[]:
                return TryConvertList(list, target, codecs, out result, out why);

            case Dictionary<object, object?> map:
                return TryConvertMap(map, target, codecs, out result, out why);
        }
        return false;
    }

    private static bool IsGobStructValueType(Type t) =>
        t.IsValueType && !t.IsPrimitive && !t.IsEnum && GobGenerated.IsGobStruct(t);

    /// <summary>
    /// The conversions that need no reflection over user types, for the reflection
    /// path and the generated one alike: null for a struct, slice or map (in an
    /// interface value or not), which only the caller knows how to build.
    /// </summary>
    internal static bool? TryConvertValue(object? value, Type target, IReadOnlyCollection<IGobCodec> codecs,
        out object? result, out string? why)
    {
        result = null;
        why = null;
        if (value is null)
            return !target.IsValueType || Nullable.GetUnderlyingType(target) != null;
        // Go's []byte into a byte list: a list of its own, which may grow.
        if (value is byte[] bytes && (target == typeof(List<byte>) || target == typeof(IList<byte>)))
        {
            result = new List<byte>(bytes);
            return true;
        }
        if (target.IsInstanceOfType(value))
        {
            result = value;
            return true;
        }
        if (Nullable.GetUnderlyingType(target) is { } underlying)
            return TryConvertValue(value, underlying, codecs, out result, out why);

        switch (value)
        {
            // An interface value decoded with WrapInterfaces: the property wants what it holds.
            case GobInterface iface:
                return TryConvertValue(iface.Value, target, codecs, out result, out why);

            case GobObject or Dictionary<object, object?>:
            case IList when value is List<object?> or object[]:
                return null;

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

            // As Go's decoder does for a float32: a finite value past float's range is
            // out of it; an infinity, NaN, and underflow (to 0) are not.
            case double d when target == typeof(float):
                if (double.IsFinite(d) && Math.Abs(d) > float.MaxValue)
                {
                    why = $"{d.ToString("R", CultureInfo.InvariantCulture)} is out of its range";
                    return false;
                }
                result = (float)d;
                return true;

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
        // Seeded hashing for the key types a stream can make collide (see MapKeyComparer).
        object? comparer = MapKeyComparers.For(args[0]);
        Type concrete;
        if (def == typeof(Dictionary<,>))
            concrete = target;
        else if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
            concrete = typeof(Dictionary<,>).MakeGenericType(args);
        else
            return false;
        var dict = (IDictionary)(comparer is null
            ? Activator.CreateInstance(concrete)!
            : Activator.CreateInstance(concrete, comparer)!);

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
        if (dict.Count < map.Count)
        {
            why = MapKeysCollapsed(map.Count - dict.Count, args[0]);
            return false;
        }
        result = dict;
        return true;
    }

    /// <summary>Why a decoded map cannot become a dictionary whose key type makes some of its keys one.</summary>
    internal static string MapKeysCollapsed(int lost, Type keyType) =>
        $"{lost} of its keys are distinct in Go but equal as {Describe(keyType)}" +
        (keyType == typeof(DateTimeOffset)
            ? " (times at one instant in two zones, or under 100 ns apart, are one DateTimeOffset: decode without codecs to keep them apart, as GobEncoded keys)"
            : "");

    private static bool IsInteger(Type t) =>
        t == typeof(long) || t == typeof(int) || t == typeof(short) || t == typeof(sbyte)
        || t == typeof(ulong) || t == typeof(uint) || t == typeof(ushort) || t == typeof(byte);

    /// <summary>A type's C# name, with generic arguments: <c>List&lt;Int64&gt;</c>.</summary>
    internal static string Describe(Type? t)
    {
        if (t is null) return "null";
        if (t.IsArray) return Describe(t.GetElementType()) + "[]";
        if (!t.IsGenericType) return t.Name;
        string name = t.Name[..t.Name.IndexOf('`')];
        return $"{name}<{string.Join(", ", t.GetGenericArguments().Select(Describe))}>";
    }
}
