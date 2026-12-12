using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Go arrays (<c>[N]T</c>). Go always sends an array field, all-zero included, so an
/// array field is absent only when it is a nil pointer (<c>*[3]int</c>); it decodes to
/// null, like an absent struct field, and null re-encodes as absent. A Go array has
/// exactly its type's length, so the encoder rejects any other count wherever an array
/// goes (Go would reject the stream: "length mismatch in decodeArray").
/// </summary>
public class ArrayTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static readonly GobFieldType Int3 = GobFieldType.ArrayOf(GobFieldType.Int, 3);

    // ── Decoding ──────────────────────────────────────────────────────────────

    [Fact]
    public void AbsentArrayField_DecodesToNull()
    {
        var value = Gob.Decode<GobObject>(Fixture("array_pointer_nil"));
        Assert.Null(value["A"]);
        Assert.Equal(7L, value["B"]);
    }

    [Theory]
    [InlineData("array_pointer_zero")]
    [InlineData("array_value_zero")]
    public void SentZeroArray_DecodesToItsElements(string fixture)
    {
        var value = Gob.Decode<GobObject>(Fixture(fixture));
        Assert.Equal(new object?[] { 0L, 0L, 0L }, Assert.IsType<object?[]>(value["A"]));
    }

    [Theory]
    [InlineData("array_pointer_nil", false)]
    [InlineData("array_pointer_zero", true)]
    [InlineData("array_value_zero", true)]
    [InlineData("array_field", true)]
    public void DecodedArrayField_ReencodesAsItCame(string fixture, bool sent)
    {
        byte[] data = Fixture(fixture);
        var again = Gob.Decode<GobObject>(Gob.Encode<object>(Gob.Decode<GobObject>(data)));
        Assert.Equal(sent, again["A"] is not null);
        Assert.Equal(Gob.Decode<GobObject>(data)["A"], again["A"]);
    }

    [Fact]
    public void AbsentArrayField_InARegisteredClass_LeavesThePropertyNull()
    {
        var dec = new GobDecoder(new MemoryStream(Fixture("array_pointer_nil")));
        dec.Register<PtrArray>("PtrArray");
        var value = dec.Decode<PtrArray>();
        Assert.Null(value.A);
        Assert.Equal(7, value.B);
    }

    public sealed class PtrArray
    {
        public long[]? A { get; set; }
        public long B { get; set; }
    }

    // ── Encoding: the length is part of the type ─────────────────────────────

    private static GobEncodeException EncodeField(GobFieldType type, object? value) =>
        Assert.Throws<GobEncodeException>(() => Gob.Encode(
            new Dictionary<string, object?> { ["F"] = value }, new GobSchema("S", ("F", type))));

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ArrayField_OfTheWrongLength_IsRejected(int count)
    {
        var ex = EncodeField(Int3, Enumerable.Repeat(1L, count).ToArray());
        Assert.Contains("3 elements", ex.Message);
        Assert.Contains($"from {count} elements", ex.Message);
    }

    [Fact]
    public void EmptyArray_ForANonEmptyArrayType_IsRejected()
    {
        // Empty is not zero: Go's zero [3]int has three elements, and Go sends it.
        var ex = EncodeField(Int3, Array.Empty<long>());
        Assert.Contains("from 0 elements", ex.Message);
    }

    [Fact]
    public void NullArrayField_IsOmitted()
    {
        var schema = new GobSchema("PtrArray", ("A", Int3), ("B", GobFieldType.Int));
        var value = Gob.Decode<GobObject>(Gob.Encode(
            new Dictionary<string, object?> { ["A"] = null, ["B"] = 7L }, schema));
        Assert.Null(value["A"]);
        Assert.Equal(7L, value["B"]);
    }

    [Fact]
    public void ArrayOfTheWrongLength_IsRejectedWhereverItGoes()
    {
        var two = new long[] { 1, 2 };
        // An element, a map key, a map value.
        EncodeField(GobFieldType.SliceOf(Int3), new[] { two });
        EncodeField(GobFieldType.MapOf(Int3, GobFieldType.Int), new Dictionary<object, long> { [two] = 1 });
        EncodeField(GobFieldType.MapOf(GobFieldType.Int, Int3), new Dictionary<long, object> { [1] = two });
        // A null element: Go has no nil array.
        var ex = EncodeField(GobFieldType.SliceOf(Int3), new long[]?[] { null });
        Assert.Contains("from null", ex.Message);
        // An interface value.
        ex = Assert.Throws<GobEncodeException>(() => Gob.Encode(new GobInterface("[3]int", Int3, two)));
        Assert.Contains("from 2 elements", ex.Message);
    }

    [Fact]
    public void ArrayOfTheRightLength_RoundTrips()
    {
        var value = Gob.Decode<GobObject>(Gob.Encode(
            new Dictionary<string, object?> { ["F"] = new long[] { 0, 0, 0 } }, new GobSchema("S", ("F", Int3))));
        Assert.Equal(new object?[] { 0L, 0L, 0L }, value["F"]);
    }
}
