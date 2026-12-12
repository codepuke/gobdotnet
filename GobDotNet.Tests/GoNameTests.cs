using System.Text;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// The name a struct travels under in an interface: Go's decoder finds the concrete
/// type by the name it was registered under (<c>main.Point</c> for
/// <c>gob.Register(Point{})</c>), not the struct's bare name. A decoded struct keeps
/// that name as <see cref="GobObject.GoName"/>, and the encoder chooses the carried
/// name, then the one given to <see cref="GobEncoder.Register"/> for the schema's
/// name, then the bare name.
/// </summary>
public class GoNameTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static readonly GobSchema PointSchema = GobInterfaceTests.PointSchema;
    private static readonly GobSchema ContainerSchema = GobInterfaceTests.ContainerSchema;

    // ── Decoding ──────────────────────────────────────────────────────────────

    [Fact]
    public void StructFromAnInterface_KeepsTheRegisteredName()
    {
        var points = Assert.IsType<List<object?>>(Gob.Decode(Fixture("interface_point_slice")));

        var first = Assert.IsType<GobObject>(points[0]);
        Assert.Equal("Point", first.GobType);
        Assert.Equal("main.Point", first.GoName);
    }

    [Fact]
    public void PointerRegistration_KeepsTheNameVerbatim()
    {
        var points = Assert.IsType<List<object?>>(Gob.Decode(Fixture("interface_pointer_name")));
        Assert.Equal("*main.Point", Assert.IsType<GobObject>(Assert.Single(points)).GoName);
    }

    [Fact]
    public void StructOutsideAnInterface_HasNoGoName()
    {
        var nested = Assert.IsType<GobObject>(Gob.Decode(Fixture("struct_nested")));
        Assert.Null(nested.GoName);
        Assert.Null(Assert.IsType<GobObject>(nested["Origin"]).GoName);
    }

    [Fact]
    public void InterfaceName_NotValidUtf8_FollowsStringErrors()
    {
        byte[] data = Gob.Encode(new Dictionary<string, object?>
        {
            ["Value"] = new GobObject("Point", PointSchema, [new("X", 1L)]) { GoName = "main.Poiné" },
        }, ContainerSchema);
        int at = IndexOf(data, Encoding.UTF8.GetBytes("é"));
        data[at] = 0xFF; // never valid in UTF-8

        var ex = Assert.Throws<GobDecodeException>(() => Gob.Decode(data));
        Assert.Contains("StringErrors", ex.Message);

        var box = Assert.IsType<GobObject>(Gob.Decode(data, stringErrors: GobStringErrors.Replace));
        Assert.StartsWith("main.Poin�", Assert.IsType<GobObject>(box["Value"]).GoName);
    }

    // ── Encoding ──────────────────────────────────────────────────────────────

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Point")]
    public class PointPoco
    {
        public long X { get; set; }
        public long Y { get; set; }
    }
#pragma warning restore GOB001

    /// <summary>The name an interface field's struct went out under.</summary>
    private static string SentName(object value, Action<GobEncoder>? setup = null)
    {
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        setup?.Invoke(enc);
        enc.Encode(new Dictionary<string, object?> { ["Value"] = value }, ContainerSchema);
        stream.Position = 0;
        var box = new GobDecoder(stream).Decode<GobObject>();
        return Assert.IsType<GobObject>(box["Value"]).GoName!;
    }

    [Fact]
    public void Encoder_UsesTheCarriedGoName()
    {
        var point = new GobObject("Point", PointSchema, [new("X", 1L)]) { GoName = "*main.Point" };
        Assert.Equal("*main.Point", SentName(point, enc => enc.Register("main.Point", PointSchema)));
    }

    [Fact]
    public void Encoder_WithoutAGoName_UsesTheRegisteredName_ForAGobObject()
    {
        var point = new GobObject("Point", PointSchema, [new("X", 1L)]);
        Assert.Equal("main.Point", SentName(point, enc => enc.Register("main.Point", PointSchema)));
    }

    [Fact]
    public void Encoder_RegisteredName_AppliesToAGobStructClassBySchemaName()
    {
        // Registered with a schema built by hand: the key is the schema's name.
        Assert.Equal("main.Point", SentName(new PointPoco { X = 1 }, enc => enc.Register("main.Point", PointSchema)));
    }

    [Fact]
    public void Encoder_Unregistered_SendsTheBareName()
    {
        Assert.Equal("Point", SentName(new PointPoco { X = 1 }));
        Assert.Equal("Point", SentName(new GobObject("Point", PointSchema, [new("X", 1L)])));
    }

    [Fact]
    public void DecodedValue_ReencodesUnderItsOwnName()
    {
        var points = Assert.IsType<List<object?>>(Gob.Decode(Fixture("interface_point_slice")));
        var again = Assert.IsType<List<object?>>(Gob.Decode(Gob.Encode(points)));
        Assert.All(again, p => Assert.Equal("main.Point", Assert.IsType<GobObject>(p).GoName));
    }

    [Fact]
    public void Register_AnEmptyName_IsRejected()
    {
        var enc = new GobEncoder(new MemoryStream());
        Assert.Throws<ArgumentException>(() => enc.Register("", PointSchema));
    }

    private static int IndexOf(byte[] data, byte[] pattern)
    {
        for (int i = 0; i + pattern.Length <= data.Length; i++)
            if (data.AsSpan(i, pattern.Length).SequenceEqual(pattern)) return i;
        throw new InvalidOperationException("pattern not found");
    }
}
