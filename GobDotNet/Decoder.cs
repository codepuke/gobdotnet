using System.Numerics;
using System.Runtime.CompilerServices;

namespace GobDotNet;

public sealed class GobDecoder
{
    /// <summary>
    /// Deepest nesting of structs, slices, arrays, maps and interfaces a value may have.
    /// A self-referential type lets a hostile stream recurse once per input byte, and a
    /// stack overflow cannot be caught in .NET: it kills the process. Past this depth
    /// (or sooner, if the thread's stack runs low) decoding throws
    /// <see cref="GobDecodeException"/>. A level takes about 1 KiB of stack, so reaching
    /// this limit takes a thread with a stack of about 16 MiB.
    /// </summary>
    internal const int MaxDepth = 10_000;

    /// <summary>
    /// Largest message body accepted. encoding/gob's limit is 8 GiB on 64-bit platforms
    /// and 1 GiB on 32-bit ones; a .NET array tops out near 2 GiB, so this port uses 1 GiB.
    /// </summary>
    internal const int MaxMessageLength = 1 << 30;

    /// <summary>
    /// The floor of the zero-value budget: struct field slots a decoder may fill in
    /// before it has read any input. See <see cref="ZeroValueBudget"/>.
    /// </summary>
    public const long ZeroValueFloor = 1 << 20;

    /// <summary>The default <see cref="ZeroValueBudget"/>: 64 slots per byte of message body.</summary>
    public const long DefaultZeroValueBudget = 64;

    // encoding/gob caps an interface's concrete type name at 1024 bytes.
    private const int MaxInterfaceNameLength = InterfaceNames.MaxBytes;

    // encoding/gob's firstUserId: lower IDs are reserved for its bootstrap types.
    private const int FirstUserTypeId = 64;

    // A container's element count comes off the wire, so it pre-allocates at most this
    // many elements, and only from the per-value budget below; past either, it grows as
    // elements arrive.
    private const int MaxPreallocation = 1 << 16;

    private readonly GobReader _reader;
    // The body of the message being decoded, shared by every level of a value the way
    // encoding/gob shares its decoder buffer: an interface whose concrete type is new
    // to the stream continues in the next message, and the enclosing value carries on
    // from there.
    private readonly GobBuffer _buf = new();
    private readonly Dictionary<int, WireType?> _typeRegistry = new();
    private readonly Dictionary<int, GobSchema> _schemas = new();
    // Each type's descriptor, built once per type ID (see FieldTypeFor).
    private readonly Dictionary<int, GobFieldType> _descriptors = new();
    // Each struct type's zero value, built once per type.
    private readonly Dictionary<int, StructTemplate> _templates = new();
    // Types whose schema or field type is being built. Left non-empty only when an
    // exception abandoned a build, whose unfinished schemas are then discarded. (No
    // catch or finally blocks in the recursion: handling an exception at every level of
    // a deep recursion costs stack of its own.)
    private readonly HashSet<int> _typesInProgress = new();
    private readonly Dictionary<string, Type> _typeMap = new();
    // Codecs by wire name. Each applies only to values of its marshaler kind.
    private readonly Dictionary<string, IGobCodec> _codecs = new();
    private readonly object _lock = new();

    private int _depth;
    // A framing error: the decoder has lost its place in the stream, so every later
    // call reports it (see ReceiveMessage).
    private GobDecodeException? _framingError;
    // Elements the current value may still pre-allocate: one per byte of the messages it
    // has read. Every element takes at least one byte, so a genuine value never needs
    // more, and a forged count cannot allocate beyond the input, however deeply nested.
    private long _allocBudget;
    // Slots per byte of message body; long.MaxValue turns the check off.
    private readonly long _zeroValueRate = DefaultZeroValueBudget;
    // Struct field slots the decoder may still fill in, over its whole life.
    private long _zeroValueSlots = ZeroValueFloor;

    /// <summary>
    /// What to do with a string (a value, or a name in a type definition) that is not
    /// valid UTF-8, which a Go string may be: throw <see cref="GobDecodeException"/>
    /// (<see cref="GobStringErrors.Strict"/>, the default) or decode it with U+FFFD in
    /// place of each invalid sequence (<see cref="GobStringErrors.Replace"/>).
    /// </summary>
    public GobStringErrors StringErrors
    {
        get => _buf.StringErrors;
        init => _buf.StringErrors = Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown GobStringErrors value.");
    }

    /// <summary>
    /// The zero-value budget: how many struct field slots the decoder may fill in for
    /// each byte of message body it reads (the length prefixes do not count), on top
    /// of a floor of <see cref="ZeroValueFloor"/> (1,048,576). Every struct value
    /// decoded spends its declared field count, over the decoder's whole life, and a
    /// value that would overdraw the budget throws <see cref="GobDecodeException"/>.
    /// Go omits zero fields, so a struct value takes as little as one byte however many
    /// fields it declares, and each field still decodes to a value; without a budget, a
    /// small stream of wide, empty structs could decode to billions of zero values.
    /// The default, <see cref="DefaultZeroValueBudget"/> (64), lets a stream declare up
    /// to 1 Mi fields plus 64 per byte: Go's <c>make([]Wide300, 5156)</c>, all-zero
    /// values of a 300-field struct, decodes, and 5,157 does not. <c>0</c> allows only
    /// the floor, and <see cref="long.MaxValue"/> turns the check off. A negative value
    /// is an <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public long ZeroValueBudget
    {
        get => _zeroValueRate;
        init => _zeroValueRate = value >= 0
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value,
                "The zero-value budget cannot be negative: use 0 for the 1 Mi floor alone, or long.MaxValue for no limit.");
    }

    /// <summary>
    /// Whether every non-nil interface value decodes to a <see cref="GobInterface"/>
    /// that keeps the name Go sent it under: <c>GobInterface("int", GobFieldType.Int,
    /// 42L)</c> for Go's <c>any(42)</c>, <c>GobInterface("main.Point",
    /// GobFieldType.StructOf(schema), point)</c> for a registered struct. This covers
    /// interface fields, elements, map keys and values, nested interfaces and a
    /// top-level interface value (Go's <c>Encode(&amp;x)</c> with <c>x any</c>). The
    /// value inside is decoded as it would be without the option (a struct is still a
    /// <see cref="GobObject"/> with its <see cref="GobObject.GoName"/>, or a registered
    /// class), and the type is the one the decoded schemas use for the wire type, so a
    /// wrapped value re-encodes into an interface under the same name, as a type Go
    /// accepts. A nil interface is still <see langword="null"/> (a nil map key,
    /// <see cref="GobNil.Value"/>). Off by default: interface values then decode to the
    /// plain value, and only a struct keeps its Go name. With the option on, a
    /// top-level interface value is a <see cref="GobInterface"/>, so
    /// <c>Decode&lt;long&gt;()</c> of one throws <see cref="InvalidCastException"/>, and
    /// a map with interface keys keeps keys that are distinct in Go but equal in .NET,
    /// such as <c>int(1)</c> and <c>int64(1)</c>.
    /// </summary>
    public bool WrapInterfaces { get; init; }

    public GobDecoder(Stream stream, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _reader = new GobReader(stream);
        if (codecs != null)
        {
            foreach (var (typeName, codec) in codecs)
                _codecs[typeName] = MarshalerKinds.CheckCodec(codec, nameof(codecs));
        }

        // Pre-register bootstrap types as null (null marks "known bootstrap, no WireType record").
        foreach (var id in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 16, 17, 18, 19, 20, 21, 22, 23 })
            _typeRegistry[id] = null;
    }

    /// <summary>
    /// Decodes every value of the Go struct type named <paramref name="goTypeName"/> on
    /// the wire (its bare name, <c>Point</c>) into a <typeparamref name="T"/>, wherever
    /// it is: through <see cref="Decode()"/>, and inside slices, maps and interface
    /// values. A top-level struct needs no registration for <see cref="Decode{T}"/>,
    /// which creates it as <typeparamref name="T"/> itself. Each property is set from
    /// the field of the same Go name. A <c>partial</c>
    /// <c>[GobStruct]</c> type is created by its source-generated factory, with no
    /// reflection; any other type by reflection, which trimmed and NativeAOT apps turn
    /// off. The type needs a public parameterless constructor, or one public
    /// constructor whose parameters all match its properties by name and type (a
    /// positional record); decoding into any other type throws
    /// <see cref="GobDecodeException"/>.
    /// </summary>
    public void Register<T>(string goTypeName)
    {
        ArgumentNullException.ThrowIfNull(goTypeName);
        lock (_lock) _typeMap[goTypeName] = typeof(T);
    }

    /// <summary>
    /// Decodes values of the Go marshaler type named <paramref name="typeName"/> on the
    /// wire with <paramref name="codec"/>. The codec applies only to values of its
    /// <see cref="IGobCodec.MarshalerType"/>; any other kind decodes as
    /// <see cref="GobEncoded"/>.
    /// </summary>
    public void RegisterCodec<T>(string typeName, IGobCodec<T> codec)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        MarshalerKinds.CheckCodec(codec, nameof(codec));
        lock (_lock) _codecs[typeName] = codec;
    }

    /// <summary>
    /// Decodes the next value in the stream, reading the type definitions that precede it.
    /// Throws <see cref="EndOfStreamException"/> only when the stream ends cleanly between
    /// values; a stream that ends anywhere else (inside a message, or after type
    /// definitions with no value) throws <see cref="GobDecodeException"/>.
    /// </summary>
    public object? Decode()
    {
        lock (_lock)
        {
            if (_framingError is { } fatal)
                throw new GobDecodeException($"Gob stream unusable after an earlier framing error: {fatal.Message}", fatal);
            // Like encoding/gob, drop whatever the previous value left in its last message.
            _buf.Clear();
            _depth = 0;
            _allocBudget = 0;
            if (_typesInProgress.Count > 0)
            {
                _schemas.Clear();
                _descriptors.Clear();
                _templates.Clear();
                _typesInProgress.Clear();
            }
            int typeId = DecodeTypeSequence(isInterface: false);
            return DecodeValue(typeId);
        }
    }

    /// <summary>
    /// Decodes the next value as a <typeparamref name="T"/>. A top-level struct becomes a
    /// <typeparamref name="T"/> of your own with no <see cref="Register{T}"/> call, as
    /// encoding one needs none: when the struct's Go name is not registered, and
    /// <typeparamref name="T"/> is a class or struct the decoder can create (a
    /// <c>[GobStruct]</c> type, through its generated factory or by reflection, or any
    /// other type <c>Register&lt;T&gt;</c> takes) that is not registered under another
    /// Go name, the value is created as <typeparamref name="T"/>, as a registration for
    /// this one value would. A registration still decides: a struct whose Go name is
    /// registered becomes the registered type. A marshaled value left as a
    /// <see cref="GobEncoded"/> (Go's <c>Encode(&amp;t)</c> sends a <c>time.Time</c>
    /// without its name) is decoded by the one codec of its kind whose
    /// <see cref="IGobCodec.ValueType"/> is <typeparamref name="T"/>, if there is one.
    /// Throws <see cref="InvalidCastException"/> for a value of another type, and
    /// <see cref="GobDecodeException"/> when such a codec rejects the value or the type
    /// cannot be created.
    /// </summary>
    public T Decode<T>()
    {
        lock (_lock)
        {
            var value = Decode();
            if (value is T typed) return typed;
            // A top-level struct (an interface's concrete one carries its GoName) whose
            // Go name no registration claimed, into a type of the caller's.
            if (value is GobObject { GoName: null } go && CanCreateFromStruct(typeof(T)))
            {
                var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
                return (T)GobGenerated.Create(type, go, _codecs.Values);
            }
            if (value is GobEncoded encoded)
            {
                var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
                if (Poco.TryDecodeMarshaled(encoded, target, _codecs.Values,
                        out var converted, out string? why, out bool matched))
                    return (T)converted!;
                if (matched) throw new GobDecodeException($"Cannot decode the value as {typeof(T).Name}: {why}.");
            }
            throw new InvalidCastException(
                $"Decoded gob value of type {value?.GetType().Name ?? "null"} cannot be cast to {typeof(T).Name}.");
        }
    }

    /// <summary>
    /// Whether a decoded struct may become a <paramref name="target"/> with no
    /// registration: a class or struct of the caller's, not registered under any Go
    /// name, and not a type a struct never decodes to (a primitive, string, collection,
    /// one of the library's value types, or a type of the base library such as
    /// <see cref="DateTimeOffset"/>).
    /// </summary>
    private bool CanCreateFromStruct(Type target)
    {
        target = Nullable.GetUnderlyingType(target) ?? target;
        if (_typeMap.ContainsValue(target)) return false;
        if (GobGenerated.TryGet(target, out _)) return true;
        if (target.IsPrimitive || target.IsEnum || target.IsArray || target.IsAbstract || target.IsInterface
            || target.IsPointer || target.IsByRef || target.ContainsGenericParameters
            || target == typeof(string) || target == typeof(object)
            || typeof(System.Collections.IEnumerable).IsAssignableFrom(target)
            || typeof(Delegate).IsAssignableFrom(target))
            return false;
        if (target.Assembly == typeof(GobDecoder).Assembly) return false; // GobObject, GobInterface and the rest
        // A [GobStruct] type, or any other type of the caller's, as Register<T> takes;
        // not one of the base library's.
        return GobGenerated.IsGobStruct(target)
            || !(target.Namespace is "System" || target.Namespace?.StartsWith("System.", StringComparison.Ordinal) == true);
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

    // ── Messages and type definitions ─────────────────────────────────────────

    /// <summary>
    /// Loads the next message into the buffer. Returns false at a clean end of stream,
    /// before the message's length prefix. A framing error (a length prefix of more than
    /// 8 bytes, a length at or past <see cref="MaxMessageLength"/>, or a stream that ends
    /// inside a length prefix or a message body) leaves no way to find the next message,
    /// so it is fatal: it is kept, and every later call throws it again, wrapped.
    /// </summary>
    private bool ReceiveMessage()
    {
        ulong length;
        byte[] body;
        try
        {
            if (!_reader.TryReadUInt(out length)) return false;
            if (length >= MaxMessageLength)
                throw new GobDecodeException($"Gob message length {length} exceeds the {MaxMessageLength}-byte limit.");
            body = _reader.ReadMessageBody((int)length);
        }
        catch (GobDecodeException ex)
        {
            _framingError = ex;
            throw;
        }
        _buf.Load(body);
        _allocBudget += (long)length;
        EarnZeroValueBudget((long)length);
        return true;
    }

    // Saturating, so a large rate cannot wrap the budget around.
    private void EarnZeroValueBudget(long bodyLength)
    {
        if (_zeroValueRate == long.MaxValue || _zeroValueRate == 0) return;
        long earned = bodyLength > long.MaxValue / _zeroValueRate ? long.MaxValue : bodyLength * _zeroValueRate;
        _zeroValueSlots = earned > long.MaxValue - _zeroValueSlots ? long.MaxValue : _zeroValueSlots + earned;
    }

    /// <summary>
    /// Reads type definitions until a non-negative type ID announces a value, and
    /// returns that ID, as encoding/gob's decodeTypeSequence does. When the buffer runs
    /// out the sequence continues in the next message. That is how a top-level value
    /// arrives, and how an interface value continues when its concrete type is new: at
    /// the top level, the encoder ends the current message after the first definition,
    /// sends any further ones as messages of their own, and resumes the value in a
    /// later message. Inside another interface's value, each definition is instead
    /// followed by the length prefix of the next delimited chunk, which is skipped.
    /// </summary>
    private int DecodeTypeSequence(bool isInterface)
    {
        bool firstMessage = true;
        while (true)
        {
            if (_buf.IsEmpty && !ReceiveMessage())
            {
                // Only a stream that ends before a value's first message ends cleanly.
                if (firstMessage && !isInterface)
                    throw new EndOfStreamException("End of gob stream.");
                throw new GobDecodeException(isInterface
                    ? "Unexpected end of gob stream: an interface value is missing its concrete value."
                    : "Unexpected end of gob stream: type definitions are not followed by a value.");
            }

            int id = _buf.ReadTypeId();
            if (id >= 0) return id;

            ReceiveType(-id);
            if (!_buf.IsEmpty)
            {
                // A definition in a message of its own must fill it; only inside an
                // interface value does a delimited chunk follow.
                if (!isInterface)
                    throw new GobDecodeException($"Extra data in message after the definition of type ID {-id}.");
                _buf.ReadUInt();
            }
            firstMessage = false;
        }
    }

    private void ReceiveType(int id)
    {
        if (id < FirstUserTypeId || _typeRegistry.ContainsKey(id))
            throw new GobDecodeException($"Duplicate type received: type ID {id} is already defined or reserved.");
        _typeRegistry[id] = WireTypeDecoder.Decode(_buf);
    }

    // ── Values ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Decodes a value of the given type from the buffer: a top-level value, or the
    /// concrete value of an interface, whose registered Go name is
    /// <paramref name="goName"/>. A struct's fields start at once; every other type is
    /// wrapped as a singleton, a zero delta and then the value.
    /// </summary>
    private object? DecodeValue(int typeId, string? goName = null)
    {
        WireType? wt = null;
        bool known = typeId is >= 1 and <= BootstrapTypeIds.Interface
            || (_typeRegistry.TryGetValue(typeId, out wt) && wt != null);
        if (!known)
            throw new GobDecodeException($"Unknown type ID {typeId}.");

        if (wt?.StructT is { } st)
            return DecodeStruct(typeId, st, goName);

        ulong delta = _buf.ReadUInt();
        if (delta != 0)
            throw new GobDecodeException(
                $"Corrupted data: non-zero delta {delta} for a singleton value of type ID {typeId}.");
        return DecodeFieldValue(typeId);
    }

    private object? DecodeFieldValue(int typeId)
    {
        switch (typeId)
        {
            case BootstrapTypeIds.Int: return _buf.ReadInt();
            case BootstrapTypeIds.UInt: return _buf.ReadUInt();
            case BootstrapTypeIds.Bool: return _buf.ReadBool();
            case BootstrapTypeIds.Float: return _buf.ReadFloat();
            case BootstrapTypeIds.Complex: return _buf.ReadComplex();
            case BootstrapTypeIds.String: return _buf.ReadString();
            case BootstrapTypeIds.Bytes: return _buf.ReadBytes();
            case BootstrapTypeIds.Interface:
                EnterNesting();
                var iface = DecodeInterface();
                _depth--;
                return iface;
        }

        if (!_typeRegistry.TryGetValue(typeId, out var wt) || wt == null)
            throw new GobDecodeException($"Unknown field type ID {typeId}.");

        if (wt.GobEncoderT != null) return DecodeMarshalerValue(wt.GobEncoderT, MarshalerKinds.Gob);
        if (wt.BinaryMarshalerT != null) return DecodeMarshalerValue(wt.BinaryMarshalerT, MarshalerKinds.Binary);
        if (wt.TextMarshalerT != null) return DecodeMarshalerValue(wt.TextMarshalerT, MarshalerKinds.Text);

        EnterNesting();
        object value;
        if (wt.StructT != null)
            // Nested struct: raw delta bytes, no byte-count prefix.
            value = DecodeStruct(typeId, wt.StructT);
        else if (wt.SliceT != null)
            value = DecodeSlice(wt.SliceT);
        else if (wt.ArrayT != null)
            value = DecodeArray(wt.ArrayT);
        else if (wt.MapT != null)
            value = DecodeMap(wt.MapT);
        else
            throw new GobDecodeException($"Field type ID {typeId} has an unrecognized wire type.");
        _depth--;
        return value;
    }

    // An exception abandons the whole value and Decode resets the depth, so the
    // matching decrements need no finally blocks.
    private void EnterNesting()
    {
        if (++_depth > MaxDepth)
            throw new GobDecodeException($"Gob value is nested more than {MaxDepth} levels deep.");
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new GobDecodeException(
                $"Gob value is nested {_depth} levels deep, and this thread's stack ran out. The " +
                $"decoder takes about 1 KiB of stack per level; to decode values nested up to the " +
                $"{MaxDepth:N0}-level limit, decode on a thread created with a larger stack, such as " +
                "new Thread(work, maxStackSize: 16 * 1024 * 1024).");
    }

    private object DecodeStruct(int typeId, StructWireType wt, string? goName = null)
    {
        SpendZeroValueBudget(wt);
        var schema = SchemaFor(typeId, wt);
        var template = TemplateFor(typeId, schema);
        var fields = template.NewValue();

        // Like encoding/gob, a struct ends at a zero delta or at the end of the message.
        int fieldIndex = -1;
        while (WireTypeDecoder.NextField(_buf, ref fieldIndex, wt.Fields.Count, wt.Common.Name))
            fields[fieldIndex] = DecodeFieldValue(wt.Fields[fieldIndex].Id);

        string typeName = wt.Common.Name;
        if (_typeMap.TryGetValue(typeName, out var csType))
            return GobGenerated.Create(csType,
                fields.Select((v, i) => new KeyValuePair<string, object?>(template.Index.Names[i], v)),
                _codecs.Values);

        return new GobObject(typeName, schema, template.Index, fields) { GoName = goName };
    }

    private void SpendZeroValueBudget(StructWireType wt)
    {
        if (_zeroValueRate == long.MaxValue) return;
        int count = wt.Fields.Count;
        if (count > _zeroValueSlots)
            throw new GobDecodeException(
                $"Gob stream exceeds the zero-value budget: a value of the {count}-field struct type " +
                $"\"{wt.Common.Name}\" would take the decoder past {ZeroValueFloor:N0} struct fields plus " +
                $"{_zeroValueRate} per byte of message body. Go omits zero fields, so a struct value " +
                "takes as little as one byte however many fields it declares, and each field still " +
                $"decodes to a value. For a stream you trust, raise {nameof(GobDecoder)}." +
                $"{nameof(ZeroValueBudget)} (long.MaxValue turns the check off).");
        _zeroValueSlots -= count;
    }

    /// <summary>
    /// Decodes an interface value: the concrete type's name (empty for nil), any type
    /// definitions the stream has not sent yet, the concrete type ID, a byte count, and
    /// the concrete value. The byte count is advisory: when the value holds a nested
    /// interface whose type is new, the inline definitions split the value into several
    /// delimited chunks and the count covers only the first. So, as encoding/gob does,
    /// the value is decoded in place on the shared buffer, and the count is ignored.
    /// A struct keeps the name, the one Go registered (<c>main.Point</c>), as
    /// <see cref="GobObject.GoName"/>, so it re-encodes into an interface under it.
    /// With <see cref="WrapInterfaces"/>, every value is wrapped in a
    /// <see cref="GobInterface"/> that keeps the name and the concrete type.
    /// </summary>
    private object? DecodeInterface()
    {
        ulong nameLength = _buf.ReadUInt();
        if (nameLength == 0) return null; // nil interface
        if (nameLength > MaxInterfaceNameLength)
            throw new GobDecodeException(
                $"Interface type name length {nameLength} exceeds the {MaxInterfaceNameLength}-byte limit.");
        // Checked against the limit above before the string is read.
        string goName = _buf.ReadString(nameLength, "Interface type name");

        int concreteId = DecodeTypeSequence(isInterface: true);
        _buf.ReadUInt();
        // Go never sends the interface type as a concrete type, and refuses one: it has
        // no value of its own, and every registered type is concrete.
        if (concreteId == BootstrapTypeIds.Interface)
            throw new GobDecodeException(
                $"Interface value \"{goName}\" names the interface type as its concrete type.");
        if (!WrapInterfaces) return DecodeValue(concreteId, goName);

        object? value = DecodeValue(concreteId, goName);
        return new GobInterface(goName, FieldTypeFor(concreteId), value);
    }

    private List<object?> DecodeSlice(SliceWireType wt)
    {
        ulong count = _buf.ReadUInt();
        return DecodeElements(wt.Elem, count, "Slice");
    }

    private object?[] DecodeArray(ArrayWireType wt)
    {
        ulong count = _buf.ReadUInt();
        if (count != (ulong)wt.Len)
            throw new GobDecodeException($"Array length {count} does not match its type's length {wt.Len}.");
        return DecodeElements(wt.Elem, count, "Array").ToArray();
    }

    private List<object?> DecodeElements(int elemTypeId, ulong count, string kind)
    {
        CheckCount(count, kind);
        var list = new List<object?>(Preallocation(count));
        for (ulong i = 0; i < count; i++)
        {
            // Every element takes at least one byte. The elements need not all be in this
            // message, though: an interface element whose type is new continues in the
            // next one, so the count cannot be checked against the bytes left up front.
            if (_buf.IsEmpty)
                throw new GobDecodeException($"{kind} length {count} exceeds the input ({i} elements present).");
            list.Add(DecodeFieldValue(elemTypeId));
        }
        return list;
    }

    private Dictionary<object, object?> DecodeMap(MapWireType wt)
    {
        ulong count = _buf.ReadUInt();
        CheckCount(count, "Map");
        // Seeded hashing: the stream chooses the keys (see MapKeyComparer).
        var dict = new Dictionary<object, object?>(Preallocation(count), MapKeyComparer.Instance);
        for (ulong i = 0; i < count; i++)
        {
            if (_buf.IsEmpty)
                throw new GobDecodeException($"Map length {count} exceeds the input ({i} entries present).");
            // A Dictionary cannot hold a null key; a nil interface key becomes GobNil.Value.
            var key = DecodeFieldValue(wt.Key) ?? GobNil.Value;
            dict[key] = DecodeFieldValue(wt.Elem);
        }
        // Keys distinct in Go can be equal here; never keep one of them silently.
        if ((ulong)dict.Count < count)
            throw new GobDecodeException(
                $"A gob map of {count} entries decodes to {dict.Count}: {count - (ulong)dict.Count} of its keys are " +
                "distinct in Go but equal here. Interface keys of two Go types, such as int(1) and int64(1), stay " +
                $"apart with {nameof(WrapInterfaces)}; times at one instant in two zones, or under 100 ns apart, stay " +
                $"apart decoded without codecs, as GobEncoded; strings decoded with {nameof(StringErrors)}." +
                $"{nameof(GobStringErrors.Replace)} stay apart with {nameof(GobStringErrors.Strict)}; NaN keys, which " +
                "Go keeps apart, cannot be.");
        return dict;
    }

    private static void CheckCount(ulong count, string kind)
    {
        if (count > (ulong)Array.MaxLength)
            throw new GobDecodeException($"{kind} length {count} is too large.");
    }

    private int Preallocation(ulong count)
    {
        ulong budget = (ulong)Math.Max(_allocBudget, 0);
        int n = (int)Math.Min(Math.Min(count, MaxPreallocation), budget);
        _allocBudget -= n;
        return n;
    }

    /// <summary>
    /// Decodes a marshaled value: with the codec registered for its wire name and kind,
    /// or else, and when the codec cannot represent the value, as a
    /// <see cref="GobEncoded"/> carrying the bytes and their kind.
    /// </summary>
    private object DecodeMarshalerValue(MarshalerWireType wt, string kind)
    {
        byte[] data = _buf.ReadBytes();
        string typeName = wt.Common.Name;

        if (!_codecs.TryGetValue(typeName, out var codec) || codec.MarshalerType != kind)
            return new GobEncoded(typeName, data, kind);

        try
        {
            return codec.DecodeObject(data) ?? new GobEncoded(typeName, data, kind);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The bytes come off the wire: a codec rejecting them is a decode error,
            // whatever exception the codec chose to throw, one of the library's own
            // included, so an EndOfStreamException from a codec that decodes a nested
            // stream cannot pass for the end of this one.
            throw new GobDecodeException(
                $"Codec for '{typeName}' could not decode {data.Length} bytes: {ex.Message}", ex);
        }
    }

    // ── Schema reconstruction ─────────────────────────────────────────────────

    /// <summary>
    /// Returns the schema of a struct type, building it once per type. A struct's schema
    /// is registered before its fields are resolved, so a self-referential type (Go's
    /// <c>type Node struct { Next *Node }</c> names its own type ID) gets a schema that
    /// refers to itself instead of recursing forever.
    /// </summary>
    private GobSchema SchemaFor(int typeId, StructWireType wt)
    {
        if (_schemas.TryGetValue(typeId, out var cached)) return cached;

        var fields = new List<(string, GobFieldType)>(wt.Fields.Count);
        var schema = new GobSchema(wt.Common.Name, fields);
        _schemas[typeId] = schema;
        _typesInProgress.Add(typeId);
        EnterNesting();
        foreach (var f in wt.Fields)
            fields.Add((f.Name, FieldTypeFor(f.Id)));
        _depth--;
        _typesInProgress.Remove(typeId);
        return schema;
    }

    /// <summary>
    /// The descriptor of a wire type, built once per type ID and shared by every schema
    /// and value that refers to the type. A slice, array or map descriptor goes into the
    /// cache before its element type is resolved, so a collection that contains itself
    /// (Go's <c>type S []S</c>) gets a descriptor that refers to itself, as a recursive
    /// struct's schema does.
    /// </summary>
    private GobFieldType FieldTypeFor(int typeId)
    {
        if (typeId is >= 1 and <= BootstrapTypeIds.Interface)
            return GobFieldType.FromBootstrapId(typeId);
        if (_descriptors.TryGetValue(typeId, out var known)) return known;

        if (!_typeRegistry.TryGetValue(typeId, out var wt) || wt == null)
            return GobFieldType.Interface; // never defined: a value of it fails to decode

        GobFieldType ft;
        if (wt.StructT != null)
        {
            var schema = SchemaFor(typeId, wt.StructT);
            // A field that led back to this struct described it already.
            if (_descriptors.TryGetValue(typeId, out known)) return known;
            ft = GobFieldType.StructOf(schema);
        }
        // A marshaler type keeps its name and kind, so a decoded value re-encodes as Go sent it.
        else if (wt.GobEncoderT != null) ft = GobFieldType.Marshaler(wt.GobEncoderT.Common.Name, MarshalerKinds.Gob);
        else if (wt.BinaryMarshalerT != null) ft = GobFieldType.Marshaler(wt.BinaryMarshalerT.Common.Name, MarshalerKinds.Binary);
        else if (wt.TextMarshalerT != null) ft = GobFieldType.Marshaler(wt.TextMarshalerT.Common.Name, MarshalerKinds.Text);
        else if (wt.SliceT == null && wt.ArrayT == null && wt.MapT == null)
            return GobFieldType.Interface; // no variant set: a value of it fails to decode
        else
            return CollectionTypeFor(typeId, wt);
        _descriptors[typeId] = ft;
        return ft;
    }

    private GobFieldType CollectionTypeFor(int typeId, WireType wt)
    {
        // The element types are filled in once resolved; nothing reads them before then.
        GobFieldType? elem = null, key = null;
        GobFieldType Elem() => elem!;
        GobFieldType Key() => key!;
        GobFieldType ft = wt.SliceT != null ? GobFieldType.SliceOf(Elem)
            : wt.ArrayT != null ? GobFieldType.ArrayOf(Elem, wt.ArrayT.Len)
            : new MapType(new ElemType(Key), new ElemType(Elem));
        _descriptors[typeId] = ft;
        _typesInProgress.Add(typeId);
        EnterNesting();
        if (wt.SliceT != null) elem = FieldTypeFor(wt.SliceT.Elem);
        else if (wt.ArrayT != null) elem = FieldTypeFor(wt.ArrayT.Elem);
        else
        {
            key = FieldTypeFor(wt.MapT!.Key);
            elem = FieldTypeFor(wt.MapT.Elem);
        }
        _depth--;
        _typesInProgress.Remove(typeId);
        return ft;
    }

    // ── Zero values ────────────────────────────────────────────────────────────

    private StructTemplate TemplateFor(int typeId, GobSchema schema)
    {
        if (_templates.TryGetValue(typeId, out var template)) return template;
        template = new StructTemplate(schema);
        _templates[typeId] = template;
        return template;
    }

    /// <summary>
    /// A struct type's zero value, built once: the field names and their positions,
    /// shared by every value of the type, and each field's zero. Immutable zeros are
    /// boxed once and copied by reference; a slice or map field gets a new, empty
    /// collection in every value, since a caller may change it. An absent struct or
    /// array field is null: Go always sends a struct or array field it has, so only a
    /// nil pointer (<c>*Point</c>, <c>*[3]int</c>) is absent, and null re-encodes as
    /// absent, so Go reads the nil pointer back.
    /// </summary>
    private sealed class StructTemplate
    {
        public FieldIndex Index { get; }
        private readonly object?[] _zeros;
        private readonly int[] _slices;
        private readonly int[] _maps;

        private static readonly object False = false;
        private static readonly object ZeroInt = 0L;
        private static readonly object ZeroUInt = 0UL;
        private static readonly object ZeroFloat = 0.0;
        private static readonly object ZeroComplex = Complex.Zero;

        public StructTemplate(GobSchema schema)
        {
            var fields = schema.Fields;
            Index = new FieldIndex(fields.Select(f => f.Name).ToArray());
            _zeros = new object?[fields.Count];
            var slices = new List<int>();
            var maps = new List<int>();
            for (int i = 0; i < fields.Count; i++)
            {
                switch (fields[i].Type)
                {
                    case SliceType: slices.Add(i); break;
                    case MapType: maps.Add(i); break;
                    default: _zeros[i] = ZeroValueOf(fields[i].Type); break;
                }
            }
            _slices = slices.ToArray();
            _maps = maps.ToArray();
        }

        public object?[] NewValue()
        {
            var value = (object?[])_zeros.Clone();
            foreach (int i in _slices) value[i] = new List<object?>();
            foreach (int i in _maps) value[i] = new Dictionary<object, object?>(MapKeyComparer.Instance);
            return value;
        }

        private static object? ZeroValueOf(GobFieldType type) => type switch
        {
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Bool => False,
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Int => ZeroInt,
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.UInt => ZeroUInt,
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Float => ZeroFloat,
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Complex => ZeroComplex,
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.String => "",
            PrimitiveType p when p.BootstrapId == BootstrapTypeIds.Bytes => Array.Empty<byte>(),
            _ => null
        };
    }
}
