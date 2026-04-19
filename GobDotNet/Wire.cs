namespace GobDotNet;

internal static class BootstrapTypeIds
{
    public const int Bool = 1;
    public const int Int = 2;
    public const int UInt = 3;
    public const int Float = 4;
    public const int Bytes = 5;
    public const int String = 6;
    public const int Complex = 7;
    public const int Interface = 8;
    public const int WireType = 16;
    public const int ArrayType = 17;
    public const int CommonType = 18;
    public const int SliceType = 19;
    public const int StructType = 20;
    public const int FieldType = 21;
    public const int FieldTypeSlice = 22;
    public const int MapType = 23;
    public const int FirstUserId = 65;
}

internal record CommonType(string Name, int Id);
internal record FieldWireType(string Name, int Id);
internal record StructWireType(CommonType Common, IReadOnlyList<FieldWireType> Fields);
internal record SliceWireType(CommonType Common, int Elem);
internal record ArrayWireType(CommonType Common, int Elem, int Len);
internal record MapWireType(CommonType Common, int Key, int Elem);
internal record MarshalerWireType(CommonType Common);

internal sealed record WireType(
    ArrayWireType? ArrayT = null,
    SliceWireType? SliceT = null,
    StructWireType? StructT = null,
    MapWireType? MapT = null,
    MarshalerWireType? GobEncoderT = null,
    MarshalerWireType? BinaryMarshalerT = null,
    MarshalerWireType? TextMarshalerT = null);

internal static class WireTypeDecoder
{
    /// <summary>
    /// Decode a <see cref="WireType"/> from the reader using gob's delta-encoded struct protocol.
    /// The WireType struct has fields at delta positions 0–6 corresponding to the seven variants.
    /// </summary>
    public static WireType Decode(GobReader reader)
    {
        ArrayWireType? arrayT = null;
        SliceWireType? sliceT = null;
        StructWireType? structT = null;
        MapWireType? mapT = null;
        MarshalerWireType? gobEncoderT = null;
        MarshalerWireType? binaryMarshalerT = null;
        MarshalerWireType? textMarshalerT = null;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: arrayT = DecodeArrayWireType(reader); break;
                case 1: sliceT = DecodeSliceWireType(reader); break;
                case 2: structT = DecodeStructWireType(reader); break;
                case 3: mapT = DecodeMapWireType(reader); break;
                case 4: gobEncoderT = DecodeMarshalerWireType(reader); break;
                case 5: binaryMarshalerT = DecodeMarshalerWireType(reader); break;
                case 6: textMarshalerT = DecodeMarshalerWireType(reader); break;
                default:
                    throw new GobDecodeException($"Unknown WireType field index {fieldIndex}.");
            }
        }

        return new WireType(arrayT, sliceT, structT, mapT, gobEncoderT, binaryMarshalerT, textMarshalerT);
    }

    private static CommonType DecodeCommonType(GobReader reader)
    {
        string name = "";
        int id = 0;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: name = reader.ReadString(); break;
                case 1: id = (int)reader.ReadInt(); break;
                default: throw new GobDecodeException($"Unknown CommonType field {fieldIndex}.");
            }
        }

        return new CommonType(name, id);
    }

    private static ArrayWireType DecodeArrayWireType(GobReader reader)
    {
        var common = new CommonType("", 0);
        int elem = 0;
        int len = 0;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: elem = (int)reader.ReadInt(); break;
                case 2: len = (int)reader.ReadInt(); break;
                default: throw new GobDecodeException($"Unknown ArrayWireType field {fieldIndex}.");
            }
        }

        return new ArrayWireType(common, elem, len);
    }

    private static SliceWireType DecodeSliceWireType(GobReader reader)
    {
        var common = new CommonType("", 0);
        int elem = 0;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: elem = (int)reader.ReadInt(); break;
                default: throw new GobDecodeException($"Unknown SliceWireType field {fieldIndex}.");
            }
        }

        return new SliceWireType(common, elem);
    }

    private static StructWireType DecodeStructWireType(GobReader reader)
    {
        var common = new CommonType("", 0);
        var fields = new List<FieldWireType>();

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1:
                    // Field slice: uint count, then N FieldWireType structs.
                    ulong count = reader.ReadUInt();
                    for (ulong i = 0; i < count; i++)
                        fields.Add(DecodeFieldWireType(reader));
                    break;
                default: throw new GobDecodeException($"Unknown StructWireType field {fieldIndex}.");
            }
        }

        return new StructWireType(common, fields);
    }

    private static FieldWireType DecodeFieldWireType(GobReader reader)
    {
        string name = "";
        int id = 0;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: name = reader.ReadString(); break;
                case 1: id = (int)reader.ReadInt(); break;
                default: throw new GobDecodeException($"Unknown FieldWireType field {fieldIndex}.");
            }
        }

        return new FieldWireType(name, id);
    }

    private static MapWireType DecodeMapWireType(GobReader reader)
    {
        var common = new CommonType("", 0);
        int key = 0;
        int elem = 0;

        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: key = (int)reader.ReadInt(); break;
                case 2: elem = (int)reader.ReadInt(); break;
                default: throw new GobDecodeException($"Unknown MapWireType field {fieldIndex}.");
            }
        }

        return new MapWireType(common, key, elem);
    }

    private static MarshalerWireType DecodeMarshalerWireType(GobReader reader)
    {
        // gobEncoderType / binaryMarshalerType / textMarshalerType each have
        // embedded CommonType as field 0. Decode the outer struct's delta loop.
        var common = new CommonType("", 0);
        int prevIndex = -1;
        while (true)
        {
            ulong delta = reader.ReadUInt();
            if (delta == 0) break;
            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;
            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                default: throw new GobDecodeException($"Unknown MarshalerWireType field {fieldIndex}.");
            }
        }
        return new MarshalerWireType(common);
    }
}

internal static class WireTypeEncoder
{
    public static void WriteWireType(GobWriter w, WireType wt)
    {
        int prev = -1;
        if (wt.ArrayT         != null) { WriteFieldDelta(w, ref prev, 0); WriteArrayWireType(w, wt.ArrayT); }
        if (wt.SliceT         != null) { WriteFieldDelta(w, ref prev, 1); WriteSliceWireType(w, wt.SliceT); }
        if (wt.StructT        != null) { WriteFieldDelta(w, ref prev, 2); WriteStructWireType(w, wt.StructT); }
        if (wt.MapT           != null) { WriteFieldDelta(w, ref prev, 3); WriteMapWireType(w, wt.MapT); }
        if (wt.GobEncoderT    != null) { WriteFieldDelta(w, ref prev, 4); WriteMarshalerWireType(w, wt.GobEncoderT); }
        if (wt.BinaryMarshalerT != null) { WriteFieldDelta(w, ref prev, 5); WriteMarshalerWireType(w, wt.BinaryMarshalerT); }
        if (wt.TextMarshalerT != null) { WriteFieldDelta(w, ref prev, 6); WriteMarshalerWireType(w, wt.TextMarshalerT); }
        w.WriteUInt(0);
    }

    private static void WriteFieldDelta(GobWriter w, ref int prev, int idx)
    {
        w.WriteUInt((ulong)(idx - prev));
        prev = idx;
    }

    private static void WriteCommonType(GobWriter w, CommonType ct)
    {
        if (ct.Name.Length > 0)
        {
            w.WriteUInt(1); w.WriteString(ct.Name);
            w.WriteUInt(1);
        }
        else
        {
            // Empty name is the zero value — omit field 0, jump straight to field 1.
            // delta = 2 from prevIndex=-1.
            w.WriteUInt(2);
        }
        w.WriteInt(ct.Id);
        w.WriteUInt(0);
    }

    private static void WriteStructWireType(GobWriter w, StructWireType st)
    {
        w.WriteUInt(1); WriteCommonType(w, st.Common);
        w.WriteUInt(1); w.WriteUInt((ulong)st.Fields.Count);
        foreach (var f in st.Fields) WriteFieldWireType(w, f);
        w.WriteUInt(0);
    }

    private static void WriteFieldWireType(GobWriter w, FieldWireType f)
    {
        w.WriteUInt(1); w.WriteString(f.Name);
        w.WriteUInt(1); w.WriteInt(f.Id);
        w.WriteUInt(0);
    }

    private static void WriteSliceWireType(GobWriter w, SliceWireType st)
    {
        w.WriteUInt(1); WriteCommonType(w, st.Common);
        w.WriteUInt(1); w.WriteInt(st.Elem);
        w.WriteUInt(0);
    }

    private static void WriteArrayWireType(GobWriter w, ArrayWireType at)
    {
        w.WriteUInt(1); WriteCommonType(w, at.Common);
        w.WriteUInt(1); w.WriteInt(at.Elem);
        w.WriteUInt(1); w.WriteInt(at.Len);
        w.WriteUInt(0);
    }

    private static void WriteMapWireType(GobWriter w, MapWireType mt)
    {
        w.WriteUInt(1); WriteCommonType(w, mt.Common);
        w.WriteUInt(1); w.WriteInt(mt.Key);
        w.WriteUInt(1); w.WriteInt(mt.Elem);
        w.WriteUInt(0);
    }

    private static void WriteMarshalerWireType(GobWriter w, MarshalerWireType mt)
    {
        w.WriteUInt(1); WriteCommonType(w, mt.Common);
        w.WriteUInt(0);
    }
}
