using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace GobDotNet;

public sealed class GobDecoder
{
    private readonly GobReader _reader;
    private readonly Dictionary<int, WireType?> _typeRegistry = new();
    private readonly Dictionary<string, Type> _typeMap = new();
    // Store codec decoders as delegates to avoid reflection on ReadOnlySpan<byte> methods.
    private readonly Dictionary<string, Func<byte[], object>> _codecDecoders;
    private readonly Queue<DeferredInterface> _pendingInterfaces = new();
    private readonly object _lock = new();

    // Placeholder for interface fields whose concrete value arrives in a subsequent top-level message.
    private sealed class DeferredInterface
    {
        public object? Value { get; set; }
    }

    public GobDecoder(Stream stream, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _reader = new GobReader(stream);
        _codecDecoders = [];
        if (codecs != null)
        {
            foreach (var kv in codecs)
                RegisterCodecInternal(kv.Key, kv.Value);
        }

        // Pre-register bootstrap types as null (null marks "known bootstrap, no WireType record").
        foreach (var id in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 16, 17, 18, 19, 20, 21, 22, 23 })
            _typeRegistry[id] = null;
    }

    public void Register<T>(string goTypeName) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(goTypeName);
        lock (_lock) _typeMap[goTypeName] = typeof(T);
    }

    public void RegisterCodec<T>(string typeName, IGobCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        ArgumentNullException.ThrowIfNull(codec);
        lock (_lock) _codecDecoders[typeName] = data => codec.Decode(data)!;
    }

    private void RegisterCodecInternal(string typeName, IGobCodec codec)
    {
        if (codec is ICodecObjectDecoder objectDecoder)
            _codecDecoders[typeName] = data => objectDecoder.DecodeObject(data) ?? new GobEncoded(typeName, data);
        else
            _codecDecoders[typeName] = data => new GobEncoded(typeName, data);
    }

    public object? Decode()
    {
        lock (_lock)
        {
            object? result = null;
            bool hasResult = false;

            while (true)
            {
                var msg = ReadNextMessage();
                if (msg.TypeId < 0)
                {
                    int id = -(int)msg.TypeId;
                    using var ms = new MemoryStream(msg.Payload);
                    _typeRegistry[id] = WireTypeDecoder.Decode(new GobReader(ms));
                    continue;
                }

                if (!hasResult)
                {
                    result = DecodeValue(msg.TypeId, msg.Payload);
                    hasResult = true;
                    if (_pendingInterfaces.Count == 0)
                        return result;
                }
                else
                {
                    // Deferred interface value: inner byte-count wrapper + concrete value.
                    using var ms = new MemoryStream(msg.Payload);
                    var rdr = new GobReader(ms);
                    ulong byteCount = rdr.ReadUInt();
                    byte[] body = rdr.ReadRaw((int)byteCount);
                    using var bodyMs = new MemoryStream(body);
                    _pendingInterfaces.Dequeue().Value = DecodeFieldValue((int)msg.TypeId, new GobReader(bodyMs));

                    if (_pendingInterfaces.Count == 0)
                        return SubstituteDeferreds(result);
                }
            }
        }
    }

    public T Decode<T>()
    {
        var value = Decode();
        if (value is T typed) return typed;
        throw new InvalidCastException(
            $"Decoded gob value of type {value?.GetType().Name ?? "null"} cannot be cast to {typeof(T).Name}.");
    }

    public bool TryDecode(out object? value)
    {
        try
        {
            value = Decode();
            return true;
        }
        catch (EndOfStreamException)
        {
            value = null;
            return false;
        }
    }

    public bool TryDecode<T>(out T value)
    {
        try
        {
            value = Decode<T>();
            return true;
        }
        catch (EndOfStreamException)
        {
            value = default!;
            return false;
        }
    }

    // ── Internal helpers ──────────────────────────────────────────────────────

    private (long TypeId, byte[] Payload) ReadNextMessage()
    {
        ulong byteCount = _reader.ReadUInt();
        byte[] payload = _reader.ReadRaw((int)byteCount);
        using var ms = new MemoryStream(payload);
        var msgReader = new GobReader(ms);
        long typeId = msgReader.ReadInt();
        byte[] body = ms.ToArray()[(int)ms.Position..];
        return (typeId, body);
    }

    private object? DecodeValue(long typeId, byte[] payload)
    {
        using var ms = new MemoryStream(payload);
        var reader = new GobReader(ms);

        // Bootstrap scalar types use singleton-wrapper: 0x00 + encoded value
        if (typeId == BootstrapTypeIds.Int)    { reader.ReadUInt(); return reader.ReadInt(); }
        if (typeId == BootstrapTypeIds.UInt)   { reader.ReadUInt(); return reader.ReadUInt(); }
        if (typeId == BootstrapTypeIds.Bool)   { reader.ReadUInt(); return reader.ReadBool(); }
        if (typeId == BootstrapTypeIds.Float)  { reader.ReadUInt(); return reader.ReadFloat(); }
        if (typeId == BootstrapTypeIds.Complex){ reader.ReadUInt(); return reader.ReadComplex(); }
        if (typeId == BootstrapTypeIds.String) { reader.ReadUInt(); return reader.ReadString(); }
        if (typeId == BootstrapTypeIds.Bytes)  { reader.ReadUInt(); return reader.ReadBytes(); }

        if (!_typeRegistry.TryGetValue((int)typeId, out var wireType) || wireType == null)
            throw new GobDecodeException($"Unknown type ID {typeId}.");

        if (wireType.StructT != null)
            return DecodeStructValue(wireType.StructT, reader);

        if (wireType.SliceT != null)
            return DecodeSliceValue(wireType.SliceT, reader);

        if (wireType.ArrayT != null)
            return DecodeArrayValue(wireType.ArrayT, reader);

        if (wireType.MapT != null)
            return DecodeMapValue(wireType.MapT, reader);

        if (wireType.GobEncoderT != null)
        {
            reader.ReadUInt(); // consume 0x00 singleton wrapper
            return DecodeMarshalerValue(wireType.GobEncoderT, reader);
        }

        if (wireType.BinaryMarshalerT != null)
        {
            reader.ReadUInt();
            return DecodeMarshalerValue(wireType.BinaryMarshalerT, reader);
        }

        if (wireType.TextMarshalerT != null)
        {
            reader.ReadUInt();
            return DecodeMarshalerValue(wireType.TextMarshalerT, reader);
        }

        throw new GobDecodeException($"Type ID {typeId} has an unrecognized wire type.");
    }

    private object DecodeStructValue(StructWireType wt, GobReader reader)
    {
        var schema = ReconstructSchema(wt);
        var fields = PrePopulateFields(schema);
        DecodeStructPayload(wt, reader, fields);

        string typeName = wt.Common.Name;
        if (_typeMap.TryGetValue(typeName, out var csType))
            return PopulatePoco(csType, schema, fields);

        return new GobObject(typeName, schema,
            fields.Select((v, i) => new KeyValuePair<string, object?>(schema.Fields[i].Name, v)));
    }

    private void DecodeStructPayload(StructWireType wt, GobReader reader, object?[] fields)
    {
        int prevIndex = -1;
        while (true)
        {
            ulong delta;
            try { delta = reader.ReadUInt(); }
            catch (EndOfStreamException) { break; } // body exhausted by interface field encoding
            if (delta == 0) break;

            int fieldIndex = prevIndex + (int)delta;
            prevIndex = fieldIndex;

            if (fieldIndex >= wt.Fields.Count)
                throw new GobDecodeException($"Field index {fieldIndex} out of range for {wt.Common.Name}.");

            var fieldDef = wt.Fields[fieldIndex];
            fields[fieldIndex] = DecodeFieldValue(fieldDef.Id, reader);
        }
    }

    private object? DecodeFieldValue(int typeId, GobReader reader)
    {
        if (typeId == BootstrapTypeIds.Int)     return reader.ReadInt();
        if (typeId == BootstrapTypeIds.UInt)    return reader.ReadUInt();
        if (typeId == BootstrapTypeIds.Bool)    return reader.ReadBool();
        if (typeId == BootstrapTypeIds.Float)   return reader.ReadFloat();
        if (typeId == BootstrapTypeIds.Complex) return reader.ReadComplex();
        if (typeId == BootstrapTypeIds.String)  return reader.ReadString();
        if (typeId == BootstrapTypeIds.Bytes)   return reader.ReadBytes();
        if (typeId == BootstrapTypeIds.Interface) return DecodeInterfaceValue(reader);

        if (!_typeRegistry.TryGetValue(typeId, out var wt) || wt == null)
            throw new GobDecodeException($"Unknown field type ID {typeId}.");

        if (wt.StructT != null)
        {
            // Nested struct: raw delta bytes, no byte-count prefix.
            var innerFields = PrePopulateFields(ReconstructSchema(wt.StructT));
            DecodeStructPayload(wt.StructT, reader, innerFields);
            var schema = ReconstructSchema(wt.StructT);
            if (_typeMap.TryGetValue(wt.StructT.Common.Name, out var csType))
                return PopulatePoco(csType, schema, innerFields);
            return new GobObject(wt.StructT.Common.Name, schema,
                innerFields.Select((v, i) => new KeyValuePair<string, object?>(schema.Fields[i].Name, v)));
        }

        if (wt.SliceT != null) return DecodeSliceElements(wt.SliceT.Elem, reader);
        if (wt.ArrayT != null) return DecodeArrayElements(wt.ArrayT.Elem, reader);
        if (wt.MapT != null)   return DecodeMapElements(wt.MapT, reader);

        if (wt.GobEncoderT != null)    return DecodeMarshalerValue(wt.GobEncoderT, reader);
        if (wt.BinaryMarshalerT != null) return DecodeMarshalerValue(wt.BinaryMarshalerT, reader);
        if (wt.TextMarshalerT != null) return DecodeMarshalerValue(wt.TextMarshalerT, reader);

        throw new GobDecodeException($"Field type ID {typeId} has an unrecognized wire type.");
    }

    private object? DecodeInterfaceValue(GobReader reader)
    {
        string typeName = reader.ReadString();
        if (typeName.Length == 0) return null;

        // Read inline type defs (negative type IDs) until a positive concrete type ID or body EOS.
        // Go uses two patterns:
        //   Inline:   [...inline defs...] positive-typeId uint-byteCount value-bytes  (all in body)
        //   Deferred: [...inline defs...] <EOS>  then a separate top-level message carries the value
        while (true)
        {
            long raw;
            try { raw = reader.ReadInt(); }
            catch (EndOfStreamException)
            {
                // Deferred pattern: concrete value arrives as a subsequent top-level message.
                var deferred = new DeferredInterface();
                _pendingInterfaces.Enqueue(deferred);
                return deferred;
            }

            if (raw < 0)
            {
                int defId = (int)-raw;
                _typeRegistry[defId] = WireTypeDecoder.Decode(reader);
            }
            else
            {
                // Inline pattern: byte-count wrapper + concrete value bytes follow in body.
                ulong byteCount = reader.ReadUInt();
                byte[] body = reader.ReadRaw((int)byteCount);
                using var ms = new MemoryStream(body);
                return DecodeFieldValue((int)raw, new GobReader(ms));
            }
        }
    }

    private object DecodeSliceValue(SliceWireType wt, GobReader reader)
    {
        // Top-level slice: singleton wrapper 0x00 precedes element count.
        reader.ReadUInt(); // consume the 0x00 singleton wrapper
        return DecodeSliceElements(wt.Elem, reader);
    }

    private object DecodeSliceElements(int elemTypeId, GobReader reader)
    {
        ulong count = reader.ReadUInt();
        var list = new List<object?>();
        for (ulong i = 0; i < count; i++)
            list.Add(DecodeFieldValue(elemTypeId, reader));
        return list;
    }

    private object DecodeArrayValue(ArrayWireType wt, GobReader reader)
    {
        reader.ReadUInt(); // singleton wrapper
        return DecodeArrayElements(wt.Elem, reader);
    }

    private object DecodeArrayElements(int elemTypeId, GobReader reader)
    {
        ulong count = reader.ReadUInt();
        var arr = new object?[count];
        for (ulong i = 0; i < count; i++)
            arr[i] = DecodeFieldValue(elemTypeId, reader);
        return arr;
    }

    private object DecodeMapValue(MapWireType wt, GobReader reader)
    {
        reader.ReadUInt(); // singleton wrapper
        return DecodeMapElements(wt, reader);
    }

    private object DecodeMapElements(MapWireType wt, GobReader reader)
    {
        ulong count = reader.ReadUInt();
        var dict = new Dictionary<object, object?>();
        for (ulong i = 0; i < count; i++)
        {
            var key = DecodeFieldValue(wt.Key, reader)!;
            var val = DecodeFieldValue(wt.Elem, reader);
            dict[key] = val;
        }
        return dict;
    }

    private object DecodeMarshalerValue(MarshalerWireType wt, GobReader reader)
    {
        byte[] data = reader.ReadBytes();
        string typeName = wt.Common.Name;

        if (_codecDecoders.TryGetValue(typeName, out var decode))
            return decode(data);

        return new GobEncoded(typeName, data);
    }

    // ── Deferred interface resolution ────────────────────────────────────────

    private static object? SubstituteDeferreds(object? value)
    {
        if (value is DeferredInterface d) return d.Value;
        if (value is GobObject obj)
        {
            var newFields = new List<KeyValuePair<string, object?>>(obj.Count);
            bool changed = false;
            foreach (var kv in obj)
            {
                var newVal = SubstituteDeferreds(kv.Value);
                newFields.Add(new KeyValuePair<string, object?>(kv.Key, newVal));
                if (!ReferenceEquals(newVal, kv.Value)) changed = true;
            }
            return changed ? new GobObject(obj.GobType, obj.Schema, newFields) : (object)obj;
        }
        if (value is List<object?> list)
        {
            for (int i = 0; i < list.Count; i++)
                list[i] = SubstituteDeferreds(list[i]);
        }
        else if (value is object?[] arr)
        {
            for (int i = 0; i < arr.Length; i++)
                arr[i] = SubstituteDeferreds(arr[i]);
        }
        else if (value is Dictionary<object, object?> dict)
        {
            foreach (var key in dict.Keys.ToList())
                dict[key] = SubstituteDeferreds(dict[key]);
        }
        return value;
    }

    // ── Schema reconstruction ─────────────────────────────────────────────────

    private GobSchema ReconstructSchema(StructWireType wt)
    {
        var fields = wt.Fields.Select(f =>
            (f.Name, ReconstructFieldType(f.Id))).ToArray();
        return new GobSchema(wt.Common.Name, fields);
    }

    private GobFieldType ReconstructFieldType(int typeId)
    {
        if (GobFieldType.IsBootstrap(typeId))
            return GobFieldType.FromBootstrapId(typeId);

        if (!_typeRegistry.TryGetValue(typeId, out var wt) || wt == null)
            return GobFieldType.Interface; // fallback

        if (wt.StructT != null) return GobFieldType.StructOf(ReconstructSchema(wt.StructT));
        if (wt.SliceT != null)  return GobFieldType.SliceOf(ReconstructFieldType(wt.SliceT.Elem));
        if (wt.ArrayT != null)  return GobFieldType.ArrayOf(ReconstructFieldType(wt.ArrayT.Elem), wt.ArrayT.Len);
        if (wt.MapT != null)    return GobFieldType.MapOf(ReconstructFieldType(wt.MapT.Key), ReconstructFieldType(wt.MapT.Elem));
        return GobFieldType.Bytes; // marshaler types
    }

    // ── POCO population ────────────────────────────────────────────────────────

    private static object?[] PrePopulateFields(GobSchema schema)
    {
        var result = new object?[schema.Fields.Count];
        for (int i = 0; i < schema.Fields.Count; i++)
            result[i] = ZeroValueOf(schema.Fields[i].Type);
        return result;
    }

    private static object? ZeroValueOf(GobFieldType type) => type switch
    {
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Bool => (object)false,
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Int => 0L,
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.UInt => 0UL,
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Float => 0.0,
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Complex => Complex.Zero,
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.String => "",
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Bytes => Array.Empty<byte>(),
        PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Interface => null,
        SliceType => new List<object?>(),
        ArrayType => Array.Empty<object?>(),
        MapType => new Dictionary<object, object?>(),
        _ => null
    };

    [UnconditionalSuppressMessage("Trimming", "IL2067",
        Justification = "Reflection fallback path. AOT users should use the source generator.")]
    private static object PopulatePoco(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor |
                                    DynamicallyAccessedMemberTypes.PublicProperties)]
        Type csType, GobSchema schema, object?[] fieldValues)
    {
        var instance = Activator.CreateInstance(csType)
            ?? throw new GobDecodeException($"Cannot create instance of {csType.Name}.");

        for (int i = 0; i < schema.Fields.Count; i++)
        {
            var (name, _) = schema.Fields[i];
            var prop = csType.GetProperty(name);
            if (prop == null || !prop.CanWrite) continue;
            var value = fieldValues[i];
            if (value != null)
            {
                try { prop.SetValue(instance, Convert.ChangeType(value, prop.PropertyType)); }
                catch { /* type mismatch — skip */ }
            }
        }

        return instance;
    }
}
