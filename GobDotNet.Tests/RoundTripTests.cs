using GobDotNet;
using static GobDotNet.Tests.NestedInterfaceShapes;

namespace GobDotNet.Tests;

/// <summary>
/// Layer 3: C# encode → C# decode round-trips. Catches asymmetric bugs.
/// </summary>
public class RoundTripTests
{
    // ── Scalars ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(42L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void RoundTrip_Int(long value)
    {
        Assert.Equal(value, Gob.Decode<long>(Gob.Encode(value)));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(ulong.MaxValue)]
    public void RoundTrip_UInt(ulong value)
    {
        Assert.Equal(value, Gob.Decode<ulong>(Gob.Encode(value)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTrip_Bool(bool value)
    {
        Assert.Equal(value, Gob.Decode<bool>(Gob.Encode(value)));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(3.14)]
    [InlineData(-2.718)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void RoundTrip_Float(double value)
    {
        Assert.Equal(value, Gob.Decode<double>(Gob.Encode(value)));
    }

    [Fact]
    public void RoundTrip_Float_NaN()
    {
        Assert.True(double.IsNaN(Gob.Decode<double>(Gob.Encode(double.NaN))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("unicode: 日本語")]
    public void RoundTrip_String(string value)
    {
        Assert.Equal(value, Gob.Decode<string>(Gob.Encode(value)));
    }

    [Fact]
    public void RoundTrip_Bytes()
    {
        var value = new byte[] { 0x01, 0x02, 0x03, 0xFF };
        Assert.Equal(value, Gob.Decode<byte[]>(Gob.Encode(value)));
    }

    // ── Structs ──────────────────────────────────────────────────────────────

    [Fact]
    public void RoundTrip_SimpleStruct()
    {
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var value = new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L };

        var decoded = Gob.Decode<GobObject>(Gob.Encode(value, schema));
        Assert.Equal(1L, decoded["X"]);
        Assert.Equal(2L, decoded["Y"]);
    }

    [Fact]
    public void RoundTrip_MixedStruct()
    {
        var schema = new GobSchema("MixedStruct",
            ("Name", GobFieldType.String),
            ("Age", GobFieldType.Int),
            ("Score", GobFieldType.Float),
            ("Active", GobFieldType.Bool));
        var value = new Dictionary<string, object?>
        {
            ["Name"] = "Alice",
            ["Age"] = 30L,
            ["Score"] = 9.5,
            ["Active"] = true
        };

        var decoded = Gob.Decode<GobObject>(Gob.Encode(value, schema));
        Assert.Equal("Alice", decoded["Name"]);
        Assert.Equal(30L, decoded["Age"]);
        Assert.Equal(9.5, decoded["Score"]);
        Assert.Equal(true, decoded["Active"]);
    }

    [Fact]
    public void RoundTrip_ZeroFields()
    {
        var schema = new GobSchema("PartialStruct",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Int),
            ("Extra", GobFieldType.Float));
        var value = new Dictionary<string, object?>
        {
            ["Name"] = "test",
            ["Value"] = 0L,
            ["Extra"] = 0.0
        };

        var decoded = Gob.Decode<GobObject>(Gob.Encode(value, schema));
        Assert.Equal("test", decoded["Name"]);
        Assert.Equal(0L, decoded["Value"]);
        Assert.Equal(0.0, decoded["Extra"]);
    }

    [Fact]
    public void RoundTrip_NestedStruct()
    {
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var outerSchema = new GobSchema("NestedStruct",
            ("Label", GobFieldType.String),
            ("Origin", GobFieldType.StructOf(pointSchema)));
        var value = new Dictionary<string, object?>
        {
            ["Label"] = "origin",
            ["Origin"] = new Dictionary<string, object?> { ["X"] = 5L, ["Y"] = 10L }
        };

        var decoded = Gob.Decode<GobObject>(Gob.Encode(value, outerSchema));
        Assert.Equal("origin", decoded["Label"]);
        var origin = Assert.IsType<GobObject>(decoded["Origin"]);
        Assert.Equal(5L, origin["X"]);
        Assert.Equal(10L, origin["Y"]);
    }

    [Fact]
    public void RoundTrip_GobObject_ReEncode()
    {
        // Decode a Go-produced struct, then re-encode and decode again.
        var gobFile = Path.Combine(AppContext.BaseDirectory, "testdata", "struct_simple.gob");
        var original = Gob.Decode<GobObject>(File.ReadAllBytes(gobFile));

        var reEncoded = Gob.Encode(original);
        var roundTripped = Gob.Decode<GobObject>(reEncoded);

        Assert.Equal(original["X"], roundTripped["X"]);
        Assert.Equal(original["Y"], roundTripped["Y"]);
    }

    // ── Collections ──────────────────────────────────────────────────────────

    [Fact]
    public void RoundTrip_SliceOfLong()
    {
        var list = new List<long> { 10L, 20L, 30L };
        var decoded = Assert.IsType<List<object?>>(Gob.Decode(Gob.Encode(list)));
        Assert.Equal(new object?[] { 10L, 20L, 30L }, decoded);
    }

    [Fact]
    public void RoundTrip_SliceOfString()
    {
        var list = new List<string> { "a", "b", "c" };
        var decoded = Assert.IsType<List<object?>>(Gob.Decode(Gob.Encode(list)));
        Assert.Equal(new object?[] { "a", "b", "c" }, decoded);
    }

    [Fact]
    public void RoundTrip_MapStringLong()
    {
        var dict = new Dictionary<string, long> { ["x"] = 1L, ["y"] = 2L };
        var decoded = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(Gob.Encode(dict)));
        Assert.Equal(1L, decoded["x"]);
        Assert.Equal(2L, decoded["y"]);
    }

    [Fact]
    public void RoundTrip_MultiMessage_SharedEncoder()
    {
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Encode(new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L }, schema);
        enc.Encode(new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L }, schema);

        ms.Position = 0;
        var dec = new GobDecoder(ms);
        var v1 = dec.Decode<GobObject>();
        var v2 = dec.Decode<GobObject>();

        Assert.Equal(1L, v1["X"]); Assert.Equal(2L, v1["Y"]);
        Assert.Equal(3L, v2["X"]); Assert.Equal(4L, v2["Y"]);
    }

    // ── POCO round-trip ───────────────────────────────────────────────────────

    [Fact]
    public void RoundTrip_PocoStruct()
    {
        var value = new TestPoint { X = 7L, Y = 9L };
        var encoded = Gob.Encode(value);
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal(7L, decoded["X"]);
        Assert.Equal(9L, decoded["Y"]);
    }

    [GobStruct("Point")]
    public class TestPoint
    {
        public long X { get; set; }
        public long Y { get; set; }
    }

    // ── GobDecoder public API coverage ────────────────────────────────────────

    [Fact]
    public void TryDecode_Typed_ReturnsTrueAndValue()
    {
        var data = Gob.Encode(77L);
        var dec = new GobDecoder(new MemoryStream(data));
        Assert.True(dec.TryDecode<long>(out var val));
        Assert.Equal(77L, val);
    }

    [Fact]
    public void TryDecode_Typed_ReturnsFalseAtEndOfStream()
    {
        var dec = new GobDecoder(new MemoryStream());
        Assert.False(dec.TryDecode<long>(out _));
    }

    [Fact]
    public void Decode_Typed_ThrowsInvalidCastForTypeMismatch()
    {
        var data = Gob.Encode(42L);
        Assert.Throws<InvalidCastException>(() => Gob.Decode<string>(data));
    }

    [Fact]
    public void GobDecoder_RegisterCodec_PostConstruction_UsesNewCodec()
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "scalar_time.gob"));
        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.RegisterCodec("Time", TimeCodec.Instance);
        var result = dec.Decode<DateTimeOffset>();
        Assert.Equal(new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero), result);
    }

    // ── GobEncoder public API coverage ────────────────────────────────────────

    [Fact]
    public void GobEncoder_RegisterCodec_PostConstruction_UsesNewCodec()
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.RegisterCodec("Time", TimeCodec.Instance);
        enc.Encode(DateTimeOffset.UnixEpoch);

        ms.Position = 0;
        var dec = new GobDecoder(ms, DefaultCodecs.All);
        var result = dec.Decode<DateTimeOffset>();
        Assert.Equal(DateTimeOffset.UnixEpoch, result);
    }

    [Fact]
    public void GobEncoder_UnsupportedTopLevelType_ThrowsGobEncodeException()
    {
        Assert.Throws<GobEncodeException>(() => Gob.Encode(new Uri("http://x")));
    }

    [Fact]
    public void GobEncoder_MarshalerWithoutCodec_ThrowsGobEncodeException()
    {
        // DateTimeOffset maps to a marshaler type; encoding without codecs should throw.
        Assert.Throws<GobEncodeException>(() => Gob.Encode(DateTimeOffset.UtcNow));
    }

    // ── Interface value round-trip ────────────────────────────────────────────

    [Fact]
    public void RoundTrip_InterfaceField_NewConcreteType()
    {
        // As in encoding/gob, the concrete type's definition ends the value's first
        // message and the value continues in the next; the decoder picks it up there.
        var pointSchema = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var containerSchema = new GobSchema("Container",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Interface));

        var pointValue = new GobObject("main.Point", pointSchema,
        [
            new KeyValuePair<string, object?>("X", 7L),
            new KeyValuePair<string, object?>("Y", 13L)
        ]);

        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Encode(new Dictionary<string, object?> { ["Name"] = "hello", ["Value"] = pointValue },
            containerSchema);

        ms.Position = 0;
        var dec = new GobDecoder(ms);
        var container = dec.Decode<GobObject>();

        Assert.Equal("Container", container.GobType);
        Assert.Equal("hello", container["Name"]);
        var inner = Assert.IsType<GobObject>(container["Value"]);
        Assert.Equal("Point", inner.GobType);
        Assert.Equal(7L, inner["X"]);
        Assert.Equal(13L, inner["Y"]);
    }

    // ── Nested interfaces ─────────────────────────────────────────────────────
    //
    // An interface holding a struct holding an interface whose concrete type the
    // stream has not defined yet. GoVerifyTests checks Go decodes the same bytes.

    private static List<GobObject> DecodeAll(byte[] data)
    {
        var decoder = new GobDecoder(new MemoryStream(data));
        var values = new List<GobObject>();
        while (decoder.TryDecode(out object? v))
            values.Add(Assert.IsType<GobObject>(v));
        return values;
    }

    private static long LeafX(object? leaf)
    {
        var obj = Assert.IsType<GobObject>(leaf);
        Assert.Equal("Leaf", obj.GobType);
        return (long)obj["X"]!;
    }

    [Fact]
    public void RoundTrip_NestedInterface_TwoLevels()
    {
        var values = DecodeAll(EncodeAll(
            Outer(Inner(Leaf(1)), "a"),
            Outer(Inner(Leaf(2)), "b"),
            Outer(null, "c")));

        Assert.Equal(3, values.Count);
        Assert.Equal(1L, LeafX(Assert.IsType<GobObject>(values[0]["I"])["J"]));
        Assert.Equal(2L, LeafX(Assert.IsType<GobObject>(values[1]["I"])["J"]));
        Assert.Null(values[2]["I"]);
        Assert.Equal(new[] { "a", "b", "c" }, values.Select(v => (string)v["Tail"]!));
    }

    [Fact]
    public void RoundTrip_NestedInterface_ThreeLevels()
    {
        var values = DecodeAll(EncodeAll(
            Outer(Mid(Inner(Leaf(5))), "x"),
            Outer(Mid(Inner(Leaf(6))), "y")));

        Assert.Equal(2, values.Count);
        for (int i = 0; i < 2; i++)
        {
            var mid = Assert.IsType<GobObject>(values[i]["I"]);
            var inner = Assert.IsType<GobObject>(mid["K"]);
            Assert.Equal(5L + i, LeafX(inner["J"]));
        }
        Assert.Equal("y", values[1]["Tail"]);
    }

    [Fact]
    public void RoundTrip_NestedInterface_HoldingSliceAndMapOfInterfaces()
    {
        var values = DecodeAll(EncodeAll(
            Outer(Bag(10), "first"),
            Outer(Bag(20), "second")));

        Assert.Equal(2, values.Count);
        for (int i = 0; i < 2; i++)
        {
            long n = 10 * (i + 1);
            var bag = Assert.IsType<GobObject>(values[i]["I"]);
            var items = Assert.IsType<List<object?>>(bag["Items"]);
            Assert.Equal(2, items.Count);
            Assert.Equal(n, LeafX(items[0]));
            Assert.Equal(n + 1, LeafX(Assert.IsType<GobObject>(items[1])["J"]));
            var index = Assert.IsType<Dictionary<object, object?>>(bag["Index"]);
            Assert.Equal(n + 3, LeafX(index["k"]));
        }
        Assert.Equal("second", values[1]["Tail"]);
    }

    [Fact]
    public void RoundTrip_TopLevelSliceOfInterfaces()
    {
        var data = Gob.Encode(new List<object>
        {
            Leaf(1), Leaf(2),
            Inner(Leaf(3)),
        });

        var items = Assert.IsType<List<object?>>(Gob.Decode(data));
        Assert.Equal(3, items.Count);
        Assert.Equal(1L, LeafX(items[0]));
        Assert.Equal(2L, LeafX(items[1]));
        Assert.Equal(3L, LeafX(Assert.IsType<GobObject>(items[2])["J"]));
    }

    [Fact]
    public void RoundTrip_InterfaceInsideNestedStruct_KeepsLaterFields()
    {
        var values = DecodeAll(EncodeAll(
            Wrapper(Outer(
                Inner(Leaf(7)), "in"), "after")));

        var outer = Assert.IsType<GobObject>(Assert.Single(values)["In"]);
        Assert.Equal(7L, LeafX(Assert.IsType<GobObject>(outer["I"])["J"]));
        Assert.Equal("in", outer["Tail"]);
        Assert.Equal("after", values[0]["After"]);
    }

    [Fact]
    public void RoundTrip_TypeSentAtTopLevel_ThenInAnInterface()
    {
        // Leaf is defined with the first value; the decoder rejects a second definition.
        var values = DecodeAll(EncodeAll(
            Leaf(1),
            Outer(Leaf(2), "t")));

        Assert.Equal(2, values.Count);
        Assert.Equal(1L, LeafX(values[0]));
        Assert.Equal(2L, LeafX(values[1]["I"]));
    }

    // ── Recursive types ───────────────────────────────────────────────────────

    private static List<long> NodeValues(object? node)
    {
        var vals = new List<long>();
        for (var n = node as GobObject; n != null; n = n["Next"] as GobObject)
            vals.Add((long)n["Val"]!);
        return vals;
    }

    [Fact]
    public void RoundTrip_RecursiveType_DecodedFromGoAndReencoded()
    {
        // A decoded Node's schema refers to itself; encoding it once recursed forever
        // allocating type IDs, a fatal stack overflow.
        var node = Gob.Decode<GobObject>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "recursive_type.gob")));

        var again = Gob.Decode<GobObject>(Gob.Encode<object>(node));

        Assert.Equal(new long[] { 1, 2, 3 }, NodeValues(again));
        Assert.Same(again.Schema, Assert.IsType<StructType>(again.Schema.Fields[1].Type).Schema);
    }

    [Fact]
    public void Encode_DeepNesting_OnASmallStack_IsRejectedNotFatal()
    {
        var fields = new List<(string, GobFieldType)>();
        var schema = new GobSchema("Node", fields);
        fields.Add(("Val", GobFieldType.Int));
        fields.Add(("Next", GobFieldType.StructOf(schema)));
        GobObject? list = null;
        for (int i = 0; i < 100_000; i++)
            list = new GobObject("Node", schema, [new("Val", (long)i), new("Next", list)]);

        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try { Gob.Encode<object>(list!); }
            catch (Exception ex) { caught = ex; }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        var error = Assert.IsType<GobEncodeException>(caught);
        Assert.Contains("maxStackSize", error.Message);
    }

    // ── User codecs through the constructor ───────────────────────────────────

    [Fact]
    public void ConstructorCodec_UserCodec_DecodesThroughGobDecode()
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "scalar_uuid.gob"));
        var decoded = Gob.Decode(bytes, new Dictionary<string, IGobCodec> { ["UUID"] = new UuidHexCodec() });
        Assert.Equal("6ba7b8109dad11d180b400c04fd430c8", decoded);
    }

    [Fact]
    public void ConstructorCodec_UserCodec_RoundTripsThroughGobEncodeAndDecode()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["Celsius"] = new CelsiusCodec() };
        var schema = new GobSchema("Reading", ("Temp", GobFieldType.Marshaler("Celsius", "binary")));

        byte[] bytes = Gob.Encode(new Dictionary<string, object?> { ["Temp"] = 21.5 }, schema, codecs);
        var reading = Gob.Decode<GobObject>(bytes, codecs);

        Assert.Equal(21.5, reading["Temp"]);
    }

    [Fact]
    public void ConstructorCodec_UserCodec_RoundTripsThroughEncoderAndDecoderConstructors()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["Celsius"] = new CelsiusCodec() };
        var schema = new GobSchema("Reading", ("Temp", GobFieldType.Marshaler("Celsius", "binary")));
        var stream = new MemoryStream();

        new GobEncoder(stream, codecs).Encode(new Dictionary<string, object?> { ["Temp"] = -4.25 }, schema);
        stream.Position = 0;
        var reading = new GobDecoder(stream, codecs).Decode<GobObject>();

        Assert.Equal(-4.25, reading["Temp"]);
    }

    [Fact]
    public void UserCodec_BoxedMembers_ComeFromTheTypedOnes()
    {
        IGobCodec codec = new CelsiusCodec();
        Assert.Equal(typeof(double), codec.ValueType);
        byte[] bytes = codec.EncodeObject(21.5);
        Assert.Equal(21.5, codec.DecodeObject(bytes));
    }

    [Fact]
    public void Codec_ValueOfAnotherType_IsAnEncodeError()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["Celsius"] = new CelsiusCodec() };
        var schema = new GobSchema("Reading", ("Temp", GobFieldType.Marshaler("Celsius", "binary")));
        var ex = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["Temp"] = "warm" }, schema, codecs));
        Assert.Contains("encodes Double, not String", ex.Message);
    }

    [Fact]
    public void Codec_WithAnUnknownMarshalerType_IsRejectedAtRegistration()
    {
        var codecs = new Dictionary<string, IGobCodec> { ["X"] = new BadKindCodec() };
        Assert.Throws<ArgumentException>(() => new GobDecoder(new MemoryStream(), codecs));
        Assert.Throws<ArgumentException>(() => new GobEncoder(new MemoryStream(), codecs));
        Assert.Throws<ArgumentException>(() => new GobDecoder(new MemoryStream()).RegisterCodec("X", new BadKindCodec()));
    }

    /// <summary>Decodes a UUID to its 32 hex digits.</summary>
    private sealed class UuidHexCodec : IGobCodec<string>
    {
        public string MarshalerType => "binary";
        public string Decode(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(data);
        public byte[] Encode(string value) => Convert.FromHexString(value);
    }

    private sealed class BadKindCodec : IGobCodec<long>
    {
        public string MarshalerType => "json";
        public long Decode(ReadOnlySpan<byte> data) => 0;
        public byte[] Encode(long value) => [];
    }

    // ── GobFieldType.ArrayOf round-trip ───────────────────────────────────────

    [Fact]
    public void RoundTrip_ArrayOf_FixedLengthInts()
    {
        // GobFieldType.ArrayOf creates a Go-style fixed-length array (distinct from slice).
        var schema = new GobSchema("S", ("Vals", GobFieldType.ArrayOf(GobFieldType.Int, 3)));
        var value = new Dictionary<string, object?>
        {
            ["Vals"] = new List<object?> { 10L, 20L, 30L }
        };

        var encoded = Gob.Encode(value, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        var vals = Assert.IsType<object?[]>(decoded["Vals"]);
        Assert.Equal(3, vals.Length);
        Assert.Equal(10L, vals[0]);
        Assert.Equal(20L, vals[1]);
        Assert.Equal(30L, vals[2]);
    }
}
