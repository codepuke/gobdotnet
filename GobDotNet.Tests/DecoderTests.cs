using System.Text.Json;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Layer 1 decoder tests: decode Go-generated .gob files and compare to .json sidecars.
/// </summary>
public class DecoderTests
{
    private static string TestdataDir =>
        Path.Combine(AppContext.BaseDirectory, "testdata");

    public static IEnumerable<object[]> AllTestCases()
    {
        foreach (var gobFile in Directory.GetFiles(TestdataDir, "*.gob"))
        {
            string name = Path.GetFileNameWithoutExtension(gobFile);
            var jsonFile = Path.ChangeExtension(gobFile, ".json");
            if (File.Exists(jsonFile))
                yield return [name];
        }
    }

    private static byte[] LoadGob(string name) =>
        File.ReadAllBytes(Path.Combine(TestdataDir, name + ".gob"));

    private static JsonElement LoadJson(string name)
    {
        var json = File.ReadAllText(Path.Combine(TestdataDir, name + ".json"));
        return JsonDocument.Parse(json).RootElement;
    }

    // ── Scalar tests ──────────────────────────────────────────────────────────

    [Fact]
    public void Decode_ScalarInt_Positive()
    {
        var result = Gob.Decode(LoadGob("scalar_int_positive"));
        Assert.Equal(42L, result);
    }

    [Fact]
    public void Decode_ScalarInt_Zero()
    {
        var result = Gob.Decode(LoadGob("scalar_int_zero"));
        Assert.Equal(0L, result);
    }

    [Fact]
    public void Decode_ScalarInt_Negative()
    {
        var result = Gob.Decode(LoadGob("scalar_int_negative"));
        Assert.Equal(-42L, result);
    }

    [Fact]
    public void Decode_ScalarInt_Large()
    {
        var result = Gob.Decode(LoadGob("scalar_int_large"));
        var json = LoadJson("scalar_int_large");
        long expected = json.GetProperty("value").GetInt64();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Decode_ScalarUInt()
    {
        var result = Gob.Decode(LoadGob("scalar_uint"));
        var json = LoadJson("scalar_uint");
        ulong expected = json.GetProperty("value").GetUInt64();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Decode_ScalarUInt_Large()
    {
        var result = Gob.Decode(LoadGob("scalar_uint_large"));
        var json = LoadJson("scalar_uint_large");
        ulong expected = json.GetProperty("value").GetUInt64();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Decode_ScalarBool_True()
    {
        var result = Gob.Decode(LoadGob("scalar_bool_true"));
        Assert.Equal(true, result);
    }

    [Fact]
    public void Decode_ScalarBool_False()
    {
        var result = Gob.Decode(LoadGob("scalar_bool_false"));
        Assert.Equal(false, result);
    }

    [Fact]
    public void Decode_ScalarFloat()
    {
        var result = Gob.Decode(LoadGob("scalar_float"));
        var json = LoadJson("scalar_float");
        double expected = json.GetProperty("value").GetDouble();
        Assert.Equal(expected, (double)result!);
    }

    [Fact]
    public void Decode_ScalarFloat_Zero()
    {
        var result = Gob.Decode(LoadGob("scalar_float_zero"));
        Assert.Equal(0.0, result);
    }

    [Fact]
    public void Decode_ScalarFloat_Negative()
    {
        var result = Gob.Decode(LoadGob("scalar_float_negative"));
        var json = LoadJson("scalar_float_negative");
        double expected = json.GetProperty("value").GetDouble();
        Assert.Equal(expected, (double)result!);
    }

    [Fact]
    public void Decode_ScalarString()
    {
        var result = Gob.Decode(LoadGob("scalar_string"));
        var json = LoadJson("scalar_string");
        Assert.Equal(json.GetProperty("value").GetString(), result);
    }

    [Fact]
    public void Decode_ScalarString_Empty()
    {
        var result = Gob.Decode(LoadGob("scalar_string_empty"));
        Assert.Equal("", result);
    }

    [Fact]
    public void Decode_ScalarBytes()
    {
        var result = Gob.Decode(LoadGob("scalar_bytes")) as byte[];
        Assert.NotNull(result);
        var json = LoadJson("scalar_bytes");
        var expected = Convert.FromBase64String(json.GetProperty("value").GetString()!);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Decode_ScalarComplex()
    {
        var result = Gob.Decode(LoadGob("scalar_complex"));
        var json = LoadJson("scalar_complex");
        var val = json.GetProperty("value");
        double re = val.GetProperty("real").GetDouble();
        double im = val.GetProperty("imag").GetDouble();
        var complex = (System.Numerics.Complex)result!;
        Assert.Equal(re, complex.Real);
        Assert.Equal(im, complex.Imaginary);
    }

    // ── Struct tests ──────────────────────────────────────────────────────────

    [Fact]
    public void Decode_StructSimple()
    {
        var result = Gob.Decode(LoadGob("struct_simple")) as GobObject;
        Assert.NotNull(result);
        Assert.Equal("Point", result!.GobType);
        Assert.Equal(22L, result["X"]);
        Assert.Equal(33L, result["Y"]);
    }

    [Fact]
    public void Decode_StructZeroFields()
    {
        var result = Gob.Decode(LoadGob("struct_zero_fields")) as GobObject;
        Assert.NotNull(result);
        var json = LoadJson("struct_zero_fields").GetProperty("value");
        Assert.Equal(LoadJson("struct_zero_fields").GetProperty("gob_type").GetString(), result!.GobType);
        Assert.Equal(json.GetProperty("Name").GetString(), result["Name"]);
        Assert.Equal(0L, result["Value"]);
        Assert.Equal(0.0, result["Extra"]);
    }

    [Fact]
    public void Decode_StructMixed()
    {
        var result = Gob.Decode(LoadGob("struct_mixed")) as GobObject;
        Assert.NotNull(result);
        Assert.Equal("MixedStruct", result!.GobType);

        var json = LoadJson("struct_mixed").GetProperty("value");
        Assert.Equal(json.GetProperty("Name").GetString(), result["Name"]);
        Assert.Equal(json.GetProperty("Age").GetInt64(), result["Age"]);
    }

    [Fact]
    public void Decode_StructNested()
    {
        var result = Gob.Decode(LoadGob("struct_nested")) as GobObject;
        Assert.NotNull(result);
        Assert.Equal("NestedStruct", result!.GobType);

        var json = LoadJson("struct_nested").GetProperty("value");
        Assert.Equal(json.GetProperty("Label").GetString(), result["Label"]);

        var origin = result["Origin"] as GobObject;
        Assert.NotNull(origin);
        Assert.Equal(json.GetProperty("Origin").GetProperty("X").GetInt64(), origin!["X"]);
        Assert.Equal(json.GetProperty("Origin").GetProperty("Y").GetInt64(), origin!["Y"]);
    }

    // ── Collection tests ──────────────────────────────────────────────────────

    [Fact]
    public void Decode_SliceInt()
    {
        var result = Gob.Decode(LoadGob("slice_int")) as List<object?>;
        Assert.NotNull(result);
        Assert.Equal([1L, 2L, 3L], result!.Cast<long>().ToArray());
    }

    [Fact]
    public void Decode_SliceEmpty()
    {
        var result = Gob.Decode(LoadGob("slice_empty")) as List<object?>;
        Assert.NotNull(result);
        Assert.Empty(result!);
    }

    [Fact]
    public void Decode_SliceString()
    {
        var result = Gob.Decode(LoadGob("slice_string")) as List<object?>;
        Assert.NotNull(result);
        var json = LoadJson("slice_string").GetProperty("value").EnumerateArray()
            .Select(e => e.GetString()).ToList();
        Assert.Equal(json, result!.Cast<string>().ToList());
    }

    [Fact]
    public void Decode_ArrayInt()
    {
        var result = Gob.Decode(LoadGob("array_int")) as object?[];
        Assert.NotNull(result);
        var json = LoadJson("array_int").GetProperty("value").EnumerateArray()
            .Select(e => e.GetInt64()).ToArray();
        Assert.Equal(json, result!.Cast<long>().ToArray());
    }

    [Fact]
    public void Decode_MapStringInt()
    {
        var result = Gob.Decode(LoadGob("map_string_int")) as Dictionary<object, object?>;
        Assert.NotNull(result);
        Assert.Equal(2, result!.Count);
        // one=1, two=2 (or possibly reversed, Go map iteration is non-deterministic)
        Assert.True(result.ContainsKey("one"));
        Assert.True(result.ContainsKey("two"));
        Assert.Equal(1L, result["one"]);
        Assert.Equal(2L, result["two"]);
    }

    [Fact]
    public void Decode_MapIntString()
    {
        var result = Gob.Decode(LoadGob("map_int_string")) as Dictionary<object, object?>;
        Assert.NotNull(result);
        var json = LoadJson("map_int_string").GetProperty("value");
        foreach (var prop in json.EnumerateObject())
        {
            long key = long.Parse(prop.Name);
            Assert.Equal(prop.Value.GetString(), result[key]);
        }
    }

    [Fact]
    public void Decode_MapEmpty()
    {
        var result = Gob.Decode(LoadGob("map_empty")) as Dictionary<object, object?>;
        Assert.NotNull(result);
        Assert.Empty(result!);
    }

    [Fact]
    public void Decode_NestedSliceOfStructs()
    {
        var result = Gob.Decode(LoadGob("nested_slice_of_structs")) as List<object?>;
        Assert.NotNull(result);
        Assert.Equal(2, result!.Count);

        var first = result[0] as GobObject;
        Assert.NotNull(first);
        Assert.Equal(1L, first!["X"]);
        Assert.Equal(2L, first!["Y"]);

        var second = result[1] as GobObject;
        Assert.NotNull(second);
        Assert.Equal(3L, second!["X"]);
        Assert.Equal(4L, second!["Y"]);
    }

    [Fact]
    public void Decode_NestedMapOfStructs()
    {
        var result = Gob.Decode(LoadGob("nested_map_of_structs")) as Dictionary<object, object?>;
        Assert.NotNull(result);
        var json = LoadJson("nested_map_of_structs").GetProperty("value");
        foreach (var prop in json.EnumerateObject())
        {
            var point = result![prop.Name] as GobObject;
            Assert.NotNull(point);
            Assert.Equal(prop.Value.GetProperty("X").GetInt64(), point!["X"]);
            Assert.Equal(prop.Value.GetProperty("Y").GetInt64(), point!["Y"]);
        }
    }

    // ── Interface tests ───────────────────────────────────────────────────────

    [Fact]
    public void Decode_InterfaceValue()
    {
        var result = Gob.Decode(LoadGob("interface_value")) as GobObject;
        Assert.NotNull(result);
        Assert.Equal("Container", result!.GobType);

        var json = LoadJson("interface_value").GetProperty("value");
        Assert.Equal(json.GetProperty("Name").GetString(), result["Name"]);

        var innerValue = result["Value"] as GobObject;
        Assert.NotNull(innerValue);
        Assert.Equal("Point", innerValue!.GobType);
        Assert.Equal(json.GetProperty("Value").GetProperty("X").GetInt64(), innerValue["X"]);
        Assert.Equal(json.GetProperty("Value").GetProperty("Y").GetInt64(), innerValue["Y"]);
    }

    // ── Multi-message stream ──────────────────────────────────────────────────

    [Fact]
    public void Decode_MultiMessage_TwoValues()
    {
        var bytes = LoadGob("multi_message");
        var decoder = new GobDecoder(new MemoryStream(bytes));
        var json = LoadJson("multi_message");

        var first = decoder.Decode() as GobObject;
        Assert.NotNull(first);
        var j0 = json[0].GetProperty("value");
        Assert.Equal(j0.GetProperty("X").GetInt64(), first!["X"]);
        Assert.Equal(j0.GetProperty("Y").GetInt64(), first!["Y"]);

        var second = decoder.Decode() as GobObject;
        Assert.NotNull(second);
        var j1 = json[1].GetProperty("value");
        Assert.Equal(j1.GetProperty("X").GetInt64(), second!["X"]);
        Assert.Equal(j1.GetProperty("Y").GetInt64(), second!["Y"]);
    }

    // ── GobEncoded for unknown marshaler types ────────────────────────────────

    [Fact]
    public void Decode_ScalarTime_ReturnsGobEncoded()
    {
        // Without a registered TimeCodec, should return GobEncoded with type name "Time"
        var result = Gob.Decode(LoadGob("scalar_time"));
        var encoded = Assert.IsType<GobEncoded>(result);
        Assert.Equal("Time", encoded.TypeName);
        Assert.NotEmpty(encoded.Data);
    }

    // ── TryDecode EOS handling ────────────────────────────────────────────────

    [Fact]
    public void TryDecode_EmptyStream_ReturnsFalse()
    {
        var decoder = new GobDecoder(new MemoryStream([]));
        Assert.False(decoder.TryDecode(out _));
    }

    [Fact]
    public void Decode_EmptyStream_ThrowsEndOfStream()
    {
        var decoder = new GobDecoder(new MemoryStream([]));
        Assert.Throws<EndOfStreamException>(() => decoder.Decode());
    }
}
