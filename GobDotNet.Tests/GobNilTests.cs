using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <see cref="GobNil.Value"/> stands in for a nil interface map key, which a
/// Dictionary cannot hold. Go's <c>map[any]int{nil: 1, "a": 2}</c> used to be a
/// decode error.
/// </summary>
public class GobNilTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    internal static GobObject Point(long x, long y) =>
        new("main.Point", new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int)),
            [new("X", x), new("Y", y)]);

    [Fact]
    public void GobNil_IsASingletonThatPrintsAsNil()
    {
        Assert.Same(GobNil.Value, GobNil.Value);
        Assert.Equal("nil", GobNil.Value.ToString());
    }

    [Fact]
    public void Decode_NilInterfaceMapKey_IsGobNil()
    {
        var map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(Fixture("map_nil_key")));

        Assert.Equal(2, map.Count);
        Assert.Equal(1L, map[GobNil.Value]);
        Assert.Equal(2L, map["a"]);
    }

    [Fact]
    public void Encode_GobNilKey_RoundTripsAsANilInterface()
    {
        var bytes = Gob.Encode(new Dictionary<object, long> { [GobNil.Value] = 1, [Point(1, 2)] = 2 });

        var map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(bytes));
        Assert.Equal(1L, map[GobNil.Value]);
        var (key, value) = map.Single(kv => kv.Key is GobObject);
        Assert.Equal(2L, value);
        Assert.Equal(1L, ((GobObject)key)["X"]);
    }

    [Fact]
    public void Encode_GobNilAsAnInterfaceValue_IsANilInterface()
    {
        var schema = new GobSchema("Box", ("Value", GobFieldType.Interface), ("Tail", GobFieldType.String));
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["Value"] = GobNil.Value, ["Tail"] = "t" }, schema);

        var box = Gob.Decode<GobObject>(bytes);
        Assert.Null(box["Value"]);
        Assert.Equal("t", box["Tail"]);
    }
}
