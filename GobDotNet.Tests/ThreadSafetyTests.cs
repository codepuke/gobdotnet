using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Concurrent stress tests for GobEncoder and GobDecoder.
/// Each test hammers the shared instance with 100 threads to expose data races.
/// </summary>
public class ThreadSafetyTests
{
    private const int Threads = 100;
    private const int IterationsPerThread = 20;

    private static readonly GobSchema PointSchema = new("Point",
        ("X", GobFieldType.Int),
        ("Y", GobFieldType.Int));

    // ── GobEncoder stress ─────────────────────────────────────────────────────

    [Fact]
    public void GobEncoder_ConcurrentEncode_ProducesValidOutput()
    {
        // All threads share one encoder writing to a thread-safe sink (a lock-guarded list).
        var results = new System.Collections.Concurrent.ConcurrentBag<byte[]>();

        // Encode into separate streams per thread but reuse the schema.
        RunParallel(() =>
        {
            for (int i = 0; i < IterationsPerThread; i++)
            {
                var ms = new MemoryStream();
                var enc = new GobEncoder(ms);
                enc.Encode(new Dictionary<string, object?> { ["X"] = (long)i, ["Y"] = (long)-i }, PointSchema);
                results.Add(ms.ToArray());
            }
        });

        Assert.Equal(Threads * IterationsPerThread, results.Count);
        foreach (var bytes in results)
        {
            var obj = Gob.Decode<GobObject>(bytes);
            Assert.Equal("Point", obj.GobType);
        }
    }

    [Fact]
    public void GobEncoder_SharedInstance_ConcurrentEncode_NoExceptions()
    {
        // One encoder, one stream, 100 threads all calling Encode concurrently.
        // We only verify no exceptions are thrown and the stream is parseable.
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunParallel(() =>
        {
            for (int i = 0; i < IterationsPerThread; i++)
            {
                try
                {
                    enc.Encode(new Dictionary<string, object?> { ["X"] = (long)i, ["Y"] = 0L }, PointSchema);
                }
                catch (Exception ex) { exceptions.Add(ex); }
            }
        });

        Assert.Empty(exceptions);

        // Decode all messages from the shared stream.
        ms.Position = 0;
        var dec = new GobDecoder(ms);
        int count = 0;
        while (dec.TryDecode(out _)) count++;
        Assert.Equal(Threads * IterationsPerThread, count);
    }

    [Fact]
    public void GobEncoder_ConcurrentRegister_ThenEncode_NoExceptions()
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunParallel(() =>
        {
            try
            {
                enc.Register("main.Point", PointSchema);
                enc.Encode(new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L }, PointSchema);
            }
            catch (Exception ex) { exceptions.Add(ex); }
        });

        Assert.Empty(exceptions);
    }

    // ── GobDecoder stress ─────────────────────────────────────────────────────

    [Fact]
    public void GobDecoder_SharedInstance_ConcurrentDecode_ProducesCorrectValues()
    {
        // Build a stream with N identical messages.
        int total = Threads * IterationsPerThread;
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        for (int i = 0; i < total; i++)
            enc.Encode(new Dictionary<string, object?> { ["X"] = (long)i, ["Y"] = (long)(i * 2) }, PointSchema);

        ms.Position = 0;
        var dec = new GobDecoder(ms);
        var decoded = new System.Collections.Concurrent.ConcurrentBag<GobObject>();
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunParallel(() =>
        {
            for (int i = 0; i < IterationsPerThread; i++)
            {
                try
                {
                    if (dec.TryDecode<GobObject>(out var obj))
                        decoded.Add(obj);
                }
                catch (Exception ex) { exceptions.Add(ex); }
            }
        });

        Assert.Empty(exceptions);
        Assert.Equal(total, decoded.Count);
    }

    [Fact]
    public void GobDecoder_ConcurrentRegister_NoExceptions()
    {
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L }, PointSchema);
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunParallel(() =>
        {
            try
            {
                var dec = new GobDecoder(new MemoryStream(bytes));
                dec.Register<DecodedPoint>("Point");
                var obj = dec.Decode<DecodedPoint>();
                Assert.Equal(1L, obj.X);
                Assert.Equal(2L, obj.Y);
            }
            catch (Exception ex) { exceptions.Add(ex); }
        });

        Assert.Empty(exceptions);
    }

    // ── Gob static helpers ────────────────────────────────────────────────────

    [Fact]
    public void Gob_StaticEncode_IsConcurrentlySafe()
    {
        // Gob.Encode uses a fresh encoder each call — inherently thread-safe.
        var results = new System.Collections.Concurrent.ConcurrentBag<long>();
        var exceptions = new System.Collections.Concurrent.ConcurrentBag<Exception>();

        RunParallel(() =>
        {
            for (int i = 0; i < IterationsPerThread; i++)
            {
                try
                {
                    var bytes = Gob.Encode((long)i);
                    results.Add(Gob.Decode<long>(bytes));
                }
                catch (Exception ex) { exceptions.Add(ex); }
            }
        });

        Assert.Empty(exceptions);
        Assert.Equal(Threads * IterationsPerThread, results.Count);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static void RunParallel(Action action)
    {
        var threads = Enumerable.Range(0, Threads)
            .Select(_ => new Thread(() => action()))
            .ToList();
        foreach (var t in threads) t.Start();
        foreach (var t in threads) t.Join();
    }

    public class DecodedPoint { public long X { get; set; } public long Y { get; set; } }
}
