using FsCheck;
using FsCheck.Xunit;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Layer 4: Property-based round-trip tests via FsCheck.
/// Invariant: decode(encode(x)) == x for arbitrary inputs.
/// </summary>
public class PropertyTests
{
    private static readonly GobSchema _pointSchema =
        new("PropPoint", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));

    private static readonly GobSchema _mixedSchema =
        new("PropMixed",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Int),
            ("Active", GobFieldType.Bool));

    // ── Scalar round-trips ────────────────────────────────────────────────────

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Long(long value) =>
        Gob.Decode<long>(Gob.Encode(value)) == value;

    [Property(MaxTest = 1000)]
    public bool RoundTrip_ULong(ulong value) =>
        Gob.Decode<ulong>(Gob.Encode(value)) == value;

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Bool(bool value) =>
        Gob.Decode<bool>(Gob.Encode(value)) == value;

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Double(double value)
    {
        var decoded = Gob.Decode<double>(Gob.Encode(value));
        return double.IsNaN(value) ? double.IsNaN(decoded) : decoded == value;
    }

    [Property(MaxTest = 1000)]
    public bool RoundTrip_String(string? value)
    {
        value ??= "";
        return Gob.Decode<string>(Gob.Encode(value)) == value;
    }

    // ── Struct round-trips ────────────────────────────────────────────────────

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Struct_IntPair(long x, long y)
    {
        var dict = new Dictionary<string, object?> { ["X"] = x, ["Y"] = y };
        var decoded = Gob.Decode<GobObject>(Gob.Encode(dict, _pointSchema));
        return (long)decoded["X"]! == x && (long)decoded["Y"]! == y;
    }

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Struct_ZeroOmission(long x)
    {
        // Zero Y is omitted on the wire; decoder must reconstruct it as 0.
        var dict = new Dictionary<string, object?> { ["X"] = x, ["Y"] = 0L };
        var decoded = Gob.Decode<GobObject>(Gob.Encode(dict, _pointSchema));
        return (long)decoded["X"]! == x && (long)decoded["Y"]! == 0L;
    }

    [Property(MaxTest = 1000)]
    public bool RoundTrip_Struct_Mixed(string? name, long value, bool active)
    {
        name ??= "";
        var dict = new Dictionary<string, object?>
        {
            ["Name"] = name,
            ["Value"] = value,
            ["Active"] = active,
        };
        var decoded = Gob.Decode<GobObject>(Gob.Encode(dict, _mixedSchema));
        return (string?)decoded["Name"] == name
            && (long)decoded["Value"]! == value
            && (bool)decoded["Active"]! == active;
    }

    // ── Collection round-trips ────────────────────────────────────────────────

    [Property(MaxTest = 1000)]
    public bool RoundTrip_SliceOfLong(long[] values)
    {
        var list = new List<long>(values ?? []);
        var decoded = (List<object?>)Gob.Decode(Gob.Encode(list))!;
        return decoded.Select(v => (long)v!).SequenceEqual(list);
    }

    [Property(MaxTest = 1000)]
    public bool RoundTrip_SliceOfString(NonNull<string>[] values)
    {
        var list = (values ?? []).Select(v => v.Item).ToList();
        var decoded = (List<object?>)Gob.Decode(Gob.Encode(list))!;
        return decoded.Cast<string>().SequenceEqual(list);
    }

    [Property(MaxTest = 1000)]
    public bool RoundTrip_MapStringLong(long[] values)
    {
        // Build unique-keyed map from generated values.
        var input = new Dictionary<string, long>(values?.Length ?? 0);
        for (int i = 0; i < (values?.Length ?? 0); i++)
            input[$"k{i}"] = values![i];

        var decoded = (Dictionary<object, object?>)Gob.Decode(Gob.Encode(input))!;
        return input.All(kv => decoded.TryGetValue(kv.Key, out var v) && (long)v! == kv.Value);
    }
}
