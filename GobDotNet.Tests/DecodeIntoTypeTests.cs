using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <c>Decode&lt;T&gt;</c> into a type of your own needs no <see cref="GobDecoder.Register{T}"/>,
/// as encoding one needs none: when the top-level value is a struct whose Go name is not
/// registered, and <typeparamref name="T"/> is a class or struct the decoder can create
/// (generated, or by reflection, by the rules <c>Register&lt;T&gt;</c> follows) and is not
/// itself registered under another name, the value becomes a <typeparamref name="T"/>.
/// A registration still decides: the registered type is what the value becomes.
/// </summary>
public partial class DecodeIntoTypeTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    [GobStruct("Point")]
    public partial class Point
    {
        public long X { get; set; }
        public long Y { get; set; }
    }

    [GobStruct("NestedStruct")]
    public partial class Nested
    {
        public string Label { get; set; } = "";
        public Point Origin { get; set; } = new();
    }

    [GobStruct("Point")]
    public partial record struct PointStruct(long X, long Y);

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Point")]
    public class PointReflected
    {
        public long X { get; set; }
        public long Y { get; set; }
    }
#pragma warning restore GOB001

    /// <summary>A class with no [GobStruct] at all, as Register&lt;T&gt; takes too.</summary>
    public class PlainPoint
    {
        public long X { get; set; }
        public long Y { get; set; }
    }

    public class Other { public long X { get; set; } }

    [Fact]
    public void GobDecodeT_IntoAGeneratedClass_NeedsNoRegister()
    {
        var bytes = Gob.Encode(new Point { X = 3, Y = 4 });

        Point p;
        using (GobReflection.OffForTest())
            p = Gob.Decode<Point>(bytes);

        Assert.Equal((3L, 4L), (p.X, p.Y));
    }

    [Fact]
    public void IntoARecordStruct_TheReflectionPath_AndAPlainClass()
    {
        var bytes = Gob.Encode(new Point { X = 3, Y = 4 });

        using (GobReflection.OffForTest())
            Assert.Equal(new PointStruct(3, 4), Gob.Decode<PointStruct>(bytes));
        Assert.Equal(3L, Gob.Decode<PointReflected>(bytes).X);
        Assert.Equal(4L, Gob.Decode<PlainPoint>(bytes).Y);
        Assert.Equal(new PointStruct(3, 4), Gob.Decode<PointStruct?>(bytes));
    }

    [Fact]
    public void DecoderDecodeT_AndTryDecodeT_OverAStream()
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Encode(new Point { X = 1 });
        enc.Encode(new Point { X = 2 });
        enc.Encode(new Point { X = 3 });
        ms.Position = 0;
        var dec = new GobDecoder(ms);

        Assert.Equal(1L, dec.Decode<Point>().X);
        var rest = new List<long>();
        while (dec.TryDecode(out Point p)) rest.Add(p.X);
        Assert.Equal([2L, 3L], rest);
    }

    [Fact]
    public void NestedStructs_BecomeTheirPropertyTypes()
    {
        var back = Gob.Decode<Nested>(Gob.Encode(new Nested { Label = "o", Origin = new Point { X = 5, Y = 6 } }));
        Assert.Equal("o", back.Label);
        Assert.Equal((5L, 6L), (back.Origin.X, back.Origin.Y));
    }

    [Fact]
    public void ARegistration_StillDecides()
    {
        var bytes = Gob.Encode(new Point { X = 3, Y = 4 });

        // The Go name registered to another type: that type is what the value becomes.
        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<Other>("Point");
        Assert.Throws<InvalidCastException>(() => dec.Decode<Point>());

        // T registered under another Go name: a "Point" is not what it was mapped to.
        dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<Point>("Pt");
        Assert.Throws<InvalidCastException>(() => dec.Decode<Point>());

        // T registered under this name, as before.
        dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<Point>("Point");
        Assert.Equal(3L, dec.Decode<Point>().X);
    }

    [Fact]
    public void TheValueAsItDecodes_AndTypesNoStructBecomes_AreUnchanged()
    {
        var bytes = Gob.Encode(new Point { X = 3, Y = 4 });

        Assert.IsType<GobObject>(Gob.Decode<GobObject>(bytes));
        Assert.IsType<GobObject>(Gob.Decode<object>(bytes));
        Assert.IsType<GobObject>(Gob.Decode<IReadOnlyDictionary<string, object?>>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<string>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<List<long>>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<Dictionary<string, long>>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<DateTimeOffset>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<long>(bytes));
    }

    [Fact]
    public void AStructInATopLevelInterface_IsNotTheTopLevelStruct()
    {
        // Go's Encode(&v) with v any: Go refuses to decode it into a Point too.
        var bytes = Gob.Encode(new GobInterface("main.Point", GobFieldType.StructOf(GobSchema.For<Point>()), new Point { X = 1 }));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<Point>(bytes));
    }

    [Fact]
    public void ATypeThatCannotBeCreated_SaysWhy()
    {
        var bytes = Gob.Encode(new Point { X = 3, Y = 4 });
        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode<NoConstructor>(bytes));
        Assert.Contains("NoConstructor", error.Message);
    }

    public class NoConstructor
    {
        public NoConstructor(string a, string b) { }
        public long X { get; set; }
    }

    [SkippableTheory]
    [Trait("Category", "GoVerify")]
    [InlineData("struct_simple")]
    [InlineData("struct_nested")]
    public void GoVerify_GoFixture_StraightIntoAGeneratedClass(string fixture)
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        // No Register call, and no reflection, as a NativeAOT app runs.
        byte[] original = Fixture(fixture);
        byte[] again;
        using (GobReflection.OffForTest())
            again = fixture == "struct_simple"
                ? Gob.Encode(Gob.Decode<GeneratedShapes.GoPoint>(original))
                : Gob.Encode(Gob.Decode<GeneratedShapes.GoNested>(original));

        Assert.Equal(GoVerifyTests.RunGoVerify(fixture, original).GetRawText(),
            GoVerifyTests.RunGoVerify(fixture, again).GetRawText());
    }
}
