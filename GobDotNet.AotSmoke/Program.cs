using GobDotNet;
using GobDotNet.AotSmoke;

// Every check round-trips a value through the encoder and decoder of a NativeAOT or
// trimmed app, where GobDotNet reads and creates [GobStruct] types only through their
// source-generated accessors. Exit code 0 when every check passes. Given a testdata
// directory and an output directory, it also decodes Go's fixtures into generated
// types and writes them back, for go_verify to read.
var failures = new List<string>();

void Check(string name, Func<bool> check)
{
    try
    {
        if (check()) Console.WriteLine($"ok    {name}");
        else failures.Add(name);
    }
    catch (Exception ex)
    {
        failures.Add($"{name}: {ex.GetType().Name}: {ex.Message}");
    }
    if (failures.Count > 0 && failures[^1].StartsWith(name)) Console.WriteLine($"FAIL  {failures[^1]}");
}

T RoundTrip<T>(T value, string goName, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
{
    var bytes = Gob.Encode(value!, codecs);
    var dec = new GobDecoder(new MemoryStream(bytes), codecs);
    dec.Register<T>(goName);
    return dec.Decode<T>();
}

Check("generated class", () => RoundTrip(new Point { X = 3, Y = 4 }, "Point") is { X: 3, Y: 4 });

Check("Decode<T> into a generated class with no Register", () =>
    Gob.Decode<Point>(Gob.Encode(new Point { X = 3, Y = 4 })) is { X: 3, Y: 4 }
    && Gob.Decode<Pair>(Gob.Encode(new Pair(7, "seven"))) == new Pair(7, "seven"));

Check("generated classes in a List and a Dictionary", () =>
{
    var shape = new Shape { Name = "tri", Points = [new() { X = 1 }, new() { Y = 2 }], ByName = new() { ["apex"] = new() { X = 5, Y = 6 } } };
    var back = RoundTrip(shape, "Shape");
    return back.Name == "tri" && back.Points.Count == 2 && back.Points[0].X == 1 && back.Points[1].Y == 2
        && back.ByName["apex"] is { X: 5, Y: 6 };
});

Check("recursive Node", () =>
{
    var back = RoundTrip(new Node { Val = 1, Next = new Node { Val = 2, Next = new Node { Val = 3 } } }, "Node");
    return back.Val == 1 && back.Next?.Val == 2 && back.Next.Next?.Val == 3 && back.Next.Next.Next is null;
});

Check("positional record", () => RoundTrip(new MixedStruct("Ada", 36, 9.5, true), "MixedStruct") == new MixedStruct("Ada", 36, 9.5, true));

Check("record struct", () => RoundTrip(new Pair(7, "seven"), "Pair") == new Pair(7, "seven"));

Check("init-only properties", () =>
{
    var back = RoundTrip(new NestedStruct { Label = "here", Origin = new Point { X = 1, Y = 2 } }, "NestedStruct");
    return back.Label == "here" && back.Origin is { X: 1, Y: 2 };
});

Check("init-only property missing from the stream keeps its initializer", () =>
{
    var bytes = Gob.Encode(new Dictionary<string, object?> { ["Label"] = "x" }, new GobSchema("NestedStruct", ("Label", GobFieldType.String)));
    var dec = new GobDecoder(new MemoryStream(bytes));
    dec.Register<NestedStruct>("NestedStruct");
    return dec.Decode<NestedStruct>() is { Label: "x", Origin: { X: -1, Y: -1 } };
});

Check("DateTimeOffset and Guid with DefaultCodecs", () =>
{
    var ev = new Event { Name = "launch", At = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), ID = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8") };
    var back = RoundTrip(ev, "Event", DefaultCodecs.All);
    return back.Name == ev.Name && back.At == ev.At && back.ID == ev.ID;
});

Check("conversions: integer widths, float, Duration, bytes, lists, arrays, maps", () =>
{
    var value = new Widths { I16 = -300, U8 = 200, F32 = 1.5f, D = TimeSpan.FromSeconds(3), Raw = [1, 2], L = [1, 2], A = [3], M = new() { ["m"] = [4] } };
    var back = RoundTrip(value, "Widths");
    return back.I16 == -300 && back.U8 == 200 && back.F32 == 1.5f && back.D == TimeSpan.FromSeconds(3)
        && back.Raw!.SequenceEqual(value.Raw) && back.L!.SequenceEqual(value.L) && back.A!.SequenceEqual(value.A)
        && back.M!["m"].SequenceEqual(value.M["m"]);
});

Check("GobObject", () =>
{
    var schema = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
    var back = Gob.Decode<GobObject>(Gob.Encode(new GobObject("Point", schema, [new("X", 3L), new("Y", 4L)])));
    return back.GobType == "Point" && (long)back["X"]! == 3 && (long)back["Y"]! == 4;
});

Check("GobInterface", () =>
{
    var value = new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
        new Dictionary<string, long> { ["a"] = 1 });
    var back = Gob.Decode<GobInterface>(Gob.Encode(value), wrapInterfaces: true);
    return back.GoName == "map[string]int" && ((Dictionary<object, object?>)back.Value!)["a"] is 1L;
});

Check("a [GobStruct] class that is not partial throws, naming the fix", () =>
{
    try
    {
        Gob.Encode(new NotPartial { X = 1 });
        return false;
    }
    catch (GobEncodeException ex)
    {
        return ex.Message.Contains("NotPartial") && ex.Message.Contains("Declare it partial");
    }
});

Check("decoding into a [GobStruct] class that is not partial throws", () =>
{
    var bytes = Gob.Encode(new Point { X = 1 });
    var dec = new GobDecoder(new MemoryStream(bytes));
    dec.Register<NotPartial>("Point");
    try
    {
        dec.Decode();
        return false;
    }
    catch (GobDecodeException ex)
    {
        return ex.Message.Contains("NotPartial") && ex.Message.Contains("Declare it partial");
    }
});

if (args.Length == 2)
{
    // Go's fixtures, decoded into generated types and written back for go_verify.
    Directory.CreateDirectory(args[1]);
    void Reencode(string fixture, Func<byte[], byte[]> reencode) => Check($"Go fixture {fixture}", () =>
    {
        File.WriteAllBytes(Path.Combine(args[1], fixture + ".gob"), reencode(File.ReadAllBytes(Path.Combine(args[0], fixture + ".gob"))));
        return true;
    });
    T Decode<T>(byte[] data, string goName, IReadOnlyDictionary<string, IGobCodec>? codecs = null)
    {
        var dec = new GobDecoder(new MemoryStream(data), codecs);
        dec.Register<T>(goName);
        return dec.Decode<T>();
    }

    // Two of them with no Register call: Decode<T> creates the top-level struct as T.
    Reencode("struct_simple", data => Gob.Encode(Gob.Decode<Point>(data)));
    Reencode("struct_mixed", data => Gob.Encode(Decode<MixedStruct>(data, "MixedStruct")));
    Reencode("struct_nested", data => Gob.Encode(Gob.Decode<NestedStruct>(data)));
    Reencode("recursive_type", data => Gob.Encode(Decode<Node>(data, "Node")));
    Reencode("struct_event", data => Gob.Encode(Decode<Event>(data, "Event", DefaultCodecs.All), DefaultCodecs.All));
    Reencode("nested_slice_of_structs", data =>
    {
        var dec = new GobDecoder(new MemoryStream(data));
        dec.Register<Point>("Point");
        return Gob.Encode(((List<object?>)dec.Decode()!).Cast<Point>().ToList());
    });
}

Console.WriteLine(failures.Count == 0 ? "all checks passed" : $"{failures.Count} checks failed");
return failures.Count == 0 ? 0 : 1;
