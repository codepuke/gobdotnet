---
title: Schemas
---

# Schemas

Gob is a self-describing format, so decoding a stream needs no advance knowledge of
its types. Encoding does: gobdotnet has to know the Go type name and the field order
to put on the wire. That description is a `GobSchema`, and there are two ways to get
one.

## The `[GobStruct]` attribute

The primary way. Add `partial` to enable the source generator, which computes the
schema at compile time from property declaration order.

:::examples source-generator

Per-property overrides live on `[GobField]`:

```csharp
[GobStruct("Person")]
public partial class Person
{
    [GobField(Order = 1)]             // explicit wire order when C# order differs from Go
    public string Name { get; set; } = "";

    [GobField(Order = 2)]
    public long Age { get; set; }

    [GobField(Order = 3, Name = "home_city")]  // override the field name on the wire
    public string HomeCity { get; set; } = "";

    [GobField(Ignore = true)]         // skip this property entirely
    public string CacheKey { get; set; } = "";
}
```

Field ordering on the wire **must** match the Go struct's source declaration order.
Use `[GobField(Order = N)]` when your C# property order differs from Go's. If any
property sets `Order`, all of them must, or the generator reports `GOB002`.

The wire fields are the type's public instance properties, less those marked
`[GobField(Ignore = true)]`. An indexer (`this[int i]`) is never a field: Go has
nothing like it, and nor is a property whose getter the type cannot call (a base
class's private one); a property whose setter it cannot call is encoded but never
set. Inherited properties are fields, the source generator's and the reflection
path's alike, in one order: the base-most class's first, then each derived class's,
each class's in declaration order. An override takes its base property's place, and
is read through the most derived accessor, with the `[GobField]` of the property it
overrides unless it has its own. `[GobField(Order = N)]`, all or none, spans the
whole hierarchy. A `new` property that hides an inherited one of the same wire name
is an error (`GOB006`, or `GobEncodeException` on the reflection path): a Go struct
has one field of each name. Go matches fields by name, so the order does not affect
what Go reads.

## An explicit `GobSchema`

For plain dictionaries, `GobObject` re-encoding, or any case where a POCO is not
practical, describe the struct directly:

:::examples define-schema

You can also derive a schema from a `[GobStruct]` type at run time:

```csharp
GobSchema schema = GobSchema.For<Point>();          // generator path, reflection fallback
GobSchema schema = GobSchema.For(typeof(Point));
```

## Recursive types

A `[GobStruct]` class may hold a property of its own type, or lead back to itself
through other classes. Go's `type Node struct { Val int; Next *Node }` becomes:

```csharp
byte[] list = Gob.Encode(new Node { Val = 1, Next = new Node { Val = 2 } });

[GobStruct("Node")]
public partial class Node
{
    public long Val { get; set; }
    public Node? Next { get; set; }   // null is Go's nil pointer, and is omitted
}
```

The schema refers to itself: the `Next` field's type is a struct whose schema is
`Node`'s own. Both the source generator and the reflection fallback build it that
way, and Go decodes the result into its own `Node`.

A slice, map or array type can contain itself with no struct in the loop: Go's
`type S []S`, `type M map[string]M` or `type A [2][]A`. Describe one with the
overload of `SliceOf`, `MapOf` or `ArrayOf` that takes the element (or map value)
type as a function. The function is called once, the first time the type is needed,
so it may name the descriptor it belongs to:

```csharp
using GobDotNet;

byte[] tree = Gob.Encode(new List<object?> { new List<object?>(), new List<object?>() }, Types.S);
byte[] nested = Gob.Encode(new Dictionary<string, object?> { ["a"] = new Dictionary<string, object?>() }, Types.M);
Console.WriteLine($"{tree.Length} {nested.Length}");

static class Types
{
    public static readonly GobFieldType S = GobFieldType.SliceOf(() => S);                        // type S []S
    public static readonly GobFieldType M = GobFieldType.MapOf(GobFieldType.String, () => M);     // type M map[string]M
    public static readonly GobFieldType A = GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2); // type A [2][]A
}
```

Inside its own initializer the compiler takes the field to be possibly null. The
function may return null, so `() => S` needs no `!`; passing the field to another
method, as `SliceOf(A!)` does, needs one. A function that returns null throws
`InvalidOperationException` when the type is first needed.

A map's key type is given at once: a Go map key cannot be a slice or a map. The
decoder builds the same kind of descriptor for such a type, so a decoded value whose
schema has one re-encodes as it came.

Build a self-referential collection type once, in a static field as above, and use
that one descriptor everywhere: the encoder recognises a collection type by its
element types' IDs, and two separately built descriptors of one type that contains
itself would go out as two types.

## Which schemas are one Go type

gob sends a struct type's bare name, so Go's `a.Point` and `b.Point` both arrive
as `Point`, and a stream can hold several struct types with an empty name. The
encoder therefore identifies a struct type by the definition its schema produces:
two schemas share one type ID exactly when they have the same name (empty
included), the same field names in the same order, and field types that are the
same on the wire, compared the same way. A schema built anew for each call, or a
decoded schema beside one written by hand, is the same type; two schemas named
`Pair` with their fields in another order are two types, and each value keeps its
own fields. Go matches struct fields by name, so one type ID for two Go types with
one definition is fine, while one Go type reached through two type IDs in one field
is something Go refuses.

## `GobFieldType` descriptors

```csharp
// Primitives
GobFieldType.Bool
GobFieldType.Int        // signed: long, int, short, sbyte
GobFieldType.UInt       // unsigned: ulong, uint, ushort, byte
GobFieldType.Float      // double, float
GobFieldType.Bytes      // byte[], List<byte>
GobFieldType.String
GobFieldType.Complex    // System.Numerics.Complex
GobFieldType.Interface  // object?

// Well-known semantic types
GobFieldType.Duration   // TimeSpan ↔ int64 nanoseconds

// Composites
GobFieldType.SliceOf(GobFieldType.Int)
GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int)
GobFieldType.ArrayOf(GobFieldType.Int, length: 3)   // Go fixed-length array
GobFieldType.StructOf(nestedSchema)
GobFieldType.SliceOf(() => S)                      // element type given later: type S []S
GobFieldType.MapOf(GobFieldType.String, () => M)   // value type given later: type M map[string]M
GobFieldType.ArrayOf(() => GobFieldType.SliceOf(A!), 2)   // type A [2][]A

// Marshaler types
GobFieldType.Marshaler("Time", "gob")     // Go time.Time (implements GobEncoder)
GobFieldType.Marshaler("UUID", "binary")  // uuid.UUID (implements BinaryMarshaler)
```

A Go array's length is part of its type, so a value for `ArrayOf(elem, length)` must
have exactly `length` elements wherever it goes: a field, an element, a map key or
value, an interface value or the top-level value. Any other count, empty included,
throws `GobEncodeException`, since Go would reject the stream. A null array field is
omitted, as Go omits a nil `*[N]T`.

`GobSchema`, `GobFieldType`, `GobObject`, and `GobEncoded` are all immutable and safe
to share across threads without synchronization.

## Semantic types

Go programs often use named primitives, such as `type Status string` and `type Count int64`.
A semantic type converts your C# type to the underlying wire primitive on the way out:

:::examples semantic-type

Available factories: `GobFieldType.SemanticInt<T>`, `SemanticUInt<T>`,
`SemanticString<T>`, and `SemanticFloat<T>`.

> Semantic conversion is **encoder-side only**. The decoder returns the underlying
> wire primitive (`long`, `ulong`, `double`, or `string`); converting back to your
> semantic type is the caller's responsibility.

`GobFieldType.Duration` is a built-in semantic type over `int64` nanoseconds:

```csharp
var schema = new GobSchema("Event",
    ("Name", GobFieldType.String),
    ("Duration", GobFieldType.Duration));   // TimeSpan ↔ int64 nanoseconds

var encoded = Gob.Encode(
    new Dictionary<string, object?> { ["Name"] = "ping", ["Duration"] = TimeSpan.FromSeconds(5) },
    schema);

// Decoding without a Duration schema yields the raw wire value:
var decoded = Gob.Decode<GobObject>(encoded);
// decoded["Duration"] == 5_000_000_000L
```

A `TimeSpan` goes out as its exact count of nanoseconds, and one past Go's range,
about ±292 years (`TimeSpan.MaxValue` included), throws `GobEncodeException`.
Nanoseconds decode into a `TimeSpan` truncated toward zero to its 100 ns ticks, as
Go's `Duration.Truncate` does.
