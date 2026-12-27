---
title: Source Generator
---

# Source generator

`GobDotNet.SourceGenerators` is an incremental Roslyn generator that runs at compile
time on every `partial` type decorated with `[GobStruct]`. It builds the type's
schema from its declaration, and code that reads and creates the type, and checks
both as you build. A generated type needs no reflection, so it works in a trimmed or
NativeAOT app; reflection is the fallback for types that are not `partial`.

:::examples source-generator

## What it generates

For each eligible type:

- a `GobSchema`, derived from **property declaration order**, built on first use and
  cached, and exposed through `IGobStructGenerated.Schema`. Declaration order is the
  reliable ordering: reflection has to infer order from `MetadataToken`, which
  happens to match source order on current .NET runtimes but is not ECMA-guaranteed;
- a reader, which the encoder calls for each property's value;
- a factory, which the decoder calls to create the type from decoded fields (see
  [Decoding into a generated type](#decoding-into-a-generated-type));
- a `[ModuleInitializer]` that registers all three with the library when the
  assembly loads. A nested type registers through its containing types, so a type
  nested privately works too.

`GobSchema.For<T>()` and `GobSchema.For(Type)` return the generated schema when there
is one, and the encoder and decoder use the generated reader and factory, so a
`partial` type is never read by reflection. A generic `partial` type gets its schema
only: one module initializer cannot register every instantiation, so its properties
are read and set by reflection, as a type that is not `partial` is.

A type may refer to itself, directly (`Node? Next`) or through other types, as Go's
`type Node struct { Val int; Next *Node }` does. The generated schema is created and
made visible to its own type before its fields are filled in, so the property that
closes the cycle refers to the schema being built. The building happens under one
lock shared by every generated type, so other threads never see a schema half
filled, and mutually recursive types cannot deadlock each other.

A `[GobStruct]` type is not registered as an interface concrete type: in an
interface slot it goes out under its schema's name unless the encoder has a
`Register("main.Point", schema)` for a schema with its definition. See
[Encoding](03-encoding.md#interface-fields).

## Decoding into a generated type

`Decode<T>()` and `Register<T>` take any `[GobStruct]` type: a class, struct, record or
record struct. `Decode<T>()` needs no registration for a top-level struct, and uses the
generated factory, so it works under NativeAOT.
The factory creates it the first way that applies, as the reflection path does:

1. With a public parameterless constructor (a struct that declares no constructor
   has one), then setting each property whose field was decoded: settable ones after
   construction, `init`-only and `required` ones in an object initializer.
2. Otherwise with its one public constructor whose parameters each match a property
   by name (case ignored) and type, as a positional record's do:
   `record Point(long X, long Y)`. Properties the constructor does not take are then
   set as in 1.

A field the Go struct lacks, or a nil value, leaves its property as the constructor
set it (an `init`-only property keeps its initializer's value), and a constructor
parameter takes its default value. A get-only computed property is encoded and
never set. A type neither way applies to, such as a class whose only constructor
takes a parameter no property matches, gets warning `GOB005`: it can be encoded, but
decoding into it throws `GobDecodeException`.

## What still uses reflection

Only `[GobStruct]` types the generator does not extend: those that are not
`partial`, and generic ones. Their properties are read and set by reflection, which
trimming can break and NativeAOT cannot do. So the reflection path sits behind a
feature switch, `GobDotNet.Reflection.IsEnabled`:

- **NativeAOT** turns it off. Encoding such a type throws `GobEncodeException`, and
  decoding into one `GobDecodeException`, naming the type: declare it `partial` so
  the source generator emits its accessors. Nothing is lost silently.
- **A trimmed app** turns it off with one line in its project file, and the trimmer
  then removes the reflection path, with the same exceptions:

  ```xml
  <ItemGroup>
    <RuntimeHostConfigurationOption Include="GobDotNet.Reflection.IsEnabled" Value="false" Trim="true" />
  </ItemGroup>
  ```

  Without the line, publishing warns (IL2026) where the library reaches the
  reflection path.
- **Any other app** has it on, and a type that is not `partial` keeps working.

What works trimmed and under NativeAOT: non-generic `partial` `[GobStruct]` types,
`GobObject` values, dictionaries with an explicit `GobSchema`, `GobInterface` values,
and everything else that does not name a `[GobStruct]` type. The repository's
`GobDotNet.AotSmoke` app round-trips these in a NativeAOT build and a trimmed one.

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
[Schemas](02-schemas.md)), `DateTimeOffset` and `Guid` included, and the same
properties are fields, in the same order: inherited ones too, base-most class first
(see [Schemas](02-schemas.md#the-gobstruct-attribute)), whether the base class is in
the same assembly or another.

## Enabling it

Reference the generator project as an analyzer; see [Installation](01-installation.md):

```xml
<ProjectReference Include="../external/gobdotnet/GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

The generator is built against Roslyn 5.0, the compiler of the first .NET 10 SDK
band, so any .NET 10 SDK (10.0.100 or later) runs it. A compiler older than the
Roslyn a generator was built against reports CS9057 and does not run the generator.

## Compile-time diagnostics

| Code | Severity | Condition |
|---|---|---|
| `GOB001` | Warning | `[GobStruct]` type is not `partial`, so the generator cannot extend it, and it falls back to reflection, which trimmed and NativeAOT apps turn off |
| `GOB002` | Error | Mixed `[GobField(Order = N)]` usage: some properties set `Order`, others do not |
| `GOB003` | Error | Unsupported property type (for example `BigInteger`) |
| `GOB004` | Error | `[GobStruct]` on an abstract class or an interface |
| `GOB005` | Warning | `[GobStruct]` type can be encoded, not decoded into: no public parameterless constructor, and no single public constructor whose parameters all match its properties |
| `GOB006` | Error | Two properties with one wire name: a `new` property hides an inherited one of the same name (or `[GobField(Name)]` repeats one); a Go struct has one field of each name |

`GOB001` is a warning, not an error: a type that is not `partial` falls back to
reflection and keeps working, except in a trimmed or NativeAOT app (see
[What still uses reflection](#what-still-uses-reflection)). Suppress it with
`#pragma warning disable GOB001` where that is what you want. `GOB005` is a warning
because encoding such a type still works. The generator and reflection paths are
held to behavioural equivalence by the test suite: the same bytes, the same
conversions and the same error messages.

`GOB003` is deliberately fatal. `BigInteger` has no gob wire representation, and the
library fails loud rather than truncating your data.
