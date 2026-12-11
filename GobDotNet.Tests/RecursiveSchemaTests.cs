using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Schemas derived from C# types that lead back to themselves: a linked list
/// (<c>Node? Next</c>) and two mutually recursive types. Both the source generator and
/// the reflection fallback must register a schema before deriving its fields; before,
/// reflection overflowed the stack (a fatal StackOverflowException) and the generated
/// static initializer read its own field while it was still null.
/// </summary>
public partial class RecursiveSchemaTests
{
    // ── Fixtures: source generator (partial) ──────────────────────────────────

    [GobStruct("Node")]
    public partial class GenNode
    {
        public long Val { get; set; }
        public GenNode? Next { get; set; }
    }

    [GobStruct("Ping")]
    public partial class GenPing
    {
        public long N { get; set; }
        public GenPong? Pong { get; set; }
    }

    [GobStruct("Pong")]
    public partial class GenPong
    {
        public long M { get; set; }
        public GenPing? Ping { get; set; }
    }

    // Touched by the concurrency test only, so their schemas are first built there.
    [GobStruct("Ping")]
    public partial class RacePing
    {
        public long N { get; set; }
        public RacePong? Pong { get; set; }
    }

    [GobStruct("Pong")]
    public partial class RacePong
    {
        public long M { get; set; }
        public RacePing? Ping { get; set; }
    }

    // ── Fixtures: reflection fallback (not partial) ───────────────────────────

#pragma warning disable GOB001 // not partial on purpose: these exercise the reflection path
    [GobStruct("Node")]
    public class ReflNode
    {
        public long Val { get; set; }
        public ReflNode? Next { get; set; }
    }

    [GobStruct("Ping")]
    public class ReflPing
    {
        public long N { get; set; }
        public ReflPong? Pong { get; set; }
    }

    [GobStruct("Pong")]
    public class ReflPong
    {
        public long M { get; set; }
        public ReflPing? Ping { get; set; }
    }
#pragma warning restore GOB001

    private static GobSchema FieldSchema(GobSchema schema, int field) =>
        Assert.IsType<StructType>(schema.Fields[field].Type).Schema;

    // ── Schemas ───────────────────────────────────────────────────────────────

    public static TheoryData<string> Paths => ["generator", "reflection"];

    private static GobSchema NodeSchema(string path) =>
        path == "generator" ? GobSchema.For<GenNode>() : GobSchema.For<ReflNode>();

    private static GobSchema PingSchema(string path) =>
        path == "generator" ? GobSchema.For<GenPing>() : GobSchema.For<ReflPing>();

    [Theory]
    [MemberData(nameof(Paths))]
    public void SelfReferentialType_SchemaRefersToItself(string path)
    {
        var schema = NodeSchema(path);

        Assert.Equal("Node", schema.Name);
        Assert.Equal(["Val", "Next"], schema.Fields.Select(f => f.Name));
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type);
        Assert.Same(schema, FieldSchema(schema, 1));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public void MutuallyRecursiveTypes_SchemasReferToEachOther(string path)
    {
        var ping = PingSchema(path);
        var pong = FieldSchema(ping, 1);

        Assert.Equal("Pong", pong.Name);
        Assert.Equal(["M", "Ping"], pong.Fields.Select(f => f.Name));
        Assert.Same(ping, FieldSchema(pong, 1));
    }

    [Fact]
    public void Generator_SchemaIsTheGeneratedOne()
    {
        Assert.Same(GenerateSchema<GenNode>(), GobSchema.For<GenNode>());
        Assert.Same(GenerateSchema<GenPong>(), FieldSchema(GobSchema.For<GenPing>(), 1));
    }

    private static GobSchema GenerateSchema<T>() where T : IGobStructGenerated => T.Schema;

    [Fact]
    public void Generator_SchemaBuiltConcurrently_IsBuiltOnceAndComplete()
    {
        // Every thread asks for one of two mutually recursive types at once. One lock
        // covers every generated schema, so no thread sees a schema half filled and
        // the two types cannot deadlock each other.
        const int threads = 16;
        var barrier = new Barrier(threads);
        var pings = new GobSchema[threads];
        var pongs = new GobSchema[threads];
        var workers = Enumerable.Range(0, threads).Select(i => new Thread(() =>
        {
            barrier.SignalAndWait();
            if (i % 2 == 0)
            {
                pings[i] = GobSchema.For<RacePing>();
                pongs[i] = FieldSchema(pings[i], 1);
            }
            else
            {
                pongs[i] = GobSchema.For<RacePong>();
                pings[i] = FieldSchema(pongs[i], 1);
            }
        })).ToList();
        workers.ForEach(t => t.Start());
        workers.ForEach(t => Assert.True(t.Join(TimeSpan.FromSeconds(10)), "a thread did not finish"));

        Assert.All(pings, p => Assert.Same(pings[0], p));
        Assert.All(pongs, p => Assert.Same(pongs[0], p));
        Assert.Equal(2, pings[0].Fields.Count);
        Assert.Equal(2, pongs[0].Fields.Count);
        Assert.Same(pongs[0], FieldSchema(pings[0], 1));
        Assert.Same(pings[0], FieldSchema(pongs[0], 1));
    }

    // ── Encoding ──────────────────────────────────────────────────────────────

    internal static GenNode GenList(params long[] vals)
    {
        GenNode? head = null;
        for (int i = vals.Length - 1; i >= 0; i--)
            head = new GenNode { Val = vals[i], Next = head };
        return head!;
    }

    internal static ReflNode ReflList(params long[] vals)
    {
        ReflNode? head = null;
        for (int i = vals.Length - 1; i >= 0; i--)
            head = new ReflNode { Val = vals[i], Next = head };
        return head!;
    }

    internal static GenPing GenPingPong() =>
        new() { N = 1, Pong = new GenPong { M = 2, Ping = new GenPing { N = 3 } } };

    internal static ReflPing ReflPingPong() =>
        new() { N = 1, Pong = new ReflPong { M = 2, Ping = new ReflPing { N = 3 } } };

    internal static List<long> NodeValues(GobObject? node)
    {
        var vals = new List<long>();
        for (var n = node; n != null; n = n["Next"] as GobObject)
            vals.Add((long)n["Val"]!);
        return vals;
    }

    [Fact]
    public void Encode_LinkedList_RoundTrips()
    {
        foreach (var bytes in new[] { Gob.Encode(GenList(1, 2, 3)), Gob.Encode(ReflList(1, 2, 3)) })
        {
            var decoded = Gob.Decode<GobObject>(bytes);
            Assert.Equal("Node", decoded.GobType);
            Assert.Equal(new long[] { 1, 2, 3 }, NodeValues(decoded));
            Assert.Same(decoded.Schema, FieldSchema(decoded.Schema, 1));
        }
    }

    [Fact]
    public void Encode_MutuallyRecursiveTypes_RoundTrip()
    {
        foreach (var bytes in new[] { Gob.Encode(GenPingPong()), Gob.Encode(ReflPingPong()) })
        {
            var ping = Gob.Decode<GobObject>(bytes);
            var pong = Assert.IsType<GobObject>(ping["Pong"]);
            var inner = Assert.IsType<GobObject>(pong["Ping"]);
            Assert.Equal(1L, ping["N"]);
            Assert.Equal(2L, pong["M"]);
            Assert.Equal(3L, inner["N"]);
            Assert.Null(inner["Pong"]);
            Assert.Equal("Pong", pong.GobType);
        }
    }

    [Fact]
    public void Encode_GeneratorAndReflection_WriteTheSameBytes()
    {
        Assert.Equal(Gob.Encode(ReflList(4, 5)), Gob.Encode(GenList(4, 5)));
        Assert.Equal(Gob.Encode(ReflPingPong()), Gob.Encode(GenPingPong()));
    }
}
