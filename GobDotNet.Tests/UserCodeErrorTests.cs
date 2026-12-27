using GobDotNet;

namespace GobDotNet.Tests;

/// <summary>
/// An exception thrown by your own code while decoding (a constructor, a property
/// setter, a codec) is a <see cref="GobDecodeException"/> naming the type and the field,
/// with the original as its <see cref="Exception.InnerException"/>, on the generated path
/// and the reflection one alike. An <see cref="EndOfStreamException"/> from such code (a
/// setter that decodes a nested gob payload, say) can never pass for the end of the
/// stream: <see cref="GobDecoder.TryDecode(out object?)"/> returns false only at a clean
/// end, and the stream goes on after the failed value.
/// </summary>
public partial class UserCodeErrorTests
{
    private static readonly GobSchema Envelope = new("Envelope", ("Seq", GobFieldType.Int), ("Payload", GobFieldType.Bytes));

    // Three envelopes; the second's payload is empty, which Gob.Decode refuses with
    // EndOfStreamException.
    private static byte[] Envelopes()
    {
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        var inner = Gob.Encode(42L);
        enc.Encode(new Dictionary<string, object?> { ["Seq"] = 1L, ["Payload"] = inner }, Envelope);
        enc.Encode(new Dictionary<string, object?> { ["Seq"] = 2L, ["Payload"] = Array.Empty<byte>() }, Envelope);
        enc.Encode(new Dictionary<string, object?> { ["Seq"] = 3L, ["Payload"] = inner }, Envelope);
        return ms.ToArray();
    }

    private static (List<long> Seen, List<Exception> Errors) DecodeAll<T>(Func<T, long> seq)
    {
        var dec = new GobDecoder(new MemoryStream(Envelopes()));
        dec.Register<T>("Envelope");
        var seen = new List<long>();
        var errors = new List<Exception>();
        for (int guard = 0; guard < 10; guard++)
        {
            try
            {
                if (!dec.TryDecode(out T value)) return (seen, errors);
                seen.Add(seq(value));
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }
        throw new InvalidOperationException("TryDecode did not reach the end of the stream");
    }

    [Fact]
    public void SetterThrowingEndOfStream_IsADecodeError_NotTheEnd_Generated()
    {
        var (seen, errors) = DecodeAll<EnvelopeGenerated>(e => e.Seq);

        Assert.Equal([1L, 3L], seen);
        var error = Assert.IsType<GobDecodeException>(Assert.Single(errors));
        Assert.IsType<EndOfStreamException>(error.InnerException);
        Assert.Contains("EnvelopeGenerated", error.Message);
        Assert.Contains("Payload", error.Message);
    }

    [Fact]
    public void SetterThrowingEndOfStream_IsADecodeError_NotTheEnd_Reflection()
    {
        var (seen, errors) = DecodeAll<EnvelopeReflected>(e => e.Seq);

        Assert.Equal([1L, 3L], seen);
        var error = Assert.IsType<GobDecodeException>(Assert.Single(errors));
        Assert.IsType<EndOfStreamException>(error.InnerException);
        Assert.Contains("Payload", error.Message);
    }

    [Fact]
    public void BothPaths_GiveTheSameMessage()
    {
        var generated = DecodeAll<EnvelopeGenerated>(e => e.Seq).Errors.Single().Message;
        var reflected = DecodeAll<EnvelopeReflected>(e => e.Seq).Errors.Single().Message;
        Assert.Equal(generated, reflected.Replace(nameof(EnvelopeReflected), nameof(EnvelopeGenerated)));
    }

    [Fact]
    public void ThrowingConstructor_IsADecodeError_OnBothPaths()
    {
        byte[] bytes = Gob.Encode(new Dictionary<string, object?> { ["Seq"] = 1L }, Envelope);
        foreach (var register in new Action<GobDecoder>[] { d => d.Register<CtorGenerated>("Envelope"), d => d.Register<CtorReflected>("Envelope") })
        {
            var dec = new GobDecoder(new MemoryStream(bytes));
            register(dec);
            var error = Assert.Throws<GobDecodeException>(() => dec.Decode());
            Assert.IsType<EndOfStreamException>(error.InnerException);
            Assert.Contains("constructor", error.Message);
        }
    }

    [Fact]
    public void ConversionErrors_AreNotWrappedAgain()
    {
        var schema = new GobSchema("Envelope", ("Seq", GobFieldType.String));
        var dec = new GobDecoder(new MemoryStream(Gob.Encode(new Dictionary<string, object?> { ["Seq"] = "x" }, schema)));
        dec.Register<EnvelopeGenerated>("Envelope");
        var error = Assert.Throws<GobDecodeException>(() => dec.Decode());
        Assert.StartsWith("Cannot set EnvelopeGenerated.Seq", error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void CodecThrowingEndOfStream_IsADecodeError()
    {
        var schema = new GobSchema("Holder", ("V", GobFieldType.Marshaler("Nested", "binary")));
        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Encode(new Dictionary<string, object?> { ["V"] = new GobEncoded("Nested", Gob.Encode(1L), "binary") }, schema);
        enc.Encode(new Dictionary<string, object?> { ["V"] = new GobEncoded("Nested", [], "binary") }, schema);
        enc.Encode(new Dictionary<string, object?> { ["V"] = new GobEncoded("Nested", Gob.Encode(3L), "binary") }, schema);

        var dec = new GobDecoder(new MemoryStream(ms.ToArray()));
        dec.RegisterCodec("Nested", new NestedCodec());
        Assert.True(dec.TryDecode(out _));
        var error = Assert.Throws<GobDecodeException>(() => dec.TryDecode(out _));
        Assert.IsType<EndOfStreamException>(error.InnerException);
        Assert.True(dec.TryDecode(out object? third));
        Assert.Equal(3L, ((GobObject)third!)["V"]);
        Assert.False(dec.TryDecode(out _));
    }

    private sealed class NestedCodec : IGobCodec<long>
    {
        public string MarshalerType => "binary";
        public long Decode(ReadOnlySpan<byte> data) => Gob.Decode<long>(data.ToArray());
        public byte[] Encode(long value) => Gob.Encode(value);
    }

    [GobStruct("Envelope")]
    public partial class EnvelopeGenerated
    {
        public long Seq { get; set; }
        [GobField(Ignore = true)] public object? Inner { get; private set; }
        public byte[] Payload { get => []; set => Inner = Gob.Decode(value); }
    }

    [GobStruct("Envelope")]
    public partial class CtorGenerated
    {
        public CtorGenerated() => throw new EndOfStreamException("from the constructor");
        public long Seq { get; set; }
    }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Envelope")]
    public class EnvelopeReflected
    {
        public long Seq { get; set; }
        [GobField(Ignore = true)] public object? Inner { get; private set; }
        public byte[] Payload { get => []; set => Inner = Gob.Decode(value); }
    }

    [GobStruct("Envelope")]
    public class CtorReflected
    {
        public CtorReflected() => throw new EndOfStreamException("from the constructor");
        public long Seq { get; set; }
    }
#pragma warning restore GOB001
}
