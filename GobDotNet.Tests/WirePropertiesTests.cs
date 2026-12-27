using GobDotNet;
using Microsoft.CodeAnalysis;

namespace GobDotNet.Tests;

/// <summary>
/// Which properties of a <c>[GobStruct]</c> type are wire fields, and in what order, the
/// same on the source-generated path and the reflection one: public instance
/// properties, not indexers (Go has nothing like them), base-most class first.
/// </summary>
public partial class WirePropertiesTests
{
    // ── Indexers ──────────────────────────────────────────────────────────────

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Idx")]
    public class IndexerReflected
    {
        public long A { get; set; }
        public long this[int i] => A + i;
    }
#pragma warning restore GOB001

    [Fact]
    public void Indexer_IsNotAWireField_OnTheReflectionPath()
    {
        Assert.Equal(["A"], GobSchema.For<IndexerReflected>().Fields.Select(f => f.Name));
        var back = Gob.Decode<GobObject>(Gob.Encode(new IndexerReflected { A = 3 }));
        Assert.Equal(3L, back["A"]);
    }

    [Fact]
    public void Indexer_InThisProject_IsSkippedByTheGenerator()
    {
        Assert.Equal(["A"], GobSchema.For<IndexerGenerated>().Fields.Select(f => f.Name));
        using var _ = GobReflection.OffForTest();
        var back = Gob.Decode(Gob.Encode(new IndexerGenerated { A = 4 }));
        Assert.Equal(4L, Assert.IsType<GobObject>(back)["A"]);
    }

    private const string IndexerSource = @"
using GobDotNet;
namespace Test {
    [GobStruct(""Idx"")]
    public partial class IndexerGenerated
    {
        public long A { get; set; }
        public long this[int i] { get => A + i; set => A = value - i; }
    }
}";

    [Fact]
    public void Indexer_IsNotAWireField_OnTheGeneratedPath_AndTheOutputCompiles()
    {
        var (output, run) = GeneratorRun.Run(IndexerSource);

        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var type = GeneratorRun.Load(output).GetType("Test.IndexerGenerated")!;
        using var _ = GobReflection.OffForTest();
        Assert.Equal(["A"], GobSchema.For(type).Fields.Select(f => f.Name));
    }
}

/// <summary>A generated type with an indexer: this file compiles only if the generator skips it.</summary>
[GobStruct("Idx")]
public partial class IndexerGenerated
{
    public long A { get; set; }
    public long this[int i] { get => A + i; set => A = value - i; }
}
