using System.Diagnostics;
using System.Text.Json;
using GobDotNet;
using static GobDotNet.Tests.NestedInterfaceShapes;

namespace GobDotNet.Tests;

/// <summary>
/// Layer 4: C# encode → Go decode cross-validation.
/// Each test encodes a value in C# and pipes it to go_verify for Go to decode.
/// Tests are skipped (not failed) when Go is not on PATH.
/// </summary>
[Trait("Category", "GoVerify")]
public class GoVerifyTests
{
    private static string? _projectRoot;

    private static string ProjectRoot
    {
        get
        {
            if (_projectRoot != null) return _projectRoot;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "go.mod")))
                    return _projectRoot = dir.FullName;
                dir = dir.Parent;
            }
            throw new InvalidOperationException("Could not find go.mod in parent directories.");
        }
    }

    internal static bool GoAvailable()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("go", "version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false
            });
            p?.WaitForExit(5000);
            return p?.ExitCode == 0;
        }
        catch { return false; }
    }

    internal static JsonElement RunGoVerify(string testName, byte[] gobBytes)
    {
        var psi = new ProcessStartInfo("go", "run ./go_verify " + testName)
        {
            WorkingDirectory = ProjectRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        var p = Process.Start(psi)!;
        p.StandardInput.BaseStream.Write(gobBytes, 0, gobBytes.Length);
        p.StandardInput.Close();
        string output = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();

        if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            throw new Exception($"go_verify failed (exit {p.ExitCode}): {stderr}\nstdout: {output}");

        var doc = JsonDocument.Parse(output).RootElement;
        if (!doc.GetProperty("ok").GetBoolean())
            throw new Exception($"go_verify returned error: {doc.GetProperty("error").GetString()}");

        return doc.GetProperty("value");
    }

    // ── Scalar tests ────────────────────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_Int_Positive()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_int_positive", Gob.Encode(42L));
        Assert.Equal(42, value.GetInt64());
    }

    [SkippableFact]
    public void GoVerify_Int_Negative()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_int_negative", Gob.Encode(-42L));
        Assert.Equal(-42, value.GetInt64());
    }

    [SkippableFact]
    public void GoVerify_Int_Zero()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_int_zero", Gob.Encode(0L));
        Assert.Equal(0, value.GetInt64());
    }

    [SkippableFact]
    public void GoVerify_Bool_True()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_bool_true", Gob.Encode(true));
        Assert.True(value.GetBoolean());
    }

    [SkippableFact]
    public void GoVerify_Bool_False()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_bool_false", Gob.Encode(false));
        Assert.False(value.GetBoolean());
    }

    [SkippableFact]
    public void GoVerify_String()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_string", Gob.Encode("hello"));
        Assert.Equal("hello", value.GetString());
    }

    [SkippableFact]
    public void GoVerify_String_Empty()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var value = RunGoVerify("scalar_string_empty", Gob.Encode(""));
        Assert.Equal("", value.GetString());
    }

    // ── Struct tests ─────────────────────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_Struct_Simple()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var schema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var encoded = Gob.Encode(
            new Dictionary<string, object?> { ["X"] = 1L, ["Y"] = 2L }, schema);

        var value = RunGoVerify("struct_simple", encoded);
        Assert.Equal(1, value.GetProperty("X").GetInt64());
        Assert.Equal(2, value.GetProperty("Y").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_Struct_ZeroFields()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var schema = new GobSchema("PartialStruct",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Int),
            ("Extra", GobFieldType.Float));
        var encoded = Gob.Encode(
            new Dictionary<string, object?> { ["Name"] = "hi", ["Value"] = 0L, ["Extra"] = 0.0 },
            schema);

        var value = RunGoVerify("struct_zero_fields", encoded);
        Assert.Equal("hi", value.GetProperty("Name").GetString());
        Assert.Equal(0, value.GetProperty("Value").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_Struct_Mixed()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var schema = new GobSchema("MixedStruct",
            ("Name", GobFieldType.String),
            ("Age", GobFieldType.Int),
            ("Score", GobFieldType.Float),
            ("Active", GobFieldType.Bool));
        var encoded = Gob.Encode(new Dictionary<string, object?>
        {
            ["Name"] = "Bob",
            ["Age"] = 25L,
            ["Score"] = 8.0,
            ["Active"] = true
        }, schema);

        var value = RunGoVerify("struct_mixed", encoded);
        Assert.Equal("Bob", value.GetProperty("Name").GetString());
        Assert.Equal(25, value.GetProperty("Age").GetInt64());
        Assert.Equal(true, value.GetProperty("Active").GetBoolean());
    }

    [SkippableFact]
    public void GoVerify_Struct_Nested()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var outerSchema = new GobSchema("NestedStruct",
            ("Label", GobFieldType.String),
            ("Origin", GobFieldType.StructOf(pointSchema)));
        var encoded = Gob.Encode(new Dictionary<string, object?>
        {
            ["Label"] = "home",
            ["Origin"] = new Dictionary<string, object?> { ["X"] = 3L, ["Y"] = 4L }
        }, outerSchema);

        var value = RunGoVerify("struct_nested", encoded);
        Assert.Equal("home", value.GetProperty("Label").GetString());
        Assert.Equal(3, value.GetProperty("Origin").GetProperty("X").GetInt64());
        Assert.Equal(4, value.GetProperty("Origin").GetProperty("Y").GetInt64());
    }

    // ── Collection tests ─────────────────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_SliceInt()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var encoded = Gob.Encode(new List<long> { 1L, 2L, 3L });
        var value = RunGoVerify("slice_int", encoded);
        Assert.Equal(JsonValueKind.Array, value.ValueKind);
        Assert.Equal(3, value.GetArrayLength());
        Assert.Equal(1, value[0].GetInt64());
        Assert.Equal(2, value[1].GetInt64());
        Assert.Equal(3, value[2].GetInt64());
    }

    [SkippableFact]
    public void GoVerify_SliceEmpty()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var encoded = Gob.Encode(new List<long>());
        var value = RunGoVerify("slice_empty", encoded);
        Assert.Equal(JsonValueKind.Array, value.ValueKind);
        Assert.Equal(0, value.GetArrayLength());
    }

    [SkippableFact]
    public void GoVerify_SliceString()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var encoded = Gob.Encode(new List<string> { "hello", "world" });
        var value = RunGoVerify("slice_string", encoded);
        Assert.Equal(JsonValueKind.Array, value.ValueKind);
        Assert.Equal("hello", value[0].GetString());
        Assert.Equal("world", value[1].GetString());
    }

    // ── Codec tests ──────────────────────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_Time_UTC()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var dto = new DateTimeOffset(2009, 11, 10, 23, 0, 0, TimeSpan.Zero);
        var encoded = Gob.Encode(dto, DefaultCodecs.All);
        var value = RunGoVerify("scalar_time", encoded);
        Assert.Equal(1257894000L, value.GetProperty("unix").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_UUID()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");
        var guid = Guid.Parse("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var encoded = Gob.Encode(guid, DefaultCodecs.All);
        var value = RunGoVerify("scalar_uuid", encoded);
        Assert.Equal("6ba7b810-9dad-11d1-80b4-00c04fd430c8", value.GetString());
    }

    [SkippableFact]
    public void GoVerify_Interface_Value()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go uses "main.Point" as the concrete type name for interface values.
        // The GobObject.GobType is used as the interface type name string in the wire format.
        var pointSchema = new GobSchema("Point",
            ("X", GobFieldType.Int),
            ("Y", GobFieldType.Int));
        var containerSchema = new GobSchema("Container",
            ("Name", GobFieldType.String),
            ("Value", GobFieldType.Interface));

        var pointValue = new GobObject("main.Point", pointSchema,
        [
            new KeyValuePair<string, object?>("X", 5L),
            new KeyValuePair<string, object?>("Y", 10L)
        ]);

        var ms = new MemoryStream();
        var enc = new GobEncoder(ms);
        enc.Encode(new Dictionary<string, object?>
        {
            ["Name"] = "test",
            ["Value"] = pointValue
        }, containerSchema);

        var value = RunGoVerify("interface_value", ms.ToArray());
        Assert.Equal("test", value.GetProperty("Name").GetString());
        var pointJson = value.GetProperty("Value");
        Assert.Equal(5, pointJson.GetProperty("X").GetInt64());
        Assert.Equal(10, pointJson.GetProperty("Y").GetInt64());
    }

    // ── Nested interfaces ───────────────────────────────────────────────────
    //
    // An interface whose concrete type is new carries that type's definition
    // mid-value. go_verify reports each value with its dynamic Go types.

    private static void AssertLeaf(JsonElement e, long x)
    {
        Assert.Equal("Leaf", e.GetProperty("gob_type").GetString());
        Assert.Equal(x, e.GetProperty("X").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_NestedInterface_TwoLevels()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = EncodeAll(Outer(Inner(Leaf(1)), "a"), Outer(Inner(Leaf(2)), "b"), Outer(null, "c"));

        var values = RunGoVerify("interface_nested", data).EnumerateArray().ToList();
        Assert.Equal(3, values.Count);
        for (int i = 0; i < 2; i++)
        {
            var inner = values[i].GetProperty("I");
            Assert.Equal("Inner", inner.GetProperty("gob_type").GetString());
            AssertLeaf(inner.GetProperty("J"), i + 1);
        }
        Assert.Equal(new[] { "a", "b", "c" }, values.Select(v => v.GetProperty("Tail").GetString()));
        Assert.Equal(JsonValueKind.Null, values[2].GetProperty("I").ValueKind);
    }

    [SkippableFact]
    public void GoVerify_NestedInterface_ThreeLevels()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = EncodeAll(Outer(Mid(Inner(Leaf(5))), "x"), Outer(Mid(Inner(Leaf(6))), "y"));

        var values = RunGoVerify("interface_nested", data).EnumerateArray().ToList();
        Assert.Equal(2, values.Count);
        for (int i = 0; i < 2; i++)
        {
            var mid = values[i].GetProperty("I");
            Assert.Equal("Mid", mid.GetProperty("gob_type").GetString());
            var inner = mid.GetProperty("K");
            Assert.Equal("Inner", inner.GetProperty("gob_type").GetString());
            AssertLeaf(inner.GetProperty("J"), 5 + i);
        }
        Assert.Equal("y", values[1].GetProperty("Tail").GetString());
    }

    [SkippableFact]
    public void GoVerify_NestedInterface_HoldingSliceAndMapOfInterfaces()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = EncodeAll(Outer(Bag(10), "first"), Outer(Bag(20), "second"));

        var values = RunGoVerify("interface_nested", data).EnumerateArray().ToList();
        Assert.Equal(2, values.Count);
        for (int i = 0; i < 2; i++)
        {
            long n = 10 * (i + 1);
            var bag = values[i].GetProperty("I");
            Assert.Equal("Bag", bag.GetProperty("gob_type").GetString());
            var items = bag.GetProperty("Items").EnumerateArray().ToList();
            Assert.Equal(2, items.Count);
            AssertLeaf(items[0], n);
            Assert.Equal("Inner", items[1].GetProperty("gob_type").GetString());
            AssertLeaf(items[1].GetProperty("J"), n + 1);
            AssertLeaf(bag.GetProperty("Index").GetProperty("k"), n + 3);
        }
        Assert.Equal("second", values[1].GetProperty("Tail").GetString());
    }

    [SkippableFact]
    public void GoVerify_TopLevelSliceOfInterfaces()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = Gob.Encode(new List<object> { Leaf(1), Leaf(2), Inner(Leaf(3)) });

        var items = RunGoVerify("interface_slice", data).EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        AssertLeaf(items[0], 1);
        AssertLeaf(items[1], 2);
        AssertLeaf(items[2].GetProperty("J"), 3);
    }

    [SkippableFact]
    public void GoVerify_TypeSentAtTopLevel_ThenInAnInterface()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Point's definition goes out with the first value; the interface in the
        // second must refer to it rather than define it again.
        var pointSchema = new GobSchema("Point", ("X", GobFieldType.Int), ("Y", GobFieldType.Int));
        var containerSchema = new GobSchema("Container",
            ("Name", GobFieldType.String), ("Value", GobFieldType.Interface));
        var data = EncodeAll(
            new GobObject("main.Point", pointSchema, [new("X", 1L), new("Y", 2L)]),
            new GobObject("main.Container", containerSchema,
            [
                new("Name", "n"),
                new("Value", new GobObject("main.Point", pointSchema, [new("X", 3L), new("Y", 4L)])),
            ]));

        var values = RunGoVerify("point_then_interface", data).EnumerateArray().ToList();
        Assert.Equal(1, values[0].GetProperty("X").GetInt64());
        Assert.Equal("n", values[1].GetProperty("Name").GetString());
        var point = values[1].GetProperty("Value");
        Assert.Equal("Point", point.GetProperty("gob_type").GetString());
        Assert.Equal(4, point.GetProperty("Y").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_InterfaceInsideNestedStruct_KeepsLaterFields()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = EncodeAll(Wrapper(Outer(Inner(Leaf(7)), "in"), "after"));

        var w = RunGoVerify("wrapper", data);
        var outer = w.GetProperty("In");
        AssertLeaf(outer.GetProperty("I").GetProperty("J"), 7);
        Assert.Equal("in", outer.GetProperty("Tail").GetString());
        Assert.Equal("after", w.GetProperty("After").GetString());
    }

    [SkippableFact]
    public void GoVerify_RecursiveClass_LinkedList()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // A [GobStruct] class with a property of its own type, by both schema paths.
        foreach (var data in new[]
        {
            Gob.Encode(RecursiveSchemaTests.GenList(1, 2, 3)),
            Gob.Encode(RecursiveSchemaTests.ReflList(1, 2, 3)),
        })
        {
            var value = RunGoVerify("recursive_type", data);
            var vals = new List<long>();
            for (var n = value; n.ValueKind != JsonValueKind.Null; n = n.GetProperty("Next"))
                vals.Add(n.GetProperty("Val").GetInt64());
            Assert.Equal(new long[] { 1, 2, 3 }, vals);
        }
    }

    [SkippableFact]
    public void GoVerify_MutuallyRecursiveClasses()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        foreach (var data in new[]
        {
            Gob.Encode(RecursiveSchemaTests.GenPingPong()),
            Gob.Encode(RecursiveSchemaTests.ReflPingPong()),
        })
        {
            var ping = RunGoVerify("mutual_recursion", data);
            var pong = ping.GetProperty("Pong");
            var inner = pong.GetProperty("Ping");
            Assert.Equal(1, ping.GetProperty("N").GetInt64());
            Assert.Equal("Pong", pong.GetProperty("gob_type").GetString());
            Assert.Equal(2, pong.GetProperty("M").GetInt64());
            Assert.Equal(3, inner.GetProperty("N").GetInt64());
            Assert.Equal(JsonValueKind.Null, inner.GetProperty("Pong").ValueKind);
        }
    }

    // ── Nil interface map keys ──────────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_GobNilMapKey_IsANilInterfaceKeyInGo()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var data = Gob.Encode(new Dictionary<object, long> { [GobNil.Value] = 1, [GobNilTests.Point(1, 2)] = 2 });

        var map = RunGoVerify("map_nil_key", data);
        Assert.Equal(1, map.GetProperty("<nil>").GetInt64());
        Assert.Equal(2, map.GetProperty("{1 2}").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_NilAndStringMapKeys()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // map[any]int{nil: 1, "a": 2}, and the fixture Go wrote, decoded and re-encoded.
        var data = Gob.Encode(new Dictionary<object, long>
        {
            [GobNil.Value] = 1,
            [new GobInterface("string", GobFieldType.String, "a")] = 2,
        });
        var map = RunGoVerify("map_nil_key", data);
        Assert.Equal(1, map.GetProperty("<nil>").GetInt64());
        Assert.Equal(2, map.GetProperty("a").GetInt64());

        var decoded = Gob.Decode<Dictionary<object, object?>>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "map_nil_key.gob")));
        var again = decoded.ToDictionary(
            kv => kv.Key is string s ? new GobInterface("string", GobFieldType.String, s) : kv.Key,
            kv => (long)kv.Value!);
        map = RunGoVerify("map_nil_key", Gob.Encode(again));
        Assert.Equal(1, map.GetProperty("<nil>").GetInt64());
        Assert.Equal(2, map.GetProperty("a").GetInt64());
    }

    // ── Non-struct interface values ──────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_GobInterface_EveryKindOfConcreteType()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var point = GobInterfaceTests.PointSchema;
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        // A top-level []any of interface values, then top-level interface values.
        enc.Encode(new List<object?>
        {
            new GobInterface("int", GobFieldType.Int, 42L),
            new GobInterface("string", GobFieldType.String, "hi"),
            new GobInterface("float64", GobFieldType.Float, 3.0),
            new GobInterface("bool", GobFieldType.Bool, true),
            new GobInterface("[]int", GobFieldType.SliceOf(GobFieldType.Int), new long[] { 1, 2, 3 }),
            new GobInterface("[]string", GobFieldType.SliceOf(GobFieldType.String), new[] { "a", "b" }),
            new GobInterface("[]uint8", GobFieldType.Bytes, new byte[] { 0xca, 0xfe }),
            new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
                new Dictionary<string, long> { ["x"] = 1 }),
            new GobObject("main.Point", point, [new("X", 1L), new("Y", 2L)]),
            new GobInterface("main.Point", GobFieldType.StructOf(point), new Dictionary<string, object?> { ["X"] = 3L }),
            new GobInterface("[]interface {}", GobFieldType.SliceOf(GobFieldType.Interface), new object?[]
            {
                new GobInterface("int", GobFieldType.Int, 7L),
                new GobInterface("[]interface {}", GobFieldType.SliceOf(GobFieldType.Interface), new object?[]
                {
                    new GobInterface("string", GobFieldType.String, "deep"),
                }),
            }),
        });
        enc.Encode(new GobInterface("int", GobFieldType.Int, 5L));
        enc.Encode(new GobInterface("map[string]int", GobFieldType.MapOf(GobFieldType.String, GobFieldType.Int),
            new Dictionary<string, long> { ["top"] = 9 }));
        enc.Encode(new GobInterface("main.Point", GobFieldType.StructOf(point), new Dictionary<string, object?> { ["Y"] = 4L }));

        var result = RunGoVerify("interface_values", stream.ToArray());

        var expected = """
            [
              {"type":"int","value":42},
              {"type":"string","value":"hi"},
              {"type":"float64","value":3},
              {"type":"bool","value":true},
              {"type":"[]int","value":[1,2,3]},
              {"type":"[]string","value":["a","b"]},
              {"type":"[]uint8","value":[202,254]},
              {"type":"map[string]int","value":{"x":1}},
              {"type":"main.Point","value":{"X":1,"Y":2,"gob_type":"Point"}},
              {"type":"main.Point","value":{"X":3,"Y":0,"gob_type":"Point"}},
              {"type":"[]interface {}","value":[7,["deep"]]},
              {"type":"int","value":5},
              {"type":"map[string]int","value":{"top":9}},
              {"type":"main.Point","value":{"X":0,"Y":4,"gob_type":"Point"}}
            ]
            """;
        AssertSameJson(Normalize(JsonDocument.Parse(expected).RootElement), Normalize(result));
    }

    // ── Interface names: decoded from Go, re-encoded ─────────────────────────

    [SkippableTheory]
    [InlineData("interface_point_slice")]
    [InlineData("interface_pointer_name")]
    public void GoVerify_StructsFromInterfaces_ReencodeUnderTheirGoNames(string fixture)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's []any{Point{...}}, sent as "main.Point" (gob.Register(Point{})) or as
        // "*main.Point" (gob.Register(&Point{})), decoded and encoded again: each
        // GobObject goes back under the name it came with.
        var points = Gob.Decode<List<object?>>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".gob")));

        var result = RunGoVerify(fixture, Gob.Encode(points));

        var sidecar = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".json"))).RootElement;
        var names = sidecar.GetProperty("go_names").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Equal(names, result.EnumerateArray().Select(e => e.GetProperty("type").GetString()).ToList());
        Assert.Equal(sidecar.GetProperty("value").GetArrayLength(), result.GetArrayLength());
        for (int i = 0; i < names.Count; i++)
            AssertSameJson(Normalize(sidecar.GetProperty("value")[i]), Normalize(result[i].GetProperty("value")));
    }

    [SkippableFact]
    public void GoVerify_GobStructInAnInterface_UnderTheRegisteredName()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // A [GobStruct("Point")] class goes into an interface under the name given to
        // Register; without it, Go has no "Point" registered and refuses the stream.
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Register("main.Point", GobSchema.For<RegisteredPoint>());
        enc.Encode(new List<object?> { new RegisteredPoint { X = 7, Y = 8 } });

        var result = RunGoVerify("interface_point_slice", stream.ToArray());

        var only = Assert.Single(result.EnumerateArray());
        Assert.Equal("main.Point", only.GetProperty("type").GetString());
        Assert.Equal(7, only.GetProperty("value").GetProperty("X").GetInt64());

        var unregistered = Assert.Throws<Exception>(() =>
            RunGoVerify("interface_point_slice", Gob.Encode(new List<object?> { new RegisteredPoint { X = 7 } })));
        Assert.Contains("name not registered for interface: \"Point\"", unregistered.Message);
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoVerify_UnnamedMarshalers_DecodedAndReencoded(bool codecs)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Marshaler values Go sent without a type name stay GobEncoded, with or
        // without codecs, and go back as they came.
        var codecSet = codecs ? DefaultCodecs.All : null;
        var value = Gob.Decode<GobObject>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "unnamed_marshalers.gob")), codecSet);

        var result = RunGoVerify("unnamed_marshalers", Gob.Encode<object>(value, codecSet));

        AssertSameJson(Normalize(MarshalerTests.Sidecar("unnamed_marshalers")), Normalize(result));
    }

    // ── Struct types Go sends unnamed ────────────────────────────────────────

    [SkippableFact]
    public void GoVerify_UnnamedStructTypes_DecodedAndReencoded()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's TwoMaps{MA map[string]A2; MB map[string]B2} sends A2 and B2 with an
        // empty name; re-encoded, each keeps a type ID of its own.
        var value = Gob.Decode<GobObject>(Fixture("unnamed_struct_types"));

        var result = RunGoVerify("unnamed_struct_types", Gob.Encode<object>(value));

        AssertSameJson(Normalize(SidecarValue("unnamed_struct_types")), Normalize(result));
    }

    // ── Array fields ─────────────────────────────────────────────────────────

    [SkippableTheory]
    [InlineData("array_pointer_nil")]
    [InlineData("array_pointer_zero")]
    [InlineData("array_value_zero")]
    [InlineData("array_field")]
    public void GoVerify_ArrayFields_DecodedAndReencoded(string fixture)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // An absent *[3]int (null) goes back absent, and Go reads a nil pointer; a
        // sent array, zero or not, goes back with its three elements, with no schema
        // given: the decoded struct's schema says ArrayOf.
        var value = Gob.Decode<GobObject>(Fixture(fixture));

        var result = RunGoVerify(fixture, Gob.Encode<object>(value));

        AssertSameJson(Normalize(SidecarValue(fixture)), Normalize(result));
    }

    // ── Top-level values with their Go type ─────────────────────────────────

    [SkippableTheory]
    [MemberData(nameof(TypedEncodeTests.GoCollections), MemberType = typeof(TypedEncodeTests))]
    public void GoVerify_TopLevelCollections_ReencodedWithTheirType(string fixture, GobFieldType type)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's top-level [3]int, []int and map[string]int decode to object?[],
        // List<object?> and Dictionary<object, object?>; given their type, they go back
        // as Go sent them, and Go reads each into its own type.
        var decoded = Gob.Decode(Fixture(fixture));

        var result = RunGoVerify(fixture, Gob.Encode(decoded, type));

        AssertSameJson(Normalize(SidecarValue(fixture)), Normalize(result));
    }

    // ── Collection types that contain themselves ────────────────────────────

    [SkippableFact]
    public void GoVerify_SelfReferentialCollections_InStructFields()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's SelfRef{S; M; A; N}, decoded and encoded again, and the same value from
        // the lazy descriptors built in C#.
        var decoded = Gob.Decode<GobObject>(Fixture("self_ref_fields"));
        var handBuilt = Gob.Encode(new Dictionary<string, object?>
        {
            ["S"] = SelfReferentialCollectionTests.SValue(),
            ["M"] = SelfReferentialCollectionTests.MValue(),
            ["A"] = SelfReferentialCollectionTests.AValue(),
            ["N"] = 1L,
        }, SelfReferentialCollectionTests.SelfRef);

        foreach (var data in new[] { Gob.Encode<object>(decoded), handBuilt })
            AssertSameJson(Normalize(SidecarValue("self_ref_fields")), Normalize(RunGoVerify("self_ref_fields", data)));
    }

    [SkippableFact]
    public void GoVerify_SelfReferentialCollections_AtTheTopLevel()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's top-level S, M and A, decoded and encoded again with their types.
        var dec = new GobDecoder(new MemoryStream(Fixture("self_ref_toplevel")));
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream);
        enc.Encode(dec.Decode(), SelfReferentialCollectionTests.S);
        enc.Encode(dec.Decode(), SelfReferentialCollectionTests.M);
        enc.Encode(dec.Decode(), SelfReferentialCollectionTests.A);

        var result = RunGoVerify("self_ref_toplevel", stream.ToArray());

        AssertSameJson(Normalize(SidecarValue("self_ref_toplevel")), Normalize(result));
    }

    // ── Interface values decoded with WrapInterfaces and re-encoded ─────────

    public static TheoryData<string, string, bool> WrappedStreams => new()
    {
        // fixture, the go_verify case that reads it, whether to decode with DefaultCodecs
        { "interface_wrapped", "interface_wrapped", false },
        { "interface_wrapped", "interface_wrapped", true },
        { "interface_any_keys", "interface_any_keys", false },
        { "interface_toplevel_point", "interface_toplevel_point", false },
        { "interface_pointer_name", "interface_pointer_name", false },
        { "self_ref_interfaces", "self_ref_interfaces", false },
        { "interface_slice", "interface_slice", false },
        { "interface_nested", "interface_nested", false },
        { "interface_nested_3level", "interface_nested", false },
        { "interface_nested_collections", "interface_nested", false },
        { "map_nil_key", "map_nil_key", false },
        // Struct types with one bare name (a.Pair, b.Pair) keep their own type IDs;
        // two with one definition (a.Twin, b.Twin) may share one.
        { "samename_pair", "samename_pair", false },
        { "samename_point", "samename_point", false },
        { "samename_stream", "samename_stream", false },
        { "samename_iface", "interface_wrapped", false },
        { "samename_twins", "samename_twins", false },
        { "samename_twins_iface", "interface_wrapped", false },
    };

    [SkippableTheory]
    [MemberData(nameof(WrappedStreams))]
    public void GoVerify_WrappedInterfaces_ReencodeAsGoSentThem(string fixture, string verifyCase, bool codecs)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Every value of the stream, decoded with WrapInterfaces and encoded again by
        // one encoder, reads in Go exactly as the stream Go wrote does: the same
        // concrete types, under the same names, with the same values. A top-level
        // []any or map[any]int is a List or Dictionary, encoded with its type.
        var codecSet = codecs ? DefaultCodecs.All : null;
        byte[] original = Fixture(fixture);
        var stream = new MemoryStream();
        var enc = new GobEncoder(stream, codecSet);
        foreach (var value in WrapInterfacesTests.DecodeAll(original, wrap: true, codecSet))
        {
            switch (value)
            {
                case List<object?> list: enc.Encode(list, GobFieldType.SliceOf(GobFieldType.Interface)); break;
                case Dictionary<object, object?> map:
                    enc.Encode(map, GobFieldType.MapOf(GobFieldType.Interface, GobFieldType.Int)); break;
                default: enc.Encode<object>(value!); break;
            }
        }

        var expected = RunGoVerify(verifyCase, original);
        var result = RunGoVerify(verifyCase, stream.ToArray());

        AssertSameJson(Normalize(expected), Normalize(result));
    }

    [SkippableTheory]
    [InlineData("interface_wrapped")]
    [InlineData("interface_any_keys")]
    [InlineData("interface_toplevel_point")]
    public void GoVerify_WrappedInterfaceFixtures_MatchTheirSidecars(string fixture)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // The sidecars say what Go wrote; go_verify reads the fixture the same way.
        AssertSameJson(Normalize(SidecarValue(fixture)), Normalize(RunGoVerify(fixture, Fixture(fixture))));
    }

    [SkippableFact]
    public void GoVerify_SelfReferentialCollections_InInterfaces()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // []any{S, M, A}, registered as main.S, main.M and main.A, decoded with
        // WrapInterfaces and encoded again: Go reads its own types back.
        var items = Gob.Decode<List<object?>>(Fixture("self_ref_interfaces"), wrapInterfaces: true);
        Assert.Equal(WrapInterfacesTests.GoNames("self_ref_interfaces"),
            items.Select(i => Assert.IsType<GobInterface>(i).GoName).ToList());

        var result = RunGoVerify("self_ref_interfaces", Gob.Encode(items));

        Assert.Equal(["main.SelfS", "main.SelfM", "main.SelfA"],
            result.EnumerateArray().Select(e => e.GetProperty("type").GetString()).ToList());
        var values = SidecarValue("self_ref_interfaces").EnumerateArray().ToList();
        for (int i = 0; i < values.Count; i++)
            AssertSameJson(Normalize(values[i]), Normalize(result[i].GetProperty("value")));
    }

    // ── Generated accessors, with reflection off ─────────────────────────────

    public static TheoryData<string> GeneratedTypeFixtures => new()
    {
        "struct_simple", "struct_mixed", "struct_nested", "recursive_type", "struct_event",
        "nested_slice_of_structs", "nested_map_of_structs",
    };

    [SkippableTheory]
    [MemberData(nameof(GeneratedTypeFixtures))]
    public void GoVerify_GeneratedTypes_DecodeAndReencode_WithReflectionOff(string fixture)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's values decoded into partial [GobStruct] types (a record struct, a
        // positional record, init-only properties, a recursive class, codec types) and
        // encoded again, all through generated accessors, as a NativeAOT app does: Go
        // reads them back as it reads its own stream.
        byte[] original = Fixture(fixture);
        byte[] again;
        using (GobReflection.OffForTest())
        {
            again = fixture switch
            {
                "struct_simple" => Gob.Encode(GeneratedAccessorsTests.DecodeAs<GeneratedShapes.GoPoint>(original, "Point")),
                "struct_mixed" => Gob.Encode(GeneratedAccessorsTests.DecodeAs<GeneratedShapes.GoMixed>(original, "MixedStruct")),
                "struct_nested" => Gob.Encode(GeneratedAccessorsTests.DecodeAs<GeneratedShapes.GoNested>(original, "NestedStruct")),
                "recursive_type" => Gob.Encode(GeneratedAccessorsTests.DecodeAs<GeneratedShapes.GoNode>(original, "Node")),
                "struct_event" => Gob.Encode(
                    GeneratedAccessorsTests.DecodeAs<GeneratedShapes.GoEvent>(original, "Event", DefaultCodecs.All), DefaultCodecs.All),
                "nested_slice_of_structs" => Gob.Encode(
                    ((List<object?>)DecodeWithPoint(original)).Cast<GeneratedShapes.GoPoint>().ToList()),
                "nested_map_of_structs" => Gob.Encode(
                    ((Dictionary<object, object?>)DecodeWithPoint(original)).ToDictionary(kv => (string)kv.Key, kv => (GeneratedShapes.GoPoint)kv.Value!)),
                _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
            };
        }

        AssertSameJson(Normalize(RunGoVerify(fixture, original)), Normalize(RunGoVerify(fixture, again)));

        static object DecodeWithPoint(byte[] data)
        {
            var dec = new GobDecoder(new MemoryStream(data));
            dec.Register<GeneratedShapes.GoPoint>("Point");
            return dec.Decode()!;
        }
    }

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".gob"));

    private static JsonElement SidecarValue(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", name + ".json")))
            .RootElement.GetProperty("value");

    // ── Marshaler values decoded from Go and re-encoded ─────────────────────

    private static void AssertSameJson(JsonElement expected, JsonElement actual) =>
        Assert.Equal(expected.GetRawText(), JsonSerializer.Serialize(actual));

    private static JsonElement Normalize(JsonElement e) =>
        JsonDocument.Parse(JsonSerializer.Serialize(SortedJson(e))).RootElement;

    // Object members in name order, so two JSON documents compare by content.
    private static object? SortedJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => new SortedDictionary<string, object?>(
            e.EnumerateObject().ToDictionary(p => p.Name, p => SortedJson(p.Value)), StringComparer.Ordinal),
        JsonValueKind.Array => e.EnumerateArray().Select(SortedJson).ToList(),
        _ => e,
    };

    [SkippableTheory]
    [InlineData("struct_event", false)]
    [InlineData("struct_event", true)]
    [InlineData("time_unrepresentable", false)]
    [InlineData("time_unrepresentable", true)]
    public void GoVerify_MarshalerFields_DecodedAndReencoded(string fixture, bool codecs)
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        // Go's Event{Name string; At time.Time; ID uuid.UUID}, decoded and encoded again,
        // with the default codecs (DateTimeOffset and Guid, or GobEncoded for a time
        // DateTimeOffset cannot hold) and without (GobEncoded throughout).
        var codecSet = codecs ? DefaultCodecs.All : null;
        var value = Gob.Decode<GobObject>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".gob")), codecSet);

        var result = RunGoVerify(fixture, Gob.Encode<object>(value, codecSet));

        AssertSameJson(Normalize(MarshalerTests.Sidecar(fixture)), Normalize(result));
    }

    [SkippableFact]
    public void GoVerify_TopLevelGobEncoded()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var time = Gob.Decode<GobEncoded>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "scalar_time.gob")));

        var result = RunGoVerify("scalar_time", Gob.Encode(time));
        Assert.Equal(1257894000L, result.GetProperty("unix").GetInt64());
    }

    [SkippableFact]
    public void GoVerify_RecursiveType_DecodedAndReencoded()
    {
        Skip.IfNot(GoAvailable(), "go not on PATH");

        var node = Gob.Decode<GobObject>(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "testdata", "recursive_type.gob")));

        var value = RunGoVerify("recursive_type", Gob.Encode<object>(node));
        var vals = new List<long>();
        for (var n = value; n.ValueKind != JsonValueKind.Null; n = n.GetProperty("Next"))
            vals.Add(n.GetProperty("Val").GetInt64());
        Assert.Equal(new long[] { 1, 2, 3 }, vals);
    }
}

/// <summary>Go's <c>Point</c>, with a source-generated schema.</summary>
[GobStruct("Point")]
public partial class RegisteredPoint
{
    public long X { get; set; }
    public long Y { get; set; }
}
