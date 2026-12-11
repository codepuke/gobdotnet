using System.Diagnostics;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Go omits zero fields, so a value of a struct type with thousands of fields can take
/// two bytes, yet it decodes to a slot for every field. Each struct value spends its
/// field count from one budget per decoder, which starts at 1 Mi fields and grows by 64
/// per byte read, so a small stream cannot decode to a huge number of fields.
/// </summary>
public class FieldBudgetTests
{
    private const int StructId = 65;

    private static byte[] Message(Action<GobWriter> body)
    {
        var buf = new MemoryStream();
        body(new GobWriter(buf));
        var ms = new MemoryStream();
        new GobWriter(ms).WriteUInt((ulong)buf.Length);
        ms.Write(buf.ToArray());
        return ms.ToArray();
    }

    private static long BodyLength(byte[] message) => (long)new GobBuffer(message).ReadUInt();

    private static byte[] WideStructDef(int fields) => Message(w =>
    {
        w.WriteInt(-StructId);
        var names = Enumerable.Range(0, fields)
            .Select(i => new FieldWireType("F" + i, BootstrapTypeIds.Int)).ToList();
        WireTypeEncoder.WriteWireType(w, new WireType(
            StructT: new StructWireType(new CommonType("Wide", StructId), names)));
    });

    // A value of the struct with every field zero: its type ID and the end marker.
    private static readonly byte[] EmptyValue = Message(w => { w.WriteInt(StructId); w.WriteUInt(0); });

    [Fact]
    public void WideDefinitionThenTinyMessages_RunsOutOfBudgetQuickly()
    {
        const int fields = 50_000;
        const int messages = 10_000;
        var stream = new MemoryStream();
        stream.Write(WideStructDef(fields));
        for (int i = 0; i < messages; i++) stream.Write(EmptyValue);
        long size = stream.Length;
        stream.Position = 0;

        var dec = new GobDecoder(stream);
        int decoded = 0;
        var clock = Stopwatch.StartNew();
        var ex = Assert.Throws<GobDecodeException>(DecodeAll);

        void DecodeAll()
        {
            while (true)
            {
                dec.Decode();
                decoded++;
            }
        }

        // Without the budget: 10,000 values of 50,000 fields, from a stream of
        // well under a megabyte.
        long budget = GobDecoder.InitialFieldBudget + GobDecoder.FieldBudgetPerByte * size;
        Assert.True((long)decoded * fields <= budget);
        Assert.True(decoded < messages / 10, $"decoded {decoded} values");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
        Assert.Contains("50000-field struct type \"Wide\"", ex.Message);
        Assert.Contains("64 per byte", ex.Message);
    }

    [Fact]
    public void Budget_IsCumulativeAcrossDecodeCalls_AndGrowsWithInput()
    {
        // 1 Mi fields buys 20 values of a 50,000-field struct, plus what the
        // definition's bytes and each value's bytes add.
        var def = WideStructDef(50_000);
        var stream = new MemoryStream();
        stream.Write(def);
        for (int i = 0; i < 1_000; i++) stream.Write(EmptyValue);
        stream.Position = 0;

        var dec = new GobDecoder(stream);
        int decoded = 0;
        while (true)
        {
            try { dec.Decode(); }
            catch (GobDecodeException) { break; }
            decoded++;
        }

        // Each value message adds 64 per byte of its body and spends 50,000.
        long start = GobDecoder.InitialFieldBudget + GobDecoder.FieldBudgetPerByte * BodyLength(def);
        long net = 50_000 - GobDecoder.FieldBudgetPerByte * BodyLength(EmptyValue);
        Assert.Equal(start / net, decoded);
    }

    [Fact]
    public void WideMostlyZeroStructsInALargeSlice_StillDecode()
    {
        // 300 fields, three of them set, 20,000 of them in a slice.
        var wide = new GobSchema("Wide",
            Enumerable.Range(0, 300).Select(i => ("F" + i, GobFieldType.Int)).ToArray());
        var rows = Enumerable.Range(0, 20_000).Select(r => (object?)new Dictionary<string, object?>
        {
            ["F" + (r % 300)] = (long)r,
            ["F" + ((r + 100) % 300)] = 1L,
            ["F" + ((r + 200) % 300)] = 2L,
        }).ToList();
        var schema = new GobSchema("Table", ("Rows", GobFieldType.SliceOf(GobFieldType.StructOf(wide))));
        var bytes = Gob.Encode(new Dictionary<string, object?> { ["Rows"] = rows }, schema);

        var table = Gob.Decode<GobObject>(bytes);

        var decoded = Assert.IsType<List<object?>>(table["Rows"]);
        Assert.Equal(20_000, decoded.Count);
        var last = (GobObject)decoded[^1]!;
        Assert.Equal(300, last.Count);
        Assert.Equal(19_999L, last["F" + (19_999 % 300)]);
        Assert.Equal(0L, last["F" + (19_999 % 300 + 1) % 300]);
    }

    [Fact]
    public void DecodedValuesOfOneType_ShareNothingMutable()
    {
        var schema = new GobSchema("S",
            ("N", GobFieldType.Int), ("L", GobFieldType.SliceOf(GobFieldType.Int)),
            ("M", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(new Dictionary<string, object?>(), schema);
        enc.Encode(new Dictionary<string, object?>(), schema);
        stream.Position = 0;
        var dec = new GobDecoder(stream);

        var a = dec.Decode<GobObject>();
        var b = dec.Decode<GobObject>();

        Assert.Equal(0L, a["N"]);
        Assert.NotSame(a["L"], b["L"]);
        Assert.NotSame(a["M"], b["M"]);
        ((List<object?>)a["L"]!).Add(1L);
        Assert.Empty((List<object?>)b["L"]!);
    }
}
