using System.Runtime.ExceptionServices;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// The encoder enforces its decoder's depth limit, <see cref="GobDecoder.MaxDepth"/>,
/// counting levels as the decoder does: each interface value, and each struct, slice,
/// array or map inside a value, is a level, and so is each struct or collection type
/// whose definition is being built. So a value the encoder writes at depth N decodes,
/// and one past the limit fails on both sides. A stack that runs out first, in a value
/// or in a type, is a <see cref="GobEncodeException"/>, never a crash.
/// </summary>
public class EncodeDepthTests
{
    private static readonly GobFieldType S = GobFieldType.SliceOf(() => S);

    /// <summary><paramref name="depth"/> lists, each holding the next; the innermost is empty.</summary>
    private static List<object?> NestedLists(int depth)
    {
        var list = new List<object?>();
        for (int i = 1; i < depth; i++) list = [list];
        return list;
    }

    /// <summary>A chain of <paramref name="length"/> struct types, T0 { F T1 } to the last, { F int }.</summary>
    private static GobSchema TypeChain(int length)
    {
        GobFieldType next = GobFieldType.Int;
        GobSchema schema = null!;
        for (int i = length - 1; i >= 0; i--)
        {
            schema = new GobSchema($"T{i}", ("F", next));
            next = GobFieldType.StructOf(schema);
        }
        return schema;
    }

    private static T OnBigStack<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }, maxStackSize: 64 * 1024 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    private static Exception? Caught(Action work, int stack)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try { work(); }
            catch (Exception ex) { caught = ex; }
        }, stack);
        thread.Start();
        thread.Join();
        return caught;
    }

    [Fact]
    public void NestedValues_AtTheLimit_EncodeAndDecode()
    {
        var back = OnBigStack(() => Gob.Decode(Gob.Encode(NestedLists(GobDecoder.MaxDepth), S)));

        int depth = 0;
        for (object? v = back; v is List<object?> list; v = list.Count == 1 ? list[0] : null) depth++;
        Assert.Equal(GobDecoder.MaxDepth, depth);
    }

    [Fact]
    public void NestedValues_PastTheLimit_FailOnBothSides()
    {
        var error = Assert.Throws<GobEncodeException>(() =>
            OnBigStack(() => Gob.Encode(NestedLists(GobDecoder.MaxDepth + 1), S)));
        Assert.Contains($"maximum depth a GobDecoder accepts ({GobDecoder.MaxDepth} levels", error.Message);

        // The same stream, written by hand one level deeper than the encoder's at the limit.
        byte[] atLimit = OnBigStack(() => Gob.Encode(NestedLists(GobDecoder.MaxDepth), S));
        byte[] pastLimit = OneLevelDeeper(atLimit);
        Assert.Throws<GobDecodeException>(() => OnBigStack(() => Gob.Decode(pastLimit)));
    }

    /// <summary>The nested-list stream with one more list around the outermost one.</summary>
    private static byte[] OneLevelDeeper(byte[] stream)
    {
        // Definition message, then the value message: length, type ID, singleton 0, counts.
        var reader = new GobReader(new MemoryStream(stream));
        Assert.True(reader.TryReadUInt(out ulong defLength));
        byte[] def = reader.ReadMessageBody((int)defLength);
        Assert.True(reader.TryReadUInt(out ulong valueLength));
        byte[] value = reader.ReadMessageBody((int)valueLength);
        // The type ID (65) and the singleton marker take a byte each.
        byte[] deeper = [.. value[..2], 1, .. value[2..]];
        var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteUInt((ulong)def.Length);
        w.WriteRaw(def);
        w.WriteUInt((ulong)deeper.Length);
        w.WriteRaw(deeper);
        return ms.ToArray();
    }

    [Fact]
    public void LinkedList_AtTheLimit_EncodesAndDecodes()
    {
        // A top-level struct is not a level; each Next below it is.
        var fields = new List<(string, GobFieldType)>();
        var node = new GobSchema("Node", fields);
        fields.Add(("Val", GobFieldType.Int));
        fields.Add(("Next", GobFieldType.StructOf(node)));
        GobObject Chain(int nodes)
        {
            GobObject? list = null;
            for (int i = 0; i < nodes; i++) list = new GobObject("Node", node, [new("Val", 1L), new("Next", list)]);
            return list!;
        }

        OnBigStack(() => Gob.Decode(Gob.Encode<object>(Chain(GobDecoder.MaxDepth + 1))));
        Assert.Throws<GobEncodeException>(() => OnBigStack(() => Gob.Encode<object>(Chain(GobDecoder.MaxDepth + 2))));
    }

    [Fact]
    public void InterfaceValues_AtTheLimit_EncodeAndDecode()
    {
        // Each interface is a level, and a struct inside one is not.
        var box = new GobSchema("Box", ("V", GobFieldType.Interface));
        object? Boxes(int interfaces)
        {
            object? v = 1L;
            v = new GobInterface("int", GobFieldType.Int, v);
            for (int i = 1; i < interfaces; i++)
                v = new GobInterface("main.Box", GobFieldType.StructOf(box), new GobObject("Box", box, [new("V", v)]));
            return v;
        }

        OnBigStack(() => Gob.Decode(Gob.Encode<object>(Boxes(GobDecoder.MaxDepth))));
        Assert.Throws<GobEncodeException>(() => OnBigStack(() => Gob.Encode<object>(Boxes(GobDecoder.MaxDepth + 1))));
    }

    [Fact]
    public void TypeChain_AtTheLimit_EncodesAndDecodes()
    {
        var chain = TypeChain(GobDecoder.MaxDepth);
        var back = OnBigStack(() => Gob.Decode<GobObject>(Gob.Encode<object>(new GobObject("T0", chain, []))));
        Assert.Equal("T0", back.GobType);
    }

    [Fact]
    public void TypeChain_PastTheLimit_FailsOnBothSides()
    {
        var chain = TypeChain(GobDecoder.MaxDepth + 1);
        Assert.Throws<GobEncodeException>(() => OnBigStack(() => Gob.Encode<object>(new GobObject("T0", chain, []))));

        // Written by hand: the definitions T0 to T10000, then an empty T0.
        var ms = new MemoryStream();
        var stream = new GobWriter(ms);
        void Message(Action<GobWriter> body)
        {
            var buffer = new MemoryStream();
            body(new GobWriter(buffer));
            stream.WriteUInt((ulong)buffer.Length);
            stream.WriteRaw(buffer.ToArray());
        }
        int count = GobDecoder.MaxDepth + 1;
        for (int i = 0; i < count; i++)
        {
            int id = 65 + i;
            int field = i + 1 < count ? id + 1 : BootstrapTypeIds.Int;
            Message(w =>
            {
                w.WriteInt(-id);
                WireTypeEncoder.WriteWireType(w, new WireType(StructT: new StructWireType(
                    new CommonType($"T{i}", id), [new FieldWireType("F", field)])));
            });
        }
        Message(w => { w.WriteInt(65); w.WriteUInt(0); });
        byte[] bytes = ms.ToArray();
        Assert.Throws<GobDecodeException>(() => OnBigStack(() => Gob.Decode(bytes)));
    }

    [Fact]
    public void DeepTypeChain_OnASmallStack_IsRejectedNotFatal()
    {
        // Well under the depth limit, but more than a 1 MiB stack takes: before, the
        // type definition walk had no stack check and the process died.
        var chain = TypeChain(5_000);
        var error = Assert.IsType<GobEncodeException>(
            Caught(() => Gob.Encode<object>(new GobObject("T0", chain, [])), 1024 * 1024));
        Assert.Contains("stack ran out", error.Message);
        Assert.Contains("maxStackSize", error.Message);
    }

    [Fact]
    public void DecodedDeepTypeChain_ReencodedOnASmallStack_IsRejectedNotFatal()
    {
        // The hunter's proxy: decode a 1,500-type chain on a 1 MiB thread, then encode
        // it again on the same thread.
        byte[] bytes = OnBigStack(() => Gob.Encode<object>(new GobObject("T0", TypeChain(1_500), [])));
        var caught = Caught(() =>
        {
            var value = Gob.Decode(bytes);
            Gob.Encode(value);
        }, 1024 * 1024);
        if (caught is not null) Assert.IsAssignableFrom<GobException>(caught);
    }
}
