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

    [Theory]
    [InlineData("public partial class C { public C(long other) { } public long X { get; set; } }")]
    [InlineData("public partial class C { public C(long x) { } public C(long x, long y) { } public long X { get; set; } public long Y { get; set; } }")]
    [InlineData("public partial class C { public C(string x) { } public long X { get; set; } }")]
    [InlineData("public partial class C { private C() { } public long X { get; } }")]
    [InlineData("public partial struct C { public C(long other) { } public long X { get; set; } }")]
    public void Diagnostic_GOB005_FiresForATypeWithNoUsableConstructor(string declaration)
    {
        var diags = CompileAndGetGeneratorDiagnostics($"using GobDotNet; namespace Test {{ [GobStruct(\"C\")] {declaration} }}");
        var gob005 = Assert.Single(diags, d => d.Id == "GOB005");
        Assert.Equal(DiagnosticSeverity.Warning, gob005.Severity);
        Assert.Contains("can be encoded, not decoded into", gob005.GetMessage());
    }

    [Theory]
    [InlineData("public partial class C { public long X { get; set; } }")]
    [InlineData("public partial class C { public C() { } public C(long x) { } public long X { get; set; } }")]
    [InlineData("public partial class C { private C() { } public C(long x) { X = x; } public long X { get; } }")]
    [InlineData("public partial struct C { public long X { get; set; } }")]
    [InlineData("public readonly partial struct C { public C(long x) { X = x; } public long X { get; } }")]
    [InlineData("public partial record C(long X, string Name);")]
    [InlineData("public readonly partial record struct C(long X);")]
    [InlineData("public partial class C { public long X { get; init; } public required string Name { get; set; } }")]
    public void Diagnostic_GOB005_DoesNotFireForAConstructibleType(string declaration)
    {
        var diags = CompileAndGetGeneratorDiagnostics($"using GobDotNet; namespace Test {{ [GobStruct(\"C\")] {declaration} }}");
        Assert.DoesNotContain(diags, d => d.Id == "GOB005");
    }

    // Shapes whose accessors stretch the generated code: a keyword as a property
    // name, required and init-only members, parameter defaults, privately nested
    // types, nullable element types, and a member that is required but not on the wire.
    private const string AccessorSource = @"
#nullable enable
using System.Collections.Generic;
using GobDotNet;
namespace Test {
    [GobStruct(""Keywords"")]
    public partial class Keywords { public long @class { get; set; } public string @event { get; init; } = ""e""; }

    [GobStruct(""Req"")]
    public partial class Req
    {
        public required string Name { get; init; }
        public long N { get; init; } = 7;
        [GobField(Ignore = true)] public required long Hidden { get; set; }
    }

    [GobStruct(""Defaults"")]
    public partial record Defaults(string S = ""dflt"", long L = -3, double D = 2.5, bool B = true, string? Null = null);

    public partial class Outer
    {
        private partial struct Mid
        {
            [GobStruct(""Deep"")]
            private partial record Deep(long X) { public List<string?>? Tags { get; set; } }

            internal static System.Type DeepType => typeof(Deep);
        }

        public static System.Type DeepType => Mid.DeepType;
    }

    [GobStruct(""Graph"")]
    public partial class Graph { public Dictionary<string, List<Graph>> Edges { get; set; } = new(); public Graph[]? Roots { get; set; } }
}";

    [Fact]
    public void Generator_Accessors_CompileCleanly()
    {
        var (output, run) = RunGenerator(AccessorSource);

        Assert.Empty(run.Diagnostics);
        var problems = output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error
                || (d.Severity == DiagnosticSeverity.Warning
                    && d.Location.SourceTree?.FilePath.EndsWith(".GobDotNet.g.cs") == true))
            .ToList();
        Assert.Empty(problems);
    }

    [Fact]
    public void Generator_Accessors_RegisterAndRoundTrip_WithReflectionOff()
    {
        var (output, _) = RunGenerator(AccessorSource);
        using var image = new MemoryStream();
        Assert.True(output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var context = new System.Runtime.Loader.AssemblyLoadContext("accessor-generator-test", isCollectible: true);
        try
        {
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            // No code of the assembly has run, so its module initializer has not either:
            // the registry runs it on the first miss.
            var deep = (Type)assembly.GetType("Test.Outer")!.GetProperty("DeepType")!.GetValue(null)!;
            using var _ = GobReflection.OffForTest();
            Assert.True(GobGenerated.TryGet(deep, out var entry));
            Assert.Equal("Deep", entry.Schema.Name);

            // A record whose missing fields take its parameters' defaults.
            var defaults = DecodeInto(assembly.GetType("Test.Defaults")!, "Defaults",
                Gob.Encode(new Dictionary<string, object?> { ["L"] = 5L }, new GobSchema("Defaults", ("L", GobFieldType.Int))));
            Assert.Equal("Defaults { S = dflt, L = 5, D = 2.5, B = True, Null =  }", defaults.ToString());

            // Keyword properties; a required member not on the wire is left default.
            var keywords = DecodeInto(assembly.GetType("Test.Keywords")!, "Keywords",
                Gob.Encode(new Dictionary<string, object?> { ["class"] = 1L }, new GobSchema("Keywords", ("class", GobFieldType.Int))));
            Assert.Equal(1L, keywords.GetType().GetProperty("class")!.GetValue(keywords));
            Assert.Equal("e", keywords.GetType().GetProperty("event")!.GetValue(keywords));

            var req = DecodeInto(assembly.GetType("Test.Req")!, "Req",
                Gob.Encode(new Dictionary<string, object?> { ["Name"] = "r" }, new GobSchema("Req", ("Name", GobFieldType.String))));
            Assert.Equal(("r", 7L, 0L), ((string)req.GetType().GetProperty("Name")!.GetValue(req)!,
                (long)req.GetType().GetProperty("N")!.GetValue(req)!, (long)req.GetType().GetProperty("Hidden")!.GetValue(req)!));

            // A graph of itself through a dictionary of lists and an array.
            var graphType = assembly.GetType("Test.Graph")!;
            var leaf = Activator.CreateInstance(graphType)!;
            var root = Activator.CreateInstance(graphType)!;
            var edges = (System.Collections.IDictionary)graphType.GetProperty("Edges")!.GetValue(root)!;
            var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(graphType))!;
            list.Add(leaf);
            edges["to"] = list;
            var bytes = EncodeAs(graphType, root);
            var back = DecodeInto(graphType, "Graph", bytes);
            var backEdges = (System.Collections.IDictionary)graphType.GetProperty("Edges")!.GetValue(back)!;
            Assert.Single((System.Collections.IList)backEdges["to"]!);
            Assert.Equal(bytes, EncodeAs(graphType, back));
        }
        finally
        {
            context.Unload();
        }

        // Encode<T> with T the loaded type: an instance typed object is not encoded as a struct.
        static byte[] EncodeAs(Type type, object value)
        {
            var stream = new MemoryStream();
            typeof(GobEncoder).GetMethods().Single(m => m.Name == nameof(GobEncoder.Encode) && m.IsGenericMethodDefinition)
                .MakeGenericMethod(type).Invoke(new GobEncoder(stream), [value]);
            return stream.ToArray();
        }

        static object DecodeInto(Type type, string goName, byte[] bytes)
        {
            var dec = new GobDecoder(new MemoryStream(bytes));
            typeof(GobDecoder).GetMethod(nameof(GobDecoder.Register))!.MakeGenericMethod(type).Invoke(dec, [goName]);
            return dec.Decode()!;
        }
    }

    // ── The declaration's own keyword ─────────────────────────────────────────

    // A class, struct, record and record struct, each at the top level and nested
    // in a containing type of every kind, plus a generic type in a generic one.
    private const string KindsSource = @"
#nullable enable
using System;
using GobDotNet;
namespace Test {
    [GobStruct(""C"")] public partial class C { public long X { get; set; } }
    [GobStruct(""S"")] public partial struct S { public long X { get; set; } }
    [GobStruct(""R"")] public partial record R { public long X { get; set; } }
    [GobStruct(""RC"")] public partial record class RC { public long X { get; set; } }
    [GobStruct(""RS"")] public partial record struct RS { public long X { get; set; } }
    [GobStruct(""RRS"")] public readonly partial record struct RRS(long X);

    public partial class OuterClass { [GobStruct(""InC"")] public partial struct InC { public long X { get; set; } } }
    public partial struct OuterStruct { [GobStruct(""InS"")] public partial record InS { public long X { get; set; } } }
    public partial record OuterRecord { [GobStruct(""InR"")] public partial record struct InR { public long X { get; set; } } }
    public partial record struct OuterRecordStruct { [GobStruct(""InRS"")] public partial class InRS { public long X { get; set; } } }
    public partial interface IOuter { [GobStruct(""InI"")] public partial class InI { public long X { get; set; } } }

    public partial class Outer<TOuter> { [GobStruct(""Box"")] public partial class Box<T> { public long X { get; set; } } }
    [GobStruct(""Pair"")] public partial record struct Pair<TFirst, TSecond> { public long X { get; set; } }

    [GobStruct(""Stamped"")]
    public partial class Stamped
    {
        public DateTimeOffset At { get; set; }
        public Guid ID { get; set; }
        public byte[]? Raw { get; set; }
    }
}";

    public static TheoryData<string, string> Declarations => new()
    {
        { "Test.C", "partial class C : global::GobDotNet.IGobStructGenerated" },
        { "Test.S", "partial struct S : global::GobDotNet.IGobStructGenerated" },
        { "Test.R", "partial record R : global::GobDotNet.IGobStructGenerated" },
        { "Test.RC", "partial record RC : global::GobDotNet.IGobStructGenerated" },
        { "Test.RS", "partial record struct RS : global::GobDotNet.IGobStructGenerated" },
        { "Test.RRS", "partial record struct RRS : global::GobDotNet.IGobStructGenerated" },
        { "Test.OuterClass.InC", "partial class OuterClass" },
        { "Test.OuterClass.InC", "partial struct InC : global::GobDotNet.IGobStructGenerated" },
        { "Test.OuterStruct.InS", "partial struct OuterStruct" },
        { "Test.OuterStruct.InS", "partial record InS : global::GobDotNet.IGobStructGenerated" },
        { "Test.OuterRecord.InR", "partial record OuterRecord" },
        { "Test.OuterRecord.InR", "partial record struct InR : global::GobDotNet.IGobStructGenerated" },
        { "Test.OuterRecordStruct.InRS", "partial record struct OuterRecordStruct" },
        { "Test.OuterRecordStruct.InRS", "partial class InRS : global::GobDotNet.IGobStructGenerated" },
        { "Test.IOuter.InI", "partial interface IOuter" },
        { "Test.Outer_1.Box_1", "partial class Outer<TOuter>" },
        { "Test.Outer_1.Box_1", "partial class Box<T> : global::GobDotNet.IGobStructGenerated" },
        { "Test.Pair_2", "partial record struct Pair<TFirst, TSecond> : global::GobDotNet.IGobStructGenerated" },
    };

    [Theory]
    [MemberData(nameof(Declarations))]
    public void Generator_EmitsTheDeclarationsOwnKeyword(string file, string header)
    {
        var (_, run) = RunGenerator(KindsSource);
        string text = run.GeneratedTrees.Single(t => t.FilePath.EndsWith(file + ".GobDotNet.g.cs"))
            .GetText(TestContext.Current.CancellationToken).ToString();
        Assert.Contains(header, text);
    }

    [Fact]
    public void Generator_EveryKindOfType_CompilesCleanly()
    {
        var (output, run) = RunGenerator(KindsSource);

        Assert.Equal(14, run.GeneratedTrees.Length);
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_EveryKindOfType_SchemaAtRunTime()
    {
        var (output, _) = RunGenerator(KindsSource);
        using var image = new MemoryStream();
        Assert.True(output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);

        var context = new System.Runtime.Loader.AssemblyLoadContext("kinds-generator-test", isCollectible: true);
        try
        {
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            foreach (var (type, name) in new[]
            {
                ("Test.S", "S"), ("Test.RS", "RS"), ("Test.RRS", "RRS"), ("Test.OuterStruct+InS", "InS"),
                ("Test.Outer`1+Box`1", "Box"), ("Test.Pair`2", "Pair"),
            })
            {
                var t = assembly.GetType(type)!;
                if (t.IsGenericTypeDefinition)
                    t = t.MakeGenericType(t.GetGenericArguments().Select(_ => typeof(long)).ToArray());
                var schema = GobSchema.For(t);
                Assert.Equal(name, schema.Name);
                Assert.Equal("X", Assert.Single(schema.Fields).Name);
                Assert.True(typeof(IGobStructGenerated).IsAssignableFrom(t));
            }

            var stamped = GobSchema.For(assembly.GetType("Test.Stamped")!);
            Assert.Equal(["At", "ID", "Raw"], stamped.Fields.Select(f => f.Name));
            var at = Assert.IsType<MarshalerFieldType>(stamped.Fields[0].Type);
            Assert.Equal(("Time", "gob"), (at.GoTypeName, at.MarshalerKind));
            var id = Assert.IsType<MarshalerFieldType>(stamped.Fields[1].Type);
            Assert.Equal(("UUID", "binary"), (id.GoTypeName, id.MarshalerKind));
            Assert.Same(GobFieldType.Bytes, stamped.Fields[2].Type);
        }
        finally
        {
            context.Unload();
        }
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
        var problems = output.GetDiagnostics(TestContext.Current.CancellationToken)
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
            .GetText(TestContext.Current.CancellationToken).ToString();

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
        var emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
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
