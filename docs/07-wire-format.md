---
title: Wire Format Notes
---

# Wire format notes

gobdotnet reproduces Go's `encoding/gob` behaviour, quirks included. Where the Go
source does something surprising, the library does the same thing; that fidelity is
the whole point. These are the details that most often surprise people.

## Compatibility

- **User type ids start at 65.** Go's constant is `firstUserId = 64`, and the first
  type Go defines gets id 64. gobdotnet starts one higher, which Go's decoder accepts:
  any unused id from 64 up is valid. Go's in-process type registry also accumulates
  ids across encode calls, so a fresh C# encoder and a long-lived Go encoder assign
  *different* ids to the same struct even though the decoded values are identical.
  Validate struct output by decoding and comparing values structurally, not
  byte-for-byte. Byte-level comparison is only reliable for scalars, which carry no
  user type ids.
- **Map iteration order is non-deterministic in Go.** Never byte-compare gob output
  that contains a map.
- **Field order must match Go's source declaration order.** Use
  `[GobField(Order = N)]` when your C# property order differs.
- **Zero-valued fields are omitted entirely.** The decoder pre-populates every field
  with its zero value before running the delta loop.
- **The first field delta is 1, not 0.** Field indices start at -1, and a delta of 0
  is the struct terminator.
- **Nested struct fields are unwrapped:** no type definition, no byte-count prefix,
  just raw delta-encoded bytes.
- **gobdotnet writes collection wire types with an empty `CommonType.Name`,** so the
  `Id` field goes with delta=2, skipping the absent name. Go accepts that. Go itself
  names them by their Go syntax (`"map[string]int"`, `"[]int"`, `"[2]int"`), and the
  decoder reads and ignores the name.
- **Top-level non-struct values use a singleton wrapper:** the payload is
  `0x00` followed by the encoded value.
- **Float bytes are reversed.** Go encodes floats as byte-reversed IEEE 754, then as an
  unsigned int, which compresses trailing zeros well.
- **Interface values can span messages.** When an interface's concrete type is new,
  Go ends the message at the type definition and continues the value in the next
  one; inside another interface's value, each definition is a length-prefixed chunk
  instead. The byte count before an interface's value is advisory (it covers only
  the first chunk), so the decoder ignores it and reads the value in place, as Go
  does. The encoder frames interface values the same way, so Go decodes nested
  interfaces and slices and maps of interfaces from gobdotnet.
- **Marshaler type names are unqualified** on the wire (`"Time"`, `"UUID"`) because Go
  derives them from `reflect.Type.Name()`. Interface concrete-type registration is the
  opposite: it uses the qualified name (`"main.Point"`).

## Limitations

- **No async API.** `EncodeAsync` / `DecodeAsync` are explicitly out of scope. Use a
  thread-pool worker with the synchronous API if you need one.
- **Bounded input.** A message may be at most 1 GiB (Go allows 8 GiB), and values
  nest at most 10,000 levels deep, fewer on a thread with a small stack. Beyond
  either, decoding throws `GobDecodeException`; encoding too deep a value throws
  `GobEncodeException`.
- **Nesting depth differs between the ports.** Each port caps how deeply a value may
  nest, and each is bounded in practice by its runtime's stack. Each encoder enforces
  its own decoder's limit, counting levels as that decoder does, so it never writes a
  value its decoder would refuse for depth:

  | Port | Depth limit | Configurable | Bounded in practice by |
  |---|---|---|---|
  | gobts | 1,000 | yes, an option | the JavaScript engine's stack |
  | pygob | 10,000 | yes, an option | Python's recursion limit: about 400 to 500 levels at the default |
  | gobdotnet | 10,000 | no, a constant | the thread's stack: about 1 KiB per level |

  Past the stack, gobdotnet throws `GobDecodeException` when decoding and
  `GobEncodeException` when encoding, in a value or in the type definitions it needs;
  decode or encode on a thread with a 16 MiB stack to reach its limit. See
  [Decoding](04-decoding.md#deeply-nested-values).
- **The zero-value budget.** Go omits zero fields, so a struct value with thousands
  of fields can take one byte, and each field still decodes to its zero value. A
  decoder fills in at most 1,048,576 struct fields plus 64 per byte of message body,
  over its whole life; past that it throws `GobDecodeException`. Values that set even
  a few fields pay their way, but all-zero values of a wide struct do not: Go's
  `make([]Wide300, 5156)` of a 300-field struct decodes and 5,157 elements do not.
  `ZeroValueBudget` changes the rate, or turns the check off. See
  [Limits](04-decoding.md#limits).
- **Map keys use .NET equality.** Go keys that are distinct in Go but equal in .NET,
  such as `int(1)` and `int64(1)` in a `map[any]V`, or several NaN keys, decode to one
  entry, unless the keys are interface values decoded with `WrapInterfaces`. See
  [Decoding](04-decoding.md#maps).
- **Interface values other than structs need their Go name to re-encode.** A struct
  decoded from an interface keeps the name Go sent it under; a number, slice, map or
  marshaler keeps it only when decoded with `WrapInterfaces`, which returns every
  interface value as a `GobInterface`. Without the option, wrap such a value in a
  `GobInterface` to put it back in an interface. See
  [Decoding](04-decoding.md#keeping-every-interface-values-go-name-wrapinterfaces).
- **No pointer types.** Go pointers are transparent in gob; gobdotnet does not model
  them.
- **No `BigInteger`.** Throws `GobEncodeException` at schema derivation: fail loud,
  never silently truncate.
- **A top-level Go array decodes to `object?[]`, which needs its type to encode.**
  Go's `[3]int` sent on its own decodes to an `object?[]` of 3 elements (a slice to
  `List<object?>`, a map to `Dictionary<object, object?>`), whose C# type does not
  say which Go type it was: encode it with
  `enc.Encode(arr, GobFieldType.ArrayOf(GobFieldType.Int, 3))` (see
  [Encoding](03-encoding.md#top-level-values-with-their-go-type)). An array inside a
  decoded struct keeps its type in the struct's schema (`ArrayOf`), so it re-encodes
  as an array with no help. A C# array property derives as a slice.
- **`time.Duration` precision.** `TimeSpan` has 100 ns tick precision; sub-tick
  nanoseconds are truncated on decode.
- **`time.Time` values `DateTimeOffset` cannot hold** (years outside 1 to 9999,
  offsets beyond ±14 hours or not in whole minutes) decode as `GobEncoded`, which
  re-encodes unchanged. See [Codecs](05-codecs.md#built-in-codecs).
- **Zone name loss.** Go's IANA zone name does not survive a round-trip through
  `DateTimeOffset`.
- **Semantic types are encoder-side only.** The decoder returns the underlying wire
  primitive; converting back is the caller's job. See [Schemas](02-schemas.md#semantic-types).

## Performance

Measured on an Apple M3 Max, .NET 10.0.5, BenchmarkDotNet short job, against
Newtonsoft.Json for equivalent payloads. The target is *within 2× of
Newtonsoft.Json*; gobdotnet does not try to compete with MessagePack-CSharp.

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

Scalars and mixed payloads sit inside the target. Small-struct encode is 3–4× slower
than JSON (dictionary lookup overhead in the benchmark setup). Collections are
consistently *faster* than JSON: the binary format is more compact and skips text
parsing entirely.
