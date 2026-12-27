using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// What <see cref="GobEncoder.Encode{T}(T)"/> sends at the top level. It goes by the
/// value's own type when <typeparamref name="T"/> says nothing of it (<c>object</c>, an
/// interface, an abstract class), and by <typeparamref name="T"/> otherwise. A null
/// <c>object</c> is Go's top-level nil interface; a null of any other type cannot be a
/// top-level gob value. A <see cref="TimeSpan"/> is a <c>time.Duration</c>, and a
/// nullable with a value is its value.
/// </summary>
public partial class TopLevelEncodeTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    [GobStruct("Pair")]
    public partial class Pair
    {
        public long X { get; set; }
        public long Y { get; set; }
    }

    [Fact]
    public void ValuesTypedObject_GoByTheirOwnType()
    {
        Assert.Equal(Gob.Encode(42L), Gob.Encode<object>(42L));
        Assert.Equal(Gob.Encode("s"), Gob.Encode<object>("s"));
        Assert.Equal(Gob.Encode(new Pair { X = 1 }), Gob.Encode<object>(new Pair { X = 1 }));

        // A loop over mixed values, as a List<object> gives them.
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        foreach (object item in new List<object> { 1L, "two", new Pair { X = 3 }, new List<long> { 4 } })
            enc.Encode(item);
        stream.Position = 0;
        var dec = new GobDecoder(stream);
        Assert.Equal(1L, dec.Decode());
        Assert.Equal("two", dec.Decode());
        Assert.Equal(3L, dec.Decode<GobObject>()["X"]);
        Assert.Equal([4L], dec.Decode<List<object?>>());
    }

    [Fact]
    public void ValuesTypedAsAnInterface_GoByTheirOwnType()
    {
        Assert.Equal(Gob.Encode(new List<long> { 1, 2 }), Gob.Encode<IReadOnlyList<long>>(new List<long> { 1, 2 }));
        Assert.Equal(Gob.Encode(new List<long> { 1, 2 }), Gob.Encode<IEnumerable<long>>(new List<long> { 1, 2 }));
    }

    [Fact]
    public void ALazySequence_NeedsItsGoType()
    {
        IEnumerable<long> lazy = new[] { 1, 2 }.Select(i => (long)i);

        var error = Assert.Throws<GobEncodeException>(() => Gob.Encode(lazy));
        Assert.Contains("GobFieldType.SliceOf", error.Message);
        Assert.Equal(Gob.Encode(new List<long> { 1, 2 }), Gob.Encode(lazy, GobFieldType.SliceOf(GobFieldType.Int)));
    }

    [Fact]
    public void NullObject_IsGosTopLevelNilInterface()
    {
        byte[] nil = [0x03, 0x10, 0x00, 0x00];
        Assert.Equal(nil, Gob.Encode<object?>(null));
        Assert.Equal(nil, Gob.Encode(null, GobFieldType.Interface));
        Assert.Null(Gob.Decode(nil));
    }

    [Fact]
    public void NullOfAnyOtherType_IsAnEncodeError_SayingSo()
    {
        var error = Assert.Throws<GobEncodeException>(() => Gob.Encode<Pair?>(null));
        Assert.Contains("null Pair", error.Message);
        Assert.Contains("cannot be nil", error.Message);
        Assert.Contains("null String", Assert.Throws<GobEncodeException>(() => Gob.Encode<string?>(null)).Message);
        Assert.Contains("null Nullable<Int32>", Assert.Throws<GobEncodeException>(() => Gob.Encode<int?>(null)).Message);
        Assert.Contains("null List<Int64>", Assert.Throws<GobEncodeException>(() => Gob.Encode<List<long>?>(null)).Message);
    }

    [Fact]
    public void TimeSpan_IsADuration_AndANullableItsValue()
    {
        Assert.Equal(5_000_000_000L, Gob.Decode(Gob.Encode(TimeSpan.FromSeconds(5))));
        Assert.Equal(Gob.Encode(TimeSpan.FromSeconds(5), GobFieldType.Duration), Gob.Encode(TimeSpan.FromSeconds(5)));
        Assert.Equal(Gob.Encode(5), Gob.Encode<int?>(5));
        Assert.Equal(Gob.Encode(TimeSpan.FromSeconds(1)), Gob.Encode<TimeSpan?>(TimeSpan.FromSeconds(1)));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(TimeSpan.MaxValue));
    }

    [Fact]
    public void ATypeGobCannotCarry_NamesTheType()
    {
        var error = Assert.Throws<GobEncodeException>(() => Gob.Encode('c'));
        Assert.Contains("Char", error.Message);
        error = Assert.Throws<GobEncodeException>(() => Gob.Encode<object>(1.5m));
        Assert.Contains("Decimal", error.Message);
    }

    [Fact]
    public void GobInterface_WithANullValue_SendsTheZeroValue_ButAnArrayNeedsItsElements()
    {
        Assert.Equal(0L, Gob.Decode(Gob.Encode(new GobInterface("int", GobFieldType.Int, null))));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(new GobInterface("[2]int", GobFieldType.ArrayOf(GobFieldType.Int, 2), null)));
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_NilInterfaces_DecodedAndReencoded()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        // Go's []any{nil, 1}, map[string]any{"a": nil}, map[any]int{nil: 1} and a
        // top-level nil interface, decoded with WrapInterfaces and encoded again.
        byte[] original = Fixture("interface_nils");
        var values = WrapInterfacesTests.DecodeAll(original, wrap: true, null);
        Assert.Equal(4, values.Count);
        Assert.Null(values[3]);
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(values[0], GobFieldType.SliceOf(GobFieldType.Interface));
        enc.Encode(values[1], GobFieldType.MapOf(GobFieldType.String, GobFieldType.Interface));
        enc.Encode(values[2], GobFieldType.MapOf(GobFieldType.Interface, GobFieldType.Int));
        enc.Encode<object?>(values[3]);

        Assert.Equal(GoVerifyTests.RunGoVerify("interface_nils", original).GetRawText(),
            GoVerifyTests.RunGoVerify("interface_nils", stream.ToArray()).GetRawText());
        Assert.EndsWith("03100000", Convert.ToHexString(stream.ToArray()));
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_TopLevelNilInterface()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        var result = GoVerifyTests.RunGoVerify("interface_toplevel_point", Gob.Encode<object?>(null));
        Assert.Equal("<nil>", result.GetProperty("type").GetString());
    }
}
