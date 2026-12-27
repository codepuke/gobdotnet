using System.Buffers.Binary;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Documentation examples, extracted by the codepuke site from the region markers
/// below (see <c>SYNCING.md</c> in the codepuke repo for the marker contract).
///
/// <para>These are real tests: they compile and run in CI, so a published snippet can
/// never drift from the API. Every marked region is written to read as documentation:
/// assertions live outside the markers wherever they would clutter the extracted code.</para>
///
/// <para><b>Topic ids are shared across the four ports</b> (gobspect/Go, gobts/TypeScript,
/// pygob/Python, gobdotnet/C#). A topic renders as one tabbed block on the site, so the
/// variants should do the same thing with the same data. A topic id may appear at most
/// once per file and at most once per language across all repos; keeping every C#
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
        // Go: type Line struct { From, To Point }
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        var lineSchema = new GobSchema("Line",
            ("From", GobFieldType.StructOf(pointSchema)),
            ("To", GobFieldType.StructOf(pointSchema)));

        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["From"] = new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L },
            ["To"] = new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L },
        }, lineSchema);

        var line = Gob.Decode<GobObject>(data);
        var to = (GobObject)line["To"]!;
        long toX = (long)to["X"]!;
        // snippet:end

        Assert.Equal(3L, toX);
        Assert.Equal(4L, to["Y"]);
        var from = (GobObject)line["From"]!;
        Assert.Equal(1L, from["X"]);
        Assert.Equal(2L, from["Y"]);
    }

    [Fact]
    public void ZeroFieldsOmitted()
    {
        // snippet:start zero-fields-omitted
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        byte[] full = Gob.Encode(new Dictionary<string, object?>
        {
            ["X"] = 3L,
            ["Y"] = 4L,
        }, schema);

        // Y is zero, so gob omits it from the wire entirely...
        byte[] partial = Gob.Encode(new Dictionary<string, object?>
        {
            ["X"] = 3L,
            ["Y"] = 0L,
        }, schema);

        // ...and the decoder puts the zero value back on the way out.
        var decoded = Gob.Decode<GobObject>(partial);
        long y = (long)decoded["Y"]!;
        // snippet:end

        Assert.True(partial.Length < full.Length);
        Assert.Equal(3L, decoded["X"]);
        Assert.Equal(0L, y);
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
        byte[] data = Gob.Encode(new List<long> { 1, 2, 3 });

        // Slices decode as List<object?> when no target type is given.
        var items = (List<object?>)Gob.Decode(data)!;
        // snippet:end

        Assert.Equal(new object?[] { 1L, 2L, 3L }, items);
    }

    [Fact]
    public void EncodeMap()
    {
        // snippet:start encode-map
        byte[] data = Gob.Encode(new Dictionary<string, long> { ["one"] = 1, ["two"] = 2 });

        // Maps decode as Dictionary<object, object?> when no target type is given.
        var m = (Dictionary<object, object?>)Gob.Decode(data)!;
        // snippet:end

        Assert.Equal(1L, m["one"]);
        Assert.Equal(2L, m["two"]);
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
        enc.Encode(new Point { X = 3, Y = 4 });
        enc.Encode(new Point { X = 5, Y = 6 });

        stream.Position = 0;

        var dec = new GobDecoder(stream);
        var first = dec.Decode<GobObject>();
        var second = dec.Decode<GobObject>();
        // snippet:end

        Assert.Equal(3L, first["X"]);
        Assert.Equal(4L, first["Y"]);
        Assert.Equal(5L, second["X"]);
        Assert.Equal(6L, second["Y"]);
    }

    [Fact]
    public void EndOfStream()
    {
        var stream = new MemoryStream();
        var writer = new GobEncoder(stream);
        writer.Encode(new Point { X = 3, Y = 4 });
        writer.Encode(new Point { X = 5, Y = 6 });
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
        // Go: type Box struct { Value any } with a Point{3, 4} inside, registered
        // via gob.Register(Point{}). An interface field carries its concrete type
        // along with the value, so the decoder can hand back a fully typed
        // GobObject for it.
        var box = Gob.Decode<GobObject>(data);
        var inner = (GobObject)box["Value"]!;

        string concreteType = inner.GobType;
        // snippet:end

        Assert.Equal("Box", box.GobType);
        Assert.Equal("Point", concreteType);
        Assert.Equal(3L, inner["X"]);
        Assert.Equal(4L, inner["Y"]);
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
        // Works with google/uuid, gofrs/uuid, and satori/go.uuid alike: all three
        // marshal to the same 16-byte RFC 4122 big-endian form.
        var id = Gob.Decode<Guid>(data, DefaultCodecs.All);
        // snippet:end

        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), id);
    }

    [Fact]
    public void CustomMarshaler()
    {
        var stream = new MemoryStream();

        // snippet:start custom-marshaler
        // Go: type Celsius float64, a BinaryMarshaler that writes the temperature
        // as 8 big-endian IEEE 754 bytes. CelsiusCodec implements IGobCodec<double>
        // to speak that format; register it under the unqualified Go type name as
        // it appears on the wire. A schema field typed Marshaler("Celsius",
        // "binary") routes values through it.
        var codec = new CelsiusCodec();
        var schema = new GobSchema("Reading",
            ("Temp", GobFieldType.Marshaler("Celsius", "binary")));

        var encoder = new GobEncoder(stream);
        encoder.RegisterCodec("Celsius", codec);
        encoder.Encode(new Dictionary<string, object?> { ["Temp"] = 21.5 }, schema);

        stream.Position = 0;

        var decoder = new GobDecoder(stream);
        decoder.RegisterCodec("Celsius", codec);
        var reading = decoder.Decode<GobObject>();
        double celsius = (double)reading["Temp"]!;
        // snippet:end

        Assert.Equal(21.5, celsius);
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
        // Go: type Status string, a named primitive. A semantic type converts
        // your C# type to the underlying wire type on the way out. Here the C#
        // side is an enum, so the wire value is the PascalCase name "Active"
        // (a port that models Status as plain strings may write "active").
        var statusType = GobFieldType.SemanticString<Status>(
            decode: s => Enum.Parse<Status>(s),
            encode: t => t.ToString(),
            zero: Status.Unknown);

        var schema = new GobSchema("User",
            ("Name", GobFieldType.String),
            ("Status", statusType));

        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["Name"] = "Ada",
            ["Status"] = Status.Active,
        }, schema);
        // snippet:end

        // Semantic types are encoder-side only: the decoder yields the wire type.
        var decoded = Gob.Decode<GobObject>(data);
        Assert.Equal("Ada", decoded["Name"]);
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
public partial class Point  // `partial` lets the source generator build the schema,
{                           // reader and factory at compile time: no reflection
    public long X { get; set; }
    public long Y { get; set; }
}
// snippet:end

/// <summary>
/// Speaks the wire format of Go's <c>type Celsius float64</c>, a BinaryMarshaler
/// whose payload is the temperature as 8 big-endian IEEE 754 bytes.
/// Referenced by the <c>custom-marshaler</c> snippet.
/// </summary>
public sealed class CelsiusCodec : IGobCodec<double>
{
    public string MarshalerType => "binary";   // "gob", "binary", or "text"

    public double Decode(ReadOnlySpan<byte> data) =>
        BinaryPrimitives.ReadDoubleBigEndian(data);

    public byte[] Encode(double value)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buf, value);
        return buf;
    }
}

/// <summary>Stands in for Go's <c>type Status string</c> in the semantic-types snippet.</summary>
public enum Status
{
    Unknown,
    Active,
}
