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

    public void WriteString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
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
/// </summary>
internal sealed class GobReader(Stream stream)
{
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
        byte[] bytes = ReadRaw((int)len);
        return Encoding.UTF8.GetString(bytes);
    }

    public byte[] ReadBytes()
    {
        ulong len = ReadUInt();
        if (len == 0) return [];
        return ReadRaw((int)len);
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
