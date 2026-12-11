using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// The nested-interface shapes of generate_testdata.go and go_verify, built as
/// GobObjects for the encoder: an interface holding a struct holding an interface
/// whose concrete type the stream has not defined yet.
/// </summary>
internal static class NestedInterfaceShapes
{
    private static readonly GobSchema LeafSchema = new("Leaf", ("X", GobFieldType.Int));
    private static readonly GobSchema InnerSchema = new("Inner", ("J", GobFieldType.Interface));
    private static readonly GobSchema MidSchema = new("Mid", ("K", GobFieldType.Interface));
    private static readonly GobSchema OuterSchema = new("Outer",
        ("I", GobFieldType.Interface), ("Tail", GobFieldType.String));
    private static readonly GobSchema BagSchema = new("Bag",
        ("Items", GobFieldType.SliceOf(GobFieldType.Interface)),
        ("Index", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Interface)));
    private static readonly GobSchema WrapperSchema = new("Wrapper",
        ("In", GobFieldType.StructOf(OuterSchema)), ("After", GobFieldType.String));

    public static GobObject Leaf(long x) => new("main.Leaf", LeafSchema, [new("X", x)]);
    public static GobObject Inner(object? j) => new("main.Inner", InnerSchema, [new("J", j)]);
    public static GobObject Mid(object? k) => new("main.Mid", MidSchema, [new("K", k)]);
    public static GobObject Outer(object? i, string tail) =>
        new("main.Outer", OuterSchema, [new("I", i), new("Tail", tail)]);

    /// <summary>A Bag whose slice and map of interfaces hold Leafs and an Inner.</summary>
    public static GobObject Bag(long n) => new("main.Bag", BagSchema,
    [
        new("Items", new List<object?> { Leaf(n), Inner(Leaf(n + 1)) }),
        new("Index", new Dictionary<object, object?> { ["k"] = Leaf(n + 3) }),
    ]);

    /// <summary>A plain struct whose struct field holds an interface, with a field after it.</summary>
    public static GobObject Wrapper(GobObject outer, string after) =>
        new("main.Wrapper", WrapperSchema, [new("In", outer), new("After", after)]);

    public static byte[] EncodeAll(params object[] values)
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        foreach (var v in values)
            enc.Encode(v);
        return ms.ToArray();
    }
}
