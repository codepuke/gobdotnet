using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GobDotNet;

internal record CollectionKey(string Kind, int Elem, int Key = 0, int Len = 0);

public sealed class GobEncoder
{
    private readonly Stream _stream;
    // What the current Encode call writes, staged until it succeeds: a call that
    // throws leaves the stream untouched (see Run).
    private readonly MemoryStream _staged = new();
    private readonly GobWriter _writer;
    // Struct type IDs by representative schema (see Representative), and the struct
    // definitions being built.
    private readonly Dictionary<GobSchema, int> _schemaRegistry = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<GobSchema> _structsInProgress = new(ReferenceEqualityComparer.Instance);
    // Each schema seen, mapped to its representative: a cache, emptied when it grows
    // past MaxRepresentativeCache, so schemas built for one call each do not pile up.
    // And the representatives, by name and field count.
    private readonly Dictionary<GobSchema, GobSchema> _representativeOf = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Name, int Count), List<GobSchema>> _representatives = new();
    private const int MaxRepresentativeCache = 4096;
    private readonly Dictionary<CollectionKey, int> _collectionRegistry = new();
    // Collection descriptors that contain themselves, by reference, and the collections
    // whose element types are being resolved (see EnsureSliceTypeDef).
    private readonly Dictionary<GobFieldType, int> _cyclicCollections = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<GobFieldType> _collectionsInProgress = new(ReferenceEqualityComparer.Instance);
    // Struct keys and collections given a type ID ahead of their definition, which is
    // still to be written.
    private readonly HashSet<object> _reserved = new();
    // How to undo each registry entry the current Encode call added, so a call that
    // throws leaves every type it defined unsent.
    private readonly List<Action> _undo = new();
    private readonly Dictionary<(string Name, string Kind), int> _marshalerRegistry = new();
    // The Go name a struct goes into an interface under, by its schema's representative.
    private readonly Dictionary<GobSchema, string> _interfaceNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, IGobCodec> _codecs;
    private int _nextId = BootstrapTypeIds.FirstUserId;
    // Levels of the value and type definitions being written, counted as the decoder
    // counts them (see EnterNesting).
    private int _depth;
    private readonly object _lock = new();

    // Where type definitions go while an interface's concrete type is being defined,
    // as in encoding/gob: each one is appended to the buffer holding the interface
    // value (_defTarget), and that buffer is then flushed into _sink. At the top
    // level _sink is the stream, so a definition ends the current message and the
    // value continues in the next; inside another interface's concrete value, _sink is
    // the buffer holding that interface, so the flush becomes a delimited chunk.
    // _defTarget is null outside interface values: definitions then go to the stream
    // as messages of their own, ahead of the value message.
    private GobWriter? _defTarget;
    private GobWriter _sink;

    public GobEncoder(Stream stream, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _stream = stream;
        _writer = new GobWriter(_staged);
        _sink = _writer;
        _codecs = [];
        if (codecs != null)
        {
            foreach (var (typeName, codec) in codecs)
                _codecs[typeName] = MarshalerKinds.CheckCodec(codec, nameof(codecs));
        }
    }

    /// <summary>
    /// Writes <paramref name="value"/> as a top-level value of the Go type its C# type
    /// maps to: <typeparamref name="T"/>'s, or the value's own type when
    /// <typeparamref name="T"/> is <c>object</c>, an interface or an abstract class. A
    /// <see cref="TimeSpan"/> is a <c>time.Duration</c>, a nullable with a value its
    /// value, and a null <c>object</c> Go's top-level nil interface. A null of any other
    /// type throws <see cref="GobEncodeException"/>, as does a type with no Go mapping
    /// (give its type with <see cref="Encode(object?, GobFieldType)"/>).
    /// </summary>
    public void Encode<T>(T value) => Run(() => EncodeTopLevel(value, typeof(T)));

    public void Encode(IDictionary<string, object?> value, GobSchema schema)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(schema);
        Run(() => EncodeStructValue(schema, value));
    }

    /// <summary>
    /// Writes <paramref name="value"/> as a top-level value of the Go type
    /// <paramref name="type"/> describes: a scalar, a <see cref="GobFieldType.SliceOf(GobFieldType)"/>,
    /// <see cref="GobFieldType.ArrayOf(GobFieldType, int)"/> or
    /// <see cref="GobFieldType.MapOf(GobFieldType, GobFieldType)"/>, a
    /// <see cref="GobFieldType.StructOf"/>, a marshaler or semantic type, or
    /// <see cref="GobFieldType.Interface"/> for a top-level interface value. This is
    /// how a value whose C# type does not say which Go type it is goes out: a decoded
    /// top-level Go array (an <c>object?[]</c>), say, as
    /// <c>Encode(arr, GobFieldType.ArrayOf(GobFieldType.Int, 3))</c>, or a decoded
    /// <c>List&lt;object?&gt;</c> as <c>Encode(list, GobFieldType.SliceOf(GobFieldType.Int))</c>.
    /// A struct's value is a <see cref="GobObject"/>, an
    /// <see cref="IDictionary{TKey, TValue}"/> of fields or a <c>[GobStruct]</c>
    /// instance; every other value goes in the singleton wrapper, as Go writes it.
    /// </summary>
    public void Encode(object? value, GobFieldType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Run(() =>
        {
            switch (type)
            {
                case PrimitiveType { BootstrapId: BootstrapTypeIds.Interface }:
                    EncodeTopLevelInterface(value);
                    break;
                case StructType st:
                    if (value is GobInterface iface)
                        throw new GobEncodeException(
                            $"The GobInterface {iface.GoName} is an interface value: encode it with " +
                            "GobFieldType.Interface, or on its own.");
                    EncodeStructValue(st.Schema, value);
                    break;
                default:
                    EncodeTyped(value, type);
                    break;
            }
        });
    }

    /// <summary>
    /// Runs one Encode call under the lock, all or nothing. Everything the call writes,
    /// type definitions and the value, is staged and goes to the stream only when the
    /// call succeeds. A call that throws (a value of the wrong type, a codec's error, a
    /// stream that fails) undoes every registry entry it added and gives back the type
    /// IDs it took, so the encoder is as it was before the call: a type it defined
    /// counts as unsent, and the next value that needs it defines it.
    /// </summary>
    private void Run(Action encode)
    {
        lock (_lock)
        {
            int nextId = _nextId;
            try
            {
                encode();
                _stream.Write(_staged.GetBuffer(), 0, (int)_staged.Length);
            }
            catch
            {
                for (int i = _undo.Count - 1; i >= 0; i--) _undo[i]();
                _nextId = nextId;
                throw;
            }
            finally
            {
                _undo.Clear();
                _reserved.Clear();
                _structsInProgress.Clear();
                _collectionsInProgress.Clear();
                _defTarget = null;
                _sink = _writer;
                _depth = 0;
                _staged.SetLength(0);
                // Keep a large value's buffer no longer than the call that needed it.
                if (_staged.Capacity > 1 << 20) _staged.Capacity = 0;
            }
        }
    }

    // Encoding recurses once per level of the value and of its types' definitions; a
    // StackOverflowException cannot be caught, so refuse a value or type nested too
    // deeply for this thread's stack.
    private static void EnsureStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new GobEncodeException(
                "Value is nested too deeply to encode: this thread's stack ran out. Encode on a " +
                "thread created with a larger stack, such as new Thread(work, maxStackSize: 16 * 1024 * 1024).");
    }

    /// <summary>
    /// Enters a level, as the decoder does, so the encoder writes nothing its decoder
    /// refuses: each interface value and each struct, slice, array or map inside a value
    /// is a level (a top-level struct, and a struct that is an interface's concrete
    /// value, are not), and so is each struct or collection type whose definition is
    /// being built. Past <see cref="GobDecoder.MaxDepth"/> levels, or when the stack
    /// runs low, it throws. The matching decrement needs no finally block: an exception
    /// abandons the call, and <see cref="Run"/> resets the count.
    /// </summary>
    private void EnterNesting()
    {
        if (++_depth > GobDecoder.MaxDepth)
            throw new GobEncodeException(
                $"Value nests deeper than the maximum depth a GobDecoder accepts ({GobDecoder.MaxDepth} levels " +
                "of interfaces, structs, slices, arrays and maps, counting the type definitions it needs).");
        EnsureStack();
    }

    /// <summary>
    /// Names the Go type a struct goes into an interface under. Go's decoder finds an
    /// interface's concrete type by the name it was registered under in Go, which for
    /// <c>gob.Register(Point{})</c> is the package-qualified <c>main.Point</c>; the
    /// encoder otherwise sends the schema's own name (<c>Point</c>), which a Go reader
    /// must register with <c>gob.RegisterName("Point", Point{})</c>. The registration
    /// applies to every struct whose schema has the same definition as
    /// <paramref name="schema"/> (the same name, and the same fields in the same order):
    /// a <c>[GobStruct]</c> value or a <see cref="GobObject"/> alike. So
    /// <c>a.Point</c> and <c>b.Point</c>, two schemas named <c>Point</c> with other
    /// fields, register under two names; two schemas with one definition are one type to
    /// the encoder, and take the name registered last. A <see cref="GobObject"/> that
    /// carries its own <see cref="GobObject.GoName"/> keeps it, and a
    /// <see cref="GobInterface"/> names its type itself.
    /// </summary>
    public void Register(string goName, GobSchema schema)
    {
        ArgumentNullException.ThrowIfNull(goName);
        ArgumentNullException.ThrowIfNull(schema);
        if (goName.Length == 0)
            throw new ArgumentException("An interface value's Go name cannot be empty: that is a nil interface.", nameof(goName));
        if (InterfaceNames.TooLong(goName) is { } tooLong)
            throw new ArgumentException(tooLong, nameof(goName));
        lock (_lock) _interfaceNames[Representative(schema)] = goName;
    }

    /// <summary>
    /// Encodes values of the Go marshaler type named <paramref name="typeName"/> on the
    /// wire with <paramref name="codec"/>, as a codec passed to the constructor does.
    /// </summary>
    public void RegisterCodec<T>(string typeName, IGobCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        MarshalerKinds.CheckCodec(codec, nameof(codec));
        lock (_lock) _codecs[typeName] = codec;
    }

    // ── Top-level dispatch ────────────────────────────────────────────────────

    /// <summary>
    /// Writes a top-level value of a C# type: <paramref name="declaredType"/> is the
    /// <c>T</c> of <see cref="Encode{T}(T)"/>. When it says nothing of the value
    /// (<c>object</c>, an interface or an abstract class) the value's own type decides,
    /// so a value held as <c>object</c> goes out as itself. A null <c>object</c> is Go's
    /// top-level nil interface, as <c>Encode(&amp;x)</c> with <c>x</c> a nil <c>any</c>
    /// writes it; a null of any other type cannot be a top-level gob value.
    /// </summary>
    private void EncodeTopLevel(object? value, Type declaredType)
    {
        if (value is null)
        {
            if (declaredType == typeof(object))
            {
                EncodeTopLevelInterface(null);
                return;
            }
            throw new GobEncodeException(
                $"Cannot encode a null {Poco.Describe(declaredType)}: a top-level gob value cannot be nil. Only a " +
                "null object goes out, as Go's top-level nil interface.");
        }
        var type = declaredType == typeof(object) || declaredType.IsInterface || declaredType.IsAbstract
            ? value.GetType()
            : Nullable.GetUnderlyingType(declaredType) ?? declaredType;

        // A top-level interface value, as Go's Encode(&x) with x any: the interface
        // type's ID, the singleton wrapper, then the interface value itself.
        if (value is GobInterface or GobNil)
        {
            EncodeTopLevelInterface(value is GobNil ? null : value);
            return;
        }

        // GobObject carries its schema.
        if (value is GobObject go)
        {
            EncodeStructValue(go.Schema, go);
            return;
        }

        // Marshaled bytes carry their type's name and kind, and go out verbatim.
        if (value is GobEncoded encoded)
        {
            EncodeMarshalerTopLevel(new MarshalerFieldType(encoded.TypeName, encoded.Kind), encoded);
            return;
        }

        // By the Go type its C# type maps to, as a field of that type would be: a
        // scalar, TimeSpan (a time.Duration), a codec type, a collection, or a
        // [GobStruct] type (source-generated, or read by reflection).
        GobFieldType? ft = null;
        try { ft = GobFieldTypeHelper.FromCSharpType(type); }
        catch (GobEncodeException ex) when (!GobReflection.IsDisabledError(ex)) { }
        if (ft is StructType st)
        {
            EncodeStructValue(st.Schema, value);
            return;
        }
        if (ft is null or PrimitiveType { BootstrapId: BootstrapTypeIds.Interface })
            throw new GobEncodeException(
                $"Cannot encode a {Poco.Describe(type)} as a top-level gob value: gobdotnet maps no Go type to it. " +
                "For a sequence or a map of another type, give its Go type, as in Encode(value, " +
                "GobFieldType.SliceOf(GobFieldType.Int)); for a struct, use a GobObject, a GobSchema or a " +
                "[GobStruct] type.");
        EncodeTyped(value, ft);
    }

    /// <summary>A top-level value of a Go type that is not an interface: its type ID, the singleton wrapper, the value.</summary>
    private void EncodeTyped(object? value, GobFieldType type)
    {
        int typeId = GetOrAllocateTypeId(type);
        EmitValueMessage(typeId, w =>
        {
            w.WriteUInt(0); // singleton wrapper
            EncodeFieldValue(type, value, w);
        });
    }

    // A top-level interface value: the interface type's ID, the singleton wrapper, then
    // the interface value itself.
    private void EncodeTopLevelInterface(object? value) =>
        EmitValueMessage(BootstrapTypeIds.Interface, w =>
        {
            w.WriteUInt(0);
            EncodeFieldValue(GobFieldType.Interface, value, w);
        });

    private void EncodeMarshalerTopLevel(MarshalerFieldType mf, object? value)
    {
        int typeId = EnsureMarshalerTypeDef(mf.GoTypeName, mf.MarshalerKind);
        byte[] data = MarshalerBytes(mf, value);
        using var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteUInt(0); // singleton wrapper (same as other non-struct top-level values)
        w.WriteBytes(data);
        EmitValueMessage(typeId, ms.ToArray());
    }

    /// <summary>
    /// The marshaled bytes of a value of a marshaler type: a <see cref="GobEncoded"/>'s
    /// own bytes, verbatim, or else what the type's codec makes of the value.
    /// </summary>
    private byte[] MarshalerBytes(MarshalerFieldType mf, object? value)
    {
        if (value is GobEncoded encoded)
        {
            // Go's decoder accepts the bytes only into a type with the matching unmarshaler.
            if (encoded.Kind != mf.MarshalerKind)
                throw new GobEncodeException(
                    $"A GobEncoded of kind \"{encoded.Kind}\" cannot be written as marshaler type " +
                    $"'{mf.GoTypeName}', of kind \"{mf.MarshalerKind}\".");
            return encoded.Data;
        }
        if (!_codecs.TryGetValue(mf.GoTypeName, out var codec))
            throw new GobEncodeException($"No encoder codec registered for marshaler type '{mf.GoTypeName}'. " +
                $"Pass one to the encoder, such as {nameof(DefaultCodecs)}.{nameof(DefaultCodecs.All)} for Time and UUID.");
        if (codec.MarshalerType != mf.MarshalerKind)
            throw new GobEncodeException(
                $"The codec registered for '{mf.GoTypeName}' writes kind \"{codec.MarshalerType}\", but the " +
                $"field's marshaler type is of kind \"{mf.MarshalerKind}\".");
        if (!codec.ValueType.IsInstanceOfType(value))
            throw new GobEncodeException(
                $"The codec registered for '{mf.GoTypeName}' encodes {codec.ValueType.Name}, not " +
                $"{value?.GetType().Name ?? "null"}.");
        try
        {
            return codec.EncodeObject(value!);
        }
        catch (Exception ex) when (ex is not GobException and not OutOfMemoryException)
        {
            throw new GobEncodeException($"Codec for '{mf.GoTypeName}' could not encode the value: {ex.Message}", ex);
        }
    }

    // ── Struct encoding ───────────────────────────────────────────────────────

    private void EncodeStructValue(GobSchema schema, object? container)
    {
        int typeId = EnsureStructTypeDef(schema);
        EmitValueMessage(typeId, w => EncodeStructPayload(schema, container, w));
    }

    /// <summary>Reads a struct value's field by Go name: true when the container has it.</summary>
    private delegate bool FieldReader(string name, out object? value);

    /// <summary>
    /// How to read the fields of a value written as the struct <paramref name="schema"/>:
    /// a <see cref="GobObject"/> or <c>[GobStruct]</c> instance whose schema has the same
    /// definition, a dictionary with string keys, or null (every field zero).
    /// <paramref name="entries"/> is how many fields the container holds, so names the
    /// schema lacks can be found, or -1 for an instance, whose properties are its fields.
    /// </summary>
    private FieldReader StructReader(GobSchema schema, object? container, out int entries)
    {
        switch (container)
        {
            case null:
                entries = 0;
                return static (string _, out object? v) => { v = null; return false; };
            case GobObject go:
                if (!SameStructType(go.Schema, schema))
                    throw new GobEncodeException(
                        $"A Go struct {StructName(schema)} cannot be written from a GobObject of another struct type, " +
                        $"{StructName(go.Schema)}: its schema's definition (its name, or its fields in order) differs.");
                entries = go.Count;
                return go.TryGetValue;
            case IDictionary<string, object?> fields:
                entries = fields.Count;
                return fields.TryGetValue;
            case IDictionary dict:
                entries = dict.Count;
                return (string name, out object? v) =>
                {
                    bool has = dict.Contains(name);
                    v = has ? dict[name] : null;
                    return has;
                };
        }
        var type = container.GetType();
        if (GobGenerated.IsGobStruct(type))
        {
            if (!SameStructType(GobSchema.For(type), schema))
                throw new GobEncodeException(
                    $"A Go struct {StructName(schema)} cannot be written from a {Poco.Describe(type)}: its schema's " +
                    "definition (its name, or its fields in order) differs.");
            var read = Poco.GetterFor(container);
            entries = -1;
            return (string name, out object? v) => { v = read(name); return true; };
        }
        throw EncodeValues.Mismatch($"struct {StructName(schema)}",
            "a GobObject, a dictionary with string keys or a [GobStruct] instance", container);
    }

    private bool SameStructType(GobSchema a, GobSchema b) =>
        ReferenceEquals(a, b) || ReferenceEquals(Representative(a), Representative(b));

    private static string StructName(GobSchema schema) => schema.Name.Length == 0 ? "(unnamed)" : schema.Name;

    private void EncodeStructPayload(GobSchema schema, object? container, GobWriter writer)
    {
        EnsureStack();
        var read = StructReader(schema, container, out int entries);
        int found = 0;
        int prevFieldIndex = -1;
        for (int i = 0; i < schema.Fields.Count; i++)
        {
            var (name, fieldType) = schema.Fields[i];
            try
            {
                if (!ReadField(read, name, container, out object? value)) { }
                else found++;
                // A lazy sequence is enumerated once, here, so whether it is empty is known.
                if (fieldType is SliceType && value is IEnumerable sequence && value is not (ICollection or string))
                    value = sequence.Cast<object?>().ToList();

                if (IsZeroValue(fieldType, value)) continue;

                int delta = i - prevFieldIndex;
                writer.WriteUInt((ulong)delta);
                EncodeFieldValue(fieldType, value, writer);
                prevFieldIndex = i;
            }
            catch (GobEncodeException ex) when (ex.AddPath(EncodePathSegment.InField(schema.Name, name)))
            {
            }
        }
        if (entries >= 0 && found < entries)
            throw UnknownField(schema, container!);
        writer.WriteUInt(0); // struct terminator
    }

    /// <summary>Reads a field; an exception from user code (a property getter) is the encode error.</summary>
    private static bool ReadField(FieldReader read, string name, object? container, out object? value)
    {
        try
        {
            return read(name, out value);
        }
        catch (Exception ex) when (ex is not GobException and not OutOfMemoryException)
        {
            var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            throw new GobEncodeException(
                $"Reading the property of {EncodeValues.Describe(container)} threw {cause.GetType().Name}: {cause.Message}", cause);
        }
    }

    /// <summary>The error for a container that holds a name the struct has no field for.</summary>
    private static GobEncodeException UnknownField(GobSchema schema, object container)
    {
        var names = schema.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        IEnumerable keys = container switch
        {
            GobObject go => go.Keys,
            IDictionary<string, object?> fields => fields.Keys,
            IDictionary dict => dict.Keys,
            _ => Array.Empty<object>(),
        };
        foreach (object? key in keys)
        {
            if (key is not string name)
                return new GobEncodeException(
                    $"A {EncodeValues.Describe(container)} written as the Go struct {StructName(schema)} has the key " +
                    $"{key} ({EncodeValues.Describe(key)}): its keys must be the struct's field names.");
            if (!names.Contains(name))
                return new GobEncodeException(
                    $"The Go struct {StructName(schema)} has no field \"{name}\", but the " +
                    $"{EncodeValues.Describe(container)} written as it has that key. Remove the key, or add the field " +
                    "to the schema.");
        }
        return new GobEncodeException($"The {EncodeValues.Describe(container)} has names the Go struct {StructName(schema)} lacks.");
    }

    private void EncodeFieldValue(GobFieldType ft, object? value, GobWriter writer)
    {
        if (value is GobInterface iface && ft is not PrimitiveType { BootstrapId: BootstrapTypeIds.Interface })
            throw new GobEncodeException(
                $"The GobInterface {iface.GoName} can only be written where an interface value goes: " +
                "declare the field, element or key as GobFieldType.Interface.");

        if (ft is PrimitiveType p)
        {
            switch (p.BootstrapId)
            {
                case BootstrapTypeIds.Int:     writer.WriteInt(EncodeValues.ToInt64(value)); break;
                case BootstrapTypeIds.UInt:    writer.WriteUInt(EncodeValues.ToUInt64(value)); break;
                case BootstrapTypeIds.Bool:    writer.WriteBool(EncodeValues.ToBool(value)); break;
                case BootstrapTypeIds.Float:   writer.WriteFloat(EncodeValues.ToDouble(value)); break;
                case BootstrapTypeIds.Complex: writer.WriteComplex(EncodeValues.ToComplex(value)); break;
                case BootstrapTypeIds.String:  writer.WriteString(EncodeValues.ToText(value)); break;
                case BootstrapTypeIds.Bytes:   writer.WriteBytes(EncodeValues.ToBytes(value)); break;
                case BootstrapTypeIds.Interface:
                    EnterNesting();
                    EncodeInterfaceValue(value, writer);
                    _depth--;
                    break;
            }
            return;
        }

        if (ft is ISemanticGobFieldType semantic)
        {
            try
            {
                semantic.WriteValue(writer, value);
            }
            catch (Exception ex) when (ex is not GobException and not OutOfMemoryException)
            {
                throw new GobEncodeException(
                    $"The semantic type's conversion of {EncodeValues.Describe(value)} threw {ex.GetType().Name}: {ex.Message}", ex);
            }
            return;
        }

        if (ft is MarshalerFieldType mf)
        {
            writer.WriteBytes(MarshalerBytes(mf, value));
            return;
        }

        if (ft is StructType st)
        {
            EnterNesting();
            EncodeStructPayload(st.Schema, value, writer);
            _depth--;
            return;
        }

        if (ft is SliceType sl)
        {
            EnterNesting();
            EncodeSliceElements(sl.Elem, value, writer);
            _depth--;
            return;
        }

        if (ft is ArrayType ar)
        {
            EnterNesting();
            EncodeArrayElements(ar, value, writer);
            _depth--;
            return;
        }

        if (ft is MapType m)
        {
            EnterNesting();
            EncodeMapElements(m, value, writer);
            _depth--;
            return;
        }

        throw new GobEncodeException($"Cannot encode field type {ft.GetType().Name}.");
    }

    // ── Collections ───────────────────────────────────────────────────────────

    /// <summary>Writes a slice: null is an empty one, as Go writes a nil slice element.</summary>
    private void EncodeSliceElements(GobFieldType elemType, object? value, GobWriter writer)
    {
        EnsureStack();
        if (value is null)
        {
            writer.WriteUInt(0);
            return;
        }
        var items = EncodeValues.Elements(value, "slice");
        writer.WriteUInt((ulong)items.Count);
        EncodeElements(elemType, items, writer);
    }

    /// <summary>
    /// Writes a Go array, which has exactly its type's length wherever it appears: Go
    /// rejects any other count ("length mismatch in decodeArray"). A null array is
    /// omitted from a struct, like any zero field (an absent <c>*[N]T</c> in Go);
    /// anywhere else it is an error too.
    /// </summary>
    private void EncodeArrayElements(ArrayType ar, object? value, GobWriter writer)
    {
        EnsureStack();
        string kind = $"array of {ar.Length} elements";
        if (value is null)
            throw new GobEncodeException($"A Go {kind} cannot be written from null.");
        var items = EncodeValues.Elements(value, kind);
        if (items.Count != ar.Length)
            throw new GobEncodeException(
                $"A Go {kind} cannot be written from {items.Count} elements: its length is part of its type.");
        writer.WriteUInt((ulong)items.Count);
        EncodeElements(ar.Elem, items, writer);
    }

    private void EncodeElements(GobFieldType elemType, IList items, GobWriter writer)
    {
        for (int i = 0; i < items.Count; i++)
        {
            try
            {
                EncodeFieldValue(elemType, items[i], writer);
            }
            catch (GobEncodeException ex) when (ex.AddPath(EncodePathSegment.AtIndex(i)))
            {
            }
        }
    }

    /// <summary>Writes a map: any <see cref="IDictionary"/>; null is an empty one, as Go writes a nil map element.</summary>
    private void EncodeMapElements(MapType m, object? value, GobWriter writer)
    {
        EnsureStack();
        if (value is null)
        {
            writer.WriteUInt(0);
            return;
        }
        if (value is not IDictionary dict)
            throw EncodeValues.Mismatch("map", "an IDictionary", value);
        writer.WriteUInt((ulong)dict.Count);
        foreach (DictionaryEntry entry in dict)
        {
            try
            {
                EncodeFieldValue(m.Key, entry.Key, writer);
            }
            catch (GobEncodeException ex) when (ex.AddPath(EncodePathSegment.AtKey(entry.Key)))
            {
            }
            try
            {
                EncodeFieldValue(m.Value, entry.Value, writer);
            }
            catch (GobEncodeException ex) when (ex.AddPath(EncodePathSegment.AtValue(entry.Key)))
            {
            }
        }
    }

    // ── Interface values ──────────────────────────────────────────────────────

    /// <summary>
    /// Writes an interface value the way encoding/gob's encodeInterface does: the
    /// concrete type's registered name (empty for nil), the definitions of any types the
    /// stream has not seen yet, the concrete type ID, then the concrete value as a
    /// delimited chunk. Each definition flushes the buffer holding this interface (see
    /// <see cref="_defTarget"/>), and a definition needed inside the concrete value
    /// flushes that value's buffer into this one, so the byte count after the type ID
    /// covers only the value's first chunk, as Go's does.
    /// </summary>
    private void EncodeInterfaceValue(object? value, GobWriter writer)
    {
        if (value is null or GobNil)
        {
            writer.WriteUInt(0); // nil interface: empty name
            return;
        }

        string goName;
        GobFieldType type;
        object? concrete = value;

        if (value is GobInterface iface)
        {
            goName = iface.GoName;
            type = iface.Type;
            concrete = iface.Value;
        }
        else if (value is GobObject go)
        {
            // The name it was decoded under, else the registered one, else its own.
            goName = go.GoName ?? _interfaceNames.GetValueOrDefault(Representative(go.Schema)) ?? go.GobType;
            type = GobFieldType.StructOf(go.Schema);
        }
        else
        {
            if (!GobGenerated.IsGobStruct(value.GetType()))
                throw new GobEncodeException(
                    $"Interface value type {value.GetType().Name} has no [GobStruct] attribute. Wrap a " +
                    $"value of any other type in a {nameof(GobInterface)}, which names its Go type.");
            var schema = GobSchema.For(value.GetType());
            goName = _interfaceNames.GetValueOrDefault(Representative(schema)) ?? schema.Name;
            type = GobFieldType.StructOf(schema);
        }

        // An empty name on the wire is a nil interface: an unnamed struct (a
        // [GobStruct("")] type, or one Go sent unnamed as a map key or value) has none.
        if (goName.Length == 0)
            throw new GobEncodeException(
                "A struct whose schema has no name cannot go into an interface: Go finds an interface's concrete " +
                "type by name, and an empty one is a nil interface. Name it with GobEncoder.Register(goName, schema), " +
                $"or wrap the value in a {nameof(GobInterface)}, which names its type.");
        if (InterfaceNames.TooLong(goName) is { } tooLong)
            throw new GobEncodeException(tooLong);
        writer.WriteString(goName);

        var savedTarget = _defTarget;
        _defTarget = writer;
        int typeId = GetOrAllocateTypeId(type);
        _defTarget = savedTarget;

        writer.WriteInt(typeId);

        var data = new MemoryStream();
        var dataWriter = new GobWriter(data);
        var savedSink = _sink;
        _sink = writer;
        if (type is StructType st)
            EncodeStructPayload(st.Schema, concrete, dataWriter); // structs need no singleton wrapper
        else
        {
            dataWriter.WriteUInt(0); // singleton wrapper
            EncodeFieldValue(type, concrete, dataWriter);
        }
        _sink = savedSink;

        FlushChunk(data, writer);
    }

    // ── Type ID allocation ────────────────────────────────────────────────────

    private int GetOrAllocateTypeId(GobFieldType ft)
    {
        if (ft is PrimitiveType p) return p.BootstrapId;
        if (ft is ISemanticGobFieldType s) return s.WireBootstrapId;
        if (ft is MarshalerFieldType mf) return EnsureMarshalerTypeDef(mf.GoTypeName, mf.MarshalerKind);
        if (ft is StructType st) return EnsureStructTypeDef(st.Schema);
        if (ft is SliceType sl) return EnsureSliceTypeDef(sl);
        if (ft is ArrayType ar) return EnsureArrayTypeDef(ar);
        if (ft is MapType m) return EnsureMapTypeDef(m);
        throw new GobEncodeException($"Cannot determine type ID for {ft.GetType().Name}.");
    }

    /// <summary>
    /// The schema that stands for <paramref name="schema"/>'s struct type in this stream:
    /// the first schema seen whose definition is identical (see
    /// <see cref="SchemaDefinitions.Same(GobSchema, GobSchema)"/>), else
    /// <paramref name="schema"/> itself. Two schemas share a type ID exactly when they
    /// share a representative. gob sends only a struct type's bare name, so Go's
    /// <c>a.Point</c> and <c>b.Point</c> both arrive as <c>Point</c>, and a stream Go
    /// writes can hold several unnamed struct types: a name alone does not identify a
    /// type. Nor does a schema object, since two can describe one Go type (one built per
    /// call, a decoded schema beside a hand-built one), and Go refuses a field that
    /// reaches one Go type through two type IDs. One type ID for two Go types with one
    /// definition is fine: Go matches struct fields by name. (A reference-keyed cache,
    /// not a ConditionalWeakTable: its dependent handles made a one-shot Gob.Encode of a
    /// struct twice as slow.)
    /// </summary>
    private GobSchema Representative(GobSchema schema)
    {
        if (_representativeOf.TryGetValue(schema, out var known)) return known;
        var key = (schema.Name, schema.Fields.Count);
        if (!_representatives.TryGetValue(key, out var candidates))
            _representatives[key] = candidates = [];
        var representative = candidates.Find(c => SchemaDefinitions.Same(c, schema));
        if (representative is null)
        {
            representative = schema;
            candidates.Add(schema);
        }
        if (_representativeOf.Count >= MaxRepresentativeCache) _representativeOf.Clear();
        _representativeOf[schema] = representative;
        return representative;
    }

    private int EnsureStructTypeDef(GobSchema schema)
    {
        schema = Representative(schema);
        if (_schemaRegistry.TryGetValue(schema, out int existing)) return existing;

        if (!_structsInProgress.Add(schema))
        {
            // A field leads back to this struct, as in Go's type Node struct { Next *Node }
            // (a decoded GobObject's schema refers to itself). Allocate its ID now so the
            // field can name it; the definition follows once every field type is known,
            // still ahead of any value. Non-recursive types keep children-first IDs.
            int reserved = _nextId++;
            _schemaRegistry[schema] = reserved;
            _undo.Add(() => _schemaRegistry.Remove(schema));
            _reserved.Add(schema);
            return reserved;
        }

        // Allocate field type IDs first (dependency ordering). A plain loop: no
        // enumerator to dispose at every level when a deep chain runs out of stack.
        EnterNesting();
        var fieldIds = new int[schema.Fields.Count];
        for (int i = 0; i < fieldIds.Length; i++)
            fieldIds[i] = GetOrAllocateTypeId(schema.Fields[i].Type);
        _depth--;
        _structsInProgress.Remove(schema);
        _reserved.Remove(schema);

        if (!_schemaRegistry.TryGetValue(schema, out int typeId))
        {
            typeId = _nextId++;
            _schemaRegistry[schema] = typeId;
            _undo.Add(() => _schemaRegistry.Remove(schema));
        }

        var wireFields = schema.Fields.Select((f, i) => new FieldWireType(f.Name, fieldIds[i])).ToList();
        var wt = new WireType(StructT: new StructWireType(new CommonType(schema.Name, typeId), wireFields));
        EmitTypeDefMessage(typeId, wt);

        return typeId;
    }

    // Collection types are identified by their structure (the kind and the element,
    // key and value type IDs), so two descriptors of []int share a type ID. A
    // collection that contains itself (Go's type S []S, built with
    // GobFieldType.SliceOf(() => S)) has no structure to compute before its own ID:
    // working out its element type ID leads back to it. Like a recursive struct, it gets
    // its ID when the walk meets it again while still resolving it, and is identified by
    // reference from then on. Every other collection keeps children-first IDs.

    private int EnsureSliceTypeDef(SliceType sl)
    {
        if (_cyclicCollections.TryGetValue(sl, out int cyclic)) return cyclic;
        if (!_collectionsInProgress.Add(sl)) return ReserveCyclic(sl);
        EnterNesting();
        int elemId = GetOrAllocateTypeId(sl.Elem);
        _depth--;
        _collectionsInProgress.Remove(sl);
        return DefineCollection(sl, new CollectionKey("slice", elemId),
            id => new WireType(SliceT: new SliceWireType(new CommonType("", id), elemId)));
    }

    private int EnsureArrayTypeDef(ArrayType ar)
    {
        if (_cyclicCollections.TryGetValue(ar, out int cyclic)) return cyclic;
        if (!_collectionsInProgress.Add(ar)) return ReserveCyclic(ar);
        EnterNesting();
        int elemId = GetOrAllocateTypeId(ar.Elem);
        _depth--;
        _collectionsInProgress.Remove(ar);
        return DefineCollection(ar, new CollectionKey("array", elemId, Len: ar.Length),
            id => new WireType(ArrayT: new ArrayWireType(new CommonType("", id), elemId, ar.Length)));
    }

    private int EnsureMapTypeDef(MapType m)
    {
        if (_cyclicCollections.TryGetValue(m, out int cyclic)) return cyclic;
        if (!_collectionsInProgress.Add(m)) return ReserveCyclic(m);
        EnterNesting();
        int keyId = GetOrAllocateTypeId(m.Key);
        int elemId = GetOrAllocateTypeId(m.Value);
        _depth--;
        _collectionsInProgress.Remove(m);
        return DefineCollection(m, new CollectionKey("map", elemId, keyId),
            id => new WireType(MapT: new MapWireType(new CommonType("", id), keyId, elemId)));
    }

    // The walk met a collection again while resolving its own element: give it its ID
    // now, so the element's definition can name it.
    private int ReserveCyclic(GobFieldType collection)
    {
        int id = _nextId++;
        _cyclicCollections[collection] = id;
        _undo.Add(() => _cyclicCollections.Remove(collection));
        _reserved.Add(collection);
        return id;
    }

    private int DefineCollection(GobFieldType collection, CollectionKey key, Func<int, WireType> wireType)
    {
        if (_reserved.Remove(collection))
        {
            int reserved = _cyclicCollections[collection];
            if (_collectionRegistry.TryAdd(key, reserved))
                _undo.Add(() => _collectionRegistry.Remove(key));
            EmitTypeDefMessage(reserved, wireType(reserved));
            return reserved;
        }
        if (_collectionRegistry.TryGetValue(key, out int existing)) return existing;

        int typeId = _nextId++;
        _collectionRegistry[key] = typeId;
        _undo.Add(() => _collectionRegistry.Remove(key));
        EmitTypeDefMessage(typeId, wireType(typeId));
        return typeId;
    }

    private int EnsureMarshalerTypeDef(string goTypeName, string marshalerKind)
    {
        if (_marshalerRegistry.TryGetValue((goTypeName, marshalerKind), out int existing)) return existing;
        if (!MarshalerKinds.IsValid(marshalerKind))
            throw new GobEncodeException($"Unknown marshaler kind '{marshalerKind}'.");

        int typeId = _nextId++;
        _marshalerRegistry[(goTypeName, marshalerKind)] = typeId;
        _undo.Add(() => _marshalerRegistry.Remove((goTypeName, marshalerKind)));

        var common = new CommonType(goTypeName, typeId);
        var wireType = marshalerKind switch
        {
            "gob"    => new WireType(GobEncoderT: new MarshalerWireType(common)),
            "binary" => new WireType(BinaryMarshalerT: new MarshalerWireType(common)),
            "text"   => new WireType(TextMarshalerT: new MarshalerWireType(common)),
            _ => throw new GobEncodeException($"Unknown marshaler kind '{marshalerKind}'.")
        };
        EmitTypeDefMessage(typeId, wireType);
        return typeId;
    }

    // ── Message framing ───────────────────────────────────────────────────────

    private void EmitTypeDefMessage(int typeId, WireType wt)
    {
        if (_defTarget is { } target)
        {
            // Defining an interface's concrete type mid-value: append the definition
            // to the buffer holding the interface and flush it (see _defTarget).
            target.WriteInt(-typeId);
            WireTypeEncoder.WriteWireType(target, wt);
            FlushChunk((MemoryStream)target.BaseStream, _sink);
            return;
        }

        using var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteInt(-typeId);
        WireTypeEncoder.WriteWireType(w, wt);
        EmitFramedBytes(ms.ToArray());
    }

    private void EmitValueMessage(int typeId, byte[] body) => EmitValueMessage(typeId, w => w.WriteRaw(body));

    /// <summary>
    /// Emits a value message. The body is written into a buffer that starts with the
    /// type ID, so an interface inside it can flush the buffer as a complete message.
    /// </summary>
    private void EmitValueMessage(int typeId, Action<GobWriter> writeBody)
    {
        using var ms = new MemoryStream();
        var w = new GobWriter(ms);
        w.WriteInt(typeId);
        writeBody(w);
        EmitFramedBytes(ms.ToArray());
    }

    /// <summary>Writes the buffer's contents to the sink as a uint byte count and the bytes, then empties it.</summary>
    private static void FlushChunk(MemoryStream buffer, GobWriter sink)
    {
        sink.WriteUInt((ulong)buffer.Length);
        sink.WriteRaw(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        buffer.SetLength(0);
    }

    private void EmitFramedBytes(byte[] payload)
    {
        _writer.WriteUInt((ulong)payload.Length);
        _writer.WriteRaw(payload);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool IsZeroValue(GobFieldType ft, object? value)
    {
        if (value is null or GobNil) return true;
        if (value is GobInterface) return false; // written, or rejected, by EncodeFieldValue
        // A value of a type the kind does not take is not zero: EncodeFieldValue rejects it.
        if (ft is PrimitiveType p) return EncodeValues.IsZero(p.BootstrapId, value);
        if (ft is ISemanticGobFieldType)
        {
            // Cheap check: Duration zero is TimeSpan.Zero
            if (value is TimeSpan ts) return ts == TimeSpan.Zero;
            return false;
        }
        if (ft is MarshalerFieldType) return false; // marshaler values are never zero unless null
        // As Go decides: a slice field is omitted when empty, and a map field only when
        // nil, since a receiver may write to an empty map and would panic on a nil one.
        if (ft is SliceType)  return value is ICollection { Count: 0 } and not IDictionary;
        if (ft is MapType)    return false;
        if (ft is ArrayType)  return false; // Go sends an array field even when all its elements are zero
        if (ft is StructType) return false; // structs are never zero
        return false;
    }
}

/// <summary>
/// Whether two struct schemas produce identical wire definitions: the same name (an
/// empty one included), the same field names in the same order, and field types that
/// are the same on the wire. Primitive types compare by type ID, semantic types by
/// their wire type, marshalers by name and kind, collections by kind, length and
/// element (key, value) types, and structs by this same rule. The comparison is
/// co-inductive: a pair already under comparison counts as the same, so recursive
/// types compare without end.
/// </summary>
internal static class SchemaDefinitions
{
    public static bool Same(GobSchema a, GobSchema b) =>
        Same(a, b, new HashSet<(object, object)>(PairComparer.Instance));

    private static bool Same(GobSchema a, GobSchema b, HashSet<(object, object)> assumed)
    {
        if (ReferenceEquals(a, b)) return true;
        if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal) || a.Fields.Count != b.Fields.Count)
            return false;
        if (!assumed.Add((a, b))) return true;
        EnsureStack();
        for (int i = 0; i < a.Fields.Count; i++)
        {
            if (!string.Equals(a.Fields[i].Name, b.Fields[i].Name, StringComparison.Ordinal)
                || !Same(a.Fields[i].Type, b.Fields[i].Type, assumed))
                return false;
        }
        return true;
    }

    private static bool Same(GobFieldType a, GobFieldType b, HashSet<(object, object)> assumed)
    {
        if (ReferenceEquals(a, b)) return true;
        switch (a, b)
        {
            case (StructType sa, StructType sb):
                return Same(sa.Schema, sb.Schema, assumed);
            case (MarshalerFieldType ma, MarshalerFieldType mb):
                return ma.GoTypeName == mb.GoTypeName && ma.MarshalerKind == mb.MarshalerKind;
            case (SliceType la, SliceType lb):
                return !assumed.Add((a, b)) || Same(la.Elem, lb.Elem, assumed);
            case (ArrayType aa, ArrayType ab):
                return aa.Length == ab.Length && (!assumed.Add((a, b)) || Same(aa.Elem, ab.Elem, assumed));
            case (MapType ma, MapType mb):
                return !assumed.Add((a, b)) || (Same(ma.Key, mb.Key, assumed) && Same(ma.Value, mb.Value, assumed));
        }
        return WireId(a) is int ia && WireId(b) is int ib && ia == ib;
    }

    private static int? WireId(GobFieldType t) => t switch
    {
        PrimitiveType p => p.BootstrapId,
        ISemanticGobFieldType s => s.WireBootstrapId,
        _ => null,
    };

    private static void EnsureStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new GobEncodeException(
                "Type is nested too deeply to encode: this thread's stack ran out. Encode on a " +
                "thread created with a larger stack, such as new Thread(work, maxStackSize: 16 * 1024 * 1024).");
    }

    // Pairs compare by reference: descriptors have no value equality of their own.
    private sealed class PairComparer : IEqualityComparer<(object, object)>
    {
        public static readonly PairComparer Instance = new();
        public bool Equals((object, object) x, (object, object) y) =>
            ReferenceEquals(x.Item1, y.Item1) && ReferenceEquals(x.Item2, y.Item2);
        public int GetHashCode((object, object) p) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(p.Item1), RuntimeHelpers.GetHashCode(p.Item2));
    }
}
