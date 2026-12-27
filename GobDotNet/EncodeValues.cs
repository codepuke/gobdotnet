using System.Collections;
using System.Globalization;
using System.Numerics;

namespace GobDotNet;

/// <summary>
/// What each Go wire kind takes from C#: the types its decoder produces for that kind,
/// plus the ones that convert exactly, and the <see cref="GobEncodeException"/> for
/// anything else. Never a silent conversion, and never an
/// <see cref="OverflowException"/>, <see cref="InvalidCastException"/> or
/// <see cref="FormatException"/>. A null is the kind's zero value; a struct field that
/// is null is omitted before it gets here.
/// </summary>
internal static class EncodeValues
{
    private const string Integers = "an integer type or an enum whose value fits";

    public static long ToInt64(object? value)
    {
        if (value is long l) return l;
        if (value is null) return 0;
        if (!TryInteger(value, out Int128 n))
            throw Mismatch("int", Integers, value);
        return n >= long.MinValue && n <= long.MaxValue ? (long)n : throw OutOfRange("int", "int64", value);
    }

    public static ulong ToUInt64(object? value)
    {
        if (value is ulong u) return u;
        if (value is null) return 0;
        if (!TryInteger(value, out Int128 n))
            throw Mismatch("uint", Integers, value);
        return n >= 0 && n <= ulong.MaxValue ? (ulong)n : throw OutOfRange("uint", "uint64", value);
    }

    public static bool ToBool(object? value) => value switch
    {
        bool b => b,
        null => false,
        _ => throw Mismatch("bool", "a bool", value),
    };

    public static double ToDouble(object? value) => value switch
    {
        double d => d,
        float f => f,
        null => 0.0,
        UInt128 u => (double)u,
        _ => TryInteger(value, out Int128 n) ? (double)n : throw Mismatch("float", "a double, a float or an integer", value),
    };

    public static Complex ToComplex(object? value) => value switch
    {
        Complex c => c,
        null => Complex.Zero,
        double or float or UInt128 => new Complex(ToDouble(value), 0),
        _ => TryInteger(value, out Int128 n)
            ? new Complex((double)n, 0)
            : throw Mismatch("complex", "a Complex, a double, a float or an integer", value),
    };

    public static string ToText(object? value) => value switch
    {
        string s => s,
        null => "",
        _ => throw Mismatch("string", "a string", value),
    };

    /// <summary>A <c>byte[]</c> as it is; any other <c>IList&lt;byte&gt;</c>, such as a <c>List&lt;byte&gt;</c>, copied.</summary>
    public static byte[] ToBytes(object? value)
    {
        switch (value)
        {
            case byte[] bytes: return bytes;
            case null: return [];
            case IList<byte> list:
                var copy = new byte[list.Count];
                list.CopyTo(copy, 0);
                return copy;
            default:
                throw Mismatch("[]byte", "a byte[] or another IList<byte>, such as a List<byte>", value);
        }
    }

    /// <summary>
    /// The elements of a slice or array value: any <see cref="IEnumerable"/> but a
    /// string (a Go string is not a slice) or a dictionary (a map is not one either).
    /// A list is used as it is, any other sequence enumerated once.
    /// </summary>
    public static IList Elements(object value, string kind) => value switch
    {
        string or IDictionary => throw Mismatch(kind, "a collection: any IEnumerable but a string or a dictionary", value),
        IList list => list,
        IEnumerable sequence => sequence.Cast<object?>().ToList(),
        _ => throw Mismatch(kind, "a collection: any IEnumerable but a string or a dictionary", value),
    };

    public static bool IsZero(int bootstrapId, object value) => bootstrapId switch
    {
        BootstrapTypeIds.Bool => value is false,
        BootstrapTypeIds.Int or BootstrapTypeIds.UInt => TryInteger(value, out Int128 n) && n == 0,
        BootstrapTypeIds.Float => value switch
        {
            double d => d == 0,
            float f => f == 0,
            _ => TryInteger(value, out Int128 n) && n == 0,
        },
        BootstrapTypeIds.Complex => value switch
        {
            Complex c => c == Complex.Zero,
            double d => d == 0,
            float f => f == 0,
            _ => TryInteger(value, out Int128 n) && n == 0,
        },
        BootstrapTypeIds.String => value is string { Length: 0 },
        BootstrapTypeIds.Bytes => value is ICollection<byte> { Count: 0 },
        _ => false,
    };

    /// <summary>Any integer type, or an enum, by its value. Not bool, char or decimal.</summary>
    private static bool TryInteger(object value, out Int128 result)
    {
        switch (value)
        {
            case long v: result = v; return true;
            case int v: result = v; return true;
            case short v: result = v; return true;
            case sbyte v: result = v; return true;
            case ulong v: result = v; return true;
            case uint v: result = v; return true;
            case ushort v: result = v; return true;
            case byte v: result = v; return true;
            case nint v: result = v; return true;
            case nuint v: result = v; return true;
            case Int128 v: result = v; return true;
            // Past Int128's range is past every Go integer's too.
            case UInt128 v: result = v <= (UInt128)Int128.MaxValue ? (Int128)v : Int128.MaxValue; return true;
            case Enum e:
                result = Type.GetTypeCode(e.GetType()) == TypeCode.UInt64
                    ? Convert.ToUInt64(e, CultureInfo.InvariantCulture)
                    : Convert.ToInt64(e, CultureInfo.InvariantCulture);
                return true;
        }
        result = 0;
        return false;
    }

    /// <summary>The error for a value a semantic type cannot convert: it takes its own type alone.</summary>
    public static GobEncodeException SemanticMismatch(string kind, Type semantic, object value) =>
        Mismatch($"{kind} (a semantic type of {Poco.Describe(semantic)})", $"a {Poco.Describe(semantic)}", value);

    /// <summary>The error for a value whose C# type the Go kind does not take.</summary>
    public static GobEncodeException Mismatch(string kind, string takes, object? value) =>
        new($"A Go {kind} takes {takes}, not {Describe(value)}.");

    private static GobEncodeException OutOfRange(string kind, string range, object value) =>
        new($"A Go {kind} cannot hold {Describe(value)} {Convert.ToString(value, CultureInfo.InvariantCulture)}: " +
            $"it is out of the {range} range.");

    /// <summary>A value's C# type, as messages name it: <c>Double</c>, <c>List&lt;Int64&gt;</c>, or <c>null</c>.</summary>
    public static string Describe(object? value) => value is null ? "null" : Poco.Describe(value.GetType());
}
