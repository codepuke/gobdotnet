using System.Numerics;
using GobDotNet;

namespace GobDotNet.Tests;

public class CodecTests
{
    // ── Helpers ──────────────────────────────────────────────────────────────

    private static byte[] WriteUInt(ulong v)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteUInt(v);
        return ms.ToArray();
    }

    private static ulong ReadUInt(byte[] data)
    {
        return new GobReader(new MemoryStream(data)).ReadUInt();
    }

    private static byte[] WriteInt(long v)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteInt(v);
        return ms.ToArray();
    }

    private static long ReadInt(byte[] data)
    {
        return new GobReader(new MemoryStream(data)).ReadInt();
    }

    private static byte[] WriteFloat(double v)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteFloat(v);
        return ms.ToArray();
    }

    private static double ReadFloat(byte[] data)
    {
        return new GobReader(new MemoryStream(data)).ReadFloat();
    }

    // ── UInt wire encoding ───────────────────────────────────────────────────

    [Fact]
    public void UInt_Zero_IsSingleZeroByte()
    {
        Assert.Equal([0x00], WriteUInt(0));
    }

    [Fact]
    public void UInt_127_IsSingleByte()
    {
        Assert.Equal([0x7F], WriteUInt(127));
    }

    [Fact]
    public void UInt_128_IsTwoBytes()
    {
        Assert.Equal([0xFF, 0x80], WriteUInt(128));
    }

    [Fact]
    public void UInt_255_IsTwoBytes()
    {
        Assert.Equal([0xFF, 0xFF], WriteUInt(255));
    }

    [Fact]
    public void UInt_256_IsThreeBytes()
    {
        Assert.Equal([0xFE, 0x01, 0x00], WriteUInt(256));
    }

    [Fact]
    public void UInt_65536_IsFourBytes()
    {
        Assert.Equal([0xFD, 0x01, 0x00, 0x00], WriteUInt(65536));
    }

    [Fact]
    public void UInt_UInt32Max_RoundTrips()
    {
        ulong v = uint.MaxValue;
        Assert.Equal(v, ReadUInt(WriteUInt(v)));
    }

    [Fact]
    public void UInt_Int64Max_RoundTrips()
    {
        ulong v = (ulong)long.MaxValue;
        Assert.Equal(v, ReadUInt(WriteUInt(v)));
    }

    [Fact]
    public void UInt_UInt64Max_RoundTrips()
    {
        ulong v = ulong.MaxValue;
        Assert.Equal(v, ReadUInt(WriteUInt(v)));
    }

    // ── Int wire encoding (zigzag) ───────────────────────────────────────────

    [Fact]
    public void Int_Zero_IsZeroByte()
    {
        Assert.Equal([0x00], WriteInt(0));
    }

    [Fact]
    public void Int_One_IsZigzagTwo()
    {
        Assert.Equal([0x02], WriteInt(1));
    }

    [Fact]
    public void Int_NegOne_IsZigzagOne()
    {
        Assert.Equal([0x01], WriteInt(-1));
    }

    [Fact]
    public void Int_128_Encodes()
    {
        // zigzag(128) = 256 → uint 256 = 0xFE 0x01 0x00
        Assert.Equal([0xFE, 0x01, 0x00], WriteInt(128));
    }

    [Fact]
    public void Int_Neg128_Encodes()
    {
        // zigzag(-128) = 255 → uint 255 = 0xFF 0xFF
        Assert.Equal([0xFF, 0xFF], WriteInt(-128));
    }

    [Fact]
    public void Int_MaxValue_RoundTrips()
    {
        Assert.Equal(long.MaxValue, ReadInt(WriteInt(long.MaxValue)));
    }

    [Fact]
    public void Int_MinValue_RoundTrips()
    {
        Assert.Equal(long.MinValue, ReadInt(WriteInt(long.MinValue)));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(127L)]
    [InlineData(-127L)]
    [InlineData(128L)]
    [InlineData(-128L)]
    [InlineData(255L)]
    [InlineData(-255L)]
    [InlineData(256L)]
    [InlineData(-256L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void Int_RoundTrips(long value)
    {
        Assert.Equal(value, ReadInt(WriteInt(value)));
    }

    // ── Float wire encoding (byte-reversed IEEE 754) ─────────────────────────

    [Fact]
    public void Float_Zero_IsZeroByte()
    {
        // 0.0 bits = 0x0000000000000000, reversed = 0, encoded as uint 0 → 0x00
        Assert.Equal([0x00], WriteFloat(0.0));
    }

    [Fact]
    public void Float_One_RoundTrips()
    {
        double v = 1.0;
        Assert.Equal(v, ReadFloat(WriteFloat(v)));
    }

    [Fact]
    public void Float_NegOne_RoundTrips()
    {
        double v = -1.0;
        Assert.Equal(v, ReadFloat(WriteFloat(v)));
    }

    [Fact]
    public void Float_NaN_RoundTrips()
    {
        double v = double.NaN;
        Assert.True(double.IsNaN(ReadFloat(WriteFloat(v))));
    }

    [Fact]
    public void Float_PositiveInfinity_RoundTrips()
    {
        double v = double.PositiveInfinity;
        Assert.Equal(v, ReadFloat(WriteFloat(v)));
    }

    [Fact]
    public void Float_NegativeInfinity_RoundTrips()
    {
        double v = double.NegativeInfinity;
        Assert.Equal(v, ReadFloat(WriteFloat(v)));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    [InlineData(3.14159265358979)]
    [InlineData(-2.71828182845905)]
    [InlineData(double.MaxValue)]
    [InlineData(double.MinValue)]
    [InlineData(double.Epsilon)]
    public void Float_RoundTrips(double value)
    {
        Assert.Equal(value, ReadFloat(WriteFloat(value)));
    }

    [Fact]
    public void Float_ByteReversal_IsNotStandardBigEndian()
    {
        // 1.0 in IEEE 754 big-endian: 3F F0 00 00 00 00 00 00
        // Byte-reversed: 00 00 00 00 00 00 F0 3F → as uint = 0x000000000000F03F
        // Encoded as uint 0xF03F = 61503 which fits in 3 bytes: 0xFE 0xF0 0x3F
        byte[] encoded = WriteFloat(1.0);
        Assert.Equal([0xFE, 0xF0, 0x3F], encoded);
    }

    // ── Complex ──────────────────────────────────────────────────────────────

    [Fact]
    public void Complex_Zero_RoundTrips()
    {
        var v = Complex.Zero;
        var ms = new MemoryStream();
        new GobWriter(ms).WriteComplex(v);
        ms.Position = 0;
        var result = new GobReader(ms).ReadComplex();
        Assert.Equal(v, result);
    }

    [Fact]
    public void Complex_ArbitraryValue_RoundTrips()
    {
        var v = new Complex(1.5, -2.5);
        var ms = new MemoryStream();
        new GobWriter(ms).WriteComplex(v);
        ms.Position = 0;
        var result = new GobReader(ms).ReadComplex();
        Assert.Equal(v.Real, result.Real);
        Assert.Equal(v.Imaginary, result.Imaginary);
    }

    // ── Bool ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Bool_True_IsOne()
    {
        Assert.Equal([0x01], WriteBoolBytes(true));
    }

    [Fact]
    public void Bool_False_IsZero()
    {
        Assert.Equal([0x00], WriteBoolBytes(false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Bool_RoundTrips(bool value)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteBool(value);
        ms.Position = 0;
        Assert.Equal(value, new GobReader(ms).ReadBool());
    }

    private static byte[] WriteBoolBytes(bool v)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteBool(v);
        return ms.ToArray();
    }

    // ── String ───────────────────────────────────────────────────────────────

    [Fact]
    public void String_Empty_IsZeroLengthPrefix()
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteString("");
        Assert.Equal([0x00], ms.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("héllo")]       // 2-byte UTF-8 sequence
    [InlineData("日本語")]       // 3-byte UTF-8 sequences
    [InlineData("😀")]           // 4-byte UTF-8 sequence
    public void String_RoundTrips(string value)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteString(value);
        ms.Position = 0;
        Assert.Equal(value, new GobReader(ms).ReadString());
    }

    // ── Bytes ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Bytes_Empty_IsZeroLengthPrefix()
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteBytes([]);
        Assert.Equal([0x00], ms.ToArray());
    }

    [Fact]
    public void Bytes_RoundTrips()
    {
        byte[] data = [0x01, 0x02, 0xFF, 0x00, 0x7F];
        var ms = new MemoryStream();
        new GobWriter(ms).WriteBytes(data);
        ms.Position = 0;
        Assert.Equal(data, new GobReader(ms).ReadBytes());
    }

    // ── EOS handling ─────────────────────────────────────────────────────────

    [Fact]
    public void ReadUInt_EmptyStream_ThrowsEndOfStream()
    {
        var reader = new GobReader(new MemoryStream([]));
        Assert.Throws<EndOfStreamException>(() => reader.ReadUInt());
    }

    [Fact]
    public void ReadUInt_TruncatedMultiByteValue_ThrowsEndOfStream()
    {
        // Header says 2 more bytes but only 1 follows.
        var reader = new GobReader(new MemoryStream([0xFE, 0x01]));
        Assert.Throws<EndOfStreamException>(() => reader.ReadUInt());
    }

    [Fact]
    public void ReadString_TruncatedData_ThrowsEndOfStream()
    {
        // Length=5 but 0 bytes follow.
        var reader = new GobReader(new MemoryStream([0x05]));
        Assert.Throws<EndOfStreamException>(() => reader.ReadString());
    }

    // ── GobBuffer: the decoder's cursor over one message ──────────────────────
    //
    // Running out inside a message is corrupt data, not the end of the stream, so
    // GobBuffer throws GobDecodeException where GobReader throws EndOfStreamException.

    [Fact]
    public void Buffer_ReadsWhatGobWriterWrites()
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteInt(-42L);
        w.WriteUInt(ulong.MaxValue);
        w.WriteString("gob");
        w.WriteBytes([1, 2, 3]);
        w.WriteFloat(3.14);
        w.WriteComplex(new Complex(1, -2));
        w.WriteBool(true);

        var b = new GobBuffer(ms.ToArray());
        Assert.Equal(-42L, b.ReadInt());
        Assert.Equal(ulong.MaxValue, b.ReadUInt());
        Assert.Equal("gob", b.ReadString());
        Assert.Equal(new byte[] { 1, 2, 3 }, b.ReadBytes());
        Assert.Equal(3.14, b.ReadFloat());
        Assert.Equal(new Complex(1, -2), b.ReadComplex());
        Assert.True(b.ReadBool());
        Assert.True(b.IsEmpty);
    }

    [Theory]
    [InlineData(new byte[0])]          // nothing left
    [InlineData(new byte[] { 0xFE, 0x01 })]  // 2-byte uint with one byte present
    [InlineData(new byte[] { 0x80 })]  // length byte claims 128 bytes
    public void Buffer_ReadUInt_Overrun_ThrowsDecodeError(byte[] data)
    {
        var b = new GobBuffer(data);
        Assert.Throws<GobDecodeException>(() => b.ReadUInt());
    }

    [Theory]
    [InlineData(new byte[] { 0x05, (byte)'a' })]
    [InlineData(new byte[] { 0xFB, 0x01, 0x00, 0x00, 0x00, 0x03, (byte)'a', (byte)'b', (byte)'c' })] // 2^32 + 3
    public void Buffer_ReadString_LengthBeyondMessage_ThrowsDecodeError(byte[] data)
    {
        Assert.Throws<GobDecodeException>(() => new GobBuffer(data).ReadString());
        Assert.Throws<GobDecodeException>(() => new GobBuffer(data).ReadBytes());
    }

    [Theory]
    [InlineData(int.MaxValue, true)]
    [InlineData(-int.MaxValue, true)]
    [InlineData(int.MinValue, false)]           // its negation overflows
    [InlineData((long)int.MaxValue + 1, false)]
    [InlineData((1L << 32) + 65, false)]        // would truncate to 65
    [InlineData(long.MinValue, false)]
    public void Buffer_ReadTypeId_AcceptsOnlyInt32(long id, bool valid)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteInt(id);
        var b = new GobBuffer(ms.ToArray());
        if (valid)
            Assert.Equal(id, b.ReadTypeId());
        else
            Assert.Throws<GobDecodeException>(() => b.ReadTypeId());
    }

    [Fact]
    public void Reader_TryReadUInt_DistinguishesCleanEndFromTruncation()
    {
        Assert.False(new GobReader(new MemoryStream([])).TryReadUInt(out _));
        Assert.True(new GobReader(new MemoryStream([0x7F])).TryReadUInt(out ulong v));
        Assert.Equal(127UL, v);
        Assert.Throws<GobDecodeException>(() => new GobReader(new MemoryStream([0xFE, 0x01])).TryReadUInt(out _));
    }

    [Fact]
    public void Reader_ReadMessageBody_ReadsLargeBodiesInChunks()
    {
        var data = new byte[3 * GobReader.MessageChunkSize + 5];
        new Random(1).NextBytes(data);
        Assert.Equal(data, new GobReader(new MemoryStream(data)).ReadMessageBody(data.Length));
        Assert.Throws<GobDecodeException>(() => new GobReader(new MemoryStream(data)).ReadMessageBody(data.Length + 1));
    }

    // ── Multiple values in sequence ───────────────────────────────────────────

    [Fact]
    public void MultipleValues_WriteAndReadInSequence()
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteInt(42L);
        w.WriteString("gob");
        w.WriteBool(true);
        w.WriteFloat(3.14);

        ms.Position = 0;
        var r = new GobReader(ms);
        Assert.Equal(42L, r.ReadInt());
        Assert.Equal("gob", r.ReadString());
        Assert.True(r.ReadBool());
        Assert.Equal(3.14, r.ReadFloat());
    }
}
