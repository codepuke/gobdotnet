using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Tests for wire type record decoding.
/// Helpers hand-craft byte sequences using GobWriter that match Go's exact encoding,
/// then verify WireTypeDecoder produces the expected records.
/// </summary>
public class WireTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Build WireType bytes for a struct type with named CommonType.
    /// Wire layout: WireType(delta=3→StructT), StructWireType(delta=1→CommonType,
    ///   CommonType(delta=1→Name, delta=1→Id, term), delta=1→Fields, fields..., term), term
    /// </summary>
    private static byte[] BuildStructWireTypeBytes(string typeName, int typeId,
        params (string name, int id)[] fields)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);

        // WireType field 2 = StructT → delta = 3 from prevIndex=-1
        w.WriteUInt(3);

        // StructWireType field 0 = CommonType → delta=1
        w.WriteUInt(1);
        WriteCommonType(w, typeName, typeId);

        // StructWireType field 1 = Fields → delta=1
        w.WriteUInt(1);
        w.WriteUInt((ulong)fields.Length);
        foreach (var (fname, fid) in fields)
            WriteFieldWireType(w, fname, fid);

        w.WriteUInt(0); // StructWireType terminator
        w.WriteUInt(0); // WireType terminator
        return ms.ToArray();
    }

    /// <summary>
    /// Build WireType bytes for a slice type (empty CommonType.Name → Id arrives at delta=2).
    /// Wire: WireType(delta=2→SliceT), SliceWT(delta=1→CommonType,
    ///   CommonType(delta=2→Id[skip Name], term), delta=1→Elem, term), term
    /// </summary>
    private static byte[] BuildSliceWireTypeBytes(int typeId, int elemTypeId)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);

        // WireType field 1 = SliceT → delta = 2 from prevIndex=-1
        w.WriteUInt(2);

        // SliceWireType field 0 = CommonType (nested struct) → delta=1
        w.WriteUInt(1);
        // CommonType with empty Name: Name is omitted (zero value),
        // so Id at field 1 gets delta=2 (skipping absent field 0).
        w.WriteUInt(2); // CommonType delta=2 → Id
        w.WriteInt(typeId);
        w.WriteUInt(0); // CommonType terminator

        // SliceWireType field 1 = Elem → delta=1
        w.WriteUInt(1);
        w.WriteInt(elemTypeId);

        w.WriteUInt(0); // SliceWireType terminator
        w.WriteUInt(0); // WireType terminator
        return ms.ToArray();
    }

    /// <summary>
    /// Build WireType bytes for a map type (empty CommonType.Name).
    /// </summary>
    private static byte[] BuildMapWireTypeBytes(int typeId, int keyTypeId, int elemTypeId)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);

        // WireType field 3 = MapT → delta = 4 from prevIndex=-1
        w.WriteUInt(4);

        // MapWireType field 0 = CommonType (nested, empty Name) → delta=1
        w.WriteUInt(1);
        w.WriteUInt(2); // CommonType delta=2 → Id (skip Name)
        w.WriteInt(typeId);
        w.WriteUInt(0); // CommonType terminator

        // MapWireType field 1 = Key → delta=1
        w.WriteUInt(1);
        w.WriteInt(keyTypeId);

        // MapWireType field 2 = Elem → delta=1
        w.WriteUInt(1);
        w.WriteInt(elemTypeId);

        w.WriteUInt(0); // MapWireType terminator
        w.WriteUInt(0); // WireType terminator
        return ms.ToArray();
    }

    /// <summary>
    /// Build WireType bytes for a GobEncoder marshaler type (field 4).
    /// gobEncoderType embeds CommonType as its own field 0 (not flattened).
    /// </summary>
    private static byte[] BuildGobEncoderWireTypeBytes(string typeName, int typeId)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);

        // WireType field 4 = GobEncoderT → delta = 5 from prevIndex=-1
        w.WriteUInt(5);

        // gobEncoderType field 0 = CommonType (nested struct) → delta=1
        w.WriteUInt(1);
        WriteCommonType(w, typeName, typeId);

        w.WriteUInt(0); // gobEncoderType terminator
        w.WriteUInt(0); // WireType terminator
        return ms.ToArray();
    }

    /// <summary>
    /// Build WireType bytes for a BinaryMarshaler type (field 5).
    /// </summary>
    private static byte[] BuildBinaryMarshalerWireTypeBytes(string typeName, int typeId)
    {
        var ms = new MemoryStream();
        var w = new GobWriter(ms);

        // WireType field 5 = BinaryMarshalerT → delta = 6 from prevIndex=-1
        w.WriteUInt(6);

        // binaryMarshalerType field 0 = CommonType → delta=1
        w.WriteUInt(1);
        WriteCommonType(w, typeName, typeId);

        w.WriteUInt(0); // binaryMarshalerType terminator
        w.WriteUInt(0); // WireType terminator
        return ms.ToArray();
    }

    private static void WriteCommonType(GobWriter w, string name, int id)
    {
        // Both Name and Id present → sequential delta=1, delta=1
        w.WriteUInt(1); // field 0 = Name
        w.WriteString(name);
        w.WriteUInt(1); // field 1 = Id
        w.WriteInt(id);
        w.WriteUInt(0); // terminator
    }

    private static void WriteFieldWireType(GobWriter w, string name, int id)
    {
        w.WriteUInt(1); // field 0 = Name
        w.WriteString(name);
        w.WriteUInt(1); // field 1 = Id
        w.WriteInt(id);
        w.WriteUInt(0); // terminator
    }

    private static WireType Decode(byte[] bytes) =>
        WireTypeDecoder.Decode(new GobReader(new MemoryStream(bytes)));

    // ── Struct wire type ──────────────────────────────────────────────────────

    [Fact]
    public void DecodeStructWireType_SimpleStruct()
    {
        var bytes = BuildStructWireTypeBytes("Point", 65, ("X", 2), ("Y", 2));
        var wt = Decode(bytes);

        Assert.NotNull(wt.StructT);
        Assert.Equal("Point", wt.StructT!.Common.Name);
        Assert.Equal(65, wt.StructT.Common.Id);
        Assert.Equal(2, wt.StructT.Fields.Count);
        Assert.Equal("X", wt.StructT.Fields[0].Name);
        Assert.Equal(2, wt.StructT.Fields[0].Id);
        Assert.Equal("Y", wt.StructT.Fields[1].Name);
        Assert.Equal(2, wt.StructT.Fields[1].Id);

        Assert.Null(wt.ArrayT);
        Assert.Null(wt.SliceT);
        Assert.Null(wt.MapT);
        Assert.Null(wt.GobEncoderT);
        Assert.Null(wt.BinaryMarshalerT);
        Assert.Null(wt.TextMarshalerT);
    }

    [Fact]
    public void DecodeStructWireType_MultipleFieldTypes()
    {
        var bytes = BuildStructWireTypeBytes("Mixed", 66,
            ("Name", 6),
            ("Age", 2),
            ("Active", 1),
            ("Score", 4));

        var wt = Decode(bytes);

        Assert.NotNull(wt.StructT);
        Assert.Equal("Mixed", wt.StructT!.Common.Name);
        Assert.Equal(4, wt.StructT.Fields.Count);
        Assert.Equal(6, wt.StructT.Fields[0].Id);
        Assert.Equal(2, wt.StructT.Fields[1].Id);
        Assert.Equal(1, wt.StructT.Fields[2].Id);
        Assert.Equal(4, wt.StructT.Fields[3].Id);
    }

    [Fact]
    public void DecodeStructWireType_NoFields()
    {
        var bytes = BuildStructWireTypeBytes("Empty", 70);
        var wt = Decode(bytes);

        Assert.NotNull(wt.StructT);
        Assert.Equal("Empty", wt.StructT!.Common.Name);
        Assert.Equal(0, wt.StructT.Fields.Count);
    }

    // ── Verify against actual Go-generated testdata ───────────────────────────

    [Fact]
    public void DecodeStructWireType_FromActualTestdata()
    {
        // struct_simple.gob: message 1 defines type 64 = Point{X int, Y int}
        // WireType bytes extracted (skip 1-byte message count and 1-byte typeId):
        // Full message: 7f [typeId=-64] 03 01 01 05 "Point" 01 [id=64] 00 01 02 [fields] 00 00
        byte[] wireBytes = [0x03, 0x01, 0x01, 0x05, 0x50, 0x6f, 0x69, 0x6e, 0x74,
                            0x01, 0xff, 0x80, 0x00, 0x01, 0x02,
                            0x01, 0x01, 0x58, 0x01, 0x04, 0x00,  // X int
                            0x01, 0x01, 0x59, 0x01, 0x04, 0x00,  // Y int
                            0x00, 0x00];
        var wt = Decode(wireBytes);

        Assert.NotNull(wt.StructT);
        Assert.Equal("Point", wt.StructT!.Common.Name);
        Assert.Equal(64, wt.StructT.Common.Id);
        Assert.Equal(2, wt.StructT.Fields.Count);
        Assert.Equal("X", wt.StructT.Fields[0].Name);
        Assert.Equal(2, wt.StructT.Fields[0].Id); // BootstrapTypeIds.Int
        Assert.Equal("Y", wt.StructT.Fields[1].Name);
        Assert.Equal(2, wt.StructT.Fields[1].Id);
    }

    // ── Slice wire type (critical: empty CommonType.Name → delta=2 for Id) ───

    [Fact]
    public void DecodeSliceWireType_EmptyName_IdArrivesWithDeltaTwo()
    {
        var bytes = BuildSliceWireTypeBytes(typeId: 67, elemTypeId: BootstrapTypeIds.Int);
        var wt = Decode(bytes);

        Assert.NotNull(wt.SliceT);
        Assert.Equal("", wt.SliceT!.Common.Name);
        Assert.Equal(67, wt.SliceT.Common.Id);
        Assert.Equal(BootstrapTypeIds.Int, wt.SliceT.Elem);
        Assert.Null(wt.StructT);
    }

    [Fact]
    public void DecodeSliceWireType_FromActualTestdata()
    {
        // slice_int.gob: WireType bytes after typeId
        // (02=SliceT delta, 01=CommonType delta, 02=Id skip-Name, ff88=136→68, 00=term, 01=Elem, 04→2, 00, 00)
        byte[] wireBytes = [0x02, 0x01, 0x02, 0xff, 0x88, 0x00, 0x01, 0x04, 0x00, 0x00];
        var wt = Decode(wireBytes);

        Assert.NotNull(wt.SliceT);
        Assert.Equal("", wt.SliceT!.Common.Name);
        Assert.Equal(68, wt.SliceT.Common.Id);
        Assert.Equal(BootstrapTypeIds.Int, wt.SliceT.Elem);
    }

    // ── Map wire type ─────────────────────────────────────────────────────────

    [Fact]
    public void DecodeMapWireType_StringToInt()
    {
        var bytes = BuildMapWireTypeBytes(
            typeId: 69,
            keyTypeId: BootstrapTypeIds.String,
            elemTypeId: BootstrapTypeIds.Int);
        var wt = Decode(bytes);

        Assert.NotNull(wt.MapT);
        Assert.Equal("", wt.MapT!.Common.Name);
        Assert.Equal(69, wt.MapT.Common.Id);
        Assert.Equal(BootstrapTypeIds.String, wt.MapT.Key);
        Assert.Equal(BootstrapTypeIds.Int, wt.MapT.Elem);
        Assert.Null(wt.StructT);
        Assert.Null(wt.SliceT);
    }

    [Fact]
    public void DecodeMapWireType_FromActualTestdata()
    {
        // map_string_int.gob: WireType bytes after typeId
        // (04=MapT delta, 01=CommonType, 02→Id=71, 00, 01→Key=6 String, 01→Elem=2 Int, 00, 00)
        byte[] wireBytes = [0x04, 0x01, 0x02, 0xff, 0x8e, 0x00, 0x01, 0x0c, 0x01, 0x04, 0x00, 0x00];
        var wt = Decode(wireBytes);

        Assert.NotNull(wt.MapT);
        Assert.Equal("", wt.MapT!.Common.Name);
        Assert.Equal(71, wt.MapT.Common.Id);
        Assert.Equal(BootstrapTypeIds.String, wt.MapT.Key);
        Assert.Equal(BootstrapTypeIds.Int, wt.MapT.Elem);
    }

    // ── Marshaler wire types ──────────────────────────────────────────────────

    [Fact]
    public void DecodeGobEncoderWireType_Time()
    {
        // time.Time implements GobEncoder → GobEncoderT (field 4)
        var bytes = BuildGobEncoderWireTypeBytes("Time", 76);
        var wt = Decode(bytes);

        Assert.Null(wt.StructT);
        Assert.Null(wt.BinaryMarshalerT);
        Assert.NotNull(wt.GobEncoderT);
        Assert.Equal("Time", wt.GobEncoderT!.Common.Name);
        Assert.Equal(76, wt.GobEncoderT.Common.Id);
    }

    [Fact]
    public void DecodeGobEncoderWireType_FromActualTestdata()
    {
        // scalar_time.gob: WireType bytes after typeId
        // (05=GobEncoderT delta, 01=CommonType delta, 01→Name, 04→len, "Time", 01→Id, ff98→152→76, 00, 00)
        byte[] wireBytes = [0x05, 0x01, 0x01, 0x04, 0x54, 0x69, 0x6d, 0x65,
                            0x01, 0xff, 0x98, 0x00, 0x00, 0x00];
        var wt = Decode(wireBytes);

        Assert.NotNull(wt.GobEncoderT);
        Assert.Equal("Time", wt.GobEncoderT!.Common.Name);
        Assert.Equal(76, wt.GobEncoderT.Common.Id);
    }

    [Fact]
    public void DecodeBinaryMarshalerWireType_UUID()
    {
        var bytes = BuildBinaryMarshalerWireTypeBytes("UUID", 71);
        var wt = Decode(bytes);

        Assert.Null(wt.StructT);
        Assert.Null(wt.GobEncoderT);
        Assert.NotNull(wt.BinaryMarshalerT);
        Assert.Equal("UUID", wt.BinaryMarshalerT!.Common.Name);
        Assert.Equal(71, wt.BinaryMarshalerT.Common.Id);
    }

    // ── Value equality from record types ─────────────────────────────────────

    [Fact]
    public void WireType_RecordEquality_Works()
    {
        var ct1 = new CommonType("Point", 65);
        var ct2 = new CommonType("Point", 65);
        Assert.Equal(ct1, ct2);

        var ct3 = new CommonType("Point", 66);
        Assert.NotEqual(ct1, ct3);
    }
}
