using System.Numerics;
using GobDotNet;
using static GobDotNet.Tests.GeneratedShapes;

namespace GobDotNet.Tests;

/// <summary>
/// Types whose properties the source generator reads and sets, with no reflection, so
/// they work trimmed and under NativeAOT: records, structs, init-only and required
/// properties, constructors with parameters. Each is registered by a module
/// initializer; these tests turn reflection off on their own thread, as such an app
/// does for the whole process, and compare with the reflection path where both apply.
/// </summary>
public static partial class GeneratedShapes
{
    [GobStruct("Point")]
    public partial record struct GoPoint(long X, long Y);

    [GobStruct("MixedStruct")]
    public partial record GoMixed(string Name, long Age, double Score, bool Active);

    [GobStruct("NestedStruct")]
    public partial class GoNested
    {
        public string Label { get; init; } = "";
        public GoPoint Origin { get; init; }
    }

    [GobStruct("Node")]
    public partial class GoNode
    {
        public long Val { get; set; }
        public GoNode? Next { get; set; }
    }

    [GobStruct("Event")]
    public partial class GoEvent
    {
        public string Name { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public Guid ID { get; set; }
    }

    [GobStruct("Stamps")]
    public partial class GoStamps
    {
        public DateTimeOffset Ptr { get; set; }
        public Dictionary<string, DateTimeOffset> ByName { get; set; } = [];
        public Dictionary<DateTimeOffset, string> ByTime { get; set; } = [];
        public DateTimeOffset[] Pair { get; set; } = [];
        public DateTimeOffset At { get; set; }
        public Guid ID { get; set; }
    }

    [GobStruct("Shape")]
    public partial class Shape
    {
        public string Name { get; set; } = "";
        public List<GoPoint> Points { get; set; } = [];
        public Dictionary<string, GoPoint> ByName { get; set; } = [];
        public GoNode? Head { get; set; }
    }

    [GobStruct("Conversions")]
    public partial class Conversions
    {
        public int I32 { get; set; }
        public short I16 { get; set; }
        public byte U8 { get; set; }
        public uint U32 { get; set; }
        public float F32 { get; set; }
        public TimeSpan D { get; set; }
        public byte[]? Raw { get; set; }
        public Complex C { get; set; }
        public object? Any { get; set; }
        public IList<long>? L { get; set; }
        public long[]? A { get; set; }
        public List<List<long>>? Nested { get; set; }
        public Dictionary<string, List<int>>? M { get; set; }
    }

    [GobStruct("Defaults")]
    public partial class Defaults
    {
        public long A { get; init; }
        public string B { get; init; } = "unset";
        public GoNode? Head { get; init; } = new() { Val = 9 };
        public object? Any { get; set; } = "kept";
    }

    [GobStruct("Required")]
    public partial class Required
    {
        public required string Name { get; set; }
        public long N { get; init; }
    }

    [GobStruct("Fixed")]
    public readonly partial struct Fixed
    {
        public Fixed(long x, string name)
        {
            X = x;
            Name = name;
        }

        public long X { get; }
        public string Name { get; }
    }

    [GobStruct("Computed")]
    public partial class Computed
    {
        public long X { get; set; }
        public long Twice => X * 2;
    }

#pragma warning disable GOB005 // on purpose: this one cannot be decoded into
    [GobStruct("Sealed")]
    public partial class Sealed
    {
        public Sealed(long value) => A = value;
        public long A { get; }
    }
#pragma warning restore GOB005

    [GobStruct("Box")]
    public partial class Box<T>
    {
        public long X { get; set; }
    }

    private static partial class Hidden
    {
        [GobStruct("Hidden")]
        private partial class Inner
        {
            public long X { get; set; }
        }

        internal static Type InnerType => typeof(Inner);
    }

    internal static Type HiddenType => Hidden.InnerType;

    // The reflection path's twins, for comparison. Not partial on purpose.
#pragma warning disable GOB001
    [GobStruct("Conversions")]
    public class ReflConversions
    {
        public int I32 { get; set; }
        public short I16 { get; set; }
        public byte U8 { get; set; }
        public uint U32 { get; set; }
        public float F32 { get; set; }
        public TimeSpan D { get; set; }
        public byte[]? Raw { get; set; }
        public Complex C { get; set; }
        public object? Any { get; set; }
        public IList<long>? L { get; set; }
        public long[]? A { get; set; }
        public List<List<long>>? Nested { get; set; }
        public Dictionary<string, List<int>>? M { get; set; }
    }

    [GobStruct("Defaults")]
    public class ReflDefaults
    {
        public long A { get; init; }
        public string B { get; init; } = "unset";
        public GoNode? Head { get; init; } = new() { Val = 9 };
        public object? Any { get; set; } = "kept";
    }

    [GobStruct("Sealed")]
    public class ReflSealed
    {
        public ReflSealed(long value) => A = value;
        public long A { get; }
    }

    [GobStruct("MixedStruct")]
    public record ReflMixed(string Name, long Age, double Score, bool Active);
#pragma warning restore GOB001
}

public class GeneratedAccessorsTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    internal static T DecodeAs<T>(byte[] data, string goName, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        var dec = new GobDecoder(new MemoryStream(data), codecs);
        dec.Register<T>(goName);
        return dec.Decode<T>();
    }

    private static T RoundTrip<T>(T value, string goName, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        using var _ = GobReflection.OffForTest();
        return DecodeAs<T>(Gob.Encode(value!, codecs), goName, codecs);
    }

    // ── Registration ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(typeof(GoPoint))]
    [InlineData(typeof(GoMixed))]
    [InlineData(typeof(GoNested))]
    [InlineData(typeof(Fixed))]
    [InlineData(typeof(Sealed))]
    public void PartialTypes_AreRegistered_WithTheirGeneratedSchema(Type type)
    {
        Assert.True(GobGenerated.TryGet(type, out var entry));
        using var _ = GobReflection.OffForTest();
        Assert.Same(entry.Schema, GobSchema.For(type));
    }

    [Fact]
    public void APrivatelyNestedType_RegistersThroughItsContainingTypes()
    {
        Assert.True(GobGenerated.TryGet(HiddenType, out var entry));
        Assert.Equal("Hidden", entry.Schema.Name);
    }

    [Theory]
    [InlineData(typeof(Box<long>))]
    [InlineData(typeof(ReflConversions))]
    public void GenericAndNonPartialTypes_AreNot(Type type) =>
        Assert.False(GobGenerated.TryGet(type, out _));

    [Fact]
    public void GenericTypes_StayOnTheReflectionPath()
    {
        var back = Gob.Decode<GobObject>(Gob.Encode(new Box<long> { X = 2 }));
        Assert.Equal(2L, back["X"]);

        using var _ = GobReflection.OffForTest();
        var ex = Assert.Throws<GobEncodeException>(() => Gob.Encode(new Box<long> { X = 2 }));
        Assert.Contains("Box", ex.Message);
    }

    // ── Round trips with reflection off ───────────────────────────────────────

    [Fact]
    public void RecordStruct_PositionalRecord_AndReadonlyStruct_RoundTrip()
    {
        Assert.Equal(new GoPoint(3, 4), RoundTrip(new GoPoint(3, 4), "Point"));
        Assert.Equal(new GoMixed("Ada", 36, 9.5, true), RoundTrip(new GoMixed("Ada", 36, 9.5, true), "MixedStruct"));

        var fixedValue = RoundTrip(new Fixed(7, "seven"), "Fixed");
        Assert.Equal(7, fixedValue.X);
        Assert.Equal("seven", fixedValue.Name);
    }

    [Fact]
    public void InitOnlyProperties_AndANestedRecordStruct_RoundTrip()
    {
        var back = RoundTrip(new GoNested { Label = "here", Origin = new GoPoint(1, 2) }, "NestedStruct");
        Assert.Equal("here", back.Label);
        Assert.Equal(new GoPoint(1, 2), back.Origin);
    }

    [Fact]
    public void RecursiveType_RoundTrips()
    {
        var back = RoundTrip(new GoNode { Val = 1, Next = new GoNode { Val = 2, Next = new GoNode { Val = 3 } } }, "Node");
        Assert.Equal([1L, 2L, 3L], [back.Val, back.Next!.Val, back.Next.Next!.Val]);
        Assert.Null(back.Next.Next.Next);
    }

    [Fact]
    public void GeneratedTypes_InAListAndADictionary_RoundTrip()
    {
        var shape = new Shape
        {
            Name = "tri",
            Points = [new(0, 0), new(1, 0), new(0, 1)],
            ByName = new() { ["apex"] = new(0, 1) },
            Head = new GoNode { Val = 5 },
        };

        var back = RoundTrip(shape, "Shape");

        Assert.Equal("tri", back.Name);
        Assert.Equal(shape.Points, back.Points);
        Assert.Equal(shape.ByName, back.ByName);
        Assert.Equal(5, back.Head!.Val);
    }

    [Fact]
    public void TimeAndUuid_RoundTripThroughDefaultCodecs()
    {
        var ev = new GoEvent
        {
            Name = "launch",
            At = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)),
            ID = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"),
        };

        var back = RoundTrip(ev, "Event", DefaultCodecs.All);

        Assert.Equal((ev.Name, ev.At, ev.ID), (back.Name, back.At, back.ID));
    }

    [Fact]
    public void AComputedProperty_IsEncoded_AndNeverSet()
    {
        var bytes = Gob.Encode(new Computed { X = 21 });
        Assert.Equal(42L, Gob.Decode<GobObject>(bytes)["Twice"]);
        Assert.Equal(21, RoundTrip(new Computed { X = 21 }, "Computed").X);
    }

    [Fact]
    public void GobObjectsAndGobInterfaces_StillRoundTrip()
    {
        using var _ = GobReflection.OffForTest();
        var schema = new GobSchema("Pair", ("A", GobFieldType.Int), ("B", GobFieldType.Interface));
        var pair = new GobObject("Pair", schema,
            [new("A", 1L), new("B", new GobInterface("string", GobFieldType.String, "b"))]);

        var back = Gob.Decode<GobObject>(Gob.Encode(pair), wrapInterfaces: true);

        Assert.Equal(1L, back["A"]);
        Assert.Equal(new GobInterface("string", GobFieldType.String, "b"), back["B"]);
    }

    // ── The same as the reflection path ───────────────────────────────────────

    private static Conversions SampleConversions() => new()
    {
        I32 = -5, I16 = 300, U8 = 200, U32 = 4_000_000_000, F32 = 1.5f, D = TimeSpan.FromSeconds(3),
        Raw = [1, 2, 3], C = new Complex(1, -2), Any = new GobInterface("string", GobFieldType.String, "anything"), L = [1, 2], A = [3, 4],
        Nested = [[5], [6, 7]], M = new() { ["m"] = [8] },
    };

    [Fact]
    public void GeneratedAndReflectionPaths_WriteTheSameBytes()
    {
        var generated = SampleConversions();
        var reflected = new ReflConversions
        {
            I32 = generated.I32, I16 = generated.I16, U8 = generated.U8, U32 = generated.U32, F32 = generated.F32,
            D = generated.D, Raw = generated.Raw, C = generated.C, Any = generated.Any, L = generated.L,
            A = generated.A, Nested = generated.Nested, M = generated.M,
        };

        Assert.Equal(Gob.Encode(reflected), Gob.Encode(generated));
    }

    [Fact]
    public void EveryConversion_GivesWhatTheReflectionPathGives()
    {
        var bytes = Gob.Encode(SampleConversions());
        var reflected = DecodeAs<ReflConversions>(bytes, "Conversions");
        Conversions generated;
        using (GobReflection.OffForTest()) generated = DecodeAs<Conversions>(bytes, "Conversions");

        Assert.Equal(
            (reflected.I32, reflected.I16, reflected.U8, reflected.U32, reflected.F32, reflected.D, reflected.C, reflected.Any),
            (generated.I32, generated.I16, generated.U8, generated.U32, generated.F32, generated.D, generated.C, generated.Any));
        Assert.Equal(reflected.Raw, generated.Raw);
        Assert.Equal(reflected.L, generated.L);
        Assert.IsType<List<long>>(generated.L);
        Assert.Equal(reflected.A, generated.A);
        Assert.Equal(reflected.Nested, generated.Nested);
        Assert.Equal(reflected.M, generated.M);
    }

    public static TheoryData<string, GobFieldType, object> Mismatches => new()
    {
        { "I16", GobFieldType.Int, 70_000L },
        { "U8", GobFieldType.Int, -1L },
        { "I32", GobFieldType.String, "five" },
        { "L", GobFieldType.SliceOf(GobFieldType.String), new List<string> { "x" } },
        { "Nested", GobFieldType.SliceOf(GobFieldType.SliceOf(GobFieldType.String)), new List<List<string>> { new() { "y" } } },
        { "M", GobFieldType.MapOf(GobFieldType.Int, GobFieldType.SliceOf(GobFieldType.Int)), new Dictionary<long, List<long>> { [1] = [1] } },
        { "M", GobFieldType.MapOf(GobFieldType.String, GobFieldType.SliceOf(GobFieldType.String)), new Dictionary<string, List<string>> { ["k"] = ["z"] } },
    };

    [Theory]
    [MemberData(nameof(Mismatches))]
    public void AValueThatCannotBecomeItsProperty_FailsWithTheReflectionPathsMessage(string field, GobFieldType type, object value)
    {
        var bytes = Gob.Encode(new Dictionary<string, object?> { [field] = value }, new GobSchema("Conversions", (field, type)));

        var reflected = Assert.Throws<GobDecodeException>(() => DecodeAs<ReflConversions>(bytes, "Conversions"));
        using var _ = GobReflection.OffForTest();
        var generated = Assert.Throws<GobDecodeException>(() => DecodeAs<Conversions>(bytes, "Conversions"));

        Assert.Equal(reflected.Message.Replace("ReflConversions", "Conversions"), generated.Message);
        Assert.Contains($"Conversions.{field}", generated.Message);
    }

    [Fact]
    public void MissingAndNilFields_KeepWhatTheConstructorSet()
    {
        // Only A is on the wire: B, Head and Any keep their initializers' values, in
        // init-only properties too.
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["A"] = 4L },
            new GobSchema("Defaults", ("A", GobFieldType.Int), ("Head", GobFieldType.StructOf(GobSchema.For<GoNode>()))));

        var reflected = DecodeAs<ReflDefaults>(bytes, "Defaults");
        Defaults generated;
        using (GobReflection.OffForTest()) generated = DecodeAs<Defaults>(bytes, "Defaults");

        Assert.Equal((4L, "unset", 9L, "kept"), (generated.A, generated.B, generated.Head!.Val, generated.Any));
        Assert.Equal((reflected.A, reflected.B, reflected.Head!.Val, reflected.Any),
            (generated.A, generated.B, generated.Head.Val, generated.Any));
    }

    [Fact]
    public void RequiredMembers_AreSet_OrDefaultWhenMissing()
    {
        Assert.Equal(("n", 2L), RoundTripRequired(new Required { Name = "n", N = 2 }));

        var bytes = Gob.Encode(new Dictionary<string, object?> { ["N"] = 3L }, new GobSchema("Required", ("N", GobFieldType.Int)));
        using var _ = GobReflection.OffForTest();
        var back = DecodeAs<Required>(bytes, "Required");
        Assert.Null(back.Name);
        Assert.Equal(3, back.N);

        static (string, long) RoundTripRequired(Required value)
        {
            var back = RoundTrip(value, "Required");
            return (back.Name, back.N);
        }
    }

    [Fact]
    public void ATypeThatCannotBeConstructed_EncodesButCannotBeDecodedInto()
    {
        byte[] bytes;
        using (GobReflection.OffForTest()) bytes = Gob.Encode(new Sealed(5));
        Assert.Equal(5L, Gob.Decode<GobObject>(bytes)["A"]);

        var reflected = Assert.Throws<GobDecodeException>(() => DecodeAs<ReflSealed>(bytes, "Sealed"));
        using var _ = GobReflection.OffForTest();
        var generated = Assert.Throws<GobDecodeException>(() => DecodeAs<Sealed>(bytes, "Sealed"));

        Assert.Contains("can be encoded, not decoded into", generated.Message);
        Assert.Equal(reflected.Message.Replace("ReflSealed", "Sealed"), generated.Message);
    }

    [Fact]
    public void PositionalRecord_OnTheReflectionPath_TooAndMissingParametersGetDefaults()
    {
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["Name"] = "x", ["Age"] = 3L },
            new GobSchema("MixedStruct", ("Name", GobFieldType.String), ("Age", GobFieldType.Int)));

        var reflected = DecodeAs<ReflMixed>(bytes, "MixedStruct");
        GoMixed generated;
        using (GobReflection.OffForTest()) generated = DecodeAs<GoMixed>(bytes, "MixedStruct");

        Assert.Equal(new ReflMixed("x", 3, 0, false), reflected);
        Assert.Equal(new GoMixed("x", 3, 0, false), generated);
    }

    [Fact]
    public void UnnamedMarshaledValues_DecodeByTheirDestinationType()
    {
        var start = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero);
        using var _ = GobReflection.OffForTest();

        var stamps = DecodeAs<GoStamps>(Fixture("unnamed_marshalers"), "Stamps", DefaultCodecs.All);

        Assert.Equal(start, stamps.Ptr);
        Assert.Equal(start, stamps.ByName["start"]);
        Assert.Equal("start", stamps.ByTime[start]);
        Assert.Equal([start, start.AddHours(1)], stamps.Pair);
        Assert.Equal(start.AddHours(1), stamps.At);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), stamps.ID);

        var ex = Assert.Throws<GobDecodeException>(() => DecodeAs<GoStamps>(Fixture("unnamed_marshalers"), "Stamps"));
        Assert.Contains("GoStamps.Ptr", ex.Message);
        Assert.Contains("no codecs were given", ex.Message);
    }

    [Fact]
    public void AWrappedInterfaceValue_ConvertsByWhatItHolds()
    {
        var schema = new GobSchema("Conversions", ("I32", GobFieldType.Interface), ("Any", GobFieldType.Interface));
        var bytes = Gob.Encode(new Dictionary<string, object?>
        {
            ["I32"] = new GobInterface("int", GobFieldType.Int, 12L),
            ["Any"] = new GobInterface("string", GobFieldType.String, "s"),
        }, schema);

        var dec = new GobDecoder(new MemoryStream(bytes)) { WrapInterfaces = true };
        dec.Register<Conversions>("Conversions");
        using var _ = GobReflection.OffForTest();
        var back = dec.Decode<Conversions>();

        Assert.Equal(12, back.I32);
        Assert.Equal(new GobInterface("string", GobFieldType.String, "s"), back.Any);
    }
}
