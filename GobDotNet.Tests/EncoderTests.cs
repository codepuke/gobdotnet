using System.Numerics;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Layer 2 encoder tests. Scalars are byte-identical to Go-generated .gob files;
/// structs are verified structurally (byte identity would require matching Go's type ID 64).
/// </summary>
public class EncoderTests
{
    private static string TestdataDir =>
        Path.Combine(AppContext.BaseDirectory, "testdata");

    private static byte[] LoadGob(string name) =>
        File.ReadAllBytes(Path.Combine(TestdataDir, name + ".gob"));

    // ── Scalar byte-identity tests ──────────────────────────────────────────

    [Fact]
    public void Encode_Int_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_int_positive"), Gob.Encode(42L));
    }

    [Fact]
    public void Encode_Int_Zero_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_int_zero"), Gob.Encode(0L));
    }

    [Fact]
    public void Encode_Int_Negative_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_int_negative"), Gob.Encode(-42L));
    }

    [Fact]
    public void Encode_UInt_MatchesGob()
    {
        var data = LoadGob("scalar_uint");
        var val = Gob.Decode<ulong>(data);
        Assert.Equal(data, Gob.Encode(val));
    }

    [Fact]
    public void Encode_Bool_True_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_bool_true"), Gob.Encode(true));
    }

    [Fact]
    public void Encode_Bool_False_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_bool_false"), Gob.Encode(false));
    }

    [Fact]
    public void Encode_Float_MatchesGob()
    {
        var data = LoadGob("scalar_float");
        var val = Gob.Decode<double>(data);
        Assert.Equal(data, Gob.Encode(val));
    }

    [Fact]
    public void Encode_Float_Zero_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_float_zero"), Gob.Encode(0.0));
    }

    [Fact]
    public void Encode_String_MatchesGob()
    {
        var data = LoadGob("scalar_string");
        var val = Gob.Decode<string>(data)!;
        Assert.Equal(data, Gob.Encode(val));
    }

    [Fact]
    public void Encode_String_Empty_MatchesGob()
    {
        Assert.Equal(LoadGob("scalar_string_empty"), Gob.Encode(""));
    }

    [Fact]
    public void Encode_Bytes_MatchesGob()
    {
        var data = LoadGob("scalar_bytes");
        var val = Gob.Decode<byte[]>(data)!;
        Assert.Equal(data, Gob.Encode(val));
    }

    // ── Type def idempotency ────────────────────────────────────────────────

    [Fact]
    public void Encode_SameStructTwice_EmitsTypeDefOnce()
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

        Assert.Equal(1L, v1["X"]);
        Assert.Equal(2L, v1["Y"]);
        Assert.Equal(3L, v2["X"]);
        Assert.Equal(4L, v2["Y"]);
    }

    // ── Struct encoding ─────────────────────────────────────────────────────

    [Fact]
    public void Encode_Struct_IsDecodable()
    {
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        var encoded = Gob.Encode(
            new Dictionary<string, object?> { ["X"] = 100L, ["Y"] = 200L },
            schema);

        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal("Point", decoded.GobType);
        Assert.Equal(100L, decoded["X"]);
        Assert.Equal(200L, decoded["Y"]);
    }

    [Fact]
    public void Encode_Struct_ZeroFieldsOmitted()
    {
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));

        // Only X=5; Y=0 should be omitted.
        var encodedPartial = Gob.Encode(
            new Dictionary<string, object?> { ["X"] = 5L, ["Y"] = 0L }, schema);
        var encodedFull = Gob.Encode(
            new Dictionary<string, object?> { ["X"] = 5L, ["Y"] = 7L }, schema);

        // Partial must be shorter (Y omitted).
        Assert.True(encodedPartial.Length < encodedFull.Length);

        // Decoding partial still gives Y=0.
        var decoded = Gob.Decode<GobObject>(encodedPartial);
        Assert.Equal(5L, decoded["X"]);
        Assert.Equal(0L, decoded["Y"]);
    }

    [Fact]
    public void Encode_NestedStruct_IsDecodable()
    {
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var nestedSchema = new GobSchema("NestedStruct",
            ("Label", GobFieldType.String),
            ("Origin", GobFieldType.StructOf(pointSchema)));

        var encoded = Gob.Encode(new Dictionary<string, object?>
        {
            ["Label"] = "home",
            ["Origin"] = new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L }
        }, nestedSchema);

        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal("NestedStruct", decoded.GobType);
        Assert.Equal("home", decoded["Label"]);
        var origin = Assert.IsType<GobObject>(decoded["Origin"]);
        Assert.Equal(3L, origin["X"]);
        Assert.Equal(4L, origin["Y"]);
    }

    // ── Collection encoding ─────────────────────────────────────────────────

    [Fact]
    public void Encode_SliceOfLong_Roundtrips()
    {
        var encoded = Gob.Encode(new List<long> { 1L, 2L, 3L });
        var decoded = Assert.IsType<List<object?>>(Gob.Decode(encoded));
        Assert.Equal([1L, 2L, 3L], decoded);
    }

    [Fact]
    public void Encode_SliceEmpty_Roundtrips()
    {
        var encoded = Gob.Encode(new List<long>());
        var decoded = Assert.IsType<List<object?>>(Gob.Decode(encoded));
        Assert.Empty(decoded);
    }

    [Fact]
    public void Encode_ArrayOfLong_Roundtrips()
    {
        var encoded = Gob.Encode(new long[] { 10L, 20L, 30L });
        var decoded = Assert.IsType<List<object?>>(Gob.Decode(encoded));
        Assert.Equal([10L, 20L, 30L], decoded);
    }

    [Fact]
    public void Encode_MapStringLong_Roundtrips()
    {
        var encoded = Gob.Encode(new Dictionary<string, long> { ["a"] = 1L, ["b"] = 2L });
        var decoded = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(encoded));
        Assert.Equal(2, decoded.Count);
        Assert.Equal(1L, decoded["a"]);
        Assert.Equal(2L, decoded["b"]);
    }

    [Fact]
    public void Encode_MapEmpty_Roundtrips()
    {
        var encoded = Gob.Encode(new Dictionary<string, long>());
        var decoded = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(encoded));
        Assert.Empty(decoded);
    }
}
