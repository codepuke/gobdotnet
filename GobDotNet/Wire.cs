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
    // The first ID this encoder assigns. encoding/gob's firstUserId is 64, and Go's
    // first user type gets 64; any unused ID from 64 up is valid, and starting at 65
    // keeps this port's byte-level tests stable.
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
    /// Decode a <see cref="WireType"/> from the buffer using gob's delta-encoded struct protocol.
    /// The WireType struct has fields at delta positions 0–6 corresponding to the seven variants.
    /// Like encoding/gob's struct decoder, a struct ends at a zero delta or at the end of
    /// the message. Deltas that point past the last field, and type IDs outside int32 or
    /// not positive where a type is referenced, are corrupt and throw
    /// <see cref="GobDecodeException"/>.
    /// </summary>
    public static WireType Decode(GobBuffer reader)
    {
        ArrayWireType? arrayT = null;
        SliceWireType? sliceT = null;
        StructWireType? structT = null;
        MapWireType? mapT = null;
        MarshalerWireType? gobEncoderT = null;
        MarshalerWireType? binaryMarshalerT = null;
        MarshalerWireType? textMarshalerT = null;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 7, "WireType"))
        {
            switch (fieldIndex)
            {
                case 0: arrayT = DecodeArrayWireType(reader); break;
                case 1: sliceT = DecodeSliceWireType(reader); break;
                case 2: structT = DecodeStructWireType(reader); break;
                case 3: mapT = DecodeMapWireType(reader); break;
                case 4: gobEncoderT = DecodeMarshalerWireType(reader); break;
                case 5: binaryMarshalerT = DecodeMarshalerWireType(reader); break;
                case 6: textMarshalerT = DecodeMarshalerWireType(reader); break;
            }
        }

        return new WireType(arrayT, sliceT, structT, mapT, gobEncoderT, binaryMarshalerT, textMarshalerT);
    }

    /// <summary>
    /// Advances <paramref name="fieldIndex"/> to the next field present on the wire.
    /// Returns false at the struct's end: a zero delta, or the end of the message.
    /// The delta is checked against the fields left before it is added, so a huge
    /// delta cannot wrap around to a valid (or negative) index.
    /// </summary>
    internal static bool NextField(GobBuffer reader, ref int fieldIndex, int fieldCount, string typeName)
    {
        if (reader.IsEmpty) return false;
        ulong delta = reader.ReadUInt();
        if (delta == 0) return false;
        if (delta > (ulong)(fieldCount - 1 - fieldIndex))
            throw new GobDecodeException(
                $"Field delta {delta} after field {fieldIndex} is out of range for {typeName} ({fieldCount} fields).");
        fieldIndex += (int)delta;
        return true;
    }

    /// <summary>Reads the ID of a type a definition refers to: it must be positive.</summary>
    private static int ReadTypeReference(GobBuffer reader)
    {
        int id = reader.ReadTypeId();
        if (id <= 0)
            throw new GobDecodeException($"Type definition refers to invalid type ID {id}.");
        return id;
    }

    private static CommonType DecodeCommonType(GobBuffer reader)
    {
        string name = "";
        int id = 0;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 2, "CommonType"))
        {
            switch (fieldIndex)
            {
                case 0: name = reader.ReadString(); break;
                case 1: id = reader.ReadTypeId(); break;
            }
        }

        return new CommonType(name, id);
    }

    private static ArrayWireType DecodeArrayWireType(GobBuffer reader)
    {
        var common = new CommonType("", 0);
        int elem = 0;
        int len = 0;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 3, "ArrayType"))
        {
            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: elem = ReadTypeReference(reader); break;
                case 2:
                    long l = reader.ReadInt();
                    if (l is < 0 or > int.MaxValue)
                        throw new GobDecodeException($"Array length {l} is out of range.");
                    len = (int)l;
                    break;
            }
        }

        return new ArrayWireType(common, elem, len);
    }

    private static SliceWireType DecodeSliceWireType(GobBuffer reader)
    {
        var common = new CommonType("", 0);
        int elem = 0;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 2, "SliceType"))
        {
            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: elem = ReadTypeReference(reader); break;
            }
        }

        return new SliceWireType(common, elem);
    }

    private static StructWireType DecodeStructWireType(GobBuffer reader)
    {
        var common = new CommonType("", 0);
        var fields = new List<FieldWireType>();

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 2, "StructType"))
        {
            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1:
                    // Field slice: uint count, then N FieldWireType structs. Each takes at
                    // least one byte, so a count beyond the message is corrupt; the list
                    // grows as fields arrive rather than trusting the count.
                    ulong count = reader.ReadUInt();
                    if (count > (ulong)reader.Remaining)
                        throw new GobDecodeException(
                            $"Struct field count {count} overruns the {reader.Remaining} bytes left in the message.");
                    for (ulong i = 0; i < count; i++)
                        fields.Add(DecodeFieldWireType(reader));
                    break;
            }
        }

        return new StructWireType(common, fields);
    }

    private static FieldWireType DecodeFieldWireType(GobBuffer reader)
    {
        string name = "";
        int id = 0;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 2, "FieldType"))
        {
            switch (fieldIndex)
            {
                case 0: name = reader.ReadString(); break;
                case 1: id = ReadTypeReference(reader); break;
            }
        }

        return new FieldWireType(name, id);
    }

    private static MapWireType DecodeMapWireType(GobBuffer reader)
    {
        var common = new CommonType("", 0);
        int key = 0;
        int elem = 0;

        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 3, "MapType"))
        {
            switch (fieldIndex)
            {
                case 0: common = DecodeCommonType(reader); break;
                case 1: key = ReadTypeReference(reader); break;
                case 2: elem = ReadTypeReference(reader); break;
            }
        }

        return new MapWireType(common, key, elem);
    }

    private static MarshalerWireType DecodeMarshalerWireType(GobBuffer reader)
    {
        // gobEncoderType / binaryMarshalerType / textMarshalerType each have
        // embedded CommonType as field 0. Decode the outer struct's delta loop.
        var common = new CommonType("", 0);
        int fieldIndex = -1;
        while (NextField(reader, ref fieldIndex, 1, "MarshalerType"))
            common = DecodeCommonType(reader);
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
