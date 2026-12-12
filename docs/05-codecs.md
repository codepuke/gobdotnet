---
title: Codecs
---

# Codecs

Go types that implement `GobEncoder`, `encoding.BinaryMarshaler`, or
`encoding.TextMarshaler` do not go on the wire as structs — they go as an opaque byte
blob tagged with the type's **unqualified** name (`"Time"`, `"UUID"`). A codec is what
turns that blob into a C# value.

Without one, the value decodes to a `GobEncoded`:

```csharp
var raw = Gob.Decode<GobObject>(bytes);
var enc = (GobEncoded)raw["CreatedAt"]!;   // enc.TypeName == "Time", enc.Kind == "gob", enc.Data is byte[15]
```

`Kind` says which marshaler interface wrote the bytes: `"gob"` (`GobEncoder`),
`"binary"` (`BinaryMarshaler`) or `"text"` (`TextMarshaler`). Go's decoder accepts the
bytes only into a type that implements the matching unmarshaler, so the encoder keeps
it: a `GobEncoded` is written back verbatim, with its kind, and never goes through a
codec. A decoded struct's schema describes its marshaler fields by name and kind
(`GobFieldType.Marshaler("Time", "gob")`), so a decoded `GobObject` re-encodes to what
Go sent, with or without codecs.

## Built-in codecs

`DefaultCodecs.All` supplies codecs for the two types you almost always want.

:::examples time-values

:::examples uuid-values

**`TimeCodec`** (`DefaultCodecs.All["Time"]`) maps Go's `time.Time` to
`DateTimeOffset`, in both directions:

- UTC times decode with a `TimeSpan.Zero` offset.
- It accepts exactly the bytes Go's `time.Time.UnmarshalBinary` accepts: version 1 at
  15 bytes, or version 2, which Go writes for an offset that is not a whole number of
  minutes, at 16. Any other version or length is a `GobDecodeException`.
- A well-formed time that a `DateTimeOffset` cannot hold decodes as the `GobEncoded`
  Go sent, which re-encodes unchanged. That covers a year outside 1 to 9999, an offset
  beyond ±14 hours, and an offset that is not a whole number of minutes, such as the
  local mean time Go uses for dates before time zones existed (Amsterdam was
  +00:19:32). `TimeCodec.Instance.Decode` throws for such a time, and
  `TimeCodec.Instance.TryDecode` returns `false`.
- `DateTimeOffset` has 100 ns tick precision, so sub-tick nanoseconds from Go are
  truncated on decode.
- Go's IANA zone name (`"America/New_York"`) cannot be represented in a
  `DateTimeOffset` — only the numeric offset survives a round-trip.
- An offset of exactly -1 minute cannot be encoded: it is Go's marker for UTC, and
  Go's own `MarshalBinary` refuses it.

**`GuidCodec`** (`DefaultCodecs.All["UUID"]`) maps a 16-byte RFC 4122 big-endian UUID
to `Guid`. It is compatible with `github.com/google/uuid`, `github.com/gofrs/uuid`,
and `github.com/satori/go.uuid` without per-package configuration: all three produce
the same wire bytes, and gob transmits only the unqualified name `"UUID"`.

## Writing your own codec

Implement `IGobCodec<T>` and register it under the Go type's unqualified wire name:

:::examples custom-marshaler

`MarshalerType` returns `"gob"`, `"binary"`, or `"text"` — matching which Go marshaler
interface the type implements. A codec is used only for values of that kind: a value
of the same name but another kind decodes as `GobEncoded`.

A codec works the same whether you register it with `RegisterCodec`, as the example
does, or pass it in the `codecs` dictionary of a `GobEncoder` or `GobDecoder`
constructor, `Gob.Encode` or `Gob.Decode`:

```csharp
var codecs = new Dictionary<string, IGobCodec> { ["Celsius"] = new CelsiusCodec() };
byte[] data = Gob.Encode(new Dictionary<string, object?> { ["Temp"] = 21.5 }, schema, codecs);
var reading = Gob.Decode<GobObject>(data, codecs);
```

`IGobCodec<T>` supplies the boxed members the encoder and decoder call:
`ValueType` (`typeof(T)`), `DecodeObject` and `EncodeObject`. A codec whose
`DecodeObject` returns `null` hands the value back as the `GobEncoded` Go sent, which
is how `TimeCodec` treats a time a `DateTimeOffset` cannot hold.

### Encoding needs the field described as a marshaler type

The encoder dispatches on the C# type, and a plain `double` encodes as an ordinary
gob float. To route a value through your codec, name the Go type in the schema with
`GobFieldType.Marshaler("Celsius", "binary")`, as the example above does. The second
argument matches the codec's `MarshalerType`.
