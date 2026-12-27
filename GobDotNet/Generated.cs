using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GobDotNet;

/// <summary>
/// What the source generator emits for a <c>partial</c> <c>[GobStruct]</c> type calls:
/// a registry, keyed by type, of each type's schema, field reader and factory, and the
/// conversions the factory applies to decoded values. With it the encoder and decoder
/// read and create such a type with no reflection, so it works trimmed and under
/// NativeAOT. Not for use outside generated code.
/// </summary>
/// <remarks>
/// The conversions are the ones the reflection path applies (integer widths,
/// <c>double</c> to <c>float</c>, Go's <c>time.Duration</c> to <see cref="TimeSpan"/>,
/// a marshaled value through the decoder's codecs, slices to lists and arrays, maps to
/// dictionaries, a struct to its <c>[GobStruct]</c> type) and fail with the same
/// messages. A <see cref="GobInterface"/> converts by its value, except to
/// <c>object</c>.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GobGenerated
{
    private static readonly ConcurrentDictionary<Type, GeneratedEntry> s_entries = new();
    private static readonly ConcurrentDictionary<Module, bool> s_modulesRun = new();

    /// <summary>
    /// Registers a generated type, from its module initializer: its schema, its reader
    /// (property by schema field index), its factory (null when the type cannot be
    /// decoded into: GOB005), and its property names, by schema field index.
    /// </summary>
    public static void Register<T>(Func<GobSchema> schema, Func<T, int, object?> read,
        Func<GobFieldValues, T>? create, string[] propertyNames)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(propertyNames);
        s_entries[typeof(T)] = new GeneratedEntry<T>(schema, read, create, propertyNames);
    }

    /// <summary>
    /// The generated accessors of <paramref name="type"/>, if it has them. A type whose
    /// assembly has run no code yet has not registered, so on a miss the type's module
    /// initializer is run once and the registry asked again.
    /// </summary>
    internal static bool TryGet(Type type, [NotNullWhen(true)] out GeneratedEntry? entry)
    {
        if (s_entries.TryGetValue(type, out entry)) return true;
        if (!s_modulesRun.TryAdd(type.Module, true)) return false;
        try
        {
            RuntimeHelpers.RunModuleConstructor(type.Module.ModuleHandle);
        }
        catch (Exception ex) when (ex is NotSupportedException or PlatformNotSupportedException or InvalidOperationException)
        {
            // NativeAOT has already run every module initializer at startup.
        }
        return s_entries.TryGetValue(type, out entry);
    }

    /// <summary>Whether <paramref name="type"/> is a <c>[GobStruct]</c> type, generated or not.</summary>
    internal static bool IsGobStruct(Type type) =>
        TryGet(type, out _) || type.GetCustomAttribute<GobStructAttribute>() != null;

    /// <summary>
    /// Creates a <paramref name="type"/> from decoded fields: through its generated
    /// factory, or else the reflection path, which throws when it is off.
    /// </summary>
    internal static object Create(Type type, IEnumerable<KeyValuePair<string, object?>> fields,
        IReadOnlyCollection<IGobCodec> codecs) =>
        TryGet(type, out var entry) ? entry.Create(fields, codecs) : Poco.Create(type, fields, codecs);

    // ── Conversions the generated factories apply ─────────────────────────────

    /// <summary>
    /// A decoded value as <typeparamref name="T"/>, a type that is not a collection or
    /// a <c>[GobStruct]</c> type: a number, string, <c>bool</c>, <c>byte[]</c>,
    /// <see cref="System.Numerics.Complex"/>, <see cref="TimeSpan"/>, a codec's value
    /// type, or <c>object</c>, which takes the value as decoded.
    /// </summary>
    public static T Value<T>(object? value, GobFieldValues context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // A byte[] is an IList<byte>, but a byte list property gets a list of its own.
        if (value is T typed && !(value is byte[] && typeof(T) == typeof(IList<byte>))) return typed;
        if (Poco.TryConvertValue(value, typeof(T), context.Codecs, out var result, out string? why) == true)
            return (T)result!;
        throw new ConversionFailedException(why);
    }

    /// <summary>A decoded struct as the <c>[GobStruct]</c> type <typeparamref name="T"/>.</summary>
    public static T Struct<T>(object? value, GobFieldValues context)
    {
        ArgumentNullException.ThrowIfNull(context);
        value = Unwrap(value);
        if (value is T typed) return typed;
        if (value is null && default(T) is null) return default!;
        if (value is GobObject obj) return (T)Create(typeof(T), obj, context.Codecs);
        throw new ConversionFailedException(null);
    }

    /// <summary>A decoded slice as a <see cref="List{T}"/>, each element converted by <paramref name="element"/>.</summary>
    public static List<T> List<T>(object? value, GobFieldValues context, Func<object?, GobFieldValues, T> element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var items = Items(value);
        var list = new List<T>(items.Count);
        for (int i = 0; i < items.Count; i++)
            list.Add(Element(items, i, context, element));
        return list;
    }

    /// <summary>A decoded slice as an array, each element converted by <paramref name="element"/>.</summary>
    public static T[] Array<T>(object? value, GobFieldValues context, Func<object?, GobFieldValues, T> element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var items = Items(value);
        var array = new T[items.Count];
        for (int i = 0; i < items.Count; i++)
            array[i] = Element(items, i, context, element);
        return array;
    }

    /// <summary>A decoded map as a <see cref="Dictionary{TKey, TValue}"/>, its keys and values converted.</summary>
    public static Dictionary<TKey, TValue> Dictionary<TKey, TValue>(object? value, GobFieldValues context,
        Func<object?, GobFieldValues, TKey> key, Func<object?, GobFieldValues, TValue> element) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(element);
        if (Unwrap(value) is not Dictionary<object, object?> map) throw new ConversionFailedException(null);
        var dict = new Dictionary<TKey, TValue>(map.Count, MapKeyComparers.For<TKey>());
        foreach (var (k, v) in map)
        {
            TKey converted;
            try
            {
                converted = key(k, context);
            }
            catch (ConversionFailedException ex)
            {
                throw new ConversionFailedException(
                    $"key {k} ({Poco.Describe(k.GetType())}) cannot become {Poco.Describe(typeof(TKey))}" + Inner(ex));
            }
            if (converted is null)
                throw new ConversionFailedException(
                    $"key {k} ({Poco.Describe(k.GetType())}) cannot become {Poco.Describe(typeof(TKey))}");
            try
            {
                dict[converted] = element(v, context);
            }
            catch (ConversionFailedException ex)
            {
                throw new ConversionFailedException(
                    $"the value at key {k} ({Poco.Describe(v?.GetType())}) cannot become " +
                    $"{Poco.Describe(typeof(TValue))}" + Inner(ex));
            }
        }
        if (dict.Count < map.Count)
            throw new ConversionFailedException(Poco.MapKeysCollapsed(map.Count - dict.Count, typeof(TKey)));
        return dict;
    }

    private static IList Items(object? value) => Unwrap(value) switch
    {
        List<object?> list => list,
        object?[] array => array,
        _ => throw new ConversionFailedException(null),
    };

    private static T Element<T>(IList items, int i, GobFieldValues context, Func<object?, GobFieldValues, T> element)
    {
        try
        {
            return element(items[i], context);
        }
        catch (ConversionFailedException ex)
        {
            throw new ConversionFailedException(
                $"element {i} ({Poco.Describe(items[i]?.GetType())}) cannot become {Poco.Describe(typeof(T))}" + Inner(ex));
        }
    }

    private static string Inner(ConversionFailedException ex) => ex.Why is null ? "" : $": {ex.Why}";

    // An interface value decoded with WrapInterfaces: a property wants what it holds.
    private static object? Unwrap(object? value)
    {
        while (value is GobInterface iface) value = iface.Value;
        return value;
    }
}

/// <summary>
/// The decoded fields a generated factory reads, by the type's schema field index. Not
/// for use outside generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class GobFieldValues
{
    private readonly GeneratedEntry _entry;
    private readonly object?[] _values;
    // Where the factory is, so an exception from the type's own code can say what it
    // was doing: setting the field last read (-1 while constructing), unless a
    // conversion, the library's own code, is under way.
    private int _current = -1;
    private bool _converting;

    internal GobFieldValues(GeneratedEntry entry, object?[] values, IReadOnlyCollection<IGobCodec> codecs)
    {
        _entry = entry;
        _values = values;
        Codecs = codecs;
    }

    internal IReadOnlyCollection<IGobCodec> Codecs { get; }

    /// <summary>Marks the start of the type's construction, which runs the type's own code.</summary>
    public void Constructing()
    {
        _current = -1;
        _converting = false;
    }

    /// <summary>
    /// The exception to throw for one the factory let out: one from the type's own code
    /// (a constructor or a setter) becomes a <see cref="GobDecodeException"/> naming
    /// what it was doing, with the original inside, so it can never pass for the end of
    /// the stream; the library's own (a conversion's) is null, to go on as it is.
    /// </summary>
    internal GobDecodeException? FromUserCode(Exception ex) => _converting || ex is OutOfMemoryException
        ? null
        : Poco.UserCodeFailed(_entry.Type, _entry.Schema.Name,
            _current < 0 ? null : _entry.PropertyNames[_current], _current < 0 ? null : _entry.GoNames[_current], ex);

    /// <summary>
    /// Whether the field was decoded and is not nil. A field the Go struct lacks, or a
    /// nil value, leaves its property as the type's constructor set it, as the
    /// reflection path does.
    /// </summary>
    public bool Has(int index) => _values[index] is not null;

    /// <summary>
    /// The field converted by <paramref name="convert"/> to its property's type
    /// <typeparamref name="T"/>; a value that cannot be is a
    /// <see cref="GobDecodeException"/> naming the property and both types.
    /// </summary>
    public T Get<T>(int index, Func<object?, GobFieldValues, T> convert)
    {
        ArgumentNullException.ThrowIfNull(convert);
        object? value = _values[index];
        _converting = true;
        T converted;
        try
        {
            converted = convert(value, this);
        }
        catch (ConversionFailedException ex)
        {
            throw new GobDecodeException(
                $"Cannot set {Poco.Describe(_entry.Type)}.{_entry.PropertyNames[index]}, of type " +
                $"{Poco.Describe(typeof(T))}, from the gob field \"{_entry.GoNames[index]}\", which decoded as " +
                $"{Poco.Describe(value?.GetType())}" + (ex.Why is null ? "." : $": {ex.Why}."));
        }
        // What runs next is the setter for this field.
        _converting = false;
        _current = index;
        return converted;
    }
}

/// <summary>A conversion that failed, with why when there is more to say than the two types.</summary>
internal sealed class ConversionFailedException(string? why) : Exception(why ?? "conversion failed")
{
    public string? Why { get; } = why;
}

/// <summary>One generated type's accessors.</summary>
internal abstract class GeneratedEntry(Type type, Func<GobSchema> schema, string[] propertyNames)
{
    private string[]? _goNames;
    private Dictionary<string, int>? _positions;

    public Type Type { get; } = type;
    public string[] PropertyNames { get; } = propertyNames;
    public GobSchema Schema => schema();

    /// <summary>Go field names by schema field index.</summary>
    public string[] GoNames => _goNames ??= Schema.Fields.Select(f => f.Name).ToArray();

    /// <summary>Schema field index by Go field name; where a name repeats, the first wins.</summary>
    public Dictionary<string, int> Positions => _positions ??= BuildPositions(GoNames);

    private static Dictionary<string, int> BuildPositions(string[] names)
    {
        var positions = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++) positions.TryAdd(names[i], i);
        return positions;
    }

    /// <summary>Reads an instance's fields by Go name; a name with no property reads as null.</summary>
    public abstract Func<string, object?> Reader(object instance);

    /// <summary>Creates an instance from decoded fields, matched to properties by Go name.</summary>
    public object Create(IEnumerable<KeyValuePair<string, object?>> fields, IReadOnlyCollection<IGobCodec> codecs)
    {
        var positions = Positions;
        var values = new object?[GoNames.Length];
        foreach (var (name, value) in fields)
            if (positions.TryGetValue(name, out int i)) values[i] = value;
        return Create(new GobFieldValues(this, values, codecs));
    }

    protected abstract object Create(GobFieldValues values);
}

internal sealed class GeneratedEntry<T>(Func<GobSchema> schema, Func<T, int, object?> read,
    Func<GobFieldValues, T>? create, string[] propertyNames) : GeneratedEntry(typeof(T), schema, propertyNames)
{
    public override Func<string, object?> Reader(object instance)
    {
        var typed = (T)instance;
        var positions = Positions;
        return name => positions.TryGetValue(name, out int i) ? read(typed, i) : null;
    }

    protected override object Create(GobFieldValues values)
    {
        if (create is null)
            throw new GobDecodeException($"Cannot decode into {Poco.Describe(typeof(T))}: {Poco.NotConstructible}");
        try
        {
            return create(values)!;
        }
        catch (Exception ex) when (values.FromUserCode(ex) is { } wrapped)
        {
            throw wrapped;
        }
    }
}
