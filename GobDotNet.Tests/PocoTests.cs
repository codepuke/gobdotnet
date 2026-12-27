using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Decoding into a class registered with <see cref="GobDecoder.Register{T}"/>, and
/// encoding [GobStruct] classes by their Go field names. A decoded value converts to
/// its property's type when it can and is a decode error naming the property and both
/// types when it cannot; before, a mismatch was skipped silently, leaving the property
/// at its default.
/// </summary>
public class PocoTests
{
    private static T DecodeAs<T>(string goName, byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
        where T : class, new()
    {
        var dec = new GobDecoder(new MemoryStream(data), codecs);
        dec.Register<T>(goName);
        return dec.Decode<T>();
    }

    private static byte[] Encode(GobSchema schema, Dictionary<string, object?> fields) =>
        Gob.Encode(fields, schema);

    // ── Conversions ───────────────────────────────────────────────────────────

    public class Numbers
    {
        public int I { get; set; }
        public short S { get; set; }
        public byte B { get; set; }
        public uint U { get; set; }
        public float F { get; set; }
        public long? N { get; set; }
        public TimeSpan Timeout { get; set; }
    }

    [Fact]
    public void Decode_ConvertsNumbersToThePropertyType()
    {
        var schema = new GobSchema("Numbers",
            ("I", GobFieldType.Int), ("S", GobFieldType.Int), ("B", GobFieldType.UInt),
            ("U", GobFieldType.UInt), ("F", GobFieldType.Float), ("N", GobFieldType.Int),
            ("Timeout", GobFieldType.Duration));
        var data = Encode(schema, new()
        {
            ["I"] = -7L, ["S"] = 300L, ["B"] = 200UL, ["U"] = 4_000_000_000UL, ["F"] = 1.5,
            ["N"] = 9L, ["Timeout"] = TimeSpan.FromSeconds(5),
        });

        var n = DecodeAs<Numbers>("Numbers", data);

        Assert.Equal((-7, (short)300, (byte)200, 4_000_000_000U, 1.5f, (long?)9L),
            (n.I, n.S, n.B, n.U, n.F, n.N));
        Assert.Equal(TimeSpan.FromSeconds(5), n.Timeout);
    }

    public class Collections
    {
        public List<int> Ints { get; set; } = [];
        public string[] Names { get; set; } = [];
        public IList<long> Longs { get; set; } = [];
        public Dictionary<string, int> Counts { get; set; } = [];
        public IReadOnlyDictionary<long, List<string>> Groups { get; set; } = new Dictionary<long, List<string>>();
    }

    [Fact]
    public void Decode_ConvertsSlicesAndMapsElementByElement()
    {
        var schema = new GobSchema("Collections",
            ("Ints", GobFieldType.SliceOf(GobFieldType.Int)),
            ("Names", GobFieldType.SliceOf(GobFieldType.String)),
            ("Longs", GobFieldType.SliceOf(GobFieldType.Int)),
            ("Counts", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)),
            ("Groups", GobFieldType.MapOf(GobFieldType.Int, GobFieldType.SliceOf(GobFieldType.String))));
        var data = Encode(schema, new()
        {
            ["Ints"] = new List<object?> { 1L, 2L },
            ["Names"] = new List<object?> { "a", "b" },
            ["Longs"] = new List<object?> { 3L },
            ["Counts"] = new Dictionary<object, object?> { ["x"] = 1L },
            ["Groups"] = new Dictionary<object, object?> { [5L] = new List<object?> { "p", "q" } },
        });

        var c = DecodeAs<Collections>("Collections", data);

        Assert.Equal([1, 2], c.Ints);
        Assert.Equal(["a", "b"], c.Names);
        Assert.Equal([3L], c.Longs);
        Assert.Equal(1, c.Counts["x"]);
        Assert.Equal(["p", "q"], c.Groups[5]);
    }

    public class Line
    {
        public Point2 From { get; set; } = new();
        public Point2? To { get; set; }
    }

    public class Point2
    {
        public long X { get; set; }
        public long Y { get; set; }
    }

    [Fact]
    public void Decode_NestedStruct_PopulatesTheNestedClass()
    {
        // Only Line is registered: its Point fields decode as GobObject and become
        // the property's class.
        var point = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var schema = new GobSchema("Line", ("From", GobFieldType.StructOf(point)), ("To", GobFieldType.StructOf(point)));
        var data = Encode(schema, new()
        {
            ["From"] = new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L },
            ["To"] = new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L },
        });

        var line = DecodeAs<Line>("Line", data);

        Assert.Equal((1L, 2L), (line.From.X, line.From.Y));
        Assert.Equal((3L, 4L), (line.To!.X, line.To.Y));
    }

    public class EventPoco
    {
        public string Name { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public Guid ID { get; set; }
    }

    [Fact]
    public void Decode_MarshalerFields_WithCodecs()
    {
        var evt = DecodeAs<EventPoco>("Event", File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "struct_event.gob")), DefaultCodecs.All);

        Assert.Equal("launch", evt.Name);
        Assert.Equal(TimeSpan.FromMinutes(330), evt.At.Offset);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), evt.ID);
    }

    // ── Mismatches are decode errors ──────────────────────────────────────────

    public class StringX
    {
        public string X { get; set; } = "";
    }

    public class IntX
    {
        public int X { get; set; }
    }

    public class IntsX
    {
        public List<int> X { get; set; } = [];
    }

    [Fact]
    public void Decode_ValueOfAnotherType_NamesThePropertyAndBothTypes()
    {
        var data = Encode(new GobSchema("P", ("X", GobFieldType.Int)), new() { ["X"] = 5L });

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<StringX>("P", data));

        Assert.Contains("StringX.X", ex.Message);
        Assert.Contains("String", ex.Message);
        Assert.Contains("Int64", ex.Message);
    }

    [Fact]
    public void Decode_IntegerOutOfThePropertysRange_IsADecodeError()
    {
        var data = Encode(new GobSchema("P", ("X", GobFieldType.Int)), new() { ["X"] = 1L << 40 });

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<IntX>("P", data));

        Assert.Contains("IntX.X", ex.Message);
        Assert.Contains("out of its range", ex.Message);
    }

    [Fact]
    public void Decode_SliceElementOfAnotherType_IsADecodeError()
    {
        var data = Encode(new GobSchema("P", ("X", GobFieldType.SliceOf(GobFieldType.String))),
            new() { ["X"] = new List<object?> { "a" } });

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<IntsX>("P", data));

        Assert.Contains("IntsX.X", ex.Message);
        Assert.Contains("List<Int32>", ex.Message);
        Assert.Contains("element 0", ex.Message);
    }

    [Fact]
    public void Decode_MarshalerWithoutACodec_SaysToRegisterOne()
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "struct_event.gob"));

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<EventPoco>("Event", data));

        Assert.Contains("EventPoco.At", ex.Message);
        Assert.Contains("DateTimeOffset", ex.Message);
        Assert.Contains("GobEncoded", ex.Message);
        Assert.Contains("DefaultCodecs.All", ex.Message);
    }

    [Fact]
    public void Decode_FieldTheClassLacks_IsSkipped()
    {
        // As in Go, a field with no matching property is ignored, not an error.
        var data = Encode(new GobSchema("P", ("X", GobFieldType.Int), ("Extra", GobFieldType.String)),
            new() { ["X"] = 5L, ["Extra"] = "ignored" });

        Assert.Equal(5, DecodeAs<IntX>("P", data).X);
    }

    // ── [GobField(Name)] on both paths ────────────────────────────────────────

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Scored")]
    public class Scored
    {
        [GobField(Name = "go_score")] public double Score { get; set; }
        public string Label { get; set; } = "";
    }
#pragma warning restore GOB001

    [Fact]
    public void RenamedProperty_IsEncodedAndDecodedUnderItsGoName()
    {
        // The encoder looked properties up by Go name, so a renamed one was never written.
        var bytes = Gob.Encode(new Scored { Score = 9.5, Label = "a" });

        var obj = Gob.Decode<GobObject>(bytes);
        Assert.Equal(9.5, obj["go_score"]);

        var back = DecodeAs<Scored>("Scored", bytes);
        Assert.Equal((9.5, "a"), (back.Score, back.Label));
    }
}

/// <summary>
/// A Go float64 into a <c>float</c> property: as Go's decoder does for a float32, a
/// finite value beyond <see cref="float.MaxValue"/> is out of range, on both paths;
/// infinities, NaN and values too small for a float (which become 0) are not.
/// </summary>
public partial class FloatRangeTests
{
    [GobStruct("F")]
    public partial class FloatGenerated { public float V { get; set; } }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("F")]
    public class FloatReflected { public float V { get; set; } }
#pragma warning restore GOB001

    private static readonly GobSchema F = new("F", ("V", GobFieldType.Float));

    private static float DecodeAs<T>(double v, Func<T, float> get)
    {
        var dec = new GobDecoder(new MemoryStream(Gob.Encode(new Dictionary<string, object?> { ["V"] = v }, F)));
        dec.Register<T>("F");
        return get(dec.Decode<T>());
    }

    [Theory]
    [InlineData(1e300)]
    [InlineData(-1e300)]
    [InlineData(3.5e38)]
    public void FiniteValueBeyondFloat_IsOutOfRange(double v)
    {
        var generated = Assert.Throws<GobDecodeException>(() => DecodeAs<FloatGenerated>(v, x => x.V));
        var reflected = Assert.Throws<GobDecodeException>(() => DecodeAs<FloatReflected>(v, x => x.V));
        Assert.Contains("out of its range", generated.Message);
        Assert.Equal(generated.Message, reflected.Message.Replace("FloatReflected", "FloatGenerated"));
    }

    [Theory]
    [InlineData(double.PositiveInfinity, float.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, float.NegativeInfinity)]
    [InlineData(3.4028234663852886e38, float.MaxValue)]
    [InlineData(1e-50, 0f)]
    [InlineData(1.5, 1.5f)]
    public void OtherValues_Convert(double v, float expected)
    {
        Assert.Equal(expected, DecodeAs<FloatGenerated>(v, x => x.V));
        Assert.Equal(expected, DecodeAs<FloatReflected>(v, x => x.V));
    }

    [Fact]
    public void NaN_Converts()
    {
        Assert.True(float.IsNaN(DecodeAs<FloatGenerated>(double.NaN, x => x.V)));
        Assert.True(float.IsNaN(DecodeAs<FloatReflected>(double.NaN, x => x.V)));
    }
}
