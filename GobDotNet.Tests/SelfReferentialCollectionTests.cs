using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Collection types that contain themselves with no struct in the loop: Go's
/// <c>type S []S</c>, <c>type M map[string]M</c> and <c>type A [2][]A</c>. A descriptor
/// whose element type is a function, called once, can refer to itself
/// (<c>SliceOf(() => S)</c>); the decoder builds such descriptors for cyclic wire types
/// (before, it typed the inner occurrence as an interface, and the value could not be
/// re-encoded), and the encoder gives such a type its ID when its own element leads
/// back to it.
/// </summary>
public class SelfReferentialCollectionTests
{
    internal static readonly GobFieldType S = GobFieldType.SliceOf(() => S);
    internal static readonly GobFieldType M = GobFieldType.MapOf(GobFieldType.String, () => M);
    internal static readonly GobFieldType A = GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2);

    internal static readonly GobSchema SelfRef = new("SelfRef",
        ("S", S), ("M", M), ("A", A), ("N", GobFieldType.Int));

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    // The values of the self_ref fixtures, as C# builds them.
    internal static List<object?> SValue() => [new List<object?>(), new List<object?> { new List<object?>() }];

    internal static Dictionary<string, object?> MValue() =>
        new() { ["a"] = new Dictionary<string, object?> { ["b"] = new Dictionary<string, object?>() } };

    internal static object?[] AValue() =>
        [new List<object?> { new object?[] { new List<object?>(), new List<object?>() } }, new List<object?>()];

    // ── The lazy element API ──────────────────────────────────────────────────

    [Fact]
    public void LazyDescriptors_ReferToThemselves()
    {
        Assert.Same(S, ((SliceType)S).Elem);
        Assert.Same(M, ((MapType)M).Value);
        Assert.Same(GobFieldType.String, ((MapType)M).Key);
        Assert.Same(A, ((SliceType)((ArrayType)A).Elem).Elem);
        Assert.Equal(2, ((ArrayType)A).Length);
    }

    [Fact]
    public void LazyElement_IsResolvedOnce_AcrossThreads()
    {
        int calls = 0;
        var slice = (SliceType)GobFieldType.SliceOf(() =>
        {
            Interlocked.Increment(ref calls);
            Thread.Sleep(10);
            return GobFieldType.Int;
        });

        var seen = new GobFieldType[16];
        Parallel.For(0, seen.Length, i => seen[i] = slice.Elem);

        Assert.Equal(1, calls);
        Assert.All(seen, e => Assert.Same(GobFieldType.Int, e));
    }

    [Fact]
    public void LazyElement_ReturningNull_Throws_AndCanBeRetried()
    {
        GobFieldType? later = null;
        var slice = (SliceType)GobFieldType.SliceOf(() => later!);

        Assert.Throws<InvalidOperationException>(() => slice.Elem);
        later = GobFieldType.String;
        Assert.Same(GobFieldType.String, slice.Elem);
    }

    [Fact]
    public void LazyElement_AskingForItsOwnResult_Throws()
    {
        SliceType? self = null;
        self = (SliceType)GobFieldType.SliceOf(() => self!.Elem);
        Assert.Throws<InvalidOperationException>(() => self.Elem);
    }

    [Fact]
    public void Factories_RejectNull()
    {
        Assert.Throws<ArgumentNullException>(() => GobFieldType.SliceOf((Func<GobFieldType>)null!));
        Assert.Throws<ArgumentNullException>(() => GobFieldType.MapOf(GobFieldType.String, (Func<GobFieldType>)null!));
        Assert.Throws<ArgumentNullException>(() => GobFieldType.MapOf(null!, () => GobFieldType.Int));
        Assert.Throws<ArgumentNullException>(() => GobFieldType.ArrayOf((Func<GobFieldType>)null!, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => GobFieldType.ArrayOf(() => GobFieldType.Int, -1));
    }

    // ── Decoding ──────────────────────────────────────────────────────────────

    [Fact]
    public void DecodedSchema_DescribesTheCycles()
    {
        var value = Gob.Decode<GobObject>(Fixture("self_ref_fields"));
        var fields = value.Schema.Fields.ToDictionary(f => f.Name, f => f.Type);

        var s = Assert.IsType<SliceType>(fields["S"]);
        Assert.Same(s, s.Elem);
        var m = Assert.IsType<MapType>(fields["M"]);
        Assert.Same(m, m.Value);
        var a = Assert.IsType<ArrayType>(fields["A"]);
        Assert.Same(a, Assert.IsType<SliceType>(a.Elem).Elem);
    }

    [Fact]
    public void DecodedValues_MatchTheFixture()
    {
        var value = Gob.Decode<GobObject>(Fixture("self_ref_fields"));
        var s = Assert.IsType<List<object?>>(value["S"]);
        Assert.Equal(2, s.Count);
        Assert.Single(Assert.IsType<List<object?>>(s[1]));
        var a = Assert.IsType<object?[]>(value["A"]);
        Assert.Equal(2, a.Length);
        Assert.Equal(1L, value["N"]);
    }

    // ── Encoding ──────────────────────────────────────────────────────────────

    [Fact]
    public void DecodedStruct_Reencodes()
    {
        var value = Gob.Decode<GobObject>(Fixture("self_ref_fields"));
        var again = Gob.Decode<GobObject>(Gob.Encode<object>(value));
        Assert.Equal(1L, again["N"]);
        Assert.Equal(2, Assert.IsType<List<object?>>(again["S"]).Count);
    }

    [Fact]
    public void HandBuiltSchema_EncodesAndDecodes()
    {
        var bytes = Gob.Encode(new Dictionary<string, object?>
        {
            ["S"] = SValue(), ["M"] = MValue(), ["A"] = AValue(), ["N"] = 1L,
        }, SelfRef);

        var value = Gob.Decode<GobObject>(bytes);
        var m = Assert.IsType<Dictionary<object, object?>>(value["M"]);
        Assert.Empty(Assert.IsType<Dictionary<object, object?>>(
            Assert.IsType<Dictionary<object, object?>>(m["a"])["b"]));
    }

    [Fact]
    public void CyclicType_IsDefinedOncePerStream()
    {
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(SValue(), S);
        long first = stream.Length;
        enc.Encode(SValue(), S);

        // The second value carries no definition.
        Assert.True(stream.Length - first < first / 2);
        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal(2, Assert.IsType<List<object?>>(dec.Decode()).Count);
        Assert.Equal(2, Assert.IsType<List<object?>>(dec.Decode()).Count);
    }

    [Fact]
    public void AcyclicCollections_KeepTheirBytes()
    {
        // Children-first type IDs, as before cyclic collections were supported: these
        // are the bytes the encoder wrote then (v0.1.0).
        var schema = new GobSchema("T",
            ("V", GobFieldType.SliceOf(GobFieldType.SliceOf(GobFieldType.Int))),
            ("W", GobFieldType.MapOf(GobFieldType.String,
                GobFieldType.ArrayOf(GobFieldType.SliceOf(GobFieldType.Int), 2))));
        var bytes = Gob.Encode(new Dictionary<string, object?>
        {
            ["V"] = new List<object?> { new List<long> { 1 } },
            ["W"] = new Dictionary<string, object?> { ["k"] = new object?[] { new List<long> { 2 }, new List<long>() } },
        }, schema);

        Assert.Equal(
            "0CFF81020102FF8200010400000DFF83020102FF840001FF8200000FFF85010102FF860001FF82010400000FFF870401" +
            "02FF8800010C01FF8600001DFF89030101015401FF8A00010201015601FF840001015701FF880000000FFF8A01010102" +
            "0101016B0201040000",
            Convert.ToHexString(bytes));
    }

    [Fact]
    public void AbandonedEncode_LeavesNoTypeWithoutADefinition()
    {
        // The walk reserves C's ID, then an element type fails; the next encode must
        // define C, not refer to the reserved ID.
        int attempts = 0;
        GobFieldType c = null!;
        c = GobFieldType.SliceOf(() => GobFieldType.MapOf(c,
            () => attempts++ == 0 ? throw new InvalidOperationException("not yet") : GobFieldType.Int));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);

        Assert.Throws<InvalidOperationException>(() => enc.Encode(new List<object?>(), c));
        enc.Encode(new List<object?>(), c);

        stream.Position = 0;
        Assert.Empty(Assert.IsType<List<object?>>(new GobDecoder(stream).Decode()));
    }

    [Fact]
    public void AbandonedEncode_OfARecursiveStruct_LeavesNoTypeWithoutADefinition()
    {
        int attempts = 0;
        var fields = new List<(string, GobFieldType)>();
        var node = new GobSchema("Node", fields);
        fields.Add(("Next", GobFieldType.StructOf(node)));
        fields.Add(("V", GobFieldType.SliceOf(
            () => attempts++ == 0 ? throw new InvalidOperationException("not yet") : GobFieldType.Int)));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);

        Assert.Throws<InvalidOperationException>(() => enc.Encode(new GobObject("Node", node, [])));
        enc.Encode(new GobObject("Node", node, [new("V", new List<object?> { 1L })]));

        stream.Position = 0;
        Assert.Equal(new List<object?> { 1L }, new GobDecoder(stream).Decode<GobObject>()["V"]);
    }
}
