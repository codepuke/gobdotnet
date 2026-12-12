# Changelog

All notable changes to gobdotnet are tracked here. The format loosely follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## v0.1.0

The first release. gobdotnet reads and writes Go's `encoding/gob` wire format
in C#, for .NET 10, with no runtime dependencies beyond the BCL. Streams decode
without a schema, into `GobObject`s that carry their field names, type name
and a schema, or into your own classes registered with `Register<T>`. To
encode, mark a class `[GobStruct]` or describe the Go type with a `GobSchema`
and `GobFieldType`. `time.Time` and `uuid.UUID` map to `DateTimeOffset` and
`Guid` with `DefaultCodecs.All`.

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
- A struct decoded from an interface keeps the name Go registered it under,
  verbatim, in `GobObject.GoName` (`"main.Point"`, or `"*main.Point"` for
  `gob.Register(&Point{})`), so it re-encodes into an interface Go reads back.
  `GoName` is null for a struct that was not in an interface.
- A struct in an interface slot goes out under its `GoName`, else the name
  `GobEncoder.Register(goName, schema)` maps its schema's name to, else its
  bare schema name, which Go rejects unless it registered the type under that
  name. This holds for `GobObject`s and `[GobStruct]` classes alike; nothing is
  registered automatically.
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
- A Go array decodes to an `object?[]` of its length. To encode one, describe
  the field with `GobFieldType.ArrayOf`; a C# array property is a slice.
- User type IDs start at 65. Go's `firstUserId` is 64 and a fresh Go process
  gives its first type ID 64; the difference is harmless, since IDs are
  per-stream labels.

### Marshalers and codecs

- A `GobEncoder`, `BinaryMarshaler` or `TextMarshaler` value with no codec
  decodes to `GobEncoded`, whose `Kind` records which of the three it was. The
  encoder writes a `GobEncoded` back verbatim, bypassing any codec, so an
  unknown marshaler value round-trips byte for byte.
- A codec implements `IGobCodec<T>`: `MarshalerType` (`"gob"`, `"binary"` or
  `"text"`), `Decode` and `Encode`. The non-generic `IGobCodec` it extends has
  boxed members, `ValueType`, `DecodeObject` and `EncodeObject`, which
  `IGobCodec<T>` implements by default and the encoder and decoder call. So a
  codec works the same passed to a `GobEncoder` or `GobDecoder` constructor, to
  `Gob.Encode` or `Gob.Decode`, or to `RegisterCodec`. A null codec, an unknown
  `MarshalerType` or a null `ValueType` is an argument error.
- A codec applies only to values of its own marshaler kind. Encoding checks
  that the codec's kind matches the schema field's and that the value is the
  codec's type, and reports either mismatch as a `GobEncodeException`. A codec
  that throws on bytes from the wire is reported as a `GobDecodeException`
  naming the type.
- Go sends some marshaler values without a type name: pointer fields, map keys
  and values, array elements, elements of slices of pointers, a top-level
  `Encode(&t)`, and, once a process has sent the type one of those ways, every
  value of it. Codecs are found by name, so such a value decodes as a
  `GobEncoded` with an empty `TypeName`. Decoding into a registered class, or
  `Decode<T>()` at the top level, picks the codec by the destination type
  instead: the one codec of the value's kind whose `ValueType` equals the
  property's type (after `Nullable`), for plain properties, list and array
  elements, and dictionary keys and values. Never a guess: an `object`
  property keeps the `GobEncoded`, and no codec, two codecs, bytes the codec
  rejects and a value it cannot represent are each a `GobDecodeException`
  naming the property.
- A decoded struct carries a schema that describes its marshaler fields as
  marshalers, so a decoded `Event{At time.Time, ID uuid.UUID}` re-encodes into
  a stream Go reads, with or without codecs.
- `TimeCodec` accepts exactly what Go's `time.Time.UnmarshalBinary` accepts:
  version 1 in 15 bytes, version 2 (an offset with seconds) in 16. A
  well-formed time a `DateTimeOffset` cannot hold (a year outside 1 to 9999,
  an offset beyond 14 hours or not in whole minutes, such as local mean time)
  stays `GobEncoded`, so it survives a round trip.

### Your own classes

- A class registered with `Register<T>` gets each field by Go field name,
  `[GobField(Name = ...)]` included, converted to the property's type:
  integers to any integer type they fit, `double` to `float`, `time.Duration`
  to `TimeSpan`, slices to arrays and lists, maps to dictionaries, nested
  structs to classes, unnamed marshaler values through the codec for the
  property's type. A value that cannot be converted is a `GobDecodeException`
  naming the property and both types; fields the class lacks are skipped, as
  in Go.

### Source generator

- `GobDotNet.SourceGenerators` builds the schema of every `partial`
  `[GobStruct]` type at compile time, from declaration order: a `class`,
  `struct`, `record` or `record struct`, generic or not, nested in `partial`
  types of any kind or not. It emits only the schema, exposed through
  `IGobStructGenerated.Schema`, and `GobSchema.For<T>()` and
  `GobSchema.For(Type)` return it.
- Encoding a `[GobStruct]` value reads its properties by reflection, and
  decoding into a registered class fills it by reflection, generator or not,
  so those paths are not trim- or NativeAOT-safe. `GobObject` values and
  dictionaries with an explicit `GobSchema` do not read properties by
  reflection.
- Diagnostics: `GOB001`, a warning, for a type that is not `partial` (its
  schema then comes from reflection); `GOB002` for a mixed
  `[GobField(Order)]`; `GOB003` for a property type gob cannot carry, such as
  `BigInteger`; `GOB004` for an abstract class or an interface. The last three
  are errors.

### Strings

- Strings must be valid UTF-8. By default a string that is not throws
  `GobDecodeException`, whose message names the setting that changes it:
  `new GobDecoder(stream) { StringErrors = GobStringErrors.Replace }`, or the
  `stringErrors` parameter of `Gob.Decode`, decodes it with U+FFFD instead,
  which can make distinct Go map keys collide. The setting covers type and
  field names in type definitions and the type names in interface values too.
- Map keys that differ in Go but are equal in .NET (`int(1)` and `int64(1)` in
  a `map[any]V`, which both decode to `1L`, and NaN keys) collapse to one
  entry, the last one read.

### Hostile input

Decoding untrusted bytes is safe and bounded. Errors are `GobDecodeException`,
never another exception type, and never a stack overflow, which .NET cannot
catch. The limits are listed in docs/04-decoding.md.

- Type IDs, field deltas, element counts, array lengths, message length (at
  most 1 GiB) and interface name length (at most 1,024 bytes, checked before
  the name is read) are validated before use; no count drives an allocation
  on its own.
- Nesting is limited to 10,000 levels, a constant, and by the thread's stack,
  which is checked before every level. A level takes about 1 KiB, so decoding
  values that deep needs a thread with a 16 MiB stack; the error says so.
- The struct fields a decoder fills with zero values are paid for out of one
  budget per decoder: 1,048,576 to start, plus `ZeroValueBudget` (64 by
  default) for every byte of every message body read, length prefixes
  excluded. Each struct value spends its type's field count. A wide definition
  followed by many tiny values cannot make decoding cost more than the
  stream's size allows, but legitimate data can reach the limit: Go's
  `make([]Wide300, n)` of all-zero 300-field structs decodes for n = 5,156 and
  is refused for n = 5,157, the same threshold pygob and gobts enforce. Raise
  it with `new GobDecoder(stream) { ZeroValueBudget = ... }` or the
  `zeroValueBudget` parameter of `Gob.Decode`: 0 keeps the floor alone,
  `long.MaxValue` turns the check off, and a negative value is an
  `ArgumentOutOfRangeException`. Each struct type's zero value is built once
  and shared.
- A stream that ends between values throws `EndOfStreamException`
  (`TryDecode` returns `false`); one cut anywhere else throws
  `GobDecodeException`.

### API notes for users of pre-release builds

- `IGobStructGenerated` has only `Schema`. The generated `CreateFromFields`
  and `WriteFields`, which nothing called and which broke the build for valid
  classes, are gone, and so is `IGobFieldWriter`.
- `GobEncoder.Register(goName, schema)` is used: it names a struct in an
  interface slot (see above). A `[GobStruct]` class is not auto-registered.
- `GobSchema.For<T>()` no longer requires `T` to be a class.
- Codecs passed to an encoder's constructor now encode, rather than throw.

### Not done, on purpose

- Duplicate map keys in a decoded map are not an error; the last one wins.
- The decoder is recursive. Deep values need a thread with a larger stack
  rather than an iterative rewrite.
- The package is not published to NuGet.
