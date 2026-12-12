---
title: Source Generator
---

# Source generator

`GobDotNet.SourceGenerators` is an incremental Roslyn generator that runs at compile
time on every `partial` class decorated with `[GobStruct]`. It is the primary path for
schema derivation; reflection is the documented fallback.

:::examples source-generator

## What it generates

For each eligible class:

- A `GobSchema`, derived from **property declaration order**, built on first use and
  cached. This is the reliable ordering — reflection has to infer order from
  `MetadataToken`, which happens to match source order on current .NET runtimes but
  is not ECMA-guaranteed.
- An `IGobStructGenerated` implementation with `CreateFromFields` and `WriteFields`:
  plain code, no runtime reflection, fully NativeAOT-compatible.

`GobSchema.For<T>()` checks for `IGobStructGenerated` first and uses the generated
schema, falling back to reflection only for non-`partial` classes.

A class may refer to itself, directly (`Node? Next`) or through other classes, as
Go's `type Node struct { Val int; Next *Node }` does. The generated schema is
created and made visible to its own class before its fields are filled in, so the
property that closes the cycle refers to the schema being built. The building
happens under one lock shared by every generated class, so other threads never see a
schema half filled, and mutually recursive classes cannot deadlock each other.

A `[GobStruct]` class is not registered as an interface concrete type: in an
interface slot it goes out under its schema's name unless the encoder has a
`Register("main.Point", schema)` for it. See
[Encoding](03-encoding.md#interface-fields).

## Enabling it

Reference the generator project as an analyzer — see [Installation](installation):

```xml
<ProjectReference Include="../gobdotnet/GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj"
                  OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

If the class is nested inside another type, every containing type must also be
declared `partial`.

## Compile-time diagnostics

| Code | Condition |
|---|---|
| `GOB001` | `[GobStruct]` class is not `partial` — the generator cannot extend it |
| `GOB002` | Mixed `[GobField(Order = N)]` usage — some properties set `Order`, others do not |
| `GOB003` | Unsupported property type (for example `BigInteger`) |
| `GOB004` | `[GobStruct]` on an abstract class or an interface |

`GOB001` is informational, not an error: a non-`partial` class silently falls back to
reflection and keeps working. The generator and reflection paths are held to
behavioural equivalence by the test suite.

`GOB003` is deliberately fatal. `BigInteger` has no gob wire representation, and the
library fails loud rather than truncating your data.
