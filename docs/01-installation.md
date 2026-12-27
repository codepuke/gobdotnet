---
title: Installation
---

# Installation

gobdotnet is not published to NuGet, and no package is planned for now. Add it to
your solution as source, checked out at a release tag, and reference its projects.
As a git submodule:

```sh
git submodule add https://github.com/codepuke/gobdotnet.git external/gobdotnet
git -C external/gobdotnet checkout v0.2.2
git add .gitmodules external/gobdotnet   # record the tag's commit, not main's
```

or as a plain clone:

```sh
git clone --branch v0.2.2 --depth 1 https://github.com/codepuke/gobdotnet.git external/gobdotnet
```

Keep the checkout outside your project's folder, since the SDK compiles every `.cs`
file under a project: here the repository holds `MyApp/MyApp.csproj` and
`external/gobdotnet` side by side. Then reference the library, and the source
generator as an analyzer, from `MyApp.csproj`:

```xml
<ItemGroup>
  <ProjectReference Include="../external/gobdotnet/GobDotNet/GobDotNet.csproj" />
  <!-- Optional: source generator for compile-time schemas and validation -->
  <ProjectReference Include="../external/gobdotnet/GobDotNet.SourceGenerators/GobDotNet.SourceGenerators.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

The paths are relative to the `.csproj`; adjust them if the checkout lives elsewhere.
To upgrade, check out a newer tag and rebuild. Release notes are in `CHANGELOG.md`.

The second reference is optional but recommended. Without it, `[GobStruct]` types
still work, read and created by reflection, except in a trimmed or NativeAOT app;
with it, `partial` types get schemas built at compile time from declaration order
and code that reads and creates them with no reflection, and mistakes such as a
mixed `[GobField(Order)]` are build errors. See [Source generator](06-source-generator.md).

The library itself takes **no external runtime dependencies**: the BCL only.

## Requirements

- .NET 10 or later. Any .NET 10 SDK runs the source generator, from 10.0.100 on:
  it is built against Roslyn 5.0, the compiler of the first .NET 10 SDK band. (A
  compiler older than the Roslyn a generator was built against reports CS9057 and
  does not run it.)
- Go on `PATH` only if you want to run the cross-validation test suite; it is not
  needed to use the library.

## First encode and decode

```csharp
using GobDotNet;

// Decode a Go-produced gob stream.
byte[] gobBytes = File.ReadAllBytes("data.gob");
var point = Gob.Decode<GobObject>(gobBytes);
Console.WriteLine($"X={point["X"]}, Y={point["Y"]}");

// Encode a struct to send to a Go service.
byte[] encoded = Gob.Encode(new Point { X = 1, Y = 2 });

// Round-trip a payload containing time.Time and uuid.UUID.
var evt = Gob.Decode<GobObject>(File.ReadAllBytes("event.gob"), DefaultCodecs.All);
// evt["CreatedAt"] is a DateTimeOffset; evt["Id"] is a Guid

[GobStruct("Point")]          // the Go type name on the wire
public partial class Point
{
    public long X { get; set; }
    public long Y { get; set; }
}
```

`Point` is a `[GobStruct]` class; [Schemas](02-schemas.md) covers declaring one.

## Convenience API

`Gob.Encode` and `Gob.Decode` create a fresh encoder or decoder per call, so they are
inherently thread-safe. Reach for [`GobEncoder`](03-encoding.md) / [`GobDecoder`](04-decoding.md)
directly when you need to write or read more than one value over a single stream.

```csharp
byte[] Gob.Encode<T>(T value, IReadOnlyDictionary<string, IGobCodec>? codecs = null);
byte[] Gob.Encode(IDictionary<string, object?> value, GobSchema schema,
                  IReadOnlyDictionary<string, IGobCodec>? codecs = null);
byte[] Gob.Encode(object? value, GobFieldType type,
                  IReadOnlyDictionary<string, IGobCodec>? codecs = null);
object? Gob.Decode(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs = null,
                   GobStringErrors stringErrors = GobStringErrors.Strict,
                   long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
                   bool wrapInterfaces = false);
T Gob.Decode<T>(byte[] data, IReadOnlyDictionary<string, IGobCodec>? codecs = null,
                GobStringErrors stringErrors = GobStringErrors.Strict,
                long zeroValueBudget = GobDecoder.DefaultZeroValueBudget,
                bool wrapInterfaces = false);
```

The last three parameters of `Gob.Decode` are `GobDecoder`'s `StringErrors`,
`ZeroValueBudget` and `WrapInterfaces` (see [Decoding](04-decoding.md)).
