namespace GobDotNet;

public interface IGobCodec
{
    /// <summary>"gob", "binary", or "text" — matches Go's marshaler interface.</summary>
    string MarshalerType { get; }
}

public interface IGobCodec<T> : IGobCodec
{
    T Decode(ReadOnlySpan<byte> data);
    byte[] Encode(T value);
}

/// <summary>
/// Internal helper that lets the decoder call Decode(byte[]) without needing to know T
/// or use reflection on a ReadOnlySpan&lt;byte&gt; parameter.
/// </summary>
internal interface ICodecObjectDecoder
{
    object? DecodeObject(byte[] data);
}

/// <summary>
/// Internal helper that lets the encoder call Encode(object) without needing to know T.
/// </summary>
internal interface ICodecObjectEncoder
{
    byte[] EncodeObject(object value);
}
