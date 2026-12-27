---
title: Decoding
---

# Decoding

`GobDecoder` is a stream-oriented, thread-safe decoder. It maintains a type registry
across calls, so type definitions received in earlier messages are reused by later
ones.

```csharp
var dec = new GobDecoder(stream);
var dec = new GobDecoder(stream, DefaultCodecs.All);
var dec = new GobDecoder(stream) { StringErrors = GobStringErrors.Replace };
var dec = new GobDecoder(stream) { ZeroValueBudget = 1024 };
var dec = new GobDecoder(stream) { WrapInterfaces = true };

object? value = dec.Decode();               // GobObject, long, List<object?>, …
Point point   = dec.Decode<Point>();        // casts; InvalidCastException on mismatch
bool ok       = dec.TryDecode(out var v);   // false at end of stream
bool ok       = dec.TryDecode<Point>(out var p);

dec.Register<Point>("Point");               // map a Go struct name → C# type
dec.RegisterCodec("Time", TimeCodec.Instance);
```

**The caller owns the stream.** `GobDecoder` does not implement `IDisposable`.

## Structs become `GobObject`

With no registered C# type, a Go struct decodes to a `GobObject`, a read-only
dictionary that also carries the Go type name and the schema needed to re-encode it.

:::examples decode-struct

Because a `GobObject` knows its own schema, you can feed it straight back to an
encoder: `enc.Encode(gobObject)` reproduces an equivalent stream. That includes
fields of marshaler types such as `time.Time`, whether they decoded to a codec's
value or to a `GobEncoded`.

## Decoding into your own classes

`Decode<T>()` makes a top-level struct a new `T` of your own (a class, struct, record
or record struct), with no registration, as encoding one needs none:

```csharp
Point p = Gob.Decode<Point>(bytes);

var dec = new GobDecoder(stream);
Point next = dec.Decode<Point>();

public class Point { public long X { get; set; } public int Y { get; set; } }
```

`Register<T>` maps a Go struct name to a type, and every value of that struct type
then decodes to a new `T` wherever it is: through `Decode()`, and inside a slice, a
map or an interface value, as well as at the top level. A registration decides: a
struct whose Go name is registered becomes the registered type, so `Decode<T>()` of
another type throws `InvalidCastException`, as it does for a `T` registered under
another Go name. A struct inside a `T` needs neither: it becomes its property's type.

```csharp
var dec = new GobDecoder(stream);
dec.Register<Point>("Point");
var points = (List<object?>)dec.Decode()!;   // each element a Point
```

Fields are matched to properties by Go field name, honouring `[GobField(Name = ...)]`.
A field the class has no property for is skipped, as Go skips fields its struct
lacks. Each value is converted to its property's type: integers to any integer type
they fit, `double` to `float` when it fits, `[]byte` to `byte[]` or a new
`List<byte>`, `time.Duration` nanoseconds to `TimeSpan`, slices to arrays and lists,
maps to dictionaries, and a nested struct to the property's class. As Go's decoder
does for a `float32`, a finite `double` beyond `float.MaxValue` is out of range for a
`float`; an infinity, NaN, or a value too small for a `float` (which becomes 0) is not.
A marshaled value that decoded as a `GobEncoded`, because Go sent it without a type
name, goes through the one codec whose type is the property's (see
[Codecs](05-codecs.md#values-go-sends-without-a-type-name)). A value that cannot be
converted, such as a Go `string` for an `int` property, an integer too large for its
property (or a `double` too large for a `float` one), or a `GobEncoded` for a `DateTimeOffset` property when no codec produces a
`DateTimeOffset`, throws `GobDecodeException` naming the property and both types.

The type is created with a public parameterless constructor, then its properties
set (`init`-only ones too); or, without one, with its one public constructor whose
parameters all match properties by name and type, as a positional record's do:

```csharp
Reading r = dec.Decode<Reading>();

public record Reading(string Sensor, double Value);
```

A field that is missing or nil leaves its property as the constructor set it, and a
constructor parameter takes its default value. A type neither way applies to cannot
be decoded into (the source generator warns `GOB005`). A `partial` `[GobStruct]` type
is created by its source-generated factory, with no reflection; any other type by
reflection, which a trimmed or NativeAOT app turns off (see
[Source generator](06-source-generator.md#what-still-uses-reflection)).

## End of stream

`Decode()` throws `EndOfStreamException` when the stream is exhausted; `TryDecode`
returns `false` instead. End of stream is never swallowed silently.

Only a stream that ends exactly between values counts. A stream cut anywhere else
(inside a message, inside a length prefix, or after a value's type definitions but
before the value) is malformed, and `Decode()` throws `GobDecodeException`, as Go
reports `io.ErrUnexpectedEOF`. `TryDecode` throws too: `false` always means a clean
end.

Nor can your own code end a stream. An exception thrown while decoding by a
constructor or property setter of a class you registered, or by a codec, becomes a
`GobDecodeException` naming the type and the field, with the original as its
`InnerException`, on the generated path and the reflection one alike. So a setter that
decodes a nested gob payload, and throws `EndOfStreamException` for an empty one,
fails that value; the stream goes on with the next.

:::examples end-of-stream

## Interface values

No registration is required on the decode side. The stream is self-describing: the
concrete type definition is embedded inline and the decoder reconstructs the value
automatically. A struct in an interface decodes as a `GobObject` with `GobType` set
to the bare Go type name from its type definition (`"Point"`) and `GoName` set to the
name Go registered it under, as it travels on the wire: `"main.Point"` for
`gob.Register(Point{})`, `"*main.Point"` for `gob.Register(&Point{})`. The encoder
sends a `GobObject` into an interface under its `GoName`, so a decoded value
re-encodes to what Go sent (see [Encoding](03-encoding.md#interface-fields)). A
struct that did not come out of an interface has a `GoName` of `null`. Like any
string, the name follows `StringErrors`, and Go's 1,024-byte limit on it applies.

Interfaces nest to any depth: an interface holding a struct holding another
interface, or a slice or map of interfaces, decodes like any other value, as do
scalars and slices held in an interface. Go splits such a value across messages
when it has to define a type partway through; the decoder follows it. A recursive
type, such as Go's `type Node struct { Val int; Next *Node }`, decodes to a
`GobObject` whose schema refers to itself.

:::examples interface-values

### Keeping every interface value's Go name: `WrapInterfaces`

By default only a struct keeps the name it came in under; a number, string, slice,
map, named non-struct type (Go's `type Celsius float64`, registered as
`"main.Celsius"`) or marshaler in an interface decodes to the plain value, so it
needs a `GobInterface` again to be re-encoded into an interface. Set
`WrapInterfaces` (or pass `wrapInterfaces: true` to `Gob.Decode`) and every non-nil
interface value decodes to a `GobInterface` instead: the name Go sent, the
descriptor of the concrete wire type, and the value decoded as it would be without
the option. That covers interface fields, elements, map keys and values, nested
interfaces and a top-level interface value (Go's `Encode(&x)` with `x any`):

```csharp
using GobDotNet;

// What Go's Encode(&x) sends for var x any = 42.
byte[] bytes = Gob.Encode(new GobInterface("int", GobFieldType.Int, 42L));

var dec = new GobDecoder(new MemoryStream(bytes)) { WrapInterfaces = true };
var value = (GobInterface)dec.Decode()!;
Console.WriteLine($"{value.GoName} {value.Value}");   // int 42

// It re-encodes as Go sent it: the same name, and a type Go accepts.
byte[] again = Gob.Encode(value);
Console.WriteLine(again.SequenceEqual(bytes));        // True
```

- A struct is wrapped too: `GobInterface("main.Point", GobFieldType.StructOf(schema),
  point)`, whose `GobObject` still has its `GoName`. The descriptor is the one the
  decoded schemas use, built once per type, so a struct's is its schema's.
- A nil interface is still `null`, and a nil map key `GobNil.Value`.
- Two `GobInterface`s are equal when their names and values are (the type is not
  compared). So a `map[any]V` keeps keys that are distinct in Go but equal in .NET,
  such as `int(1)` and `int64(1)`, and is looked up with a new `GobInterface`:
  `map[new GobInterface("int64", GobFieldType.Int, 1L)]`.
- With the option on, a top-level interface value is a `GobInterface`, so
  `Decode<long>()` of one throws `InvalidCastException`; ask for `GobInterface`.
- A value a codec decoded (a `DateTimeOffset` for a `time.Time`) re-encodes only
  through an encoder with the same codec. Decode without codecs, keeping
  `GobEncoded`s, for a byte-exact round trip.
- A registered class (`Register<T>`) in an interface is wrapped as it decoded, and
  re-encodes by Go field name. A property typed `object` (or `GobInterface`) gets the
  `GobInterface`; a property of any other type gets the value it holds, converted as
  usual.

## Maps

A Go map decodes to a `Dictionary<object, object?>`, whatever its key and value
types. Its keys follow .NET equality, which differs from Go's in a few places, so
keys that are distinct in Go can be equal in .NET. A map that would lose entries that
way throws `GobDecodeException`, saying how many of its keys are equal here and what
keeps them apart; nothing is dropped silently. The cases:

- In a `map[any]V`, integers of different Go types with the same value, such as
  `int(1)` and `int64(1)`, both decode to the `long` 1. Unsigned integers all decode
  to `ulong`, and floats to `double`, in the same way. Decode with `WrapInterfaces`
  to keep them apart: each key is then a `GobInterface` that compares by its Go name
  and value (see
  [Interface values](#keeping-every-interface-values-go-name-wrapinterfaces)).
- Two `time.Time` keys at one instant in two zones, or less than 100 ns apart, are
  one `DateTimeOffset`. Go sends map keys without their type name, so they decode as
  `GobEncoded`, which stay apart; the error comes when they go into a registered
  class's `Dictionary<DateTimeOffset, V>` through a codec. Decode without one to keep
  the `GobEncoded` keys.
- Strings that are not valid UTF-8, decoded with `GobStringErrors.Replace`, can
  become one string (see [Strings](#strings)). The default, `Strict`, refuses them.
- Go keeps every NaN key of a `map[float64]V` as its own entry, since NaN never
  equals itself. .NET's `double.Equals` treats all NaNs as equal, so such a map
  cannot be decoded.

Struct and array keys decode to `GobObject` and `object?[]`, which compare by
reference. No two are equal, but finding one by value means iterating over the
dictionary.

A stream chooses its map keys, and .NET's default hash of a `long` XORs its two
halves, so a stream of keys whose halves are equal would all hash alike and make
filling the dictionary quadratic. Decoded maps (and the typed dictionaries the decoder
fills for a registered class) hash their keys with `System.HashCode`'s per-process
seed instead, mixing the whole value of integers, floats, complex numbers, times and
UUIDs, and of a `GobInterface`'s value. Equality is each key type's own, so lookups
work as they would with the default comparer.

An absent map field decodes to an empty `Dictionary`, as an absent slice field decodes
to an empty `List`: Go omits a nil map and sends an empty one, so a nil Go map comes
back empty and writable, and re-encodes as an empty map.

A `Dictionary` cannot hold a `null` key, so a nil interface key, as in Go's
`map[any]int{nil: 1, "a": 2}`, decodes to the key `GobNil.Value`, a singleton that
prints as `nil`. The encoder writes `GobNil.Value` back as a nil interface:

```csharp
var map = (Dictionary<object, object?>)Gob.Decode(bytes)!;
long one = (long)map[GobNil.Value]!;
```

## Strings

A Go `string` may hold any bytes, but a .NET `string` holds text. By default a string
that is not valid UTF-8 throws `GobDecodeException`, and the message names the setting
that changes it. Set `StringErrors` to `GobStringErrors.Replace` to decode such strings
with U+FFFD in place of each invalid sequence instead:

```csharp
var dec = new GobDecoder(stream) { StringErrors = GobStringErrors.Replace };
var value = Gob.Decode(bytes, stringErrors: GobStringErrors.Replace);
```

The encoder is strict the other way, with no option: a .NET string holding a lone
surrogate, which UTF-8 cannot encode, throws `GobEncodeException` rather than going
out with U+FFFD in its place.

Replacing is lossy. Distinct Go strings can decode to the same .NET string, so
Go's `map[string]int{"\xff": 1, "\xfe": 2}` would decode to one entry, `"\uFFFD"`:
that throws `GobDecodeException` instead (see [Maps](#maps)).

## Errors

```csharp
// End of stream
try { dec.Decode(); }
catch (EndOfStreamException) { /* stream exhausted */ }

// …or avoid the exception entirely:
if (!dec.TryDecode(out var value)) { /* end of stream */ }

// Malformed wire data
try { dec.Decode(); }
catch (GobDecodeException ex) { }

// Type mismatch
try { dec.Decode<Point>(); }
catch (InvalidCastException) { /* decoded value is not a Point */ }
```

A stream decodes to `GobDecodeException`, never another exception type, however it is
damaged: a string that is not valid UTF-8 (unless `StringErrors` is `Replace`), a
count or length larger than the message, a type ID outside the `int` range or never
defined, a type defined twice, a field number past the end of the struct, or any of
the limits below. Counts never drive an allocation on their own, so a forged length
costs no more memory than the message that carries it.

Most errors are confined to the value they occur in: the stream is framed in
messages, each with its length, so after a damaged value the next `Decode` reads the
next message. Framing errors are fatal instead, since the decoder has lost its place
in the stream: a message length prefix of more than 8 bytes, a length of 1 GiB or more,
and a stream that ends inside a length prefix or a message body. After one, every
`Decode` and `TryDecode` throws `GobDecodeException` ("Gob stream unusable after an
earlier framing error: ..."), with the first error as its `InnerException`, and none
reports a clean end.

## Limits

| Limit | gobdotnet | Option |
|---|---|---|
| Message size | A body of 1 GiB or more is refused. Go's own cap is 8 GiB on 64-bit platforms (1 GiB on 32-bit). | none |
| Nesting depth | 10,000 levels, and the thread's stack, about 1 KiB per level, which binds first on a small stack | none |
| Zero-value budget | 1 Mi (1,048,576) struct field slots, plus 64 per byte of message body | `ZeroValueBudget` |
| Interface type name | 1,024 bytes, as in Go; the encoder refuses to write a longer one | none |
| Type IDs | Go's `int32` range; a stream defines its own types from 64 up, as Go does | none |
| Counts and lengths | Checked against the bytes present, never allocated ahead | none |
| Map keys | Hashed with a per-process seed, so a stream cannot choose keys that collide | none |
| Strings | Valid UTF-8 | `StringErrors` (see [Strings](#strings)) |

`GobDecoder` takes every option as an init property, and `Gob.Decode` as a parameter.
Every limit throws `GobDecodeException`. The [wire format notes](07-wire-format.md)
compare the nesting limits of the three ports.

### The zero-value budget

A struct value holds a value for every field its type declares, sent or not, as in
Go, and those zeros cost work and memory that the stream does not pay for in bytes:
Go omits zero fields, so a stream could define a struct of 50,000 fields once and
then send thousands of two-byte values that set none of them. So each `GobDecoder`
keeps a zero-value budget of struct field slots. It starts at 1 Mi (1,048,576), every
message read adds 64 slots per byte of its body (the length prefix does not count),
and every struct value decoded spends its declared field count. A stream that
overdraws it throws `GobDecodeException`, whose message names `ZeroValueBudget`.

The rule, then: the struct values in a stream may declare, between them, 1 Mi fields
plus 64 for every byte of the stream. A struct value that takes at least one byte per
64 declared fields pays for itself; only values that are almost entirely zero draw on
the 1 Mi. For example, Go's `make([]Wide300, n)`, a slice of all-zero values of a
300-field struct, costs one byte per element: with `n` = 5,156 (a 7.6 KB stream) it
decodes, and with 5,157 it is refused. pygob and gobts draw the line at the same
element. A `Wide300` with two small fields set takes at least five bytes, which earn
320 slots, so a slice of those decodes at any length.

`ZeroValueBudget` sets the slots earned per byte. Raise it for data you trust to be
sparse, set it to `0` to allow only the 1 Mi, or set it to `long.MaxValue` to turn
the check off:

```csharp
var dec = new GobDecoder(stream) { ZeroValueBudget = 1024 };
object? value = Gob.Decode(bytes, zeroValueBudget: long.MaxValue);
```

A negative value throws `ArgumentOutOfRangeException`. Each slot is an 8-byte
reference, so at the default rate a stream can make the decoder hold about 512 bytes
for each byte it sends: linear in the input, but large.

### Deeply nested values

The decoder recurses once per level of nesting, taking about 1 KiB of stack per level,
and a stack overflow cannot be caught in .NET: it ends the process. So before each
level the decoder checks the stack, and when the thread's stack runs out it throws
`GobDecodeException` saying so. A thread's default stack is 1 MiB on Windows, room for
about 1,000 levels, and on Linux usually 8 MiB (it follows `ulimit -s`), room for about
8,500. To decode values nested up to the 10,000-level limit, decode on a thread
created with a larger stack:

```csharp
object? value = null;
ExceptionDispatchInfo? error = null;
var thread = new Thread(() =>
{
    try { value = Gob.Decode(bytes); }
    catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
}, maxStackSize: 16 * 1024 * 1024);
thread.Start();
thread.Join();
error?.Throw();   // rethrows a decode error on the calling thread
```

An exception that escapes a `Thread` ends the process, so catch it inside and rethrow
it after `Join`. The encoder checks its stack the same way, in values and in the type
definitions it writes, and the same fix applies. It also enforces the 10,000-level
limit, counting levels as the decoder does (each interface value, and each struct,
slice, array or map inside a value, is a level, and so is each struct or collection
type whose definition is being built), so it never writes a value the decoder refuses
for its depth.

Exception hierarchy:

```
GobException : Exception
├── GobDecodeException   (malformed wire data)
└── GobEncodeException   (unsupported type, missing codec, schema error)
```

`EndOfStreamException` is the BCL type, not a gob-specific one.

## Thread safety

`GobDecoder` serializes concurrent calls through an internal lock: `Decode`,
`TryDecode`, `Register`, and `RegisterCodec` all share it per instance.

```csharp
var dec = new GobDecoder(sharedStream);
// Each Decode() returns the *next* value; concurrent callers get different
// values, not the same value duplicated.
```

`Gob.Decode` is inherently thread-safe: every call uses a fresh decoder.
