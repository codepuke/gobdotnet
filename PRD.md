# PRD: gobdotnet — C# Port of Go's encoding/gob

## Overview

`gobdotnet` is a pure-C# encoder and decoder for Go's `gob` binary serialization format. It shares the spirit of the Python sister library (`pygob`) — the same mental model of `Schema`, `SliceOf`, `MapOf`, `ArrayOf`, `GOB_INT`, and so on — while embracing C#-native conventions: strong typing, generics, POCO classes with attributes, stream-oriented I/O, thread safety, nullable reference types, and idiomatic exceptions.

The goal is full wire-format compatibility with Go's `encoding/gob` package: any byte stream produced by Go's encoder must decode correctly in C#, and any byte stream produced by the C# encoder must decode correctly in Go.

### Who this is for

- .NET services that need to interoperate with Go services over gob (RPC, on-disk formats, message queues).
- Teams migrating Go systems to .NET incrementally and needing to read historical gob data.
- Polyglot shops wanting a consistent serialization story across Go, Python, and .NET.

We do NOT claim to match MessagePack-CSharp or other high-performance serializers. The rough performance target is within 2× of Newtonsoft.Json for equivalent payloads. See [Benchmarks](#benchmarks).

### Target format version

We target gob as of Go 1.22. If Go adds new wire types in later versions (rare but possible), they will be added in minor versions of gobdotnet.

---

## Project Philosophy

- **Decode to strong types where possible.** Primitives (`long`, `double`, `bool`, `string`, `byte[]`, `Complex`) decode to their native C# counterparts. Structs decode to strongly-typed POCO classes when a type mapping is registered, or to `GobObject` (a dictionary-like type with a `GobType` name and schema) when no mapping is known.
- **Encode with reflection, attributes, or explicit schemas.** POCOs decorated with `[GobStruct]` infer their schema from properties. Dictionaries require an explicit `GobSchema`. Round-tripping a decoded `GobObject` works because it carries its schema.
- **Wire fidelity.** The encoder produces bytes that Go's decoder accepts without modification.
- **Thread safety.** `GobEncoder` and `GobDecoder` are safe for concurrent use. This is idiomatic for .NET libraries and the cost is modest.
- **Idiomatic .NET exceptions.** `EndOfStreamException` for EOS, `GobDecodeException` / `GobEncodeException` for format errors.
- **No external dependencies.** Only the .NET BCL (`System`, `System.IO`, `System.Collections.Generic`, `System.Numerics`, `System.Reflection`, `System.Threading`).
- **Target framework:** .NET 8+ (LTS). Use modern C# features (records, pattern matching, nullable reference types, init properties, collection expressions, source generators).

---

## Architecture

```
GobDotNet/
├── GobDotNet.csproj
├── Exceptions.cs           # GobException, GobDecodeException, GobEncodeException
├── Types.cs                # GobObject, GobSchema, GobFieldType descriptors,
│                           # [GobStruct], [GobField], GobEncoded, SemanticType<T>
├── Codec.cs                # Low-level: read/write uint, int, float, bool, string, bytes
├── Wire.cs                 # WireType records, bootstrap type IDs, wire type decoding
├── Decoder.cs              # GobDecoder: stream-oriented, thread-safe, reads type defs + values
├── Encoder.cs              # GobEncoder: stream-oriented, thread-safe, emits type defs + values
└── Codecs/
    ├── IGobCodec.cs        # IGobCodec<T> interface
    ├── TimeCodec.cs        # DateTimeOffset ↔ Go time.Time (GobEncoder marshaler)
    └── GuidCodec.cs        # Guid ↔ Go UUID (BinaryMarshaler)

GobDotNet.SourceGenerators/
├── GobDotNet.SourceGenerators.csproj
└── GobStructGenerator.cs   # [GobStruct] → compile-time schema generator

GobDotNet.Tests/
├── GobDotNet.Tests.csproj
├── testdata/               # .gob and .json files, copied from the Python port at project start
│                           # and evolving independently from here
├── go_verify/
│   └── main.go             # Copied from the Python port at project start, evolves separately
├── generate_testdata.go    # Copied from the Python port at project start, evolves separately
├── go.mod
├── Fixtures.cs             # TestData loader, GoVerify subprocess helper
├── CodecTests.cs           # Low-level uint/int/float/bool/string/bytes encode+decode
├── WireTests.cs            # Wire type record decoding
├── DecoderTests.cs         # Decode .gob files vs .json sidecars (parametrized)
├── EncoderTests.cs         # Encoding output, type def idempotency, collections, structs
├── RoundTripTests.cs       # Encode → decode → assert value equality
├── GoVerifyTests.cs        # C# encode → Go decode cross-validation
├── TypesTests.cs           # GobObject, GobSchema, [GobStruct], GobEncoded, SemanticType
├── CodecsTests.cs          # TimeCodec, GuidCodec, custom codec registration
├── ThreadSafetyTests.cs    # Concurrent encode/decode stress tests
├── PropertyTests.cs        # FsCheck-based round-trip property tests
└── ErrorTests.cs           # Truncated streams, type mismatches, missing registrations

GobDotNet.Benchmarks/
├── GobDotNet.Benchmarks.csproj
└── Benchmarks.cs           # BenchmarkDotNet, compares vs. Newtonsoft.Json
```

> **Note on test assets:** The files under `testdata/`, `go_verify/`, and `generate_testdata.go` are **copied** from the Python port at project start, not referenced or submoduled. They will evolve independently after the initial copy. This avoids the complexity of cross-repo synchronization at the cost of occasional manual refresh when the Python port gains new test cases.

---

## Gob Wire Format Reference

This section is the definitive reference. See also the Go source at `encoding/gob`.

### Primitive Encoding

**Unsigned int:** value < 128 → single byte. Otherwise: header byte = `256 - byte_count`, followed by big-endian minimal bytes.

- `0` → `0x00`
- `127` → `0x7F`
- `128` → `0xFF 0x80`
- `256` → `0xFE 0x01 0x00`
- `65536` → `0xFD 0x01 0x00 0x00`

**Signed int:** zigzag into unsigned. `if i < 0: u = (~i << 1) | 1` else `u = i << 1`. Then encode as unsigned int.

- `0` → `0x00` (zigzag 0)
- `1` → `0x02` (zigzag 2)
- `-1` → `0x01` (zigzag 1)
- `128` → `0xFF 0x00 0x01` (unsigned 256)

**Bool:** unsigned int 0 or 1.

**Float:** IEEE 754 float64 bits → byte-reversed → encoded as unsigned int. This puts the exponent byte first and enables trailing-zero compression for small values.

**Complex:** two floats (real then imaginary).

**String / `[]byte`:** unsigned int length, then raw bytes. A Go string may hold any bytes; the decoder rejects one that is not valid UTF-8 unless `GobDecoder.StringErrors` is `GobStringErrors.Replace`, which substitutes U+FFFD (lossily: distinct keys can become one, which is a decode error).

### Composite Types

**Slice/Array:** unsigned int element count, then N elements.

**Map:** unsigned int pair count, then N key-value pairs.

**Struct:** sequence of (unsigned int delta, field value). Delta = 0 terminates. Field indices start from -1, so the first field always sends delta=1.

- Zero-valued fields are **omitted** entirely. The decoder fills omitted fields with their Go zero values. As Go decides: a slice field is omitted when empty, a map field only when nil (an empty map is sent with count 0, since a receiver may write to it), an array or struct field only when nil. An absent map field decodes to an empty map; an absent marshaler field (a zero value or a nil pointer, which Go omits alike) decodes to null.
- Field ordering follows the Go struct's **source declaration order**, preserved in the wire type's field list.

### Top-Level Messages

A gob stream is a sequence of framed messages: `(uint byteCount, message)*`.

Each message is:
- **Type definition:** `int(-typeId) wireType_bytes` — defines a new user type.
- **Value:** `int(typeId) payload` — encodes a value of a known type.

Non-struct top-level values are wrapped: `0x00 encoded_value` (a singleton struct field with no field number — just the value, preceded by the struct terminator byte).

### Bootstrap Type IDs

```
BOOL=1, INT=2, UINT=3, FLOAT=4, BYTES=5, STRING=6, COMPLEX=7, INTERFACE=8
WIRE_TYPE=16, ARRAY_TYPE=17, COMMON_TYPE=18, SLICE_TYPE=19,
STRUCT_TYPE=20, FIELD_TYPE=21, FIELD_TYPE_SLICE=22, MAP_TYPE=23
User types: Go's firstUserId = 64; this encoder's first ID is 65
```

Go's `firstUserId` is 64, and the first user type a fresh Go process defines gets ID 64. The C# encoder starts at 65 instead. That is harmless: a decoder accepts any unused ID from 64 up, and keeping 65 keeps this port's byte-level tests stable.

### Wire Type Structures

`WireType` is a struct with optional fields at delta positions 0–6:

```
field 0: ArrayT          → {CommonType, Elem typeId, Len int}
field 1: SliceT          → {CommonType, Elem typeId}
field 2: StructT         → {CommonType, Field []FieldType}
field 3: MapT            → {CommonType, Key typeId, Elem typeId}
field 4: GobEncoderT     → {CommonType}
field 5: BinaryMarshalerT → {CommonType}
field 6: TextMarshalerT  → {CommonType}
```

`CommonType = {Name string, Id int}`
`FieldType = {Name string, Id int}`

**Critical:** Collection types (slice, map, array) have an **empty** `CommonType.Name`. Since gob omits zero-value fields, and an empty string is the zero value for string, the `Name` field is **not transmitted** — the `Id` field arrives with a delta of 2 (skipping field 0, the Name). This is one of the most subtle bugs to hit during implementation.

### The `CommonType.Name` for `BinaryMarshaler`/`GobEncoder` types

For user types implementing `BinaryMarshaler`, `GobEncoder`, or `TextMarshaler`, Go transmits the **unqualified type name** (from `reflect.Type.Name()`), not the package-qualified name. For example, `time.Time` is transmitted as `"Time"`, and `github.com/google/uuid.UUID` is transmitted as `"UUID"`. This is a different namespace from the package-qualified names used for `interface{}` concrete-type registration (`gob.Register`), which are qualified (e.g., `"main.Point"`).

Our codec registry keys use the unqualified form to match Go's wire convention.

---

## Type System

### Go → C# Type Mapping

| Go Type | C# Type | Notes |
|---------|---------|-------|
| `int` / `int64` | `long` | Go's default int |
| `uint` / `uint64` | `ulong` | C#'s native `ulong` is sufficient — no wrapper type needed |
| `bool` | `bool` | |
| `float64` | `double` | |
| `complex128` | `System.Numerics.Complex` | |
| `string` | `string` | |
| `[]byte` | `byte[]` | |
| `[]T` | `List<T>` or `T[]` | Decoded as `List<T>`; encoded from any `IEnumerable<T>` |
| `[N]T` | `T[]` | Decoded as an `object?[]` of exactly N elements; an absent field (Go omits only a nil `*[N]T`) decodes to null, like an absent struct field |
| `map[K]V` | `Dictionary<TKey, TValue>` | Decoded as `Dictionary<object, object?>`; a nil interface key becomes `GobNil.Value` |
| `struct` | Attributed POCO or `GobObject` | `[GobStruct("TypeName")]` for encoding; decoded to POCO if registered |
| `interface{}` | `object?` | Decoded inner value; structs become `GobObject` or registered POCO. With `WrapInterfaces`, every non-nil value is a `GobInterface(goName, type, value)` |
| `GobEncoder` / `BinaryMarshaler` / `TextMarshaler` | `GobEncoded` or custom type if codec registered | |
| `time.Time` (with default codecs) | `DateTimeOffset` | See [TimeCodec](#timecodec-details) for precision and offset behavior |
| `uuid.UUID` (with default codecs) | `Guid` | See [GuidCodec](#guidcodec-details) for Go package compatibility |
| `time.Duration` | `TimeSpan` | Via `GobFieldType.Duration` semantic type; see [Precision](#timespan-vs-goduration-precision) |
| named primitive (e.g., `type Status string`) | custom C# type | Via `GobFieldType.SemanticInt<T>` / `SemanticUInt<T>` / equivalent for string, float |

### Unsigned Integers

C# has a real `ulong` type, so no wrapper is needed. Within `[GobStruct]` classes, property type determines signedness:

- `long`, `int`, `short`, `sbyte` → `GOB_INT` (signed)
- `ulong`, `uint`, `ushort`, `byte` → `GOB_UINT` (unsigned)

For loose top-level encoding, `Gob.Encode<ulong>(42UL)` dispatches on the type parameter and produces an unsigned gob int.

### Arbitrary-Precision Integers

C#'s `long` and `ulong` are bounded to 64 bits, matching gob's wire format. `System.Numerics.BigInteger` is **not supported** as a `[GobStruct]` property type — attempting to register one throws `GobEncodeException` at schema derivation time with a clear error message. This is a fail-loud policy, not silent truncation.

### GobSchema

```csharp
/// <summary>
/// Describes the gob struct type: its Go name and ordered field descriptors.
/// Used for encoding plain dictionaries and for re-encoding decoded GobObjects.
/// </summary>
public sealed class GobSchema
{
    public string Name { get; }
    public IReadOnlyList<(string Name, GobFieldType Type)> Fields { get; }

    public GobSchema(string name, params (string, GobFieldType)[] fields);

    /// <summary>Derive a schema from a [GobStruct]-attributed type.
    /// Uses the source generator's registered schema if present, else reflection,
    /// which throws GobEncodeException when the GobDotNet.Reflection.IsEnabled
    /// feature switch is off (NativeAOT, or a trimmed app that sets it).</summary>
    public static GobSchema For<T>();
    public static GobSchema For(Type t);
}
```

### GobFieldType

Field type descriptors (analogous to Python's constants and descriptor classes):

```csharp
public abstract class GobFieldType
{
    // Singleton instances for bootstrapped types:
    public static readonly GobFieldType Bool;
    public static readonly GobFieldType Int;    // signed
    public static readonly GobFieldType UInt;   // unsigned
    public static readonly GobFieldType Float;
    public static readonly GobFieldType Bytes;
    public static readonly GobFieldType String;
    public static readonly GobFieldType Complex;
    public static readonly GobFieldType Interface;

    // Well-known semantic types:
    public static readonly GobFieldType Duration;  // TimeSpan ↔ int64 nanoseconds

    // Composite descriptors:
    public static GobFieldType SliceOf(GobFieldType elem);
    public static GobFieldType MapOf(GobFieldType key, GobFieldType value);
    public static GobFieldType ArrayOf(GobFieldType elem, int length);
    public static GobFieldType StructOf(GobSchema schema);

    // The element (or map value) type given as a function, called once, under a lock,
    // when first needed: a type that contains itself with no struct in the loop.
    // static readonly GobFieldType S = GobFieldType.SliceOf(() => S);   // type S []S
    public static GobFieldType SliceOf(Func<GobFieldType?> elem);
    public static GobFieldType MapOf(GobFieldType key, Func<GobFieldType?> value);
    public static GobFieldType ArrayOf(Func<GobFieldType?> elem, int length);

    // Named primitive types (e.g., type Status string):
    public static GobFieldType SemanticInt<T>(Func<long, T> decode, Func<T, long> encode, T zero);
    public static GobFieldType SemanticUInt<T>(Func<ulong, T> decode, Func<T, ulong> encode, T zero);
    public static GobFieldType SemanticString<T>(Func<string, T> decode, Func<T, string> encode, T zero);
    public static GobFieldType SemanticFloat<T>(Func<double, T> decode, Func<T, double> encode, T zero);
}
```

### GobObject

```csharp
/// <summary>
/// A decoded gob struct with no registered C# type. Acts as an ordered dictionary
/// with string keys and object values, plus the Go type name and schema for re-encoding.
/// Instances are immutable and safe to share across threads.
/// </summary>
public sealed class GobObject : IReadOnlyDictionary<string, object?>
{
    public string GobType { get; }       // Go type name, e.g. "Point"
    public string? GoName { get; init; } // Name Go registered it under, from an interface value: "main.Point"
    public GobSchema Schema { get; }     // Full field schema for re-encoding

    public object? this[string key] { get; }
    public bool TryGetValue(string key, out object? value);
    public IEnumerable<string> Keys { get; }
    public IEnumerable<object?> Values { get; }
    // IReadOnlyCollection<KeyValuePair<string, object?>> members

    public GobObject(string gobType, GobSchema schema,
                     IEnumerable<KeyValuePair<string, object?>> fields);
}
```

### GobNil

```csharp
/// <summary>Stands in for a nil interface map key, which a Dictionary cannot hold.</summary>
public sealed class GobNil
{
    public static readonly GobNil Value;     // the one instance, like DBNull.Value
    public override string ToString();       // "nil"
}
```

Go's `map[any]int{nil: 1}` is valid gob. The decoder puts `GobNil.Value` where the nil
key was, and the encoder writes `GobNil.Value` as a nil interface wherever an
interface value goes (as a struct field it is a zero value, and omitted).

### GobInterface

```csharp
/// <summary>A value for a Go interface, with the concrete type's Go name and wire type.</summary>
public sealed class GobInterface : IEquatable<GobInterface>
{
    public string GoName { get; }        // e.g. "int", "[]uint8", "map[string]int", "main.Point"
    public GobFieldType Type { get; }
    public object? Value { get; }

    // Rejects an empty name (a nil interface) and GobFieldType.Interface as the type.
    public GobInterface(string goName, GobFieldType type, object? value);

    // Equal by (GoName, Value); Type is not compared.
    public bool Equals(GobInterface? other);
}
```

A struct in an interface names its own Go type (`GobObject.GoName`, the name given to
`GobEncoder.Register`, or the schema's name); a number, string, slice or map does not, since a C# `long` could be Go's `int`, `int64`
or a named type. `GobInterface` names it. Go's decoder looks the name up in its
registry: `reflect.Type.String()` for a type with no name (`int`, `string`,
`float64`, `[]int`, `[]uint8` for `[]byte`, `map[string]int`, `[]interface {}`) and
the package-qualified name for a named type. Go pre-registers the basic types and
slices of them, but not maps: a Go reader must `gob.Register(map[string]int{})`. It
accepts structs too, and at the top level it is a top-level interface value (type ID
8), as Go's `Encode(&x)` with `x any` sends.

### GobEncoded

```csharp
/// <summary>
/// Holds the marshaled bytes of a Go value whose type implements GobEncoder,
/// BinaryMarshaler, or TextMarshaler, when no C# codec is registered or the codec
/// cannot represent the value. The encoder writes it back verbatim.
/// </summary>
public sealed class GobEncoded
{
    public string TypeName { get; }  // Unqualified Go type name (e.g., "Time", "UUID"); empty for a pointer
    public string Kind { get; }      // "gob", "binary" or "text": which marshaler wrote the bytes
    public byte[] Data { get; }

    public GobEncoded(string typeName, byte[] data, string kind);
}
```

The kind matters to Go: its decoder accepts the bytes only into a type that
implements the matching unmarshaler (`time.Time` is a `GobEncoder`, `uuid.UUID` a
`BinaryMarshaler`). The decoder sets it from the wire type. A decoded struct's schema
describes each marshaler field as `GobFieldType.Marshaler(name, kind)`, so a decoded
`GobObject` holding `GobEncoded` values (or codec values) re-encodes to what Go sent.
A `GobEncoded` value is written verbatim, without consulting a codec, and must have
the kind its field's type declares.

### [GobStruct] Attribute

```csharp
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class GobStructAttribute(string goTypeName) : Attribute
{
    public string GoTypeName { get; } = goTypeName;
}

[AttributeUsage(AttributeTargets.Property)]
public sealed class GobFieldAttribute : Attribute
{
    /// <summary>Override the field name sent on the wire (for Go field name mismatches).</summary>
    public string? Name { get; init; }

    /// <summary>Explicit field order (1-based). Required for cross-language round-trips
    /// if your property declaration order might not match Go's source order.</summary>
    public int Order { get; init; }

    /// <summary>Skip this property during encoding and decoding.</summary>
    public bool Ignore { get; init; }
}
```

Usage:

```csharp
[GobStruct("Point")]
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}

[GobStruct("Person")]
public partial class Person
{
    public string Name { get; set; } = "";
    public long Age { get; set; }
    public Point Location { get; set; } = new();
}
```

The `partial` modifier enables source generator output. It is optional (reflection derives the schema of a type that is not `partial`, and reads and creates it) but recommended, since declaration order is then captured at compile time and the type needs no reflection, so it works trimmed and under NativeAOT.

Schema inference rules (applied by both the source generator and the reflection fallback):

- `bool` → `GobFieldType.Bool`
- `long` / `int` / `short` / `sbyte` → `GobFieldType.Int`
- `ulong` / `uint` / `ushort` / `byte` → `GobFieldType.UInt`
- `double` / `float` → `GobFieldType.Float`
- `string` → `GobFieldType.String`
- `byte[]` → `GobFieldType.Bytes`
- `System.Numerics.Complex` → `GobFieldType.Complex`
- `TimeSpan` → `GobFieldType.Duration`
- `List<T>` / `T[]` / `IList<T>` → `GobFieldType.SliceOf(...)` (recursive)
- `Dictionary<K, V>` → `GobFieldType.MapOf(...)` (recursive)
- Another `[GobStruct]` class → `GobFieldType.StructOf(GobSchema.For<T>())`
- `object` → `GobFieldType.Interface`
- `BigInteger` → throws `GobEncodeException` at schema derivation

A class may lead back to itself through its properties, directly (`Node? Next`) or
through other classes (`Ping.Pong`, `Pong.Ping`), as Go's `type Node struct { Next *Node }`
does. Both paths register a schema before deriving its fields, so the property that
closes the cycle refers to the schema being built and the result is a schema that refers
to itself. Reflection keeps the schemas of one `For` call in a dictionary keyed by type;
the generator builds its schemas assign-then-fill under one lock (see below).

### Field Ordering

Field order on the wire matters for cross-language round-trips. We resolve it in this priority order:

1. **`[GobField(Order = N)]`** — explicit, authoritative. If any property has `Order` set, all must.
2. **Source generator** — captures source declaration order at compile time via `Roslyn` syntax analysis.
3. **Reflection fallback** — sorts `PropertyInfo[]` by `MetadataToken`. This matches source order on the current .NET runtimes but is not guaranteed by the ECMA spec. A warning is logged on first use if the fallback path is taken for a type that will be used in cross-language scenarios.

Mixed usage (some properties with `Order`, some without) is a compile-time error from the source generator and a runtime `GobEncodeException` from reflection.

---

## Source Generator

### Why

`MetadataToken` ordering is not guaranteed by ECMA to match source order. The source generator captures declaration order at compile time, and reports mistakes such as a mixed `[GobField(Order)]` as build errors.

### What it generates

For each `partial` type decorated with `[GobStruct]` (a `class`, `struct`, `record` or `record struct`, generic or not, nested in `partial` types of any kind or not), the generator emits a `GobSchema`, built on first use and cached, exposed through `IGobStructGenerated.Schema`. The generated part repeats the declaration's own keyword and type parameters.

For a non-generic type (with no generic containing type) it also emits:

- `__GobRead(T, int)`: the property at a schema field index, for the encoder.
- `__GobCreate(GobFieldValues)`: the factory the decoder calls. Construction, on this path and the reflection path alike: a public parameterless constructor (a struct with no public constructor has one), then settable properties set after it and `init`-only and `required` ones in an object initializer; otherwise the one public constructor whose parameters all match wire properties by name (case-insensitive) and type, as a positional record's do. A field missing from the stream, or nil, leaves its property as the constructor set it (an `init`-only property takes a fresh instance's value) and gives a constructor parameter its default. Get-only computed properties are encoded and never set. Each value is converted by `GobGenerated.Value/Struct/List/Array/Dictionary<...>`, which share the reflection path's conversions (`Poco.TryConvertValue`) and its error messages. A type neither construction applies to gets `GOB005` and no factory; decoding into it throws `GobDecodeException`.
- `__GobRegister()`, called by a `[ModuleInitializer]` (CA2255 suppressed in the generated file) in the type, or for a nested type in its outermost containing type through a chain of methods, since a privately nested type is not reachable at module level. It adds the schema, reader and factory to `GobGenerated`'s registry, keyed by `Type`.

`GobGenerated` and `GobFieldValues` are public and `[EditorBrowsable(Never)]`, for generated code only. `GobSchema.For`, the encoder (top level, fields, interface values, collections) and the decoder (`Register<T>`, nested structs) consult the registry first. On a miss the registry runs the type's module initializer once (`RuntimeHelpers.RunModuleConstructor`), for an assembly that has run no code yet.

Only `[GobStruct]` types not in the registry, that is not `partial` or generic, are read and created by reflection (`Poco`, `GobSchema.ByReflection`). Those methods carry `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]` and are reached only through `GobReflection.IsEnabled`, the feature switch `GobDotNet.Reflection.IsEnabled` (`[FeatureSwitchDefinition]`, `[FeatureGuard]` for both attributes). It is false when `RuntimeFeature.IsDynamicCodeSupported` is false (NativeAOT), and a trimmed app turns it off with `<RuntimeHostConfigurationOption Include="GobDotNet.Reflection.IsEnabled" Value="false" Trim="true" />`. When it is off, such a type throws `GobEncodeException` or `GobDecodeException` naming it and saying to declare it `partial`. No `UnconditionalSuppressMessage` hides reflection over user types. `GobDotNet.AotSmoke` (`PublishAot`, `TreatWarningsAsErrors`) round-trips the supported shapes; `AotSmokeTests` publishes it NativeAOT and trimmed when `GOBDOTNET_AOT_SMOKE=1`.

Example input:

```csharp
[GobStruct("Point")]
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}
```

Example generated output (conceptual, actual output may vary):

```csharp
partial class Point : IGobStructGenerated
{
    private static GobSchema? __gobSchema;
    private static GobSchema? __gobSchemaBuilding;

    internal static GobSchema __GobSchema
    {
        get
        {
            lock (GobSchema.GeneratedSchemaLock)
            {
                if (__gobSchema != null) return __gobSchema;
                if (__gobSchemaBuilding != null) return __gobSchemaBuilding; // a cycle
                var fields = new List<(string, GobFieldType)>(2);
                var schema = new GobSchema("Point", fields);
                __gobSchemaBuilding = schema;                  // assign...
                try
                {
                    fields.Add(("X", GobFieldType.Int));       // ...then fill
                    fields.Add(("Y", GobFieldType.Int));
                    __gobSchema = schema;
                }
                finally { __gobSchemaBuilding = null; }
                return schema;
            }
        }
    }

    static GobSchema IGobStructGenerated.Schema => __GobSchema;

    private static object? __GobRead(Point __o, int __i) => __i switch
    {
        0 => __o.X,
        1 => __o.Y,
        _ => null,
    };

    private static Point __GobCreate(GobFieldValues __f)
    {
        __f.Constructing();   // the type's own code runs from here: its errors are wrapped
        var __o = new Point();
        if (__f.Has(0)) __o.X = __f.Get<long>(0, GobGenerated.Value<long>);
        if (__f.Has(1)) __o.Y = __f.Get<long>(1, GobGenerated.Value<long>);
        return __o;
    }

    [ModuleInitializer]
    internal static void __GobRegister() =>
        GobGenerated.Register<Point>(static () => __GobSchema, __GobRead, __GobCreate, new string[] { "X", "Y" });
}
```

The schema is a property rather than a `static readonly` field because a field
initializer for `Node` would read `Node.__GobSchema` while it is still null, and
`Lazy<T>` throws when its own initialization asks for its value. Assign-then-fill
hands the in-progress schema to the property that closes a cycle. One lock,
`GobSchema.GeneratedSchemaLock`, covers every generated type: `Monitor` lets the
building thread take it again, no other thread can see a schema half filled, and two
threads building two mutually recursive types cannot deadlock. A property of a
`[GobStruct]` class that is not `partial` (or not in the compilation) uses
`GobSchema.For(typeof(T))` instead.

### Generator requirements

- Target .NET Standard 2.0 (required for Roslyn source generators).
- Use incremental source generator API (`IIncrementalGenerator`), not the legacy `ISourceGenerator`, for build performance.
- Emit diagnostics:
  - `GOB001` (warning) — `[GobStruct]` type is not `partial`; reflection, which trimmed and NativeAOT apps disable, derives its schema and reads it.
  - `GOB002` — Mixed `[GobField(Order = N)]` usage (some set, some not).
  - `GOB003` — Unsupported property type (e.g., `BigInteger`, `IntPtr`).
  - `GOB004` — `[GobStruct]` on abstract class or interface.
  - `GOB005` (warning) — `[GobStruct]` type can be encoded, not decoded into: no public parameterless constructor, and no single public constructor whose parameters all match its properties by name and type.
- Skip properties with `[GobField(Ignore = true)]`.
- Include a `GobDotNet.IGobStructGenerated` interface (`static abstract GobSchema Schema { get; }`) in the runtime library that generated types implement. `GobSchema.For<T>()` and `GobSchema.For(Type)` return the registered schema first, then (for a generic `partial` type) the generated `__GobSchema` property by reflection, then a schema derived by reflection.

### User-facing effects

- Types not marked `partial` get a `GOB001` warning and are read and created by reflection, with no behavioral difference, except that trimmed and NativeAOT apps turn reflection off and such a type then throws.
- Build-time validation catches common mistakes before runtime.

---

## Public API

### GobEncoder

```csharp
public sealed class GobEncoder
{
    /// <param name="stream">Writable stream; caller retains ownership and is responsible
    /// for disposing it. GobEncoder does not implement IDisposable.</param>
    /// <param name="codecs">Optional custom codecs keyed by unqualified Go type name.</param>
    public GobEncoder(Stream stream, IReadOnlyDictionary<string, IGobCodec>? codecs = null);

    /// <summary>
    /// Encode a value. Schema is inferred from [GobStruct] attribute, GobObject.Schema,
    /// or provided explicitly. Thread-safe: concurrent Encode calls are serialized.
    /// Throws GobEncodeException on errors.
    /// </summary>
    public void Encode<T>(T value);

    /// <summary>Encode a plain dictionary using an explicit schema.</summary>
    public void Encode(IDictionary<string, object?> value, GobSchema schema);

    /// <summary>Encode a top-level value of the Go type a GobFieldType describes: a
    /// scalar, SliceOf/ArrayOf/MapOf, StructOf, a marshaler or semantic type, or
    /// Interface for a top-level interface value. For values whose C# type does not
    /// say which Go type they are, such as a decoded top-level array (object?[]).</summary>
    public void Encode(object? value, GobFieldType type);

    /// <summary>
    /// Name the Go type a struct goes into an interface under. goName is the name Go
    /// registered the type with (e.g. "main.Point" for gob.Register(Point{})), which is
    /// package-qualified. Keyed by schema.Name, so it applies to a [GobStruct] value and
    /// a GobObject alike. In an interface slot the encoder sends a decoded GobObject's
    /// GoName first, then the registered name, then the bare schema name.
    /// </summary>
    public void Register(string goName, GobSchema schema);

    /// <summary>Register a codec for a GobEncoder/BinaryMarshaler/TextMarshaler type.
    /// typeName is the unqualified Go type name (e.g., "Time", "UUID").</summary>
    public void RegisterCodec<T>(string typeName, IGobCodec<T> codec);
}
```

### GobDecoder

```csharp
public sealed class GobDecoder
{
    /// <param name="stream">Readable stream; caller retains ownership and is responsible
    /// for disposing it. GobDecoder does not implement IDisposable.</param>
    /// <param name="codecs">Optional custom codecs keyed by unqualified Go type name.</param>
    public GobDecoder(Stream stream, IReadOnlyDictionary<string, IGobCodec>? codecs = null);

    /// <summary>
    /// What to do with a string that is not valid UTF-8: throw GobDecodeException
    /// (Strict, the default; the message names this setting) or substitute U+FFFD
    /// for each invalid sequence (Replace, lossy).
    /// </summary>
    public GobStringErrors StringErrors { get; init; }

    /// <summary>
    /// The zero-value budget: struct field slots earned per byte of message body, on
    /// top of a 1 Mi floor (ZeroValueFloor). Every decoded struct value spends its
    /// declared field count; overdrawing is a GobDecodeException naming this option.
    /// Default 64 (DefaultZeroValueBudget); 0 means the floor only; long.MaxValue
    /// skips the check; negative is an ArgumentOutOfRangeException.
    /// </summary>
    public long ZeroValueBudget { get; init; }

    /// <summary>
    /// Decode every non-nil interface value (fields, elements, map keys and values,
    /// nested and top-level) as a GobInterface: the name as sent, the cached descriptor
    /// of the concrete wire type, and the value decoded as without the option. A nil
    /// interface stays null (GobNil.Value as a map key). Default false.
    /// </summary>
    public bool WrapInterfaces { get; init; }

    /// <summary>
    /// Decode the next value from the stream.
    /// Thread-safe: concurrent Decode calls are serialized.
    /// Throws EndOfStreamException at end of stream (idiomatic .NET).
    /// Throws GobDecodeException on malformed data.
    /// </summary>
    public object? Decode();

    /// <summary>
    /// Decode and attempt to cast/map to T.
    /// Registered [GobStruct] types are created by their generated factory, or by
    /// reflection (off in trimmed and NativeAOT apps).
    /// Throws EndOfStreamException at end of stream.
    /// Throws InvalidCastException if decoded type doesn't match T.
    /// </summary>
    public T Decode<T>();

    /// <summary>
    /// Try to decode the next value. Returns false at end of stream (does not throw).
    /// Useful for loops over unknown-length streams.
    /// </summary>
    public bool TryDecode(out object? value);
    public bool TryDecode<T>(out T value);

    /// <summary>
    /// Register a C# type to receive decoded struct values of the named Go type.
    /// Properties are matched by Go field name ([GobField(Name)] honoured, case-sensitive).
    /// A decoded value is converted to the property's type (integers to any integer type
    /// they fit, double to float, Duration nanoseconds to TimeSpan, slices to arrays and
    /// lists, maps to dictionaries, a GobObject to a class); one that cannot be is a
    /// GobDecodeException naming the property and both types. Fields the class lacks are
    /// skipped, as in Go. T is any class, struct, record or record struct with a public
    /// parameterless constructor, or one public constructor whose parameters all match
    /// its properties (see Source Generator).
    /// </summary>
    public void Register<T>(string goTypeName);

    /// <summary>Register a codec for a GobEncoder/BinaryMarshaler/TextMarshaler type.</summary>
    public void RegisterCodec<T>(string typeName, IGobCodec<T> codec);
}
```

### Convenience Functions

```csharp
public static class Gob
{
    /// <summary>Encode value to byte array.</summary>
    public static byte[] Encode<T>(T value,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null);

    /// <summary>Encode dict + schema to byte array.</summary>
    public static byte[] Encode(IDictionary<string, object?> value, GobSchema schema,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null);

    /// <summary>Encode a top-level value of the described Go type to a byte array.</summary>
    public static byte[] Encode(object? value, GobFieldType type,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null);

    /// <summary>Decode first value from byte array.
    /// Throws EndOfStreamException if input is empty.</summary>
    public static object? Decode(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict,
        long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
        bool wrapInterfaces = false);

    /// <summary>Decode first value from byte array and cast to T.</summary>
    public static T Decode<T>(byte[] data,
        IReadOnlyDictionary<string, IGobCodec>? codecs = null,
        GobStringErrors stringErrors = GobStringErrors.Strict,
        long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
        bool wrapInterfaces = false);
}
```

### Codec Interface

```csharp
public interface IGobCodec
{
    /// <summary>"gob", "binary", or "text": matches Go's marshaler interface.</summary>
    string MarshalerType { get; }

    /// <summary>The .NET type the codec decodes to and encodes from.</summary>
    Type ValueType { get; }

    /// <summary>Decode boxed; null means a well-formed value ValueType cannot hold,
    /// which the decoder returns as the GobEncoded Go sent.</summary>
    object? DecodeObject(ReadOnlySpan<byte> data);

    byte[] EncodeObject(object value);
}

public interface IGobCodec<T> : IGobCodec
{
    T Decode(ReadOnlySpan<byte> data);
    byte[] Encode(T value);

    // Default implementations of the boxed members:
    Type IGobCodec.ValueType => typeof(T);
    object? IGobCodec.DecodeObject(ReadOnlySpan<byte> data) => Decode(data);
    byte[] IGobCodec.EncodeObject(object value) => Encode((T)value);
}
```

The encoder and decoder call only the boxed members, so a codec works the same
whether it is passed to a constructor (or `Gob.Encode`/`Gob.Decode`) or registered
with `RegisterCodec`. `ValueType` also lets the decoder pick a codec by destination
type (see `Register<T>`). A codec's `MarshalerType` must be one of the three kinds;
any other is an `ArgumentException` at registration.

`ReadOnlySpan<byte>` on decode avoids copies. Encode returns `byte[]` to match the wire format where the codec's output becomes a length-prefixed blob.

### Well-Known Codecs

```csharp
public static class DefaultCodecs
{
    public static readonly TimeCodec Time = TimeCodec.Instance;
    public static readonly GuidCodec Guid = GuidCodec.Instance;

    public static IReadOnlyDictionary<string, IGobCodec> All { get; }
    // Keys: "Time", "UUID"
}
```

### Exception Hierarchy

```csharp
public class GobException : Exception
{
    public GobException(string message);
    public GobException(string message, Exception inner);
}

public sealed class GobDecodeException : GobException { ... }
public sealed class GobEncodeException : GobException { ... }
```

`EndOfStreamException` (from `System.IO`) is thrown from `Decode()` when the stream is exhausted. This matches the convention of `BinaryReader` and other .NET streaming readers.

### Thread Safety

`GobEncoder` and `GobDecoder` serialize concurrent method calls via an internal lock. This is not the fastest possible approach but it matches .NET convention: users expect shared instances to work under load without surprise. If a caller has a hot path requiring parallel encoding, they should use multiple `GobEncoder` instances (one per thread) writing to separate streams or to a thread-safe output sink.

Specifically:
- `Encode`, `Register`, and `RegisterCodec` on `GobEncoder` all take the same internal lock.
- `Decode`, `TryDecode`, `Register`, and `RegisterCodec` on `GobDecoder` all take the same internal lock.
- `Gob.Encode` and `Gob.Decode` use a fresh encoder/decoder each call, so they're inherently thread-safe.
- `GobObject`, `GobSchema`, `GobFieldType`, and `GobEncoded` instances are immutable and safe to share freely.

---

## Codec Details

### TimeCodec Details

Go's `time.Time` wire format (its `MarshalBinary` bytes, sent through `GobEncoder`):

```
byte[0]:     version = 1 or 2
byte[1..8]:  seconds since January 1, year 1, UTC (int64 big-endian)
byte[9..12]: nanoseconds (int32 big-endian)
byte[13..14]: timezone offset in minutes (int16 big-endian)
              -1 = UTC sentinel (distinguishes from zone name "UTC")
byte[15]:    version 2 only: the offset's remaining seconds (int8)
```

Go writes version 2 (16 bytes) only for an offset that is not a whole number of
minutes, which in practice means local mean time (Amsterdam before 1937 was
+00:19:32).

**Decoding (Go → C#):** exactly what Go's `UnmarshalBinary` accepts: version 1 at
exactly 15 bytes, version 2 at exactly 16. Anything else is a `GobDecodeException`.
The result is a `DateTimeOffset` with the transmitted offset; the sentinel `-1` gives
`TimeSpan.Zero`. A well-formed time a `DateTimeOffset` cannot hold (a year outside 1
to 9999 in UTC or in its own offset, an offset beyond ±14 hours or not in whole
minutes, nanoseconds outside 0 to 999,999,999) decodes as the `GobEncoded` Go sent,
which re-encodes unchanged. `TimeCodec.Decode` throws for such a time;
`TimeCodec.TryDecode` returns false.

**Encoding (C# → Go):** always version 1. A `DateTimeOffset` offset is a whole number
of minutes, so nothing is narrowed. A zero offset is written as UTC. An offset of
exactly -1 minute is Go's UTC marker, which Go's `MarshalBinary` refuses to write, so
the codec throws `GobEncodeException`.

**Precision loss:** `DateTimeOffset` has 100ns tick precision; Go stores nanoseconds. Sub-tick nanoseconds (1–99ns) are truncated on decode. Round-tripping a Go time through `DateTimeOffset` is lossy at this level.

**Zone name:** Go's `time.Time` can carry a full IANA location (e.g., `"America/New_York"`). `DateTimeOffset` cannot. The zone name is lost; only the numeric offset is preserved. If preserving the zone name matters, the application layer must transmit it separately.

### GuidCodec Details

`GuidCodec` matches any Go type named `UUID` that implements `BinaryMarshaler` with the standard 16-byte RFC 4122 representation. This is compatible with the major Go UUID packages (`github.com/google/uuid`, `github.com/gofrs/uuid`, `github.com/satori/go.uuid`) without per-package configuration, because Go's gob transmits only the unqualified type name (`"UUID"`) and all three libraries produce the same 16-byte wire format.

The edge case: a Go program that defines `type MyID uuid.UUID` will transmit its type as `"MyID"`, and `GuidCodec` won't match by name. Applications can register a codec under that custom name using the same `GuidCodec` implementation if desired.

**Byte order:** `System.Guid` stores the first three fields in little-endian but serializes in mixed order via `ToByteArray()`. `GuidCodec` uses `Guid(ReadOnlySpan<byte>, bool bigEndian: true)` (available in .NET 8+) for direct RFC 4122 big-endian construction, avoiding the need for manual byte shuffling.

### TimeSpan vs. go.Duration Precision

Go's `time.Duration` is `int64` nanoseconds. `TimeSpan` has 100ns tick precision. Values with sub-tick nanoseconds are truncated on decode. This is expected behavior and is documented on the `GobFieldType.Duration` member.

---

## Implementation Plan

### Phase 1 — Codec Layer (`Codec.cs`)

Implement stream-level primitive encoding and decoding. All functions are pure (no stream state beyond position). Thread safety is provided at the `GobEncoder`/`GobDecoder` level; `GobReader`/`GobWriter` themselves are not thread-safe and are used internally only.

**Do NOT use `BinaryReader`/`BinaryWriter`** — they default to little-endian and lack gob's variable-length encoding. Implement `GobReader`/`GobWriter` manually using `Span<byte>` operations.

**Writer:**

```csharp
internal sealed class GobWriter(Stream stream)
{
    public void WriteUInt(ulong value);
    public void WriteInt(long value);
    public void WriteFloat(double value);
    public void WriteComplex(Complex value);
    public void WriteBool(bool value);
    public void WriteString(string value);
    public void WriteBytes(ReadOnlySpan<byte> value);
    public void WriteRaw(ReadOnlySpan<byte> bytes);
}
```

**Reader:**

```csharp
internal sealed class GobReader(Stream stream)
{
    public ulong ReadUInt();       // throws EndOfStreamException at EOF
    public long ReadInt();
    public double ReadFloat();
    public Complex ReadComplex();
    public bool ReadBool();
    public string ReadString();
    public byte[] ReadBytes();
    public byte[] ReadRaw(int n);
}
```

Unsigned int read algorithm:

```
b = read_byte()
if b <= 0x7F: return b
n = 256 - b  // number of following bytes
read n bytes, big-endian → ulong
```

Float decode: read as uint → to 8-byte big-endian buffer → byte-reverse → IEEE 754.

**Test this layer in isolation before moving on.** Every edge case (0, 127, 128, 255, 256, 2^32, 2^63-1, 2^64-1, -1, -128, NaN, Inf, empty string, unicode) should have a unit test.

### Phase 2 — Wire Types (`Wire.cs`)

Define wire type records and `DecodeWireType(GobReader reader)`.

Bootstrap type ID constants:

```csharp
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
    public const int FirstUserId = 65;   // Go's firstUserId is 64; starting at 65 is harmless
}
```

Wire type records (using C# `record` for value equality, useful in testing):

```csharp
internal record CommonType(string Name, int Id);
internal record FieldWireType(string Name, int Id);
internal record StructWireType(CommonType Common, IReadOnlyList<FieldWireType> Fields);
internal record SliceWireType(CommonType Common, int Elem);
internal record ArrayWireType(CommonType Common, int Elem, int Len);
internal record MapWireType(CommonType Common, int Key, int Elem);
internal record MarshalerWireType(CommonType Common);  // shared for gob/binary/text

internal sealed record WireType(
    ArrayWireType? ArrayT = null,
    SliceWireType? SliceT = null,
    StructWireType? StructT = null,
    MapWireType? MapT = null,
    MarshalerWireType? GobEncoderT = null,
    MarshalerWireType? BinaryMarshalerT = null,
    MarshalerWireType? TextMarshalerT = null);
```

`DecodeWireType` reads delta-encoded fields (same gob struct protocol), dispatching on field number 0–6.

### Phase 3 — Decoder (`Decoder.cs`)

**Message framing:**

```csharp
ulong byteCount = reader.ReadUInt();
byte[] msgBytes = reader.ReadRaw((int)byteCount);
using var ms = new MemoryStream(msgBytes);
var msgReader = new GobReader(ms);
long typeId = msgReader.ReadInt();
// typeId < 0 → type definition; typeId > 0 → value
```

Using `MemoryStream` for message-scoped reading is idiomatic and gives us bounds-checking (reads past the end throw `EndOfStreamException`, surfaced as `GobDecodeException` by the decoder wrapper).

**Type registry:** `Dictionary<int, WireType?>` where `null` marks bootstrap types (1–23).

**Value dispatch:**

1. Bootstrap INT (2): read singleton wrapper `0x00`, then `ReadInt()` → `long`.
2. Bootstrap UINT (3): `0x00` + `ReadUInt()` → `ulong`.
3. Bootstrap BOOL (1): `0x00` + `ReadBool()` → `bool`.
4. Bootstrap FLOAT (4): `0x00` + `ReadFloat()` → `double`.
5. Bootstrap COMPLEX (7): `0x00` + `ReadComplex()` → `Complex`.
6. Bootstrap STRING (6): `0x00` + `ReadString()` → `string`.
7. Bootstrap BYTES (5): `0x00` + `ReadBytes()` → `byte[]`.
8. User type: look up `WireType`, dispatch on variant.

**Struct decoding:**

1. Pre-populate all fields with zero values (false, 0, 0.0, "", null, etc.).
2. Read delta-encoded field numbers: `int delta = (int)reader.ReadUInt()`.
3. While delta != 0: `fieldIndex = prevIndex + delta; prevIndex = fieldIndex`.
4. Decode field value by field type ID; advance to next delta.
5. Build `GobObject` or populate registered POCO (using generator output if available).

**Zero values for pre-population:**

- `bool` → false; `long` → 0L; `ulong` → 0UL; `double` → 0.0; `string` → ""; `byte[]` → `[]`.
- `List` → empty list; `Dictionary` → empty dict; struct → `GobObject` with empty fields; `object` → null.

**Interface decoding** (the hardest part — see Lessons Learned):

The decoder holds one message at a time in a shared buffer, as Go's does. Every read
in a value is bounded by the message; running out mid-value is a `GobDecodeException`.

1. `string typeName = buf.ReadString()` — if empty, nil interface → return null. A name
   longer than 1024 bytes is rejected, as Go rejects it.
2. Read the type sequence (`DecodeTypeSequence(isInterface: true)`), mirroring Go's
   `decodeTypeSequence`. When the buffer is empty, pull the next message from the
   stream. Read an int: if positive, it is the concrete type ID, and the loop ends.
   If negative, decode the wire type for `-id`. Then, if the buffer is not empty, read
   and skip one uint (the byte count Go writes when it flushes a nested definition).
   ```
   loop:
     if buf.IsEmpty: ReceiveMessage()          // EOF here is a GobDecodeException
     long id = buf.ReadInt()
     if id >= 0: return id                     // the concrete type ID
     ReceiveType(-id)                          // rejects id < 64 or already defined
     if !buf.IsEmpty: buf.ReadUInt()            // skip the chunk length
   ```
   At the top level a concrete type's first definition ends the message, so the value
   continues in a later one. Inside another interface's concrete value, each
   definition is followed by a length prefix.
3. Read the `uint byteCount` and **ignore it**: it covers only the value's first chunk
   when the concrete type has nested definitions of its own.
4. Decode the value (`DecodeValue(concreteTypeId)`) in place on the shared buffer.
   A struct ends at its 0 delta or at the end of the buffer.

**Top-level values** follow the same loop with `isInterface: false`: a value message
must hold only the type ID once a definition is read, or the decoder reports extra
data. End of stream before the first byte of a message is `EndOfStreamException`
(`TryDecode` returns false); end of stream anywhere else, including after type
definitions but before their value, is a `GobDecodeException`.

**Limits.** Only the zero-value budget's rate is configurable (`ZeroValueBudget`).

| Limit | Value | Go |
|---|---|---|
| Message length | 1 GiB (`MaxMessageLength`); a bad length or a cut frame is fatal, every later call throws | 8 GiB on 64-bit (`tooBig`) |
| Nesting (structs, collections, interfaces) | 10,000, or less if the thread stack runs short | none; Go's stack grows |
| Interface name | 1024 bytes; the encoder refuses a longer one | 1024 |
| Map keys | hashed with a per-process seed; a map whose keys are distinct in Go but equal in .NET is an error | none |
| Type IDs | must fit in `int` | `int32` |
| Element counts | must fit in the message; pre-allocation capped by a budget of one element per message byte | "length exceeds input size" |
| Zero-value budget (struct fields decoded) | 1 Mi (1,048,576) plus 64 per byte of message body, over the decoder's life (`ZeroValueFloor`, `ZeroValueBudget`) | none |

Go omits zero fields, so a value of a 50,000-field struct can take two bytes, yet the
decoder fills in all 50,000 zero values (Go's own decoder writes into a struct the
caller allocated, so it does no such work). Every decoded struct value, nested ones
included, spends its declared field count from one budget per decoder; every message
read, type definitions included, adds 64 per byte of its body (the length prefix
does not count). Past the budget, decoding throws `GobDecodeException` naming
`ZeroValueBudget`. A stream needs about one byte for every 64 fields: 20,000 values
of a 300-field struct with three fields set decode well within it, but all-zero
values do not pay their way. The threshold is shared with pygob and gobts:
`make([]Wide300, 5156)`, all zero, decodes and 5,157 elements do not (fixtures
`zero_value_budget_fits` and `zero_value_budget_exceeds`; the arithmetic is in the
generator's `genWide300`). `ZeroValueBudget = 0` leaves the floor alone, and
`long.MaxValue` skips the check rather than doing arithmetic that would overflow;
other large rates saturate. Each
struct type's zero value is built once (its boxed zeros and one shared name→position
map), and each decoded value copies it.

A `StackOverflowException` cannot be caught in .NET, so value nesting and schema
building check `RuntimeHelpers.TryEnsureSufficientExecutionStack()` and throw a
`GobDecodeException` (or, on the encoder, a `GobEncodeException`) instead. Its message
says the thread's stack ran out and how to get more: a level takes about 1 KiB, so a
`new Thread(work, maxStackSize: 16 * 1024 * 1024)` reaches the 10,000-level limit. The
decoder stays recursive; an iterative rewrite is not planned.

**Schema reconstruction:** Convert `StructWireType` → `GobSchema` (walk field type IDs recursively through `typeRegistry`). Each type ID's descriptor is built once and cached; a struct's schema, and a slice, array or map descriptor, goes into the cache before its fields or element are resolved, so a type that contains itself (`type Node struct { Next *Node }`, or `type S []S` with no struct in the loop) gets a descriptor that refers to itself.

### Phase 4 — Encoder (`Encoder.cs`)

**Type registries:**

- `Dictionary<GobSchema, int> _schemaRegistry`: representative schema → type ID (dedup). Each schema maps to a representative (a reference-keyed cache first, then a comparison with the representatives that share its name and field count): two schemas share one exactly when their definitions are identical, the same name (empty included), field names in order, and field types compared co-inductively by wire identity. A name alone does not identify a type (Go's `a.Pair` and `b.Pair` both arrive as `Pair`, and Go sends some struct types unnamed), and neither does a schema object (Go refuses one Go type reached through two IDs in one field).
- `Dictionary<CollectionKey, int> _collectionRegistry` — collection signature → type ID, where `CollectionKey` is a record capturing kind + element/key/value type IDs.
- `Dictionary<GobSchema, string> _interfaceNames`: the Go name `Register` gave, by representative schema.
- `int _nextId = BootstrapTypeIds.FirstUserId`.
- Each `Encode` call runs all or nothing: what it writes is staged in a buffer and copied to the stream when it succeeds, and an undo log of the registry entries it added is replayed, with `_nextId` restored, when it throws.

**Message emission using MemoryStream:**

Build each message's payload into a `MemoryStream`, then write `uint length` + the buffered bytes in one go. This avoids the need to compute encoded length ahead of time:

```csharp
using var payloadMs = new MemoryStream();
var payloadWriter = new GobWriter(payloadMs);
payloadWriter.WriteInt(typeId);              // or -typeId for type defs
payloadWriter.WriteRaw(structPayloadBytes);  // the body
byte[] payload = payloadMs.ToArray();

_outerWriter.WriteUInt((ulong)payload.Length);
_outerWriter.WriteRaw(payload);
```

**Struct encoding:**

1. `EmitTypeDefinition(schema)` → typeId (idempotent via registry lookup).
2. Encode payload into a `MemoryStream`.
3. `EmitValue(typeId, payload)`. The payload buffer starts with the type ID, so an
   interface field that has to define its concrete type can flush it as a complete
   message (see Interface field encoding).

**Struct payload encoding:**

- `int prevFieldIndex = -1;`
- For each field (by index in schema.Fields):
  - Get value (a getter's exception becomes `GobEncodeException`); if zero-valued → skip. A value of a C# type its Go kind does not take is `GobEncodeException`, never a conversion (`EncodeValues`); the exception carries the path to the value (`S.Items[1].X`), added by exception filters at each level.
  - `int delta = fieldIndex - prevFieldIndex;`
  - Write delta as uint; write field value; `prevFieldIndex = fieldIndex`.
- Write terminator `0x00`.

**Field value encoding** (by field type):

- Primitives: direct `WriteInt`, `WriteUInt`, etc.
- String: `WriteString`; Bytes: `WriteBytes`.
- Nested struct: `EncodeStructPayload(...)` (unwrapped, no type-def emission here).
- Slice: `WriteUInt(count)` + each element.
- Array: `WriteUInt(count)` + each element, like a slice, but the count must equal the type's length wherever the array goes (Go rejects any other: "length mismatch in decodeArray"); any other count, null outside a struct field included, throws `GobEncodeException`.
- Map: `WriteUInt(count)` + each key-value pair.
- Interface: `EncodeInterfaceValue(value, writer)` — in struct fields, slice and map
  elements alike; a nil element is an empty name.
- SemanticType: convert to wire primitive, encode that.

**Interface field encoding** mirrors Go's `encodeInterface`:

1. Get concrete type name and wire type: from a `GobInterface`'s `GoName` and `Type`,
   or for a struct, in order, a decoded `GobObject`'s `GoName`, the name `Register`
   gave the schema's name, or the schema's own name.
   `WriteString(goName)` — the name Go registered the type under.
2. Define the concrete type if the stream has not seen it. Each definition is
   appended (`-id` + wire type) to the buffer holding the interface, and that buffer is
   then flushed into the enclosing sink as `uint length` + bytes. At the top level the
   sink is the stream, so the flush ends the message and the value continues in the
   next one. Inside another interface's concrete value, the sink is that interface's
   buffer, so the flush becomes a delimited chunk.
3. `WriteInt(typeId)` — the concrete type ID.
4. Encode the concrete value into a buffer of its own (with this interface's buffer as
   the sink for any nested definitions), then write `uint length` + bytes. A struct
   payload has no singleton wrapper; any other value has one (`0x00` + value).

A top-level `GobInterface` is a top-level interface value, as Go's `Encode(&x)` with
`x any` sends: a value message with type ID 8, the singleton delta, then the interface
value as above.

A recursive schema (a decoded `GobObject` whose field type refers back to its own
schema) reserves its type ID when the cycle is found and sends the definition once its
fields are known, still ahead of the value. A collection that contains itself (`type S
[]S`, described with `SliceOf(() => S)`) does the same: it gets its ID when the walk
meets the same descriptor again while still resolving its element, and is identified by
reference from then on. Other collections keep children-first IDs and structural keys,
so their bytes are unchanged. An encode abandoned by an exception forgets any ID it
reserved without writing the definition.

**Zero-value detection:**

- `null` → always zero.
- `bool` → false.
- `long` / `int` / etc. → 0.
- `double` → 0.0.
- `string` → "".
- `byte[]` → empty array.
- `Complex` → `Complex.Zero`.
- `TimeSpan` → `TimeSpan.Zero`.
- Slices and maps → empty; structs and arrays → never zero (Go sends a struct or array field whenever it exists; only null is omitted).

**CommonType empty-name shortcut:**
When encoding slice/array/map wire types, `CommonType.Name` is empty (zero value) — omit it entirely, encode `Id` field with delta=2 (skipping field 0).

### Phase 5 — Public API and Source Generator

- Implement `Gob.Encode<T>` / `Gob.Decode<T>` as thin wrappers over `GobEncoder` / `GobDecoder` with `MemoryStream`.
- Implement `GobSchema.For<T>()`:
  1. Check the `GobGenerated` registry (generator output, registered by module initializers).
  2. Fall back to reflection if absent, behind the `GobDotNet.Reflection.IsEnabled` switch.
- Implement type registration for decoder.
- Implement source generator in separate `GobDotNet.SourceGenerators` project.

### Phase 6 — Codecs

Implement `TimeCodec` and `GuidCodec`. Reference Python port's `codecs.py` for wire format details.

### Phase 7 — Benchmarks

Implement `BenchmarkDotNet` suite comparing gobdotnet vs. `Newtonsoft.Json` on:

- Scalar encode/decode throughput.
- Small struct (`Point`: two int fields).
- Nested struct (3 levels deep).
- Slice of 1000 structs.
- Map of 1000 key-value pairs.
- Round-trip end-to-end.

Target: **within 2× of Newtonsoft.Json** for equivalent payloads. We do NOT claim to match MessagePack-CSharp or similar high-performance serializers. The benchmarks exist to catch performance regressions, not to compete on raw speed.

---

## Testing Strategy

Four validation layers, each catching different classes of bugs.

### Layer 1: Go → C# (Decoder Tests)

The `testdata/` directory is **copied** from the Python port at project start. The `.gob` and `.json` sidecar files were originally generated by `tests/generate_testdata.go`. The copied files evolve independently after project start — any new cases added to the Python port must be manually ported over (or regenerated by running our local copy of `generate_testdata.go`).

Parametrize `DecoderTests.cs` over all `.gob` files:

```csharp
[Theory]
[MemberData(nameof(AllTestCases))]
public void DecodesGoGeneratedGob(string testName)
{
    var (gobBytes, expected) = TestData.Load(testName);
    var result = Gob.Decode(gobBytes, DefaultCodecs.All);
    AssertMatchesJson(expected, result);
}
```

### Layer 2: C# → C# (Round-Trip Tests)

Encode a C# value → decode it → assert equality.

```csharp
[Fact]
public void RoundTrip_StructWithAllFieldTypes()
{
    var original = new Point { X = 22, Y = -33 };
    var bytes = Gob.Encode(original);
    var decoded = Gob.Decode<Point>(bytes);
    Assert.Equal(original.X, decoded.X);
    Assert.Equal(original.Y, decoded.Y);
}
```

These catch asymmetric encoder/decoder bugs but NOT symmetric ones.

### Layer 3: C# → Go Cross-Validation (GoVerify Tests)

`tests/go_verify/main.go` is **copied** from the Python port at project start. It reads stdin gob → decodes → writes JSON. After the initial copy it lives in this repo and evolves on its own schedule.

```csharp
[SkippableTheory]
[InlineData("scalar_int")]
[InlineData("scalar_string")]
[InlineData("struct_simple")]
// ...
public async Task GoVerifiesEncodedOutput(string testName)
{
    Skip.If(!GoIsAvailable());
    var bytes = EncodeForTest(testName);
    var result = await RunGoVerify(testName, bytes);
    Assert.True(result.Ok, result.Error);
}
```

This is the authoritative proof that C# produces Go-compatible output. Tests are skipped (not failed) when Go is not on `PATH`, so they never break CI in Go-free environments.

### Layer 4: Property-Based Tests

`FsCheck.Xunit` fuzzes the core round-trip property `decode(encode(x)) == x` across arbitrary `[GobStruct]` POCOs. Given the complexity of delta encoding, zero-value omission, and float byte-reversal, property tests catch edge cases the example-based checklist misses.

```csharp
[Property]
public void RoundTripsAnyPoint(long x, long y)
{
    var original = new Point { X = x, Y = y };
    var bytes = Gob.Encode(original);
    var decoded = Gob.Decode<Point>(bytes);
    Assert.Equal(x, decoded.X);
    Assert.Equal(y, decoded.Y);
}
```

Property tests run in every CI build but with a smaller iteration count than local nightly runs.

### Thread Safety Tests

Stress tests in `ThreadSafetyTests.cs`:

- 100 threads concurrently calling `Encode` on a shared `GobEncoder` to a `MemoryStream`; verify output is well-formed and contains exactly N messages.
- 100 threads concurrently calling `Decode` on a shared `GobDecoder` reading from a pre-populated stream; verify all values are retrieved exactly once.
- Concurrent `Register` and `Encode` calls verify no race in type ID assignment.

### Test Coverage Checklist

- [ ] All 8 bootstrap scalar types (bool, int, uint, float, complex, string, bytes)
- [ ] Boundary values: 0, 127/128, -1, max long, min long, max ulong, NaN, +Inf, -Inf
- [ ] Empty string, empty byte[], unicode strings (multi-byte UTF-8)
- [ ] All collection types: slice, array, map, nested
- [ ] Empty collections ([], {})
- [ ] Struct with all field types
- [ ] Nested struct (struct containing struct)
- [ ] Zero-value field omission: encode → decode → omitted fields have zero values
- [ ] Delta encoding: non-sequential field indices (field 0 present, field 1 omitted, field 2 present)
- [ ] Interface fields: concrete struct, primitive, nil interface
- [ ] Interface type re-registration (same type used in multiple fields)
- [ ] `GobEncoder` / `BinaryMarshaler` / `TextMarshaler` types with and without codec
- [ ] `TimeCodec`: UTC, positive offset, negative offset, 30-minute offset, epoch, nanosecond precision loss, non-whole-minute offset truncation
- [ ] `GuidCodec`: all-zeros, random UUID, compatibility with `google/uuid`, `gofrs/uuid`, `satori/go.uuid`
- [ ] Type definition idempotency: same schema used twice emits one type def
- [ ] Collection type deduplication: `[]int` used in two fields → one type ID
- [ ] Multiple values in single stream
- [ ] Streaming: decode before encode completes (if stream is seekable)
- [ ] End-of-stream: `Decode()` throws `EndOfStreamException`; `TryDecode` returns false
- [ ] Error: truncated stream (mid-message, mid-uint, mid-string)
- [ ] Error: unknown type ID
- [ ] Error: type mismatch on encode (field type vs. value type)
- [ ] Error: missing interface registration
- [ ] Error: missing codec for GobEncoder type
- [ ] Error: `BigInteger` property on `[GobStruct]` POCO → `GobEncodeException`
- [ ] Source generator: emits correct schema, diagnostic `GOB001` fires on non-partial class
- [ ] Thread safety: concurrent encode/decode stress tests pass under `ThreadSanitizer`-equivalent tooling
- [ ] Property tests: round-trip holds for generated POCOs
- [ ] Go→C# for all testdata/*.gob files (parametrized)
- [ ] C#→Go for all supported test cases (via go_verify)

---

## Lessons Learned from the Python Port

These are the gotchas that cost the most time during Python implementation. Address them explicitly in the C# implementation.

### 1. Interface Fields Use Two Different Framing Schemes

Go's encoder writes a concrete type's definition into the buffer holding the interface value and flushes that buffer. At the top level the flush ends the message: the message holds the outer value up to the interface name plus the first definition, each further definition is a message of its own, and the value continues in the next message, starting with the concrete type ID. Inside another interface's concrete value, the flush goes into the enclosing buffer instead, so each definition is followed by a uint length prefix that a decoder skips.

So the decoder must keep one shared message buffer and pull the next message when it runs out mid-value, and the encoder must build each value message in a buffer that starts with the type ID so a mid-value flush is a complete message. An earlier "deferred message" design, which cut the struct body at the interface and sent the value as a separate message, lost every field after the interface and could not nest; Go rejected it.

### 2. Empty `CommonType.Name` for Collection Types

Go's gob omits the `Name` field of `CommonType` for collection types (slice, map, array) because it's empty. This means when encoding/decoding collection wire types, the field delta for the `Id` field is **2** (skipping past the absent `Name` at index 0). Silent bug: decoding wrong deltas results in wrong type IDs.

### 3. Zero-Value Omission Is Not Optional

Structs with zero-value fields must **omit** those fields from the wire. When decoding, fields never transmitted must be filled with their zero value. Pre-populating all fields before the decode loop avoids leaving them as `null` / unset.

### 4. First Field Delta Is 1, Not 0

Field numbering starts from -1, so the first field (index 0) has delta `0 - (-1) = 1`. Delta=0 is the struct terminator. An off-by-one causes every field after the first to be decoded into the wrong slot.

### 5. Float Encoding Is Byte-Reversed IEEE 754

Gob's float format is NOT standard IEEE 754 big-endian. The 8 bytes of the float64 representation are **reversed** before encoding as a uint. The rationale is that small floats have many trailing zero bytes after reversal, which the uint encoding then compresses. Forgetting the reversal produces wrong values for every float except 0.0.

### 6. Top-Level Non-Struct Values Are Singleton-Wrapped

When encoding a top-level `int`, `string`, `bool`, etc., Go wraps it: the value message payload is `0x00 encoded_value`. The `0x00` is the struct terminator... but for a singleton it precedes the value. All top-level values in gob are conceptually struct fields; non-structs use this synthetic wrapper.

### 7. Go's First User Type ID Is 64; This Encoder Starts at 65

Go's `firstUserId` constant is 64, and the first type a fresh Go process defines gets ID 64. The Python and C# encoders start at 65, which Go's decoder accepts (any unused ID from 64 up is valid) and which their byte-level tests depend on. Go's IDs also accumulate across every encoder in a process, so byte-level comparison against Go-generated `.gob` files is reliable only for scalars (no user type IDs).

### 8. Type Definition Idempotency

The same schema used in multiple struct fields must emit **one** type definition message, not two. Track schema definitions and collection signatures in registries. Duplicates cause Go's decoder to return "type already defined". Struct schemas are keyed by definition, not by name: two schemas with one name and other fields (Go's `a.Pair{X, Y}` and `b.Pair{Y, X}`, or the unnamed `A2` and `B2` of `TwoMaps{MA map[string]A2; MB map[string]B2}`) are two types, and giving them one ID swaps fields or makes Go reject the stream ("field numbers out of bounds"); two schema objects with one definition are one type.

### 9. Collection Type Registry Uses Structural Signature

Slice, map, and array type IDs are keyed by structural signature (e.g., `("slice", 2)` for `[]int`) not by position. Two fields of type `[]string` share a type ID. The registry key must include the full element/key/value structure.

### 10. Nested Struct Fields Are Unwrapped

When encoding a nested struct as a field value within an outer struct, the inner struct's payload is **not** wrapped in a type-def message or a byte-count prefix. It's just the raw delta-encoded field bytes + `0x00` terminator.

### 11. Interface Concrete Value Has an Inner Byte-Count Wrapper

After the concrete type ID comes a `uint N` byte count, then the value. Go's decoder reads and ignores it, and so must ours: when the concrete value itself holds an interface whose type is new, Go flushes the value's buffer mid-way, and `N` covers only the first chunk. Decode the value in place instead.

### 12. Bool Must Be Checked Before Int (and Unsigned Before Signed)

When the schema says `BOOL`, encode as bool. When inferring from value alone, don't attempt to cast `bool` as `long`. For value-type dispatch: check `bool` → `long` / `ulong` in that order.

### 13. Map Encoding Order Is Non-Deterministic

Go's map iteration order is random; .NET `Dictionary<K,V>` is insertion-ordered in practice but not guaranteed. Both are "correct" gob, but byte-level test comparisons of map-containing types are flaky. Use structural value comparison instead.

### 14. Signed vs. Unsigned Int for the Same Bit Width

Go's `int` and `uint` have the same wire width but different type IDs (INT=2, UINT=3). The schema must track signedness. When reconstructing schemas from wire types during decode, record the original type ID.

### 15. `TimeSpan` Precision Mismatch

Go `time.Duration` is `int64` nanoseconds. .NET `TimeSpan` has 100ns tick precision. Sub-tick nanoseconds are truncated on decode. Document this on `GobFieldType.Duration` and `TimeCodec`.

### 16. The go_verify Test Harness Is Invaluable

Run the Go cross-validation tests frequently, not just at the end. They catch subtle wire-format bugs (wrong byte ordering, wrong framing, wrong delta arithmetic) that C#-only round-trip tests would miss entirely because both encoder and decoder have the same bug.

---

## C#-Specific Design Decisions

### Records for Wire Type Structs

`record` types get value-based equality for free, which is useful for testing wire type decoding.

### Source Generator for `[GobStruct]`

Primary path for schema derivation, reading and creation. Reflection is the fallback for non-partial and generic classes, off in trimmed and NativeAOT apps. See [Source Generator](#source-generator).

### Stream Ownership

Caller always owns the stream. `GobEncoder` and `GobDecoder` do NOT implement `IDisposable`. They do not maintain buffered state across calls (each message is assembled in a `MemoryStream` and flushed immediately). The caller is responsible for disposing the underlying stream.

### Nullable Reference Types

Enable `<Nullable>enable</Nullable>`. Interface values decode as `object?`. Collection elements are `object?` in `GobObject` values. Annotate all public API carefully.

### BinaryReader/BinaryWriter vs. Manual

Do NOT use `BinaryReader`/`BinaryWriter` — they default to little-endian and lack gob's variable-length encoding. Implement `GobReader`/`GobWriter` manually using `Span<byte>` primitives.

### MemoryStream for Message Framing

Build each outgoing gob message into a `MemoryStream` to get the byte count for the uint length prefix without pre-computing. This is clean, idiomatic, and avoids double-encoding.

### Struct vs. Class for GobSchema Fields

Use `(string Name, GobFieldType Type)` value tuples for schema fields rather than a dedicated `GobField` class. Keeps schemas lightweight.

### Sealed Classes

Seal all internal implementation classes (`GobReader`, `GobWriter`, internal registry classes). Seal public API classes where extension doesn't make sense (`GobEncoded`, `GobSchema`, `GobObject`).

### Target .NET 8+

Use:

- `System.Numerics.Complex` (available since .NET 1.0).
- `ReadOnlySpan<byte>` for buffer operations.
- `Guid(ReadOnlySpan<byte>, bool bigEndian)` constructor (added in .NET 8).
- `ArgumentNullException.ThrowIfNull(...)` for parameter validation.
- Collection expressions `[]` and `[..]`.
- `required` properties on `[GobStruct]` POCOs (optional, user's choice).
- `IIncrementalGenerator` for the source generator.

---

## Project Setup

```xml
<!-- GobDotNet/GobDotNet.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AllowUnsafeBlocks>false</AllowUnsafeBlocks>
    <RootNamespace>GobDotNet</RootNamespace>
    <IsAotCompatible>true</IsAotCompatible>
  </PropertyGroup>
</Project>

<!-- GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>
    <IncludeBuildOutput>false</IncludeBuildOutput>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.*"
                      PrivateAssets="all" />
  </ItemGroup>
</Project>

<!-- GobDotNet.Tests/GobDotNet.Tests.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="xunit" Version="2.*" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.*" />
    <PackageReference Include="Xunit.SkippableFact" Version="1.*" />
    <PackageReference Include="FsCheck.Xunit" Version="2.*" />
    <ProjectReference Include="../GobDotNet/GobDotNet.csproj" />
  </ItemGroup>
  <ItemGroup>
    <Content Include="testdata/**" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>

<!-- GobDotNet.Benchmarks/GobDotNet.Benchmarks.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <OutputType>Exe</OutputType>
    <Optimize>true</Optimize>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="BenchmarkDotNet" Version="0.13.*" />
    <PackageReference Include="Newtonsoft.Json" Version="13.*" />
    <ProjectReference Include="../GobDotNet/GobDotNet.csproj" />
  </ItemGroup>
</Project>
```

Test runner: **xUnit**. Use `[Theory] + [MemberData]` for parametrized tests. Use `Xunit.SkippableFact` for Go cross-validation tests that skip when Go is not on PATH.

Commands:

```bash
dotnet test                                           # run all tests
dotnet test --filter "Category=GoVerify"              # only cross-validation
dotnet test GobDotNet.Tests --logger "console;verbosity=detailed"
dotnet run -c Release --project GobDotNet.Benchmarks  # run benchmarks
(cd GobDotNet.Tests && go run generate_testdata.go)   # regenerate testdata
(cd GobDotNet.Tests && go run ./go_verify struct_simple < testdata/struct_simple.gob)  # manual verifier check
```

---

## Benchmarks

`GobDotNet.Benchmarks` uses `BenchmarkDotNet` to compare against `Newtonsoft.Json` across representative payload shapes. We do NOT claim to match MessagePack-CSharp or similar high-performance serializers. The **rough target is within 2× of Newtonsoft.Json** for equivalent payloads.

Benchmark scenarios:

- `Scalar_Int` — encode/decode a single `long`.
- `Scalar_String` — encode/decode a 64-char string.
- `Struct_Point` — encode/decode a 2-field struct.
- `Struct_Person_Nested` — encode/decode a 3-level nested struct.
- `Slice_Of_1000_Structs` — encode/decode `List<Point>` with 1000 elements.
- `Map_Of_1000_Entries` — encode/decode `Dictionary<string, int>` with 1000 entries.
- `RoundTrip_MixedPayload` — realistic payload with mixed types.

Benchmarks run on every release candidate to catch performance regressions. Results are committed under `GobDotNet.Benchmarks/results/` for historical tracking.

---

## Limitations

Documented limitations (equivalent to those in the Python port plus C#-specific items):

- **Non-struct interface values need a `GobInterface`, or `WrapInterfaces`.** By default a decoded interface value other than a struct does not keep its Go name, so re-encoding a decoded struct whose interface field holds a number, string, slice or map needs the value wrapped in a `GobInterface` naming the Go type. `GobDecoder.WrapInterfaces` (and `Gob.Decode(..., wrapInterfaces: true)`) decodes every non-nil interface value, structs included, as a `GobInterface` with the name Go sent, the cached descriptor of the concrete wire type and the value, which re-encodes as it came. `GobInterface` equality is by (GoName, Value), so interface-keyed maps keep Go's distinct keys.
- **`interface{}` encoding requires type registration.** For Go→C# decoding, `Register()` is not needed: the gob stream embeds inline type definitions, and a struct decoded from an interface keeps its Go name as `GobObject.GoName`. For C#→Go encoding of interface fields, call `encoder.Register(goName, schema)` so the encoder sends the name Go registered (`"main.Point"`) rather than the bare schema name. Nothing is registered automatically, `[GobStruct]` classes included.
- **No pointer types.** Go pointers are transparent in gob; gobdotnet does not model pointers.
- **No channel, function, or unexported fields.** Go's `encoding/gob` rejects these; gobdotnet follows suit.
- **A top-level array needs its type to re-encode.** Go `[3]int` sent on its own decodes to an `object?[]` of 3 elements, whose C# type does not say it was an array; `GobEncoder.Encode(value, GobFieldType)` (and `Gob.Encode(value, type)`) writes a top-level value of any described type. An array inside a decoded struct keeps `ArrayOf` in the struct's schema and re-encodes as an array with no help.
- **Map ordering.** Go map iteration order is random; byte-level comparison of map-containing gob streams is unreliable. Decode and compare values instead.
- **64-bit integers only.** `BigInteger` is not supported as a `[GobStruct]` property type and throws `GobEncodeException` at schema derivation. This is fail-loud, not silent truncation.
- **`time.Duration` decodes to `TimeSpan` with 100ns precision.** Go nanoseconds below the .NET tick (100ns) are truncated.
- **`time.Time` values `DateTimeOffset` cannot hold.** Go `time.Time` spans far more years than `DateTimeOffset` (1 to 9999), and its offset can be any number of seconds (local mean time). Such a time decodes as the `GobEncoded` Go sent, which re-encodes unchanged; it is never an error and never silently altered.
- **Zone name loss.** Go `time.Time` can carry an IANA zone name (e.g., `"America/New_York"`); `DateTimeOffset` cannot preserve this. Only the numeric offset survives.
- **Schema evolution.** Adding or removing struct fields is safe: unknown fields from Go are silently ignored; missing fields are filled with zero values. This is a gob protocol guarantee that gobdotnet inherits.
- **Byte-level comparison is limited to scalars.** Because Go's global type registry accumulates IDs across a process, Go-generated `.gob` files for non-scalar types have different type IDs than a fresh gobdotnet encoder produces. Use `go_verify` cross-validation for these cases.

---

## Out of Scope (For Now)

- Async streaming API (`EncodeAsync`, `DecodeAsync`).
- Go interface types other than `interface{}` (typed interfaces).
- `chan`, `func`, pointer types (not encoded by gob).
- Versioning / schema evolution across type definition changes beyond gob's native behavior.
- NuGet package publishing.
- Preserving full IANA zone names for `time.Time` (application-layer concern).

---

## Cross-Language Design Intent

gobdotnet's type descriptor model — `SliceOf`, `MapOf`, `ArrayOf`, `GobFieldType.Int`, `GobFieldType.String`, etc. — mirrors the Python port's design so that the mental model transfers across languages. The goal is that sister libraries (Python, TypeScript, C#, and future ports) use the same names and concepts, with each being idiomatic in its host language.

| Concept | Python (pygob) | C# (gobdotnet) |
|---|---|---|
| Slice descriptor | `SliceOf(GOB_INT)` | `GobFieldType.SliceOf(GobFieldType.Int)` |
| Map descriptor | `MapOf(GOB_STRING, GOB_INT)` | `GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)` |
| Unsigned int | `UInt(n)` (wrapper) | `ulong` (native) |
| Schema | `Schema("Point", X=GOB_INT)` | `new GobSchema("Point", ("X", GobFieldType.Int))` |
| Struct attribute | `@gobstruct("Point")` | `[GobStruct("Point")]` |

The concept is the same; the idiom is language-native.

---

## Acceptance Criteria

The implementation is complete when:

1. All `tests/testdata/*.gob` files decode to the correct values (as specified by `.json` sidecars).
2. All C# → Go cross-validation tests pass (Go decoder accepts C# encoder output).
3. C# → C# round-trip tests pass for all supported types.
4. Property-based round-trip tests pass with at least 1000 iterations per shape.
5. Thread-safety stress tests pass under 100-thread concurrent load.
6. Codec tests pass for `TimeCodec` and `GuidCodec` (including compatibility tests with `google/uuid`, `gofrs/uuid`, and `satori/go.uuid`).
7. All error-path tests pass (truncated streams, type mismatches, missing registrations, `BigInteger` rejection, EOS via `EndOfStreamException`).
8. Source generator emits correct schemas, readers and factories for all canonical `[GobStruct]` shapes; all diagnostics (`GOB001`–`GOB005`) fire at the right times.
9. Benchmarks run and complete within 2× of Newtonsoft.Json baseline across all scenarios.
10. Zero external runtime dependencies.
11. Build with `<Nullable>enable</Nullable>` and `<IsAotCompatible>true</IsAotCompatible>` with no warnings and no `UnconditionalSuppressMessage` over reflection on user types; `GobDotNet.AotSmoke` publishes NativeAOT and trimmed with no warnings and passes.