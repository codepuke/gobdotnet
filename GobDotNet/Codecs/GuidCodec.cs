namespace GobDotNet;

/// <summary>
/// Codec for Go UUID types that implement <c>encoding.BinaryMarshaler</c> with the standard
/// 16-byte RFC 4122 representation. Compatible with <c>github.com/google/uuid</c>,
/// <c>github.com/gofrs/uuid</c>, and <c>github.com/satori/go.uuid</c> without per-package
/// configuration — all three libraries produce the same 16-byte big-endian wire format, and
/// Go's gob transmits only the unqualified type name (<c>"UUID"</c>).
///
/// <para><b>Byte order:</b> Uses <see cref="Guid(ReadOnlySpan{byte}, bool)"/> with
/// <c>bigEndian: true</c> (.NET 8+) for direct RFC 4122 construction, avoiding manual
/// byte shuffling.</para>
/// </summary>
public sealed class GuidCodec : IGobCodec<Guid>, ICodecObjectDecoder, ICodecObjectEncoder
{
    public static readonly GuidCodec Instance = new();

    private GuidCodec() { }

    public string MarshalerType => "binary";

    public Guid Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length != 16)
            throw new GobDecodeException($"GuidCodec: expected 16 bytes, got {data.Length}.");
        return new Guid(data, bigEndian: true);
    }

    public byte[] Encode(Guid value)
    {
        var buf = new byte[16];
        value.TryWriteBytes(buf, bigEndian: true, out _);
        return buf;
    }

    object? ICodecObjectDecoder.DecodeObject(byte[] data) => Decode(data);
    byte[] ICodecObjectEncoder.EncodeObject(object value) => Encode((Guid)value);
}
