using System.Collections;
using System.Numerics;
using System.Reflection;

namespace GobDotNet;

/// <summary>
/// A decoded gob struct with no registered C# type. Immutable, thread-safe.
/// </summary>
public sealed class GobObject : IReadOnlyDictionary<string, object?>
{
    private readonly IReadOnlyList<KeyValuePair<string, object?>> _fields;
    private readonly Dictionary<string, object?> _index;

    public string GobType { get; }
    public GobSchema Schema { get; }

    public GobObject(string gobType, GobSchema schema, IEnumerable<KeyValuePair<string, object?>> fields)
    {
        ArgumentNullException.ThrowIfNull(gobType);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(fields);
        GobType = gobType;
        Schema = schema;
        _fields = fields.ToList();
        _index = new Dictionary<string, object?>(_fields.Count);
        foreach (var kv in _fields)
            _index[kv.Key] = kv.Value;
    }

    public object? this[string key] => _index[key];
    public bool TryGetValue(string key, out object? value) => _index.TryGetValue(key, out value);
    public bool ContainsKey(string key) => _index.ContainsKey(key);
    public IEnumerable<string> Keys => _index.Keys;
    public IEnumerable<object?> Values => _index.Values;
    public int Count => _fields.Count;

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _fields.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _fields.GetEnumerator();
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

    public static GobSchema For<T>() where T : class
    {
        // Source generator path: use the __GobSchema field emitted at compile time.
        if (typeof(IGobStructGenerated).IsAssignableFrom(typeof(T)))
        {
            var field = typeof(T).GetField("__GobSchema",
                BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (field?.GetValue(null) is GobSchema generated)
                return generated;
        }
        return For(typeof(T));
    }

    public static GobSchema For(Type t)
    {
        ArgumentNullException.ThrowIfNull(t);
        var attr = t.GetCustomAttribute<GobStructAttribute>()
            ?? throw new GobEncodeException($"Type {t.Name} is not decorated with [GobStruct].");

        var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<GobFieldAttribute>()?.Ignore != true)
            .ToArray();

        bool anyHaveOrder = props.Any(p => (p.GetCustomAttribute<GobFieldAttribute>()?.Order ?? 0) > 0);
        bool someHaveOrder = anyHaveOrder && props.Any(p => (p.GetCustomAttribute<GobFieldAttribute>()?.Order ?? 0) == 0);
        if (someHaveOrder)
            throw new GobEncodeException($"Mixed [GobField(Order=N)] usage on {t.Name}: all or none must specify Order.");

        var ordered = anyHaveOrder
            ? props.OrderBy(p => p.GetCustomAttribute<GobFieldAttribute>()?.Order ?? 0)
            : props.OrderBy(p => p.MetadataToken);

        var fields = ordered.Select(p =>
        {
            string name = p.GetCustomAttribute<GobFieldAttribute>()?.Name ?? p.Name;
            GobFieldType type = GobFieldTypeHelper.FromCSharpType(p.PropertyType);
            return (name, type);
        }).ToArray();

        return new GobSchema(attr.GoTypeName, fields);
    }
}

/// <summary>
/// Opaque bytes for a Go type implementing GobEncoder, BinaryMarshaler, or TextMarshaler
/// when no C# codec is registered.
/// </summary>
public sealed class GobEncoded
{
    public string TypeName { get; }
    public byte[] Data { get; }

    public GobEncoded(string typeName, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        ArgumentNullException.ThrowIfNull(data);
        TypeName = typeName;
        Data = data;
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

    // Semantic: Go's time.Duration is int64 nanoseconds → TimeSpan
    public static readonly GobFieldType Duration = new SemanticIntType<TimeSpan>(
        ns => TimeSpan.FromTicks(ns / 100),
        ts => ts.Ticks * 100,
        TimeSpan.Zero);

    // Composite factories
    public static GobFieldType SliceOf(GobFieldType elem) =>
        new SliceType(elem);

    public static GobFieldType MapOf(GobFieldType key, GobFieldType value) =>
        new MapType(key, value);

    public static GobFieldType ArrayOf(GobFieldType elem, int length) =>
        new ArrayType(elem, length);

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

internal sealed class SliceType(GobFieldType elem) : GobFieldType
{
    internal GobFieldType Elem { get; } = elem;
}

internal sealed class MapType(GobFieldType key, GobFieldType value) : GobFieldType
{
    internal GobFieldType Key { get; } = key;
    internal GobFieldType Value { get; } = value;
}

internal sealed class ArrayType(GobFieldType elem, int length) : GobFieldType
{
    internal GobFieldType Elem { get; } = elem;
    internal int Length { get; } = length;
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
        w.WriteInt(v == null ? 0L : encode((T)v));
}

internal sealed class SemanticUIntType<T>(Func<ulong, T> decode, Func<T, ulong> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(ulong v) => decode(v);
    internal ulong Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.UInt;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteUInt(v == null ? 0UL : encode((T)v));
}

internal sealed class SemanticStringType<T>(Func<string, T> decode, Func<T, string> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(string v) => decode(v);
    internal string Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.String;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteString(v == null ? "" : encode((T)v));
}

internal sealed class SemanticFloatType<T>(Func<double, T> decode, Func<T, double> encode, T zero)
    : GobFieldType, ISemanticGobFieldType
{
    internal T Decode(double v) => decode(v);
    internal double Encode(T v) => encode(v);
    internal T Zero { get; } = zero;
    int ISemanticGobFieldType.WireBootstrapId => BootstrapTypeIds.Float;
    void ISemanticGobFieldType.WriteValue(GobWriter w, object? v) =>
        w.WriteFloat(v == null ? 0.0 : encode((T)v));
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

/// <summary>Receives field writes from <see cref="IGobStructGenerated.WriteFields"/>.</summary>
public interface IGobFieldWriter
{
    void WriteField(string name, GobFieldType type, object? value);
}

/// <summary>Marker interface implemented by source-generator output.</summary>
public interface IGobStructGenerated
{
    static abstract GobSchema Schema { get; }
    static abstract object CreateFromFields(IReadOnlyDictionary<string, object?> fields);
    static abstract void WriteFields(object value, IGobFieldWriter writer);
}

internal static class GobFieldTypeHelper
{
    internal static GobFieldType FromCSharpType(Type t)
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
            return GobFieldType.SliceOf(FromCSharpType(t.GetElementType()!));

        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            if (def == typeof(List<>) || def == typeof(IList<>))
                return GobFieldType.SliceOf(FromCSharpType(args[0]));
            if (def == typeof(Dictionary<,>))
                return GobFieldType.MapOf(FromCSharpType(args[0]), FromCSharpType(args[1]));
        }

        if (t.GetCustomAttribute<GobStructAttribute>() != null)
            return GobFieldType.StructOf(GobSchema.For(t));

        throw new GobEncodeException($"Unsupported type for gob encoding: {t.FullName}");
    }
}
