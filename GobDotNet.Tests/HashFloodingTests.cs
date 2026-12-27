using System.Diagnostics;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// A stream chooses its map keys, and .NET's default hash of a <c>long</c> XORs its
/// halves, so keys with equal halves all hash to 0 and filling a dictionary with them is
/// quadratic. Decoded maps hash with a per-process seed instead, and keep each key type's
/// own equality.
/// </summary>
public partial class HashFloodingTests
{
    private const int Keys = 40_000;

    // Every key's halves are equal: the default hash of each is 0.
    private static byte[] CollidingMap(bool unsigned = false)
    {
        var map = new Dictionary<object, object?>(new Seeded());
        for (long i = 1; i <= Keys; i++)
            map[unsigned ? (object)(ulong)((i << 32) | i) : (i << 32) | i] = 1L;
        var keyType = unsigned ? GobFieldType.UInt : GobFieldType.Int;
        var schema = new GobSchema("Keys", ("M", GobFieldType.MapOf(keyType, GobFieldType.Int)));
        return Gob.Encode(new Dictionary<string, object?> { ["M"] = map }, schema);
    }

    private static TimeSpan Time(Action work)
    {
        var watch = Stopwatch.StartNew();
        work();
        return watch.Elapsed;
    }

    [Fact]
    public void CollidingIntegerKeys_DecodeInLinearTime()
    {
        foreach (bool unsigned in new[] { false, true })
        {
            byte[] bytes = CollidingMap(unsigned);
            Dictionary<object, object?>? map = null;
            var took = Time(() => map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode<GobObject>(bytes)["M"]));
            Assert.Equal(Keys, map!.Count);
            Assert.True(took < TimeSpan.FromSeconds(1), $"{Keys} colliding keys took {took}");
            Assert.Equal(1L, map[unsigned ? (object)((1UL << 32) | 1) : (1L << 32) | 1]);
        }
    }

    [Fact]
    public void CollidingKeys_IntoARegisteredClass_DecodeInLinearTime()
    {
        byte[] bytes = CollidingMap();
        foreach (var register in new Action<GobDecoder>[] { d => d.Register<KeysGenerated>("Keys"), d => d.Register<KeysReflected>("Keys") })
        {
            var dec = new GobDecoder(new MemoryStream(bytes));
            register(dec);
            object? value = null;
            var took = Time(() => value = dec.Decode());
            Assert.True(took < TimeSpan.FromSeconds(1), $"{Keys} colliding keys took {took}");
            var map = value is KeysGenerated g ? g.M : ((KeysReflected)value!).M;
            Assert.Equal(Keys, map.Count);
            Assert.Equal(1L, map[(7L << 32) | 7]);
        }
    }

    [Fact]
    public void Lookups_BehaveAsBefore()
    {
        var schema = new GobSchema("K", ("M", GobFieldType.MapOf(GobFieldType.Float, GobFieldType.Int)));
        var bytes = Gob.Encode(new Dictionary<string, object?>
            { ["M"] = new Dictionary<object, object?> { [0.0] = 1L, [1.5] = 2L } }, schema);
        var map = Assert.IsType<Dictionary<object, object?>>(Gob.Decode<GobObject>(bytes)["M"]);
        Assert.Equal(1L, map[-0.0]);   // +0 and -0 are one key, as double.Equals has it
        Assert.Equal(2L, map[1.5]);
        Assert.False(map.ContainsKey(1.5f));
    }

    // The test's own map would be just as slow to fill with the default hash.
    private sealed class Seeded : IEqualityComparer<object>
    {
        public new bool Equals(object? x, object? y) => object.Equals(x, y);
        public int GetHashCode(object o) => o switch
        {
            long l => HashCode.Combine((int)l, (int)(l >> 32)),
            ulong u => HashCode.Combine((int)u, (int)(u >> 32)),
            _ => o.GetHashCode(),
        };
    }

    [GobStruct("Keys")]
    public partial class KeysGenerated { public Dictionary<long, long> M { get; set; } = []; }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Keys")]
    public class KeysReflected { public Dictionary<long, long> M { get; set; } = []; }
#pragma warning restore GOB001
}
