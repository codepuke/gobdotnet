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
    public GobEncodeException(string message) : base(message) { }
    public GobEncodeException(string message, Exception inner) : base(message, inner) { }
}
