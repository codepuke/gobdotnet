# Changelog

All notable changes to gobdotnet are tracked here. The format loosely follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## v0.1.0

The first release. gobdotnet reads and writes Go's `encoding/gob` wire format
in C#, for .NET 10, with no runtime dependencies beyond the BCL. Streams decode
without a schema, into `GobObject`s that carry their field names, type name
and a schema, or into your own classes registered with `Register<T>`. To
encode, mark a class `[GobStruct]` (a `partial` class gets its schema from a
source generator, with no reflection, so it works under NativeAOT) or describe
the Go type with a `GobSchema` and `GobFieldType`. `time.Time` and `uuid.UUID`
map to `DateTimeOffset` and `Guid` with `DefaultCodecs.All`.

gobdotnet is installed as source, a clone or submodule checked out at the
release tag and referenced with `ProjectReference`; see the README. There is no
NuGet package.

### Wire compatibility

- Every value gobdotnet writes is checked by decoding it in Go (`go_verify`),
  and every Go-written fixture decodes to its JSON sidecar. Go's output is the
  reference.
- Interface values are read and written the way `encoding/gob` does: the type
  definitions they need sit inside the value, a top-level interface value
  (type ID 8) spans messages, and interfaces nest. Decoding an interface needs
  no registration.
- `GobInterface(goName, type, value)` puts any value in an interface position,
  not only a struct: `new GobInterface("int", GobFieldType.Int, 42L)`,
  `new GobInterface("map[string]int", GobFieldType.MapOf(...), map)`. On its own
  it is a top-level interface value, byte for byte what Go writes for
  `Encode(&x)` with `x` of type `any`.
- A nil interface used as a map key decodes to `GobNil.Value`, a singleton that
  prints as `nil`, since a `Dictionary` cannot hold a `null` key; the encoder
  writes it back as a nil interface.
- Recursive types encode: a `[GobStruct]` class with a property of its own type
  (`Node? Next`), or two classes that refer to each other, get a schema that
  refers to itself, on the reflection path and from the source generator alike.
- User type IDs start at 65. Go's `firstUserId` is 64 and a fresh Go process
  gives its first type ID 64; the difference is harmless, since IDs are
  per-stream labels.

### Marshalers and codecs

- A `GobEncoder`, `BinaryMarshaler` or `TextMarshaler` value with no codec
  decodes to `GobEncoded`, whose `Kind` records which of the three it was. The
  encoder writes a `GobEncoded` back verbatim, bypassing any codec, so an
  unknown marshaler value round-trips byte for byte.
- A decoded struct carries a schema that describes its marshaler fields as
  marshalers, so a decoded `Event{At time.Time, ID uuid.UUID}` re-encodes into
  a stream Go reads, with or without codecs.
- `TimeCodec` accepts exactly what Go's `time.Time.UnmarshalBinary` accepts:
  version 1 in 15 bytes, version 2 (an offset with seconds) in 16. A
  well-formed time a `DateTimeOffset` cannot hold (a year outside 1 to 9999,
  an offset beyond 14 hours or not in whole minutes, such as local mean time)
  stays `GobEncoded`, so it survives a round trip.
- A codec applies only to values of its own marshaler kind. A codec that
  throws on bytes from the wire is reported as a `GobDecodeException` naming
  the type.

### Your own classes

- A class registered with `Register<T>` gets each field by Go field name,
  `[GobField(Name = ...)]` included, converted to the property's type:
  integers to any integer type they fit, `double` to `float`, `time.Duration`
  to `TimeSpan`, slices to arrays and lists, maps to dictionaries, nested
  structs to classes. A value that cannot be converted is a
  `GobDecodeException` naming the property and both types; fields the class
  lacks are skipped, as in Go.

### Strings

- Strings must be valid UTF-8. By default a string that is not throws
  `GobDecodeException`, whose message names the setting that changes it:
  `new GobDecoder(stream) { StringErrors = GobStringErrors.Replace }`, or the
  `stringErrors` parameter of `Gob.Decode`, decodes it with U+FFFD instead,
  which can make distinct Go map keys collide.
- Map keys that differ in Go but are equal in .NET (`int(1)` and `int64(1)` in
  a `map[any]V`, which both decode to `1L`, and NaN keys) collapse to one
  entry, the last one read.

### Hostile input

Decoding untrusted bytes is safe and bounded. Errors are `GobDecodeException`,
never another exception type, and never a stack overflow, which .NET cannot
catch.

- Type IDs, field deltas, element counts, array lengths, message length (at
  most 1 GiB) and interface name length are validated before use; no count
  drives an allocation on its own.
- Nesting is limited to 10,000 levels, a constant, and by the thread's stack,
  which is checked before every level. A level takes about 1 KiB, so decoding
  values that deep needs a thread with a 16 MiB stack; the error says so.
- The struct fields a decoder fills with zero values are paid for out of one
  budget per decoder: 1,048,576 to start, plus 64 for every byte of every
  message read. A wide definition followed by many tiny values cannot make
  decoding cost more than the stream's size allows. Real data, mostly-zero
  wide structs included, stays well inside it. Each struct type's zero value
  is built once and shared.
- A stream that ends between values throws `EndOfStreamException`
  (`TryDecode` returns `false`); one cut anywhere else throws
  `GobDecodeException`.

### Not done, on purpose

- Duplicate map keys in a decoded map are not an error; the last one wins.
- The decoder is recursive. Deep values need a thread with a larger stack
  rather than an iterative rewrite.
- The package is not published to NuGet.
