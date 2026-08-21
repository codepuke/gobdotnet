using System.Buffers.Binary;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Documentation examples, extracted by the codepuke site from the region markers
/// below (see <c>SYNCING.md</c> in the codepuke repo for the marker contract).
///
/// <para>These are real tests: they compile and run in CI, so a published snippet can
/// never drift from the API. Every marked region is written to read as documentation —
/// assertions live outside the markers wherever they would clutter the extracted code.</para>
///
/// <para><b>Topic ids are shared across the four ports</b> (gobspect/Go, gobts/TypeScript,
/// pygob/Python, gobdotnet/C#). A topic renders as one tabbed block on the site, so the
/// variants should do the same thing with the same data. A topic id may appear at most
/// once per file and at most once per language across all repos — keeping every C#
/// snippet in this one file makes that trivially auditable.</para>
/// </summary>
public class ExampleSnippets
{
    // ── Structs ───────────────────────────────────────────────────────────────

    [Fact]
    public void EncodeStruct()
    {
        var stream = new MemoryStream();

        // snippet:start encode-struct
        var enc = new GobEncoder(stream);
        enc.Encode(new Point { X = 3, Y = 4 });
        // snippet:end

        Assert.NotEmpty(stream.ToArray());
    }

    [Fact]
    public void DecodeStruct()
    {
        byte[] data = Gob.Encode(new Point { X = 3, Y = 4 });

        // snippet:start decode-struct
        var point = Gob.Decode<GobObject>(data);
        long x = (long)point["X"]!;
        long y = (long)point["Y"]!;
        // snippet:end

        Assert.Equal(3L, x);
        Assert.Equal(4L, y);
        Assert.Equal("Point", point.GobType);
    }

    [Fact]
    public void NestedStruct()
    {
        // snippet:start nested-struct
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        var outerSchema = new GobSchema("Line",
            ("Label", GobFieldType.String),
            ("Origin", GobFieldType.StructOf(pointSchema)));

        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["Label"] = "origin",
            ["Origin"] = new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L },
        }, outerSchema);

        var line = Gob.Decode<GobObject>(data);
        var origin = (GobObject)line["Origin"]!;
        // snippet:end

        Assert.Equal("origin", line["Label"]);
        Assert.Equal(3L, origin["X"]);
        Assert.Equal(4L, origin["Y"]);
    }

    [Fact]
    public void ZeroFieldsOmitted()
    {
        // snippet:start zero-fields-omitted
        var schema = new GobSchema("Partial",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Int));

        // Value is zero, so gob omits it from the wire entirely...
        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["Name"] = "test",
            ["Value"] = 0L,
        }, schema);

        // ...and the decoder puts the zero value back on the way out.
        var decoded = Gob.Decode<GobObject>(data);
        long value = (long)decoded["Value"]!;
        // snippet:end

        Assert.Equal("test", decoded["Name"]);
        Assert.Equal(0L, value);
    }

    // ── Scalars and collections ───────────────────────────────────────────────

    [Fact]
    public void EncodeScalars()
    {
        // snippet:start encode-scalars
        // A top-level non-struct value is singleton-wrapped on the wire.
        byte[] data = Gob.Encode(42L);
        long value = Gob.Decode<long>(data);
        // snippet:end

        Assert.Equal(42L, value);
    }

    [Fact]
    public void EncodeSlice()
    {
        // snippet:start encode-slice
        byte[] data = Gob.Encode(new List<long> { 10, 20, 30 });

        // Slices decode as List<object?> when no target type is given.
        var items = (List<object?>)Gob.Decode(data)!;
        // snippet:end

        Assert.Equal(new object?[] { 10L, 20L, 30L }, items);
    }

    [Fact]
    public void EncodeMap()
    {
        // snippet:start encode-map
        byte[] data = Gob.Encode(new Dictionary<string, long> { ["x"] = 1, ["y"] = 2 });

        // Maps decode as Dictionary<object, object?> when no target type is given.
        var m = (Dictionary<object, object?>)Gob.Decode(data)!;
        // snippet:end

        Assert.Equal(1L, m["x"]);
        Assert.Equal(2L, m["y"]);
    }

    // ── Streams ───────────────────────────────────────────────────────────────

    [Fact]
    public void StreamMultipleValues()
    {
        var stream = new MemoryStream();

        // snippet:start stream-multiple-values
        // One encoder over one stream: the Point type definition is sent once,
        // then every later message references it by id.
        var enc = new GobEncoder(stream);
        enc.Encode(new Point { X = 1, Y = 2 });
        enc.Encode(new Point { X = 3, Y = 4 });

        stream.Position = 0;

        var dec = new GobDecoder(stream);
        var first = dec.Decode<GobObject>();
        var second = dec.Decode<GobObject>();
        // snippet:end

        Assert.Equal(1L, first["X"]);
        Assert.Equal(2L, first["Y"]);
        Assert.Equal(3L, second["X"]);
        Assert.Equal(4L, second["Y"]);
    }

    [Fact]
    public void EndOfStream()
    {
        var stream = new MemoryStream();
        var writer = new GobEncoder(stream);
        writer.Encode(new Point { X = 1, Y = 2 });
        writer.Encode(new Point { X = 3, Y = 4 });
        stream.Position = 0;

        // snippet:start end-of-stream
        // TryDecode returns false at end of stream; Decode throws
        // EndOfStreamException instead. End of stream is never swallowed silently.
        var decoder = new GobDecoder(stream);
        var values = new List<object?>();
        while (decoder.TryDecode(out object? value))
            values.Add(value);
        // snippet:end

        Assert.Equal(2, values.Count);
        Assert.Throws<EndOfStreamException>(() => decoder.Decode());
    }

    // ── Interface values ──────────────────────────────────────────────────────

    [Fact]
    public void InterfaceValues()
    {
        byte[] data = File.ReadAllBytes(TestDataPath("interface_value.gob"));

        // snippet:start interface-values
        // A Go interface{} field carries its concrete type along with the value,
        // so the decoder can hand back a fully typed GobObject for it.
        var container = Gob.Decode<GobObject>(data);
        var inner = (GobObject)container["Value"]!;

        string concreteType = inner.GobType;
        // snippet:end

        Assert.Equal("Container", container.GobType);
        Assert.Equal("Point", concreteType);
        Assert.Equal(1L, inner["X"]);
        Assert.Equal(2L, inner["Y"]);
    }

    // ── Codecs ────────────────────────────────────────────────────────────────

    [Fact]
    public void TimeValues()
    {
        byte[] data = File.ReadAllBytes(TestDataPath("scalar_time.gob"));

        // snippet:start time-values
        // Go's time.Time is a BinaryMarshaler, so it needs a codec.
        // DefaultCodecs.All supplies the built-in time.Time and uuid.UUID codecs.
        var when = Gob.Decode<DateTimeOffset>(data, DefaultCodecs.All);
        // snippet:end

        Assert.Equal(new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero), when);
    }

    [Fact]
    public void UuidValues()
    {
        byte[] data = File.ReadAllBytes(TestDataPath("scalar_uuid.gob"));

        // snippet:start uuid-values
        // Works with google/uuid, gofrs/uuid, and satori/go.uuid alike — all three
        // marshal to the same 16-byte RFC 4122 big-endian form.
        var id = Gob.Decode<Guid>(data, DefaultCodecs.All);
        // snippet:end

        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), id);
    }

    [Fact]
    public void CustomMarshaler()
    {
        byte[] data = File.ReadAllBytes(TestDataPath("scalar_time.gob"));
        var stream = new MemoryStream(data);

        // snippet:start custom-marshaler
        // Register a codec to decode any Go type implementing GobEncoder,
        // BinaryMarshaler, or TextMarshaler into the C# type you actually want.
        // The key is the unqualified Go type name as it appears on the wire.
        var decoder = new GobDecoder(stream);
        decoder.RegisterCodec("Time", new UnixSecondsCodec());

        long unixSeconds = decoder.Decode<long>();
        // snippet:end

        Assert.Equal(1257894000L, unixSeconds);
    }

    // ── Schemas ───────────────────────────────────────────────────────────────

    [Fact]
    public void DefineSchema()
    {
        // snippet:start define-schema
        // Describe a Go struct by hand when there is no C# class for it:
        // the Go type name, then its fields in declaration order.
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["X"] = 3L,
            ["Y"] = 4L,
        }, schema);
        // snippet:end

        var decoded = Gob.Decode<GobObject>(data);
        Assert.Equal(3L, decoded["X"]);
        Assert.Equal(4L, decoded["Y"]);
    }

    [Fact]
    public void SemanticType()
    {
        // snippet:start semantic-type
        // Go: type Status string — a named primitive. A semantic type converts
        // your C# type to the underlying wire type on the way out.
        var statusType = GobFieldType.SemanticString<Status>(
            decode: s => Enum.Parse<Status>(s),
            encode: t => t.ToString(),
            zero: Status.Unknown);

        var schema = new GobSchema("Event", ("Status", statusType));

        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["Status"] = Status.Active,
        }, schema);
        // snippet:end

        // Semantic types are encoder-side only: the decoder yields the wire type.
        var decoded = Gob.Decode<GobObject>(data);
        Assert.Equal("Active", decoded["Status"]);
    }

    [Fact]
    public void SourceGeneratorSchemaIsDerivedFromTheAttribute()
    {
        var schema = GobSchema.For<Point>();

        Assert.Equal("Point", schema.Name);
        Assert.Equal("X", schema.Fields[0].Name);
        Assert.Equal("Y", schema.Fields[1].Name);
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type);
        Assert.True(typeof(IGobStructGenerated).IsAssignableFrom(typeof(Point)));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string TestDataPath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "testdata", name);
}

// snippet:start source-generator
[GobStruct("Point")]        // the Go type name that goes on the wire
public partial class Point  // `partial` lets the source generator emit the schema
{                           // at compile time — no reflection, AOT-friendly
    public long X { get; set; }
    public long Y { get; set; }
}
// snippet:end

/// <summary>
/// Decodes Go's <c>time.Time</c> BinaryMarshaler payload down to plain Unix seconds.
/// Referenced by the <c>custom-codec</c> snippet.
/// </summary>
public sealed class UnixSecondsCodec : IGobCodec<long>
{
    // Go counts seconds from January 1, year 1; Unix counts from 1970.
    private const long SecondsFromYear1ToUnixEpoch = 62135596800L;

    public string MarshalerType => "binary";   // "gob", "binary", or "text"

    public long Decode(ReadOnlySpan<byte> data) =>
        BinaryPrimitives.ReadInt64BigEndian(data[1..9]) - SecondsFromYear1ToUnixEpoch;

    public byte[] Encode(long value)
    {
        var buf = new byte[15];
        buf[0] = 1;   // version
        BinaryPrimitives.WriteInt64BigEndian(
            buf.AsSpan(1, 8), value + SecondsFromYear1ToUnixEpoch);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), -1);   // UTC sentinel
        return buf;
    }
}

/// <summary>Stands in for Go's <c>type Status string</c> in the semantic-types snippet.</summary>
public enum Status
{
    Unknown,
    Active,
}
