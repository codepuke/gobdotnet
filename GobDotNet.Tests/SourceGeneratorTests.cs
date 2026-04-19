using System.Collections.Immutable;
using System.Reflection;
using GobDotNet;
using GobDotNet.SourceGenerators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GobDotNet.Tests;

/// <summary>
/// Phase 6: integration tests for the source generator path and Roslyn diagnostic tests.
/// </summary>
public partial class SourceGeneratorTests
{
    // ── Integration: generator path ───────────────────────────────────────────

    [Fact]
    public void GeneratorPath_ImplementsInterface()
    {
        Assert.True(typeof(IGobStructGenerated).IsAssignableFrom(typeof(GenPoint)));
    }

    [Fact]
    public void GeneratorPath_SchemaMatchesExpected()
    {
        var schema = GobSchema.For<GenPoint>();
        Assert.Equal("GenPoint", schema.Name);
        Assert.Equal(2, schema.Fields.Count);
        Assert.Equal("X", schema.Fields[0].Name);
        Assert.Equal("Y", schema.Fields[1].Name);
        Assert.Same(GobFieldType.Int, schema.Fields[0].Type);
        Assert.Same(GobFieldType.Int, schema.Fields[1].Type);
    }

    [Fact]
    public void GeneratorPath_UsesGeneratedSchemaField()
    {
        var field = typeof(GenPoint).GetField("__GobSchema",
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.NotNull(field);
        var schema = GobSchema.For<GenPoint>();
        Assert.Same(field.GetValue(null), schema);
    }

    [Fact]
    public void GeneratorPath_RespectsGobFieldIgnore()
    {
        var schema = GobSchema.For<GenWithIgnore>();
        Assert.Single(schema.Fields);
        Assert.Equal("Name", schema.Fields[0].Name);
    }

    [Fact]
    public void GeneratorPath_RespectsGobFieldName()
    {
        var schema = GobSchema.For<GenWithRename>();
        Assert.Equal("go_score", schema.Fields[0].Name);
        Assert.Same(GobFieldType.Float, schema.Fields[0].Type);
    }

    [Fact]
    public void GeneratorPath_RespectsGobFieldOrder()
    {
        var schema = GobSchema.For<GenWithOrder>();
        Assert.Equal("First", schema.Fields[0].Name);
        Assert.Equal("Second", schema.Fields[1].Name);
    }

    [Fact]
    public void GeneratorPath_CreateFromFields_ReturnsCorrectValues()
    {
        var fields = new Dictionary<string, object?> { ["X"] = 7L, ["Y"] = -3L };
        var obj = Invoke_CreateFromFields<GenPoint>(fields);
        var pt = Assert.IsType<GenPoint>(obj);
        Assert.Equal(7L, pt.X);
        Assert.Equal(-3L, pt.Y);
    }

    [Fact]
    public void GeneratorPath_CreateFromFields_UsesZeroForMissingFields()
    {
        var obj = Invoke_CreateFromFields<GenPoint>(new Dictionary<string, object?>());
        var pt = Assert.IsType<GenPoint>(obj);
        Assert.Equal(0L, pt.X);
        Assert.Equal(0L, pt.Y);
    }

    [Fact]
    public void GeneratorPath_WriteFields_EmitsAllFields()
    {
        var pt = new GenPoint { X = 11L, Y = 22L };
        var captures = new List<(string Name, GobFieldType Type, object? Value)>();
        Invoke_WriteFields<GenPoint>(pt, new CaptureWriter(captures));
        Assert.Equal(2, captures.Count);
        Assert.Equal(("X", GobFieldType.Int, (object?)11L), captures[0]);
        Assert.Equal(("Y", GobFieldType.Int, (object?)22L), captures[1]);
    }

    [Fact]
    public void GeneratorPath_RoundTrip_EncodeDecodeViaDict()
    {
        var schema = GobSchema.For<GenPoint>();
        var encoded = Gob.Encode(
            new Dictionary<string, object?> { ["X"] = 5L, ["Y"] = 9L }, schema);
        var decoded = Gob.Decode<GobObject>(encoded);
        Assert.Equal(5L, decoded["X"]);
        Assert.Equal(9L, decoded["Y"]);
    }

    [Fact]
    public void GeneratorPath_StringAndDoubleMixedType_Schema()
    {
        var schema = GobSchema.For<GenMixed>();
        Assert.Equal("Mixed", schema.Name);
        Assert.Equal(3, schema.Fields.Count);
        Assert.Same(GobFieldType.String, schema.Fields[0].Type);
        Assert.Same(GobFieldType.Int, schema.Fields[1].Type);
        Assert.Same(GobFieldType.Bool, schema.Fields[2].Type);
    }

    [Fact]
    public void ReflectionFallback_NonPartialClass_WorksCorrectly()
    {
        Assert.False(typeof(IGobStructGenerated).IsAssignableFrom(typeof(GenNonPartial)));
        var schema = GobSchema.For<GenNonPartial>();
        Assert.Equal("NonPartial", schema.Name);
        Assert.Equal("Value", schema.Fields[0].Name);
    }

    [Fact]
    public void GeneratorPath_BothPaths_ProduceBehaviorallyEquivalentSchemas()
    {
        // GenPoint uses generator, EquivPoint is same shape but non-partial (reflection)
        var gen = GobSchema.For<GenPoint>();
        var refl = GobSchema.For<EquivPoint>();
        Assert.Equal(gen.Name, refl.Name);
        Assert.Equal(gen.Fields.Count, refl.Fields.Count);
        for (int i = 0; i < gen.Fields.Count; i++)
        {
            Assert.Equal(gen.Fields[i].Name, refl.Fields[i].Name);
            Assert.Same(gen.Fields[i].Type, refl.Fields[i].Type);
        }
    }

    // ── Diagnostic tests via Roslyn compilation ───────────────────────────────

    [Fact]
    public void Diagnostic_GOB001_FiresForNonPartialClass()
    {
        var diags = CompileAndGetGeneratorDiagnostics(@"
using GobDotNet;
namespace Test {
    [GobStruct(""P"")]
    public class NotPartial { public long X { get; set; } }
}");
        Assert.Contains(diags, d => d.Id == "GOB001");
    }

    [Fact]
    public void Diagnostic_GOB001_DoesNotFireForPartialClass()
    {
        var diags = CompileAndGetGeneratorDiagnostics(@"
using GobDotNet;
namespace Test {
    [GobStruct(""P"")]
    public partial class IsPartial { public long X { get; set; } }
}");
        Assert.DoesNotContain(diags, d => d.Id == "GOB001");
    }

    [Fact]
    public void Diagnostic_GOB002_FiresForMixedOrder()
    {
        var diags = CompileAndGetGeneratorDiagnostics(@"
using GobDotNet;
namespace Test {
    [GobStruct(""P"")]
    public partial class Mixed {
        [GobField(Order = 1)] public long X { get; set; }
        public long Y { get; set; }
    }
}");
        Assert.Contains(diags, d => d.Id == "GOB002");
    }

    [Fact]
    public void Diagnostic_GOB003_FiresForBigInteger()
    {
        var diags = CompileAndGetGeneratorDiagnostics(@"
using GobDotNet;
using System.Numerics;
namespace Test {
    [GobStruct(""P"")]
    public partial class HasBig { public BigInteger Big { get; set; } }
}");
        Assert.Contains(diags, d => d.Id == "GOB003");
    }

    [Fact]
    public void Diagnostic_GOB004_FiresForAbstractClass()
    {
        var diags = CompileAndGetGeneratorDiagnostics(@"
using GobDotNet;
namespace Test {
    [GobStruct(""P"")]
    public abstract partial class AbstractType { public long X { get; set; } }
}");
        Assert.Contains(diags, d => d.Id == "GOB004");
    }

    // ── Fixture types ─────────────────────────────────────────────────────────

    [GobStruct("GenPoint")]
    public partial class GenPoint { public long X { get; set; } public long Y { get; set; } }

    [GobStruct("Mixed")]
    public partial class GenMixed
    {
        public string Label { get; set; } = "";
        public long Count { get; set; }
        public bool Active { get; set; }
    }

    [GobStruct("GenWithIgnore")]
    public partial class GenWithIgnore
    {
        public string Name { get; set; } = "";
        [GobField(Ignore = true)] public long Secret { get; set; }
    }

    [GobStruct("GenWithRename")]
    public partial class GenWithRename
    {
        [GobField(Name = "go_score")] public double Score { get; set; }
    }

    [GobStruct("GenWithOrder")]
    public partial class GenWithOrder
    {
        [GobField(Order = 2)] public string Second { get; set; } = "";
        [GobField(Order = 1)] public string First { get; set; } = "";
    }

    [GobStruct("NonPartial")]
    public class GenNonPartial { public long Value { get; set; } }

    // Same shape as GenPoint but non-partial → reflection path
    [GobStruct("GenPoint")]
    public class EquivPoint { public long X { get; set; } public long Y { get; set; } }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static object Invoke_CreateFromFields<T>(IReadOnlyDictionary<string, object?> fields)
        where T : IGobStructGenerated => T.CreateFromFields(fields);

    private static void Invoke_WriteFields<T>(object value, IGobFieldWriter writer)
        where T : IGobStructGenerated => T.WriteFields(value, writer);

    private sealed class CaptureWriter(List<(string, GobFieldType, object?)> captures)
        : IGobFieldWriter
    {
        public void WriteField(string name, GobFieldType type, object? value)
            => captures.Add((name, type, value));
    }

    private static ImmutableArray<Diagnostic> CompileAndGetGeneratorDiagnostics(string source)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToList();

        var compilation = CSharpCompilation.Create(
            "DiagnosticTest",
            [CSharpSyntaxTree.ParseText(source)],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var generator = new GobStructGenerator();
        var driver = CSharpGeneratorDriver.Create(generator);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics;
    }
}
