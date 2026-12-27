using System.Text.Json;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <see cref="GobInterface"/> puts a value of any type in an interface: a number,
/// string, slice or map, a struct under a chosen name, or another interface value; at
/// the top level it is a top-level interface value. Before, only structs could go in an
/// interface.
/// </summary>
public class GobInterfaceTests
{
    internal static readonly GobSchema PointSchema =
        new("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));

    internal static readonly GobSchema ContainerSchema = new("Container", ("Value", GobFieldType.Interface));

    private static object? RoundTripInContainer(object? value) =>
        Gob.Decode<GobObject>(Gob.Encode(new Dictionary<string, object?> { ["Value"] = value }, ContainerSchema))["Value"];

    public static TheoryData<string, GobInterface, object?> Values => new()
    {
        { "int", new GobInterface("int", GobFieldType.Int, 42L), 42L },
        { "int from an int", new GobInterface("int", GobFieldType.Int, 42), 42L },
        { "string", new GobInterface("string", GobFieldType.String, "hi"), "hi" },
        { "float64", new GobInterface("float64", GobFieldType.Float, 2.5), 2.5 },
        { "bool", new GobInterface("bool", GobFieldType.Bool, true), true },
        { "uint", new GobInterface("uint", GobFieldType.UInt, 7UL), 7UL },
        { "[]uint8", new GobInterface("[]uint8", GobFieldType.Bytes, new byte[] { 1, 2 }), new byte[] { 1, 2 } },
        { "zero int", new GobInterface("int", GobFieldType.Int, 0L), 0L },
        { "null sends the zero value", new GobInterface("string", GobFieldType.String, null), "" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Scalar_InAnInterfaceField_RoundTrips(string why, GobInterface value, object? expected)
    {
        Assert.Equal(expected, RoundTripInContainer(value));
        _ = why;
    }

    [Fact]
    public void SliceAndMap_InAnInterfaceField_RoundTrip()
    {
        Assert.Equal(new List<object?> { 1L, 2L, 3L },
            RoundTripInContainer(new GobInterface("[]int", GobFieldType.SliceOf(GobFieldType.Int), new long[] { 1, 2, 3 })));
        Assert.Equal(new List<object?> { "a", "b" },
            RoundTripInContainer(new GobInterface("[]string", GobFieldType.SliceOf(GobFieldType.String), new[] { "a", "b" })));
        var map = Assert.IsType<Dictionary<object, object?>>(RoundTripInContainer(
            new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
                new Dictionary<string, long> { ["x"] = 1 })));
        Assert.Equal(1L, map["x"]);
    }

    [Fact]
    public void Struct_InAGobInterface_AndWithoutOne_EncodeAlike()
    {
        var point = new GobObject("main.Point", PointSchema, [new("X", 1L), new("Y", 2L)]);
        var wrapped = new GobInterface("main.Point", GobFieldType.StructOf(PointSchema),
            new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L });

        var plain = Gob.Encode(new Dictionary<string, object?> { ["Value"] = point }, ContainerSchema);
        var viaWrapper = Gob.Encode(new Dictionary<string, object?> { ["Value"] = wrapped }, ContainerSchema);

        Assert.Equal(plain, viaWrapper);
    }

    [Fact]
    public void NestedGobInterface_RoundTrips()
    {
        var nested = new GobInterface("[]interface {}", GobFieldType.SliceOf(GobFieldType.Interface), new object?[]
        {
            new GobInterface("int", GobFieldType.Int, 7L),
            new GobInterface("[]string", GobFieldType.SliceOf(GobFieldType.String), new[] { "s" }),
            new GobObject("main.Point", PointSchema, [new("X", 3L), new("Y", 4L)]),
            null,
        });

        var value = Assert.IsType<List<object?>>(RoundTripInContainer(nested));

        Assert.Equal(7L, value[0]);
        Assert.Equal(new List<object?> { "s" }, value[1]);
        Assert.Equal(3L, ((GobObject)value[2]!)["X"]);
        Assert.Null(value[3]);
    }

    [Fact]
    public void TopLevelGobInterface_IsATopLevelInterfaceValue()
    {
        var bytes = Gob.Encode(new GobInterface("int", GobFieldType.Int, 42L));

        // Go's bytes for var x any = 42; Encode(&x). One message: its length, the
        // interface type ID (8), the singleton delta, then the interface value: name
        // "int", the int type ID (2), a byte count, and the value in its own singleton
        // wrapper.
        Assert.Equal(new byte[] { 0x0a, 0x10, 0x00, 0x03, (byte)'i', (byte)'n', (byte)'t', 0x04, 0x02, 0x00, 0x54 }, bytes);
        Assert.Equal(42L, Gob.Decode(bytes));
    }

    [Fact]
    public void TopLevelGobInterface_WithANewConcreteType_RoundTrips()
    {
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
            new Dictionary<string, long> { ["x"] = 1 }));
        enc.Encode(new GobInterface("main.Point", GobFieldType.StructOf(PointSchema),
            new Dictionary<string, object?> { ["X"] = 5L }));
        enc.Encode(new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
            new Dictionary<string, long> { ["y"] = 2 }));
        stream.Position = 0;
        var dec = new GobDecoder(stream);

        Assert.Equal(1L, Assert.IsType<Dictionary<object, object?>>(dec.Decode())["x"]);
        Assert.Equal(5L, Assert.IsType<GobObject>(dec.Decode())["X"]);
        Assert.Equal(2L, Assert.IsType<Dictionary<object, object?>>(dec.Decode())["y"]);
    }

    [Fact]
    public void DocsExample_Encodes()
    {
        // The example in docs/03-encoding.md and the README.
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);

        var schema = new GobSchema("Container", ("Value", GobFieldType.Interface));

        enc.Encode(new Dictionary<string, object?>
        {
            ["Value"] = new GobInterface("int", GobFieldType.Int, 42L),
        }, schema);

        // A map in an interface. The Go reader must gob.Register(map[string]int{}).
        var counts = new GobInterface("map[string]int",
            GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
            new Dictionary<string, long> { ["x"] = 1 });
        enc.Encode(new Dictionary<string, object?> { ["Value"] = counts }, schema);

        // At the top level it is a top-level interface value: in Go, var v any; dec.Decode(&v).
        enc.Encode(new GobInterface("string", GobFieldType.String, "hello"));

        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal(42L, dec.Decode<GobObject>()["Value"]);
        Assert.Equal(1L, ((Dictionary<object, object?>)dec.Decode<GobObject>()["Value"]!)["x"]);
        Assert.Equal("hello", dec.Decode());
    }

    [Fact]
    public void GobInterface_AsAMapKey()
    {
        var bytes = Gob.Encode(new Dictionary<object, long>
        {
            [GobNil.Value] = 1,
            [new GobInterface("string", GobFieldType.String, "a")] = 2,
        });

        var map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(bytes));
        Assert.Equal(1L, map[GobNil.Value]);
        Assert.Equal(2L, map["a"]);
    }

    [Fact]
    public void GobInterface_OutsideAnInterfaceSlot_IsRejected()
    {
        var schema = new GobSchema("S", ("N", GobFieldType.Int));
        var ex = Assert.Throws<GobEncodeException>(() => Gob.Encode(
            new Dictionary<string, object?> { ["N"] = new GobInterface("int", GobFieldType.Int, 1L) }, schema));
        Assert.Contains("GobFieldType.Interface", ex.Message);
    }

    [Fact]
    public void ValueWithoutAGoName_SaysToUseGobInterface()
    {
        var ex = Assert.Throws<GobEncodeException>(() => RoundTripInContainer(42L));
        Assert.Contains(nameof(GobInterface), ex.Message);
    }

    [Fact]
    public void Constructor_RejectsAnEmptyName()
    {
        Assert.Throws<ArgumentException>(() => new GobInterface("", GobFieldType.Int, 1L));
        Assert.Throws<ArgumentNullException>(() => new GobInterface(null!, GobFieldType.Int, 1L));
        Assert.Throws<ArgumentNullException>(() => new GobInterface("int", null!, 1L));
    }
}

/// <summary>
/// Go's decoder refuses an interface's concrete type name over 1,024 bytes of UTF-8,
/// and so does gobdotnet's, so the encoder refuses to write one: from a
/// <see cref="GobInterface"/>, a registered name, or a decoded value's
/// <see cref="GobObject.GoName"/>. Exactly 1,024 bytes is fine.
/// </summary>
public class InterfaceNameLimitTests
{
    private static readonly GobSchema Leaf = new("Leaf", ("X", GobFieldType.Int));

    [Fact]
    public void NameOf1024Bytes_RoundTrips()
    {
        string name = new('n', 1024);
        var back = Assert.IsType<GobObject>(Gob.Decode(Gob.Encode(new GobInterface(name, GobFieldType.StructOf(Leaf),
            new GobObject("Leaf", Leaf, [new("X", 1L)])))));
        Assert.Equal(name, back.GoName);
        // Two-byte characters count by their UTF-8 bytes: 512 of them are 1,024 bytes.
        Assert.Equal(1L, Gob.Decode(Gob.Encode(new GobInterface(new string('é', 512), GobFieldType.Int, 1L))));
    }

    [Fact]
    public void LongerName_IsAnEncodeError_WhereverItComesFrom()
    {
        string name = new('n', 1025);
        const string message = "interface type name of 1025 bytes exceeds the 1024-byte limit Go's decoder accepts";

        var error = Assert.Throws<ArgumentException>(() => new GobInterface(name, GobFieldType.Int, 1L));
        Assert.Contains(message, error.Message);
        error = Assert.Throws<ArgumentException>(() => new GobEncoder(new MemoryStream()).Register(name, Leaf));
        Assert.Contains(message, error.Message);
        Assert.Throws<ArgumentException>(() => new GobInterface(new string('é', 513), GobFieldType.Int, 1L));

        var carried = new GobObject("Leaf", Leaf, [new("X", 1L)]) { GoName = name };
        var box = new GobSchema("Box", ("V", GobFieldType.Interface));
        var encodeError = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["V"] = carried }, box));
        Assert.Contains(message, encodeError.Message);
        Assert.Contains("Box.V", encodeError.Message);
    }
}
