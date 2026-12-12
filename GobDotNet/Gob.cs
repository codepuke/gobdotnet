namespace GobDotNet;

/// <summary>
/// Convenience functions for one-shot gob encoding and decoding.
/// Thread-safe: each call uses a fresh encoder/decoder.
/// </summary>
public static class Gob
{
    public static byte[] Encode<T>(T value,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        var ms = new MemoryStream();
        var encoder = new GobEncoder(ms, codecs);
        encoder.Encode(value);
        return ms.ToArray();
    }

    public static byte[] Encode(IDictionary<string, object?> value, GobSchema schema,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(schema);
        var ms = new MemoryStream();
        var encoder = new GobEncoder(ms, codecs);
        encoder.Encode(value, schema);
        return ms.ToArray();
    }

    /// <summary>
    /// Encodes <paramref name="value"/> as a top-level value of the Go type
    /// <paramref name="type"/> describes; see <see cref="GobEncoder.Encode(object?, GobFieldType)"/>.
    /// </summary>
    public static byte[] Encode(object? value, GobFieldType type,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        var ms = new MemoryStream();
        var encoder = new GobEncoder(ms, codecs);
        encoder.Encode(value, type);
        return ms.ToArray();
    }

    /// <summary>
    /// Decodes the first value in <paramref name="data"/>. A string that is not valid
    /// UTF-8 throws <see cref="GobDecodeException"/> unless
    /// <paramref name="stringErrors"/> is <see cref="GobStringErrors.Replace"/>.
    /// <paramref name="zeroValueBudget"/> is <see cref="GobDecoder.ZeroValueBudget"/>,
    /// and <paramref name="wrapInterfaces"/> is <see cref="GobDecoder.WrapInterfaces"/>.
    /// </summary>
    public static object? Decode(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict,
        long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
        bool wrapInterfaces = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        return NewDecoder(data, codecs, stringErrors, zeroValueBudget, wrapInterfaces).Decode();
    }

    /// <inheritdoc cref="Decode(byte[], IReadOnlyDictionary{string, IGobCodec}?, GobStringErrors, long, bool)"/>
    public static T Decode<T>(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict,
        long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
        bool wrapInterfaces = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        return NewDecoder(data, codecs, stringErrors, zeroValueBudget, wrapInterfaces).Decode<T>();
    }

    private static GobDecoder NewDecoder(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs,
        GobStringErrors stringErrors, long zeroValueBudget, bool wrapInterfaces) =>
        new(new MemoryStream(data), codecs)
        {
            StringErrors = stringErrors, ZeroValueBudget = zeroValueBudget, WrapInterfaces = wrapInterfaces,
        };
}
