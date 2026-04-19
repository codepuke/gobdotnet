namespace GobDotNet;

/// <summary>Well-known codecs for Go's standard marshaler types.</summary>
public static class DefaultCodecs
{
    public static readonly TimeCodec Time = TimeCodec.Instance;
    public static readonly GuidCodec Guid = GuidCodec.Instance;

    /// <summary>
    /// All default codecs keyed by Go unqualified type name.
    /// Keys: <c>"Time"</c> (<see cref="TimeCodec"/>), <c>"UUID"</c> (<see cref="GuidCodec"/>).
    /// Pass to <see cref="GobDecoder"/> or <see cref="GobEncoder"/> constructors to enable
    /// automatic decode/encode of Go <c>time.Time</c> and UUID values.
    /// </summary>
    public static IReadOnlyDictionary<string, IGobCodec> All { get; } =
        new Dictionary<string, IGobCodec>(2)
        {
            ["Time"] = Time,
            ["UUID"] = Guid,
        };
}
