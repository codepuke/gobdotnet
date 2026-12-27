using System.Text.Json;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// <see cref="GobDecoder.WrapInterfaces"/>: every non-nil interface value decodes to a
/// <see cref="GobInterface"/> with the name Go sent, the concrete type's descriptor and
/// the value, so a decoded number, slice, map, named non-struct type or marshaler
/// re-encodes into an interface as it came, and a top-level interface value goes back
/// as one. Off by default, when only a struct keeps its Go name.
/// </summary>
public class WrapInterfacesTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    internal static List<object?> DecodeAll(byte[] data, bool wrap, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        var dec = new GobDecoder(new MemoryStream(data), codecs) { WrapInterfaces = wrap };
        var values = new List<object?>();
        while (dec.TryDecode(out var v)) values.Add(v);
        return values;
    }

    private static List<object?> Boxed(bool wrap, IReadOnlyDictionary<string, IGobCodec>? codecs = null) =>
        DecodeAll(Fixture("interface_wrapped"), wrap, codecs).Select(b => Assert.IsType<GobObject>(b)["Value"]).ToList();

    internal static List<string> GoNames(string fixture) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".json")))
            .RootElement.GetProperty("go_names").EnumerateArray().Select(n => n.GetString()!).ToList();

    // ── Decoding ──────────────────────────────────────────────────────────────

    [Fact]
    public void Off_InterfaceValuesArePlain()
    {
        var values = Boxed(wrap: false);
        Assert.Equal(42L, values[0]);
        Assert.Equal(new List<object?> { 1L, 2L }, values[1]);
        Assert.Equal(21.5, values[3]);
        Assert.Equal("main.Point", Assert.IsType<GobObject>(values[5]).GoName);
        Assert.Null(values[7]);
    }

    [Fact]
    public void On_EveryInterfaceValueKeepsItsGoName()
    {
        var values = Boxed(wrap: true);
        var names = GoNames("interface_wrapped");

        for (int i = 0; i < 7; i++)
            Assert.Equal(names[i], Assert.IsType<GobInterface>(values[i]).GoName);
        Assert.Null(values[7]); // a nil interface stays null
    }

    [Fact]
    public void On_TheTypeIsTheWireTypesDescriptor()
    {
        var values = Boxed(wrap: true).Take(7).Cast<GobInterface>().ToList();

        Assert.Same(GobFieldType.Int, values[0].Type);
        Assert.Equal(42L, values[0].Value);
        Assert.Same(GobFieldType.Int, Assert.IsType<SliceType>(values[1].Type).Elem);
        var map = Assert.IsType<MapType>(values[2].Type);
        Assert.Same(GobFieldType.String, map.Key);
        Assert.Same(GobFieldType.Int, map.Value);
        // A named non-struct type travels as its underlying type.
        Assert.Same(GobFieldType.Float, values[3].Type);
        Assert.Equal(21.5, values[3].Value);
        var time = Assert.IsType<MarshalerFieldType>(values[4].Type);
        Assert.Equal("gob", time.MarshalerKind);
        Assert.IsType<GobEncoded>(values[4].Value);
    }

    [Fact]
    public void On_AStructIsWrappedToo_AndKeepsItsGoName()
    {
        var point = Boxed(wrap: true)[5] as GobInterface;
        var obj = Assert.IsType<GobObject>(point!.Value);
        Assert.Equal("main.Point", obj.GoName);
        // The descriptor is the struct's own schema, shared with the GobObject.
        Assert.Same(obj.Schema, Assert.IsType<StructType>(point.Type).Schema);
    }

    [Fact]
    public void On_NestedInterfacesAreWrappedAtEveryLevel()
    {
        var box = Assert.IsType<GobInterface>(Boxed(wrap: true)[6]);
        Assert.Equal("main.Box", box.GoName);
        var inner = Assert.IsType<GobInterface>(Assert.IsType<GobObject>(box.Value)["Value"]);
        Assert.Equal(new GobInterface("string", GobFieldType.String, "inner"), inner);
    }

    [Fact]
    public void On_DescriptorsAreBuiltOncePerType()
    {
        var outers = DecodeAll(Fixture("interface_nested"), wrap: true).Cast<GobObject>().ToList();
        var first = Assert.IsType<GobInterface>(outers[0]["I"]);
        var second = Assert.IsType<GobInterface>(outers[1]["I"]);
        Assert.Same(first.Type, second.Type);
    }

    [Fact]
    public void On_WithCodecs_AMarshalerHoldsTheCodecsValue()
    {
        var time = Assert.IsType<GobInterface>(Boxed(wrap: true, DefaultCodecs.All)[4]);
        Assert.Equal("time.Time", time.GoName);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), time.Value);
    }

    [Fact]
    public void InterfaceKeys_DistinctInGo_StayDistinct()
    {
        var wrapped = Assert.IsType<Dictionary<object, object?>>(
            Gob.Decode(Fixture("interface_any_keys"), wrapInterfaces: true));

        Assert.Equal(5, wrapped.Count);
        Assert.Equal(1L, wrapped[new GobInterface("int", GobFieldType.Int, 1L)]);
        Assert.Equal(2L, wrapped[new GobInterface("int64", GobFieldType.Int, 1L)]);
        Assert.Equal(3L, wrapped[new GobInterface("bool", GobFieldType.Bool, true)]);
        Assert.Equal(4L, wrapped[new GobInterface("float64", GobFieldType.Float, 1.0)]);
        Assert.Equal(5L, wrapped[new GobInterface("string", GobFieldType.String, "a")]);

        // Without the option int(1) and int64(1) are both 1L: one entry for two, an error.
        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode(Fixture("interface_any_keys")));
        Assert.Contains(nameof(GobDecoder.WrapInterfaces), error.Message);
    }

    [Fact]
    public void NilInterfaceKey_StaysGobNil()
    {
        var map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(Fixture("map_nil_key"), wrapInterfaces: true));
        Assert.Equal(1L, map[GobNil.Value]);
        Assert.Equal(2L, map[new GobInterface("string", GobFieldType.String, "a")]);
    }

    [Fact]
    public void TopLevelInterfaceValue_IsAGobInterface()
    {
        var point = Assert.IsType<GobInterface>(Gob.Decode(Fixture("interface_toplevel_point"), wrapInterfaces: true));
        Assert.Equal("main.Point", point.GoName);
        Assert.Equal(3L, Assert.IsType<GobObject>(point.Value)["X"]);

        // Without the option, the struct itself.
        Assert.Equal("main.Point", Gob.Decode<GobObject>(Fixture("interface_toplevel_point")).GoName);
    }

    [Fact]
    public void TopLevelInterfaceValue_DecodeOfItsValuesType_Throws()
    {
        var bytes = Gob.Encode(new GobInterface("int", GobFieldType.Int, 42L));
        Assert.Equal(42L, Gob.Decode<long>(bytes));
        Assert.Throws<InvalidCastException>(() => Gob.Decode<long>(bytes, wrapInterfaces: true));
        Assert.Equal(new GobInterface("int", GobFieldType.Int, 42L), Gob.Decode<GobInterface>(bytes, wrapInterfaces: true));
    }

    [Fact]
    public void ConcreteTypeThatIsAnInterface_IsADecodeError()
    {
        // A top-level interface value named "x" whose concrete type ID is 8, the
        // interface type, holding a nil interface. Go never sends this, and refuses it,
        // with or without the option.
        byte[] bytes = [0x08, 0x10, 0x00, 0x01, (byte)'x', 0x10, 0x02, 0x00, 0x00];
        Assert.Contains("\"x\"", Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes)).Message);
        var ex = Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes, wrapInterfaces: true));
        Assert.Contains("\"x\"", ex.Message);
    }

    [Fact]
    public void Option_OnTheDecoderAndInGobDecode()
    {
        Assert.False(new GobDecoder(new MemoryStream()).WrapInterfaces);
        Assert.True(new GobDecoder(new MemoryStream()) { WrapInterfaces = true }.WrapInterfaces);
        Assert.IsType<GobInterface>(Gob.Decode(Gob.Encode(new GobInterface("int", GobFieldType.Int, 1L)), wrapInterfaces: true));
    }

    // ── Registered classes ───────────────────────────────────────────────────

    public sealed class FloatBox
    {
        public double Value { get; set; }
    }

    public sealed class AnyBox
    {
        public object? Value { get; set; }
    }

    [Fact]
    public void RegisteredClass_GetsTheWrappedValue_OrTheWrapper()
    {
        var celsius = DecodeAll(Fixture("interface_wrapped"), wrap: true)[3];
        var bytes = Gob.Encode<object>(celsius!);

        var dec = new GobDecoder(new MemoryStream(bytes)) { WrapInterfaces = true };
        dec.Register<FloatBox>("Box");
        Assert.Equal(21.5, dec.Decode<FloatBox>().Value);

        dec = new GobDecoder(new MemoryStream(bytes)) { WrapInterfaces = true };
        dec.Register<AnyBox>("Box");
        Assert.Equal(new GobInterface("main.Celsius", GobFieldType.Float, 21.5), dec.Decode<AnyBox>().Value);
    }

    // ── Re-encoding ──────────────────────────────────────────────────────────

    [Fact]
    public void WrappedValues_ReencodeToTheSameValues()
    {
        var values = DecodeAll(Fixture("interface_wrapped"), wrap: true);
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        foreach (var v in values) enc.Encode<object>(v!);

        var again = DecodeAll(stream.ToArray(), wrap: true);

        Assert.Equal(values.Count, again.Count);
        for (int i = 0; i < values.Count; i++)
        {
            var before = ((GobObject)values[i]!)["Value"] as GobInterface;
            var after = ((GobObject)again[i]!)["Value"] as GobInterface;
            Assert.Equal(before?.GoName, after?.GoName);
        }
        Assert.Equal(42L, ((GobInterface)((GobObject)again[0]!)["Value"]!).Value);
    }

    // ── GobInterface ─────────────────────────────────────────────────────────

    [Fact]
    public void Constructor_RejectsTheInterfaceType()
    {
        var ex = Assert.Throws<ArgumentException>(() => new GobInterface("x", GobFieldType.Interface, null));
        Assert.Equal("type", ex.ParamName);
    }

    [Fact]
    public void Equality_IsByGoNameAndValue_NotType()
    {
        var a = new GobInterface("int", GobFieldType.Int, 1L);
        Assert.Equal(a, new GobInterface("int", GobFieldType.UInt, 1L));
        Assert.Equal(a.GetHashCode(), new GobInterface("int", GobFieldType.UInt, 1L).GetHashCode());
        Assert.NotEqual(a, new GobInterface("int64", GobFieldType.Int, 1L));
        Assert.NotEqual(a, new GobInterface("int", GobFieldType.Int, 2L));
        Assert.False(a.Equals(null));
        Assert.False(a.Equals(1L));
        Assert.Equal(new GobInterface("x", GobFieldType.String, null), new GobInterface("x", GobFieldType.String, null));
    }
}

/// <summary>
/// An interface value whose concrete type is the interface type itself (ID 8) has no
/// value of its own: Go always refuses it ("type mismatch in decoder: want struct type
/// main.X; got non-struct"), and so does gobdotnet, with or without WrapInterfaces.
/// </summary>
public class InterfaceOfInterfaceTests
{
    // A top-level interface value named "main.X" whose concrete type ID is 8.
    private static readonly byte[] X1 = Convert.FromHexString("0D100006" + "6D61696E2E58" + "10020000");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConcreteTypeId8_IsADecodeError(bool wrap)
    {
        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode(X1, wrapInterfaces: wrap));
        Assert.Contains("names the interface type as its concrete type", error.Message);
    }
}
