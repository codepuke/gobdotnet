using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace GobDotNet;

/// <summary>
/// A decoded gob struct with no registered C# type. Immutable, thread-safe.
/// </summary>
public sealed class GobObject : IReadOnlyDictionary<string, object?>
{
    // The field names and where each is, shared by every value the decoder makes of
    // one struct type; then the values, in field order.
    private readonly FieldIndex _index;
    private readonly object?[] _values;

    /// <summary>The struct type's name in its wire definition: Go's bare type name, such as <c>Point</c>.</summary>
    public string GobType { get; }

    /// <summary>
    /// The name the struct's type was registered under in Go (<c>gob.Register</c>),
    /// such as <c>main.Point</c>, when it was decoded from an interface value, and
    /// otherwise <see langword="null"/>. The encoder writes the struct into an
    /// interface under this name, so a decoded value goes back the way it came.
    /// </summary>
    public string? GoName { get; init; }

    public GobSchema Schema { get; }

    public GobObject(string gobType, GobSchema schema, IEnumerable<KeyValuePair<string, object?>> fields)
    {
        ArgumentNullException.ThrowIfNull(gobType);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(fields);
        GobType = gobType;
        Schema = schema;
        var list = fields.ToList();
        _index = new FieldIndex(list.Select(kv => kv.Key).ToArray());
        _values = list.Select(kv => kv.Value).ToArray();
    }

    /// <summary>A decoded value: <paramref name="values"/> is owned by the new object.</summary>
    internal GobObject(string gobType, GobSchema schema, FieldIndex index, object?[] values)
    {
        GobType = gobType;
        Schema = schema;
        _index = index;
        _values = values;
    }

    public object? this[string key] => _index.Positions.TryGetValue(key, out int i)
        ? _values[i]
        : throw new KeyNotFoundException($"The gob struct {GobType} has no field \"{key}\".");

    public bool TryGetValue(string key, out object? value)
    {
        if (_index.Positions.TryGetValue(key, out int i))
        {
            value = _values[i];
            return true;
        }
        value = null;
        return false;
    }

    public bool ContainsKey(string key) => _index.Positions.ContainsKey(key);
    public IEnumerable<string> Keys => _index.Positions.Keys;
    public IEnumerable<object?> Values => _index.Positions.Values.Select(i => _values[i]);
    public int Count => _values.Length;

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        for (int i = 0; i < _values.Length; i++)
            yield return new KeyValuePair<string, object?>(_index.Names[i], _values[i]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A struct's field names in order, and the position of each. Where a name repeats,
/// the last position wins.
/// </summary>
internal sealed class FieldIndex
{
    public string[] Names { get; }
    public Dictionary<string, int> Positions { get; }

    public FieldIndex(string[] names)
    {
        Names = names;
        Positions = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
            Positions[names[i]] = i;
    }
}

/// <summary>
/// Describes a gob struct type: its Go name and ordered field descriptors.
/// </summary>
public sealed class GobSchema
{
    public string Name { get; }
    public IReadOnlyList<(string Name, GobFieldType Type)> Fields { get; }

    public GobSchema(string name, params (string, GobFieldType)[] fields)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Fields = fields;
    }

    public GobSchema(string name, IReadOnlyList<(string, GobFieldType)> fields)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Fields = fields;
    }

    /// <summary>
    /// The lock under which source-generated schemas are built. Not for use outside
    /// generated code.
    /// </summary>
    /// <remarks>
    /// A generated schema is created, then made visible to its own type, then filled in,
    /// so a property that leads back to the type (<c>Node? Next</c>, or a cycle through
    /// other types) refers to the schema being filled instead of recursing forever.
    /// Every generated type takes this one lock, which a thread may take again while it
    /// holds it, so no other thread sees a schema half filled, and two threads building
    /// two mutually recursive types cannot deadlock.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static object GeneratedSchemaLock { get; } = new();

    /// <summary>
    /// The schema of a <c>[GobStruct]</c> type: the one the source generator emitted
    /// for a <c>partial</c> type, or else one derived by reflection.
    /// </summary>
    public static GobSchema For<T>() => For(typeof(T));

    /// <summary>
    /// The schema of a <c>[GobStruct]</c> type: the one the source generator emitted
    /// for a <c>partial</c> type, or else one derived by reflection. A type that leads
    /// back to itself through its properties, directly (<c>Node? Next</c>) or through
    /// other types, gets a schema that refers to itself, as Go's
    /// <c>type Node struct { Next *Node }</c> does on the wire. In an app that turns
    /// reflection off (trimmed or NativeAOT; see the docs on the source generator), a
    /// type with no generated schema throws <see cref="GobEncodeException"/>.
    /// </summary>
    public static GobSchema For(Type t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (GobGenerated.TryGet(t, out var entry))
            return entry.Schema;
        if (!GobReflection.IsEnabled || GobReflection.OffForThisThread)
            throw GobReflection.EncodeDisabled(t, "describe");
        return s_derived.TryGetValue(t, out var known) ? known : ByReflection(t);
    }

    // Schemas derived by reflection, one per type, so every value of a type shares one
    // schema object. Only complete schemas go in: a derivation that throws adds none.
    private static readonly ConcurrentDictionary<Type, GobSchema> s_derived = new();

    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    private static GobSchema ByReflection(Type t)
    {
        // A generic partial type is not registered (its module initializer cannot name
        // every instantiation), but has the __GobSchema property emitted at compile
        // time. A type that only inherits IGobStructGenerated has none of its own.
        if (typeof(IGobStructGenerated).IsAssignableFrom(t)
            && t.GetProperty("__GobSchema", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                ?.GetValue(null) is GobSchema generated)
            return generated;
        var derived = new Dictionary<Type, GobSchema>();
        var schema = Derive(t, derived);
        foreach (var (type, done) in derived) s_derived.TryAdd(type, done);
        // Another thread may have finished first: hand out the one schema kept.
        return s_derived.GetValueOrDefault(t, schema);
    }

    /// <summary>
    /// Derives a schema, registering it in <paramref name="derived"/> before its fields
    /// are derived, so a property that leads back to a type still being derived refers
    /// to that type's schema instead of recursing forever. A type derived before, by an
    /// earlier call that finished, keeps its schema.
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(GobReflection.RequiresDynamicCodeMessage)]
    internal static GobSchema Derive(Type t, Dictionary<Type, GobSchema> derived)
    {
        if (derived.TryGetValue(t, out var known)) return known;
        if (s_derived.TryGetValue(t, out known)) return known;
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new GobEncodeException(
                $"The [GobStruct] types that {t.Name} leads to nest too deeply to describe: this thread's stack " +
                "ran out. Describe them on a thread created with a larger stack, such as " +
                "new Thread(work, maxStackSize: 16 * 1024 * 1024).");

        var attr = t.GetCustomAttribute<GobStructAttribute>()
            ?? throw new GobEncodeException($"Type {t.Name} is not decorated with [GobStruct].");

        var props = GobFieldTypeHelper.GobProperties(t);
        var fields = new List<(string, GobFieldType)>(props.Count);
        var schema = new GobSchema(attr.GoTypeName, fields);
        derived[t] = schema;
        foreach (var (name, prop) in props)
            fields.Add((name, GobFieldTypeHelper.FromCSharpType(prop.PropertyType, derived)));
        return schema;
    }
}

/// <summary>
/// A value for a Go interface (<c>any</c>) whose concrete type the encoder cannot
/// work out from the C# value alone: a number, string, slice or map, or a struct
/// under a name of your choosing. Go's decoder looks the concrete type up by
/// <see cref="GoName"/>, which must be the name it is registered under: for a type
/// with no name that is <c>reflect.Type.String()</c>, such as <c>int</c>,
/// <c>string</c>, <c>float64</c>, <c>[]int</c>, <c>[]uint8</c> (for <c>[]byte</c>) or
/// <c>map[string]int</c>, and for a named type its package-qualified name, such as
/// <c>main.Point</c>. Go registers the basic types and slices of them itself; any other
/// type, maps included, the Go reader must <c>gob.Register</c>.
/// </summary>
/// <remarks>
/// Use it wherever an interface value goes: an <see cref="GobFieldType.Interface"/>
/// field, an element or key of an interface slice or map, another
/// <see cref="GobInterface"/>'s value, or the top-level value, which then goes out as a
/// top-level interface value, as Go's <c>Encode(&amp;x)</c> with <c>x any</c> sends. A
/// <see cref="GobObject"/> or <c>[GobStruct]</c> value in an interface needs no wrapper.
/// A <see langword="null"/> <see cref="Value"/> sends the type's zero value, except for
/// an array type, which needs its elements.
/// <para>
/// A decoder with <see cref="GobDecoder.WrapInterfaces"/> returns one for every non-nil
/// interface value, with the name Go sent and the decoded value's wire type, so it
/// re-encodes as it came. Two are equal when their <see cref="GoName"/>s and
/// <see cref="Value"/>s are (the type is not compared), so a dictionary of interface
/// keys keeps Go's <c>int(1)</c> and <c>int64(1)</c> apart and can be looked up with a
/// new <see cref="GobInterface"/>.
/// </para>
/// </remarks>
public sealed class GobInterface : IEquatable<GobInterface>
{
    /// <summary>The name Go's decoder looks the concrete type up by, such as <c>int</c> or <c>main.Point</c>.</summary>
    public string GoName { get; }

    /// <summary>The concrete type's wire type.</summary>
    public GobFieldType Type { get; }

    /// <summary>The concrete value, encoded as <see cref="Type"/>.</summary>
    public object? Value { get; }

    public GobInterface(string goName, GobFieldType type, object? value)
    {
        ArgumentNullException.ThrowIfNull(goName);
        ArgumentNullException.ThrowIfNull(type);
        if (goName.Length == 0)
            throw new ArgumentException("An interface value's Go name cannot be empty: that is a nil interface.", nameof(goName));
        if (InterfaceNames.TooLong(goName) is { } tooLong)
            throw new ArgumentException(tooLong, nameof(goName));
        if (ReferenceEquals(type, GobFieldType.Interface))
            throw new ArgumentException(
                "An interface value's concrete type cannot be an interface: give the type of the value it holds.",
                nameof(type));
        GoName = goName;
        Type = type;
        Value = value;
    }

    /// <summary>Equal when the Go names are equal (ordinally) and the values are equal; the type is not compared.</summary>
    public bool Equals(GobInterface? other) =>
        other is not null && (ReferenceEquals(this, other)
            || (string.Equals(GoName, other.GoName, StringComparison.Ordinal) && Equals(Value, other.Value)));

    public override bool Equals(object? obj) => Equals(obj as GobInterface);

    public override int GetHashCode() => HashCode.Combine(StringComparer.Ordinal.GetHashCode(GoName), Value);

    public override string ToString() => $"{GoName}({Value})";
}

/// <summary>
/// The marshaled bytes of a Go value whose type implements <c>GobEncoder</c>,
/// <c>BinaryMarshaler</c> or <c>TextMarshaler</c>, as they travel on the wire. The
/// decoder returns one when no codec is registered for the type, or when the codec
/// cannot represent a well-formed value (a <c>time.Time</c> in the year 20000, say).
/// The encoder writes one back verbatim, with its kind, without consulting a codec, so
/// a decoded value always re-encodes to what Go sent.
/// </summary>
public sealed class GobEncoded
{
    /// <summary>The type's name on the wire: Go's unqualified name (<c>"Time"</c>), or empty for a pointer.</summary>
    public string TypeName { get; }

    /// <summary>
    /// Which marshaler interface produced the bytes: <c>"gob"</c> (<c>GobEncoder</c>),
    /// <c>"binary"</c> (<c>BinaryMarshaler</c>) or <c>"text"</c> (<c>TextMarshaler</c>).
    /// Go's decoder accepts the value only into a type that implements the matching
    /// unmarshaler.
    /// </summary>
    public string Kind { get; }

    /// <summary>The marshaled bytes.</summary>
    public byte[] Data { get; }

    public GobEncoded(string typeName, byte[] data, string kind)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(kind);
        if (!MarshalerKinds.IsValid(kind))
            throw new ArgumentException($"Marshaler kind must be \"gob\", \"binary\" or \"text\", not \"{kind}\".", nameof(kind));
        TypeName = typeName;
        Data = data;
        Kind = kind;
    }
}

/// <summary>
/// What a <see cref="GobDecoder"/> does with a string that is not valid UTF-8. Go's
/// <c>string</c> may hold any bytes; a .NET <see cref="string"/> holds UTF-16 text.
/// </summary>
public enum GobStringErrors
{
    /// <summary>Throw <see cref="GobDecodeException"/>. The default: nothing is lost silently.</summary>
    Strict,

    /// <summary>
    /// Decode with U+FFFD in place of each invalid sequence, as
    /// <see cref="System.Text.Encoding.UTF8"/> does. Lossy: distinct Go strings can
    /// decode to the same .NET string, and map keys that do collapse into one entry.
    /// </summary>
    Replace,
}

/// <summary>
/// Stands in for a nil interface used as a map key, which a
/// <see cref="Dictionary{TKey, TValue}"/> cannot hold as <c>null</c>. Go's
/// <c>map[any]int{nil: 1}</c> decodes to a dictionary whose key is
/// <see cref="Value"/>, and the encoder writes <see cref="Value"/> as a nil
/// interface wherever an interface value goes.
/// </summary>
public sealed class GobNil
{
    /// <summary>The one instance, like <see cref="DBNull.Value"/>.</summary>
    public static readonly GobNil Value = new();

    private GobNil() { }

    /// <summary>Returns <c>"nil"</c>, as Go prints a nil interface key.</summary>
    public override string ToString() => "nil";
}

/// <summary>The limit Go's decoder puts on an interface's concrete type name.</summary>
internal static class InterfaceNames
{
    /// <summary>encoding/gob refuses a name longer than this many bytes of UTF-8 ("name too long").</summary>
    public const int MaxBytes = 1024;

    /// <summary>Why <paramref name="name"/> is too long for Go's decoder, or null when it is not.</summary>
    public static string? TooLong(string name)
    {
        // Checked by UTF-16 length first: a name of at most 341 units is at most 1,023 bytes.
        if (name.Length <= MaxBytes / 3) return null;
        int bytes = System.Text.Encoding.UTF8.GetByteCount(name);
        return bytes <= MaxBytes
            ? null
            : $"An interface type name of {bytes} bytes exceeds the {MaxBytes}-byte limit Go's decoder accepts.";
    }
}

/// <summary>The marshaler kinds, as <see cref="GobEncoded.Kind"/> and <see cref="IGobCodec.MarshalerType"/> name them.</summary>
internal static class MarshalerKinds
{
    public const string Gob = "gob";
    public const string Binary = "binary";
    public const string Text = "text";

    public static bool IsValid(string kind) => kind is Gob or Binary or Text;

    /// <summary>Checks a codec handed to an encoder or decoder, and returns it.</summary>
    public static IGobCodec CheckCodec(IGobCodec? codec, string paramName)
    {
        if (codec is null)
            throw new ArgumentNullException(paramName, "A codec cannot be null.");
        if (!IsValid(codec.MarshalerType))
            throw new ArgumentException(
                $"The codec {codec.GetType().Name} has marshaler type \"{codec.MarshalerType}\"; " +
                "it must be \"gob\", \"binary\" or \"text\".", paramName);
        if (codec.ValueType is null)
            throw new ArgumentException($"The codec {codec.GetType().Name} has no value type.", paramName);
        return codec;
    }
}

// ── GobFieldType hierarchy ────────────────────────────────────────────────────

public abstract class GobFieldType
{
    // Singleton bootstrap types
    public static readonly GobFieldType Bool = new PrimitiveType("Bool", BootstrapTypeIds.Bool);
    public static readonly GobFieldType Int = new PrimitiveType("Int", BootstrapTypeIds.Int);
    public static readonly GobFieldType UInt = new PrimitiveType("UInt", BootstrapTypeIds.UInt);
    public static readonly GobFieldType Float = new PrimitiveType("Float", BootstrapTypeIds.Float);
    public static readonly GobFieldType Bytes = new PrimitiveType("Bytes", BootstrapTypeIds.Bytes);
    public static readonly GobFieldType String = new PrimitiveType("String", BootstrapTypeIds.String);
    public static readonly GobFieldType Complex = new PrimitiveType("Complex", BootstrapTypeIds.Complex);
    public static readonly GobFieldType Interface = new PrimitiveType("Interface", BootstrapTypeIds.Interface);

    /// <summary>
    /// Go's <c>time.Duration</c>, int64 nanoseconds, as a <see cref="TimeSpan"/>. A
    /// TimeSpan goes out as its exact count of nanoseconds; one past Go's range (about
    /// ±292 years) throws <see cref="GobEncodeException"/>. Nanoseconds decode truncated
    /// toward zero to 100 ns ticks, as Go's <c>Duration.Truncate</c> does: -1,500 ns is
    /// -1.5 µs, and -150 ns is -100 ns.
    /// </summary>
    public static readonly GobFieldType Duration = new SemanticIntType<TimeSpan>(
        ns => TimeSpan.FromTicks(ns / 100),
        DurationNanoseconds,
        TimeSpan.Zero);

    internal static long DurationNanoseconds(TimeSpan ts) =>
        ts.Ticks is >= long.MinValue / 100 and <= long.MaxValue / 100
            ? ts.Ticks * 100
            : throw new GobEncodeException(
                $"The TimeSpan {ts} is out of the range of Go's time.Duration, int64 nanoseconds: about ±292 years " +
                $"({TimeSpan.FromTicks(long.MinValue / 100)} to {TimeSpan.FromTicks(long.MaxValue / 100)}).");

    // Composite factories
    public static GobFieldType SliceOf(GobFieldType elem) =>
        new SliceType(new ElemType(Checked(elem, nameof(elem))));

    public static GobFieldType MapOf(GobFieldType key, GobFieldType value) =>
        new MapType(new ElemType(Checked(key, nameof(key))), new ElemType(Checked(value, nameof(value))));

    public static GobFieldType ArrayOf(GobFieldType elem, int length) =>
        new ArrayType(new ElemType(Checked(elem, nameof(elem))), CheckedLength(length));

    /// <summary>
    /// A slice whose element type is given by a function, called once, the first time
    /// the element type is needed. This is how a slice type that contains itself is
    /// written, as Go's <c>type S []S</c>:
    /// <c>static readonly GobFieldType S = GobFieldType.SliceOf(() => S);</c>.
    /// The function may return null, as the compiler thinks <c>S</c> might be inside its
    /// own initializer, so that line compiles without a nullable warning; a null result
    /// throws <see cref="InvalidOperationException"/> when the element type is needed.
    /// </summary>
    public static GobFieldType SliceOf(Func<GobFieldType?> elem) =>
        new SliceType(new ElemType(Checked(elem, nameof(elem))));

    /// <summary>
    /// A map whose value type is given by a function, called once, the first time the
    /// value type is needed: Go's <c>type M map[string]M</c> is
    /// <c>static readonly GobFieldType M = GobFieldType.MapOf(GobFieldType.String, () => M);</c>.
    /// The key type is given at once: a Go map key cannot be a map or a slice.
    /// </summary>
    public static GobFieldType MapOf(GobFieldType key, Func<GobFieldType?> value) =>
        new MapType(new ElemType(Checked(key, nameof(key))), new ElemType(Checked(value, nameof(value))));

    /// <summary>
    /// An array whose element type is given by a function, called once, the first time
    /// the element type is needed: Go's <c>type A [2][]A</c> is
    /// <c>static readonly GobFieldType A = GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2);</c>
    /// (the <c>!</c> because the compiler takes <c>A</c> to be possibly null in its own initializer).
    /// </summary>
    public static GobFieldType ArrayOf(Func<GobFieldType?> elem, int length) =>
        new ArrayType(new ElemType(Checked(elem, nameof(elem))), CheckedLength(length));

    private static T Checked<T>(T value, string paramName) where T : class =>
        value ?? throw new ArgumentNullException(paramName);

    private static int CheckedLength(int length) => length >= 0
        ? length
        : throw new ArgumentOutOfRangeException(nameof(length), length, "An array's length cannot be negative.");

    public static GobFieldType StructOf(GobSchema schema) =>
        new StructType(schema);

    public static GobFieldType Marshaler(string goTypeName, string marshalerKind) =>
        new MarshalerFieldType(goTypeName, marshalerKind);

    public static GobFieldType SemanticInt<T>(Func<long, T> decode, Func<T, long> encode, T zero) =>
        new SemanticIntType<T>(decode, encode, zero);

    public static GobFieldType SemanticUInt<T>(Func<ulong, T> decode, Func<T, ulong> encode, T zero) =>
        new SemanticUIntType<T>(decode, encode, zero);

    public static GobFieldType SemanticString<T>(Func<string, T> decode, Func<T, string> encode, T zero) =>
        new SemanticStringType<T>(decode, encode, zero);

    public static GobFieldType SemanticFloat<T>(Func<double, T> decode, Func<T, double> encode, T zero) =>
        new SemanticFloatType<T>(decode, encode, zero);

    // Internal helpers
    internal static GobFieldType FromBootstrapId(int id) => id switch
    {
        BootstrapTypeIds.Bool => Bool,
        BootstrapTypeIds.Int => Int,
        BootstrapTypeIds.UInt => UInt,
        BootstrapTypeIds.Float => Float,
        BootstrapTypeIds.Bytes => Bytes,
        BootstrapTypeIds.String => String,
        BootstrapTypeIds.Complex => Complex,
        BootstrapTypeIds.Interface => Interface,
        _ => throw new GobDecodeException($"Unknown bootstrap type ID {id}.")
    };

    internal static bool IsBootstrap(int id) => id is >= 1 and <= 23;
}

internal sealed class MarshalerFieldType(string goTypeName, string marshalerKind) : GobFieldType
{
    internal string GoTypeName { get; } = goTypeName;
    internal string MarshalerKind { get; } = marshalerKind;
}

internal sealed class PrimitiveType(string name, int bootstrapId) : GobFieldType
{
    internal string Name { get; } = name;
    internal int BootstrapId { get; } = bootstrapId;
}

internal sealed class SliceType(ElemType elem) : GobFieldType
{
    internal GobFieldType Elem => elem.Value;
}

internal sealed class MapType(ElemType key, ElemType value) : GobFieldType
{
    internal GobFieldType Key => key.Value;
    internal GobFieldType Value => value.Value;
}

internal sealed class ArrayType(ElemType elem, int length) : GobFieldType
{
    internal GobFieldType Elem => elem.Value;
    internal int Length { get; } = length;
}

/// <summary>
/// A collection's element (or key, or value) type: given at once, or by a function
/// called once, under a lock, the first time it is needed. A function lets a
/// descriptor refer to itself (Go's <c>type S []S</c>), which an immutable descriptor
/// given its element at construction cannot.
/// </summary>
internal sealed class ElemType
{
    private GobFieldType? _value;
    private Func<GobFieldType?>? _factory;
    private bool _resolving;

    public ElemType(GobFieldType value) => _value = value;

    public ElemType(Func<GobFieldType?> factory) => _factory = factory;

    public GobFieldType Value
    {
        get
        {
            if (Volatile.Read(ref _value) is { } known) return known;
            lock (this)
            {
                if (_value is not null) return _value;
                if (_resolving)
                    throw new InvalidOperationException(
                        "A lazy element type's function asked for its own result. It may refer to the " +
                        "descriptor it belongs to (SliceOf(() => S)), but not to that descriptor's element.");
                _resolving = true;
                try
                {
                    var produced = _factory!()
                        ?? throw new InvalidOperationException(
                            "A lazy element type's function returned null: it ran before the descriptor it " +
                            "refers to was assigned. Assign that descriptor before the element type is needed.");
                    _factory = null;
                    Volatile.Write(ref _value, produced);
                    return produced;
                }
                finally
                {
                    _resolving = false;
                }
            }
        }
    }
}

internal sealed class StructType(GobSchema schema) : GobFieldType
{
    internal GobSchema Schema { get; } = schema;
}

internal interface ISemanticGobFieldType
{
    int WireBootstrapId { get; }
    void WriteValue(GobWriter writer, object? value);
}

internal sealed class SemanticIntType<T>(Func<long, T> decode, Func<T, long> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(long v) => decode(v);
    internal long Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.Int;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteInt(v switch { null => 0L, T t => encode(t), _ => throw EncodeValues.SemanticMismatch("int", typeof(T), v) });
}

internal sealed class SemanticUIntType<T>(Func<ulong, T> decode, Func<T, ulong> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(ulong v) => decode(v);
    internal ulong Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.UInt;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteUInt(v switch { null => 0UL, T t => encode(t), _ => throw EncodeValues.SemanticMismatch("uint", typeof(T), v) });
}

internal sealed class SemanticStringType<T>(Func<string, T> decode, Func<T, string> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(string v) => decode(v);
    internal string Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.String;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteString(v switch { null => "", T t => encode(t), _ => throw EncodeValues.SemanticMismatch("string", typeof(T), v) });
}

internal sealed class SemanticFloatType<T>(Func<double, T> decode, Func<T, double> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(double v) => decode(v);
    internal double Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.Float;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteFloat(v switch { null => 0.0, T t => encode(t), _ => throw EncodeValues.SemanticMismatch("float", typeof(T), v) });
}

// ── Attributes ────────────────────────────────────────────────────────────────

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class GobStructAttribute(string goTypeName) : Attribute
{
    public string GoTypeName { get; } = goTypeName;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class GobFieldAttribute : Attribute
{
    public string? Name { get; init; }
    public int Order { get; init; }
    public bool Ignore { get; init; }
}

/// <summary>
/// Implemented by the source generator on every <c>partial</c> <c>[GobStruct]</c>
/// type: the schema it built at compile time from the type's declaration.
/// </summary>
public interface IGobStructGenerated
{
    static abstract GobSchema Schema { get; }
}

internal static class GobFieldTypeHelper
{
    /// <summary>
    /// The properties of a <c>[GobStruct]</c> type that go on the wire, in wire order,
    /// each with its Go field name: public instance properties, inherited ones included,
    /// whose getter the type can call, less indexers and those marked
    /// <c>[GobField(Ignore = true)]</c>. Ordered by <c>[GobField(Order = N)]</c> when
    /// given (all or none, across the whole hierarchy), else base-most class first, then
    /// each derived level, each level in declaration order. An override takes its base
    /// property's place, read through the most derived accessor, with the
    /// <c>[GobField]</c> it inherits; two properties with one wire name (a <c>new</c>
    /// property hiding an inherited one) are an error. The source generator orders them
    /// the same way.
    /// </summary>
    [RequiresUnreferencedCode(GobReflection.RequiresUnreferencedCodeMessage)]
    internal static IReadOnlyList<(string Name, PropertyInfo Property)> GobProperties(Type t)
    {
        var levels = new List<Type>();
        for (var level = t; level is not null && level != typeof(object) && level != typeof(ValueType); level = level.BaseType)
            levels.Add(level);
        levels.Reverse(); // base-most first

        // As t sees them: an inherited private accessor is not visible, and an override
        // is listed once, as declared by the most derived class.
        var props = new List<(PropertyInfo Property, GobFieldAttribute? Field, int Level, int Token)>();
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0) continue; // an indexer is not a field
            if (!Accessible(p.GetMethod, t)) continue;       // nor is a property t cannot read
            var field = p.GetCustomAttribute<GobFieldAttribute>(); // inherited by an override
            if (field?.Ignore == true) continue;
            // Where the property was first declared: an override goes in its base's place.
            var root = p.GetMethod!.GetBaseDefinition();
            var rootType = root.DeclaringType!;
            var declared = rootType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .FirstOrDefault(d => d.Name == p.Name && d.GetIndexParameters().Length == 0) ?? p;
            int index = levels.FindIndex(l => l == rootType);
            props.Add((p, field, index < 0 ? levels.Count : index, declared.MetadataToken));
        }

        bool anyHaveOrder = props.Any(p => (p.Field?.Order ?? 0) > 0);
        bool someHaveOrder = anyHaveOrder && props.Any(p => (p.Field?.Order ?? 0) == 0);
        if (someHaveOrder)
            throw new GobEncodeException($"Mixed [GobField(Order=N)] usage on {t.Name}: all or none must specify Order.");

        var ordered = anyHaveOrder
            ? props.OrderBy(p => p.Field!.Order)
            : props.OrderBy(p => p.Level).ThenBy(p => p.Token);
        var result = ordered.Select(p => (Name: p.Field?.Name ?? p.Property.Name, p.Property)).ToArray();

        var seen = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var (name, prop) in result)
        {
            if (seen.TryGetValue(name, out var first))
                throw new GobEncodeException(
                    $"[GobStruct] type {t.Name} has two properties with the wire name \"{name}\": " +
                    $"{prop.DeclaringType!.Name}.{prop.Name} and {first.DeclaringType!.Name}.{first.Name}, one hiding the other. " +
                    "A Go struct has one field of each name: rename one with [GobField(Name = ...)], or leave one out " +
                    "with [GobField(Ignore = true)].");
            seen[name] = prop;
        }
        return result;
    }

    /// <summary>Whether the decoder may set the property: its setter exists and <paramref name="t"/> can call it.</summary>
    internal static bool Settable(PropertyInfo p, Type t) => Accessible(p.SetMethod, t);

    // Whether t's own code could call the accessor: a private one only if t declares it,
    // an internal one only from t's assembly, as the source generator's code can.
    private static bool Accessible(MethodInfo? accessor, Type t) => accessor is not null
        && (accessor.IsPublic || accessor.IsFamily || accessor.IsFamilyOrAssembly
            || ((accessor.IsAssembly || accessor.IsFamilyAndAssembly) && accessor.DeclaringType!.Assembly == t.Assembly)
            || (accessor.IsPrivate && accessor.DeclaringType == t));

    internal static GobFieldType FromCSharpType(Type t) => FromCSharpType(t, null);

    /// <summary>
    /// Maps a C# type to its gob field type. <paramref name="derived"/> holds the
    /// schemas of the <c>[GobStruct]</c> types already derived, or being derived, by
    /// the enclosing <see cref="GobSchema.Derive"/>; null outside one, where a
    /// <c>[GobStruct]</c> type's schema is <see cref="GobSchema.For(Type)"/>'s.
    /// </summary>
    internal static GobFieldType FromCSharpType(Type t, Dictionary<Type, GobSchema>? derived)
    {
        if (t == typeof(bool)) return GobFieldType.Bool;
        if (t == typeof(long) || t == typeof(int) || t == typeof(short) || t == typeof(sbyte))
            return GobFieldType.Int;
        if (t == typeof(ulong) || t == typeof(uint) || t == typeof(ushort) || t == typeof(byte))
            return GobFieldType.UInt;
        if (t == typeof(double) || t == typeof(float)) return GobFieldType.Float;
        if (t == typeof(string)) return GobFieldType.String;
        if (t == typeof(byte[])) return GobFieldType.Bytes;
        if (t == typeof(Complex)) return GobFieldType.Complex;
        if (t == typeof(TimeSpan)) return GobFieldType.Duration;
        if (t == typeof(DateTimeOffset)) return GobFieldType.Marshaler("Time", "gob");
        if (t == typeof(Guid)) return GobFieldType.Marshaler("UUID", "binary");
        if (t == typeof(object)) return GobFieldType.Interface;
        if (t == typeof(BigInteger))
            throw new GobEncodeException("BigInteger is not supported as a gob field type.");

        if (t.IsArray && t.GetElementType() != null)
            return GobFieldType.SliceOf(FromCSharpType(t.GetElementType()!, derived));

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            // Go's []uint8 is []byte, which always travels as the bytes type.
            if ((def == typeof(List<>) || def == typeof(IList<>)) && args[0] == typeof(byte))
                return GobFieldType.Bytes;
            if (def == typeof(List<>) || def == typeof(IList<>))
                return GobFieldType.SliceOf(FromCSharpType(args[0], derived));
            if (def == typeof(Dictionary<,>))
                return GobFieldType.MapOf(FromCSharpType(args[0], derived), FromCSharpType(args[1], derived));
        }

        if (GobGenerated.TryGet(t, out var entry))
            return GobFieldType.StructOf(entry.Schema);

        if (t.GetCustomAttribute<GobStructAttribute>() != null)
        {
            if (!GobReflection.IsEnabled || GobReflection.OffForThisThread)
                throw GobReflection.EncodeDisabled(t, "describe");
            return GobFieldType.StructOf(derived is null ? GobSchema.For(t) : GobSchema.Derive(t, derived));
        }

        throw new GobEncodeException($"Unsupported type for gob encoding: {t.FullName}");
    }
}
