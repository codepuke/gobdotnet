using System.Numerics;

namespace GobDotNet;

/// <summary>
/// How decoded maps hash their keys. A stream chooses its keys, and .NET's default hash
/// of a <c>long</c> is its two halves XORed, so every key whose halves are equal hashes
/// to 0: 40,000 such keys made one decode take seconds, quadratic in the input. These
/// comparers keep each key type's own equality, so lookups behave as before, but mix the
/// whole value with <see cref="HashCode"/>'s per-process seed. Strings keep their own
/// hash, which .NET already randomizes; keys compared by reference (a struct key's
/// <see cref="GobObject"/>, an array key's <c>object?[]</c>) keep theirs, which a stream
/// cannot choose.
/// </summary>
internal sealed class MapKeyComparer : IEqualityComparer<object>
{
    public static readonly MapKeyComparer Instance = new();

    public new bool Equals(object? x, object? y) => object.Equals(x, y);

    public int GetHashCode(object key) => Hash(key);

    /// <summary>A key's hash, consistent with its <see cref="object.Equals(object?)"/>.</summary>
    internal static int Hash(object? key) => key switch
    {
        null => 0,
        long v => Mix(v),
        ulong v => Mix((long)v),
        double d => Hash(d),
        string s => s.GetHashCode(),
        bool b => b ? 1 : 0,
        Complex c => HashCode.Combine(Hash(c.Real), Hash(c.Imaginary)),
        GobInterface iface => HashCode.Combine(StringComparer.Ordinal.GetHashCode(iface.GoName), Hash(iface.Value)),
        DateTimeOffset t => Mix(t.UtcTicks),
        Guid g => Hash(g),
        _ => key.GetHashCode(),
    };

    internal static int Mix(long v) => HashCode.Combine((int)v, (int)(v >> 32));

    // double.Equals holds +0 and -0 equal, and every NaN equal to every other.
    internal static int Hash(double d) =>
        d == 0 ? 0 : double.IsNaN(d) ? int.MinValue : Mix(BitConverter.DoubleToInt64Bits(d));

    internal static int Hash(Guid g)
    {
        Span<byte> bytes = stackalloc byte[16];
        g.TryWriteBytes(bytes);
        var hash = new HashCode();
        hash.AddBytes(bytes);
        return hash.ToHashCode();
    }
}

/// <summary>
/// The same seeded hashing for the typed dictionaries the decoder fills for a registered
/// class's properties: a comparer for the key types whose default hash a stream can
/// collide, or null for the default.
/// </summary>
internal static class MapKeyComparers
{
    public static IEqualityComparer<TKey>? For<TKey>() =>
        typeof(TKey) == typeof(long) ? (IEqualityComparer<TKey>)(object)Int64Keys.Instance
        : typeof(TKey) == typeof(ulong) ? (IEqualityComparer<TKey>)(object)UInt64Keys.Instance
        : typeof(TKey) == typeof(double) ? (IEqualityComparer<TKey>)(object)DoubleKeys.Instance
        : typeof(TKey) == typeof(DateTimeOffset) ? (IEqualityComparer<TKey>)(object)TimeKeys.Instance
        : typeof(TKey) == typeof(Guid) ? (IEqualityComparer<TKey>)(object)GuidKeys.Instance
        : typeof(TKey) == typeof(object) ? (IEqualityComparer<TKey>)(object)MapKeyComparer.Instance
        : null;

    /// <summary>The comparer for <paramref name="keyType"/>, as <see cref="For{TKey}"/> gives, for the reflection path.</summary>
    public static object? For(Type keyType) =>
        keyType == typeof(long) ? Int64Keys.Instance
        : keyType == typeof(ulong) ? UInt64Keys.Instance
        : keyType == typeof(double) ? DoubleKeys.Instance
        : keyType == typeof(DateTimeOffset) ? TimeKeys.Instance
        : keyType == typeof(Guid) ? GuidKeys.Instance
        : keyType == typeof(object) ? MapKeyComparer.Instance
        : null;

    private sealed class Int64Keys : IEqualityComparer<long>
    {
        public static readonly Int64Keys Instance = new();
        public bool Equals(long x, long y) => x == y;
        public int GetHashCode(long v) => MapKeyComparer.Mix(v);
    }

    private sealed class UInt64Keys : IEqualityComparer<ulong>
    {
        public static readonly UInt64Keys Instance = new();
        public bool Equals(ulong x, ulong y) => x == y;
        public int GetHashCode(ulong v) => MapKeyComparer.Mix((long)v);
    }

    private sealed class DoubleKeys : IEqualityComparer<double>
    {
        public static readonly DoubleKeys Instance = new();
        public bool Equals(double x, double y) => x.Equals(y);
        public int GetHashCode(double v) => MapKeyComparer.Hash(v);
    }

    private sealed class TimeKeys : IEqualityComparer<DateTimeOffset>
    {
        public static readonly TimeKeys Instance = new();
        public bool Equals(DateTimeOffset x, DateTimeOffset y) => x.Equals(y);
        public int GetHashCode(DateTimeOffset v) => MapKeyComparer.Mix(v.UtcTicks);
    }

    private sealed class GuidKeys : IEqualityComparer<Guid>
    {
        public static readonly GuidKeys Instance = new();
        public bool Equals(Guid x, Guid y) => x.Equals(y);
        public int GetHashCode(Guid v) => MapKeyComparer.Hash(v);
    }
}
