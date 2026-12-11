using System.Buffers.Binary;
using System.Text.Json;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Marshaled values (Go types implementing GobEncoder, BinaryMarshaler or
/// TextMarshaler): their kind survives decoding, decoded schemas describe them as
/// marshaler types, GobEncoded values re-encode verbatim, the time codec accepts
/// exactly what Go's UnmarshalBinary does, and a value DateTimeOffset cannot hold falls
/// back to GobEncoded. Also: decoding into a registered class converts or rejects each
/// value, never silently skipping it.
/// </summary>
public partial class MarshalerTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    internal static JsonElement Sidecar(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".json")))
            .RootElement.GetProperty("value");

    private static object? Decode(byte[] data, bool codecs) =>
        Gob.Decode(data, codecs ? DefaultCodecs.All : null);

    // ── Kind ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Decode_GobEncoded_CarriesItsKind()
    {
        var time = Assert.IsType<GobEncoded>(Gob.Decode(Fixture("scalar_time")));
        var uuid = Assert.IsType<GobEncoded>(Gob.Decode(Fixture("scalar_uuid")));
        Assert.Equal(("Time", "gob"), (time.TypeName, time.Kind));
        Assert.Equal(("UUID", "binary"), (uuid.TypeName, uuid.Kind));
    }

    /// <summary>
    /// A top-level value of a TextMarshaler type. Go 1.26 stopped sending these, but
    /// older streams have them.
    /// </summary>
    private static byte[] TextMarshalerStream(string text)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);
        void Message(Action<GobWriter> body)
        {
            var buf = new MemoryStream();
            body(new GobWriter(buf));
            w.WriteUInt((ulong)buf.Length);
            w.WriteRaw(buf.ToArray());
        }
        Message(b =>
        {
            b.WriteInt(-65);
            WireTypeEncoder.WriteWireType(b, new WireType(TextMarshalerT: new MarshalerWireType(new CommonType("Level", 65))));
        });
        Message(b =>
        {
            b.WriteInt(65);
            b.WriteUInt(0);
            b.WriteBytes(System.Text.Encoding.UTF8.GetBytes(text));
        });
        return ms.ToArray();
    }

    [Fact]
    public void Decode_TextMarshaler_HasKindText_AndReencodesIdentically()
    {
        var stream = TextMarshalerStream("debug");
        var encoded = Assert.IsType<GobEncoded>(Gob.Decode(stream));
        Assert.Equal(("Level", "text"), (encoded.TypeName, encoded.Kind));
        Assert.Equal("debug"u8.ToArray(), encoded.Data);

        Assert.Equal(stream, Gob.Encode<object>(encoded));
    }

    [Fact]
    public void Decode_CodecOfAnotherKind_IsNotApplied()
    {
        // A "Level" codec for BinaryMarshaler bytes does not get TextMarshaler bytes.
        var dec = new GobDecoder(new MemoryStream(TextMarshalerStream("debug")));
        dec.RegisterCodec("Level", new LevelCodec("binary"));
        Assert.IsType<GobEncoded>(dec.Decode());

        dec = new GobDecoder(new MemoryStream(TextMarshalerStream("debug")));
        dec.RegisterCodec("Level", new LevelCodec("text"));
        Assert.Equal("DEBUG", dec.Decode());
    }

    private sealed class LevelCodec(string kind) : IGobCodec<string>
    {
        public string MarshalerType => kind;
        public string Decode(ReadOnlySpan<byte> data) => System.Text.Encoding.UTF8.GetString(data).ToUpperInvariant();
        public byte[] Encode(string value) => System.Text.Encoding.UTF8.GetBytes(value.ToLowerInvariant());
    }

    // ── Decoded schemas describe marshaler fields ─────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodedSchema_DescribesMarshalerFieldsByNameAndKind(bool codecs)
    {
        var evt = Assert.IsType<GobObject>(Decode(Fixture("struct_event"), codecs));

        var at = Assert.IsType<MarshalerFieldType>(evt.Schema.Fields[1].Type);
        var id = Assert.IsType<MarshalerFieldType>(evt.Schema.Fields[2].Type);
        Assert.Equal(("Time", "gob"), (at.GoTypeName, at.MarshalerKind));
        Assert.Equal(("UUID", "binary"), (id.GoTypeName, id.MarshalerKind));
    }

    [Fact]
    public void DecodedEvent_WithCodecs_HasTypedValues()
    {
        var evt = Assert.IsType<GobObject>(Decode(Fixture("struct_event"), codecs: true));

        Assert.Equal("launch", evt["Name"]);
        Assert.Equal(new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.FromMinutes(330)).AddTicks(1_234_567),
            evt["At"]);
        Assert.Equal(TimeSpan.FromMinutes(330), ((DateTimeOffset)evt["At"]!).Offset);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), evt["ID"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodedEvent_ReencodesToTheSameValues(bool codecs)
    {
        // Re-encoding a decoded Event{At time.Time} threw InvalidCastException: its
        // schema said the marshaler fields were []byte.
        var evt = Assert.IsType<GobObject>(Decode(Fixture("struct_event"), codecs));

        var again = Assert.IsType<GobObject>(Decode(Gob.Encode<object>(evt, codecs ? DefaultCodecs.All : null), codecs));

        Assert.Equal(evt["Name"], again["Name"]);
        if (codecs)
        {
            Assert.Equal(evt["At"], again["At"]);
            Assert.Equal(evt["ID"], again["ID"]);
        }
        else
        {
            Assert.Equal(((GobEncoded)evt["At"]!).Data, ((GobEncoded)again["At"]!).Data);
            Assert.Equal(((GobEncoded)evt["ID"]!).Data, ((GobEncoded)again["ID"]!).Data);
        }
    }

    // ── GobEncoded is written verbatim ────────────────────────────────────────

    [Fact]
    public void Encode_GobEncodedField_IsWrittenVerbatimWithoutTheCodec()
    {
        // Bytes no DateTimeOffset holds: a codec could not have produced them.
        var blob = TimeBlob(version: 2, seconds: 63_000_000_000, offsetMinutes: 19, offsetSeconds: 32);
        var schema = new GobSchema("Event", ("At", GobFieldType.Marshaler("Time", "gob")));

        var bytes = Gob.Encode(new Dictionary<string, object?> { ["At"] = new GobEncoded("Time", blob, "gob") },
            schema, DefaultCodecs.All);

        var at = Assert.IsType<GobEncoded>(Gob.Decode<GobObject>(bytes, DefaultCodecs.All)["At"]);
        Assert.Equal(blob, at.Data);
    }

    [Fact]
    public void Encode_GobEncodedOfAnotherKind_IsRejected()
    {
        var schema = new GobSchema("Event", ("At", GobFieldType.Marshaler("Time", "gob")));
        var value = new Dictionary<string, object?> { ["At"] = new GobEncoded("Time", new byte[15], "binary") };

        var ex = Assert.Throws<GobEncodeException>(() => Gob.Encode(value, schema));
        Assert.Contains("\"binary\"", ex.Message);
    }

    [Fact]
    public void Encode_TopLevelGobEncoded_RoundTrips()
    {
        var time = Assert.IsType<GobEncoded>(Gob.Decode(Fixture("scalar_time")));
        var again = Assert.IsType<GobEncoded>(Gob.Decode(Gob.Encode(time)));
        Assert.Equal((time.TypeName, time.Kind), (again.TypeName, again.Kind));
        Assert.Equal(time.Data, again.Data);
        Assert.Equal(new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero),
            Gob.Decode(Gob.Encode<object>(time), DefaultCodecs.All));
    }

    [Fact]
    public void Encode_SameNameDifferentKinds_GetTheirOwnTypes()
    {
        // Two marshaler types both named "UUID" but of different kinds must not share
        // a definition: Go matches the kind against its type's unmarshaler.
        var schema = new GobSchema("Pair",
            ("A", GobFieldType.Marshaler("UUID", "binary")),
            ("B", GobFieldType.Marshaler("UUID", "text")));
        var bytes = Gob.Encode(new Dictionary<string, object?>
        {
            ["A"] = new GobEncoded("UUID", new byte[16], "binary"),
            ["B"] = new GobEncoded("UUID", "6ba7b810-9dad-11d1-80b4-00c04fd430c8"u8.ToArray(), "text"),
        }, schema);

        var pair = Gob.Decode<GobObject>(bytes);
        Assert.Equal("binary", ((GobEncoded)pair["A"]!).Kind);
        Assert.Equal("text", ((GobEncoded)pair["B"]!).Kind);
    }

    // ── TimeCodec accepts exactly what Go does ────────────────────────────────

    private const long Year2000Seconds = 63_082_281_600; // 2000-01-01T00:00:00Z since year 1

    internal static byte[] TimeBlob(byte version, long seconds, int nanoseconds = 0,
        short offsetMinutes = -1, sbyte offsetSeconds = 0, int extra = 0)
    {
        var blob = new byte[(version == 2 ? 16 : 15) + extra];
        blob[0] = version;
        BinaryPrimitives.WriteInt64BigEndian(blob.AsSpan(1), seconds);
        BinaryPrimitives.WriteInt32BigEndian(blob.AsSpan(9), nanoseconds);
        BinaryPrimitives.WriteInt16BigEndian(blob.AsSpan(13), offsetMinutes);
        if (version == 2) blob[15] = (byte)offsetSeconds;
        return blob;
    }

    public static TheoryData<string, byte[]> MalformedTimes => new()
    {
        { "empty", [] },
        { "version 0", TimeBlob(0, Year2000Seconds) },
        { "version 3", TimeBlob(3, Year2000Seconds) },
        { "version 1, 14 bytes", TimeBlob(1, Year2000Seconds)[..14] },
        { "version 1, 16 bytes", TimeBlob(1, Year2000Seconds, extra: 1) },
        { "version 2, 15 bytes", TimeBlob(2, Year2000Seconds)[..15] },
        { "version 2, 17 bytes", TimeBlob(2, Year2000Seconds, extra: 1) },
    };

    [Theory]
    [MemberData(nameof(MalformedTimes))]
    public void TimeCodec_BytesGoRejects_AreADecodeError(string why, byte[] blob)
    {
        Assert.Throws<GobDecodeException>(() => TimeCodec.Instance.TryDecode(blob, out _));
        Assert.Throws<GobDecodeException>(() => TimeCodec.Instance.Decode(blob));
        var schema = new GobSchema("Event", ("At", GobFieldType.Marshaler("Time", "gob")));
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["At"] = new GobEncoded("Time", blob, "gob") }, schema);
        var ex = Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes, DefaultCodecs.All));
        Assert.True(ex.Message.Contains("TimeCodec"), why);
    }

    [Fact]
    public void TimeCodec_Version2_WithWholeMinuteOffset_Decodes()
    {
        // Go writes version 2 only for sub-minute offsets, but reads any.
        var value = TimeCodec.Instance.Decode(TimeBlob(2, Year2000Seconds, offsetMinutes: 60));
        Assert.Equal(new DateTimeOffset(2000, 1, 1, 1, 0, 0, TimeSpan.FromHours(1)), value);
    }

    [Fact]
    public void TimeCodec_Version2_UtcMarker_DecodesAsUtc()
    {
        var value = TimeCodec.Instance.Decode(TimeBlob(2, Year2000Seconds, offsetMinutes: -1));
        Assert.Equal(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), value);
    }

    public static TheoryData<string, byte[]> UnrepresentableTimes => new()
    {
        { "sub-minute offset (+00:19:32)", TimeBlob(2, Year2000Seconds, offsetMinutes: 19, offsetSeconds: 32) },
        { "negative sub-minute offset (-00:25:21)", TimeBlob(2, Year2000Seconds, offsetMinutes: -25, offsetSeconds: -21) },
        { "offset +15:00", TimeBlob(1, Year2000Seconds, offsetMinutes: 15 * 60) },
        { "offset -14:01", TimeBlob(1, Year2000Seconds, offsetMinutes: -(14 * 60 + 1)) },
        { "year 0", TimeBlob(1, -1) },
        { "year 10000", TimeBlob(1, 315_537_897_600) },
        { "seconds at long.MaxValue", TimeBlob(1, long.MaxValue) },
        { "local time before year 1", TimeBlob(1, 0, offsetMinutes: -60) },
        { "local time after year 9999", TimeBlob(1, 315_537_897_599, offsetMinutes: 60) },
        { "negative nanoseconds", TimeBlob(1, Year2000Seconds, nanoseconds: -1) },
        { "a second of nanoseconds", TimeBlob(1, Year2000Seconds, nanoseconds: 1_000_000_000) },
    };

    [Theory]
    [MemberData(nameof(UnrepresentableTimes))]
    public void TimeCodec_WellFormedButUnrepresentable_FallsBackToGobEncoded(string why, byte[] blob)
    {
        Assert.False(TimeCodec.Instance.TryDecode(blob, out _), why);
        Assert.Throws<GobDecodeException>(() => TimeCodec.Instance.Decode(blob));

        // Through a decoder the value comes back as Go sent it, and re-encodes unchanged.
        var schema = new GobSchema("Event", ("At", GobFieldType.Marshaler("Time", "gob")));
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["At"] = new GobEncoded("Time", blob, "gob") }, schema);
        var evt = Gob.Decode<GobObject>(bytes, DefaultCodecs.All);
        var at = Assert.IsType<GobEncoded>(evt["At"]);
        Assert.Equal(("Time", "gob"), (at.TypeName, at.Kind));
        Assert.Equal(blob, at.Data);
        Assert.Equal(bytes, Gob.Encode<object>(evt, DefaultCodecs.All));
    }

    [Fact]
    public void TimeCodec_RangeEdges_Decode()
    {
        Assert.Equal(DateTimeOffset.MinValue, TimeCodec.Instance.Decode(TimeBlob(1, 0)));
        Assert.Equal(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(9_999_999),
            TimeCodec.Instance.Decode(TimeBlob(1, 315_537_897_599, nanoseconds: 999_999_999)));
        Assert.Equal(TimeSpan.FromHours(-14),
            TimeCodec.Instance.Decode(TimeBlob(1, Year2000Seconds, offsetMinutes: -14 * 60)).Offset);
    }

    [Fact]
    public void TimeCodec_FixtureOfUnrepresentableTimes_DecodesEveryOneAsGobEncoded()
    {
        var timeline = Assert.IsType<GobObject>(Decode(Fixture("time_unrepresentable"), codecs: true));
        var events = Assert.IsType<List<object?>>(timeline["Events"]);
        Assert.Equal(5, events.Count);
        foreach (GobObject evt in events.Cast<GobObject>())
        {
            Assert.IsType<GobEncoded>(evt["At"]);
            Assert.IsType<Guid>(evt["ID"]);
        }
        // Go writes a sub-minute offset as version 2, 16 bytes.
        Assert.Equal(16, ((GobEncoded)((GobObject)events[0]!)["At"]!).Data.Length);
    }

    [Fact]
    public void TimeCodec_OffsetOfMinusOneMinute_CannotBeEncoded()
    {
        // -1 minute is Go's UTC marker; Go's MarshalBinary refuses such a zone too.
        var value = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(-1));
        Assert.Throws<GobEncodeException>(() => TimeCodec.Instance.Encode(value));
    }
}
