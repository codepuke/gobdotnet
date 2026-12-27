using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// A Go string may hold any bytes. A string that is not valid UTF-8 is a decode error
/// by default; <see cref="GobStringErrors.Replace"/> decodes it lossily. Before, every
/// such string was decoded with U+FFFD silently, so Go's
/// <c>map[string]int{"\xff": 1, "\xfe": 2}</c> came back with one entry.
/// </summary>
public class StringErrorsTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static byte[] StringStream(byte[] utf8)
    {
        var ms = new MemoryStream();
        var body = new MemoryStream();
        var b = new GobWriter(body);
        b.WriteInt(BootstrapTypeIds.String);
        b.WriteUInt(0);
        b.WriteBytes(utf8);
        new GobWriter(ms).WriteUInt((ulong)body.Length);
        ms.Write(body.ToArray());
        return ms.ToArray();
    }

    [Fact]
    public void Default_InvalidUtf8_IsADecodeErrorNamingTheOption()
    {
        var ex = Assert.Throws<GobDecodeException>(() => Gob.Decode(Fixture("map_invalid_utf8")));

        Assert.Contains("not valid UTF-8", ex.Message);
        Assert.Contains("GobDecoder.StringErrors", ex.Message);
        Assert.Contains("GobStringErrors.Replace", ex.Message);
    }

    [Fact]
    public void Strict_IsTheDefault()
    {
        Assert.Equal(GobStringErrors.Strict, new GobDecoder(new MemoryStream()).StringErrors);
        Assert.Throws<GobDecodeException>(() =>
            new GobDecoder(new MemoryStream(StringStream([0x61, 0xc3]))).Decode());
    }

    [Fact]
    public void Replace_DecodesLossily_AndKeysThatCollapse_AreAnError()
    {
        var dec = new GobDecoder(new MemoryStream(Fixture("map_invalid_utf8")))
        {
            StringErrors = GobStringErrors.Replace,
        };

        // Both keys become "�": one entry for two, which is a decode error, never a
        // silent last-wins.
        var error = Assert.Throws<GobDecodeException>(() => dec.Decode());
        Assert.Contains("1 of its keys are distinct in Go but equal here", error.Message);
        Assert.Contains("StringErrors.Replace", error.Message);
    }

    [Fact]
    public void Replace_ThroughTheConvenienceFunction()
    {
        Assert.Equal("a�b", Gob.Decode(StringStream([0x61, 0xff, 0x62]), stringErrors: GobStringErrors.Replace));
        Assert.Equal("a�b", Gob.Decode<string>(StringStream([0x61, 0xff, 0x62]), stringErrors: GobStringErrors.Replace));
    }

    public static TheoryData<byte[]> InvalidUtf8 => new()
    {
        new byte[] { 0xff },
        new byte[] { 0x61, 0xc3 },                 // truncated two-byte sequence
        new byte[] { 0xc0, 0x80 },                 // overlong NUL
        new byte[] { 0xed, 0xa0, 0x80 },           // a UTF-16 surrogate
        new byte[] { 0xf4, 0x90, 0x80, 0x80 },     // past U+10FFFF
    };

    [Theory]
    [MemberData(nameof(InvalidUtf8))]
    public void Strict_RejectsEveryKindOfInvalidSequence(byte[] bytes)
    {
        Assert.Throws<GobDecodeException>(() => Gob.Decode(StringStream(bytes)));
        Assert.IsType<string>(Gob.Decode(StringStream(bytes), stringErrors: GobStringErrors.Replace));
    }

    [Fact]
    public void Strict_AcceptsValidUtf8()
    {
        Assert.Equal("héllo, 世界 🌍", Gob.Decode(StringStream("héllo, 世界 🌍"u8.ToArray())));
    }

    [Fact]
    public void UnknownSetting_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new GobDecoder(new MemoryStream()) { StringErrors = (GobStringErrors)7 });
    }
}

/// <summary>
/// The encoder never changes a string silently: a lone surrogate, which UTF-8 cannot
/// encode, is a <see cref="GobEncodeException"/>, where it went out as U+FFFD. There is
/// no option: <see cref="GobDecoder.StringErrors"/> is decode-only.
/// </summary>
public class LoneSurrogateTests
{
    private static readonly GobSchema Str = new("Str", ("S", GobFieldType.String));

    [Fact]
    public void LoneSurrogate_IsAnEncodeError()
    {
        // Not theory data: test discovery would turn a lone surrogate into U+FFFD.
        foreach (string s in new[] { "a\uD800b", "\uDC00", "end\uD83D" })
        {
            var error = Assert.Throws<GobEncodeException>(() => Gob.Encode(new Dictionary<string, object?> { ["S"] = s }, Str));
            Assert.Contains("surrogate", error.Message);
            Assert.Contains("Str.S", error.Message);
            Assert.Throws<GobEncodeException>(() => Gob.Encode(s));
        }
    }

    [Fact]
    public void SurrogatePairs_AreFine()
    {
        Assert.Equal("a😀b", Gob.Decode(Gob.Encode("a😀b")));
    }

    [Fact]
    public void LoneSurrogate_InANameOrInterfaceName_IsAnEncodeError()
    {
        Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["S"] = "x" }, new GobSchema("Str\uD800", ("S", GobFieldType.String))));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(new GobInterface("main.\uD800", GobFieldType.Int, 1L)));
    }
}
