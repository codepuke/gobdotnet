using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Struct types with no name. Go sends a struct type it first reaches as a map key or
/// value, or as an array element, with an empty name, so one decoded stream can hold
/// several schemas named <c>""</c>. The encoder tells them apart by definition (see
/// <see cref="SchemaIdentityTests"/>); before, it gave them all one type ID, and Go
/// rejected the result ("field numbers out of bounds").
/// </summary>
public class UnnamedSchemaTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static (GobObject A, GobObject B) Elements(GobObject twoMaps) =>
    (
        Assert.IsType<GobObject>(Assert.IsType<Dictionary<object, object?>>(twoMaps["MA"])["x"]),
        Assert.IsType<GobObject>(Assert.IsType<Dictionary<object, object?>>(twoMaps["MB"])["y"])
    );

    [Fact]
    public void GoSendsBothStructTypesUnnamed()
    {
        var (a, b) = Elements(Gob.Decode<GobObject>(Fixture("unnamed_struct_types")));

        Assert.Equal("", a.Schema.Name);
        Assert.Equal("", b.Schema.Name);
        Assert.NotSame(a.Schema, b.Schema);
    }

    [Fact]
    public void TwoUnnamedStructTypes_KeepTheirOwnTypeIds()
    {
        var decoded = Gob.Decode<GobObject>(Fixture("unnamed_struct_types"));

        var (a, b) = Elements(Gob.Decode<GobObject>(Gob.Encode<object>(decoded)));

        Assert.Equal(1L, a["K"]);
        Assert.Equal("z", b["L"]);
        Assert.NotSame(a.Schema, b.Schema);
    }

    [Fact]
    public void OneUnnamedSchema_IsDefinedOnce()
    {
        var unnamed = new GobSchema("", ("K", GobFieldType.Int));
        var holder = new GobSchema("Holder", ("M", GobFieldType.MapOf(GobFieldType.String, GobFieldType.StructOf(unnamed))));
        var map = new Dictionary<string, object?>
        {
            ["a"] = new GobObject("", unnamed, [new("K", 1L)]),
            ["b"] = new GobObject("", unnamed, [new("K", 2L)]),
        };

        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(new Dictionary<string, object?> { ["M"] = map }, holder);
        long first = stream.Length;
        enc.Encode(new Dictionary<string, object?> { ["M"] = map }, holder);

        // The second value needs no definitions: it is no longer than the first's value message.
        Assert.True(stream.Length - first < first / 2);
        stream.Position = 0;
        var dec = new GobDecoder(stream);
        dec.Decode();
        var again = Assert.IsType<Dictionary<object, object?>>(dec.Decode<GobObject>()["M"]);
        Assert.Equal(2L, Assert.IsType<GobObject>(again["b"])["K"]);
    }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("")]
    public class UnnamedPoco
    {
        public long X { get; set; }
    }
#pragma warning restore GOB001

    [Fact]
    public void ReflectionSchema_IsDerivedOncePerType()
    {
        Assert.Same(GobSchema.For<UnnamedPoco>(), GobSchema.For<UnnamedPoco>());
    }

    [Fact]
    public void UnnamedReflectionClass_SendsOneDefinition_ForAThousandValues()
    {
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(new UnnamedPoco { X = 1 });
        long first = stream.Length;
        for (int i = 2; i <= 1000; i++) enc.Encode(new UnnamedPoco { X = 1 });

        // Each later value is a value message alone: the first one's length, less its definition.
        long valueMessage = (stream.Length - first) / 999;
        Assert.True(valueMessage < first / 2, $"{valueMessage} bytes per value after a first of {first}");
        stream.Position = 0;
        var dec = new GobDecoder(stream);
        for (int i = 0; i < 1000; i++) Assert.Equal(1L, dec.Decode<GobObject>()["X"]);
    }

    [Fact]
    public void NamedSchemas_WithOneDefinition_AreOneType()
    {
        // Two schema objects with one definition are one Go type: the second value
        // refers to the type the first defined.
        var p1 = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var p2 = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));

        byte[] Encode(GobSchema second)
        {
            var stream = new MemoryStream();
            var enc = new GobEncoder(stream);
            enc.Encode(new GobObject("Point", p1, [new("X", 1L)]));
            enc.Encode(new GobObject("Point", second, [new("Y", 2L)]));
            return stream.ToArray();
        }

        Assert.Equal(Encode(p1), Encode(p2));
    }
}
