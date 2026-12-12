namespace GobDotNet;

/// <summary>
/// Converts the bytes of a Go marshaler type (<c>GobEncoder</c>, <c>BinaryMarshaler</c>
/// or <c>TextMarshaler</c>) to and from a .NET value. Implement
/// <see cref="IGobCodec{T}"/>, which supplies the boxed members below; they are what
/// the encoder and decoder call, whether the codec came through a constructor or
/// <c>RegisterCodec</c>.
/// </summary>
public interface IGobCodec
{
    /// <summary>"gob", "binary", or "text": which Go marshaler interface the type implements.</summary>
    string MarshalerType { get; }

    /// <summary>The .NET type the codec decodes to and encodes from.</summary>
    Type ValueType { get; }

    /// <summary>
    /// Decodes marshaled bytes. Throws for bytes the Go type would reject, and returns
    /// <see langword="null"/> for a well-formed value <see cref="ValueType"/> cannot
    /// represent, which the decoder then returns as the <see cref="GobEncoded"/> Go sent.
    /// </summary>
    object? DecodeObject(ReadOnlySpan<byte> data);

    /// <summary>Encodes a value of <see cref="ValueType"/>.</summary>
    byte[] EncodeObject(object value);
}

/// <summary>
/// A codec for a Go marshaler type whose values become <typeparamref name="T"/> in .NET.
/// Implement <see cref="Decode"/>, <see cref="Encode"/> and
/// <see cref="IGobCodec.MarshalerType"/>; the boxed <see cref="IGobCodec"/> members
/// call them.
/// </summary>
public interface IGobCodec<T> : IGobCodec
{
    T Decode(ReadOnlySpan<byte> data);
    byte[] Encode(T value);

    Type IGobCodec.ValueType => typeof(T);
    object? IGobCodec.DecodeObject(ReadOnlySpan<byte> data) => Decode(data);
    byte[] IGobCodec.EncodeObject(object value) => Encode((T)value);
}
