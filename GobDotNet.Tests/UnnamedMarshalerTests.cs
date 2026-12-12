using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Marshaled values Go sends without a type name: a pointer, a map key or value, an
/// array element, a top-level <c>Encode(&amp;t)</c>, and, once a stream has sent the
/// type unnamed, every value of it. Codecs are found by name, so these decode as
/// <see cref="GobEncoded"/> with an empty name; decoding into a registered class, or
/// with <c>Decode&lt;T&gt;</c>, picks the codec by the destination type instead.
/// </summary>
public class UnnamedMarshalerTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static readonly DateTimeOffset Start = new(2009, 11, 10, 23, 0, 0, TimeSpan.Zero);
    private static readonly Guid TestUuid = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");

    public class Stamps
    {
        public DateTimeOffset? Ptr { get; set; }
        public Dictionary<string, DateTimeOffset> ByName { get; set; } = [];
        public Dictionary<DateTimeOffset, string> ByTime { get; set; } = [];
        public DateTimeOffset[] Pair { get; set; } = [];
        public DateTimeOffset At { get; set; }
        public Guid? ID { get; set; }
    }

    private static T DecodeAs<T>(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs, string goName)
        where T : class, new()
    {
        var dec = new GobDecoder(new MemoryStream(data), codecs);
        dec.Register<T>(goName);
        return dec.Decode<T>();
    }

    [Fact]
    public void Fixture_WithoutADestinationType_StaysGobEncodedWithAnEmptyName()
    {
        // Even with DefaultCodecs.All: nothing on the wire says these are times.
        var stamps = Assert.IsType<GobObject>(Gob.Decode(Fixture("unnamed_marshalers"), DefaultCodecs.All));

        foreach (var field in new[] { "Ptr", "At", "ID" })
        {
            var encoded = Assert.IsType<GobEncoded>(stamps[field]);
            Assert.Equal("", encoded.TypeName);
        }
        Assert.Equal("binary", ((GobEncoded)stamps["ID"]!).Kind);
        Assert.Equal("gob", ((GobEncoded)stamps["At"]!).Kind);
    }

    [Fact]
    public void Fixture_TheManualRoute_DecodesTheBytesWithTheCodec()
    {
        var stamps = Assert.IsType<GobObject>(Gob.Decode(Fixture("unnamed_marshalers")));
        var at = TimeCodec.Instance.Decode(((GobEncoded)stamps["At"]!).Data);
        Assert.Equal(Start.AddHours(1), at);
    }

    [Fact]
    public void RegisteredClass_ChoosesTheCodecByPropertyType_Everywhere()
    {
        var stamps = DecodeAs<Stamps>(Fixture("unnamed_marshalers"), DefaultCodecs.All, "Stamps");

        Assert.Equal(Start, stamps.Ptr);
        Assert.Equal(Start, stamps.ByName["start"]);
        Assert.Equal("start", stamps.ByTime[Start]);
        Assert.Equal([Start, Start.AddHours(1)], stamps.Pair);
        Assert.Equal(Start.AddHours(1), stamps.At);
        Assert.Equal(TestUuid, stamps.ID);
    }

    [Fact]
    public void RegisteredClass_WithoutCodecs_NamesThePropertyAndSaysWhatToPass()
    {
        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<Stamps>(Fixture("unnamed_marshalers"), null, "Stamps"));

        Assert.Contains("Stamps.Ptr", ex.Message);
        Assert.Contains("without its type name", ex.Message);
        Assert.Contains("no codecs were given", ex.Message);
        Assert.Contains("DefaultCodecs.All", ex.Message);
    }

    [Fact]
    public void RegisteredClass_CodecsWithoutOneForTheType_SaysNoneMatches()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["UUID"] = GuidCodec.Instance };

        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<Stamps>(Fixture("unnamed_marshalers"), codecs, "Stamps"));

        Assert.Contains("Stamps.Ptr", ex.Message);
        Assert.Contains("none of the 1 codecs given", ex.Message);
        Assert.Contains("DateTimeOffset", ex.Message);
    }

    [Fact]
    public void RegisteredClass_TheSameCodecUnderTwoNames_IsOneCandidate()
    {
        var codecs = new Dictionary<string, IGobCodec>
        {
            ["Time"] = TimeCodec.Instance,
            ["Timestamp"] = TimeCodec.Instance,
            ["UUID"] = GuidCodec.Instance,
        };

        Assert.Equal(Start, DecodeAs<Stamps>(Fixture("unnamed_marshalers"), codecs, "Stamps").Ptr);
    }

    // ── Streams built here, for the failure cases ─────────────────────────────

    public class When
    {
        public DateTimeOffset At { get; set; }
    }

    public class WhenObject
    {
        public object? At { get; set; }
    }

    public class WhenComparable
    {
        public IComparable? At { get; set; }
    }

    /// <summary>A <c>When</c> whose field holds a marshaled value with no name.</summary>
    private static byte[] Unnamed(byte[] data, string kind = "gob") =>
        Gob.Encode(new Dictionary<string, object?> { ["At"] = new GobEncoded("", data, kind) },
            new GobSchema("When", ("At", GobFieldType.Marshaler("", kind))));

    private static byte[] TimeBytes(DateTimeOffset t) => TimeCodec.Instance.Encode(t);

    [Fact]
    public void TwoCodecsForTheSameKindAndType_AreAmbiguous()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["Time"] = TimeCodec.Instance, ["Other"] = new OtherTimeCodec() };

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<When>(Unnamed(TimeBytes(Start)), codecs, "When"));

        Assert.Contains("When.At", ex.Message);
        Assert.Contains("ambiguous", ex.Message);
        Assert.Contains("OtherTimeCodec", ex.Message);
    }

    [Fact]
    public void BytesTheCodecRejects_AreADecodeErrorNamingTheProperty()
    {
        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<When>(Unnamed([9, 1, 2]), DefaultCodecs.All, "When"));

        Assert.Contains("When.At", ex.Message);
        Assert.Contains("TimeCodec rejected its 3 bytes", ex.Message);
    }

    [Fact]
    public void AValueTheCodecCannotRepresent_IsADecodeErrorNamingTheProperty()
    {
        // Year 20000, which Go writes and a DateTimeOffset cannot hold.
        var timeline = Assert.IsType<GobObject>(Gob.Decode(Fixture("time_unrepresentable")));
        var farFuture = Assert.IsType<GobObject>(((List<object?>)timeline["Events"]!)[2]);
        Assert.Equal("far-future", farFuture["Name"]);
        byte[] year20000 = ((GobEncoded)farFuture["At"]!).Data;

        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<When>(Unnamed(year20000), DefaultCodecs.All, "When"));

        Assert.Contains("When.At", ex.Message);
        Assert.Contains("cannot represent", ex.Message);
    }

    [Fact]
    public void AnotherKind_FindsNoCodec()
    {
        // A BinaryMarshaler's bytes, though they would parse as a time.
        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<When>(Unnamed(TimeBytes(Start), "binary"), DefaultCodecs.All, "When"));

        Assert.Contains("\"binary\"", ex.Message);
        Assert.Contains("none of the 2 codecs given", ex.Message);
    }

    [Fact]
    public void AnObjectProperty_KeepsTheGobEncoded()
    {
        var w = DecodeAs<WhenObject>(Unnamed(TimeBytes(Start)), DefaultCodecs.All, "When");
        Assert.IsType<GobEncoded>(w.At);
    }

    [Fact]
    public void AnInterfaceProperty_NeverGuesses()
    {
        // DateTimeOffset is IComparable, but only a codec's exact type is a candidate.
        var ex = Assert.Throws<GobDecodeException>(() =>
            DecodeAs<WhenComparable>(Unnamed(TimeBytes(Start)), DefaultCodecs.All, "When"));
        Assert.Contains("IComparable", ex.Message);
    }

    // ── Decode<T> at the top level ────────────────────────────────────────────

    [Fact]
    public void TopLevelPointer_DecodeOfTheCodecsType_UsesTheCodec()
    {
        var bytes = Fixture("time_pointer_toplevel");

        Assert.Equal("", Assert.IsType<GobEncoded>(Gob.Decode(bytes, DefaultCodecs.All)).TypeName);
        Assert.Equal(Start, Gob.Decode<DateTimeOffset>(bytes, DefaultCodecs.All));
        Assert.Equal(Start, Gob.Decode<DateTimeOffset?>(bytes, DefaultCodecs.All));
    }

    [Fact]
    public void TopLevelPointer_WithoutACodec_IsAnInvalidCast()
    {
        Assert.Throws<InvalidCastException>(() => Gob.Decode<DateTimeOffset>(Fixture("time_pointer_toplevel")));
    }

    [Fact]
    public void TopLevel_BytesTheCodecRejects_IsADecodeError()
    {
        var bytes = Gob.Encode(new GobEncoded("", [9, 1, 2], "gob"));
        var ex = Assert.Throws<GobDecodeException>(() => Gob.Decode<DateTimeOffset>(bytes, DefaultCodecs.All));
        Assert.Contains("rejected", ex.Message);
    }

    /// <summary>A second codec for time.Time, to make the choice ambiguous.</summary>
    private sealed class OtherTimeCodec : IGobCodec<DateTimeOffset>
    {
        public string MarshalerType => "gob";
        public DateTimeOffset Decode(ReadOnlySpan<byte> data) => TimeCodec.Instance.Decode(data);
        public byte[] Encode(DateTimeOffset value) => TimeCodec.Instance.Encode(value);
    }
}
