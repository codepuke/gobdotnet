using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <c>List&lt;byte&gt;</c> and <c>IList&lt;byte&gt;</c> carry Go's <c>[]byte</c>: in Go,
/// <c>[]uint8</c> is <c>[]byte</c> and always travels as the bytes type, so a byte list has
/// one faithful wire type, on both paths and at any position (a property, an element, a
/// map value). It encodes as a copy, and a decoded <c>[]byte</c>, an absent one
/// included, goes into such a property as a new list.
/// </summary>
public partial class ByteListTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    [GobStruct("HasBytes")]
    public partial class BytesGenerated
    {
        public List<byte> B { get; set; } = [];
        public long N { get; set; }
    }

    [GobStruct("HasBytes")]
    public partial class BytesInterfaceGenerated
    {
        public IList<byte>? B { get; set; }
        public long N { get; set; }
    }

    [GobStruct("Nested")]
    public partial class NestedGenerated
    {
        public List<List<byte>> Chunks { get; set; } = [];
        public Dictionary<string, List<byte>> ByName { get; set; } = [];
    }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("HasBytes")]
    public class BytesReflected
    {
        public List<byte> B { get; set; } = [];
        public long N { get; set; }
    }

    [GobStruct("HasBytes")]
    public class BytesInterfaceReflected
    {
        public IList<byte>? B { get; set; }
        public long N { get; set; }
    }

    [GobStruct("Nested")]
    public class NestedReflected
    {
        public List<List<byte>> Chunks { get; set; } = [];
        public Dictionary<string, List<byte>> ByName { get; set; } = [];
    }
#pragma warning restore GOB001

    [Fact]
    public void ByteLists_AreTheBytesType_OnBothPaths()
    {
        foreach (var type in new[] { typeof(BytesGenerated), typeof(BytesReflected), typeof(BytesInterfaceGenerated), typeof(BytesInterfaceReflected) })
            Assert.Same(GobFieldType.Bytes, GobSchema.For(type).Fields[0].Type);
        foreach (var type in new[] { typeof(NestedGenerated), typeof(NestedReflected) })
        {
            var fields = GobSchema.For(type).Fields;
            Assert.Same(GobFieldType.Bytes, Assert.IsType<SliceType>(fields[0].Type).Elem);
            Assert.Same(GobFieldType.Bytes, Assert.IsType<MapType>(fields[1].Type).Value);
        }
    }

    private static List<T> DecodeAll<T>(byte[] data)
    {
        var dec = new GobDecoder(new MemoryStream(data));
        dec.Register<T>("HasBytes");
        var all = new List<T>();
        while (dec.TryDecode(out T value)) all.Add(value);
        return all;
    }

    [Fact]
    public void GoBytes_DecodeIntoByteLists_AbsentOnesIncluded()
    {
        byte[] go = Fixture("bytes_field");

        var generated = DecodeAll<BytesGenerated>(go);
        var reflected = DecodeAll<BytesReflected>(go);
        var viaInterface = DecodeAll<BytesInterfaceGenerated>(go);
        var viaInterfaceReflected = DecodeAll<BytesInterfaceReflected>(go);

        Assert.Equal([1, 2, 3], generated[0].B);
        Assert.Empty(generated[1].B);
        Assert.Equal([1, 2, 3], reflected[0].B);
        Assert.Empty(reflected[1].B);
        Assert.IsType<List<byte>>(viaInterface[0].B);
        Assert.Equal([1, 2, 3], viaInterface[0].B!);
        Assert.Equal([1, 2, 3], viaInterfaceReflected[0].B!);
        Assert.Equal(2L, viaInterfaceReflected[1].N);
    }

    [Fact]
    public void NestedByteLists_RoundTrip_OnBothPaths()
    {
        var generated = new NestedGenerated { Chunks = [[1], [2, 3]], ByName = new() { ["a"] = [4] } };
        var reflected = new NestedReflected { Chunks = [[1], [2, 3]], ByName = new() { ["a"] = [4] } };

        byte[] bytes = Gob.Encode(generated);
        Assert.Equal(bytes, Gob.Encode(reflected));

        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<NestedGenerated>("Nested");
        var back = dec.Decode<NestedGenerated>();
        Assert.Equal([2, 3], back.Chunks[1]);
        Assert.Equal([4], back.ByName["a"]);
        var dec2 = new GobDecoder(new MemoryStream(bytes));
        dec2.Register<NestedReflected>("Nested");
        Assert.Equal([4], dec2.Decode<NestedReflected>().ByName["a"]);
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_ByteLists_ReachGoAsBytes()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(new BytesGenerated { B = [1, 2, 3], N = 1 });
        enc.Encode(new BytesReflected { B = [], N = 2 });

        var result = GoVerifyTests.RunGoVerify("has_bytes", stream.ToArray());

        Assert.Equal("[{\"B\":[1,2,3],\"N\":1},{\"B\":[],\"N\":2}]", result.GetRawText());
    }
}
