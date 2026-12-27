using System.Numerics;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// A value of the wrong C# type for its Go wire kind is a <see cref="GobEncodeException"/>
/// naming where it is (struct and field, element, map key or value), the Go kind and the
/// C# type; never a value written as something else, and never an
/// <see cref="OverflowException"/>, <see cref="InvalidCastException"/> or
/// <see cref="FormatException"/>. A slot takes the types its decoder produces for that
/// kind, plus a few that convert exactly: any integer type or enum whose value fits for
/// an int or uint, an integer for a float or complex, a <c>List&lt;byte&gt;</c> for
/// <c>[]byte</c>, any <c>IEnumerable</c> but a string or dictionary for a slice, and a
/// dictionary with string keys for a struct.
/// </summary>
public partial class WrongTypeTests
{
    private static readonly GobSchema Leaf = new("Leaf", ("X", GobFieldType.Int));
    private static readonly GobSchema S = new("S",
        ("I", GobFieldType.Int), ("U", GobFieldType.UInt), ("B", GobFieldType.Bool),
        ("F", GobFieldType.Float), ("C", GobFieldType.Complex), ("Str", GobFieldType.String),
        ("Bytes", GobFieldType.Bytes), ("L", GobFieldType.SliceOf(GobFieldType.Int)),
        ("M", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)), ("P", GobFieldType.StructOf(Leaf)),
        ("A", GobFieldType.ArrayOf(GobFieldType.Int, 2)));

    private static byte[] Encode(string field, object? value) =>
        Gob.Encode(new Dictionary<string, object?> { [field] = value }, S);

    private static GobEncodeException Rejected(string field, object? value) =>
        Assert.Throws<GobEncodeException>(() => Encode(field, value));

    private static object? RoundTrip(string field, object? value) => Gob.Decode<GobObject>(Encode(field, value))[field];

    public enum Small : byte { One = 1 }
    public enum Huge : ulong { Top = ulong.MaxValue }

    public static TheoryData<string, object?, string> WrongValues => new()
    {
        // field, value, the C# type the message names
        { "I", 3.7, "Double" },
        { "I", 2.5f, "Single" },
        { "I", "12", "String" },
        { "I", 'A', "Char" },
        { "I", 1.5m, "Decimal" },
        { "I", true, "Boolean" },
        { "I", ulong.MaxValue, "UInt64" },
        { "I", Huge.Top, "Huge" },
        { "U", -1L, "Int64" },
        { "U", (sbyte)-1, "SByte" },
        { "B", 1L, "Int64" },
        { "B", "true", "String" },
        { "F", "1.5", "String" },
        { "F", true, "Boolean" },
        { "C", "1", "String" },
        { "Str", 5L, "Int64" },
        { "Str", 'c', "Char" },
        { "Bytes", "abc", "String" },
        { "Bytes", new List<int> { 1 }, "List<Int32>" },
        { "L", 5L, "Int64" },
        { "L", "abc", "String" },
        { "L", new Dictionary<string, long> { ["a"] = 1 }, "Dictionary<String, Int64>" },
        { "M", 7L, "Int64" },
        { "M", new List<KeyValuePair<string, long>> { new("a", 1) }, "List<KeyValuePair<String, Int64>>" },
        { "P", 5L, "Int64" },
        { "P", "hello", "String" },
        { "A", 5L, "Int64" },
    };

    [Theory]
    [MemberData(nameof(WrongValues))]
    public void WrongType_IsAnEncodeError_NamingFieldKindAndType(string field, object? value, string typeName)
    {
        var error = Rejected(field, value);

        Assert.Contains($"S.{field}", error.Message);
        Assert.Contains(typeName, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void ZeroOfTheWrongType_IsNotOmitted_ButRejected()
    {
        Rejected("I", "0");
        Rejected("I", 0.0);
        Rejected("B", 0L);
        Rejected("Str", 0L);
    }

    [Fact]
    public void Integers_FitAnyIntegerSlot_InRange()
    {
        Assert.Equal(5L, RoundTrip("I", (byte)5));
        Assert.Equal(5L, RoundTrip("I", 5U));
        Assert.Equal(long.MaxValue, RoundTrip("I", (ulong)long.MaxValue));
        Assert.Equal(-5L, RoundTrip("I", (nint)(-5)));
        Assert.Equal(1L, RoundTrip("I", Small.One));
        Assert.Equal(7UL, RoundTrip("U", 7L));
        Assert.Equal(ulong.MaxValue, RoundTrip("U", Huge.Top));
        Assert.Equal(ulong.MaxValue, RoundTrip("U", (UInt128)ulong.MaxValue));
        Rejected("U", (UInt128)ulong.MaxValue + 1);
        Rejected("I", (Int128)long.MinValue - 1);
    }

    [Fact]
    public void OutOfRange_NamesTheValue()
    {
        Assert.Contains("18446744073709551615", Rejected("I", ulong.MaxValue).Message);
        Assert.Contains("-1", Rejected("U", -1L).Message);
    }

    [Fact]
    public void FloatsAndComplexes_TakeIntegers()
    {
        Assert.Equal(5.0, RoundTrip("F", 5L));
        Assert.Equal(1.5, RoundTrip("F", 1.5f));
        Assert.Equal(new Complex(2, 0), RoundTrip("C", 2L));
        Assert.Equal(new Complex(2.5, 0), RoundTrip("C", 2.5));
    }

    [Fact]
    public void ByteLists_AreBytes()
    {
        Assert.Equal(new byte[] { 1, 2 }, RoundTrip("Bytes", new List<byte> { 1, 2 }));
        Assert.Equal(new byte[] { 3 }, RoundTrip("Bytes", new ArraySegment<byte>([9, 3], 1, 1)));
    }

    [Fact]
    public void AnyEnumerable_IsASlice_AndAnArray()
    {
        Assert.Equal([1L, 2L], Assert.IsType<List<object?>>(RoundTrip("L", new HashSet<long> { 1, 2 }.OrderBy(x => x))));
        Assert.Equal([1L, 2L], Assert.IsType<object?[]>(RoundTrip("A", new[] { 1, 2 })));
    }

    [Fact]
    public void DictionaryWithStringKeys_IsAStruct()
    {
        var leaf = Assert.IsType<GobObject>(RoundTrip("P", new Dictionary<string, long> { ["X"] = 1 }));
        Assert.Equal(1L, leaf["X"]);
    }

    [Fact]
    public void UnknownKeys_AreRejected_NamingKeyAndSchema()
    {
        var error = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["I"] = 1L, ["Typo"] = 2L }, S));
        Assert.Contains("\"Typo\"", error.Message);
        Assert.Contains("S", error.Message);

        error = Rejected("P", new Dictionary<string, long> { ["X"] = 1, ["Y"] = 2 });
        Assert.Contains("\"Y\"", error.Message);
        Assert.Contains("Leaf", error.Message);

        Rejected("P", new Dictionary<object, object?> { [1L] = 1L });
        Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new GobObject("Leaf", Leaf, [new("X", 1L), new("Z", 2L)])));
    }

    [Fact]
    public void StructWithItsOwnSchema_MustCarryTheSlotsSchema()
    {
        var other = new GobSchema("Leaf", ("Y", GobFieldType.Int));
        var error = Rejected("P", new GobObject("Leaf", other, [new("Y", 1L)]));
        Assert.Contains("S.P", error.Message);

        // One with an equal definition is the same type.
        var equal = new GobSchema("Leaf", ("X", GobFieldType.Int));
        Assert.Equal(1L, Assert.IsType<GobObject>(RoundTrip("P", new GobObject("Leaf", equal, [new("X", 1L)])))["X"]);

        Rejected("P", new OtherLeaf { Y = 1 });
        Assert.Equal(2L, Assert.IsType<GobObject>(RoundTrip("P", new LeafClass { X = 2 }))["X"]);
    }

    [Fact]
    public void ElementsAndMapEntries_AreNamedByPosition()
    {
        Assert.Contains("S.L[1]", Rejected("L", new List<object?> { 1L, "x" }).Message);
        var error = Rejected("M", new Dictionary<string, object?> { ["a"] = "x" });
        Assert.Contains("S.M[\"a\"]", error.Message);
        error = Rejected("M", new Dictionary<object, object?> { [5L] = 1L });
        Assert.Contains("S.M key", error.Message);
    }

    [Fact]
    public void NestedPath_NamesEveryLevel()
    {
        var outer = new GobSchema("Outer", ("Items", GobFieldType.SliceOf(GobFieldType.StructOf(Leaf))));
        var error = Assert.Throws<GobEncodeException>(() => Gob.Encode(new Dictionary<string, object?>
        {
            ["Items"] = new List<object?> { new Dictionary<string, object?> { ["X"] = 1L }, new Dictionary<string, object?> { ["X"] = 2.5 } },
        }, outer));
        Assert.Contains("Outer.Items[1].X", error.Message);
    }

    [Fact]
    public void SemanticType_OfTheWrongType_IsAnEncodeError()
    {
        var level = GobFieldType.SemanticInt<int>(v => (int)v, v => v, 0);
        var schema = new GobSchema("T", ("Level", level));
        var error = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["Level"] = 42L }, schema));
        Assert.Contains("T.Level", error.Message);
        Assert.Contains("Int64", error.Message);
        Assert.Contains("Int32", error.Message);
    }

    [Fact]
    public void ThrowingConverter_IsAnEncodeError_WithTheCause()
    {
        var boom = new InvalidOperationException("boom");
        var level = GobFieldType.SemanticString<string>(v => v, _ => throw boom, "");
        var schema = new GobSchema("T", ("Level", level));
        var error = Assert.Throws<GobEncodeException>(() =>
            Gob.Encode(new Dictionary<string, object?> { ["Level"] = "x" }, schema));
        Assert.Same(boom, error.InnerException);
        Assert.Contains("T.Level", error.Message);
    }

    [Fact]
    public void ThrowingGetter_IsAnEncodeError_WithTheCause_OnBothPaths()
    {
        var generated = Assert.Throws<GobEncodeException>(() => Gob.Encode(new ThrowingGenerated()));
        Assert.IsType<InvalidOperationException>(generated.InnerException);
        Assert.Contains("ThrowingGenerated.Bad", generated.Message);

        var reflected = Assert.Throws<GobEncodeException>(() => Gob.Encode(new ThrowingReflected()));
        Assert.IsType<InvalidOperationException>(reflected.InnerException);
        Assert.Contains("ThrowingReflected.Bad", reflected.Message);
    }

    [Fact]
    public void TopLevelValue_OfTheWrongType_IsAnEncodeError()
    {
        Assert.Throws<GobEncodeException>(() => Gob.Encode("x", GobFieldType.Int));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(3.5, GobFieldType.Int));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(-1, GobFieldType.UInt));
        Assert.Throws<GobEncodeException>(() => Gob.Encode("abc", GobFieldType.SliceOf(GobFieldType.Int)));
        Assert.Throws<GobEncodeException>(() => Gob.Encode(5L, GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)));
        Assert.Equal(5L, Gob.Decode(Gob.Encode(5, GobFieldType.Int)));
    }

    [GobStruct("Leaf")]
    public partial class LeafClass { public long X { get; set; } }

    [GobStruct("Leaf")]
    public partial class OtherLeaf { public long Y { get; set; } }

    [GobStruct("ThrowingGenerated")]
    public partial class ThrowingGenerated { public long Bad => throw new InvalidOperationException("getter"); }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("ThrowingReflected")]
    public class ThrowingReflected { public long Bad => throw new InvalidOperationException("getter"); }
#pragma warning restore GOB001
}
