using System.Buffers.Binary;
using System.Runtime.ExceptionServices;
using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// Corrupt and hostile streams, built byte by byte. A decoder must reject every one
/// with <see cref="GobDecodeException"/>: not a silently wrong value, not
/// <see cref="EndOfStreamException"/> (which means a clean end between values), not a
/// runtime exception, and not an allocation sized by a count the input does not back.
/// </summary>
public class CorruptInputTests
{
    private const int StructId = 65;

    // ── Stream building ───────────────────────────────────────────────────────

    private static byte[] Message(Action<GobWriter> body)
    {
        var payload = new MemoryStream();
        body(new GobWriter(payload));
        var framed = new MemoryStream();
        var w = new GobWriter(framed);
        w.WriteUInt((ulong)payload.Length);
        w.WriteRaw(payload.ToArray());
        return framed.ToArray();
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] TypeDef(int id, WireType wt) => Message(w =>
    {
        w.WriteInt(-id);
        WireTypeEncoder.WriteWireType(w, wt);
    });

    private static WireType StructType(string name, int id, params (string Name, int Id)[] fields) =>
        new(StructT: new StructWireType(new CommonType(name, id),
            fields.Select(f => new FieldWireType(f.Name, f.Id)).ToList()));

    private static WireType SliceType(int id, int elem) =>
        new(SliceT: new SliceWireType(new CommonType("", id), elem));

    // type Pair struct { X, Y int } as type 65.
    private static byte[] PairDef() =>
        TypeDef(StructId, StructType("Pair", StructId, ("X", BootstrapTypeIds.Int), ("Y", BootstrapTypeIds.Int)));

    private static void AssertDecodeError(byte[] stream, int valuesBefore = 0)
    {
        var decoder = new GobDecoder(new MemoryStream(stream));
        for (int i = 0; i < valuesBefore; i++)
            decoder.Decode();
        Assert.Throws<GobDecodeException>(() => decoder.Decode());
    }

    /// <summary>Asserts the decode fails and allocates less than <paramref name="limit"/> bytes.</summary>
    private static void AssertDecodeErrorWithin(byte[] stream, long limit)
    {
        var decoder = new GobDecoder(new MemoryStream(stream));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<GobDecodeException>(() => decoder.Decode());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < limit, $"Decoding allocated {allocated} bytes; the limit is {limit}.");
    }

    // ── Type IDs must be int32 ────────────────────────────────────────────────

    [Fact]
    public void ValueTypeId_BeyondInt32_IsRejected()
    {
        // 2^32 + 65 truncates to 65, a defined type.
        AssertDecodeError(Concat(PairDef(), Message(w =>
        {
            w.WriteInt((1L << 32) + StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Fact]
    public void DefinitionTypeId_BeyondInt32_IsRejected()
    {
        var def = Message(w =>
        {
            w.WriteInt(-((1L << 32) + StructId));
            WireTypeEncoder.WriteWireType(w, StructType("Pair", StructId, ("X", BootstrapTypeIds.Int)));
        });
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Fact]
    public void FieldTypeId_BeyondInt32_IsRejected()
    {
        // The field's type truncates to 2 (int).
        var def = Message(w =>
        {
            w.WriteInt(-StructId);
            w.WriteUInt(3);                                  // WireType field 2: StructT
            w.WriteUInt(1); w.WriteUInt(1); w.WriteString("Bad"); w.WriteUInt(1); w.WriteInt(StructId); w.WriteUInt(0);
            w.WriteUInt(1); w.WriteUInt(1);                  // one field
            w.WriteUInt(1); w.WriteString("X");
            w.WriteUInt(1); w.WriteInt((1L << 32) + BootstrapTypeIds.Int);
            w.WriteUInt(0);
            w.WriteUInt(0);                                  // end structType
            w.WriteUInt(0);                                  // end wireType
        });
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Fact]
    public void FieldTypeId_Negative_IsRejected()
    {
        // The value leaves the bad field out, so only the definition can catch it.
        var def = TypeDef(StructId, StructType("Bad", StructId, ("X", BootstrapTypeIds.Int), ("Y", -5)));
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Fact]
    public void InterfaceConcreteTypeId_BeyondInt32_IsRejected()
    {
        // type Box struct { V any } as 66; the concrete ID truncates to 65 (Pair).
        var box = TypeDef(66, StructType("Box", 66, ("V", BootstrapTypeIds.Interface)));
        AssertDecodeError(Concat(PairDef(), box, Message(w =>
        {
            w.WriteInt(66);
            w.WriteUInt(1); w.WriteString("main.Pair");
            w.WriteInt((1L << 32) + StructId);
            w.WriteUInt(3); w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
            w.WriteUInt(0);
        })));
    }

    [Theory]
    [InlineData(70)]  // never defined
    [InlineData(0)]   // tInvalid
    [InlineData(16)]  // a bootstrap wire type, not a value type
    public void ValueTypeId_Undefined_IsRejected(int typeId)
    {
        AssertDecodeError(Message(w => { w.WriteInt(typeId); w.WriteUInt(0); w.WriteInt(1); }));
    }

    [Fact]
    public void InterfaceConcreteTypeId_Undefined_IsRejected()
    {
        var box = TypeDef(66, StructType("Box", 66, ("V", BootstrapTypeIds.Interface)));
        AssertDecodeError(Concat(box, Message(w =>
        {
            w.WriteInt(66);
            w.WriteUInt(1); w.WriteString("main.Gone");
            w.WriteInt(99); w.WriteUInt(2); w.WriteUInt(1); w.WriteUInt(0);
            w.WriteUInt(0);
        })));
    }

    [Fact]
    public void DuplicateTypeDefinition_IsRejected()
    {
        // encoding/gob: "duplicate type received".
        AssertDecodeError(Concat(PairDef(), PairDef(), Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Theory]
    [InlineData(BootstrapTypeIds.Int)]
    [InlineData(BootstrapTypeIds.WireType)]
    [InlineData(40)]
    public void DefinitionOfReservedTypeId_IsRejected(int id)
    {
        AssertDecodeError(Concat(TypeDef(id, StructType("Sneaky", id, ("X", BootstrapTypeIds.Int))),
            Message(w => { w.WriteInt(BootstrapTypeIds.Int); w.WriteUInt(0); w.WriteInt(1); })));
    }

    [Fact]
    public void ExtraDataAfterTopLevelDefinition_IsRejected()
    {
        // encoding/gob: "extra data in buffer".
        var def = Message(w =>
        {
            w.WriteInt(-StructId);
            WireTypeEncoder.WriteWireType(w, StructType("Pair", StructId, ("X", BootstrapTypeIds.Int)));
            w.WriteUInt(5);
        });
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    // ── Struct field deltas ───────────────────────────────────────────────────

    [Theory]
    [InlineData(ulong.MaxValue)]          // wraps to -1 as an int
    [InlineData((1UL << 32) + 1)]         // wraps to 1: field X
    [InlineData((ulong)int.MaxValue + 1)] // wraps to int.MinValue
    [InlineData(3UL)]                     // plainly past the last field
    public void FieldDelta_OutOfRange_IsRejected(ulong delta)
    {
        AssertDecodeError(Concat(PairDef(), Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(delta); w.WriteInt(7); w.WriteUInt(0);
        })));
    }

    [Fact]
    public void FieldDelta_OutOfRange_AfterAField_IsRejected()
    {
        AssertDecodeError(Concat(PairDef(), Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(1); w.WriteInt(7);
            w.WriteUInt(ulong.MaxValue); w.WriteInt(8);
            w.WriteUInt(0);
        })));
    }

    [Theory]
    [InlineData((1UL << 32) + 3)] // wraps to 3: field 2, StructT
    [InlineData(ulong.MaxValue)]
    [InlineData(8UL)]             // wireType has 7 fields
    public void WireTypeDelta_OutOfRange_IsRejected(ulong delta)
    {
        var def = Message(w =>
        {
            w.WriteInt(-StructId);
            w.WriteUInt(delta);
            w.WriteUInt(1); w.WriteUInt(1); w.WriteString("Pair"); w.WriteUInt(1); w.WriteInt(StructId); w.WriteUInt(0);
            w.WriteUInt(1); w.WriteUInt(0);
            w.WriteUInt(0);
            w.WriteUInt(0);
        });
        AssertDecodeError(Concat(def, Message(w => { w.WriteInt(StructId); w.WriteUInt(0); })));
    }

    // ── Untrusted lengths and counts ──────────────────────────────────────────

    [Fact]
    public void MessageLength_UnderTheCap_AllocatesOnlyWhatArrives()
    {
        // A 256 MiB message with ten bytes behind it.
        byte[] stream = Concat(LengthPrefix(1UL << 28), new byte[10]);
        AssertDecodeErrorWithin(stream, 4 << 20);
    }

    [Theory]
    [InlineData(1UL << 30)]       // the cap itself
    [InlineData(1UL << 31)]       // int.MinValue as an int
    [InlineData(1UL << 33)]       // 0 as an int
    [InlineData(ulong.MaxValue)]
    public void MessageLength_OverTheCap_IsRejected(ulong length)
    {
        AssertDecodeErrorWithin(Concat(LengthPrefix(length), new byte[10]), 1 << 20);
    }

    [Fact]
    public void EmptyMessage_IsRejected()
    {
        AssertDecodeError([0x00]);
    }

    [Theory]
    [InlineData((1UL << 32) + 3)] // truncates to 3, and "abc" follows
    [InlineData(1UL << 28)]       // within int, beyond the message
    [InlineData(ulong.MaxValue)]
    public void StringLength_BeyondMessage_IsRejected(ulong length)
    {
        AssertDecodeErrorWithin(Message(w =>
        {
            w.WriteInt(BootstrapTypeIds.String);
            w.WriteUInt(0);
            w.WriteUInt(length);
            w.WriteRaw("abc"u8);
        }), 1 << 20);
    }

    [Theory]
    [InlineData((1UL << 32) + 3)]
    [InlineData(1UL << 28)]
    public void BytesLength_BeyondMessage_IsRejected(ulong length)
    {
        AssertDecodeErrorWithin(Message(w =>
        {
            w.WriteInt(BootstrapTypeIds.Bytes);
            w.WriteUInt(0);
            w.WriteUInt(length);
            w.WriteRaw("abc"u8);
        }), 1 << 20);
    }

    [Theory]
    [InlineData(1UL << 40)]
    [InlineData(1UL << 22)]
    [InlineData(ulong.MaxValue)]
    public void SliceCount_BeyondInput_IsRejected(ulong count)
    {
        // []int with a forged count and two elements.
        var def = TypeDef(StructId, SliceType(StructId, BootstrapTypeIds.Int));
        AssertDecodeErrorWithin(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            w.WriteUInt(count); w.WriteInt(1); w.WriteInt(2);
        })), 1 << 20);
    }

    [Fact]
    public void ArrayCount_MismatchingItsType_IsRejected()
    {
        var def = TypeDef(StructId, new WireType(ArrayT: new ArrayWireType(new CommonType("", StructId), BootstrapTypeIds.Int, 3)));
        AssertDecodeErrorWithin(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            w.WriteUInt(1UL << 40); w.WriteInt(1); w.WriteInt(2); w.WriteInt(3);
        })), 1 << 20);
    }

    [Fact]
    public void ArrayCount_MatchingAHugeType_AllocatesOnlyWhatArrives()
    {
        // [1<<22]int whose value holds two elements: the length matches the type, so
        // only the bytes running out stop it, and nothing may be sized by the count.
        const int len = 1 << 22;
        var def = TypeDef(StructId, new WireType(ArrayT: new ArrayWireType(new CommonType("", StructId), BootstrapTypeIds.Int, len)));
        AssertDecodeErrorWithin(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            w.WriteUInt(len); w.WriteInt(1); w.WriteInt(2);
        })), 1 << 20);
    }

    [Theory]
    [InlineData(1UL << 40)]
    [InlineData(1UL << 22)]
    public void MapCount_BeyondInput_IsRejected(ulong count)
    {
        var def = TypeDef(StructId, new WireType(MapT: new MapWireType(new CommonType("", StructId),
            BootstrapTypeIds.String, BootstrapTypeIds.Int)));
        AssertDecodeErrorWithin(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            w.WriteUInt(count); w.WriteString("a"); w.WriteInt(1);
        })), 1 << 20);
    }

    [Fact]
    public void NestedForgedCounts_ShareOneAllocationBudget()
    {
        // type S []S, each level claiming 60,000 elements and holding one: without a
        // budget shared across levels, every level would pre-allocate its own claim.
        var def = TypeDef(StructId, SliceType(StructId, StructId));
        AssertDecodeErrorWithin(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            for (int i = 0; i < 500; i++)
                w.WriteUInt(60_000);
        })), 4 << 20);
    }

    [Fact]
    public void StructFieldCount_BeyondMessage_IsRejected()
    {
        var def = Message(w =>
        {
            w.WriteInt(-StructId);
            w.WriteUInt(3);
            w.WriteUInt(1); w.WriteUInt(1); w.WriteString("Big"); w.WriteUInt(1); w.WriteInt(StructId); w.WriteUInt(0);
            w.WriteUInt(1); w.WriteUInt(1UL << 40);
            w.WriteUInt(0);
        });
        AssertDecodeErrorWithin(Concat(def, Message(w => { w.WriteInt(StructId); w.WriteUInt(0); })), 1 << 20);
    }

    [Fact]
    public void InterfaceNameLength_OverTheLimit_IsRejected()
    {
        var box = TypeDef(66, StructType("Box", 66, ("V", BootstrapTypeIds.Interface)));
        AssertDecodeError(Concat(box, Message(w =>
        {
            w.WriteInt(66);
            w.WriteUInt(1); w.WriteString(new string('n', 1025));
            w.WriteInt(BootstrapTypeIds.Int); w.WriteUInt(2); w.WriteUInt(0); w.WriteInt(1);
            w.WriteUInt(0);
        })));
    }

    private static byte[] LengthPrefix(ulong length)
    {
        var ms = new MemoryStream();
        new GobWriter(ms).WriteUInt(length);
        return ms.ToArray();
    }

    // ── Nesting depth ─────────────────────────────────────────────────────────
    //
    // A StackOverflowException cannot be caught in .NET: it kills the process, so
    // deep nesting must be refused before the stack runs out.

    [Fact]
    public void SelfReferentialSlice_NestedDeeply_IsRejected()
    {
        // type S []S: each level costs one byte of input.
        var def = TypeDef(StructId, SliceType(StructId, StructId));
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            for (int i = 0; i < 200_000; i++)
                w.WriteUInt(1);
            w.WriteUInt(0);
        })));
    }

    [Fact]
    public void InterfaceChain_NestedDeeply_IsRejected()
    {
        // type L struct { N any }, each L's N holding another L.
        var def = TypeDef(StructId, StructType("L", StructId, ("N", BootstrapTypeIds.Interface)));
        AssertDecodeError(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            for (int i = 0; i < 100_000; i++)
            {
                w.WriteUInt(1);           // field N
                w.WriteString("L");       // concrete type name
                w.WriteInt(StructId);     // concrete type ID
                w.WriteUInt(1);           // advisory byte count
            }
            w.WriteUInt(0);
        })));
    }

    [Fact]
    public void LongChainOfTypeDefinitions_IsRejected()
    {
        // type T0 struct { X int }; type Tn struct { F Tn-1 }: reconstructing the
        // schema of the last one walks the whole chain.
        const int chain = 30_000;
        var parts = new List<byte[]> { TypeDef(100, StructType("T0", 100, ("X", BootstrapTypeIds.Int))) };
        for (int i = 1; i < chain; i++)
            parts.Add(TypeDef(100 + i, StructType("T" + i, 100 + i, ("F", 100 + i - 1))));
        parts.Add(Message(w => { w.WriteInt(100 + chain - 1); w.WriteUInt(0); }));
        AssertDecodeError(Concat(parts.ToArray()));
    }

    [Fact]
    public void ModerateNesting_Decodes()
    {
        var def = TypeDef(StructId, SliceType(StructId, StructId));
        var value = Gob.Decode(Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            for (int i = 0; i < 200; i++)
                w.WriteUInt(1);
            w.WriteUInt(0);
        })));

        int depth = 0;
        while (value is List<object?> { Count: 1 } list)
        {
            value = list[0];
            depth++;
        }
        Assert.Equal(200, depth);
    }

    [Fact]
    public void DeepNesting_OnASmallStack_IsRejectedNotFatal()
    {
        // Well under the depth limit, but more than a 256 KiB stack can take: the
        // stack check must turn it into a decode error.
        var def = TypeDef(StructId, SliceType(StructId, StructId));
        byte[] stream = Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            for (int i = 0; i < 9_000; i++)
                w.WriteUInt(1);
            w.WriteUInt(0);
        }));

        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try { Gob.Decode(stream); }
            catch (Exception ex) { caught = ex; }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        var error = Assert.IsType<GobDecodeException>(caught);
        // The message says what ran out and how to get more.
        Assert.Contains("stack ran out", error.Message);
        Assert.Contains("maxStackSize", error.Message);
    }

    private static byte[] NestedSlices(int depth) => Concat(
        TypeDef(StructId, SliceType(StructId, StructId)),
        Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            for (int i = 0; i < depth - 1; i++)
                w.WriteUInt(1);
            w.WriteUInt(0);
        }));

    [Fact]
    public void NestingAtTheDepthLimit_DecodesOnALargerStack()
    {
        // The example in docs/04-decoding.md: a 16 MiB stack reaches the limit.
        byte[] bytes = NestedSlices(GobDecoder.MaxDepth);

        object? value = null;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { value = Gob.Decode(bytes); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }, maxStackSize: 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        error?.Throw();

        int depth = 0;
        while (value is List<object?> list)
        {
            value = list.Count == 1 ? list[0] : null;
            depth++;
        }
        Assert.Equal(GobDecoder.MaxDepth, depth);
    }

    [Fact]
    public void NestingPastTheDepthLimit_IsRejectedOnAnyStack()
    {
        byte[] bytes = NestedSlices(GobDecoder.MaxDepth + 1);

        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try { Gob.Decode(bytes); }
            catch (Exception ex) { caught = ex; }
        }, maxStackSize: 16 * 1024 * 1024);
        thread.Start();
        thread.Join();
        var error = Assert.IsType<GobDecodeException>(caught);
        Assert.Contains("more than 10000 levels", error.Message);
    }

    // ── Other corrupt values ──────────────────────────────────────────────────

    [Fact]
    public void NonZeroSingletonDelta_IsRejected()
    {
        AssertDecodeError(Message(w => { w.WriteInt(BootstrapTypeIds.Int); w.WriteUInt(1); w.WriteInt(5); }));
    }

    private static byte[] TopLevelTime(byte[] blob)
    {
        var def = TypeDef(StructId, new WireType(GobEncoderT: new MarshalerWireType(new CommonType("Time", StructId))));
        return Concat(def, Message(w =>
        {
            w.WriteInt(StructId);
            w.WriteUInt(0);
            w.WriteBytes(blob);
        }));
    }

    [Fact]
    public void CodecRejectingTheBytes_IsADecodeError()
    {
        // A time.Time blob one byte short: Go's UnmarshalBinary rejects it too.
        var blob = new byte[14];
        blob[0] = 1;
        var decoder = new GobDecoder(new MemoryStream(TopLevelTime(blob)), DefaultCodecs.All);
        var ex = Assert.Throws<GobDecodeException>(() => decoder.Decode());
        Assert.Contains("15 bytes, not 14", ex.Message);
    }

    [Fact]
    public void CodecUnableToRepresentTheValue_DecodesAsGobEncoded()
    {
        // A well-formed time.Time whose seconds DateTimeOffset cannot represent comes
        // back as the bytes Go sent, not as an error.
        var blob = new byte[15];
        blob[0] = 1;
        BinaryPrimitives.WriteInt64BigEndian(blob.AsSpan(1), long.MaxValue);
        BinaryPrimitives.WriteInt16BigEndian(blob.AsSpan(13), -1);
        var decoder = new GobDecoder(new MemoryStream(TopLevelTime(blob)), DefaultCodecs.All);
        var encoded = Assert.IsType<GobEncoded>(decoder.Decode());
        Assert.Equal("Time", encoded.TypeName);
        Assert.Equal("gob", encoded.Kind);
        Assert.Equal(blob, encoded.Data);
    }

    // ── Truncation ────────────────────────────────────────────────────────────

    public static TheoryData<string> TruncationFixtures() =>
    [
        "multi_message", "struct_nested", "map_string_int", "nested_slice_of_structs",
        "interface_value", "interface_nested", "interface_nested_3level",
        "interface_nested_collections", "interface_scalar", "interface_slice",
        "interface_multi_defs", "interface_toplevel", "recursive_type", "scalar_time",
    ];

    [Theory]
    [MemberData(nameof(TruncationFixtures))]
    public void StreamCutAtAnyByte_EndsCleanlyOnlyBetweenValues(string fixture)
    {
        byte[] full = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".gob"));

        // Where each value ends in the full stream: the only clean places to stop.
        var boundaries = new List<long> { 0 };
        var whole = new MemoryStream(full);
        var reference = new GobDecoder(whole);
        while (reference.TryDecode(out _))
            boundaries.Add(whole.Position);
        Assert.Equal(full.Length, boundaries[^1]);

        for (int cut = 0; cut < full.Length; cut++)
        {
            var decoder = new GobDecoder(new MemoryStream(full[..cut]));
            int complete = boundaries.Count(b => b > 0 && b <= cut);
            for (int i = 0; i < complete; i++)
                decoder.Decode();

            if (boundaries.Contains(cut))
                Assert.Throws<EndOfStreamException>(() => decoder.Decode());
            else
            {
                var ex = Record.Exception(() => decoder.Decode());
                Assert.True(ex is GobDecodeException,
                    $"Cut at byte {cut} of {full.Length}: expected GobDecodeException, got {ex?.GetType().Name ?? "a value"}.");
            }
        }
    }
}

/// <summary>
/// A framing error (a length prefix of more than 8 bytes, a length at or past the
/// message limit, or a stream that ends inside a length prefix or a message body) leaves
/// the decoder no way to find the next message, so it is fatal and sticky: every later
/// <c>Decode</c> or <c>TryDecode</c> throws, saying so, and none reports a clean end. An
/// error inside a well-framed message is not: the next message decodes.
/// </summary>
public class FramingErrorTests
{
    private static byte[] GoodValue() => Gob.Encode(42L);

    public static TheoryData<string, byte[]> BadFrames => new()
    {
        { "a 9-byte length prefix", [0xF7, 1, 2, 3, 4, 5, 6, 7, 8, 9] },
        { "a length at the limit", [0xFC, 0x40, 0x00, 0x00, 0x00, 0x00] },
        { "a stream ending inside a length prefix", [0xFE, 0x01] },
        { "a stream ending inside a message body", [0x0A, 0x04, 0x00] },
    };

    [Theory]
    [MemberData(nameof(BadFrames))]
    public void FramingError_IsFatalAndSticky(string what, byte[] bad)
    {
        _ = what;
        byte[] stream = [.. GoodValue(), .. bad, .. GoodValue()];
        var dec = new GobDecoder(new MemoryStream(stream));

        Assert.Equal(42L, dec.Decode());
        var first = Assert.Throws<GobDecodeException>(() => dec.Decode());
        for (int i = 0; i < 3; i++)
        {
            var again = Assert.Throws<GobDecodeException>(() => dec.TryDecode(out _));
            Assert.StartsWith("Gob stream unusable after an earlier framing error: ", again.Message);
            Assert.Contains(first.Message, again.Message);
            Assert.Same(first, again.InnerException);
            Assert.Throws<GobDecodeException>(() => dec.Decode());
            Assert.Throws<GobDecodeException>(() => dec.TryDecode(out long _));
        }
    }

    [Fact]
    public void ErrorInsideAWellFramedMessage_IsNotSticky()
    {
        // A message whose type ID was never defined, between two good values.
        byte[] stream = [.. GoodValue(), 0x02, 0xFF, 0x00 , .. GoodValue()];
        var dec = new GobDecoder(new MemoryStream(stream));

        Assert.Equal(42L, dec.Decode());
        Assert.Throws<GobDecodeException>(() => dec.Decode());
        Assert.True(dec.TryDecode(out object? third));
        Assert.Equal(42L, third);
        Assert.False(dec.TryDecode(out _));
    }
}
