using BenchmarkDotNet.Attributes;
using GobDotNet;
using Newtonsoft.Json;

namespace GobDotNet.Benchmarks;

[MemoryDiagnoser]
public class GobBenchmarks
{
    // ── Schemas ───────────────────────────────────────────────────────────────

    private static readonly GobSchema _pointSchema = new("BenchPoint",
        ("X", GobFieldType.Int),
        ("Y", GobFieldType.Int));

    private static readonly GobSchema _personSchema = new("BenchPerson",
        ("Name", GobFieldType.String),
        ("Age", GobFieldType.Int),
        ("Score", GobFieldType.Float),
        ("Active", GobFieldType.Bool));

    private static readonly GobSchema _citySchema = new("BenchCity",
        ("City", GobFieldType.String),
        ("Hq", GobFieldType.StructOf(_pointSchema)));

    private static readonly GobSchema _orgSchema = new("BenchOrg",
        ("Name", GobFieldType.String),
        ("Office", GobFieldType.StructOf(_citySchema)));

    // ── Pre-encoded gob bytes for decode benchmarks ───────────────────────────

    private byte[] _gobInt = [];
    private byte[] _gobString = [];
    private byte[] _gobPoint = [];
    private byte[] _gobPerson = [];
    private byte[] _gobOrg = [];
    private byte[] _gobSlice = [];
    private byte[] _gobMap = [];
    private byte[] _gobMixed = [];

    // ── Pre-serialized JSON for decode benchmarks ─────────────────────────────

    private string _jsonInt = "";
    private string _jsonString = "";
    private string _jsonPoint = "";
    private string _jsonPerson = "";
    private string _jsonOrg = "";
    private string _jsonSlice = "";
    private string _jsonMap = "";
    private string _jsonMixed = "";

    // ── Benchmark input data ──────────────────────────────────────────────────

    private static readonly string _str64 = new('x', 64);

    private static readonly Dictionary<string, object?> _pointDict =
        new() { ["X"] = 1L, ["Y"] = 2L };

    private static readonly Dictionary<string, object?> _personDict =
        new() { ["Name"] = "Alice", ["Age"] = 30L, ["Score"] = 9.5, ["Active"] = true };

    private static readonly Dictionary<string, object?> _orgDict =
        new()
        {
            ["Name"] = "Acme",
            ["Office"] = new Dictionary<string, object?>
            {
                ["City"] = "Austin",
                ["Hq"] = new Dictionary<string, object?> { ["X"] = 100L, ["Y"] = 200L },
            },
        };

    private static readonly List<long> _slice1000 =
        Enumerable.Range(0, 1000).Select(i => (long)i).ToList();

    private static readonly Dictionary<string, long> _map1000 =
        Enumerable.Range(0, 1000).ToDictionary(i => $"key{i}", i => (long)i);

    private static readonly Dictionary<string, object?> _mixedDict =
        new()
        {
            ["Name"] = "benchmark",
            ["Age"] = 42L,
            ["Score"] = 3.14,
            ["Active"] = true,
        };

    [GlobalSetup]
    public void Setup()
    {
        _gobInt    = Gob.Encode(42L);
        _gobString = Gob.Encode(_str64);
        _gobPoint  = Gob.Encode(_pointDict, _pointSchema);
        _gobPerson = Gob.Encode(_personDict, _personSchema);
        _gobOrg    = Gob.Encode(_orgDict, _orgSchema);
        _gobSlice  = Gob.Encode(_slice1000);
        _gobMap    = Gob.Encode(_map1000);
        _gobMixed  = Gob.Encode(_mixedDict, _personSchema);

        _jsonInt    = JsonConvert.SerializeObject(42L);
        _jsonString = JsonConvert.SerializeObject(_str64);
        _jsonPoint  = JsonConvert.SerializeObject(new { X = 1, Y = 2 });
        _jsonPerson = JsonConvert.SerializeObject(new { Name = "Alice", Age = 30, Score = 9.5, Active = true });
        _jsonOrg    = JsonConvert.SerializeObject(new
        {
            Name = "Acme",
            Office = new { City = "Austin", Hq = new { X = 100, Y = 200 } }
        });
        _jsonSlice  = JsonConvert.SerializeObject(_slice1000);
        _jsonMap    = JsonConvert.SerializeObject(_map1000);
        _jsonMixed  = JsonConvert.SerializeObject(new { Name = "benchmark", Age = 42, Score = 3.14, Active = true });
    }

    // ── Scalar_Int ────────────────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Scalar_Int() => Gob.Encode(42L);

    [Benchmark]
    public long Gob_Decode_Scalar_Int() => Gob.Decode<long>(_gobInt);

    [Benchmark]
    public string Json_Encode_Scalar_Int() => JsonConvert.SerializeObject(42L);

    [Benchmark]
    public long Json_Decode_Scalar_Int() => JsonConvert.DeserializeObject<long>(_jsonInt);

    // ── Scalar_String ─────────────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Scalar_String() => Gob.Encode(_str64);

    [Benchmark]
    public string Gob_Decode_Scalar_String() => Gob.Decode<string>(_gobString);

    [Benchmark]
    public string Json_Encode_Scalar_String() => JsonConvert.SerializeObject(_str64);

    [Benchmark]
    public string? Json_Decode_Scalar_String() => JsonConvert.DeserializeObject<string>(_jsonString);

    // ── Struct_Point ──────────────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Struct_Point() => Gob.Encode(_pointDict, _pointSchema);

    [Benchmark]
    public GobObject Gob_Decode_Struct_Point() => Gob.Decode<GobObject>(_gobPoint);

    [Benchmark]
    public string Json_Encode_Struct_Point() => JsonConvert.SerializeObject(new { X = 1, Y = 2 });

    [Benchmark]
    public dynamic? Json_Decode_Struct_Point() => JsonConvert.DeserializeObject(_jsonPoint);

    // ── Struct_Person_Nested ──────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Struct_Nested() => Gob.Encode(_orgDict, _orgSchema);

    [Benchmark]
    public GobObject Gob_Decode_Struct_Nested() => Gob.Decode<GobObject>(_gobOrg);

    [Benchmark]
    public string Json_Encode_Struct_Nested() => _jsonOrg =
        JsonConvert.SerializeObject(new
        {
            Name = "Acme",
            Office = new { City = "Austin", Hq = new { X = 100, Y = 200 } }
        });

    [Benchmark]
    public dynamic? Json_Decode_Struct_Nested() => JsonConvert.DeserializeObject(_jsonOrg);

    // ── Slice_Of_1000 ─────────────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Slice_1000() => Gob.Encode(_slice1000);

    [Benchmark]
    public object? Gob_Decode_Slice_1000() => Gob.Decode(_gobSlice);

    [Benchmark]
    public string Json_Encode_Slice_1000() => JsonConvert.SerializeObject(_slice1000);

    [Benchmark]
    public List<long>? Json_Decode_Slice_1000() => JsonConvert.DeserializeObject<List<long>>(_jsonSlice);

    // ── Map_Of_1000 ───────────────────────────────────────────────────────────

    [Benchmark]
    public byte[] Gob_Encode_Map_1000() => Gob.Encode(_map1000);

    [Benchmark]
    public object? Gob_Decode_Map_1000() => Gob.Decode(_gobMap);

    [Benchmark]
    public string Json_Encode_Map_1000() => JsonConvert.SerializeObject(_map1000);

    [Benchmark]
    public Dictionary<string, long>? Json_Decode_Map_1000() =>
        JsonConvert.DeserializeObject<Dictionary<string, long>>(_jsonMap);

    // ── RoundTrip_MixedPayload ────────────────────────────────────────────────

    [Benchmark]
    public GobObject Gob_RoundTrip_Mixed()
    {
        var bytes = Gob.Encode(_mixedDict, _personSchema);
        return Gob.Decode<GobObject>(bytes);
    }

    [Benchmark]
    public dynamic? Json_RoundTrip_Mixed()
    {
        var json = JsonConvert.SerializeObject(new { Name = "benchmark", Age = 42, Score = 3.14, Active = true });
        return JsonConvert.DeserializeObject(json);
    }
}
