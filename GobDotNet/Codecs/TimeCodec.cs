using System.Buffers.Binary;

namespace GobDotNet;

/// <summary>
/// Codec for Go's <c>time.Time</c>, which implements <c>encoding.BinaryMarshaler</c>.
///
/// Wire format (15 bytes):
/// <list type="bullet">
///   <item>byte[0]:    version = 1</item>
///   <item>byte[1..8]: seconds since January 1, year 1, UTC (int64 big-endian)</item>
///   <item>byte[9..12]: nanoseconds within the second (int32 big-endian, range [0, 999999999])</item>
///   <item>byte[13..14]: timezone offset in minutes (int16 big-endian); -1 = UTC sentinel</item>
/// </list>
///
/// <para><b>Offset narrowing:</b> <see cref="DateTimeOffset.Offset"/> has 100 ns tick precision,
/// but the wire format stores whole minutes only. Sub-minute seconds are silently truncated on encode.
/// Real-world time zones are always whole minutes, so this is safe in practice.</para>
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

    /// <summary>Seconds from January 1, year 1 to Unix epoch (January 1, 1970).</summary>
    private const long SecondsFromYear1ToUnixEpoch =
        (1969L * 365 + 1969 / 4 - 1969 / 100 + 1969 / 400) * 86400L; // 62135596800

    /// <summary>Go's time.Time implements encoding.GobEncoder, not BinaryMarshaler.</summary>
    public string MarshalerType => "gob";

    public DateTimeOffset Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 15)
            throw new GobDecodeException($"TimeCodec: expected 15 bytes, got {data.Length}.");
        if (data[0] != 1)
            throw new GobDecodeException($"TimeCodec: unsupported version byte {data[0]}.");

        long secFromYear1 = BinaryPrimitives.ReadInt64BigEndian(data[1..9]);
        int nsec = BinaryPrimitives.ReadInt32BigEndian(data[9..13]);
        short offsetMinutes = BinaryPrimitives.ReadInt16BigEndian(data[13..15]);

        long unixSec = secFromYear1 - SecondsFromYear1ToUnixEpoch;
        DateTime utcDt = DateTimeOffset.FromUnixTimeSeconds(unixSec)
            .AddTicks(nsec / 100) // convert ns to 100ns ticks
            .UtcDateTime;

        TimeSpan offset = offsetMinutes == -1 ? TimeSpan.Zero : TimeSpan.FromMinutes(offsetMinutes);
        // Convert UTC to local wall-clock time by adding the offset, then attach the offset.
        var localDt = DateTime.SpecifyKind(utcDt + offset, DateTimeKind.Unspecified);
        return new DateTimeOffset(localDt, offset);
    }

    public byte[] Encode(DateTimeOffset value)
    {
        long unixSec = value.ToUnixTimeSeconds();
        long secFromYear1 = unixSec + SecondsFromYear1ToUnixEpoch;

        // Nanoseconds within the second — DateTimeOffset has 100ns tick precision.
        int nsec = (int)((value.UtcTicks % TimeSpan.TicksPerSecond) * 100L);
        if (nsec < 0) nsec += 1_000_000_000; // handle negative modulo for pre-epoch times

        // Offset in whole minutes — sub-minute seconds are silently truncated.
        int totalOffsetSeconds = (int)value.Offset.TotalSeconds;
        short offsetMinutes = value.Offset == TimeSpan.Zero
            ? (short)-1  // UTC sentinel
            : (short)(totalOffsetSeconds / 60);

        var buf = new byte[15];
        buf[0] = 1; // version
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(1, 8), secFromYear1);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(9, 4), nsec);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), offsetMinutes);
        return buf;
    }

    object? ICodecObjectDecoder.DecodeObject(byte[] data) => Decode(data);
    byte[] ICodecObjectEncoder.EncodeObject(object value) => Encode((DateTimeOffset)value);
}
