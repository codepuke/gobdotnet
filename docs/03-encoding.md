---
title: Encoding
---

# Encoding

`GobEncoder` is a stream-oriented, thread-safe encoder. It keeps type-definition state
across `Encode` calls: the same schema reuses the same type id, exactly as Go's wire
protocol requires.

```csharp
var enc = new GobEncoder(stream);                        // no codecs
var enc = new GobEncoder(stream, DefaultCodecs.All);     // with time/UUID codecs

enc.Encode(new Point { X = 1, Y = 2 });   // [GobStruct] POCO
enc.Encode(dict, schema);                 // explicit schema
enc.Encode(gobObject);                    // re-encode a decoded GobObject
enc.Encode(list, GobFieldType.SliceOf(GobFieldType.Int));  // a top-level value of a given Go type
enc.Encode<object?>(null);                // Go's top-level nil interface

enc.Register("main.Point", schema);       // the Go name a Point goes into an interface under
enc.RegisterCodec("MyType", myCodec);     // custom marshaler codec
```

**The caller owns the stream.** `GobEncoder` does not implement `IDisposable` and
never closes what you hand it.

## Scalars

A top-level value that is not a struct is singleton-wrapped on the wire: the payload
is `0x00` followed by the encoded value.

:::examples encode-scalars

## Collections

:::examples encode-slice

:::examples encode-map

> Go's map iteration order is non-deterministic, so gob output containing a map is not
> byte-stable. Compare decoded values structurally, never byte-for-byte.

## What a top-level value goes out as

`Encode<T>(value)` works the Go type out from the C# type: `T`'s, or, when `T` says
nothing of the value (`object`, an interface such as `IReadOnlyList<long>`, an
abstract class), the value's own type, so a value held as `object` goes out as
itself, a `[GobStruct]` instance included. A `TimeSpan` goes out as a
`time.Duration` and a nullable with a value as its value. A null `object`
(`Encode<object?>(null)`) is Go's top-level nil interface, the bytes `03 10 00 00`
that Go's `Encode(&x)` writes for a nil `any`; a null of any other type throws
`GobEncodeException`, since a top-level gob value cannot be nil. A type gob has no
mapping for (a lazy `IEnumerable<T>`, a `char`, a `decimal`) throws too, naming it.

## Top-level values with their Go type

`Encode(value)` works the Go type out from the C# type, which a decoded top-level
collection does not carry: Go's `[3]int` decodes to an `object?[]`, `[]int` to a
`List<object?>` and `map[string]int` to a `Dictionary<object, object?>`. Give the
type to send it back as Go sent it, with `GobEncoder.Encode(value, type)` or
`Gob.Encode(value, type)`:

```csharp
using GobDotNet;

// What Go's Encode([3]int{10, 20, 30}) sends, decoded: an object?[] of 3 elements.
var array = GobFieldType.ArrayOf(GobFieldType.Int, 3);
object? decoded = Gob.Decode(Gob.Encode(new long[] { 10, 20, 30 }, array));

// Its C# type says nothing of the Go type, so name the type to encode it again.
byte[] again = Gob.Encode(decoded, array);
Console.WriteLine(Convert.ToHexString(again));
```

The type can be any `GobFieldType`: a scalar, `SliceOf`, `ArrayOf`, `MapOf`,
`StructOf` (with a `GobObject`, a dictionary of fields or a `[GobStruct]` instance),
a marshaler or semantic type, or `GobFieldType.Interface` for a top-level interface
value. An array inside a decoded struct needs none of this: the struct's schema says
`ArrayOf`, so it re-encodes as an array as it is. A C# array property derives as a
slice.

## Nested structs

A nested struct field is *unwrapped* on the wire: no type definition, no byte-count
prefix, just raw delta-encoded bytes followed by the `0x00` terminator.

:::examples nested-struct

## Zero values are omitted

Gob does not transmit zero-valued fields at all. The decoder pre-populates every field
with its zero value before reading the delta stream, so what comes out matches what
went in. Struct and array fields are the exception: Go sends one whenever it exists,
zero or not, so a struct or array field is absent only when Go had a nil pointer
(`*Point`, `*[3]int`). It decodes to null, and null is omitted again when encoding, so
Go reads the nil pointer back.

Marshaler fields (a `time.Time`, a UUID, any `GobEncoder`, `BinaryMarshaler` or
`TextMarshaler` type) are absent in two cases Go cannot tell apart on the wire: the
value is its type's zero (`IsZero()`, as a zero `time.Time` is) or a nil pointer
(`*time.Time`). Either decodes to null, with or without a codec, since a codec's zero
(0001-01-01 for a time) would misreport every nil pointer, and null is omitted again
when encoding, which Go reads back correctly. A field set explicitly to a zero time,
`DateTimeOffset.MinValue` say, is sent where Go would omit it. Go reads the zero time,
as if it had been omitted; only a `*time.Time` field differs, getting a pointer to the
zero time rather than nil.

Collections follow Go too. A slice field is omitted when it is null or empty, whatever
`IEnumerable` holds it. A map field is omitted only when it is null: an empty map is
sent with a count of 0, as Go sends one, because a Go receiver may write to an empty
map and would panic writing to a nil one. An absent map field decodes to an empty
map, so a Go nil map comes back empty, and goes out again as an empty map; set the
field to null to send Go a nil map.

:::examples zero-fields-omitted

## Multiple values over one stream

Reuse a single encoder to write many messages. The type definition for `Point` goes
out once, ahead of the first value; later messages reference it by id.

:::examples stream-multiple-values

## Interface fields

Go's decoder finds an interface value's concrete type by the name it was registered
under in Go, and `gob.Register(Point{})` in package `main` registers `"main.Point"`.
A struct's schema only has the bare name (`"Point"`), so tell the encoder which name
to send with `Register(goName, schema)`:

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

The registration is keyed by the schema's definition, its name and its fields in
order, so it covers every struct with that definition in an interface slot: a
`GobObject`, or a `[GobStruct("Point")]` class, whose schema comes from the source
generator or reflection. Two schemas named `Point` with other fields, such as Go's
`a.Point` and `b.Point`, register under two names. For each struct the encoder
sends, in order:

1. the `GoName` a decoded `GobObject` carries (see
   [Decoding](04-decoding.md#interface-values)), so a value read from Go goes back
   under the name it came with, `"*main.Point"` for `gob.Register(&Point{})`
   included;
2. the name given to `Register` for a schema with the same definition;
3. the schema's own name, `"Point"`.

An interface's concrete type name may be at most 1,024 bytes of UTF-8, the most Go's
decoder (and gobdotnet's) accepts: a longer one throws `ArgumentException` from the
`GobInterface` constructor and `Register`, and `GobEncodeException` when a decoded
value carries one.

A struct whose schema has no name (a `[GobStruct("")]` class, or a struct type Go
sent unnamed, as a map key or value) has none of these unless it is registered or
carries a `GoName`, and an empty name on the wire is a nil interface, so it throws
`GobEncodeException`. Register a name for it, or wrap it in a `GobInterface`.

Nothing is registered automatically, `[GobStruct]` classes included. Unregistered,
a struct goes out under its bare name, and a Go reader that registered `Point{}`
refuses it with "name not registered for interface: \"Point\"". Either register
`"main.Point"` on the encoder, or have Go register the bare name with
`gob.RegisterName("Point", Point{})`.

> Interface concrete-type registration uses the **qualified** Go name (`"main.Point"`).
> This is distinct from marshaler type names, which are unqualified on the wire
> (`"Time"`, `"UUID"`) because Go derives them from `reflect.Type.Name()`.

### Values of other types: `GobInterface`

A `GobObject` or `[GobStruct]` value names its own Go type. A value of any other type
does not, since a C# `long` could be Go's `int`, `int64` or a named type, so wrap it in
a `GobInterface`, which gives the Go name, the wire type and the value:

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

A `GobInterface` goes anywhere an interface value does: an interface field, an element
or key of a `[]any` or `map[any]V`, or the value of another `GobInterface`. It accepts
a struct too (`new GobInterface("main.Point", GobFieldType.StructOf(pointSchema),
fields)`), which encodes exactly as the `GobObject` would.

Go's decoder finds the concrete type by name, so the name must be the one it is
registered under: `reflect.Type.String()` for a type with no name, and the
package-qualified name for a named type. Go registers the basic types and slices of
them itself; the Go reader must `gob.Register` anything else, or decoding fails with
"name not registered for interface".

| Go type | `GoName` | `GobFieldType` | Go registers it? |
|---|---|---|---|
| `int` | `"int"` | `Int` | yes |
| `string` | `"string"` | `String` | yes |
| `float64` | `"float64"` | `Float` | yes |
| `bool` | `"bool"` | `Bool` | yes |
| `[]int` | `"[]int"` | `SliceOf(Int)` | yes |
| `[]string` | `"[]string"` | `SliceOf(String)` | yes |
| `[]byte` | `"[]uint8"` | `Bytes` | yes |
| `map[string]int` | `"map[string]int"` | `MapOf(String, Int)` | no: `gob.Register(map[string]int{})` |
| `[]any` | `"[]interface {}"` | `SliceOf(Interface)` | no: `gob.Register([]any{})` |
| `Point` in package `main` | `"main.Point"` | `StructOf(pointSchema)` | no: `gob.Register(Point{})` |

A decoded struct keeps the name it came in under. A decoded number, string, slice,
map or marshaler keeps it only when decoded with `WrapInterfaces` (see
[Decoding](04-decoding.md#keeping-every-interface-values-go-name-wrapinterfaces)),
which returns every interface value as a `GobInterface` with Go's name and the
concrete wire type: it re-encodes under the same name, as a type Go accepts. Without
the option, wrap such a value in a `GobInterface` yourself to re-encode it into an
interface.

## Errors

```csharp
try { enc.Encode(value); }
catch (GobEncodeException ex) { /* unsupported type, missing codec, schema error */ }
```

A value of the wrong C# type for its Go kind is a `GobEncodeException` whose message
starts with where it is, as `Outer.Items[1].X:` (a struct and field, an element's
index, a map key or the value at a key), and names the Go kind and the C# type. Nothing
is converted silently, and no `OverflowException`, `InvalidCastException` or
`FormatException` escapes. Each kind takes the types its decoder produces, plus these:

| Go kind | Takes |
|---|---|
| `bool` | `bool` only |
| `int`, `uint` | any integer type (`long`, `int`, `byte`, `ulong`, `nint`, `Int128` and the rest) or an enum, whose value fits `int64` or `uint64`; not `bool`, `char`, `decimal`, `double`, `float` or `string` |
| `float` | `double`, `float` or an integer type |
| `complex` | `Complex`, `double`, `float` or an integer type |
| `string` | `string` only, with no lone surrogate: UTF-8 cannot hold one, and the encoder never writes U+FFFD in its place |
| `[]byte` | `byte[]`, or any other `IList<byte>` such as a `List<byte>`, which is copied |
| slice, array | any `IEnumerable` but a `string` or a dictionary; an array needs exactly its length |
| map | any `IDictionary` |
| struct | a `GobObject` or `[GobStruct]` instance whose schema has the field's definition, or a dictionary with string keys |
| semantic type | its own C# type |

A null is the kind's zero value (an array needs its elements), and a null struct field
is omitted. A dictionary written as a struct may hold only the struct's field names:
another key, a typo say, is an error naming the key and the struct, as is a
`GobObject` with a field its schema lacks. An exception thrown by your own code while
encoding, a property getter, a codec or a semantic type's conversion, becomes a
`GobEncodeException` with the original as its `InnerException`.

`BigInteger` as a `[GobStruct]` property type throws `GobEncodeException` at schema
derivation. That is deliberate: fail loud rather than silently truncate.

A value nested more than 10,000 levels deep throws `GobEncodeException`, as its decoder
would refuse it: each interface value, and each struct, slice, array or map inside a
value, is a level, and so is each struct or collection type whose definition is being
built. The thread's stack usually runs out first (about 1 KiB per level), which throws
`GobEncodeException` too, saying to encode on a thread with a larger stack; see
[Decoding](04-decoding.md#deeply-nested-values).

An `Encode` call is all or nothing. Everything it writes, type definitions and the
value, reaches the stream only when the call succeeds; one that throws writes
nothing and leaves the encoder as it was, so the types it would have defined are
defined by the next value that needs them, and the encoder can go on writing. (Go's
own encoder does not recover this way: after a failed `Encode` it may refer to types
it never sent.)

## Thread safety

`GobEncoder` serializes concurrent calls through an internal lock: `Encode`,
`Register`, and `RegisterCodec` all share it per instance.

```csharp
var enc = new GobEncoder(sharedStream);
Parallel.ForEach(items, item => enc.Encode(item));   // safe
```

`Gob.Encode` is inherently thread-safe: every call uses a fresh encoder.
