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
    public void GeneratorPath_UsesGeneratedSchemaProperty()
    {
        var property = typeof(GenPoint).GetProperty("__GobSchema",
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.NotNull(property);
        var schema = GobSchema.For<GenPoint>();
        Assert.Same(property.GetValue(null), schema);
        Assert.Same(schema, GobSchema.For<GenPoint>());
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

    // ── Recursive types: the generated code itself ────────────────────────────

    // A linked list, two mutually recursive types, a type that holds a list of
    // itself, and a reference to a [GobStruct] class the generator does not extend
    // (not partial), whose schema comes from reflection.
    private const string RecursiveSource = @"
#nullable enable
using System.Collections.Generic;
using GobDotNet;
namespace Test {
    [GobStruct(""Node"")]
    public partial class Node { public long Val { get; set; } public Node? Next { get; set; } }

    [GobStruct(""Ping"")]
    public partial class Ping { public long N { get; set; } public Pong? Pong { get; set; } }

    [GobStruct(""Pong"")]
    public partial class Pong { public long M { get; set; } public Ping? Ping { get; set; } }

    [GobStruct(""Tree"")]
    public partial class Tree
    {
        public string Name { get; set; } = """";
        public List<Tree> Kids { get; set; } = new();
        public Leaf Leaf { get; set; } = new();
    }

    [GobStruct(""Leaf"")]
    public class Leaf { public long X { get; set; } }
}";

    [Fact]
    public void Generator_RecursiveTypes_GeneratedCodeCompilesCleanly()
    {
        var (output, run) = RunGenerator(RecursiveSource);

        Assert.Equal(4, run.GeneratedTrees.Length);
        var problems = output.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error
                || (d.Severity == DiagnosticSeverity.Warning
                    && d.Location.SourceTree?.FilePath.EndsWith(".GobDotNet.g.cs") == true))
            .ToList();
        Assert.Empty(problems);
    }

    [Fact]
    public void Generator_RecursiveTypes_SchemaBuiltAssignThenFillUnderTheSharedLock()
    {
        var (_, run) = RunGenerator(RecursiveSource);
        string node = run.GeneratedTrees
            .Single(t => t.FilePath.EndsWith("Test.Node.GobDotNet.g.cs"))
            .GetText().ToString();

        Assert.Contains("lock (global::GobDotNet.GobSchema.GeneratedSchemaLock)", node);
        Assert.Contains("__gobSchemaBuilding = schema;", node);
        Assert.Contains("global::GobDotNet.GobFieldType.StructOf(global::Test.Node.__GobSchema)", node);
        // Lazy<T> throws when its own initialization asks for its value, and a static
        // initializer would read the field while it is still null.
        Assert.DoesNotContain("Lazy<", node);
        Assert.DoesNotContain("static readonly global::GobDotNet.GobSchema", node);
    }

    [Fact]
    public void Generator_RecursiveTypes_SchemasReferToThemselvesAtRunTime()
    {
        var (output, _) = RunGenerator(RecursiveSource);
        using var image = new MemoryStream();
        var emitted = output.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));

        var context = new System.Runtime.Loader.AssemblyLoadContext("recursive-generator-test", isCollectible: true);
        try
        {
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            GobSchema SchemaOf(string type) => (GobSchema)assembly.GetType(type)!
                .GetProperty("__GobSchema", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;
            static GobSchema Nested(GobFieldType type) => Assert.IsType<StructType>(type).Schema;

            var node = SchemaOf("Test.Node");
            Assert.Same(node, Nested(node.Fields[1].Type));

            var ping = SchemaOf("Test.Ping");
            var pong = Nested(ping.Fields[1].Type);
            Assert.Same(SchemaOf("Test.Pong"), pong);
            Assert.Same(ping, Nested(pong.Fields[1].Type));

            var tree = SchemaOf("Test.Tree");
            Assert.Same(tree, Nested(Assert.IsType<SliceType>(tree.Fields[1].Type).Elem));
            var leaf = Nested(tree.Fields[2].Type);
            Assert.Equal("Leaf", leaf.Name);
            Assert.Equal("X", Assert.Single(leaf.Fields).Name);
        }
        finally
        {
            context.Unload();
        }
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

    /// <summary>Runs the generator over <paramref name="source"/>; returns the compilation with its output added.</summary>
    private static (Compilation Output, GeneratorDriverRunResult Run) RunGenerator(string source)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToList();

        var compilation = CSharpCompilation.Create(
            "GeneratorOutputTest",
            [CSharpSyntaxTree.ParseText(source)],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(new GobStructGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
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
