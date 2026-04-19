using System.Diagnostics;
using System.Text.Json;
using GobDotNet;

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

    private static bool GoAvailable()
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

    private static JsonElement RunGoVerify(string testName, byte[] gobBytes)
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
}
