# Changelog

All notable changes to gobdotnet are tracked here. The format loosely follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## v0.2.2

The source generator runs on every .NET 10 SDK. Install it the same way, at
tag `v0.2.2`.

### Fixes

- **The generator is built against Roslyn 5.0.0**, the compiler of the first
  .NET 10 SDK band (10.0.1xx). It was built against 5.3.0, so a 10.0.1xx SDK
  reported CS9057 and skipped it: `partial` `[GobStruct]` types got no
  generated schema, reader or factory and fell back to reflection, which
  NativeAOT turns off.

### Dependencies

- Tests run on xUnit v3 (`xunit.v3.mtp-off` 4.0.4, so `dotnet test` still runs
  through VSTest), FsCheck.Xunit.v3 3.6.1, Microsoft.NET.Test.Sdk 18.13.0,
  xunit.runner.visualstudio 4.0.2 and coverlet.collector 10.1.1, and drive the
  generator with Roslyn 5.13.0. Xunit.SkippableFact is gone: the Go
  cross-validation tests skip with `Assert.SkipUnless`.
- The Go test harness's module path is `github.com/codepuke/gobdotnet/tests`.

## v0.2.1

`Decode<T>` into a type of your own needs no registration. Install it the same
way, at tag `v0.2.1`.

### Fixes

- **`Gob.Decode<T>`, `GobDecoder.Decode<T>` and `TryDecode<T>` create a
  top-level struct as `T`** with no `Register<T>` call, as encoding one needs
  none. `Gob.Decode<Point>(Gob.Encode(new Point { X = 3, Y = 4 }))` threw
  "InvalidCastException: Decoded gob value of type GobObject cannot be cast
  to Point". When the struct's Go name is not registered, and `T` is a class or
  struct the decoder can create (a `[GobStruct]` type through its generated
  factory, so it works under NativeAOT, or by reflection; any other type
  `Register<T>` takes) that is not itself registered under another Go name,
  the value becomes a `T`, as a registration for that one value would. A
  registration still decides: a struct whose Go name is registered becomes the
  registered type, and `Decode<T>` of another type throws
  `InvalidCastException` as before. `Decode<GobObject>()`, `Decode<object>()`,
  and types no struct decodes to (primitives, strings, collections, the base
  library's types) are unchanged, and so is a struct inside a top-level
  interface value, which Go would not decode into a `T` either.

## v0.2.0

NativeAOT and trimming, interface values that keep their Go names, and
collection types that contain themselves. Install it the same way, at tag
`v0.2.0`.

### Breaking changes

- **A map whose keys are distinct in Go but equal in .NET throws
  `GobDecodeException`**, where v0.1.0 kept the value read last: `int(1)` and
  `int64(1)` in a `map[any]V` without `WrapInterfaces`, NaN keys, strings
  decoded with `StringErrors.Replace`, and, going into a registered class's
  `Dictionary<DateTimeOffset, V>`, times at one instant in two zones or under
  100 ns apart. The message says how many keys collapsed and what keeps them
  apart.
- **`Encode<T>` goes by the value's own type when `T` is `object`, an
  interface or an abstract class**, and by `T` otherwise. `Encode<object>(42L)`,
  a `[GobStruct]` instance typed `object`, and every item of a
  `List<object>` encoded in a loop threw "Cannot encode type System.Object";
  they now go out as what they are, and `Encode<IReadOnlyList<long>>` as a
  slice. **`Encode<object?>(null)` writes Go's top-level nil interface**
  (`03 10 00 00`, what Go's `Encode(&x)` writes for a nil `any`), as
  `Encode(null, GobFieldType.Interface)` does; **a null of any other `T`
  throws** `GobEncodeException` saying it is null and naming `T` (v0.1.0 wrote
  an empty string for a null `string`, and an empty collection for a null
  one). A top-level `TimeSpan` goes out as a `time.Duration` and a `Nullable<T>`
  with a value as its value, where both threw. The README's `[]T` row now says
  which types declare a slice (`List<T>`, `IList<T>`, `T[]`) and which encode
  as one in a `SliceOf` slot (any `IEnumerable` but a string).
- **A string with a lone surrogate throws `GobEncodeException`** when
  encoded, in a value or a name; v0.1.0 wrote U+FFFD in its place, so the
  string changed silently. Encoding is strict with no option, as decoding is
  by default.
- **A `List<byte>` or `IList<byte>` property is Go's `[]byte`**, on both paths
  and at any position (a property, an element, a map value), not a `[]uint`,
  which no Go program means by a byte list: Go refused it ("wrong type
  ([]uint8)"). It encodes as a copy, and a decoded `[]byte`, an absent one
  included, goes into such a property as a new `List<byte>`, where it threw.
- **Inherited properties are wire fields on the source-generated path too**,
  base-most class first. Adding `partial` to a `[GobStruct]` class used to drop
  its base classes' properties from the wire with no diagnostic, while
  reflection kept them. Both paths now list the same properties in the same
  order: each class's own in declaration order, base-most first, an override
  in its base property's place (reflection ordered everything by
  `MetadataToken`). A new error, `GOB006` (`GobEncodeException` on the
  reflection path), reports a `new` property hiding an inherited one of the
  same wire name. A property whose getter the type cannot call (a base's
  private one) is not a field, and one whose setter it cannot call is not set,
  on both paths; inherited `required` members are set, so the generated code
  compiles.
- **A value of the wrong C# type for its Go kind throws `GobEncodeException`**,
  where v0.1.0 wrote something else or let a platform exception out: `3.7` in
  an `int` field went out as 4, `"12"` as 12, a `char` as its code, a string
  in a slice field as its characters, a non-collection as an empty slice or
  map, a nested struct given as any other object as an all-zero struct, and an
  out-of-range integer threw `OverflowException`. Each kind now takes the
  types its decoder produces plus exact conversions (any integer type or enum
  in range for an `int` or `uint`, an integer for a `float`, a `List<byte>`
  for `[]byte`, any `IEnumerable` but a string or dictionary for a slice, a
  dictionary with string keys for a struct), and the message names where the
  value is (`S.Items[1].X:`), the Go kind and the C# type. A dictionary or
  `GobObject` with a name the struct has no field for is an error (it was
  dropped silently), and so is a struct value whose own schema has another
  definition than the field's. Exceptions from user code while encoding
  (getters, semantic conversions) are wrapped as codec exceptions already
  were, with the original as `InnerException`.
- **An empty map field is sent**, with a count of 0, as Go sends one; only a
  null map is omitted. v0.1.0 omitted empty maps, so Go read `map[string]int{}`
  back as nil, and a Go receiver that wrote to it panicked. An absent map field
  still decodes to an empty `Dictionary`, so a nil Go map comes back empty and
  re-encodes as an empty map; set the field to null to send a nil map. Empty
  slice fields are omitted whatever `IEnumerable` holds them (only an empty
  `ICollection` was), and a lazy sequence is enumerated once.
- **An absent array field decodes to `null`**, not an empty `object?[]`. Go
  omits an array field only when it is a nil pointer (`*[3]int`), and v0.1.0
  wrote the empty array back as a count of 0, which Go rejects ("length
  mismatch in decodeArray"). `null` is omitted again, so the nil pointer
  survives the round trip.
- **The encoder checks a Go array's length** wherever one goes (a field, an
  element, a map key or value, an interface value, the top level). Any other
  count, a null outside a struct field, or a value that is not a collection
  throws `GobEncodeException` naming both counts; v0.1.0 wrote streams Go
  rejected.
- **Reflection over `[GobStruct]` types is off in NativeAOT apps**, and in a
  trimmed app that sets the new feature switch. A type the source generator
  does not extend (not `partial`, or generic) then throws
  `GobEncodeException` or `GobDecodeException` naming it, where v0.1.0 lost
  its fields silently (even a `partial` type's, under NativeAOT). Declare it
  `partial`. JIT apps are unaffected.
- **`GobInterface` has value equality** by `GoName` and `Value` (not `Type`),
  and its constructor rejects `GobFieldType.Interface` as the type with
  `ArgumentException`.
- **`GobEncoder.Register(goName, schema)` keys by the schema's definition**
  (its name and its fields, in order), not its name alone: it applies to the
  structs whose schemas have that definition, so a registration made with a
  hand-built schema no longer covers a same-named class with other fields.
- **`GobFieldType.SliceOf(Func<...>)` and friends take `Func<GobFieldType?>`**
  (new in this release; listed because the delegate type is part of the
  signature).
- **`GOB001`'s message** now says that trimmed and NativeAOT apps disable the
  reflection fallback. A new warning, `GOB005`, can appear on existing types:
  a `[GobStruct]` type with no public parameterless constructor and no single
  public constructor matching its properties, which can be encoded but not
  decoded into.

### Trimming and NativeAOT

- The source generator emits, for each non-generic `partial` `[GobStruct]`
  type, a field reader and a factory alongside the schema, and registers all
  three with a `[ModuleInitializer]` (through the containing types for a
  nested one, so privately nested types work). The encoder, the decoder and
  `GobSchema.For` use them first, with no reflection, so such a type works
  trimmed and under NativeAOT. `GobGenerated` and `GobFieldValues` are the
  `[EditorBrowsable(Never)]` support the generated code calls.
- The factory converts decoded values as the reflection path does, with the
  same error messages: integer widths, `double` to `float`, `Duration`,
  `byte[]`, `Complex`, codec types (including an unnamed marshaled value, by
  destination type), lists, arrays, dictionaries and nested `[GobStruct]`
  types.
- Construction, generated or by reflection: a public parameterless
  constructor, then settable, `init`-only and `required` properties; otherwise
  the one public constructor whose parameters all match properties by name and
  type, so **positional records and record structs can now be decoded into**.
  A missing or nil field leaves its property as the constructor set it.
- **`GobDecoder.Register<T>` has no constraint** (it was `class, new()`): a
  struct, record or record struct registers too.
- Reflection over user types sits behind the feature switch
  `GobDotNet.Reflection.IsEnabled` (`[FeatureSwitchDefinition]`,
  `[FeatureGuard]`), off when the runtime cannot generate code. A trimmed app
  turns it off with
  `<RuntimeHostConfigurationOption Include="GobDotNet.Reflection.IsEnabled" Value="false" Trim="true" />`;
  without that line, a trimmed publish warns (IL2026). The library no longer
  suppresses the trim and AOT analyzers over reflection on user types.
- `GobDotNet.AotSmoke`, a console app in the solution with `PublishAot` and
  warnings as errors, round-trips generated classes, records, record structs,
  init-only properties, codecs, `GobObject` and `GobInterface`, and checks
  that a type that is not `partial` throws. With `GOBDOTNET_AOT_SMOKE=1` the
  tests publish it NativeAOT and trimmed and have Go read what it writes.

### Interface values

- **`GobDecoder.WrapInterfaces`** (and `wrapInterfaces: true` on `Gob.Decode`)
  decodes every non-nil interface value, nested and top-level ones included,
  to a `GobInterface` with the name Go sent and the concrete wire type's
  descriptor, so a number, slice, map, named non-struct type
  (`main.Celsius`) or marshaler re-encodes into an interface as it came. Off
  by default. With it, a `map[any]V` keeps keys that are distinct in Go but
  equal in .NET, such as `int(1)` and `int64(1)`.
- A registered class's property of any type but `object` takes a wrapped
  value's `Value`.

### Encoding

- **`GobEncoder.Encode(object? value, GobFieldType type)`** and
  `Gob.Encode(value, type, codecs)` write a top-level value of any Go type,
  so a decoded top-level array, slice or map (whose C# type does not say
  which Go type it was) re-encodes: `enc.Encode(arr, GobFieldType.ArrayOf(GobFieldType.Int, 3))`.
- **Collection types that contain themselves**, Go's `type S []S`,
  `type M map[string]M` and `type A [2][]A`: `GobFieldType.SliceOf(() => S)`,
  `MapOf(key, () => M)` and `ArrayOf(() => ..., n)` take the element type as
  a function, called once when first needed. The decoder builds the same
  descriptors, so such a value decodes and re-encodes; v0.1.0 typed the inner
  occurrence as an interface and could not re-encode it. Acyclic collections
  keep their bytes.

### Fixes

- **Struct schemas with one name and other fields kept one type ID**, so the
  second one's fields went out against the first one's definition: Go's
  `a.Pair{X, Y}` and `b.Pair{Y, X}` (both `Pair` on the wire) came back with
  `X` and `Y` swapped, `a.Point{X int}` and `b.Point{Name string}` made Go
  reject the stream, and two `[GobStruct("Pair")]` classes in two namespaces
  did the same. Two schemas now share a type ID exactly when their definitions
  are identical: the same name, the same field names in the same order, and
  field types compared the same way. `GobEncoder.Register` keys by definition
  too, so `Register("a.Point", a)` and `Register("b.Point", b)` both hold.
- Two struct types Go sends unnamed (a struct first reached as a map key or
  value, or an array element) shared one type ID when re-encoded, and Go
  rejected the stream ("field numbers out of bounds"). Each unnamed schema now
  has its own, and two unnamed schemas with one definition share one, so a
  `map[P]P` whose key and value schemas are two equal objects reaches Go as
  one type.
- An encode abandoned by an exception left type IDs reserved without their
  definitions, which a later encode on the same encoder could reference.
- **Deep type definitions killed the process.** Re-encoding a decoded value
  whose struct types nest about 1,500 deep (a 40 KB stream) on a 1 MiB stack
  overflowed it in the type definition walk, which had no stack check. Every
  recursive type function now checks the stack and throws
  `GobEncodeException`. The encoder also enforces its decoder's 10,000-level
  limit, counting levels as the decoder does, so it no longer writes values
  its own decoder refuses on a thread with a large stack.
- An unnamed struct in an interface slot (a `[GobStruct("")]` class, or a
  struct type Go sent unnamed) was written with an empty name, which is a nil
  interface, followed by its value: a corrupt stream. It now throws
  `GobEncodeException` pointing at `Register` and `GobInterface`.
- An indexer was taken for a wire field: the reflection path threw
  `TargetParameterCountException` encoding the type, and the generated code
  of a `partial` type did not compile. Both paths now skip indexers.
- A Go `float64` decoded into a `float` property turned `1e300` into Infinity
  silently. A finite value past `float.MaxValue` is now a `GobDecodeException`
  ("out of its range"), as Go's decoder refuses it for a `float32`, on both
  paths; infinities, NaN and underflow still convert.
- **A `TimeSpan` past Go's `time.Duration` range wrapped silently**:
  `TimeSpan.MaxValue` went out as -100 ns, and 300 years as a large negative
  number. The nanosecond count is now range-checked, and one past about ±292
  years throws `GobEncodeException` naming the `TimeSpan` and the range.
- **An exception from your own code while decoding could end the stream
  silently.** A generated factory ran constructors and setters unwrapped, so an
  `EndOfStreamException` from a setter that decodes a nested payload made
  `TryDecode` return false, losing that value and the rest; the reflection path
  let `TargetInvocationException` out. Constructors, setters and codecs that
  throw (any exception, the library's own included) now give a
  `GobDecodeException` naming the type and the field, with the original as
  `InnerException`, and the same message on both paths.
- The encoder wrote interface type names over 1,024 bytes, which Go's decoder
  and gobdotnet's refuse ("name too long"). A longer name is now
  `GobEncodeException` when written, and `ArgumentException` from the
  `GobInterface` constructor and `Register`.
- An interface value whose concrete type is the interface type itself (ID 8)
  decoded to null without `WrapInterfaces` and threw with it; Go always
  refuses one. It is now a `GobDecodeException` either way.
- **A framing error is fatal and sticky.** After a corrupt message length (a
  prefix of more than 8 bytes, a length past the limit) or a stream cut inside
  a length prefix or a body, the decoder read on from the wrong place, so
  later calls decoded garbage, lost the last good value and then reported a
  clean end. Every later `Decode` and `TryDecode` now throws
  `GobDecodeException` ("Gob stream unusable after an earlier framing error:
  ...", the first error inside). Errors inside a well-framed message are not
  sticky.
- **Hash flooding.** A decoded map used the default comparer, and .NET hashes
  a `long` as its halves XORed, so 40,000 keys with equal halves (all hashing
  to 0) took seconds to insert, quadratic in the input. Decoded maps, and the
  typed dictionaries filled for a registered class, now hash integer, float,
  complex, time, UUID and `GobInterface` keys with `System.HashCode`'s
  per-process seed, keeping each type's own equality, so lookups behave as
  before.
- **An `Encode` call that throws now writes nothing and changes nothing.** A
  value that failed inside an interface left the types whose definitions sat
  in the discarded interface buffer marked as sent, so every later value of
  those types was undecodable, in Go and in gobdotnet; a value that failed
  after its field types were defined had written those definitions. Each call
  now stages what it writes and sends it to the stream only when it succeeds,
  and a failed call undoes every type it registered and gives back the type
  IDs it took.
- A `[GobStruct]` type that is not `partial` derived a new schema for every
  value, so a type with an empty Go name (`[GobStruct("")]`) sent a new type
  definition, under a new type ID, with each one. `GobSchema.For` now derives
  one schema per type and returns it every time.

### Documentation

- Absent marshaler fields: Go omits a zero `time.Time` (any zero marshaler
  value) and a nil pointer alike, so either decodes to null, with or without a
  codec, and null re-encodes as absent; the type-mapping tables, the zero-value
  section and the codecs page now say so, and that an explicitly set zero time
  is sent.

### Project

- A GitHub Actions workflow runs gofmt, go vet, a fixture freshness check and
  `dotnet test GobDotNet.slnx` on pushes and pull requests to `main`.
- New Go fixtures, each written in a fresh process so its type IDs do not
  depend on earlier ones.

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
