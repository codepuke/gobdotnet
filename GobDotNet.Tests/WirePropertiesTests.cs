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
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var type = GeneratorRun.Load(output).GetType("Test.IndexerGenerated")!;
        using var _ = GobReflection.OffForTest();
        Assert.Equal(["A"], GobSchema.For(type).Fields.Select(f => f.Name));
    }
}

public partial class InheritedPropertiesTests
{
    // Each shape twice: partial (the generator's accessors) and not (reflection).

    private static IEnumerable<string> FieldNames<T>() => GobSchema.For<T>().Fields.Select(f => f.Name);

    [Fact]
    public void BaseProperties_ComeFirst_OnBothPaths()
    {
        Assert.Equal(["Id", "Name"], FieldNames<DerivedGenerated>());
        Assert.Equal(["Id", "Name"], FieldNames<DerivedReflected>());
        Assert.Equal(["Id", "Mid", "Name"], FieldNames<GrandchildGenerated>());
        Assert.Equal(["Id", "Mid", "Name"], FieldNames<GrandchildReflected>());
    }

    [Fact]
    public void BaseProperties_AreEncodedAndDecoded_TheSameOnBothPaths()
    {
        byte[] generated;
        using (GobReflection.OffForTest())
            generated = Gob.Encode(new DerivedGenerated { Id = 7, Name = "gen" });
        byte[] reflected = Gob.Encode(new DerivedReflected { Id = 7, Name = "gen" });
        Assert.Equal(generated, reflected);

        var dec = new GobDecoder(new MemoryStream(generated));
        dec.Register<DerivedGenerated>("Derived");
        DerivedGenerated back;
        using (GobReflection.OffForTest())
            back = dec.Decode<DerivedGenerated>();
        Assert.Equal((7L, "gen"), (back.Id, back.Name));

        var dec2 = new GobDecoder(new MemoryStream(reflected));
        dec2.Register<DerivedReflected>("Derived");
        var back2 = dec2.Decode<DerivedReflected>();
        Assert.Equal((7L, "gen"), (back2.Id, back2.Name));
    }

    [Fact]
    public void Override_TakesTheBasesPlace_WithTheMostDerivedAccessor()
    {
        Assert.Equal(["V", "W"], FieldNames<OverrideGenerated>());
        Assert.Equal(["V", "W"], FieldNames<OverrideReflected>());
        Assert.Equal(42L, Gob.Decode<GobObject>(Gob.Encode(new OverrideGenerated()))["V"]);
        Assert.Equal(42L, Gob.Decode<GobObject>(Gob.Encode(new OverrideReflected()))["V"]);
        // [GobField] on the base property applies to the override too, as reflection's
        // inherited attributes have it.
        Assert.Equal(["renamed"], FieldNames<RenamedOverrideGenerated>());
        Assert.Equal(["renamed"], FieldNames<RenamedOverrideReflected>());
    }

    [Fact]
    public void Order_SpansTheHierarchy()
    {
        Assert.Equal(["Second", "First"], FieldNames<OrderedGenerated>());
        Assert.Equal(["Second", "First"], FieldNames<OrderedReflected>());
    }

    [Fact]
    public void HidingABaseProperty_OfTheSameWireName_IsAnError()
    {
        var error = Assert.Throws<GobEncodeException>(() => GobSchema.For<HidingReflected>());
        Assert.Contains("\"Id\"", error.Message);

        var (_, run) = GeneratorRun.Run(@"
using GobDotNet;
namespace Test {
    public class B { public long Hidden { get; set; } }
    [GobStruct(""H"")]
    public partial class H : B { public new string Hidden { get; set; } = """"; }
}");
        Assert.Contains(run.Diagnostics, d => d.Id == "GOB006");
    }

    [Fact]
    public void MixedOrder_AcrossTheHierarchy_IsAnError()
    {
        Assert.Throws<GobEncodeException>(() => GobSchema.For<MixedOrderReflected>());
        var (_, run) = GeneratorRun.Run(@"
using GobDotNet;
namespace Test {
    public class B { [GobField(Order = 1)] public long A { get; set; } }
    [GobStruct(""M"")]
    public partial class M : B { public long C { get; set; } }
}");
        Assert.Contains(run.Diagnostics, d => d.Id == "GOB002");
    }

    [Fact]
    public void InaccessibleInheritedAccessors_AreTheSameOnBothPaths()
    {
        // A base's private setter cannot be called from the derived type: the property is
        // encoded but not set. A base's property with a private getter is not a field.
        Assert.Equal(["ReadOnly", "Name"], FieldNames<PrivateAccessorsGenerated>());
        Assert.Equal(["ReadOnly", "Name"], FieldNames<PrivateAccessorsReflected>());
        var schema = new GobSchema("P", ("ReadOnly", GobFieldType.Int), ("Name", GobFieldType.String));
        byte[] bytes = Gob.Encode(new Dictionary<string, object?> { ["ReadOnly"] = 5L, ["Name"] = "n" }, schema);

        var dec = new GobDecoder(new MemoryStream(bytes));
        dec.Register<PrivateAccessorsGenerated>("P");
        var generated = dec.Decode<PrivateAccessorsGenerated>();
        var dec2 = new GobDecoder(new MemoryStream(bytes));
        dec2.Register<PrivateAccessorsReflected>("P");
        var reflected = dec2.Decode<PrivateAccessorsReflected>();
        Assert.Equal((1L, "n"), (generated.ReadOnly, generated.Name));
        Assert.Equal((1L, "n"), (reflected.ReadOnly, reflected.Name));
    }

    [Fact]
    public void BaseInAnotherAssembly_ComesFirst_AndTheGeneratedCodeCompiles()
    {
        // The base is this test assembly's; the derived type is compiled in memory.
        var (output, run) = GeneratorRun.Run(@"
using GobDotNet;
namespace Test {
    [GobStruct(""X"")]
    public partial class X : GobDotNet.Tests.ExternalBase
    {
        public string Name { get; set; } = """";
        public X() : base() { }
    }
}");
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        var type = GeneratorRun.Load(output).GetType("Test.X")!;
        var reflected = GobSchema.For<ExternalDerivedReflected>().Fields.Select(f => f.Name).ToList();
        using var _ = GobReflection.OffForTest();
        Assert.Equal(["Id", "Tag", "Name"], GobSchema.For(type).Fields.Select(f => f.Name));
        Assert.Equal(reflected, GobSchema.For(type).Fields.Select(f => f.Name));
    }

    [Fact]
    public void InheritedRequiredMembers_AreSet_SoTheGeneratedCodeCompiles()
    {
        var (output, run) = GeneratorRun.Run(@"
using GobDotNet;
namespace Test {
    public class B { public required string Key { get; set; } public required long Hidden; }
    [GobStruct(""R"")]
    public partial class R : B { public long N { get; set; } }
}");
        Assert.Empty(run.Diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
    }

    public class Base { public long Id { get; set; } }
    public class Middle : Base { public long Mid { get; set; } }

    [GobStruct("Derived")] public partial class DerivedGenerated : Base { public string Name { get; set; } = ""; }
    [GobStruct("Grandchild")] public partial class GrandchildGenerated : Middle { public string Name { get; set; } = ""; }

    public class VirtualBase { public virtual long V { get; set; } public long W { get; set; } }
    [GobStruct("Override")] public partial class OverrideGenerated : VirtualBase { public override long V { get => 42; set { } } }

    public class RenamedBase { [GobField(Name = "renamed")] public virtual long V { get; set; } }
    [GobStruct("Renamed")] public partial class RenamedOverrideGenerated : RenamedBase { public override long V { get; set; } }

    public class OrderedBase { [GobField(Order = 2)] public long First { get; set; } }
    [GobStruct("Ordered")] public partial class OrderedGenerated : OrderedBase { [GobField(Order = 1)] public long Second { get; set; } }

    public class PrivateAccessorsBase
    {
        public long ReadOnly { get; private set; } = 1;
        public long WriteOnlyish { private get; set; }
    }
    [GobStruct("P")] public partial class PrivateAccessorsGenerated : PrivateAccessorsBase { public string Name { get; set; } = ""; }

#pragma warning disable GOB001 // not partial on purpose: the reflection path
    [GobStruct("Derived")] public class DerivedReflected : Base { public string Name { get; set; } = ""; }
    [GobStruct("Grandchild")] public class GrandchildReflected : Middle { public string Name { get; set; } = ""; }
    [GobStruct("Override")] public class OverrideReflected : VirtualBase { public override long V { get => 42; set { } } }
    [GobStruct("Renamed")] public class RenamedOverrideReflected : RenamedBase { public override long V { get; set; } }
    [GobStruct("Ordered")] public class OrderedReflected : OrderedBase { [GobField(Order = 1)] public long Second { get; set; } }
    [GobStruct("P")] public class PrivateAccessorsReflected : PrivateAccessorsBase { public string Name { get; set; } = ""; }
    [GobStruct("H")] public class HidingReflected : Base { public new string Id { get; set; } = ""; }
    [GobStruct("M")] public class MixedOrderReflected : OrderedBase { public long C { get; set; } }
    [GobStruct("X")] public class ExternalDerivedReflected : ExternalBase { public string Name { get; set; } = ""; }
#pragma warning restore GOB001
}

/// <summary>A base class the in-memory compilations derive from: a base in another assembly.</summary>
public class ExternalBase
{
    public long Id { get; set; }
    public string Tag { get; set; } = "";
    internal long Internal { get; set; }
}

/// <summary>A generated type with an indexer: this file compiles only if the generator skips it.</summary>
[GobStruct("Idx")]
public partial class IndexerGenerated
{
    public long A { get; set; }
    public long this[int i] { get => A + i; set => A = value - i; }
}
