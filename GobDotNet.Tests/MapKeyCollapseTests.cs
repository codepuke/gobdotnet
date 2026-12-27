using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Go map keys that are distinct in Go can decode to keys that are equal in .NET: Go's
/// <c>int(1)</c> and <c>int64(1)</c> in a <c>map[any]V</c> (both <c>1L</c>), NaN keys
/// (which Go keeps apart), two times at one instant in two zones (one
/// <see cref="DateTimeOffset"/>), or two invalid strings decoded with
/// <see cref="GobStringErrors.Replace"/>. A map that ends up with fewer entries than the
/// stream sent is a <see cref="GobDecodeException"/> saying how many collapsed and what
/// keeps them apart, never a silent last-wins.
/// </summary>
public partial class MapKeyCollapseTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    [Fact]
    public void InterfaceKeysOfTwoGoTypes_Collapse_UnlessWrapped()
    {
        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode(Fixture("interface_any_keys")));
        Assert.Contains("1 of its keys", error.Message);
        Assert.Contains("WrapInterfaces", error.Message);

        var wrapped = Assert.IsType<Dictionary<object, object?>>(Gob.Decode(Fixture("interface_any_keys"), wrapInterfaces: true));
        Assert.Equal(5, wrapped.Count);
    }

    [Fact]
    public void NaNKeys_Collapse()
    {
        // Two NaN keys: distinct boxes, so the writing dictionary keeps both.
        var map = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [double.NaN] = 1L, [double.NaN] = 2L };
        var bytes = Gob.Encode(map, GobFieldType.MapOf(GobFieldType.Float, GobFieldType.Int));

        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes));
        Assert.Contains("map of 2 entries", error.Message);
        Assert.Contains("NaN", error.Message);
    }

    [Fact]
    public void ReplacedStrings_Collapse()
    {
        // Go's map[string]int with two keys that are not UTF-8, both U+FFFD replaced.
        byte[] bytes = Fixture("map_invalid_utf8");
        Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes)); // strict: not UTF-8
        var error = Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes, stringErrors: GobStringErrors.Replace));
        Assert.Contains("StringErrors", error.Message);
    }

    [Fact]
    public void TimeKeysAtOneInstant_Collapse_IntoADateTimeOffsetDictionary()
    {
        // Go sends map keys unnamed, so they decode as GobEncoded, which stay apart; the
        // codec chosen by the property's type makes them one DateTimeOffset.
        var plain = Gob.Decode<GobObject>(Fixture("time_keys"), DefaultCodecs.All);
        Assert.Equal(2, Assert.IsType<Dictionary<object, object?>>(plain["M"]).Count);

        foreach (var register in new Action<GobDecoder>[] { d => d.Register<TimeKeysGenerated>("TimeKeys"), d => d.Register<TimeKeysReflected>("TimeKeys") })
        {
            var dec = new GobDecoder(new MemoryStream(Fixture("time_keys")), DefaultCodecs.All);
            register(dec);
            var error = Assert.Throws<GobDecodeException>(() => dec.Decode());
            Assert.Contains("1 of its keys", error.Message);
            Assert.Contains("codecs", error.Message);
        }
    }

    [Fact]
    public void ARepeatedKey_IsAnError_Too()
    {
        // Go writes a key once; a stream that repeats one is not Go's.
        var map = new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [string.Concat("a", "")] = 1L, [new string('a', 1)] = 2L };
        var bytes = Gob.Encode(map, GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int));
        Assert.Throws<GobDecodeException>(() => Gob.Decode(bytes));
    }

    [Fact]
    public void DistinctKeys_Decode()
    {
        var map = new Dictionary<object, object?> { [1L] = 1L, [2L] = 2L };
        Assert.Equal(2, Assert.IsType<Dictionary<object, object?>>(
            Gob.Decode(Gob.Encode(map, GobFieldType.MapOf(GobFieldType.Int, GobFieldType.Int)))).Count);
    }

    [GobStruct("TimeKeys")]
    public partial class TimeKeysGenerated { public Dictionary<DateTimeOffset, string> M { get; set; } = []; }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("TimeKeys")]
    public class TimeKeysReflected { public Dictionary<DateTimeOffset, string> M { get; set; } = []; }
#pragma warning restore GOB001
}
