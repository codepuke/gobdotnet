---
title: Overview
---

# gobdotnet

A pure C# encoder and decoder for Go's [`encoding/gob`](https://pkg.go.dev/encoding/gob)
binary serialization format.

gobdotnet is a port of `encoding/gob` that interoperates with Go both ways: a stream
Go's encoder writes decodes in C#, and a stream gobdotnet writes decodes in Go, within
the limits stated in [Decoding](04-decoding.md#limits) and
[Wire format notes](07-wire-format.md#limitations). Its tests check both directions
against Go itself. Wire fidelity is the top priority: where Go's implementation has a
quirk, gobdotnet reproduces it rather than "fixing" it.

To look inside a gob stream without writing any code or knowing its types, use
[gobspect](https://github.com/codepuke/gobspect/blob/main/docs/00-overview.md), a Go
library that decodes any stream into a structured tree, and its command line tool,
[gq](https://github.com/codepuke/gobspect/blob/main/cmd/gq/docs/00-overview.md), which
queries streams the way jq queries JSON. gobspect's
[wire format reference](https://github.com/codepuke/gobspect/blob/main/docs/03-wire-format.md)
describes the bytes this library reads and writes.

gobdotnet has two sister ports:

- [pygob](https://github.com/codepuke/pygob) for Python.
- [gobts](https://github.com/codepuke/gobts) for TypeScript and JavaScript.

**Targets:** .NET 10, no external runtime dependencies. Trim- and NativeAOT-safe for
`GobObject` values, explicit schemas and `partial` `[GobStruct]` types, which the
source generator reads and creates with no reflection (see
[Source generator](06-source-generator.md#what-still-uses-reflection)).

## At a glance

Encoding a struct:

:::examples encode-struct

Decoding one back:

:::examples decode-struct

## Core concepts

**`GobObject`** is what you get when decoding a Go struct with no registered C# type.
It behaves like a read-only dictionary with string keys, and carries the Go type name
(`GobType`) and the schema needed to re-encode it.

**`GobSchema`** describes a struct type: its Go name and an ordered list of
`(string Name, GobFieldType Type)` field descriptors. Derive one automatically from a
`[GobStruct]` class, or build it by hand; see [Schemas](02-schemas.md).

**`GobFieldType`** is the type descriptor for a single field: `GobFieldType.Int`,
`GobFieldType.String`, `GobFieldType.SliceOf(...)`, and so on. These correspond
directly to Go's wire type ids.

**`GobEncoded`** wraps the raw bytes of a Go type implementing `GobEncoder`,
`BinaryMarshaler`, or `TextMarshaler` when no C# codec is registered for it, or when
the codec cannot represent the value. Inspect `.TypeName`, `.Kind` and `.Data`, or
register a codec to get a typed value instead; see [Codecs](05-codecs.md). Either way it
re-encodes to what Go sent.

## Type mapping

| Go type | C# type | Notes |
|---|---|---|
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
| `[]T` | `List<T>`, `IList<T>` or `T[]` | Decodes as `List<object?>`. As a declared property or `Encode<T>` type: `List<T>`, `IList<T>`, `T[]` (and `byte[]` or `List<byte>` for `[]byte`); as a value in a `SliceOf` slot, any `IEnumerable` but a string |
| `[N]T` | `object?[]` of length N; encode via `GobFieldType.ArrayOf` | Exactly N elements. An absent field (Go omits only a nil `*[N]T`) decodes to null, like an absent struct field. A decoded struct re-encodes its arrays as arrays; a top-level one needs `Encode(arr, GobFieldType.ArrayOf(...))`. A C# array property derives as a slice |
| `map[K]V` | `Dictionary<K, V>` | Decodes as `Dictionary<object, object?>`. A nil Go map (or nil `*map`) and an empty one both decode to an empty map, and re-encode as an empty map, so Go reads a non-nil map back. Set the field to null to send Go a nil map |
| `struct` | `[GobStruct]` POCO or `GobObject` | Decodes to a `GobObject`. `Decode<T>()` makes a top-level struct a `T` with no registration; `Register<T>` maps a Go struct name to a type everywhere (`Decode()`, inside slices, maps and interfaces) |
| `interface{}` | `object?` | Concrete value embedded; structs become `GobObject`. With `WrapInterfaces`, every value is a `GobInterface` keeping its Go name |
| `time.Time` | `DateTimeOffset` | Requires `DefaultCodecs.All`. An absent field (Go's zero value or a nil pointer, which Go omits alike) decodes to null; null re-encodes as absent. An explicitly set zero time is sent, where Go would omit it: Go reads the zero time (into a `*time.Time` field, a pointer to it rather than nil) |
| `uuid.UUID` | `Guid` | Requires `DefaultCodecs.All` |
| `time.Duration` | `TimeSpan` via `GobFieldType.Duration` | 100 ns tick precision: nanoseconds decode truncated toward zero. A `TimeSpan` past Go's range (about ±292 years, so `TimeSpan.MaxValue` included) throws `GobEncodeException` |
| `GobEncoder` / `BinaryMarshaler` / `TextMarshaler` | `GobEncoded` or a custom type | Register a codec for typed decoding. An absent field (a zero value or a nil pointer, which Go omits alike) decodes to null; null re-encodes as absent |

## Where to go next

- [Installation](01-installation.md): add the library to your solution.
- [Schemas](02-schemas.md): describe your Go types to gobdotnet.
- [Encoding](03-encoding.md) and [Decoding](04-decoding.md): the two halves of the API.
- [Codecs](05-codecs.md): `time.Time`, `uuid.UUID`, and your own marshaler types.
- [Source generator](06-source-generator.md): compile-time schemas and validation.
- [Wire format notes](07-wire-format.md): compatibility details and limitations.
