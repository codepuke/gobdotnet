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
    /// Decodes the first value in <paramref name="data"/>. A string that is not valid
    /// UTF-8 throws <see cref="GobDecodeException"/> unless
    /// <paramref name="stringErrors"/> is <see cref="GobStringErrors.Replace"/>.
    /// </summary>
    public static object? Decode(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict)
    {
        ArgumentNullException.ThrowIfNull(data);
        var decoder = new GobDecoder(new MemoryStream(data), codecs) { StringErrors = stringErrors };
        return decoder.Decode();
    }

    /// <inheritdoc cref="Decode(byte[], IReadOnlyDictionary{string, IGobCodec}?, GobStringErrors)"/>
    public static T Decode<T>(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict)
    {
        ArgumentNullException.ThrowIfNull(data);
        var decoder = new GobDecoder(new MemoryStream(data), codecs) { StringErrors = stringErrors };
        return decoder.Decode<T>();
    }
}
