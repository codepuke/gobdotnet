namespace GobDotNet;

public class GobException : Exception
{
    public GobException(string message) : base(message) { }
    public GobException(string message, Exception inner) : base(message, inner) { }
}

public sealed class GobDecodeException : GobException
{
    public GobDecodeException(string message) : base(message) { }
    public GobDecodeException(string message, Exception inner) : base(message, inner) { }
}

public sealed class GobEncodeException : GobException
{
    // Where in the value the error is, innermost first: struct fields, elements, map
    // keys and values, added by the encoder's exception filters as the exception
    // passes up through each level, so the happy path pays nothing for it.
    private List<EncodePathSegment>? _path;
    private string? _message;

    public GobEncodeException(string message) : base(message) { }
    public GobEncodeException(string message, Exception inner) : base(message, inner) { }

    /// <summary>
    /// The message, led by where in the value the error is, such as
    /// <c>Outer.Items[1].X: </c>, when the encoder knows.
    /// </summary>
    public override string Message => _path is null ? base.Message : _message ??= EncodePathSegment.Render(_path) + ": " + base.Message;

    /// <summary>Adds the next level out to the path; false, so an exception filter can call it and let the exception pass.</summary>
    internal bool AddPath(EncodePathSegment segment)
    {
        (_path ??= []).Add(segment);
        _message = null;
        return false;
    }
}

/// <summary>One level of the path to an encode error.</summary>
internal readonly record struct EncodePathSegment(EncodePathKind Kind, string? Struct, string? Field, int Index, object? Key)
{
    public static EncodePathSegment InField(string structName, string field) => new(EncodePathKind.Field, structName, field, 0, null);
    public static EncodePathSegment AtIndex(int index) => new(EncodePathKind.Element, null, null, index, null);
    public static EncodePathSegment AtKey(object? key) => new(EncodePathKind.MapKey, null, null, 0, key);
    public static EncodePathSegment AtValue(object? key) => new(EncodePathKind.MapValue, null, null, 0, key);

    // A path deeper than this shows its outer and inner ends.
    private const int MaxShown = 32;

    /// <summary>The path, outermost first, as <c>Outer.Items[1].X</c>; given innermost first.</summary>
    public static string Render(List<EncodePathSegment> innermostFirst)
    {
        var sb = new System.Text.StringBuilder();
        int count = innermostFirst.Count;
        for (int n = 0; n < count; n++)
        {
            if (count > MaxShown && n == MaxShown / 2)
            {
                sb.Append(" ... ");
                n = count - MaxShown / 2;
            }
            var s = innermostFirst[count - 1 - n];
            switch (s.Kind)
            {
                case EncodePathKind.Field:
                    if (sb.Length == 0) sb.Append(s.Struct is { Length: > 0 } name ? name : "struct");
                    sb.Append('.').Append(s.Field);
                    break;
                case EncodePathKind.Element:
                    sb.Append('[').Append(s.Index).Append(']');
                    break;
                case EncodePathKind.MapKey:
                    sb.Append(" key ").Append(Describe(s.Key));
                    break;
                case EncodePathKind.MapValue:
                    sb.Append('[').Append(Describe(s.Key)).Append(']');
                    break;
            }
        }
        return sb.ToString();
    }

    private static string Describe(object? key)
    {
        string text = key switch
        {
            null => "null",
            string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
            _ => key.ToString() ?? key.GetType().Name,
        };
        return text.Length <= 40 ? text : text[..37] + "...";
    }
}

internal enum EncodePathKind { Field, Element, MapKey, MapValue }
