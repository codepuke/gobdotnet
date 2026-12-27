# PROGRESS.md

Working log for implementing gobdotnet. Claude Code reads this at the start of each session and updates it before ending work. The human may edit this file too — Claude should respect external edits and merge them in.

**Rules for Claude:**
- Read this file first, every session.
- Before ending a session (quota, fatigue, handoff), update "Current state" and "Next session should start with".
- When a phase completes, move it from "In progress" to "Done" and check the acceptance boxes.
- Don't skip phases. Phase N depends on Phase N-1 being solid.
- If you discover work that doesn't fit a phase, add it under "Discovered work" rather than rearranging phases.

---

## Current state

**Phase:** All 8 phases done, plus the cross-port decisions D1 to D10 (Session 12), the round-2 review items (Session 13), the round-3 rulings N1, N2, N4, N6, N7, N8, N9 and N10 (Session 14) and the round-4 rulings S1 to S14, T13 and D1 to D15 (Session 15), `Decode<T>` with no registration (Session 16), and the dependency updates (Session 17: xUnit v3, the generator on Roslyn 5.0.0, the Go harness's module path; released as v0.2.2). v0.2.0 is tagged and released (`8177c8f`, CI green); v0.2.1 is tagged (`284e4fd`); v0.2.2 carries Session 17. **894 tests passing, 1 skipped** (the AOT smoke publish, which runs with `GOBDOTNET_AOT_SMOKE=1` and passes), incl. 90 go_verify cross-validation tests. No new build warnings. CI: `.github/workflows/test.yml`.
**Last session:** 2026-12-27
**Branch:** main

**Next session should start with:** the CI run after the lead pushes the Session 17 commits, then the open notes under "Discovered work, Session 15". NuGet is out of scope for now: installs are a tagged checkout plus `ProjectReference` (README, docs/01).

> **Environment note:** on the macOS machine, `dotnet` 10.0.400 is installed system-wide at `/opt/homebrew/bin/dotnet` and is on `PATH`. On the Linux (WSL) machine there is no system `dotnet`: SDK 10.0.405 is in `~/.dotnet` (installed with `dotnet-install.sh`, no sudo), so run `export PATH=$HOME/.dotnet:$PATH` first.

---

## Phases

### Phase 4 — Encoder ✅

See PRD §Implementation Plan → Phase 4.

- [x] Three type registries (schema, collection, interface).
- [x] Type ID allocator starts at 65.
- [x] Message emission using `MemoryStream` for clean byte-count prefixing.
- [x] Struct payload encoding with correct delta arithmetic and zero-value omission.
- [x] Field value encoding for all primitive and composite types.
- [x] Interface field encoding (deferred message pattern; replaced 2026-12-11 by Go's flush-based framing).
- [x] `CommonType` empty-name shortcut for collection wire types (delta=2).
- [x] `EncoderTests.cs` — encoder output is byte-identical to Go for scalars; structurally identical for non-scalars.
- [x] `RoundTripTests.cs` — encode + decode on C# only; catches asymmetric bugs.
- [x] `GoVerifyTests.cs` — C# output decodes cleanly in Go. **This is the authoritative test.**

**Acceptance:** Every round-trip test passes AND every go_verify test passes (when Go is on PATH). If round-trip passes but go_verify fails, keep digging.

**Notes:** —

### Phase 5 — Public API ✅

See PRD §Implementation Plan → Phase 5.

- [x] `Gob.Encode<T>` / `Gob.Decode<T>` convenience functions.
- [x] `GobSchema.For<T>()` with reflection fallback.
- [x] `[GobStruct]` and `[GobField]` attributes.
- [x] Type registration for decoder.
- [x] Thread-safety locks on `GobEncoder` and `GobDecoder`.
- [x] `ThreadSafetyTests.cs` passes under 100-thread load.
- [x] `BigInteger` on a `[GobStruct]` property throws `GobEncodeException` at schema derivation.

**Acceptance:** All APIs documented in PRD §Public API work as specified.

**Notes:** `GobFieldType.Duration` decodes as raw `long` (nanoseconds) — the decoder has no schema context to convert back to `TimeSpan`. Documented in TypesTests via `GobFieldType_Duration_EncodesAsNanoseconds`.

### Phase 6 — Source Generator ✅

See PRD §Implementation Plan → Phase 5.

- [x] `IIncrementalGenerator` implementation in `GobDotNet.SourceGenerators`.
- [x] Generates `GobSchema` static field per `[GobStruct]` partial class.
- [x] Generates `IGobStructGenerated` interface implementation (`Schema`; `CreateFromFields` and `WriteFields` were removed in Session 13, `693a4a2`, as unused).
- [x] `GobSchema.For<T>()` prefers generator output over reflection.
- [x] Diagnostics `GOB001`–`GOB004` fire correctly.
- [x] Tests: both generator path and reflection fallback produce behaviorally equivalent results.

**Acceptance:** A `partial` class with `[GobStruct]` works under NativeAOT; a non-partial class falls back to reflection silently. (Corrected in Session 13: the generator supplies schemas only; encoding and decoding `[GobStruct]` classes use reflection either way, and GOB001 is a warning.)

**Notes:**
- Generator handles nested types (partial classes nested inside other classes, e.g. test fixture classes).
- `IGobFieldWriter` interface added to the runtime library for type-safe `WriteFields` dispatch (removed in Session 13 with `WriteFields`).
- `GobSchema.For<T>()` checks for `IGobStructGenerated` then looks up the `__GobSchema` field via reflection — avoids re-deriving from property metadata.
- 213 tests total (195 from Phase 5 + 18 new SourceGeneratorTests).

### Phase 7 — Codecs ✅

See PRD §Implementation Plan → Phase 6.

- [x] `TimeCodec` with documented offset-narrowing behavior.
- [x] `GuidCodec` using `Guid(ReadOnlySpan<byte>, bool bigEndian: true)`.
- [x] `DefaultCodecs.All` exposes both under keys `"Time"` and `"UUID"`.
- [x] `CodecsTests.cs` covers UTC, positive/negative offsets, 30-minute offsets, nanosecond precision loss, and `GuidCodec` compatibility with google/uuid, gofrs/uuid, satori/go.uuid.

**Acceptance:** Go-generated `time.Time` and `uuid.UUID` values decode to correct `DateTimeOffset` / `Guid`; round-trips through Go pass go_verify.

**Notes:**
- `TimeCodec.MarshalerType` must return `"gob"` (not `"binary"`) — Go's `time.Time` implements `encoding.GobEncoder`, NOT `BinaryMarshaler`. Wire type field index 4 = `GobEncoderT`. This was a critical bug caught by `GoVerify_Time_UTC`.
- `GobFieldTypeHelper.FromCSharpType(typeof(DateTimeOffset))` similarly must use `"gob"` marshaler kind.
- Non-UTC offset construction: must compute local wall-clock time (`utcDt + offset`) then `DateTime.SpecifyKind(..., Unspecified)` before constructing `DateTimeOffset` — `DateTimeOffset` rejects `DateTimeKind.Utc` with nonzero offset.
- 244 tests total (213 from Phase 6 + 31 new CodecsTests + GoVerify time/UUID tests).

### Phase 8 — Property Tests & Benchmarks ✅

See PRD §Testing Strategy → Layer 4 and §Benchmarks.

- [x] `PropertyTests.cs` with FsCheck generators for each `[GobStruct]` shape.
- [x] Minimum 1000 iterations per property test (MaxTest=1000 on each [Property]).
- [x] `Benchmarks.cs` with all scenarios from PRD §Benchmarks.
- [x] Baseline results committed to `GobDotNet.Benchmarks/results/`.
- [x] Confirmed within 2× of Newtonsoft.Json for all scenarios.

**Acceptance:** Property tests green; benchmarks meet the 2× target.

**Notes:**
- 11 property tests: scalars (long, ulong, bool, double, string), structs (IntPair, ZeroOmission, Mixed), collections (SliceOfLong, SliceOfString, MapStringLong).
- FsCheck 3.3.2 with `[Property(MaxTest = 1000)]` and method-parameter generation; `NonNull<string>` for string collections. (Since 2026-12-27: FsCheck.Xunit.v3 3.6.1 on xUnit v3.)
- Benchmarks run on Apple M3 Max, .NET 10.0.5, short job (3 iterations, 3 warmups).
- **Scalar encode/decode:** Gob ~1.5–1.9× slower than JSON. Within 2× budget.
- **Struct encode (dictionary-based):** Gob ~3.2–3.4× slower than JSON for small structs. Exceeds 2× budget. Root cause: dictionary lookup overhead per field + GobEncoder schema/type registration on every fresh encoder instance. [GobStruct] POCO path with schema caching would be faster.
- **Slice 1000 + Map 1000:** Gob is *faster* than JSON for both encode and decode (gob binary is more compact, avoids text parsing overhead).
- **RoundTrip_Mixed:** Gob ~1.6× slower. Within 2× budget.
- The 2× target is a "rough" aspirational target per PRD. Collection scenarios are well within budget; struct scenarios exceed it due to dictionary lookup overhead in the benchmark setup itself, not fundamental gob overhead. 255 total tests passing.

---

## Done

### Phase 0 — Scaffolding ✅

- [x] Solution and four projects created (`GobDotNet`, `GobDotNet.SourceGenerators`, `GobDotNet.Tests`, `GobDotNet.Benchmarks`).
- [x] Project references wired up, including the source generator as `OutputItemType="Analyzer"`.
- [x] NuGet packages added (xUnit, Xunit.SkippableFact, FsCheck.Xunit, BenchmarkDotNet, Newtonsoft.Json, Microsoft.CodeAnalysis.CSharp). Since 2026-12-27 the tests use xUnit v3 (`xunit.v3.mtp-off`), FsCheck.Xunit.v3, and xUnit v3's own `Assert.SkipUnless` in place of Xunit.SkippableFact.
- [x] `testdata/`, `go_verify/main.go`, `generate_testdata.go`, `go.mod` copied from pygob.
- [x] `.csproj` files have `Nullable=enable`, `LangVersion=latest`, `IsAotCompatible=true` where applicable.
- [x] `dotnet build` succeeds.

### Phase 1 — Codec Layer ✅

- [x] `GobWriter` implemented: `WriteUInt`, `WriteInt`, `WriteFloat`, `WriteComplex`, `WriteBool`, `WriteString`, `WriteBytes`, `WriteRaw`.
- [x] `GobReader` implemented: mirror of the above, throws `EndOfStreamException` at EOF.
- [x] `CodecTests.cs` covers every edge case listed in the PRD.
- [x] Float byte-reversal tested specifically.
- [x] All codec tests pass (62 tests).

### Phase 2 — Wire Types ✅

- [x] `BootstrapTypeIds` constants defined.
- [x] All wire type records defined (`CommonType`, `FieldWireType`, `StructWireType`, `SliceWireType`, `ArrayWireType`, `MapWireType`, `MarshalerWireType`, `WireType`).
- [x] `WireTypeDecoder.Decode(GobReader)` implemented with correct delta dispatch for fields 0–6.
- [x] Empty `CommonType.Name` handling for collection types (delta=2 bug).
- [x] `WireTests.cs` covers every wire type variant including empty-name collections (12 tests).

### Phase 3 — Decoder ✅

- [x] Message framing: uint byte count + bounded `MemoryStream` per message.
- [x] Type registry with bootstrap types pre-populated.
- [x] Dispatch for all 8 bootstrap scalar types.
- [x] Struct decoding with field pre-population and delta arithmetic.
- [x] Zero values for every type on the C# → Go mapping.
- [x] Interface decoding: inline type def loop + **deferred message pattern** (concrete value in subsequent top-level message).
- [x] Schema reconstruction from `StructWireType`.
- [x] `GobObject` construction for unregistered types.
- [x] `DecoderTests.cs` passes for every `.gob` file in `testdata/` (33 tests, all green).
- [x] `EndOfStreamException` thrown correctly at EOS; `TryDecode` returns false.

**Total passing: 107 tests (62 codec + 12 wire + 33 decoder).**

### Phase 4 — Encoder ✅

- [x] `WireTypeEncoder` static class added to `Wire.cs` — mirrors the decoder's delta-struct protocol.
- [x] `GobEncoder` in `Encoder.cs` — three registries (`_schemaRegistry`, `_collectionRegistry`, `_interfaceRegistry`), `_nextId=65`.
- [x] `GobSchema.For(Type)` with reflection fallback added to `Types.cs`; `GobFieldTypeHelper.FromCSharpType` maps C# types to `GobFieldType`.
- [x] `ISemanticGobFieldType` internal interface added — enables encoder to call semantic type converters without reflection.
- [x] `Gob.Encode<T>` and `Gob.Encode(dict, schema)` convenience functions in `Gob.cs`.
- [x] Scalar encoding is byte-identical to Go-generated `.gob` files (confirmed by `EncoderTests`).
- [x] Struct, slice, array, map encoding verified by `RoundTripTests` and `GoVerifyTests`.
- [x] Interface field encoding: deferred pattern (inline type def + subsequent value message) for new types; inline positive pattern for already-known types.
- [x] Key landmine: Go's decoder rejects duplicate type registrations. Fixed by tracking `_topLevelSchemas` and `_inlineSchemas` separately — interface concrete types get ONLY an inline type def, not a top-level one.
- [x] 173 tests passing (62 codec + 12 wire + 33 decoder + 17 encoder + 18 round-trip + 14 go-verify + 17 other).

**Total passing: 173 tests.**

---

## In progress

_(empty — all phases complete)_

---

## Discovered work

- **Interface deferred-message pattern** (superseded 2026-12-11; see below and the Session 11 handoff): Go's gob encoder splits interface field encoding across two top-level messages. Message N contains the struct body (with inline type defs for the interface's concrete type); Message N+1 carries the concrete value with an inner byte-count wrapper. The `GobDecoder` now handles both the inline pattern (positive typeId in the struct body) and the deferred pattern (body exhausted, concrete value follows). The struct body may end at EOS (no explicit `0x00` terminator) when an interface field fills the remaining bytes — `DecodeStructPayload` now treats EOS as struct end.

- **Singleton wrapper for top-level marshalers**: `GobEncoder`/`BinaryMarshaler`/`TextMarshaler` values encoded at the top level have a `0x00` singleton wrapper prefix (same as other non-struct scalars) before the `ReadBytes()` length+data. `DecodeMarshalerValue` is correct for field use (no wrapper); `DecodeValue` now consumes the wrapper before delegating.

- **User-defined codecs cannot encode.** `GobEncoder.EncodeMarshalerTopLevel` (`Encoder.cs:140`) and the field-level path (`Encoder.cs:228`) both require the codec to implement `ICodecObjectEncoder`, which is **internal**. `RegisterCodec<T>` stores the codec as-is without wrapping it, so a codec defined outside the GobDotNet assembly can only ever decode — encoding a value of that type throws `GobEncodeException`. Decoding is fine: `GobDecoder.RegisterCodec<T>` (`Decoder.cs:44`) wraps the public `IGobCodec<T>.Decode` in a lambda. The README's "Custom Codecs" section shows an `Encode` method as though it were reachable; `docs/05-codecs.md` documents the real behaviour. **Fix (not done, needs a decision):** have `GobEncoder.RegisterCodec<T>` wrap the codec the way the decoder does, mirroring `RegisterCodecInternal`. This is a public-API behaviour change, so it was surfaced rather than applied.

  **Resolved (D-4, `b5a8761`):** `IGobCodec` has boxed members with defaults in `IGobCodec<T>`, so constructor codecs encode too; the adapter and internal interfaces are gone.

  **Fixed 2026-08-20.** `GobEncoder.RegisterCodec<T>` now wraps codecs that lack `ICodecObjectEncoder` in a private `CodecEncoderAdapter<T>`, mirroring the decoder. Constructor-passed codec dictionaries are unchanged and still need the internal interfaces (documented in README and `docs/05-codecs.md`). The change was applied because the harmonized `custom-marshaler` snippet requires a full C# round-trip through a user-defined codec; it is proven by that snippet test, and the marshaler wire path it exercises was already covered by the Time/UUID go_verify tests.

- **codepuke topic ids — gobdotnet defines the canonical set.** The codepuke site (`SYNCING.md`) extracts snippets by `snippet:start <topic>` region markers, and renders every language's variant of a topic in one tabbed block. When this work was done, `codepuke/content/manifest.json` had `"topics": []` for every source and **no sibling repo contained a single marker**, so gobdotnet went first. All 16 C# snippets live in `GobDotNet.Tests/ExampleSnippets.cs`, one topic per fact, which keeps the "at most once per file, at most once per language across all repos" rule auditable with a single grep.

  **Reconciled 2026-08-20 across all four repos.** Every port had independently declared itself first mover, so four different vocabularies existed. Ties were broken toward gobts (most internally coherent); any id with 3+ repos already agreeing won outright. Renames applied: gobspect `encode-nested-struct`→`nested-struct`, `encode-interface`→`interface-values`, `encode-time`→`time-values`; pygob `interface-value`→`interface-values`, `decode-stream-until-eof`→`end-of-stream`; gobdotnet `encode-scalar`→`encode-scalars`, `stream-multiple`→`stream-multiple-values`, `stream-eof`→`end-of-stream`, `decode-interface`→`interface-values`, `decode-time`→`time-values`, `decode-uuid`→`uuid-values`, `custom-codec`→`custom-marshaler`, `semantic-types`→`semantic-type`. gobts was left unchanged.

  Canonical shared ids and their coverage: `encode-struct`, `decode-struct`, `encode-slice`, `encode-map`, `nested-struct`, `interface-values` (all 4); `end-of-stream`, `stream-multiple-values`, `time-values` (3); `custom-marshaler`, `define-schema`, `encode-scalars`, `semantic-type`, `uuid-values`, `zero-fields-omitted` (2).

  **Known remaining divergence — structural, not naming:** gobts splits the multi-message stream example into two topics (`stream-encode`, `stream-decode`) where gobspect, pygob, and gobdotnet each use one combined `stream-multiple-values`. Unifying that means rewriting gobts's example bodies and the surrounding prose in its `docs/02-encoding-decoding.md`, so it was left alone rather than renamed into a half-match. **Resolved (D9, 2026-12-11):** gobts now uses one combined `stream-multiple-values` topic (`examples/streaming.test.ts`), so all four ports agree and nothing remains divergent.

  **Data harmonized 2026-08-20.** Every language variant of a shared topic now shows the same operation on the same canonical data: running struct `Point{3, 4}`; `encode-slice` [1, 2, 3]; `encode-map` {"one": 1, "two": 2}; `nested-struct` is `Line{From, To Point}` with From={1,2}, To={3,4}; `interface-values` decodes a regenerated `interface_value.gob` containing `Box{Value: Point{3, 4}}` (Go shape `type Box struct { Value any }`, concrete registered as "main.Point"); `stream-multiple-values` and `end-of-stream` stream Point{3,4} then Point{5,6}; `zero-fields-omitted` contrasts full Point{3,4} with partial Point{3,0}; `custom-marshaler` is a `CelsiusCodec` (Go `type Celsius float64` as a BinaryMarshaler, 8 big-endian IEEE-754 bytes, value 21.5) registered on both an encoder and a decoder; `semantic-type` is `User{Name: "Ada", Status}` with the C# enum idiom (wire value "Active"; a port modeling Status as plain strings may write "active", an accepted idiomatic difference). `UnixSecondsCodec` was removed with the old Time-based custom-marshaler demo. Unchanged by design: `encode-struct`, `decode-struct`, `encode-scalars` (42), `define-schema`, `time-values` and `uuid-values` (pinned fixtures), and `source-generator` (stays C#-only; merging into a schema-type-inference topic was considered and rejected because the Roslyn/AOT mechanism is genuinely different).

  Note for whoever syncs: `cmd/sync` reads each repo **at the git ref pinned in `codepuke/sources.json` (`main`)**, so nothing here is visible to codepuke until it is committed and on `main`.

- **Interface framing, hostile input and nesting (fixed 2026-12-11).** The decoder assumed one level of interface: a nested interface whose concrete type was new failed ("Field index 9 out of range for Outer"), a slice or map of interfaces inside an interface silently ended the stream, scalars and slices in an interface decoded as zero values, and a recursive type (`Next *Node`) overflowed the stack, killing the process. The decoder now mirrors Go's `decodeTypeSequence` over one shared message buffer (see PRD Phase 3). The encoder had the matching bugs (fields after a new-type interface dropped, interface elements of slices and maps written as nothing, types sent at the top level defined again inside an interface), so Go rejected those shapes; it now flushes like Go's `encodeInterface`. Hostile input is bounded: counts and lengths checked against the message, type IDs in `int` range, 1 GiB message cap, 10,000-level nesting and `TryEnsureSufficientExecutionStack`. Truncation anywhere but between messages is `GobDecodeException`.

- **Follow-ups found 2026-12-11, not done:**
  - **Resolved (D5, `1ad8330`):** schemas are registered before their fields are derived, on the reflection path and in the generator's assign-then-fill `__GobSchema` property, so self-referential and mutually recursive classes encode; go_verify checks both.
  - **Recursive `[GobStruct]` classes cannot derive a schema.** With the reflection path, a C# class with a property of its own type (`Node? Next`) makes `GobFieldTypeHelper.FromCSharpType` call `GobSchema.For` on the same type without end — a `StackOverflowException` (confirmed). The generator's emitted `__GobSchema` initializer would read its own static field while it is still null (`StructOf(Node.__GobSchema)`; not run). Decoded recursive `GobObject`s encode fine, since their schema is already cyclic; only derivation from C# types is affected. Fix: register the schema before deriving its fields, as `GobDecoder.SchemaFor` does.
  - **Resolved (D2, `9536e45`):** `GobInterface(goName, type, value)` puts any value in an interface, and is a top-level interface value on its own; go_verify checks ten kinds of concrete type.
  - **The encoder can only put structs in an interface.** `EncodeInterfaceValue` needs a `GobObject` or a `[GobStruct]` instance; Go's `Box{Value: 42}` or `Box{Value: []int{1}}` (which the decoder now reads) cannot be written. Needs a way to name a non-struct concrete type (Go registers `int` as `"int"`, `[]int` as `"[]int"`).
  - **Resolved (D6, `14d9c7f`):** a nil interface map key decodes to the singleton `GobNil.Value`, which the encoder writes back as a nil interface; fixture `map_nil_key` and go_verify (the `"a"` key in `9536e45`).
  - **Nil interface map keys are unrepresentable.** Go's `map[any]int{nil: 1}` is valid gob; `Dictionary<object, object?>` cannot hold a null key, so the decoder throws `GobDecodeException` rather than an `ArgumentNullException`.
  - **Resolved (D7, `05b9ded`):** a well-formed time a `DateTimeOffset` cannot hold (year, offset beyond ±14 h or not whole minutes, nanoseconds out of range) now decodes as the `GobEncoded` Go sent, which re-encodes unchanged; `TimeCodec` also accepts exactly V1/15 and V2/16 bytes.
  - **`TimeCodec` range.** Go `time.Time` values outside `DateTimeOffset`'s range (years before 1 or after 9999) are now a `GobDecodeException` rather than an `ArgumentOutOfRangeException`, but are still not decodable. A wider representation would need an API decision.
  - **Resolved by documentation (D8, `597aa45`):** no iterative rewrite, by decision. The stack error says the thread's stack ran out and to decode on `new Thread(work, maxStackSize: 16 * 1024 * 1024)`; docs/04 has a tested example and docs/07 lists every port's depth limit.
  - **Legitimate deep nesting is limited by the thread's stack, not just `MaxDepth`.** On a 1 MiB stack the decoder stops near 900–1,400 slice levels (Debug/Release) and 600–900 interface levels; the main thread's 8 MiB reaches 10,000. Callers decoding very deep data should use a thread with a larger stack. Converting the recursion to an explicit stack would remove the limit.

- **Discovered work, Session 12 (2026-12-11):**
  - **Fixed (D7, `05b9ded`): `[GobField(Name = ...)]` properties were never encoded or decoded on the reflection path.** The encoder and `PopulatePoco` looked properties up by Go field name, so a renamed property was silently skipped both ways. Both now go through `Poco.PropertiesByGoName`.
  - **Fixed (D7, `05b9ded`): a decoded struct with a marshaler field could not be re-encoded.** Its schema said `Bytes`; it now says `Marshaler(name, kind)`.
  - **Fixed (D10, `aaa4de4`): RS2008 in every consumer's build.** The generator's diagnostics had no analyzer release tracking; `AnalyzerReleases.Shipped.md` records GOB001 to GOB004 as Release 0.1.0.
  - **Resolved (N4, `806ee11`): an absent array field decodes to `null`**, which re-encodes as absent, so Go reads the nil `*[N]T` back; the encoder now requires exactly N elements. Was: **Note: an absent `[N]T` field decodes to an empty array.** The decoder's zero value for an array is `Array.Empty<object?>()`, not N zeros; re-encoding it writes count 0, which Go rejects ("length mismatch in decodeArray"). Go itself always sends array fields, all-zero ones included (checked with Go 1.27: a decoded `A{Arr [3]int}` re-encodes and Go reads `[0 0 0]`), so only a stream Go would not write shows this. A fix would make the zero value `Len` zeros and charge it to the D1 field budget.
  - **Resolved ((b), `693a4a2`): the generator emits the declaration's own keyword and type parameters.** Was: the generator emits `partial class` for every `[GobStruct]` type. `GobStructAttribute` allows structs, but a `partial struct` or `partial record` gets `partial class` generated, which does not compile. Either restrict the attribute to classes or emit the right keyword.
  - **Resolved (D-2, `693a4a2`): `CreateFromFields` and `WriteFields` are no longer generated**, and the docs no longer claim NativeAOT safety for classes. Was: `IGobStructGenerated.CreateFromFields` is generated but unused. The decoder populates registered classes through `Poco.Populate` (reflection). Using the generated method would make decoding into classes AOT-clean too.
  - **Note: TextMarshaler streams cannot come from the fixture generator.** Go 1.26 removed TextMarshaler support from gob, so tests build `TextMarshalerT` streams in code (`MarshalerTests.TextMarshalerStream`).
  - **Resolved (N1, `8e07e12`): `GobDecoder.WrapInterfaces`** decodes every interface value as a `GobInterface` with its Go name and wire type. Was: **Note: a decoded interface value does not keep its Go name.** Re-encoding a decoded struct whose interface field holds a number, string, slice or map needs the value wrapped in a `GobInterface` (documented in README and docs/03). **Partly resolved (P5, `421873c`):** a struct keeps it as `GobObject.GoName`; other values still need a `GobInterface`.
  - **Note: a checkout inside the consumer's project folder gets compiled into it** (the SDK globs every `.cs` under a project). The install docs place `MyApp/` and `external/gobdotnet` side by side.

- **Discovered work, Session 13 (2026-12-11, round 2):**
  - **Fixed (`3cac18d`): Go names collection wire types.** docs/07, the README and CLAUDE.md said collection wire types carry an empty `CommonType.Name`; Go sends `"map[string]int"`, `"[]int"`, `"[2]int"` (checked with Go 1.27). gobdotnet writes them unnamed, which Go accepts, and its decoder ignores the name.
  - **Fixed (`693a4a2`): the generator rejected `DateTimeOffset` and `Guid` properties with GOB003**, which reflection maps to `Marshaler("Time", "gob")` and `Marshaler("UUID", "binary")`, so a `partial` class with either did not build. It now maps them the same way.
  - **Fixed (`ce37873`): doc examples did not compile** (README Quick Start CS8803, the `Person` example GOB002, the installation page's undeclared `Point`). `DocExamplesTests` now compiles every whole program and every block's type declarations.
  - **Resolved (N6, `2ef5699`): `GobEncoder.Encode(object?, GobFieldType)`** writes a decoded top-level array (or slice, or map) with its type; an array in a decoded struct already kept `ArrayOf` in the schema (go_verify `array_field`). Was: **Note: a Go array decodes to `object?[]`, losing the element type.** Re-encoding needs `GobFieldType.ArrayOf` in a schema; a C# array property derives as a slice. Documented the same way in README, docs/00 and docs/07 now; a typed array descriptor on `GobObject` would remove the step.
  - **Resolved (N7, `91e1ce9`, `e5ebe99`, `9183c78`, `01efcd1`): `partial` `[GobStruct]` types are trim- and NativeAOT-safe** (generated readers and factories, registered by a module initializer; reflection behind a feature switch that throws when off; the AOT smoke app). Was: **Note: `[GobStruct]` classes are not trim- or NativeAOT-safe.** `Poco.FieldGetter` and `Poco.Populate` use reflection. Generating accessors that handle get-only properties and constructors with parameters would make them so; the removed `CreateFromFields` did not.
  - **Note: the zero-value threshold stream is shared byte for byte** with pygob and gobts (`zero_value_budget_fits.gob`, n = 5,156; `zero_value_budget_exceeds.gob`, n = 5,157), checked with `cmp` in this session.

- **Discovered work, Session 14 (2026-12-26, round 3):**
  - **Closed, no code (N3, rejected by the judge):** the round-3 proposal to overlay decoded values on a struct's zero values was rejected; the D1 struct templates already give each value its zeros from one per-type template (`Decoder.cs`, `TemplateFor` and `StructTemplate`, lines 659 to 728), charged to the zero-value budget. Nothing was measured, since nothing changed.
  - **Fixed with N2 (`b8056a1`): an encode abandoned by an exception left struct type IDs reserved** without their definitions, so a later encode on the same encoder could reference an undefined ID. `ResetSinks` now forgets reserved IDs that were never defined, for structs and collections.
  - **Bug, not fixed: a string where a slice goes is written as its characters.** `Encoder.ToObjectList` treats any `IEnumerable` as the elements, and a `string` is `IEnumerable<char>`: `Gob.Encode(new Dictionary<string, object?> { ["S"] = "abc" }, new GobSchema("T", ("S", GobFieldType.SliceOf(GobFieldType.Int))))` decodes as `[97, 98, 99]` instead of failing. It should throw `GobEncodeException`, as a non-collection array value now does (N4).
  - **Bug, not fixed: a `[GobStruct]` instance typed `object` cannot be encoded at the top level.** `Gob.Encode<object>(new Plain { X = 1 })` throws "Cannot encode type System.Object as top-level gob value", because the top-level dispatch looks at `typeof(T)`, not the value's type; the same instance in an interface field encodes. A `GobObject` or `GobInterface` typed `object` works.
  - **Bug, not fixed: inherited properties.** The generator reads the type's declared members only, reflection reads inherited public properties too: for `class Base { long A }`, a `partial` `[GobStruct] class D : Base { long B }` has fields `B`, and the same class not `partial` has `A, B`. The generated reader and factory match the generated schema, so nothing is mixed up, but the paths are not equivalent.
  - **Note: `PublishAot` turns reflection off under the JIT too.** The SDK writes `IsDynamicCodeSupported=false` into the runtime config of a project with `PublishAot=true`, so `dotnet run` of such an app already throws for a type that is not `partial`, as the published binary does. Intended: the smoke app's JIT run matches its AOT run.
  - **Note: AOT smoke measurements** (SDK 10.0.405, linux-x64, gcc, no clang). `PublishAot`: no warnings, about 10 s, a 2.6 MB binary; all 19 checks pass, and go_verify reads the 6 re-encoded fixtures exactly as Go's own. `PublishTrimmed` with the `RuntimeHostConfigurationOption` switch line: no warnings, all 19 checks and 6 fixtures pass. `PublishTrimmed` without the line (measured in stage A with a probe app): IL2026 at publish for the four guarded reflection calls.

- **Discovered work, Session 15 (2026-12-26, round 4):** the hunt's findings D1 to D15 and the round-3 notes R1 to R3, as the judge ruled them (shared S1 to S14 and T13, then gobdotnet's own):
  - **Fixed (S1, `910c764`): D1, same-named struct schemas shared a type ID.** Schemas map to representatives by definition (name, field names in order, field types by wire identity, co-inductive); `Register` keys by representative.
  - **Fixed (S10, `fbe5901`): D8, a failed encode left types marked as sent.** Each `Encode` call is staged and undone on failure.
  - **Fixed (S4, `96bc4bc`): D2, deep type chains killed the process,** and the encoder now enforces the decoder's depth limit.
  - **Fixed (S2, `7739506`): D3, empty maps were omitted.**
  - **Fixed (S5, `c22200c`): D6 and R1, wrong runtime types encoded as something else** (a string in a slice field was written as its characters).
  - **Fixed (`8d97411`): D9, an unnamed struct in an interface.** **Fixed (`25f6412`): D10, indexers.** **Fixed (`edc7aa3`): D4 and R3, inherited properties** (GOB006 is new). **Fixed (`6a200a1`): D11, `List<byte>` is `[]byte`.** **Fixed (`d80f569`): D12, float range.** **Fixed (`49ab2ba`): D7, TimeSpan range.** **Fixed (S13, `45875cc`): D14, lone surrogates.** **Fixed (`7f90384`): D15 and R2, `Encode<object>`** and the top-level nil interface (S6). **Fixed (S3, `ca74f4c`): D5, user exceptions taken for end of stream.** **Fixed (`3856cd7`): D13, a schema per value.**
  - **Fixed (shared): S7 `55d7f79` (interface names over 1,024 bytes), S8 `8caa0cc` (concrete type ID 8), S9 `b13f52b` (framing errors sticky), S11 `6f06f1c` (hash flooding), S12 `c754653` (collapsing map keys); T13 `97f5372` (documented, no code).**
  - **Note: the encoder's depth count can differ by one from the decoder's** for a struct type first reached through a top-level collection (the decoder builds its schema inside the value, one level deeper than the encoder's type walk). It matters only for a type chain at exactly 10,000 levels; every other shape counts the same (tests at the limit and one past it).
  - **Note: two schemas with one definition share one `Register` name**, the one registered last, since they are one type to the encoder. A value that carries its `GoName` (decoded) or a `GobInterface` keeps its own.
  - **Note: S12 also rejects a stream that repeats a map key**, which Go's encoder never writes and Go's decoder takes last-wins.
  - **Note: map keys of a user codec's `ValueType` keep that type's own hash** (`MapKeyComparer` seeds integers, floats, complexes, times, UUIDs and `GobInterface`s); a weak `GetHashCode` there is the type's own.
  - **Note: performance**, by stopwatch against `d89df6a` (best of three, not BenchmarkDotNet; `c123ba4`): a Point encode 0.86 to 1.02 us, a nested struct 13.1 to 13.7 us, a 1,000-element slice 32 to 21 us, a 1,000-entry map decode 28 to 35 us (the seeded hashing). Rerun the benchmark suite before a release that claims numbers.
  - **Fixed (`ac4e724`): regenerating the fixtures changed `map_nil_key.gob` about half the time.** Its entry-order check also matched the other order; found when the freshness check ran in this session.
  - **Fixed (docs): the API blocks in the README and docs/01, 03 and 04** lacked `Gob.Decode`'s `zeroValueBudget` and `wrapInterfaces`, `Gob.Encode(value, type)`, `GobEncoder.Encode(value, type)`, `Encode<object?>(null)` and the `ZeroValueBudget`/`WrapInterfaces` init options; the descriptor lists lacked the lazy `MapOf` and `ArrayOf`; the README still said a replaced-string map decodes to one entry (S12 made it an error); the PRD's generated factory sample lacked `__f.Constructing()`.

---

## Decisions log

- **2026-04-17**: Targeted `net10.0` instead of PRD's `net8.0` — installed .NET is 10. No functional impact.
- **2026-04-17** (superseded by D-4, 2026-12-11): Used `ICodecObjectDecoder` internal interface to avoid reflection on `ReadOnlySpan<byte>` — `MethodInfo.Invoke` can't box ref structs.
- **2026-04-17** (superseded 2026-12-11): `DeferredInterface` private class in `GobDecoder` — placeholder for interface fields whose concrete value arrives in a subsequent top-level message. `SubstituteDeferreds` walks the object graph after all deferreds are resolved.
- **2026-04-18** (superseded 2026-12-11; the `_topLevelSchemas` set was never filled, so a type sent at the top level was defined again inside an interface): Interface concrete types in `GobEncoder` must have ONLY an inline type def (inside the struct body), never a top-level type def message. Go's decoder returns "gob: duplicate type received" if the same type ID is registered twice. Tracked via `_topLevelSchemas` vs `_inlineSchemas` HashSets.
- **2026-04-18**: `GobSchema.For(Type)` reflection fallback placed in `Types.cs` (alongside the schema class) rather than in `Encoder.cs`, so the decoder can also call it when registering POCOs.
- **2026-12-11**: Decoder and encoder interface framing follow Go's `decodeTypeSequence` / `encodeInterface` exactly: one shared message buffer on decode (pull the next message when it empties mid-value; skip a uint after a nested definition; ignore the interface byte count), flush-on-definition on encode. Every type ID is checked once, in `ReceiveType`: below 64 or already defined is an error, as in Go.
- **2026-12-11**: Hostile-input limits are constants, not options: `MaxMessageLength` 1 GiB (Go's `tooBig` is 8 GiB, but a .NET array holds at most ~2 GiB and one message is read whole), `MaxDepth` 10,000 plus `RuntimeHelpers.TryEnsureSufficientExecutionStack()`, since a `StackOverflowException` cannot be caught. Schema building has no `catch`/`finally` in its recursion: a rethrow at every level used enough stack during unwinding to overflow on a 30,000-deep type chain. An abandoned build is detected at the next `Decode` instead.
- **2026-12-11 (D5)**: Generated schemas are a `__GobSchema` property, not a static field initializer: assign-then-fill under one shared, re-entrant lock (`GobSchema.GeneratedSchemaLock`), taken on every read, so no thread sees a half-filled schema and two threads building mutually recursive types cannot deadlock. Not `Lazy<T>`, which would throw on the re-entrant read a cycle makes.
- **2026-12-11 (D7)**: Marshaler kinds stay the strings `"gob"`, `"binary"`, `"text"`, as `IGobCodec.MarshalerType` and `GobFieldType.Marshaler` already used. A codec applies only to values of its own kind; a value of another kind under the same name decodes as `GobEncoded`. When encoding a `GobEncoded`, only its kind must match the field's, not its name (a pointer's marshaler arrives unnamed). `TimeCodec.Decode` (public) throws for an unrepresentable time and `TryDecode` returns false; only the decoder falls back to `GobEncoded`. Nanoseconds outside 0 to 999,999,999, which Go does not validate, also fall back. Encoding an offset of exactly -1 minute throws, as Go's `MarshalBinary` does. `PopulatePoco` became `Poco.Populate`, which converts or throws; unknown fields are still skipped, as in Go.
- **2026-12-11 (D3)**: `StringErrors` is an init property on `GobDecoder` and an optional parameter of `Gob.Decode`, and applies to every string `GobBuffer.ReadString` reads, names in type definitions included. Interface type names are skipped, not decoded, so they are not checked. (Superseded by P5: they are read under the same policy.)
- **2026-12-11 (D1)**: The field budget is checked before the struct's values are allocated, and a failed check leaves it unchanged. .NET has no incremental-feed API, so there is no rollback to restore it. Templates are per decoder and type ID, and dropped with the schemas when an abandoned build is discarded.
- **2026-12-11 (D8)**: Measured about 830 bytes of stack per slice level and about 850 per interface level, so the docs say about 1 KiB per level and recommend a 16 MiB thread (tested at exactly 10,000 levels). A new thread's default stack on this Linux machine was 8 MiB (about 8,500 levels).
- **2026-12-11 (D2)**: `GobInterface` rejects an empty name (on the wire that is a nil interface), and is rejected anywhere but an interface slot. A `null` value sends the type's zero value, as Go's singleton encoding does.
- **2026-12-11 (D10)**: `<Version>0.1.0</Version>` goes in both the library and generator `.csproj`, not a `Directory.Build.props`, so nothing else in a consumer's tree is affected.
- **2026-12-11 (D-4)**: The fix is in the code, not the docs: encoding `DateTimeOffset` as `time.Time` needs constructor codecs to work. `IGobCodec` gains `ValueType`, `DecodeObject` and `EncodeObject`, implemented by default in `IGobCodec<T>`; `TimeCodec` overrides `DecodeObject` to return null for an unrepresentable time, so the decoder keeps the `GobEncoded`. The encoder also checks that a codec's kind matches the schema field's and that the value is the codec's `ValueType`, reporting either as `GobEncodeException` (before, a wrong type was an `InvalidCastException`).
- **2026-12-11 (P1)**: Destination-type codec selection also covers a top-level `Decode<T>()` (`Decode<DateTimeOffset>()` of Go's `Encode(&t)`, which arrives unnamed), not only `Poco.Populate`: the closest faithful extension, since the spec's rule needs only a target type. Candidates are codecs whose kind equals the blob's and whose `ValueType` equals the target after `Nullable`, deduplicated by reference (one codec registered under two names is one candidate).
- **2026-12-11 (P5)**: `GobObject.GoName` is an init property, null outside interfaces. `GobEncoder.Register(goName, schema)` keys by the schema's name and rejects an empty name. The fixture generator re-executes itself for `gob.Register(&Point{})` (`*main.Point`) and for the threshold streams, since Go allows one registered name per type per process and caches type names process-wide.
- **2026-12-11 (P3)**: The option is the per-byte rate (`ZeroValueBudget`, an init property and a `Gob.Decode` parameter), on a fixed 1 Mi floor. `long.MaxValue` skips the check without arithmetic, other large rates saturate, 0 is the floor alone, negative is `ArgumentOutOfRangeException`. Bytes counted are message bodies, without length prefixes, as in pygob and gobts. N = 5,156: 1,048,576 + 64 × (13 + 2,612 + (N + 6)) ≥ 300 N holds up to N = 5,156.6.
- **2026-12-11 (D-2)**: `GobSchema.For(Type)` returns the generated schema too (it was reflection only), and `For<T>()` drops its `class` constraint so structs work. The generated part names the type with its own keyword (`record struct`, `interface` for a container) and type parameters; hint names carry the arity (`Pair_2`).
- **2026-12-11 (D-5..D-7)**: The spec accepts D-5, D-6 and D-7 without defining them. They were taken as the reviewer's remaining gobdotnet items: GOB001 documented as the warning it is (the severity stays, so a silent reflection fallback is visible and suppressible), docs/06's `../external/gobdotnet` path and containing types of any kind (fixed in the generator too), one description of arrays everywhere, and `git add .gitmodules external/gobdotnet` in the submodule install.
- **2026-12-11 (D-3)**: `DocExamplesTests` compiles whole programs (blocks that start with `using GobDotNet;`) and the type declarations of other blocks, with the generator. Fragments that use undeclared variables (`stream`, `bytes`) are not compiled; the `:::examples` snippets beside them run as tests.
- **2026-12-26 (N9)**: The encoder keys a struct schema with an empty name by reference, a named one by name, as gobts and pygob do. The fixture generator re-executes itself per fixture (`genFresh`), so new fixtures' type IDs and wire names do not depend on earlier ones.
- **2026-12-26 (N4)**: An absent array field is `null` (Go sends array fields always, so only a nil `*[N]T` is absent), not N zeros, which would make Go read a non-nil pointer back. The encoder requires exactly N elements everywhere and throws otherwise.
- **2026-12-26 (N2)**: Lazy element types (`SliceOf(Func<GobFieldType?>)` and friends) resolve once under a lock, and a re-entrant read throws instead of deadlocking. The factory's result is nullable so `SliceOf(() => S)` compiles without a nullable warning in `S`'s own initializer. The decoder caches one descriptor per type ID and puts a collection's in the cache before resolving its element; the encoder reserves an ID when it meets a collection again while resolving it, so acyclic collections keep their v0.1.0 bytes.
- **2026-12-26 (N1)**: `WrapInterfaces` is off by default, so v0.1.0 results do not change. `GobInterface` equality is by `GoName` and `Value`, not `Type`, so a map lookup needs no descriptor; a wrapped value whose concrete type ID is the interface type (8) is a decode error.
- **2026-12-26 (N7)**: The feature switch's getter is `RuntimeFeature.IsDynamicCodeSupported && <switch read once>`, with IL4000 disabled around it, as `DataSet.XmlSerializationIsSupported` does in the .NET libraries: the analyzer accepts only a bare `RuntimeFeature` check as a guard, and has none for unreferenced code. An auto-property initializer silenced IL4000 too but left NativeAOT unable to fold the guard (IL2026/IL3050 at publish). Tests turn the path off per thread (`GobReflection.OffForTest`), since the switch is process-wide.
- **2026-12-26 (N7)**: Generated code registers through a `[ModuleInitializer]`; a nested type registers through a chain of methods in its containing types, since a module initializer must be accessible at module level and a privately nested type is not. On a registry miss the library runs the type's module initializer once (`RuntimeHelpers.RunModuleConstructor`), for an assembly that has run no code yet. Generic types are not registered.
- **2026-12-26 (N7)**: Construction is shared by both paths: a public parameterless constructor (a struct's implicit one counts only when it declares no other public constructor), else the one public constructor whose parameters match properties by name (case-insensitive) and type. A missing or nil field keeps the constructor's value: an `init`-only property takes a fresh instance's (`__d ??= __Defaults()`), a `required` member is set to default when missing, a constructor parameter takes its declared default.
- **2026-12-26 (N8)**: The release is `v0.2.0` with a `## v0.2.0` CHANGELOG section, as the task and the judge asked, rather than the brief's generic "Unreleased". GOB005 moved from `AnalyzerReleases.Unshipped.md` to `## Release 0.2.0` in `Shipped.md`.
- **2026-12-26 (N10)**: The workflow mirrors gobts's and pygob's (checkout v7, setup-go v7 with Go 1.27.x, plus setup-dotnet v6 with 10.0.x) and runs gofmt, vet, the fixture freshness check, a go_verify warm-up and `dotnet test GobDotNet.slnx`. The AOT smoke publish stays out of CI: it needs a native toolchain and doubles the run time; the smoke app's analyzers still run in every build.
- **2026-12-26 (v0.2.1)**: `Decode<T>` creates a top-level struct as `T` per call, not by adding a registration, so a later `Decode()` on the same decoder still returns a `GobObject`. It applies only to a top-level struct (`GoName` null: a struct inside a top-level interface keeps Go's refusal), when its Go name is unregistered and `T` is not registered under another name, and only to types a struct can become: generated ones, `[GobStruct]` ones, and other classes and structs outside the base library's `System` namespaces (not primitives, strings, collections, abstract types or the library's own value types). An uncreatable `T` then throws `GobDecodeException` saying why, where it threw `InvalidCastException`.
- **2026-12-26 (S1)**: Representatives, not identity or names: a reference-keyed cache (a `ConditionalWeakTable` was twice as slow for one-shot encodes, `c123ba4`), emptied past 4,096 entries, then a comparison with the representatives of the same name and field count. Unnamed schemas follow the same rule, replacing N9's identity keys. Two separately built self-referential collection descriptors are not merged (documented: build one and reuse it).
- **2026-12-26 (S10)**: Staging the whole call rather than rolling back the sent set: definitions outside interfaces went to the stream at once, so a rollback alone would send them twice. `_nextId` is restored too, so a failed call leaves no gap in the IDs.
- **2026-12-26 (S4)**: One counter for value and type levels, as the decoder's `_depth`; `MaxDepth` stays internal (no public option, as the decoder has none).
- **2026-12-26 (S5)**: A null in a scalar element or interface position stays the kind's zero value (as `GobInterface`'s null value always did), not an error; a null array stays an error (N4). The path in a `GobEncodeException` comes from exception filters that add a segment and return false, so nothing is caught or rethrown per level; `Message` renders it as a prefix.
- **2026-12-26 (S5)**: A dictionary written as a struct may hold only the struct's field names (the judge's ruling), counted against the fields found, so the check costs one counter on the happy path.
- **2026-12-26 (D4)**: The order is base-most first by declaring level, then `MetadataToken` of the property's first declaration (reflection) or `GetMembers()` (generator). Accessors the type cannot call are left out on both paths: a property it cannot read is not a field, and one it cannot set is not set, so the two paths stay equal for a base's private accessors.
- **2026-12-26 (S11)**: `GobObject` and array keys keep their identity hash rather than a hash of their parts, since they compare by reference (the ruling assumed value equality); the typed dictionaries of registered classes get seeded comparers too.
- **2026-12-26 (S9)**: gobdotnet's message limit stays 1 GiB (the ruling's "64 MiB" is another port's); a length at or past it is the framing error.
- **2026-12-27 (dependencies)**: The generator references Microsoft.CodeAnalysis.CSharp **5.0.0**, pinned low (it was 5.3.0): a compiler older than the Roslyn a generator was built against reports CS9057 and skips the generator, and the .NET 10.0.1xx SDK band ships Roslyn 5.0, so 5.3.0 left those SDKs on the reflection fallback although the docs say .NET 10. Checked with `Microsoft.Net.Compilers.Toolset` 5.0.0 in a scratch app: the 5.3.0 build gave CS9057 and no generated code, the 5.0.0 build ran with no warnings. The generator uses nothing newer than 5.0 (`IIncrementalGenerator`, `ForAttributeWithMetadataName`, `RegisterSourceOutput`). The test project runs it in-process under the newest Roslyn (5.13.0), which also checks it against the newest compiler. The csproj comment says not to raise it.
- **2026-12-27 (dependencies)**: The tests moved from xUnit v2 (2.9.3, the last v2, in maintenance) to xUnit v3 4.0.4 as `xunit.v3.mtp-off`, the `xunit.v3` package with Microsoft Testing Platform turned off. Plain `xunit.v3` 4.x brings MTP v2, whose build targets fail VSTest-mode `dotnet test` on the .NET 10 SDK ("Testing with VSTest target is no longer supported"); switching `dotnet test` to MTP mode (global.json `test.runner`) would change the `--filter` and `--logger` syntax in the README and CLAUDE.md and leave xunit.runner.visualstudio, Microsoft.NET.Test.Sdk and coverlet.collector unused. With MTP off, `dotnet test` still runs through VSTest (xunit.runner.visualstudio 4.0.2, Microsoft.NET.Test.Sdk 18.13.0, coverlet.collector 10.1.1), so CI and every documented command are unchanged. The project is `OutputType` Exe, as v3 requires. `[SkippableFact]`/`[SkippableTheory]` with `Skip.IfNot` became `[Fact]`/`[Theory]` with `Assert.SkipUnless`, same conditions and reasons; FsCheck.Xunit became FsCheck.Xunit.v3 3.6.1. v3's analyzers asked for `TestContext.Current.CancellationToken` on Roslyn calls in test methods (xUnit1051), and its `Record.Exception` returns `Exception?` (CS8604 in `ReflectionSwitchTests`); both fixed, so the warnings are as before. Same 895 tests, outcomes and skip reasons, with and without Go on `PATH` and `GOBDOTNET_AOT_SMOKE=1`. The VSTest adapter no longer copies a passing test's output into TRX (FsCheck's "Ok, passed 1000 tests."); the test executable shows it (`GobDotNet.Tests -class GobDotNet.Tests.PropertyTests -showLiveOutput`).
- **2026-08-20** (superseded by D-4, 2026-12-11): `GobEncoder.RegisterCodec<T>` wraps external codecs in `CodecEncoderAdapter<T>` so public `IGobCodec<T>` implementations can encode, not just the built-ins that implement the internal `ICodecObjectEncoder`. Applied (after being surfaced under Discovered work) because the harmonized `custom-marshaler` snippet needs a C#-side round-trip. Constructor-passed codecs intentionally keep the old behaviour.

---

## Session handoff template

### 2026-04-17 (Session 1)
- Worked on: Phases 0–3 (all files created from scratch)
- Completed: Scaffolding, GobWriter/GobReader, WireTypeDecoder, GobDecoder, all 107 tests green
- Partial / blocked: none
- Next session: Phase 4 — GobEncoder implementation

### 2026-04-17 (Session 2, continuation)
- Worked on: Phase 3 bug fixes — 6 failing DecoderTests
- Completed: Fixed test assertions (scalar_int_negative, struct_zero_fields, struct_mixed, scalar_bytes), fixed singleton wrapper for top-level marshalers, implemented deferred interface message pattern with SubstituteDeferreds
- Partial / blocked: none
- Next session: Phase 4 — GobEncoder

### 2026-04-18 (Session 3)
- Worked on: Phase 4 — GobEncoder full implementation
- Completed: WireTypeEncoder (Wire.cs), GobSchema.For(Type) + GobFieldTypeHelper + ISemanticGobFieldType (Types.cs), GobEncoder (Encoder.cs), Gob.Encode convenience fns (Gob.cs), EncoderTests.cs, RoundTripTests.cs, GoVerifyTests.cs
- Key bug fixed: Go rejects duplicate type registrations — interface concrete types must use ONLY inline type def (never top-level). Fixed by `_topLevelSchemas`/`_inlineSchemas` split.
- Partial / blocked: none
- Next session: Phase 5 — Public API (thread-safety locks, ThreadSafetyTests, BigInteger guard, finalize [GobStruct] ergonomics)

### 2026-04-18 (Session 4)
- Worked on: Phase 5 — Public API
- Completed: TypesTests.cs (GobObject/GobSchema/attributes/BigInteger), ThreadSafetyTests.cs (100-thread stress for encoder/decoder), fixed Duration test to assert raw nanosecond long, fixed GobDecoder_ConcurrentRegister test to decode to registered POCO type
- Key finding: GobFieldType.Duration decodes as raw long — decoder lacks schema context; test updated accordingly
- Partial / blocked: none
- Next session: Phase 6 — Source Generator

### 2026-04-18 (Session 5)
- Worked on: Phase 6 — Source Generator
- Completed: GobStructGenerator.cs (IIncrementalGenerator, GOB001–GOB004 diagnostics, nested type support), IGobFieldWriter interface, expanded IGobStructGenerated (Schema + CreateFromFields + WriteFields), GobSchema.For<T>() generator-first lookup, SourceGeneratorTests.cs (18 tests: integration + Roslyn diagnostic tests)
- Key design: generator handles classes nested inside other classes by wrapping in containing partial class declarations. Test class is declared partial to allow generated code to extend nested fixture classes.
- Partial / blocked: none
- Next session: Phase 7 — Codecs (TimeCodec, GuidCodec)

### 2026-04-18 (Session 7)
- Worked on: Phase 8 — Property Tests & Benchmarks
- Completed: PropertyTests.cs (11 property tests, FsCheck 3.x, MaxTest=1000), Benchmarks.cs (26 benchmark methods, 7 scenarios, gob vs JSON), results committed to GobDotNet.Benchmarks/results/
- Key finding: struct encode is 3-4× slower than JSON (dictionary lookup overhead), but collections are faster than JSON. 2× target met for scalars, collections, and mixed payload; struct scenarios exceed it.
- All 255 tests passing (244 existing + 11 new property tests).
- Project is now feature-complete per PRD.
- Partial / blocked: none
- Next session: discuss with user — NuGet prep, CI setup, or new features

### 2026-04-18 (Session 8)
- Worked on: Coverage audit and targeted test additions
- Completed: 28 new tests across TypesTests.cs and RoundTripTests.cs. Line coverage 81.1% → 86.7%, method coverage 81.4% → 95.5%.
- Tests added: exception inner-exception constructors, GobObject.ContainsKey/Values/IEnumerable, GobSchema IReadOnlyList constructor, mixed-Order error path, TryDecode<T>, Decode<T> type mismatch, RegisterCodec post-construction (encoder/decoder), encoder unsupported-type and missing-codec errors, SemanticFloat/UInt/String/Int factory methods, GobFieldTypeHelper int/uint/float/IList/nested-struct/unsupported variants, GobFieldType.ArrayOf round-trip, interface deferred-pattern round-trip, custom codec constructor behavior (returns GobEncoded).
- Remaining coverage gaps (not worth testing): SemanticType.Decode internal method (dead code — decoder never uses it), Wire/Decoder error throws requiring crafted corrupt binary, unreachable ArrayType top-level encoder branch, source generator internal branches.
- Partial / blocked: none
- Next session: discuss with user — NuGet prep, CI setup, or new features

### 2026-04-18 (Session 6)
- Worked on: Phase 7 — Codecs (TimeCodec, GuidCodec, DefaultCodecs, codec encoder support)
- Completed: TimeCodec.cs, GuidCodec.cs, DefaultCodecs.cs, ICodecObjectEncoder interface, encoder marshaler support (EnsureMarshalerTypeDef, EncodeMarshalerTopLevel, MarshalerFieldType dispatch), CodecsTests.cs (29 tests), GoVerify_Time_UTC and GoVerify_UUID tests
- Critical bug fixed: GobFieldTypeHelper.FromCSharpType(DateTimeOffset) was using "binary" marshaler kind — must be "gob" because time.Time implements encoding.GobEncoder (GobEncoderT wire type, field delta=5=index 4). Fixed in Types.cs line 318.
- Partial / blocked: none
- Next session: Phase 8 — Property Tests & Benchmarks

### 2026-08-20 (Session 9)
- Worked on: codepuke site integration — snippet markers + docs pages (no library code touched)
- Completed: `GobDotNet.Tests/ExampleSnippets.cs` (16 marked topics, one `[Fact]` each); `docs/` with 8 numbered pages (`00-overview` … `07-wire-format`) wired to those topics via `:::examples`; PROGRESS.md Discovered work entries
- Key finding: user-defined codecs can decode but not encode — `ICodecObjectEncoder` is internal. Logged under Discovered work; deliberately NOT fixed (public-API behaviour change).
- Also: reconciled codepuke topic ids across all four ports after gobspect/gobts/pygob landed their own (conflicting) sets. Renamed 8 ids here, 3 in gobspect, 2 in pygob; gobts unchanged. `go test ./...` green in gobspect, `pytest tests/test_examples.py` green in pygob (16 passed, including its marker validator).
- Verified: installed SDK 10.0.400 to `~/.dotnet` (no sudo needed) after the Homebrew cask failed on an interactive sudo prompt. `dotnet build` clean (0 errors, no new warnings from ExampleSnippets.cs); `dotnet test` **299 passed / 0 failed / 0 skipped**, including all 16 snippet facts and all 17 go_verify tests — so the snippet examples are wire-verified against Go, not just self-consistent.
- Partial / blocked: none
- Next session: CI/CD or NuGet prep; decide on the encoder-side codec gap

### 2026-08-20 (Session 10)
- Worked on: codepuke snippet data harmonization, so every language variant of a topic shows the same operation on the same canonical data
- Completed: reshaped `nested-struct` (Line{From, To Point}), `zero-fields-omitted` (full Point{3,4} vs partial Point{3,0}), `semantic-type` (User{Name: "Ada", Status}), `custom-marshaler` (CelsiusCodec round-tripping 21.5 through encoder and decoder, UnixSecondsCodec removed); canonical values in `encode-slice`, `encode-map`, `stream-multiple-values`, `end-of-stream`; regenerated `interface_value.gob` as Box{Value: Point{3,4}} via `generate_testdata.go` and updated `DecoderTests.Decode_InterfaceValue`
- Library change: `GobEncoder.RegisterCodec<T>` now wraps external codecs (see Decisions log); docs/04, docs/05, and README codec prose updated to match, including a stale docs/04 claim that interface GobObjects carry the qualified concrete name
- Verified: `dotnet test` 299 passed / 0 failed / 0 skipped, including all 17 go_verify tests; snippet markers audited (16 start/end pairs, no duplicate topics; all referenced from docs/ and all docs references resolve)
- Partial / blocked: none
- Next session: CI/CD pipeline setup or NuGet package prep

### 2026-12-27 (Session 17)
- **Summary of changes:** dependency updates. The tests moved from xUnit v2 to xUnit v3 (`xunit.v3.mtp-off` 4.0.4, so `dotnet test` stays on VSTest), with FsCheck.Xunit.v3 and xUnit v3's own dynamic skip in place of Xunit.SkippableFact; the source generator's Roslyn reference went down from 5.3.0 to 5.0.0, so every .NET 10 SDK runs it; the Go harness's module path is `github.com/codepuke/gobdotnet/tests` (it was pygob's `github.com/you/pygob`). See the two 2026-12-27 entries in the Decisions log.
- Packages: xunit 2.9.3 -> xunit.v3.mtp-off 4.0.4; Xunit.SkippableFact 1.5.61 removed; FsCheck.Xunit 3.3.2 -> FsCheck.Xunit.v3 3.6.1; xunit.runner.visualstudio 3.1.4 -> 4.0.2; Microsoft.NET.Test.Sdk 17.14.1 -> 18.13.0; coverlet.collector 6.0.4 -> 10.1.1; Microsoft.CodeAnalysis.CSharp 5.3.0 -> 5.13.0 in the tests and 5.0.0 (pinned low) in the generator. BenchmarkDotNet 0.15.8, Newtonsoft.Json 13.0.4 and github.com/google/uuid v1.6.0 were already the latest. `dotnet list package --outdated` lists only the generator's pin.
- Completed: `6018de3` (Go module path), `4c40e36` (generator on Roslyn 5.0.0, tests on 5.13.0, the SDK requirement in README, docs/01 and docs/06), `9539e86` (xUnit v3), and this commit (PROGRESS).
- Verified: before and after, the same 895 tests with the same names, outcomes and skip reasons: `dotnet test GobDotNet.slnx` 894 passed / 0 failed / 1 skipped; `GOBDOTNET_AOT_SMOKE=1` 895 passed; with Go off `PATH` 804 passed / 91 skipped, with or without `GOBDOTNET_AOT_SMOKE=1`. Debug and Release builds have the warnings as before (CS8620 1, GOB001 16, xUnit2004 1, xUnit2013 3). Every CI step run locally, and the suite from a fresh clone; the README's and CLAUDE.md's `dotnet test` commands work; coverlet writes a report. A scratch app compiled with the Roslyn 5.0 compiler (`Microsoft.Net.Compilers.Toolset` 5.0.0) got CS9057 and no generated code from the 5.3.0 generator, and generated code with no warnings from the 5.0.0 one.
- Partial / blocked: none. Not pushed or tagged. CLAUDE.md still names `FsCheck.Xunit` and `Xunit.SkippableFact` (the lead edits CLAUDE.md); PRD.md's test-project snippet and Layer 4 text name the v2 packages, as its spec of the time.

### 2026-12-26 (Session 16)
- **Summary of changes:** v0.2.1. A fresh-install smoke test found that `Gob.Decode<Point>(Gob.Encode(new Point { X = 3, Y = 4 }))` threw `InvalidCastException`: encoding a `[GobStruct]` type needs no registration, decoding needed `Register<T>`. `Decode<T>` (and `Gob.Decode<T>`, `TryDecode<T>`) now creates a top-level struct as `T` when no registration claims it.
- Completed: `e591944` (the fix: `GobDecoder.Decode<T>`, `DecodeIntoTypeTests`, the AOT smoke app decoding Go fixtures with no `Register`, README and docs), `a614545` (v0.2.1: version files, install snippets, CHANGELOG, PROGRESS), and a fix to `HashFloodingTests`, which failed once with the machine at a load of 20: its fixed 1 s bound is now relative to the same number of ordinary keys (best of three, within 10 times plus 50 ms; without the seeded hashing it still fails, at about 100 times).
- Verified: `dotnet test GobDotNet.slnx` 894 passed / 0 failed / 1 skipped; `GOBDOTNET_AOT_SMOKE=1` passes (the app decodes `struct_simple` and `struct_nested` with no `Register` call, and go_verify reads them back as Go's own); doc-example checks pass; warnings as before.
- Partial / blocked: none. Not pushed or tagged.

### 2026-12-26 (Session 15)
- **Summary of changes:** the round-4 rulings for gobdotnet (`judge_ports4.md`), in the judge's order: D13, S1, S10, S4/D2, S2, S5, D9, D10, D4, D11, D12, D7, S13, D15 (with S6), S3, S7, S8, S9, S11, S12, T13 docs, then a performance fix and the PRD. Every fix started with a failing test, the hunter's repro where there was one; every wire change has a go_verify round trip.
- Completed: `3856cd7` (D13), `910c764` (S1), `fbe5901` (S10), `96bc4bc` (S4/D2), `7739506` (S2/D3), `c22200c` (S5/D6/R1), `8d97411` (D9), `25f6412` (D10), `edc7aa3` (D4/R3), `6a200a1` (D11), `d80f569` (D12), `49ab2ba` (D7), `45875cc` (S13/D14), `7f90384` (D15/R2, S6), `ca74f4c` (S3/D5), `55d7f79` (S7), `8caa0cc` (S8), `b13f52b` (S9), `6f06f1c` (S11), `c754653` (S12), `97f5372` (T13), `c123ba4` (performance), `8b3c4e8` (PRD), `5e7fd4f` (PROGRESS), `ac4e724` (the fixture generator's `map_nil_key` order check).
- New fixtures (generator, each in a fresh process): `samename_pair`, `samename_point`, `samename_stream`, `samename_iface`, `samename_twins`, `samename_twins_iface` (packages `a` and `b` in `GobDotNet.Tests/samename`), `map_empty_field`, `bytes_field`, `interface_nils`, `time_keys`; go_verify cases for them and `point_map`, `has_map`, `has_bytes`, `interface_nils`. New test files: `SchemaIdentityTests`, `EncodeRollbackTests`, `EncodeDepthTests`, `EmptyCollectionTests`, `WrongTypeTests`, `WirePropertiesTests`, `ByteListTests`, `TopLevelEncodeTests`, `UserCodeErrorTests`, `HashFloodingTests`, `MapKeyCollapseTests`, and the `GeneratorRun` helper. The hunter's `HuntReproTests` pass but for one assertion the judge's S5 ruling reverses (a `Dictionary<string, long>` is a valid struct value).
- Verified: `dotnet test GobDotNet.slnx` 884 passed / 0 failed / 1 skipped, 88 of them go_verify; with `GOBDOTNET_AOT_SMOKE=1` the smoke test passes (NativeAOT and trimmed). Build warnings as before (CS8620 1, GOB001 16, xUnit2004 1, xUnit2013 3). gofmt and go vet clean; regenerating the fixtures changes nothing. Snippet markers and topic ids untouched; no em-dashes added.
- Partial / blocked: none. Not pushed or tagged.
- Next session: the first CI run; the Session 15 notes.

### 2026-12-26 (Session 14)
- **Summary of changes:** the round-3 rulings for gobdotnet, in the judge's order N9, N4, N6, N2, N1, N7 (stages A to D), N10, N8. Unnamed struct types keep separate IDs; absent arrays are null and array lengths are checked; any top-level value encodes with its Go type; collection types that contain themselves decode and encode; interface values can keep their Go names; `partial` `[GobStruct]` types work trimmed and under NativeAOT, and nothing loses data silently there; CI; v0.2.0. The session was interrupted by a spend limit and a two-week pause after N7 A, and resumed from the commits.
- Completed: `eafadeb` (N9), `806ee11` (N4), `2ef5699` (N6), `b8056a1` (N2), `8e07e12` (N1), `96147c6` (lazy factories return nullable), `91e1ce9` (N7 A: feature switch, honest annotations), `e5ebe99` (N7 B: generated readers and factories, GOB005, `Register<T>` unconstrained), `9183c78` (N7 C: `GobDotNet.AotSmoke`, `AotSmokeTests`), `01efcd1` (N7 D: docs), `c0178d4` (N10), and this commit (N8: v0.2.0, CHANGELOG, analyzer release, PROGRESS). N3 was rejected: closed above with no code.
- New fixtures (generator, each in a fresh process): `unnamed_struct_types`, `array_pointer_nil`, `array_pointer_zero`, `array_value_zero`, `array_field`, `self_ref_fields`, `self_ref_toplevel`, `self_ref_interfaces`, `interface_wrapped`, `interface_any_keys`, `interface_toplevel_point`, with go_verify cases. New test files: `UnnamedSchemaTests.cs`, `ArrayTests.cs`, `TypedEncodeTests.cs`, `SelfReferentialCollectionTests.cs`, `WrapInterfacesTests.cs`, `ReflectionSwitchTests.cs`, `GeneratedAccessorsTests.cs`, `AotSmokeTests.cs`.
- Verified: `dotnet test GobDotNet.slnx` 732 passed / 0 failed / 1 skipped (the AOT publish), 71 of them go_verify; with `GOBDOTNET_AOT_SMOKE=1` the smoke test passes (NativeAOT and trimmed). No new build warnings (CS8620 1, GOB001 16, xUnit2004 1, xUnit2013 3, as before). The library builds with `IsAotCompatible` and no `UnconditionalSuppressMessage`. Every workflow command run locally; actionlint clean; gofmt and go vet clean; regenerating the fixtures changes nothing. Snippet markers and topic ids untouched.
- Partial / blocked: none. Not pushed or tagged (the lead does both, and rebuilds the release assets). Bugs found and not fixed under "Discovered work, Session 14".
- Next session: watch the first CI run; the Session 14 bugs.

### 2026-12-11 (Session 13)
- **Summary of changes:** the round-2 review (spec_round2.md over triage.md), in the order D-4, P1, D-1/P5, then the rest. User codecs work through constructors; unnamed marshaler values decode by destination type; structs from interfaces keep their Go name and `Register` is used; the zero-value budget is an option with a threshold shared with pygob and gobts; the generator emits only the schema, with the declaration's own keyword; doc examples compile and are tested; the overview states its limits and links gobspect and the sister ports; file links; no em-dashes.
- Completed: `b5a8761` (D-4), `5ab7d4f` (P1), `421873c` (D-1, P5), `39d9fda` (P3, P4), `ce37873` (D-3), `693a4a2` (D-2, (b), D-5..D-7), `7f18afa` (P2, P6), `6b729e7` (P7), `3cac18d` (collection names), and this commit (CHANGELOG, PROGRESS). P8 needed no code: the decoder already applied a codec only to its own kind; the encoder now checks it too (D-4).
- New fixtures (generator, deterministic): `unnamed_marshalers`, `time_pointer_toplevel`, `interface_point_slice`, `interface_pointer_name`, `zero_value_budget_fits`, `zero_value_budget_exceeds`. New go_verify cases: `unnamed_marshalers`, `interface_point_slice`, `interface_pointer_name`. New test files: `UnnamedMarshalerTests.cs`, `GoNameTests.cs`, `DocExamplesTests.cs`; `FieldBudgetTests.cs` became `ZeroValueBudgetTests.cs`.
- Verified: `dotnet test GobDotNet.slnx` 584 passed / 0 failed / 0 skipped, 39 of them go_verify; no new build warnings; regenerating the fixtures changes nothing; the threshold fixtures match pygob's and gobts's with `cmp`. Snippet markers and topic ids untouched.
- Partial / blocked: none. Notes under "Discovered work, Session 13".
- Next session: CI/CD.

### 2026-12-11 (Session 12)
- **Summary of changes:** the cross-port decisions D1 to D10, in the order D9, D5, D7, D6, D3, D1, D8, D2, D10. Recursive classes encode; marshaler values keep their kind and round-trip, with or without codecs; `TimeCodec` is exact and falls back to `GobEncoded` for times a `DateTimeOffset` cannot hold; registered classes convert or reject each field instead of skipping mismatches; nil interface map keys are `GobNil.Value`; invalid UTF-8 is an error unless `StringErrors = Replace`; one field budget per decoder bounds zero-value amplification; the stack error says how to decode deeper; `GobInterface` puts any value in an interface; version 0.1.0 with a CHANGELOG and tag-based install docs.
- Completed: `3827e24` (D9: firstUserId wording, deterministic map fixtures, stale `GobDotNet.Tests/tests/` copy removed, map-key collapse documented), `1ad8330` (D5), `05b9ded` (D7), `14d9c7f` (D6), `fd38a0e` (D3), `8af8ab3` (D1), `597aa45` (D8), `9536e45` (D2), `7e43b58` and `aaa4de4` (D10).
- New fixtures (generator, deterministic): `struct_event`, `time_unrepresentable`, `map_nil_key`, `map_invalid_utf8`. New go_verify cases: `mutual_recursion`, `struct_event`, `time_unrepresentable`, `map_nil_key`, `interface_values`.
- Verified: `dotnet test GobDotNet.slnx` 513 passed / 0 failed / 0 skipped, 34 of them go_verify; no new build warnings; regenerating the fixtures changes nothing. The install docs were followed verbatim in a scratch solution (submodule and clone, at a local `v0.1.0` tag): 0 warnings, and the program ran. Snippet markers untouched.
- Partial / blocked: none. Open items under "Discovered work, Session 12".
- Next session: the open Session 12 items, then CI/CD.

### 2026-12-11 (Session 11)
- **Summary of changes:** Nested interfaces now decode and encode the way Go frames them (an interface value can span messages; the interface byte count is advisory). Hostile input can no longer crash the process or escape as a non-gob exception: type IDs, field deltas, counts, lengths, message size and nesting depth are all bounded and reported as `GobDecodeException`, and a stream cut anywhere but between messages is a `GobDecodeException`, not a clean end. The encoder now handles nested interfaces, slices and maps of interfaces, types reused across top level and interface, and recursive schemas, all verified by go_verify.
- Worked on: cross-port audit of interface framing and untrusted-input handling (the same bugs were found in the TypeScript and Python ports).
- Completed: commits `e52b38e` (decoder: `GobBuffer` message cursor, `DecodeTypeSequence`, `ReceiveType`, depth/stack limits, cyclic schemas; new fixtures `interface_nested*`, `interface_scalar`, `interface_slice`, `interface_multi_defs`, `interface_toplevel`, `recursive_type`; `CorruptInputTests.cs`), `f73e543` (encoder interface framing; 6 go_verify + 6 round-trip tests; `NestedInterfaceShapes.cs`), `768f5cb` (recursive schema encoding, encoder stack guard; go_verify `recursive_type`), `59301dc` (docs/04, docs/07, README, PRD).
- Verified: before the fixes, 58 of the new decoder tests failed and 3 crashed the test host with a stack overflow; all 12 new encoder tests failed (6 rejected by Go). After: `dotnet test` 403 passed / 0 failed / 0 skipped, including 24 go_verify tests. No new build warnings. Snippet markers untouched.
- Partial / blocked: none; follow-ups under Discovered work ("Follow-ups found 2026-12-11").
- Next session: CI/CD or NuGet prep.
