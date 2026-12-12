---
title: Source Generator
---

# Source generator

`GobDotNet.SourceGenerators` is an incremental Roslyn generator that runs at compile
time on every `partial` type decorated with `[GobStruct]`. It builds the type's
schema from its declaration and checks it as you build; reflection is the fallback
for types that are not `partial`.

:::examples source-generator

## What it generates

For each eligible type, one member: a `GobSchema`, derived from **property
declaration order**, built on first use and cached, and exposed through
`IGobStructGenerated.Schema`. Declaration order is the reliable ordering: reflection
has to infer order from `MetadataToken`, which happens to match source order on
current .NET runtimes but is not ECMA-guaranteed.

`GobSchema.For<T>()` and `GobSchema.For(Type)` return the generated schema when there
is one, and the encoder uses them, so a `partial` type's schema always comes from the
generator. Reflection derives the schema only for a type that is not `partial`.

A type may refer to itself, directly (`Node? Next`) or through other types, as Go's
`type Node struct { Val int; Next *Node }` does. The generated schema is created and
made visible to its own type before its fields are filled in, so the property that
closes the cycle refers to the schema being built. The building happens under one
lock shared by every generated type, so other threads never see a schema half
filled, and mutually recursive types cannot deadlock each other.

A `[GobStruct]` type is not registered as an interface concrete type: in an
interface slot it goes out under its schema's name unless the encoder has a
`Register("main.Point", schema)` for it. See
[Encoding](03-encoding.md#interface-fields).

## What still uses reflection

The generator supplies schemas only. Reading a `[GobStruct]` value's properties to
encode it, and creating and filling a class registered with `Register<T>` to decode
into it, both go through reflection, `partial` or not. So those paths are not safe
to trim or to publish with NativeAOT. Decoding to `GobObject`, and encoding a
`GobObject` or a dictionary with an explicit `GobSchema`, do not read properties by
reflection; use them in a trimmed or NativeAOT app.

## Which types it extends

Any concrete `class`, `struct`, `record` or `record struct`, generic or not. The
generated part repeats the declaration's own keyword and type parameters. A type
nested inside other types is fine too, whatever kind they are, as long as every
containing type is also declared `partial`:

```csharp
public partial record struct Reading
{
    [GobStruct("Sample")]
    public partial struct Sample
    {
        public double Value { get; set; }
        public DateTimeOffset At { get; set; }
    }
}
```

Property types map as they do on the reflection path (see
[Schemas](02-schemas.md)), `DateTimeOffset` and `Guid` included.

## Enabling it

Reference the generator project as an analyzer; see [Installation](01-installation.md):

```xml
<ProjectReference Include="../external/gobdotnet/GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

## Compile-time diagnostics

| Code | Severity | Condition |
|---|---|---|
| `GOB001` | Warning | `[GobStruct]` type is not `partial`, so the generator cannot extend it |
| `GOB002` | Error | Mixed `[GobField(Order = N)]` usage: some properties set `Order`, others do not |
| `GOB003` | Error | Unsupported property type (for example `BigInteger`) |
| `GOB004` | Error | `[GobStruct]` on an abstract class or an interface |

`GOB001` is a warning, not an error: a type that is not `partial` falls back to
reflection and keeps working. Suppress it with `#pragma warning disable GOB001` where
that is what you want. The generator and reflection paths are held to behavioural
equivalence by the test suite.

`GOB003` is deliberately fatal. `BigInteger` has no gob wire representation, and the
library fails loud rather than truncating your data.
