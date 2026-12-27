# gobdotnet

A pure C# encoder and decoder for Go's [`encoding/gob`](https://pkg.go.dev/encoding/gob) binary serialization format. Sister library to [pygob](https://github.com/codepuke/pygob) (Python) and [gobts](https://github.com/codepuke/gobts) (TypeScript).

A stream Go's encoder writes decodes in C#, and a stream gobdotnet writes decodes in Go, within the limits stated in [Decoding](docs/04-decoding.md#limits) and [Limitations](#limitations). To look inside a gob stream without its types, use [gobspect](https://github.com/codepuke/gobspect) and its `gq` command line tool.

**Targets:** .NET 10, no external runtime dependencies. Trim- and NativeAOT-safe for `GobObject` values, explicit schemas and `partial` `[GobStruct]` types, which the source generator reads and creates with no reflection (see [Source Generator](#source-generator)).

---

## Table of Contents

- [Quick Start](#quick-start)
- [Installation](#installation)
- [Core Concepts](#core-concepts)
- [API Reference](#api-reference)
  - [Gob: Convenience Functions](#gob-convenience-functions)
  - [GobEncoder](#gobencoder)
  - [GobDecoder](#gobdecoder)
- [Type Mapping](#type-mapping)
- [Defining Schemas](#defining-schemas)
  - [[GobStruct] Attribute](#gobstruct-attribute)
  - [Explicit GobSchema](#explicit-gobschema)
  - [GobFieldType Descriptors](#gobfieldtype-descriptors)
- [Source Generator](#source-generator)
- [Codecs: time.Time and uuid.UUID](#codecs-timetime-and-uuiduuid)
- [Interface Values](#interface-values)
- [Custom Codecs](#custom-codecs)
- [Semantic Types](#semantic-types)
- [Error Handling](#error-handling)
- [Thread Safety](#thread-safety)
- [Benchmarks](#benchmarks)
- [Wire Format Compatibility Notes](#wire-format-compatibility-notes)
- [Limitations](#limitations)
- [Development](#development)

---

## Quick Start

```csharp
using GobDotNet;

// ── Decode a Go-produced gob stream ──────────────────────────────────────────

byte[] gobBytes = File.ReadAllBytes("data.gob");
var point = Gob.Decode<GobObject>(gobBytes);
Console.WriteLine($"X={point["X"]}, Y={point["Y"]}");

// ── Encode a struct and send it to a Go service ───────────────────────────────

byte[] encoded = Gob.Encode(new Point { X = 1, Y = 2 });
Point back = Gob.Decode<Point>(encoded);   // no registration needed for the top-level struct

// ── Round-trip with time.Time and uuid.UUID ───────────────────────────────────

byte[] withTime = File.ReadAllBytes("event.gob");
var evt = Gob.Decode<GobObject>(withTime, DefaultCodecs.All);
// evt["CreatedAt"] is a DateTimeOffset; evt["Id"] is a Guid

// ── The struct, declared after the statements as C# requires ─────────────────

[GobStruct("Point")]
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}
```

---

## Installation

gobdotnet is not published to NuGet, and no package is planned for now. Add it to your solution as source, checked out at a release tag, and reference its projects. As a git submodule:

```sh
git submodule add https://github.com/codepuke/gobdotnet.git external/gobdotnet
git -C external/gobdotnet checkout v0.2.2
git add .gitmodules external/gobdotnet   # record the tag's commit, not main's
```

or as a plain clone:

```sh
git clone --branch v0.2.2 --depth 1 https://github.com/codepuke/gobdotnet.git external/gobdotnet
```

Keep the checkout outside your project's folder, since the SDK compiles every `.cs` file under a project: here the repository holds `MyApp/MyApp.csproj` and `external/gobdotnet` side by side. Then reference the library, and the source generator as an analyzer, from `MyApp.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="../external/gobdotnet/GobDotNet/GobDotNet.csproj" />
  <!-- Optional: source generator for compile-time schemas and validation -->
  <ProjectReference Include="../external/gobdotnet/GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

The paths are relative to the `.csproj`; adjust them if the checkout lives elsewhere. To upgrade, check out a newer tag and rebuild. Release notes are in [CHANGELOG.md](CHANGELOG.md).

---

## Core Concepts

**GobObject** is what you get when decoding a Go struct with no registered C# type. It behaves like a read-only dictionary with string keys, and carries the Go type name and schema needed to re-encode it.

**GobSchema** describes a struct type: its Go name and ordered list of `(string Name, GobFieldType Type)` field descriptors. You can derive one automatically from a `[GobStruct]` class or build one by hand.

**GobFieldType** is the type descriptor for a field: `GobFieldType.Int`, `GobFieldType.String`, `GobFieldType.SliceOf(...)`, etc. These correspond directly to Go's wire type IDs.

**GobEncoded** wraps the raw bytes for a Go type implementing `GobEncoder`, `BinaryMarshaler`, or `TextMarshaler` when no C# codec is registered, or when the codec cannot represent the value. Inspect `.TypeName`, `.Kind` (`"gob"`, `"binary"` or `"text"`) and `.Data`, or register a codec to get a typed value instead. The encoder writes a `GobEncoded` back verbatim, so a decoded value always re-encodes to what Go sent.

---

## API Reference

### Gob: Convenience Functions

One-shot helpers that create a fresh encoder/decoder per call. Inherently thread-safe.

```csharp
// Encode a value to a byte array, as the Go type its C# type maps to (the value's own
// type when T is object, an interface or an abstract class).
byte[] Gob.Encode<T>(T value, IReadOnlyDictionary<string, IGobCodec>? codecs = null);

// Encode a dictionary with an explicit schema.
byte[] Gob.Encode(IDictionary<string, object?> value, GobSchema schema,
                  IReadOnlyDictionary<string, IGobCodec>? codecs = null);

// Encode a value as a top-level value of the Go type a GobFieldType describes.
byte[] Gob.Encode(object? value, GobFieldType type,
                  IReadOnlyDictionary<string, IGobCodec>? codecs = null);

// Decode the first value from a byte array.
object? Gob.Decode(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs = null,
                   GobStringErrors stringErrors = GobStringErrors.Strict,
                   long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
                   bool wrapInterfaces = false);

// Decode and cast to T. Throws InvalidCastException on type mismatch.
T Gob.Decode<T>(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs = null,
                GobStringErrors stringErrors = GobStringErrors.Strict,
                long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
                bool wrapInterfaces = false);
```

`stringErrors`, `zeroValueBudget` and `wrapInterfaces` are the decoder's `StringErrors`, `ZeroValueBudget` and `WrapInterfaces`.

### GobEncoder

Stream-oriented, thread-safe encoder. Keeps type definition state across multiple `Encode` calls: the same type ID is reused for the same schema, matching Go's wire protocol.

```csharp
// Construction
var enc = new GobEncoder(stream);                        // no codecs
var enc = new GobEncoder(stream, DefaultCodecs.All);     // with time/UUID codecs

// Encoding
enc.Encode(new Point { X = 1, Y = 2 });                 // [GobStruct] POCO
enc.Encode(dict, schema);                                // explicit schema
enc.Encode(gobObject);                                   // re-encode a decoded GobObject
enc.Encode(list, GobFieldType.SliceOf(GobFieldType.Int)); // a top-level value of a given Go type
enc.Encode<object?>(null);                               // Go's top-level nil interface

// Post-construction registration
enc.Register("main.Point", schema);                      // the Go name a Point goes into an interface under
enc.RegisterCodec("MyType", myCodec);                    // custom marshaler codec
```

**Caller owns the stream.** `GobEncoder` does not implement `IDisposable`.

### GobDecoder

Stream-oriented, thread-safe decoder. Maintains a type registry across calls: type definitions received in earlier messages are reused in later ones.

```csharp
// Construction
var dec = new GobDecoder(stream);
var dec = new GobDecoder(stream, DefaultCodecs.All);
var dec = new GobDecoder(stream) { StringErrors = GobStringErrors.Replace };  // lossy strings
var dec = new GobDecoder(stream) { ZeroValueBudget = 1024 };                  // struct field slots per byte
var dec = new GobDecoder(stream) { WrapInterfaces = true };                   // keep interface values' Go names

// Decoding
object? value  = dec.Decode();               // returns GobObject, long, List<object?>, etc.
Point point    = dec.Decode<Point>();        // a top-level struct becomes a Point, unregistered or not
bool ok        = dec.TryDecode(out var v);  // returns false at end of stream
bool ok        = dec.TryDecode<Point>(out var p);

// Multi-message stream: call Decode() / TryDecode() in a loop
while (dec.TryDecode<GobObject>(out var record))
    Process(record);

// Post-construction registration
dec.Register<Point>("Point");                // map Go struct name → C# type, wherever the struct is
dec.RegisterCodec("Time", TimeCodec.Instance);
```

A Go `string` may hold any bytes, and a .NET `string` cannot. By default a string that is not valid UTF-8 throws `GobDecodeException`, whose message names the `StringErrors` setting. `GobStringErrors.Replace` decodes it with U+FFFD in place of each invalid sequence instead, which is lossy: two strings Go keeps apart can become one, so Go's `map[string]int{"\xff": 1, "\xfe": 2}` then throws `GobDecodeException` rather than losing an entry.

A registered class gets each field by Go field name (`[GobField(Name)]` honoured), converted to the property's type: integers to any integer type they fit, `double` to `float` when it fits (as in Go, a finite value past `float.MaxValue` is out of range; infinities, NaN and underflow are fine), `[]byte` to `byte[]` or a `List<byte>`, `time.Duration` nanoseconds to `TimeSpan`, slices to arrays and lists, maps to dictionaries, nested structs to the property's class. Fields the class lacks are skipped, as in Go. A value that cannot be converted throws `GobDecodeException` naming the property and both types.

**Caller owns the stream.** `GobDecoder` does not implement `IDisposable`. `Decode()` throws `EndOfStreamException` when the stream is exhausted; `TryDecode` returns false instead.

---

## Type Mapping

| Go type | C# type | Notes |
|---------|---------|-------|
| `int`, `int64` | `long` | Go's default int size |
| `uint`, `uint64` | `ulong` | |
| `int32`, `int16`, `int8` | `int`, `short`, `sbyte` | Encoded as signed gob int |
| `uint32`, `uint16`, `uint8` | `uint`, `ushort`, `byte` | Encoded as unsigned gob int |
| `bool` | `bool` | |
| `float64` | `double` | |
| `float32` | `float` | |
| `complex128` | `System.Numerics.Complex` | |
| `string` | `string` | Must be valid UTF-8 unless `StringErrors` is `Replace`. On encode, a lone surrogate (which UTF-8 cannot hold) throws `GobEncodeException` |
| `[]byte` | `byte[]`, `List<byte>` | `List<byte>` and `IList<byte>` properties are the bytes type too (Go's `[]uint8` is `[]byte`); a decoded `[]byte` goes into one as a new list |
| `[]T` | `List<T>`, `IList<T>` or `T[]` | Decoded as `List<object?>`. As a declared property or `Encode<T>` type: `List<T>`, `IList<T>`, `T[]` (and `byte[]` or `List<byte>` for `[]byte`); as a value in a `SliceOf` slot, any `IEnumerable` but a string |
| `[N]T` | `object?[]` of length N; encode via `GobFieldType.ArrayOf` | Exactly N elements. An absent field (Go omits only a nil `*[N]T`) decodes to null, like an absent struct field. A decoded struct re-encodes its arrays as arrays; a top-level one needs `Encode(arr, GobFieldType.ArrayOf(...))`. A C# array property derives as a slice |
| `map[K]V` | `Dictionary<K, V>` | Decoded as `Dictionary<object, object?>`. A nil Go map (or nil `*map`) and an empty one both decode to an empty map, and re-encode as an empty map, so Go reads a non-nil map back. Set the field to null to send Go a nil map |
| `struct` | `[GobStruct]` POCO or `GobObject` | Decodes to a `GobObject`. `Decode<T>()` makes a top-level struct a `T` with no registration; `Register<T>` maps a Go struct name to a type everywhere (`Decode()`, inside slices, maps and interfaces) |
| `interface{}` | `object?` | Concrete value embedded; structs become `GobObject`. With `WrapInterfaces`, every value is a `GobInterface` keeping its Go name |
| `time.Time` | `DateTimeOffset` | Requires `DefaultCodecs.All`. An absent field (Go's zero value or a nil pointer, which Go omits alike) decodes to null; null re-encodes as absent. An explicitly set zero time is sent, where Go would omit it: Go reads the zero time (into a `*time.Time` field, a pointer to it rather than nil) |
| `uuid.UUID` | `Guid` | Requires `DefaultCodecs.All` |
| `time.Duration` | `TimeSpan` via `GobFieldType.Duration` | 100 ns tick precision: nanoseconds decode truncated toward zero. A `TimeSpan` past Go's range (about ±292 years, so `TimeSpan.MaxValue` included) throws `GobEncodeException` |
| `GobEncoder`/`BinaryMarshaler`/`TextMarshaler` | `GobEncoded` or custom type | Register a codec for typed decoding. An absent field (a zero value or a nil pointer, which Go omits alike) decodes to null; null re-encodes as absent |

---

## Defining Schemas

### [GobStruct] Attribute

The primary way to define an encodable struct. Add `partial` to enable the source generator, which builds the schema at compile time from declaration order (recommended).

```csharp
[GobStruct("Point")]          // Go type name on the wire
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}

[GobStruct("Person")]
public partial class Person
{
    [GobField(Order = 1)]             // explicit wire order when C# order differs from Go
    public string Name { get; set; } = "";

    [GobField(Order = 2)]
    public long Age { get; set; }

    [GobField(Order = 3, Name = "home_city")]  // override field name on the wire
    public string HomeCity { get; set; } = "";

    [GobField(Ignore = true)]         // skip this property entirely
    public string CacheKey { get; set; } = "";
}
```

Field ordering on the wire must match the Go struct's source declaration order. Use `[GobField(Order = N)]` when your C# property order differs from Go's. If any property has `Order` set, all must.

### Explicit GobSchema

For plain dictionaries, `GobObject` re-encoding, or any case where a POCO isn't practical:

```csharp
var schema = new GobSchema("Point",
    ("X", GobFieldType.Int),
    ("Y", GobFieldType.Int));

var encoded = Gob.Encode(
    new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L },
    schema);
```

Derive a schema from a `[GobStruct]` type at runtime:

```csharp
GobSchema schema = GobSchema.For<Point>();   // source generator path, then reflection fallback
GobSchema schema = GobSchema.For(typeof(Point));
```

Recursive types work on both paths. A class with a property of its own type, like Go's `type Node struct { Val int; Next *Node }`, or two classes that refer to each other, get schemas that refer to themselves:

```csharp
[GobStruct("Node")]
public partial class Node
{
    public long Val { get; set; }
    public Node? Next { get; set; }   // null is Go's nil pointer, and is omitted
}
```

A slice, map or array type that contains itself with no struct in the loop, like Go's `type S []S`, takes its element type as a function, called once when first needed, so it can name its own descriptor. The decoder builds the same for such a wire type:

```csharp
static readonly GobFieldType S = GobFieldType.SliceOf(() => S);                       // type S []S
static readonly GobFieldType M = GobFieldType.MapOf(GobFieldType.String, () => M);    // type M map[string]M
static readonly GobFieldType A = GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2); // type A [2][]A
```

### GobFieldType Descriptors

```csharp
// Primitives
GobFieldType.Bool
GobFieldType.Int        // signed: long, int, short, sbyte
GobFieldType.UInt       // unsigned: ulong, uint, ushort, byte
GobFieldType.Float      // double, float
GobFieldType.Bytes      // byte[], List<byte>
GobFieldType.String
GobFieldType.Complex    // System.Numerics.Complex
GobFieldType.Interface  // object?

// Well-known semantic types
GobFieldType.Duration   // TimeSpan ↔ int64 nanoseconds

// Composites
GobFieldType.SliceOf(GobFieldType.Int)
GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)
GobFieldType.ArrayOf(GobFieldType.Int, length: 3)   // Go fixed-length array
GobFieldType.StructOf(nestedSchema)
GobFieldType.SliceOf(() => S)                      // element type given later: type S []S
GobFieldType.MapOf(GobFieldType.String, () => M)   // value type given later: type M map[string]M
GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2)   // type A [2][]A

// Marshaler types
GobFieldType.Marshaler("Time", "gob")     // Go time.Time (implements GobEncoder)
GobFieldType.Marshaler("UUID", "binary")  // uuid.UUID (implements BinaryMarshaler)
```

**Duration example:** `GobFieldType.Duration` converts `TimeSpan` to and from Go's `int64` nanoseconds on the wire:

```csharp
var schema = new GobSchema("Event",
    ("Name", GobFieldType.String),
    ("Duration", GobFieldType.Duration));   // TimeSpan ↔ int64 nanoseconds

var encoded = Gob.Encode(
    new Dictionary<string, object?> { ["Name"] = "ping", ["Duration"] = TimeSpan.FromSeconds(5) },
    schema);

var decoded = Gob.Decode<GobObject>(encoded);
// The decoder returns the raw wire value (int64 nanoseconds) when no Duration schema is supplied:
// decoded["Duration"] == 5_000_000_000L
```

---

## Source Generator

The `GobDotNet.SourceGenerators` project is an incremental Roslyn source generator that runs at compile time on any `partial` type decorated with `[GobStruct]`: a `class`, `struct`, `record` or `record struct`, generic or not, nested in other `partial` types or not. The generated part repeats the declaration's own keyword. It is built against Roslyn 5.0, the compiler of the first .NET 10 SDK band, so any .NET 10 SDK (10.0.100 or later) runs it.

**What it generates** for each eligible type: a `GobSchema` derived from property declaration order (reliable, unlike `MetadataToken` ordering from reflection), built on first use, cached, and exposed through `IGobStructGenerated.Schema`; a reader the encoder calls for each property; a factory the decoder calls to create the type; and a `[ModuleInitializer]` that registers them. A type that refers to itself (`Node? Next`) or to another type that refers back gets a schema that refers to itself: the schema is made visible to its own type before its fields are filled in, under one lock shared by every generated type.

`GobSchema.For<T>()` and `GobSchema.For(Type)` return the generated schema when there is one, and the encoder and decoder use the generated reader and factory, so a `partial` type is never read by reflection. A generic `partial` type gets its schema only, and is read and set by reflection, as a type that is not `partial` is.

**Decoding into a generated type.** `Decode<T>()` and `Register<T>` take a class, struct, record or record struct. The factory uses a public parameterless constructor, then sets settable properties and, in an object initializer, `init`-only and `required` ones; otherwise the one public constructor whose parameters all match properties by name and type, as a positional record's do. A missing or nil field leaves its property as the constructor set it. A type neither way applies to gets `GOB005` and cannot be decoded into. The reflection path follows the same rules.

**Trimming and NativeAOT.** Reflection over `[GobStruct]` types the generator does not extend (not `partial`, or generic) sits behind the feature switch `GobDotNet.Reflection.IsEnabled`. NativeAOT turns it off, and a trimmed app turns it off with one line in its project file:

```xml
<ItemGroup>
  <RuntimeHostConfigurationOption Include="GobDotNet.Reflection.IsEnabled" Value="false" Trim="true" />
</ItemGroup>
```

With it off, encoding such a type throws `GobEncodeException`, and decoding into one `GobDecodeException`, naming the type: declare it `partial`. Nothing is lost silently. Without the line, a trimmed publish warns (IL2026). `partial` types, `GobObject` values, explicit schemas and `GobInterface` values work trimmed and under NativeAOT; `GobDotNet.AotSmoke` round-trips them in both builds.

**Compile-time diagnostics:**

| Code | Severity | Condition |
|------|----------|-----------|
| `GOB001` | Warning | `[GobStruct]` type is not `partial`, so the source generator cannot extend it; reflection, which trimmed and NativeAOT apps turn off, reads it |
| `GOB002` | Error | Mixed `[GobField(Order = N)]` usage: some properties have `Order`, others don't |
| `GOB003` | Error | Unsupported property type (e.g., `BigInteger`) |
| `GOB004` | Error | `[GobStruct]` on an abstract class or interface |
| `GOB005` | Warning | `[GobStruct]` type can be encoded, not decoded into: no public parameterless constructor, and no single public constructor whose parameters all match its properties |
| `GOB006` | Error | Two properties with one wire name: a `new` property hides an inherited one of the same name (or `[GobField(Name)]` repeats one); a Go struct has one field of each name |

A type that is not `partial` falls back to reflection and keeps working outside trimmed and NativeAOT apps; `GOB001` is a warning, not an error. Suppress it with `#pragma warning disable GOB001` where that is intended.

---

## Codecs: time.Time and uuid.UUID

Go's `time.Time` and UUID types implement marshaler interfaces. Pass `DefaultCodecs.All` to the encoder/decoder to handle them automatically:

```csharp
// Decode a Go struct containing time.Time and uuid.UUID fields
var decoded = Gob.Decode<GobObject>(bytes, DefaultCodecs.All);
var createdAt = (DateTimeOffset)decoded["CreatedAt"]!;
var id        = (Guid)decoded["Id"]!;

// Without DefaultCodecs.All, marshaler values decode as GobEncoded:
var raw = Gob.Decode<GobObject>(bytes);
var enc = (GobEncoded)raw["CreatedAt"]!;  // enc.TypeName == "Time", enc.Kind == "gob", enc.Data == byte[15]
```

A decoded struct re-encodes to what Go sent, with or without codecs: its schema describes each marshaler field by name and kind (`GobFieldType.Marshaler("Time", "gob")`), and a `GobEncoded` value is written back verbatim. Go's decoder accepts the bytes only into a type with the matching unmarshaler, so the kind must match the field's.

**TimeCodec** (`DefaultCodecs.All["Time"]`):
- Decodes Go `time.Time` → `DateTimeOffset`. UTC times decode with `TimeSpan.Zero` offset.
- Encodes `DateTimeOffset` → Go `time.Time` wire format (15 bytes, version 1).
- **Exact:** accepts exactly what Go's `UnmarshalBinary` accepts, version 1 at 15 bytes or version 2 (sub-minute offsets) at 16; anything else is a `GobDecodeException`.
- **Out of range:** a well-formed time a `DateTimeOffset` cannot hold (a year outside 1 to 9999, an offset beyond ±14 hours or not in whole minutes, such as local mean time) decodes as the `GobEncoded` Go sent, which re-encodes unchanged. `TimeCodec.Instance.TryDecode` returns `false` for one.
- **Precision:** `DateTimeOffset` has 100 ns tick precision; sub-tick nanoseconds from Go are truncated on decode.
- **Zone name loss:** Go's IANA zone name (e.g., `"America/New_York"`) cannot be stored in `DateTimeOffset`; only the numeric offset survives.

**GuidCodec** (`DefaultCodecs.All["UUID"]`):
- Decodes Go `uuid.UUID` (16-byte RFC 4122 big-endian) → `Guid`.
- Compatible with `github.com/google/uuid`, `github.com/gofrs/uuid`, and `github.com/satori/go.uuid`: all produce the same wire format.
- Uses `new Guid(span, bigEndian: true)` (.NET 8+) for direct big-endian construction.

---

## Interface Values

Go's `interface{}` fields are fully supported on both sides of the wire.

### Decoding (Go → C#)

No registration is required. The gob stream is self-describing: the concrete type definition is embedded inline, and the decoder reconstructs the value automatically, however deeply interfaces nest and whether they hold structs, scalars, slices or maps. A struct in an interface decodes as a `GobObject` whose `GobType` is the bare Go type name from its definition (`"Point"`) and whose `GoName` is the name Go registered it under (`"main.Point"`), which the encoder uses to send it back the same way:

```csharp
var container = Gob.Decode<GobObject>(bytes);
var inner = (GobObject)container["Value"]!;
Console.WriteLine(inner.GobType);   // "Point"
Console.WriteLine(inner.GoName);    // "main.Point"
Console.WriteLine(inner["X"]);      // 7
```

A nil interface used as a map key, as in Go's `map[any]int{nil: 1}`, decodes to the key `GobNil.Value`, since a `Dictionary` cannot hold `null`. It prints as `nil`, and the encoder writes it back as a nil interface.

By default a number, string, slice, map or marshaler in an interface decodes to the plain value, without its Go name. Set `WrapInterfaces = true` on the decoder (or pass `wrapInterfaces: true` to `Gob.Decode`) and every non-nil interface value, structs included, decodes to a `GobInterface(goName, type, value)` with the name Go sent and the concrete wire type, so it re-encodes into an interface as it came:

```csharp
var dec = new GobDecoder(stream) { WrapInterfaces = true };
var box = dec.Decode<GobObject>();
var value = (GobInterface)box["Value"]!;   // e.g. GoName "main.Celsius", Type GobFieldType.Float, Value 21.5
```

With the option on, a top-level interface value is a `GobInterface` (so `Decode<long>()` of one throws), `GobInterface`s compare by name and value (so a `map[any]V` keeps `int(1)` and `int64(1)` apart), a value a codec decoded re-encodes only through the same codec (decode without codecs for byte-exact round trips), and a registered class re-encodes by field name. See [Decoding](docs/04-decoding.md#keeping-every-interface-values-go-name-wrapinterfaces).

### Encoding (C# → Go)

Go's decoder finds an interface value's concrete type by the name Go registered it under: `gob.Register(Point{})` in package `main` registers `"main.Point"`. Tell the encoder that name with `Register(goName, schema)`:

```csharp
var pointSchema = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
var containerSchema = new GobSchema("Container",
    ("Name", GobFieldType.String),
    ("Value", GobFieldType.Interface));

var enc = new GobEncoder(stream);
enc.Register("main.Point", pointSchema);   // the name gob.Register(Point{}) gives

var point = new GobObject("Point", pointSchema,
[
    new KeyValuePair<string, object?>("X", 7L),
    new KeyValuePair<string, object?>("Y", 13L)
]);
enc.Encode(new Dictionary<string, object?> { ["Name"] = "hello", ["Value"] = point },
    containerSchema);
```

The registration is keyed by the schema's definition (its name and its fields, in order), so it covers a `GobObject` and a `[GobStruct("Point")]` class with that definition alike, and `a.Point` and `b.Point`, two schemas named `Point` with other fields, register under two names. Nothing is registered automatically. For a struct in an interface slot the encoder sends the `GoName` a decoded `GobObject` carries, else the registered name, else the bare schema name (`"Point"`), which a Go reader accepts only after `gob.RegisterName("Point", Point{})`. A struct with no name at all (a `[GobStruct("")]` class, or a struct type Go sent unnamed) throws `GobEncodeException` in an interface slot, since an empty name is a nil interface on the wire: register a name for it or wrap it in a `GobInterface`.

### Values of other types: `GobInterface`

A value that is not a struct does not name its Go type (a C# `long` could be Go's `int`, `int64` or a named type), so wrap it in a `GobInterface(goName, type, value)`:

```csharp
var schema = new GobSchema("Container", ("Value", GobFieldType.Interface));

enc.Encode(new Dictionary<string, object?>
{
    ["Value"] = new GobInterface("int", GobFieldType.Int, 42L),
}, schema);

// A map in an interface. The Go reader must gob.Register(map[string]int{}).
var counts = new GobInterface("map[string]int",
    GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
    new Dictionary<string, long> { ["x"] = 1 });
enc.Encode(new Dictionary<string, object?> { ["Value"] = counts }, schema);

// At the top level it is a top-level interface value: in Go, var v any; dec.Decode(&v).
enc.Encode(new GobInterface("string", GobFieldType.String, "hello"));
```

It goes anywhere an interface value does (an interface field, an element or key of a `[]any` or `map[any]V`, another `GobInterface`'s value) and accepts structs too. The name is the one Go's decoder looks the type up by: `reflect.Type.String()` for a type with no name (`"int"`, `"string"`, `"float64"`, `"[]int"`, `"[]uint8"` for `[]byte`, `"map[string]int"`, `"[]interface {}"`) and the package-qualified name for a named type (`"main.Point"`). Go registers the basic types and slices of them itself; the Go reader must `gob.Register` anything else, maps included, or decoding fails with "name not registered for interface". A decoded struct keeps its Go name; any other decoded interface value keeps it only when decoded with `WrapInterfaces` (below), and otherwise needs wrapping again to be re-encoded into an interface.

---

## Custom Codecs

Implement `IGobCodec<T>` to handle any Go type that implements `GobEncoder`, `BinaryMarshaler`, or `TextMarshaler`:

```csharp
using System.Buffers.Binary;

// Pass codecs to the constructor (or to Gob.Encode / Gob.Decode):
var codecs = new Dictionary<string, IGobCodec>
{
    ["Celsius"] = new CelsiusCodec(),
    ["Time"]    = TimeCodec.Instance,
};
var dec = new GobDecoder(stream, codecs);

// Or register one after construction:
var enc = new GobEncoder(output);
enc.RegisterCodec("Celsius", new CelsiusCodec());

// Go: type Celsius float64, a BinaryMarshaler that writes 8 big-endian IEEE 754 bytes.
public sealed class CelsiusCodec : IGobCodec<double>
{
    public string MarshalerType => "binary";  // "gob", "binary", or "text"

    public double Decode(ReadOnlySpan<byte> data) =>
        BinaryPrimitives.ReadDoubleBigEndian(data);

    public byte[] Encode(double value)
    {
        var buf = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buf, value);
        return buf;
    }
}
```

> **Note:** Both routes work the same way, for encoding and decoding: `IGobCodec<T>` supplies the boxed `DecodeObject`, `EncodeObject` and `ValueType` members the encoder and decoder call.
>
> On the encode side, describe the field as `GobFieldType.Marshaler("Celsius", "binary")` in a `GobSchema` so the encoder knows to route the value through the codec.
>
> A codec decodes only values of its `MarshalerType`: a value with the same name but another kind decodes as `GobEncoded`.
>
> Go sends some marshaler values without a type name: a pointer field, map keys and values, array elements, and, once a process has done so, every value of that type. Codecs are found by name, so these decode as a `GobEncoded` with an empty `TypeName`. Decoding into a registered class (or `Decode<T>()`) picks the codec by the property's type instead; otherwise decode the bytes yourself, as in `TimeCodec.Instance.Decode(raw.Data)`. See [Codecs](docs/05-codecs.md#values-go-sends-without-a-type-name) and gobspect's [opaque types reference](https://github.com/codepuke/gobspect/blob/main/docs/02-opaque-types.md).

---

## Semantic Types

Go allows named primitive types (`type Status string`, `type Count int64`). Map them to C# types with semantic converters:

```csharp
// type Count int64 in Go → int in C# (with scale)
var countType = GobFieldType.SemanticInt<int>(
    decode: l => (int)l,
    encode: i => (long)i,
    zero:   0);

// type Tag string in Go → enum in C#
var tagType = GobFieldType.SemanticString<Tag>(
    decode: s => Enum.Parse<Tag>(s),
    encode: t => t.ToString(),
    zero:   Tag.Unknown);

var schema = new GobSchema("Event",
    ("Count", countType),
    ("Tag",   tagType));

var encoded = Gob.Encode(
    new Dictionary<string, object?> { ["Count"] = 42, ["Tag"] = Tag.Important },
    schema);
```

Semantic types are encoder-side only: the decoder sees the underlying wire type (`long`, `ulong`, `double`, or `string`) and returns that. The conversion back to the C# type is the caller's responsibility.

Available factories: `GobFieldType.SemanticInt<T>`, `GobFieldType.SemanticUInt<T>`, `GobFieldType.SemanticString<T>`, `GobFieldType.SemanticFloat<T>`.

---

## Error Handling

```csharp
// End of stream
try { dec.Decode(); }
catch (EndOfStreamException) { /* stream exhausted */ }

// Or use TryDecode:
if (!dec.TryDecode(out var value)) { /* end of stream */ }

// Format errors
try { dec.Decode(); }
catch (GobDecodeException ex) { /* malformed data */ }

try { enc.Encode(value); }
catch (GobEncodeException ex) { /* unsupported type, missing codec, etc. */ }

// Type mismatch
try { dec.Decode<Point>(); }
catch (InvalidCastException) { /* decoded value is not a Point */ }
```

**Exception hierarchy:**

```
GobException : Exception
├── GobDecodeException   (malformed wire data)
└── GobEncodeException   (unsupported type, missing codec, schema error)
```

`EndOfStreamException` (BCL) is thrown by `Decode()` at end of stream; `TryDecode` returns `false` instead. An exception from your own code while decoding (a registered class's constructor or setter, a codec) is a `GobDecodeException` naming the type and field with the original as `InnerException`, so it can never pass for the end of the stream. Only a stream that ends exactly between values is at its end: one cut anywhere else, including after a value's type definitions, throws `GobDecodeException`, as Go reports `io.ErrUnexpectedEOF`.

A framing error (a message length prefix of more than 8 bytes, a length of 1 GiB or more, a stream that ends inside a length prefix or a message body) is fatal: every later `Decode` and `TryDecode` throws, never reporting a clean end. Any other decode error affects only its own value.

Map keys are hashed with a per-process seed, so a stream cannot choose keys that collide and make decoding a map quadratic.

Damaged or hostile input always throws `GobDecodeException`: forged counts and lengths, type IDs outside the `int` range or never defined, duplicate type definitions, and each of the [limits](docs/04-decoding.md#limits): messages of 1 GiB or more, more struct fields than the zero-value budget allows (1,048,576 plus 64 per byte of message body), and values nested more than 10,000 levels deep (fewer when the thread's stack runs short, since a `StackOverflowException` would end the process). Counts never drive an allocation on their own.

`BigInteger` as a `[GobStruct]` property type throws `GobEncodeException` at schema derivation: fail loud, not silent truncation.

A value of the wrong C# type for its Go kind (a `double` for an `int`, a string for a slice, an integer out of range, a dictionary key the struct has no field for) throws `GobEncodeException` naming where it is (`Outer.Items[1].X:`), the Go kind and the C# type; nothing is converted silently. See [Encoding](docs/03-encoding.md#errors) for what each kind takes. An exception from your own code while encoding (a getter, a codec, a semantic type's conversion) becomes a `GobEncodeException` with it as the `InnerException`.

The encoder enforces the decoder's 10,000-level depth limit, counting levels the same way, and checks the thread's stack in values and in type definitions alike: a value its decoder would refuse for depth, or one too deep for the stack, throws `GobEncodeException`.

An `Encode` call is all or nothing: one that throws writes nothing to the stream and leaves the encoder as it was, so it can go on writing, and the types the failed value would have defined are defined by the next value that needs them.

---

## Thread Safety

`GobEncoder` and `GobDecoder` serialize concurrent method calls via an internal lock. All of `Encode`, `Register`, and `RegisterCodec` on the encoder, and `Decode`, `TryDecode`, `Register`, and `RegisterCodec` on the decoder, share the same lock per instance.

```csharp
// Safe: multiple threads encoding on the same encoder
var enc = new GobEncoder(sharedStream);
Parallel.ForEach(items, item => enc.Encode(item));

// Safe: multiple threads decoding from the same decoder
var dec = new GobDecoder(sharedStream);
// Note: each Decode() call returns the next value, so concurrent calls
// get different values, not the same value duplicated.
```

`Gob.Encode` and `Gob.Decode` are inherently thread-safe because each call uses a fresh encoder/decoder instance.

`GobObject`, `GobSchema`, `GobFieldType`, and `GobEncoded` are immutable and safe to share across threads without synchronization.

---

## Benchmarks

Measured on Apple M3 Max, .NET 10.0.5, BenchmarkDotNet short job. Compared against Newtonsoft.Json for equivalent payloads.

| Scenario | Gob | JSON | Ratio |
|---|---|---|---|
| Scalar int encode | 161 ns | 86 ns | 1.9× |
| Scalar int decode | 210 ns | 123 ns | 1.7× |
| Scalar string encode | 183 ns | 124 ns | 1.5× |
| Scalar string decode | 242 ns | 178 ns | 1.4× |
| Struct (2 fields) encode | 439 ns | 139 ns | 3.2× |
| Struct (2 fields) decode | 555 ns | 336 ns | 1.7× |
| Nested struct encode | 1,058 ns | 309 ns | 3.4× |
| Nested struct decode | 1,649 ns | 875 ns | 1.9× |
| Slice of 1000 encode | 15,489 ns | 17,119 ns | **0.9× (gob faster)** |
| Slice of 1000 decode | 10,001 ns | 29,013 ns | **0.3× (gob faster)** |
| Map of 1000 encode | 35,430 ns | 31,307 ns | 1.1× |
| Map of 1000 decode | 55,533 ns | 77,605 ns | **0.7× (gob faster)** |
| Mixed round-trip | 1,382 ns | 876 ns | 1.6× |

**Summary:** Scalars and mixed payloads are within the 2× target. Small struct encode is 3–4× slower than JSON (dictionary lookup overhead in the benchmark setup); collections are consistently faster than JSON because the binary format is more compact and avoids text parsing. See [PROGRESS.md](PROGRESS.md) for context.

---

## Wire Format Compatibility Notes

- **User type IDs start at 65.** Go's `encoding/gob` constant is `firstUserId = 64`, and the first type Go defines gets ID 64; gobdotnet starts one higher, which Go's decoder accepts, since any unused ID from 64 up is valid. Because Go's in-process type registry accumulates IDs across multiple encode calls, a fresh C# encoder and an in-process Go encoder assign different IDs to the same struct, even though the decoded values are identical. Struct output must be validated by decoding and comparing values structurally, not byte-for-byte. Byte-level comparison is only reliable for scalars, which carry no user type IDs.
- **Go map iteration is non-deterministic.** Never byte-compare map-containing gob output; compare decoded values structurally.
- **Field order on the wire must match Go's source declaration order.** Use `[GobField(Order = N)]` when your C# property declaration order differs.
- **Zero-valued fields are omitted on the wire.** The decoder pre-populates all fields with zero values before the delta loop.
- **The `partial` modifier is optional but recommended.** Without it, schema field order is inferred from `MetadataToken`, which matches source order on current .NET runtimes but is not ECMA-guaranteed.
- **Nested struct fields are unwrapped.** A nested struct value is raw delta-encoded bytes: no type def, no byte-count prefix.
- **gobdotnet writes collection wire types with an empty `CommonType.Name`,** so the `Id` field goes with delta=2 (skipping the absent `Name`). Go accepts that; Go itself names them by their Go syntax (`"map[string]int"`, `"[]int"`), and the decoder ignores the name.
- **Top-level non-struct values use a singleton wrapper.** The payload is `0x00 encoded_value`.
- **Float bytes are reversed.** Go's float encoding is byte-reversed IEEE 754, then encoded as unsigned int.

---

## Limitations

- **No async API.** `EncodeAsync`/`DecodeAsync` are explicitly out of scope. Use a thread pool worker with the synchronous API if needed.
- **Bounded input.** Messages are capped at 1 GiB (Go allows 8 GiB) and nesting at 10,000 levels, fewer on a thread with a small stack: each level takes about 1 KiB, so decode on a `new Thread(work, maxStackSize: 16 * 1024 * 1024)` to reach the limit. (gobts caps nesting at 1,000 and pygob at 10,000, both configurable; pygob is bounded in practice by Python's recursion limit, about 400 to 500 levels.) A decoder fills in at most 1,048,576 struct fields plus 64 per byte of message body, its zero-value budget: Go omits zero fields, so without a limit a tiny stream of wide, empty structs would decode to billions of zero values. All-zero values of a wide struct are what it refuses first: Go's `make([]Wide300, 5156)` of a 300-field struct decodes, and 5,157 elements do not. Set `ZeroValueBudget` to change the rate per byte (`0` for the floor alone, `long.MaxValue` for no limit). See [Limits](docs/04-decoding.md#limits).
- **Map keys use .NET equality.** Every map decodes to `Dictionary<object, object?>`, and Go keys that are distinct in Go but equal in .NET would collapse into one entry: integers of different Go types with the same value in a `map[any]V` (`int(1)` and `int64(1)` both decode to `1L`, unless decoded with `WrapInterfaces`), times at one instant in two zones in a `DateTimeOffset`-keyed property, strings decoded with `StringErrors.Replace`, and NaN keys, which Go keeps apart because NaN never equals itself. A map that would lose entries that way throws `GobDecodeException` naming the remedy; nothing is dropped silently. Struct and array keys decode to `GobObject` and `object?[]`, which compare by reference, so finding one by value means iterating.
- **No pointer types.** Go pointers are transparent in gob; gobdotnet does not model them.
- **No `BigInteger`.** Throws `GobEncodeException` at schema derivation: fail loud.
- **A top-level Go array decodes to `object?[]`, which needs its type to encode.** Go's `[3]int` sent on its own decodes to an `object?[]` of 3 elements (a slice to `List<object?>`, a map to `Dictionary<object, object?>`), whose C# type does not say which Go type it was: encode it with `enc.Encode(arr, GobFieldType.ArrayOf(GobFieldType.Int, 3))` (see [Encoding](docs/03-encoding.md#top-level-values-with-their-go-type)). An array inside a decoded struct keeps its type in the struct's schema (`ArrayOf`), so it re-encodes as an array with no help. A C# array property derives as a slice.
- **`time.Duration` precision and range.** `TimeSpan` has 100 ns tick precision; sub-tick nanoseconds are truncated toward zero on decode, as Go's `Duration.Truncate` does. A `TimeSpan` beyond Go's range, about ±292 years, throws `GobEncodeException` rather than wrapping.
- **`time.Time` values `DateTimeOffset` cannot hold** (years outside 1 to 9999, offsets beyond ±14 hours or not in whole minutes) decode as `GobEncoded`, which re-encodes unchanged.
- **Zone name loss.** Go's IANA zone name does not survive a round-trip through `DateTimeOffset`.
- **Semantic type decode is encoder-side only.** The decoder returns the underlying wire primitive (`long`, `ulong`, `double`, or `string`); callers convert back to the semantic type themselves.

---

## Development

```bash
# Run all tests
dotnet test

# Run only Go cross-validation tests (requires Go on PATH)
dotnet test --filter "Category=GoVerify"

# Verbose output
dotnet test --logger "console;verbosity=detailed"

# Run benchmarks
dotnet run -c Release --project GobDotNet.Benchmarks

# Regenerate testdata fixtures (requires Go; the output is deterministic)
cd GobDotNet.Tests && go run generate_testdata.go

# Manual Go verifier check
cd GobDotNet.Tests && go run ./go_verify struct_simple < testdata/struct_simple.gob
```

**Test layers:**

1. **Go → C#:** decode every `.gob` file in `testdata/` against its `.json` sidecar.
2. **C# → C#:** round-trip property tests (FsCheck, 1000 iterations per shape) plus example-based round-trips.
3. **C# → Go:** pipe C#-encoded output to `go_verify`; skipped when Go is not on `PATH`.
4. **Thread safety:** 100-thread concurrent encode/decode stress tests.

**Solution layout:**

```
GobDotNet/                   Library (net10.0, no external deps)
GobDotNet.SourceGenerators/  [GobStruct] → compile-time schema, reader, factory (netstandard2.0)
GobDotNet.Tests/             xUnit v3 + FsCheck + Go cross-validation
GobDotNet.Benchmarks/        BenchmarkDotNet vs. Newtonsoft.Json
GobDotNet.AotSmoke/          NativeAOT and trimmed smoke app (GOBDOTNET_AOT_SMOKE=1 runs it)
```

---

## Related Projects

- [pygob](https://github.com/codepuke/pygob): Python port, the source of gobdotnet's testdata and mental model.
- [gobts](https://github.com/codepuke/gobts): TypeScript port.
- [gobspect](https://github.com/codepuke/gobspect): decodes any gob stream without its types, with the `gq` command line tool; its [wire format reference](https://github.com/codepuke/gobspect/blob/main/docs/03-wire-format.md) describes the bytes in detail.
- [encoding/gob](https://pkg.go.dev/encoding/gob): Go's standard library implementation, the authoritative wire format specification.
