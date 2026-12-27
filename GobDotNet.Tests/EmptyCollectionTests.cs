using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Which empty fields go on the wire, as Go decides: a slice field is omitted when nil
/// or empty, a map field only when nil, since a receiver may write to an empty map and
/// panics on a nil one. Arrays and structs are always sent unless null. An absent map
/// field decodes to an empty map, so a Go nil map comes back empty and writable; a
/// null field sends Go a nil map.
/// </summary>
public class EmptyCollectionTests
{
    private static readonly GobSchema HasMap = new("HasMap",
        ("M", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)),
        ("N", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)),
        ("X", GobFieldType.Int));

    private static readonly GobSchema HasSlice = new("HasSlice",
        ("L", GobFieldType.SliceOf(GobFieldType.Int)), ("X", GobFieldType.Int));

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    [Fact]
    public void EmptyMapField_IsSent_NullIsNot()
    {
        var withEmpty = Gob.Encode(new Dictionary<string, object?>
            { ["M"] = new Dictionary<string, long>(), ["N"] = null, ["X"] = 1L }, HasMap);
        var withNull = Gob.Encode(new Dictionary<string, object?> { ["M"] = null, ["N"] = null, ["X"] = 1L }, HasMap);

        Assert.True(withEmpty.Length > withNull.Length);
    }

    [Fact]
    public void EmptySliceField_IsOmitted_WhateverTheEnumerable()
    {
        byte[] Encode(object? list) =>
            Gob.Encode(new Dictionary<string, object?> { ["L"] = list, ["X"] = 1L }, HasSlice);

        byte[] none = Encode(null);
        Assert.Equal(none, Encode(new List<long>()));
        Assert.Equal(none, Encode(Array.Empty<long>()));
        Assert.Equal(none, Encode(new HashSet<long>()));
        Assert.Equal(none, Encode(Enumerable.Range(0, 0).Select(i => (long)i)));
    }

    [Fact]
    public void LazySliceField_IsEnumeratedOnce()
    {
        int runs = 0;
        IEnumerable<long> Items()
        {
            runs++;
            yield return 1;
            yield return 2;
        }

        var bytes = Gob.Encode(new Dictionary<string, object?> { ["L"] = Items(), ["X"] = 1L }, HasSlice);

        Assert.Equal(1, runs);
        Assert.Equal([1L, 2L], Assert.IsType<List<object?>>(Gob.Decode<GobObject>(bytes)["L"]));
    }

    [Fact]
    public void AbsentMapField_DecodesToAnEmptyMap()
    {
        var value = Gob.Decode<GobObject>(Fixture("map_empty_field"));

        Assert.Empty(Assert.IsType<Dictionary<object, object?>>(value["M"]));
        Assert.Empty(Assert.IsType<Dictionary<object, object?>>(value["N"]));
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_EmptyMap_StaysNonNil_NullIsNil()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        var result = GoVerifyTests.RunGoVerify("has_map", Gob.Encode(new Dictionary<string, object?>
            { ["M"] = new Dictionary<string, long>(), ["N"] = null, ["X"] = 1L }, HasMap));

        Assert.False(result.GetProperty("MNil").GetBoolean());
        Assert.True(result.GetProperty("NNil").GetBoolean());
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_DecodedEmptyMap_ReencodesNonNil()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        // Go's HasMap{M: map[string]int{}, N: nil}: both decode to empty maps, and both
        // go back as empty maps, so Go reads a non-nil M (and a non-nil N, the safe way
        // round: a nil map panics on write).
        var value = Gob.Decode<GobObject>(Fixture("map_empty_field"));

        var result = GoVerifyTests.RunGoVerify("has_map", Gob.Encode<object>(value));

        Assert.False(result.GetProperty("MNil").GetBoolean());
        Assert.Equal(1, result.GetProperty("X").GetInt64());
    }
}
