using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// An encode that throws leaves the encoder and the stream as they were before it:
/// nothing it wrote reaches the stream, and no type it defined counts as sent, so a
/// later value defines the types it needs. Go's own encoder does not recover this way.
/// </summary>
public class EncodeRollbackTests
{
    private static readonly GobSchema Leaf = new("Leaf", ("X", GobFieldType.Int));
    private static readonly GobSchema Box = new("Box", ("Value", GobFieldType.Interface));
    private static readonly GobFieldType AnyList = GobFieldType.SliceOf(GobFieldType.Interface);

    private static GobObject Obj(GobSchema s, params (string, object?)[] fields) =>
        new(s.Name, s, fields.Select(f => new KeyValuePair<string, object?>(f.Item1, f.Item2)));

    private static Dictionary<string, object?> InBox(object? value) => new() { ["Value"] = value };

    /// <summary>
    /// A Box, then a Box whose []any holds a new Leaf and a bare long (which needs a
    /// GobInterface, so the encode fails after Leaf's definition went into the
    /// interface's buffer), then a Box holding a Leaf.
    /// </summary>
    private static byte[] FailedThenLeaf(out long lengthBeforeFailure, out long lengthAfterFailure)
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Register("main.Leaf", Leaf);
        enc.Encode(InBox(new GobInterface("[]interface {}", AnyList, new List<object?> { new GobInterface("int", GobFieldType.Int, 1L) })), Box);
        lengthBeforeFailure = ms.Length;
        Assert.Throws<GobEncodeException>(() => enc.Encode(InBox(
            new GobInterface("[]interface {}", AnyList, new List<object?> { Obj(Leaf, ("X", 1L)), 5L })), Box));
        lengthAfterFailure = ms.Length;
        enc.Encode(InBox(Obj(Leaf, ("X", 3L))), Box);
        return ms.ToArray();
    }

    [Fact]
    public void FailedEncode_InsideAnInterface_DoesNotLeaveTypesMarkedAsSent()
    {
        var bytes = FailedThenLeaf(out long before, out long after);

        Assert.Equal(before, after);
        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.Decode();
        var third = dec.Decode<GobObject>();
        Assert.Equal(3L, Assert.IsType<GobObject>(third["Value"])["X"]);
    }

    [Fact]
    public void FailedEncode_AfterADefinition_WritesNothing_AndTheTypeIsDefinedLater()
    {
        // Outer's field types are defined, as messages of their own, before the value
        // fails: none of them reaches the stream, and the next Outer defines them.
        var outer = new GobSchema("Outer", ("L", GobFieldType.StructOf(Leaf)), ("N", GobFieldType.Int));
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        Assert.Throws<GobEncodeException>(() => enc.Encode(
            new Dictionary<string, object?> { ["L"] = Obj(Leaf, ("X", 1L)), ["N"] = new GobInterface("int", GobFieldType.Int, 1L) }, outer));
        Assert.Equal(0, ms.Length);

        enc.Encode(new Dictionary<string, object?> { ["L"] = Obj(Leaf, ("X", 2L)), ["N"] = 3L }, outer);

        var back = Gob.Decode<GobObject>(ms.ToArray());
        Assert.Equal(2L, Assert.IsType<GobObject>(back["L"])["X"]);
        Assert.Equal(3L, back["N"]);
    }

    [Fact]
    public void FailedEncode_LeavesTheTypeIdsAsTheyWere()
    {
        // The failed value's types took IDs; the stream an encoder writes after the
        // failure is the one it writes with no failure at all.
        static byte[] Write(bool fail)
        {
            var ms = new MemoryStream();
            var enc = new GobEncoder(ms);
            if (fail)
                Assert.Throws<GobEncodeException>(() => enc.Encode(InBox(
                    new GobInterface("[]interface {}", AnyList, new List<object?> { Obj(Leaf, ("X", 1L)), 5L })), Box));
            enc.Encode(InBox(new GobInterface("[]interface {}", AnyList, new List<object?> { Obj(Leaf, ("X", 1L)) })), Box);
            return ms.ToArray();
        }

        Assert.Equal(Write(fail: false), Write(fail: true));
    }

    [SkippableFact]
    [Trait("Category", "GoVerify")]
    public void GoVerify_StreamAfterAFailedEncode()
    {
        Skip.IfNot(GoVerifyTests.GoAvailable(), "go not on PATH");

        var result = GoVerifyTests.RunGoVerify("interface_wrapped", FailedThenLeaf(out _, out _));

        Assert.Equal(2, result.GetArrayLength());
        Assert.Equal("[]interface {}", result[0].GetProperty("type").GetString());
        Assert.Equal("main.Leaf", result[1].GetProperty("type").GetString());
        Assert.Equal(3, result[1].GetProperty("value").GetProperty("X").GetInt64());
    }
}
