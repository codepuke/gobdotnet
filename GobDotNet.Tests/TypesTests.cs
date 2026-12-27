using System.Collections;
using System.Numerics;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Tests for GobObject, GobSchema, GobEncoded, attributes, and GobSchema.For&lt;T&gt;.
/// </summary>
public class TypesTests
{
    // ── GobObject ─────────────────────────────────────────────────────────────

    [Fact]
    public void GobObject_IndexerReturnsFieldValue()
    {
        var schema = new GobSchema("P", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var obj = new GobObject("P", schema, [
            new KeyValuePair<string, object?>("X", 1L),
            new KeyValuePair<string, object?>("Y", 2L)
        ]);
        Assert.Equal(1L, obj["X"]);
        Assert.Equal(2L, obj["Y"]);
    }

    [Fact]
    public void GobObject_TryGetValue_MissingKey_ReturnsFalse()
    {
        var schema = new GobSchema("P", ("X", GobFieldType.Int));
        var obj = new GobObject("P", schema, [new KeyValuePair<string, object?>("X", 0L)]);
        Assert.False(obj.TryGetValue("Z", out _));
    }

    [Fact]
    public void GobObject_ImmutableAfterConstruction()
    {
        var schema = new GobSchema("P", ("X", GobFieldType.Int));
        var fields = new List<KeyValuePair<string, object?>> { new("X", 42L) };
        var obj = new GobObject("P", schema, fields);
        fields.Add(new("Y", 99L));   // mutate source list — obj should not change
        Assert.Equal(1, obj.Count);
    }

    [Fact]
    public void GobObject_Enumerate_InDeclarationOrder()
    {
        var schema = new GobSchema("P", ("A", GobFieldType.Int), ("B", GobFieldType.Int), ("C", GobFieldType.Int));
        var obj = new GobObject("P", schema, [
            new KeyValuePair<string, object?>("A", 1L),
            new KeyValuePair<string, object?>("B", 2L),
            new KeyValuePair<string, object?>("C", 3L)
        ]);
        var keys = obj.Keys.ToList();
        Assert.Equal(["A", "B", "C"], keys);
    }

    // ── GobSchema ─────────────────────────────────────────────────────────────

    [Fact]
    public void GobSchema_IReadOnlyListConstructor_Works()
    {
        IReadOnlyList<(string, GobFieldType)> fields = [("A", GobFieldType.Int), ("B", GobFieldType.String)];
        var schema = new GobSchema("S", fields);
        Assert.Equal("S", schema.Name);
        Assert.Equal(2, schema.Fields.Count);
        Assert.Equal("A", schema.Fields[0].Name);
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type);
    }

    [Fact]
    public void GobSchema_FieldsPreserveOrder()
    {
        var schema = new GobSchema("S",
            ("Z", GobFieldType.Int),
            ("A", GobFieldType.String));
        Assert.Equal("Z", schema.Fields[0].Name);
        Assert.Equal("A", schema.Fields[1].Name);
    }

    [Fact]
    public void GobSchema_For_DerivedFromGobStructAttribute()
    {
        var schema = GobSchema.For<SchemaPoint>();
        Assert.Equal("Point", schema.Name);
        Assert.Equal(2, schema.Fields.Count);
        Assert.Equal("X", schema.Fields[0].Name);
        Assert.Equal("Y", schema.Fields[1].Name);
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type);
    }

    [Fact]
    public void GobSchema_For_ThrowsIfNoAttribute()
    {
        Assert.Throws<GobEncodeException>(() => GobSchema.For<NoAttributeClass>());
    }

    [Fact]
    public void GobSchema_For_IgnoresGobFieldIgnore()
    {
        var schema = GobSchema.For<ClassWithIgnoredField>();
        Assert.Equal(1, schema.Fields.Count);
        Assert.Equal("Name", schema.Fields[0].Name);
    }

    [Fact]
    public void GobSchema_For_RespectsGobFieldName()
    {
        var schema = GobSchema.For<ClassWithRenamedField>();
        Assert.Equal("go_name", schema.Fields[0].Name);
    }

    [Fact]
    public void GobSchema_For_RespectsGobFieldOrder()
    {
        var schema = GobSchema.For<ClassWithExplicitOrder>();
        Assert.Equal("First", schema.Fields[0].Name);
        Assert.Equal("Second", schema.Fields[1].Name);
    }

    [Fact]
    public void GobSchema_For_MixedOrder_Throws()
    {
        var ex = Assert.Throws<GobEncodeException>(() => GobSchema.For<ClassWithMixedOrder>());
        Assert.Contains("Mixed", ex.Message);
    }

    // ── BigInteger guard ──────────────────────────────────────────────────────

    [Fact]
    public void GobSchema_For_BigIntegerField_Throws()
    {
        var ex = Assert.Throws<GobEncodeException>(() => GobSchema.For<ClassWithBigInteger>());
        Assert.Contains("BigInteger", ex.Message);
    }

    [Fact]
    public void GobEncode_BigIntegerField_Throws()
    {
        Assert.Throws<GobEncodeException>(() => Gob.Encode(new ClassWithBigInteger()));
    }

    // ── Exceptions ────────────────────────────────────────────────────────────

    [Fact]
    public void GobException_InnerException_IsPreserved()
    {
        var inner = new Exception("root cause");
        var ex = new GobException("outer", inner);
        Assert.Same(inner, ex.InnerException);
        Assert.Equal("outer", ex.Message);
    }

    [Fact]
    public void GobDecodeException_InnerException_IsPreserved()
    {
        var inner = new IOException("io error");
        var ex = new GobDecodeException("decode failed", inner);
        Assert.Same(inner, ex.InnerException);
    }

    [Fact]
    public void GobEncodeException_InnerException_IsPreserved()
    {
        var inner = new InvalidOperationException("bad state");
        var ex = new GobEncodeException("encode failed", inner);
        Assert.Same(inner, ex.InnerException);
    }

    // ── GobObject additional members ──────────────────────────────────────────

    [Fact]
    public void GobObject_ContainsKey_TrueForExistingFalseForMissing()
    {
        var schema = new GobSchema("P", ("X", GobFieldType.Int));
        var obj = new GobObject("P", schema, [new KeyValuePair<string, object?>("X", 1L)]);
        Assert.True(obj.ContainsKey("X"));
        Assert.False(obj.ContainsKey("Missing"));
    }

    [Fact]
    public void GobObject_Values_ContainsAllFieldValues()
    {
        var schema = new GobSchema("P", ("A", GobFieldType.Int), ("B", GobFieldType.String));
        var obj = new GobObject("P", schema, [
            new KeyValuePair<string, object?>("A", 42L),
            new KeyValuePair<string, object?>("B", "hello")
        ]);
        Assert.Equal(new object?[] { 42L, "hello" }, obj.Values.ToArray());
    }

    [Fact]
    public void GobObject_NonGenericEnumerator_IteratesFields()
    {
        var schema = new GobSchema("P", ("X", GobFieldType.Int));
        var obj = new GobObject("P", schema, [new KeyValuePair<string, object?>("X", 7L)]);
        var enumerator = ((IEnumerable)obj).GetEnumerator();
        Assert.True(enumerator.MoveNext());
        var kv = Assert.IsType<KeyValuePair<string, object?>>(enumerator.Current);
        Assert.Equal("X", kv.Key);
        Assert.Equal(7L, kv.Value);
        Assert.False(enumerator.MoveNext());
    }

    // ── GobEncoded ────────────────────────────────────────────────────────────

    [Fact]
    public void GobEncoded_StoresTypeNameDataAndKind()
    {
        var enc = new GobEncoded("Time", new byte[] { 1, 2, 3 }, "gob");
        Assert.Equal("Time", enc.TypeName);
        Assert.Equal(new byte[] { 1, 2, 3 }, enc.Data);
        Assert.Equal("gob", enc.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Gob")]
    [InlineData("json")]
    public void GobEncoded_RejectsAnUnknownKind(string kind)
    {
        var ex = Assert.Throws<ArgumentException>(() => new GobEncoded("Time", [1], kind));
        Assert.Equal("kind", ex.ParamName);
    }

    // ── GobFieldTypeHelper — numeric type mapping variants ────────────────────

    [Fact]
    public void GobSchema_For_IntVariants_MapToGobInt()
    {
        var schema = GobSchema.For<ClassWithIntVariants>();
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type); // int
        Assert.Same(GobFieldType.Int, schema.Fields[1].Type); // short
        Assert.Same(GobFieldType.Int, schema.Fields[2].Type); // sbyte
    }

    [Fact]
    public void GobSchema_For_UIntVariants_MapToGobUInt()
    {
        var schema = GobSchema.For<ClassWithUIntVariants>();
        Assert.Same(GobFieldType.UInt, schema.Fields[0].Type); // uint
        Assert.Same(GobFieldType.UInt, schema.Fields[1].Type); // ushort
        Assert.Same(GobFieldType.UInt, schema.Fields[2].Type); // byte
    }

    [Fact]
    public void GobSchema_For_Float32_MapsToGobFloat()
    {
        var schema = GobSchema.For<ClassWithFloat32>();
        Assert.Same(GobFieldType.Float, schema.Fields[0].Type);
    }

    [Fact]
    public void GobSchema_For_IListOfLong_MapsToSlice()
    {
        // IList<long> → SliceOf(Int): verify the field encodes/decodes correctly.
        var schema = GobSchema.For<ClassWithIList>();
        var encoded = Gob.Encode(new ClassWithIList { Items = [10L, 20L] });
        var decoded = Gob.Decode<GobObject>(encoded);
        var items = Assert.IsType<List<object?>>(decoded["Items"]);
        Assert.Equal(new object?[] { 10L, 20L }, items);
    }

    [Fact]
    public void GobSchema_For_NestedGobStructProperty_MapsToStruct()
    {
        var schema = GobSchema.For<ClassWithNestedStruct>();
        // Field type should encode/decode correctly as nested struct.
        var encoded = Gob.Encode(new ClassWithNestedStruct { Inner = new InnerGobStruct { Value = 99L } });
        var decoded = Gob.Decode<GobObject>(encoded);
        var inner = Assert.IsType<GobObject>(decoded["Inner"]);
        Assert.Equal(99L, inner["Value"]);
    }

    [Fact]
    public void GobSchema_For_UnsupportedPropertyType_Throws()
    {
        Assert.Throws<GobEncodeException>(() => GobSchema.For<ClassWithUnsupportedType>());
    }

    // ── GobFieldType — semantic factory methods ───────────────────────────────

    [Fact]
    public void GobFieldType_SemanticInt_EncodesThroughCustomConverter()
    {
        // SemanticInt wraps int as long (scale by 1000).
        var ft = GobFieldType.SemanticInt<int>(l => (int)(l / 1000), i => (long)i * 1000, 0);
        var schema = new GobSchema("S", ("V", ft));
        var encoded = Gob.Encode(new Dictionary<string, object?> { ["V"] = 5 }, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        // Wire carries long (5000); semantic decode is on encoder-side only.
        Assert.Equal(5000L, decoded["V"]);
    }

    [Fact]
    public void GobFieldType_SemanticUInt_EncodesThroughCustomConverter()
    {
        var ft = GobFieldType.SemanticUInt<int>(u => (int)u, i => (ulong)i, 0);
        var schema = new GobSchema("S", ("V", ft));
        var encoded = Gob.Encode(new Dictionary<string, object?> { ["V"] = 42 }, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal(42UL, decoded["V"]);
    }

    [Fact]
    public void GobFieldType_SemanticString_EncodesThroughCustomConverter()
    {
        var ft = GobFieldType.SemanticString<int>(s => int.Parse(s), i => i.ToString(), 0);
        var schema = new GobSchema("S", ("V", ft));
        var encoded = Gob.Encode(new Dictionary<string, object?> { ["V"] = 123 }, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal("123", decoded["V"]);
    }

    [Fact]
    public void GobFieldType_SemanticFloat_EncodesThroughCustomConverter()
    {
        var ft = GobFieldType.SemanticFloat<float>(d => (float)d, f => f, 0f);
        var schema = new GobSchema("S", ("V", ft));
        var encoded = Gob.Encode(new Dictionary<string, object?> { ["V"] = 1.5f }, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal(1.5, (double)decoded["V"]!, 5);
    }

    // ── GobFieldType helpers ──────────────────────────────────────────────────

    [Fact]
    public void GobFieldType_SliceOf_IsDistinctFromElem()
    {
        var sl = GobFieldType.SliceOf(GobFieldType.Int);
        Assert.NotSame(GobFieldType.Int, sl);
    }

    [Fact]
    public void GobFieldType_MapOf_WrapsKeyAndValue()
    {
        var m = GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int);
        Assert.NotNull(m);
    }

    [Fact]
    public void GobFieldType_Duration_EncodesAsNanoseconds()
    {
        // Duration is int64 nanoseconds on the wire; the decoder sees it as long.
        // Encoding: TimeSpan.Ticks * 100 → nanoseconds.
        var ts = TimeSpan.FromSeconds(5);
        var encoded = Gob.Encode(new Dictionary<string, object?> { ["T"] = ts },
            new GobSchema("D", ("T", GobFieldType.Duration)));
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal(5_000_000_000L, decoded["T"]);
    }

    // ── Fixture types ─────────────────────────────────────────────────────────

    [GobStruct("Point")]
    public class SchemaPoint { public long X { get; set; } public long Y { get; set; } }

    public class NoAttributeClass { public long X { get; set; } }

    [GobStruct("S")]
    public class ClassWithIgnoredField
    {
        public string Name { get; set; } = "";
        [GobField(Ignore = true)] public long Secret { get; set; }
    }

    [GobStruct("S")]
    public class ClassWithRenamedField
    {
        [GobField(Name = "go_name")] public string GoName { get; set; } = "";
    }

    [GobStruct("S")]
    public class ClassWithExplicitOrder
    {
        [GobField(Order = 2)] public string Second { get; set; } = "";
        [GobField(Order = 1)] public string First { get; set; } = "";
    }

    [GobStruct("S")]
    public class ClassWithBigInteger
    {
        public BigInteger Big { get; set; }
    }

    [GobStruct("S")]
    public class ClassWithMixedOrder
    {
        [GobField(Order = 1)] public long First { get; set; }
        public long Second { get; set; } // no Order — mixed
    }

    [GobStruct("S")]
    public class ClassWithIntVariants
    {
        public int A { get; set; }
        public short B { get; set; }
        public sbyte C { get; set; }
    }

    [GobStruct("S")]
    public class ClassWithUIntVariants
    {
        public uint A { get; set; }
        public ushort B { get; set; }
        public byte C { get; set; }
    }

    [GobStruct("S")]
    public class ClassWithFloat32 { public float V { get; set; } }

    [GobStruct("S")]
    public class ClassWithIList { public IList<long> Items { get; set; } = []; }

    [GobStruct("Inner")]
    public class InnerGobStruct { public long Value { get; set; } }

    [GobStruct("Outer")]
    public class ClassWithNestedStruct { public InnerGobStruct Inner { get; set; } = new(); }

    [GobStruct("S")]
    public class ClassWithUnsupportedType { public Uri Url { get; set; } = new("http://x"); }
}

/// <summary>
/// <see cref="GobFieldType.Duration"/>: a <see cref="TimeSpan"/> as Go's
/// <c>time.Duration</c>, int64 nanoseconds. A TimeSpan goes out as its exact count, and
/// one past Go's range (about ±292 years) is an encode error, not a wrapped number;
/// nanoseconds decode truncated toward zero to 100 ns ticks, as Go's
/// <c>Duration.Truncate</c> does.
/// </summary>
public partial class DurationRangeTests
{
    private static readonly GobSchema Dur = new("Dur", ("D", GobFieldType.Duration));

    private static byte[] Encode(TimeSpan ts) => Gob.Encode(new Dictionary<string, object?> { ["D"] = ts }, Dur);

    public static TheoryData<TimeSpan> OutOfRange => new()
    {
        TimeSpan.MaxValue,
        TimeSpan.MinValue,
        TimeSpan.FromDays(109_575), // 300 years
        TimeSpan.FromTicks(long.MaxValue / 100 + 1),
        TimeSpan.FromTicks(long.MinValue / 100 - 1),
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void PastGosRange_IsAnEncodeError(TimeSpan ts)
    {
        var error = Assert.Throws<GobEncodeException>(() => Encode(ts));
        Assert.Contains(ts.ToString(), error.Message);
        Assert.Contains("292 years", error.Message);
        Assert.Contains("Dur.D", error.Message);
    }

    [Fact]
    public void AtGosRange_RoundTrips()
    {
        foreach (long ticks in new[] { long.MaxValue / 100, long.MinValue / 100 })
        {
            var back = Gob.Decode<GobObject>(Encode(TimeSpan.FromTicks(ticks)));
            Assert.Equal(ticks * 100, back["D"]);
        }
    }

    [Fact]
    public void Nanoseconds_DecodeTruncatedTowardZero()
    {
        var schema = new GobSchema("Dur", ("D", GobFieldType.Int));
        foreach (var (ns, ticks) in new[] { (-1500L, -15L), (-150L, -1L), (-99L, 0L), (199L, 1L) })
        {
            var dec = new GobDecoder(new MemoryStream(Gob.Encode(new Dictionary<string, object?> { ["D"] = ns }, schema)));
            dec.Register<DurationClass>("Dur");
            Assert.Equal(ticks, dec.Decode<DurationClass>().D.Ticks);
        }
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_TheLargestDuration()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");
        var schema = new GobSchema("EventDuration", ("Name", GobFieldType.String), ("Timeout", GobFieldType.Duration));
        var result = GoVerifyTests.RunGoVerify("struct_duration", Gob.Encode(new Dictionary<string, object?>
            { ["Name"] = "max", ["Timeout"] = TimeSpan.FromTicks(long.MaxValue / 100) }, schema));
        Assert.Equal(long.MaxValue / 100 * 100, result.GetProperty("Timeout").GetInt64());
    }

    [GobStruct("Dur")]
    public partial class DurationClass { public TimeSpan D { get; set; } }
}
