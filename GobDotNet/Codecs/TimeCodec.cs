using System.Buffers.Binary;

namespace GobDotNet;

/// <summary>
/// Codec for Go's <c>time.Time</c>, which implements <c>encoding.GobEncoder</c> with the
/// bytes of its <c>MarshalBinary</c>.
///
/// Wire format, version 1 (15 bytes):
/// <list type="bullet">
///   <item>byte[0]:    version = 1</item>
///   <item>byte[1..8]: seconds since January 1, year 1, UTC (int64 big-endian)</item>
///   <item>byte[9..12]: nanoseconds within the second (int32 big-endian)</item>
///   <item>byte[13..14]: timezone offset in minutes (int16 big-endian); -1 = UTC sentinel</item>
/// </list>
/// Version 2 (16 bytes), which Go writes only for an offset that is not a whole number of
/// minutes (local mean time, such as +00:19:32 for Amsterdam before 1937), adds
/// byte[15]: the offset's remaining seconds (int8).
///
/// <para><b>Exactness:</b> decoding accepts exactly what Go's <c>UnmarshalBinary</c>
/// accepts: version 1 at exactly 15 bytes, version 2 at exactly 16. Anything else is a
/// <see cref="GobDecodeException"/>.</para>
///
/// <para><b>Values a <see cref="DateTimeOffset"/> cannot hold:</b> a well-formed time
/// outside years 1 to 9999 (in UTC or in its own offset), with an offset beyond ±14
/// hours or not a whole number of minutes, or with nanoseconds outside 0 to
/// 999,999,999. Decoding through a <see cref="GobDecoder"/> returns such a value as the
/// <see cref="GobEncoded"/> Go sent, which re-encodes unchanged; <see cref="Decode"/>
/// throws, and <see cref="TryDecode"/> returns false.</para>
///
/// <para><b>Precision loss:</b> Sub-100 ns nanoseconds (1–99 ns) are truncated on decode because
/// <see cref="DateTimeOffset"/> has 100 ns tick precision.</para>
///
/// <para><b>Zone name loss:</b> Go's <c>time.Time</c> can carry an IANA zone name; only the numeric
/// offset survives the round-trip.</para>
/// </summary>
public sealed class TimeCodec : IGobCodec<DateTimeOffset>, ICodecObjectDecoder, ICodecObjectEncoder
{
    public static readonly TimeCodec Instance = new();

    private TimeCodec() { }

    private const byte Version1 = 1;
    private const byte Version2 = 2;

    // The last whole second a DateTimeOffset holds, counted from January 1, year 1.
    private const long MaxSeconds = 315_537_897_599; // 9999-12-31T23:59:59

    private const int MaxOffsetSeconds = 14 * 3600;

    /// <summary>Go's time.Time implements encoding.GobEncoder, not BinaryMarshaler.</summary>
    public string MarshalerType => "gob";

    /// <summary>
    /// Decodes a Go <c>time.Time</c>. Throws <see cref="GobDecodeException"/> for bytes
    /// Go's <c>UnmarshalBinary</c> rejects, and for a well-formed time a
    /// <see cref="DateTimeOffset"/> cannot represent; see <see cref="TryDecode"/>.
    /// </summary>
    public DateTimeOffset Decode(ReadOnlySpan<byte> data)
    {
        if (!TryDecode(data, out var value))
            throw new GobDecodeException(
                "TimeCodec: the time is well formed but a DateTimeOffset cannot represent it " +
                "(a year outside 1 to 9999, an offset beyond ±14 hours or not in whole minutes, " +
                "or nanoseconds outside 0 to 999,999,999).");
        return value;
    }

    /// <summary>
    /// Decodes a Go <c>time.Time</c>, returning false for a well-formed time a
    /// <see cref="DateTimeOffset"/> cannot represent. Throws
    /// <see cref="GobDecodeException"/> for bytes Go's <c>UnmarshalBinary</c> rejects:
    /// a version other than 1 or 2, or a length other than 15 or 16 respectively.
    /// </summary>
    public bool TryDecode(ReadOnlySpan<byte> data, out DateTimeOffset value)
    {
        value = default;
        if (data.Length == 0)
            throw new GobDecodeException("TimeCodec: no data.");
        byte version = data[0];
        if (version is not (Version1 or Version2))
            throw new GobDecodeException($"TimeCodec: unsupported version {version}.");
        int wantLength = version == Version1 ? 15 : 16;
        if (data.Length != wantLength)
            throw new GobDecodeException(
                $"TimeCodec: a version {version} time is {wantLength} bytes, not {data.Length}.");

        long seconds = BinaryPrimitives.ReadInt64BigEndian(data[1..9]);
        int nanoseconds = BinaryPrimitives.ReadInt32BigEndian(data[9..13]);
        int offsetSeconds = BinaryPrimitives.ReadInt16BigEndian(data[13..15]) * 60;
        if (version == Version2)
            offsetSeconds += (sbyte)data[15];

        // Go marks UTC with an offset of -1 minute.
        if (offsetSeconds == -60) offsetSeconds = 0;

        if (seconds is < 0 or > MaxSeconds
            || nanoseconds is < 0 or > 999_999_999
            || offsetSeconds % 60 != 0
            || Math.Abs(offsetSeconds) > MaxOffsetSeconds)
            return false;

        long utcTicks = seconds * TimeSpan.TicksPerSecond + nanoseconds / 100;
        long localTicks = utcTicks + offsetSeconds * TimeSpan.TicksPerSecond;
        if (localTicks < 0 || localTicks > DateTime.MaxValue.Ticks)
            return false;

        value = new DateTimeOffset(new DateTime(localTicks, DateTimeKind.Unspecified),
            TimeSpan.FromSeconds(offsetSeconds));
        return true;
    }

    /// <summary>
    /// Encodes a <see cref="DateTimeOffset"/> as Go's <c>time.Time</c> (version 1, 15
    /// bytes). A zero offset is written as UTC. An offset of exactly -1 minute is Go's
    /// UTC marker, which Go's <c>MarshalBinary</c> refuses to write, so it throws
    /// <see cref="GobEncodeException"/>.
    /// </summary>
    public byte[] Encode(DateTimeOffset value)
    {
        long seconds = value.UtcTicks / TimeSpan.TicksPerSecond;
        int nanoseconds = (int)(value.UtcTicks % TimeSpan.TicksPerSecond * 100);

        // DateTimeOffset offsets are whole minutes.
        int offsetMinutes = (int)(value.Offset.Ticks / TimeSpan.TicksPerMinute);
        if (offsetMinutes == -1)
            throw new GobEncodeException(
                "TimeCodec: an offset of -1 minute is Go's marker for UTC, so Go cannot represent it.");
        short wireOffset = offsetMinutes == 0 ? (short)-1 : (short)offsetMinutes;

        var buf = new byte[15];
        buf[0] = Version1;
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(1, 8), seconds);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(9, 4), nanoseconds);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), wireOffset);
        return buf;
    }

    // Null hands a well-formed value DateTimeOffset cannot hold back to the decoder,
    // which returns the GobEncoded Go sent.
    object? ICodecObjectDecoder.DecodeObject(byte[] data) => TryDecode(data, out var value) ? value : null;
    byte[] ICodecObjectEncoder.EncodeObject(object value) => Encode((DateTimeOffset)value);
}
