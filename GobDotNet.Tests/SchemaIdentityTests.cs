using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Which struct schemas share a type ID. gob sends only a struct type's bare name, so
/// Go's <c>a.Pair</c> and <c>b.Pair</c> both arrive as <c>Pair</c>, and two schema
/// objects can describe one Go type (a schema built per call, a decoded schema next to
/// a hand-built one). Two schemas get one type ID exactly when the definitions they
/// produce are identical: name, field names in order, and field types, compared the
/// same way. Distinct definitions never share one, whatever their names; Go refuses a
/// field that reaches one Go type through two IDs, and accepts one ID for two Go types
/// with one definition.
/// </summary>
public class SchemaIdentityTests
{
    private static GobObject Obj(GobSchema s, params (string, object?)[] fields) =>
        new(s.Name, s, fields.Select(f => new KeyValuePair<string, object?>(f.Item1, f.Item2)));

    private static readonly GobSchema APair = new("Pair", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
    private static readonly GobSchema BPair = new("Pair", ("Y", GobFieldType.Int), ("X", GobFieldType.Int));
    private static readonly GobSchema SamePair =
        new("SamePair", ("A", GobFieldType.StructOf(APair)), ("B", GobFieldType.StructOf(BPair)));

    /// <summary>The number of type definitions in a stream.</summary>
    private static int Definitions(byte[] stream)
    {
        int count = 0;
        var reader = new GobReader(new MemoryStream(stream));
        while (reader.TryReadUInt(out ulong length))
        {
            var body = new GobBuffer(reader.ReadMessageBody((int)length));
            if (body.ReadTypeId() < 0) count++;
        }
        return count;
    }

    [Fact]
    public void SameName_DifferentFieldOrder_KeepTheirFields()
    {
        var bytes = Gob.Encode(Obj(SamePair, ("A", Obj(APair, ("X", 1L), ("Y", 2L))), ("B", Obj(BPair, ("Y", 3L), ("X", 4L)))));

        var b = Assert.IsType<GobObject>(Gob.Decode<GobObject>(bytes)["B"]);
        Assert.Equal(4L, b["X"]);
        Assert.Equal(3L, b["Y"]);
        Assert.Equal(3, Definitions(bytes)); // SamePair and both Pairs
    }

    [Fact]
    public void SameName_OtherFields_InOneStream_EachKeepTheirOwnDefinition()
    {
        var aPoint = new GobSchema("Point", ("X", GobFieldType.Int));
        var bPoint = new GobSchema("Point", ("Name", GobFieldType.String));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(Obj(aPoint, ("X", 7L)));
        enc.Encode(Obj(bPoint, ("Name", "seven")));

        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal(7L, dec.Decode<GobObject>()["X"]);
        Assert.Equal("seven", dec.Decode<GobObject>()["Name"]);
    }

    [Fact]
    public void EqualDefinitions_ShareOneTypeId_NamedOrNot()
    {
        foreach (string name in new[] { "Point", "" })
        {
            var p1 = new GobSchema(name, ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
            var p2 = new GobSchema(name, ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
            var holder = new GobSchema("Holder", ("M", GobFieldType.MapOf(GobFieldType.StructOf(p1), GobFieldType.StructOf(p2))));
            var map = new Dictionary<object, object?> { [Obj(p1, ("X", 1L))] = Obj(p2, ("Y", 2L)) };

            var bytes = Gob.Encode(new Dictionary<string, object?> { ["M"] = map }, holder);

            Assert.Equal(3, Definitions(bytes)); // Holder, the map, one Point
            var back = Assert.IsType<Dictionary<object, object?>>(Gob.Decode<GobObject>(bytes)["M"]);
            Assert.Equal(2L, Assert.IsType<GobObject>(Assert.Single(back).Value)["Y"]);
        }
    }

    [Fact]
    public void EqualRecursiveSchemas_BuiltTwice_ShareOneTypeId()
    {
        static GobSchema Node()
        {
            var fields = new List<(string, GobFieldType)>();
            var node = new GobSchema("Node", fields);
            fields.Add(("Val", GobFieldType.Int));
            fields.Add(("Next", GobFieldType.StructOf(node)));
            return node;
        }
        var n1 = Node();
        var n2 = Node();
        var list = Obj(n1, ("Val", 1L), ("Next", Obj(n2, ("Val", 2L), ("Next", Obj(n1, ("Val", 3L))))));

        var bytes = Gob.Encode(list);

        Assert.Equal(1, Definitions(bytes));
        var second = Assert.IsType<GobObject>(Gob.Decode<GobObject>(bytes)["Next"]);
        Assert.Equal(3L, Assert.IsType<GobObject>(second["Next"])["Val"]);
    }

    [Fact]
    public void SchemasThatDifferOnlyDeepDown_GetTwoTypeIds()
    {
        var inner1 = new GobSchema("Inner", ("V", GobFieldType.Int));
        var inner2 = new GobSchema("Inner", ("V", GobFieldType.String));
        var outer1 = new GobSchema("Outer", ("I", GobFieldType.SliceOf(GobFieldType.StructOf(inner1))));
        var outer2 = new GobSchema("Outer", ("I", GobFieldType.SliceOf(GobFieldType.StructOf(inner2))));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(Obj(outer1, ("I", new List<object?> { Obj(inner1, ("V", 1L)) })));
        enc.Encode(Obj(outer2, ("I", new List<object?> { Obj(inner2, ("V", "one")) })));

        stream.Position = 0;
        var dec = new GobDecoder(stream);
        dec.Decode();
        var items = Assert.IsType<List<object?>>(dec.Decode<GobObject>()["I"]);
        Assert.Equal("one", Assert.IsType<GobObject>(Assert.Single(items))["V"]);
    }

    [Fact]
    public void Register_KeysBySchemaDefinition_NotByName()
    {
        var aPoint = new GobSchema("Point", ("X", GobFieldType.Int));
        var bPoint = new GobSchema("Point", ("Name", GobFieldType.String));
        var box = new GobSchema("Box", ("Value", GobFieldType.Interface));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Register("a.Point", aPoint);
        enc.Register("b.Point", bPoint);
        enc.Encode(new Dictionary<string, object?> { ["Value"] = Obj(aPoint, ("X", 7L)) }, box);
        enc.Encode(new Dictionary<string, object?> { ["Value"] = Obj(new GobSchema("Point", ("X", GobFieldType.Int)), ("X", 8L)) }, box);
        enc.Encode(new Dictionary<string, object?> { ["Value"] = Obj(bPoint, ("Name", "seven")) }, box);

        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal("a.Point", Assert.IsType<GobObject>(dec.Decode<GobObject>()["Value"]).GoName);
        Assert.Equal("a.Point", Assert.IsType<GobObject>(dec.Decode<GobObject>()["Value"]).GoName);
        Assert.Equal("b.Point", Assert.IsType<GobObject>(dec.Decode<GobObject>()["Value"]).GoName);
    }

    [Fact]
    public void GobStructClasses_WithOneGoName_KeepTheirFields()
    {
        var bytes = Gob.Encode(new SamePairClass { A = new NsA.Pair { X = 1, Y = 2 }, B = new NsB.Pair { Y = 3, X = 4 } });

        var b = Assert.IsType<GobObject>(Gob.Decode<GobObject>(bytes)["B"]);
        Assert.Equal(4L, b["X"]);
        Assert.Equal(3L, b["Y"]);
    }

    // ── Go reads what gobdotnet writes ──────────────────────────────────────

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_SameNamedClasses()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        var result = GoVerifyTests.RunGoVerify("samename_pair",
            Gob.Encode(new SamePairClass { A = new NsA.Pair { X = 1, Y = 2 }, B = new NsB.Pair { Y = 3, X = 4 } }));

        Assert.Equal(4, result.GetProperty("B").GetProperty("X").GetInt64());
        Assert.Equal(3, result.GetProperty("B").GetProperty("Y").GetInt64());
    }

    [SkippableTheory]
    [Trait("Category", "GoVerify")]
    [InlineData("Point")]
    [InlineData("")]
    public void GoVerify_OneGoType_ReachesAMapThroughOneTypeId(string name)
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        // The key's and the value's schemas are two equal objects, as a schema built
        // per call gives. Go refuses map[Point]Point whose key and value are two IDs.
        GobSchema Point() => new(name, ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var key = Point();
        var value = Point();
        var holder = new GobSchema("PointMap", ("M", GobFieldType.MapOf(GobFieldType.StructOf(key), GobFieldType.StructOf(value))));
        var map = new Dictionary<object, object?> { [Obj(key, ("X", 1L), ("Y", 2L))] = Obj(value, ("X", 3L), ("Y", 4L)) };

        var result = GoVerifyTests.RunGoVerify("point_map", Gob.Encode(new Dictionary<string, object?> { ["M"] = map }, holder));

        Assert.Equal(3, result.GetProperty("M").GetProperty("{1 2}").GetProperty("X").GetInt64());
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_EqualRecursiveSchemas_BuiltTwice()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        static GobSchema Node()
        {
            var fields = new List<(string, GobFieldType)>();
            var node = new GobSchema("", fields);
            fields.Add(("Val", GobFieldType.Int));
            fields.Add(("Next", GobFieldType.StructOf(node)));
            return node;
        }
        var n1 = Node();
        var n2 = Node();
        var value = Obj(n1, ("Val", 1L), ("Next", Obj(n2, ("Val", 2L), ("Next", Obj(n1, ("Val", 3L))))));

        var result = GoVerifyTests.RunGoVerify("recursive_type", Gob.Encode(value));

        Assert.Equal(3, result.GetProperty("Next").GetProperty("Next").GetProperty("Val").GetInt64());
    }
}

/// <summary>Go's <c>SamePair{A a.Pair; B b.Pair}</c>: two classes with one Go name.</summary>
[GobStruct("SamePair")]
public partial class SamePairClass
{
    public NsA.Pair A { get; set; } = new();
    public NsB.Pair B { get; set; } = new();
}

/// <summary>Two classes Go names <c>Pair</c>, as <c>a.Pair</c> and <c>b.Pair</c> are.</summary>
public static partial class NsA
{
    [GobStruct("Pair")]
    public partial class Pair
    {
        public long X { get; set; }
        public long Y { get; set; }
    }
}

/// <summary>The other <c>Pair</c>, with its fields in the other order.</summary>
public static partial class NsB
{
    [GobStruct("Pair")]
    public partial class Pair
    {
        public long Y { get; set; }
        public long X { get; set; }
    }
}
