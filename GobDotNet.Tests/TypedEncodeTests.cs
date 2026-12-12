using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <see cref="GobEncoder.Encode(object?, GobFieldType)"/>: a top-level value of the Go
/// type a <see cref="GobFieldType"/> describes. A decoded top-level collection is an
/// <c>object?[]</c>, <c>List&lt;object?&gt;</c> or <c>Dictionary&lt;object, object?&gt;</c>,
/// whose C# type does not say which Go type it was, so it needs its type to go back.
/// </summary>
public class TypedEncodeTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    public static TheoryData<string, GobFieldType> GoCollections => new()
    {
        { "array_int", GobFieldType.ArrayOf(GobFieldType.Int, 3) },
        { "slice_int", GobFieldType.SliceOf(GobFieldType.Int) },
        { "map_string_int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int) },
    };

    [Theory]
    [MemberData(nameof(GoCollections))]
    public void DecodedTopLevelCollection_ReencodesWithItsType(string fixture, GobFieldType type)
    {
        var decoded = Gob.Decode(Fixture(fixture));

        var again = Gob.Decode(Gob.Encode(decoded, type));

        Assert.Equal(decoded, again);
    }

    [Fact]
    public void DecodedTopLevelArray_WithoutItsType_CannotBeEncoded()
    {
        // object?[] derives as a slice of interfaces, and a long has no Go name.
        var decoded = Gob.Decode(Fixture("array_int"));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(decoded));
    }

    [Fact]
    public void Scalars_EncodeAsTheirGenericOverloadDoes()
    {
        Assert.Equal(Gob.Encode(42L), Gob.Encode(42L, GobFieldType.Int));
        Assert.Equal(Gob.Encode(42L), Gob.Encode(42, GobFieldType.Int));
        Assert.Equal(Gob.Encode(7UL), Gob.Encode(7UL, GobFieldType.UInt));
        Assert.Equal(Gob.Encode("hi"), Gob.Encode("hi", GobFieldType.String));
        Assert.Equal(Gob.Encode(2.5), Gob.Encode(2.5, GobFieldType.Float));
        Assert.Equal(Gob.Encode(true), Gob.Encode(true, GobFieldType.Bool));
        Assert.Equal(Gob.Encode(new byte[] { 1, 2 }), Gob.Encode(new byte[] { 1, 2 }, GobFieldType.Bytes));
        Assert.Equal(Gob.Encode(new List<long> { 1, 2 }),
            Gob.Encode(new List<object?> { 1L, 2L }, GobFieldType.SliceOf(GobFieldType.Int)));
    }

    [Fact]
    public void Struct_FromAGobObjectADictionaryOrAClass()
    {
        var schema = GobInterfaceTests.PointSchema;
        var expected = Gob.Encode(new GobObject("Point", schema, [new("X", 1L), new("Y", 2L)]));

        Assert.Equal(expected, Gob.Encode(new GobObject("Point", schema, [new("X", 1L), new("Y", 2L)]),
            GobFieldType.StructOf(schema)));
        Assert.Equal(expected, Gob.Encode(new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L },
            GobFieldType.StructOf(schema)));
        Assert.Equal(expected, Gob.Encode(new RegisteredPoint { X = 1, Y = 2 }, GobFieldType.StructOf(schema)));
    }

    [Fact]
    public void Marshaler_Duration_AndInterface()
    {
        var at = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero);
        Assert.Equal(Gob.Encode(at, DefaultCodecs.All),
            Gob.Encode(at, GobFieldType.Marshaler("Time", "gob"), DefaultCodecs.All));

        Assert.Equal(5_000_000_000L, Gob.Decode(Gob.Encode(TimeSpan.FromSeconds(5), GobFieldType.Duration)));

        var iface = new GobInterface("int", GobFieldType.Int, 42L);
        Assert.Equal(Gob.Encode(iface), Gob.Encode(iface, GobFieldType.Interface));
    }

    [Fact]
    public void Interface_TopLevelNil_IsANilInterface()
    {
        Assert.Null(Gob.Decode(Gob.Encode(null, GobFieldType.Interface)));
    }

    [Fact]
    public void GobInterface_OutsideAnInterfaceType_IsRejected()
    {
        var iface = new GobInterface("int", GobFieldType.Int, 42L);
        Assert.Throws<GobEncodeException>(() => Gob.Encode(iface, GobFieldType.Int));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(iface, GobFieldType.StructOf(GobInterfaceTests.PointSchema)));
    }

    [Fact]
    public void TopLevelArray_OfTheWrongLength_IsRejected()
    {
        var ex = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new long[] { 1, 2 }, GobFieldType.ArrayOf(GobFieldType.Int, 3)));
        Assert.Contains("from 2 elements", ex.Message);
    }

    [Fact]
    public void EncoderOverload_SharesTheStreamsTypes()
    {
        // Two values of one array type: the second needs no definition.
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        var type = GobFieldType.ArrayOf(GobFieldType.String, 2);
        enc.Encode(new[] { "a", "b" }, type);
        long first = stream.Length;
        enc.Encode(new[] { "c", "d" }, type);
        Assert.True(stream.Length - first < first);

        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal(new object?[] { "a", "b" }, dec.Decode());
        Assert.Equal(new object?[] { "c", "d" }, dec.Decode());
    }

    [Fact]
    public void NullType_IsRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Gob.Encode(1L, (GobFieldType)null!));
    }
}
