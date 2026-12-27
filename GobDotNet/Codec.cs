using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace GobDotNet;

/// <summary>
/// Low-level writer for gob primitive types. Not thread-safe; callers must synchronize.
/// </summary>
internal sealed class GobWriter(Stream stream)
{
    private readonly byte[] _buf = new byte[9];

    /// <summary>The stream written to.</summary>
    public Stream BaseStream => stream;

    public void WriteUInt(ulong value)
    {
        if (value <= 0x7F)
        {
            _buf[0] = (byte)value;
            stream.Write(_buf, 0, 1);
            return;
        }

        // Count minimal bytes needed to represent value in big-endian.
        int n = 0;
        ulong tmp = value;
        while (tmp > 0)
        {
            n++;
            tmp >>= 8;
        }

        _buf[0] = (byte)(256 - n);
        for (int i = n; i >= 1; i--)
        {
            _buf[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
        stream.Write(_buf, 0, n + 1);
    }

    public void WriteInt(long value)
    {
        // Zigzag encode: negative → (~i<<1)|1, non-negative → i<<1
        ulong u = value < 0 ? ((ulong)(~value) << 1) | 1UL : (ulong)value << 1;
        WriteUInt(u);
    }

    public void WriteFloat(double value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        // Byte-reverse the 8-byte IEEE 754 representation, then encode as uint.
        ulong reversed = BinaryPrimitives.ReverseEndianness(bits);
        WriteUInt(reversed);
    }

    public void WriteComplex(Complex value)
    {
        WriteFloat(value.Real);
        WriteFloat(value.Imaginary);
    }

    public void WriteBool(bool value)
    {
        WriteUInt(value ? 1UL : 0UL);
    }

    // Throws for a lone surrogate, where Encoding.UTF8 would write U+FFFD in its place.
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Writes a string as UTF-8. A lone surrogate, which UTF-8 cannot encode, throws
    /// <see cref="GobEncodeException"/>: the encoder never changes a string silently.
    /// </summary>
    public void WriteString(string value)
    {
        byte[] bytes;
        try
        {
            bytes = StrictUtf8.GetBytes(value);
        }
        catch (EncoderFallbackException ex)
        {
            char unit = ex.CharUnknown != default ? ex.CharUnknown : ex.CharUnknownHigh != default ? ex.CharUnknownHigh : ex.CharUnknownLow;
            throw new GobEncodeException(
                $"A string of {value.Length} UTF-16 units has a lone surrogate, U+{(int)unit:X4} at index {ex.Index}, " +
                "which UTF-8 cannot encode; Go would read U+FFFD in its place. Pair it, or remove it.");
        }
        WriteUInt((ulong)bytes.Length);
        if (bytes.Length > 0)
            stream.Write(bytes, 0, bytes.Length);
    }

    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        WriteUInt((ulong)value.Length);
        if (value.Length > 0)
            stream.Write(value);
    }

    public void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0)
            stream.Write(bytes);
    }
}

/// <summary>
/// Low-level reader for gob primitive types. Not thread-safe; callers must synchronize.
/// Throws <see cref="EndOfStreamException"/> when the stream is exhausted.
/// The decoder uses it only for message framing (<see cref="TryReadUInt"/> and
/// <see cref="ReadMessageBody"/>); message bodies are read through <see cref="GobBuffer"/>.
/// </summary>
internal sealed class GobReader(Stream stream)
{
    // Message bodies longer than this are read a chunk at a time, so a forged
    // length costs only as much memory as the stream actually delivers.
    internal const int MessageChunkSize = 1 << 20;

    private readonly byte[] _buf = new byte[8];

    private byte ReadByte()
    {
        int b = stream.ReadByte();
        if (b == -1) throw new EndOfStreamException("Unexpected end of gob stream.");
        return (byte)b;
    }

    public ulong ReadUInt()
    {
        byte b = ReadByte();
        if (b <= 0x7F)
            return b;

        int n = 256 - b;
        if (n > 8) throw new GobDecodeException($"Oversized uint length byte: {b}");

        ulong result = 0;
        for (int i = 0; i < n; i++)
        {
            result = (result << 8) | ReadByte();
        }
        return result;
    }

    public long ReadInt()
    {
        ulong u = ReadUInt();
        // Reverse zigzag: odd → negative, even → non-negative
        if ((u & 1) != 0)
            return ~(long)(u >> 1);
        return (long)(u >> 1);
    }

    public double ReadFloat()
    {
        ulong reversed = ReadUInt();
        // Byte-reverse back to standard IEEE 754 layout.
        ulong bits = BinaryPrimitives.ReverseEndianness(reversed);
        return BitConverter.UInt64BitsToDouble(bits);
    }

    public Complex ReadComplex()
    {
        double real = ReadFloat();
        double imaginary = ReadFloat();
        return new Complex(real, imaginary);
    }

    public bool ReadBool()
    {
        return ReadUInt() != 0;
    }

    public string ReadString()
    {
        ulong len = ReadUInt();
        if (len == 0) return string.Empty;
        byte[] bytes = ReadRaw(CheckedLength(len));
        return Encoding.UTF8.GetString(bytes);
    }

    public byte[] ReadBytes()
    {
        ulong len = ReadUInt();
        if (len == 0) return [];
        return ReadRaw(CheckedLength(len));
    }

    // A length that does not fit in an int must not wrap to a small or negative one.
    private static int CheckedLength(ulong len) => len <= int.MaxValue
        ? (int)len
        : throw new GobDecodeException($"Length {len} is too large.");

    /// <summary>
    /// Reads a uint that starts a new item, such as a message length. Returns false
    /// at a clean end of stream, before the item's first byte. A stream that ends
    /// inside the uint is truncated: that throws <see cref="GobDecodeException"/>,
    /// not <see cref="EndOfStreamException"/>.
    /// </summary>
    public bool TryReadUInt(out ulong value)
    {
        value = 0;
        int first = stream.ReadByte();
        if (first == -1) return false;
        if (first <= 0x7F)
        {
            value = (ulong)first;
            return true;
        }

        int n = 256 - first;
        if (n > 8) throw new GobDecodeException($"Oversized uint length byte: {first}");
        for (int i = 0; i < n; i++)
        {
            int b = stream.ReadByte();
            if (b == -1)
                throw new GobDecodeException("Unexpected end of gob stream inside a message length.");
            value = (value << 8) | (byte)b;
        }
        return true;
    }

    /// <summary>
    /// Reads a message body of <paramref name="length"/> bytes. Bodies over
    /// <see cref="MessageChunkSize"/> are read in chunks, growing the buffer as data
    /// arrives, so a length the stream does not back allocates little. A stream that
    /// ends early is truncated and throws <see cref="GobDecodeException"/>.
    /// </summary>
    public byte[] ReadMessageBody(int length)
    {
        byte[] body = new byte[Math.Min(length, MessageChunkSize)];
        int filled = 0;
        while (filled < length)
        {
            if (filled == body.Length)
                Array.Resize(ref body, (int)Math.Min(2L * body.Length, length));
            int got = stream.Read(body, filled, body.Length - filled);
            if (got == 0)
                throw new GobDecodeException(
                    $"Unexpected end of gob stream: message of {length} bytes is truncated after {filled}.");
            filled += got;
        }
        return body;
    }

    public byte[] ReadRaw(int n)
    {
        if (n == 0) return [];
        byte[] buf = new byte[n];
        int read = 0;
        while (read < n)
        {
            int got = stream.Read(buf, read, n - read);
            if (got == 0) throw new EndOfStreamException("Unexpected end of gob stream.");
            read += got;
        }
        return buf;
    }
}

/// <summary>
/// Cursor over the body of the message being decoded, the counterpart of
/// encoding/gob's decoder buffer. A value can span messages (an interface whose
/// concrete type is new continues in a later message), so the decoder keeps one
/// buffer and <see cref="Load"/>s each message into it as it arrives.
/// Reading past the end of the body is corrupt data, not the end of the stream, so it
/// throws <see cref="GobDecodeException"/>; <see cref="EndOfStreamException"/> is
/// reserved for a clean end between values. Not thread-safe; callers must synchronize.
/// </summary>
internal sealed class GobBuffer
{
    private byte[] _data;
    private int _pos;

    public GobBuffer() : this([]) { }

    public GobBuffer(byte[] data) => _data = data;

    /// <summary>
    /// How <see cref="ReadString"/> treats bytes that are not valid UTF-8: a Go string
    /// may hold any bytes, and a .NET string cannot.
    /// </summary>
    public GobStringErrors StringErrors { get; set; } = GobStringErrors.Strict;

    /// <summary>Bytes left in the current message.</summary>
    public int Remaining => _data.Length - _pos;

    public bool IsEmpty => _pos >= _data.Length;

    /// <summary>Replaces the contents with the body of the next message.</summary>
    public void Load(byte[] data)
    {
        _data = data;
        _pos = 0;
    }

    /// <summary>Discards whatever is left of the current message.</summary>
    public void Clear() => Load([]);

    public ulong ReadUInt()
    {
        if (_pos >= _data.Length)
            throw new GobDecodeException("Gob message ended in the middle of a value.");
        byte b = _data[_pos++];
        if (b <= 0x7F) return b;

        int n = 256 - b;
        if (n > 8) throw new GobDecodeException($"Oversized uint length byte: {b}");
        if (n > Remaining)
            throw new GobDecodeException($"Gob message ended inside a {n}-byte uint.");
        ulong result = 0;
        for (int i = 0; i < n; i++)
            result = (result << 8) | _data[_pos++];
        return result;
    }

    public long ReadInt()
    {
        ulong u = ReadUInt();
        // Reverse zigzag: odd → negative, even → non-negative
        if ((u & 1) != 0)
            return ~(long)(u >> 1);
        return (long)(u >> 1);
    }

    /// <summary>
    /// Reads a type ID. Gob type IDs are int32; anything outside that range is corrupt
    /// and must not be truncated into a valid ID. int.MinValue is rejected too, since
    /// its negation (a definition's ID) overflows.
    /// </summary>
    public int ReadTypeId()
    {
        long id = ReadInt();
        if (id is < -int.MaxValue or > int.MaxValue)
            throw new GobDecodeException($"Type ID {id} is out of range.");
        return (int)id;
    }

    public double ReadFloat()
    {
        ulong reversed = ReadUInt();
        // Byte-reverse back to standard IEEE 754 layout.
        ulong bits = BinaryPrimitives.ReverseEndianness(reversed);
        return BitConverter.UInt64BitsToDouble(bits);
    }

    public Complex ReadComplex()
    {
        double real = ReadFloat();
        double imaginary = ReadFloat();
        return new Complex(real, imaginary);
    }

    public bool ReadBool() => ReadUInt() != 0;

    public string ReadString() => ReadString(ReadLength("string"));

    /// <summary>
    /// Reads a string of <paramref name="length"/> bytes whose length prefix the caller
    /// has read and checked, such as an interface value's type name.
    /// </summary>
    public string ReadString(ulong length, string what)
    {
        if (length > (ulong)Remaining)
            throw new GobDecodeException($"{what} of {length} bytes overruns the {Remaining} bytes left in the message.");
        return ReadString((int)length);
    }

    private string ReadString(int len)
    {
        if (len == 0) return string.Empty;
        var bytes = _data.AsSpan(_pos, len);
        if (StringErrors == GobStringErrors.Strict && !System.Text.Unicode.Utf8.IsValid(bytes))
            throw new GobDecodeException(
                $"A gob string of {len} bytes is not valid UTF-8. Go strings may hold any bytes; to decode " +
                $"them with U+FFFD in place of each invalid sequence, set {nameof(GobDecoder)}." +
                $"{nameof(GobDecoder.StringErrors)} to {nameof(GobStringErrors)}.{nameof(GobStringErrors.Replace)}.");
        string s = Encoding.UTF8.GetString(bytes);
        _pos += len;
        return s;
    }

    public byte[] ReadBytes()
    {
        int len = ReadLength("byte slice");
        if (len == 0) return [];
        byte[] bytes = _data.AsSpan(_pos, len).ToArray();
        _pos += len;
        return bytes;
    }

    /// <summary>Skips <paramref name="n"/> bytes, which must lie within the message.</summary>
    public void Skip(ulong n, string what)
    {
        if (n > (ulong)Remaining)
            throw new GobDecodeException($"{what} of {n} bytes overruns the {Remaining} bytes left in the message.");
        _pos += (int)n;
    }

    // A string or byte-slice length must fit in what is left of the message, which also
    // keeps it from driving an allocation larger than the input.
    private int ReadLength(string what)
    {
        ulong len = ReadUInt();
        if (len > (ulong)Remaining)
            throw new GobDecodeException($"Length {len} of {what} overruns the {Remaining} bytes left in the message.");
        return (int)len;
    }
}
