using System.Buffers.Binary;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Phase 7: TimeCodec and GuidCodec tests.
/// Layer 1 (Go→C#): decode Go-generated .gob files. Layer 2 (C#→C#): round-trips.
/// Layer 3 (C#→Go): see GoVerifyCodecTests.
/// </summary>
public class CodecsTests
{
    // ── TimeCodec decode ──────────────────────────────────────────────────────

    [Fact]
    public void TimeCodec_DecodeGoGenerated_UTC()
    {
        // scalar_time.gob encodes time.Date(2009, November, 10, 23, 0, 0, 0, time.UTC)
        var bytes = File.ReadAllBytes(TestDataPath("scalar_time.gob"));
        var decoded = Gob.Decode<DateTimeOffset>(bytes, DefaultCodecs.All);
        Assert.Equal(new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero), decoded);
    }

    [Fact]
    public void TimeCodec_Decode_UnixTimestamp_Matches()
    {
        var bytes = File.ReadAllBytes(TestDataPath("scalar_time.gob"));
        var decoded = Gob.Decode<DateTimeOffset>(bytes, DefaultCodecs.All);
        Assert.Equal(1257894000L, decoded.ToUnixTimeSeconds());
    }

    [Fact]
    public void TimeCodec_Decode_WithoutCodec_ReturnsGobEncoded()
    {
        var bytes = File.ReadAllBytes(TestDataPath("scalar_time.gob"));
        var decoded = Gob.Decode<GobEncoded>(bytes);
        Assert.Equal("Time", decoded.TypeName);
        Assert.Equal(15, decoded.Data.Length);
    }

    [Fact]
    public void TimeCodec_Decode_UTC_Sentinel()
    {
        // Build 15-byte payload for 1970-01-01T00:00:00Z (Unix epoch)
        var data = MakeTimePayload(0L, 0, -1);
        var codec = TimeCodec.Instance;
        var result = codec.Decode(data);
        Assert.Equal(DateTimeOffset.UnixEpoch, result);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Fact]
    public void TimeCodec_Decode_PositiveOffset()
    {
        // +05:30 (India Standard Time)
        var data = MakeTimePayload(0L, 0, 330);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(TimeSpan.FromMinutes(330), result.Offset);
    }

    [Fact]
    public void TimeCodec_Decode_NegativeOffset()
    {
        // -08:00 (US Pacific Standard Time)
        var data = MakeTimePayload(0L, 0, -480);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(TimeSpan.FromMinutes(-480), result.Offset);
    }

    [Fact]
    public void TimeCodec_Decode_ThirtyMinuteOffset()
    {
        // +05:30 is 330 minutes; verify the round value is preserved
        var data = MakeTimePayload(1_000_000L, 0, 30);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(TimeSpan.FromMinutes(30), result.Offset);
    }

    [Fact]
    public void TimeCodec_Decode_NanosecondPrecisionLoss()
    {
        // 150 nanoseconds → decoded ticks = 1 (100 ns per tick), 50 ns are lost
        var data = MakeTimePayload(0L, 150, -1);
        var result = TimeCodec.Instance.Decode(data);
        long expectedTicks = DateTimeOffset.UnixEpoch.Ticks + 1; // 100 ns
        Assert.Equal(expectedTicks, result.Ticks);
    }

    [Fact]
    public void TimeCodec_Decode_EpochZero()
    {
        var data = MakeTimePayload(0L, 0, -1);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(DateTimeOffset.UnixEpoch, result);
    }

    [Fact]
    public void TimeCodec_Decode_NegativeUnixSeconds_PreEpoch()
    {
        // 1 second before Unix epoch
        var data = MakeTimePayload(-1L, 0, -1);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(-1L, result.ToUnixTimeSeconds());
    }

    // ── TimeCodec encode ──────────────────────────────────────────────────────

    [Fact]
    public void TimeCodec_Encode_UTC_MatchesGoFormat()
    {
        var value = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero);
        var data = TimeCodec.Instance.Encode(value);
        Assert.Equal(15, data.Length);
        Assert.Equal(1, data[0]); // version
        // Seconds from year 1: unix 1257894000 + 62135596800 = 63393490800
        long sec = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(1, 8));
        Assert.Equal(1257894000L + 62135596800L, sec);
        int nsec = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(9, 4));
        Assert.Equal(0, nsec);
        short offset = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(13, 2));
        Assert.Equal(-1, offset); // UTC sentinel
    }

    [Fact]
    public void TimeCodec_Encode_NonUTC_UsesOffsetMinutes()
    {
        var value = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.FromHours(5));
        var data = TimeCodec.Instance.Encode(value);
        short offset = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(13, 2));
        Assert.Equal(300, offset); // 5 * 60 minutes
    }

    [Fact]
    public void TimeCodec_Encode_ThirtyMinuteOffset_IsPreserved()
    {
        // +05:30 (India Standard Time) — 330 whole minutes
        var value = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.FromMinutes(330));
        var data = TimeCodec.Instance.Encode(value);
        short offset = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(13, 2));
        Assert.Equal(330, offset);
    }

    // ── TimeCodec round-trip ──────────────────────────────────────────────────

    [Fact]
    public void TimeCodec_RoundTrip_UTC()
    {
        var original = new DateTimeOffset(2023, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var data = TimeCodec.Instance.Encode(original);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(original, result);
    }

    [Fact]
    public void TimeCodec_RoundTrip_PositiveOffset()
    {
        var original = new DateTimeOffset(2023, 6, 15, 12, 0, 0, TimeSpan.FromHours(9));
        var data = TimeCodec.Instance.Encode(original);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(original.ToUnixTimeSeconds(), result.ToUnixTimeSeconds());
        Assert.Equal(original.Offset, result.Offset);
    }

    [Fact]
    public void TimeCodec_RoundTrip_NegativeOffset()
    {
        var original = new DateTimeOffset(2023, 6, 15, 12, 0, 0, TimeSpan.FromHours(-5));
        var data = TimeCodec.Instance.Encode(original);
        var result = TimeCodec.Instance.Decode(data);
        Assert.Equal(original.ToUnixTimeSeconds(), result.ToUnixTimeSeconds());
        Assert.Equal(original.Offset, result.Offset);
    }

    [Fact]
    public void TimeCodec_GobRoundTrip_ThroughEncoder()
    {
        var original = new DateTimeOffset(2024, 3, 14, 15, 9, 26, TimeSpan.Zero);
        var encoded = Gob.Encode(original, DefaultCodecs.All);
        var decoded = Gob.Decode<DateTimeOffset>(encoded, DefaultCodecs.All);
        Assert.Equal(original, decoded);
    }

    // ── GuidCodec decode ──────────────────────────────────────────────────────

    [Fact]
    public void GuidCodec_DecodeGoGenerated_GoogleUuid()
    {
        // scalar_uuid.gob encodes 6ba7b810-9dad-11d1-80b4-00c04fd430c8
        var bytes = File.ReadAllBytes(TestDataPath("scalar_uuid.gob"));
        var decoded = Gob.Decode<Guid>(bytes, DefaultCodecs.All);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), decoded);
    }

    [Fact]
    public void GuidCodec_DecodeGoGenerated_Struct()
    {
        // struct_with_uuid.gob encodes HasUUID{ID: 6ba7b810-9dad-11d1-80b4-00c04fd430c8}
        var bytes = File.ReadAllBytes(TestDataPath("struct_with_uuid.gob"));
        var decoded = Gob.Decode<GobObject>(bytes, DefaultCodecs.All);
        var id = Assert.IsType<Guid>(decoded["ID"]);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), id);
    }

    [Fact]
    public void GuidCodec_Decode_AllZeros()
    {
        var data = new byte[16];
        var result = GuidCodec.Instance.Decode(data);
        Assert.Equal(Guid.Empty, result);
    }

    [Fact]
    public void GuidCodec_Decode_WrongLength_Throws()
    {
        Assert.Throws<GobDecodeException>(() => GuidCodec.Instance.Decode(new byte[15]));
    }

    [Fact]
    public void GuidCodec_Decode_WithoutCodec_ReturnsGobEncoded()
    {
        var bytes = File.ReadAllBytes(TestDataPath("scalar_uuid.gob"));
        var decoded = Gob.Decode<GobEncoded>(bytes);
        Assert.Equal("UUID", decoded.TypeName);
        Assert.Equal(16, decoded.Data.Length);
    }

    [Fact]
    public void GuidCodec_Decode_CompatibleWith_GoogleUuid_GofrsUuid_SatoriUuid()
    {
        // All three Go UUID libraries produce the same 16-byte RFC 4122 big-endian format.
        // The bytes for 6ba7b810-9dad-11d1-80b4-00c04fd430c8 in RFC 4122 order:
        byte[] rfcBytes = [0x6b, 0xa7, 0xb8, 0x10, 0x9d, 0xad, 0x11, 0xd1,
                           0x80, 0xb4, 0x00, 0xc0, 0x4f, 0xd4, 0x30, 0xc8];
        var result = GuidCodec.Instance.Decode(rfcBytes);
        Assert.Equal(Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8"), result);
    }

    // ── GuidCodec encode ──────────────────────────────────────────────────────

    [Fact]
    public void GuidCodec_Encode_ProducesRFC4122BigEndian()
    {
        var guid = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var data = GuidCodec.Instance.Encode(guid);
        Assert.Equal(16, data.Length);
        // First 4 bytes in big-endian: 6b a7 b8 10
        Assert.Equal(0x6b, data[0]);
        Assert.Equal(0xa7, data[1]);
        Assert.Equal(0xb8, data[2]);
        Assert.Equal(0x10, data[3]);
    }

    [Fact]
    public void GuidCodec_Encode_AllZeros_Produces16ZeroBytes()
    {
        var data = GuidCodec.Instance.Encode(Guid.Empty);
        Assert.All(data, b => Assert.Equal(0, b));
    }

    [Fact]
    public void GuidCodec_RoundTrip()
    {
        var original = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var data = GuidCodec.Instance.Encode(original);
        var result = GuidCodec.Instance.Decode(data);
        Assert.Equal(original, result);
    }

    [Fact]
    public void GuidCodec_GobRoundTrip_ThroughEncoder()
    {
        var original = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var encoded = Gob.Encode(original, DefaultCodecs.All);
        var decoded = Gob.Decode<Guid>(encoded, DefaultCodecs.All);
        Assert.Equal(original, decoded);
    }

    // ── DefaultCodecs ─────────────────────────────────────────────────────────

    [Fact]
    public void DefaultCodecs_All_ContainsTimeKey()
    {
        Assert.True(DefaultCodecs.All.ContainsKey("Time"));
        Assert.IsType<TimeCodec>(DefaultCodecs.All["Time"]);
    }

    [Fact]
    public void DefaultCodecs_All_ContainsUUIDKey()
    {
        Assert.True(DefaultCodecs.All.ContainsKey("UUID"));
        Assert.IsType<GuidCodec>(DefaultCodecs.All["UUID"]);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private const long SecondsFromYear1ToUnixEpoch = 62135596800L;

    private static ReadOnlySpan<byte> MakeTimePayload(long unixSec, int nsec, int offsetMinutes)
    {
        var buf = new byte[15];
        buf[0] = 1;
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(1, 8), unixSec + SecondsFromYear1ToUnixEpoch);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(9, 4), nsec);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), (short)offsetMinutes);
        return buf;
    }

    private static string TestDataPath(string name) =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "testdata", name);
}
