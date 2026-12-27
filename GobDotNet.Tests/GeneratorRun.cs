using System.Reflection;
using System.Runtime.Loader;
using GobDotNet.SourceGenerators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GobDotNet.Tests;

/// <summary>Runs the source generator over C# source in memory, and loads what it builds.</summary>
internal static class GeneratorRun
{
    /// <summary>Compiles <paramref name="source"/> with the generator; returns the compilation with its output added.</summary>
    public static (Compilation Output, GeneratorDriverRunResult Run) Run(string source)
    {
        var refs = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToList();
        var compilation = CSharpCompilation.Create(
            "GeneratorRun" + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(new GobStructGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        return (output, driver.GetRunResult());
    }

    /// <summary>Emits the compilation and loads it in a load context of its own.</summary>
    public static Assembly Load(Compilation output)
    {
        using var image = new MemoryStream();
        var result = output.Emit(image);
        if (!result.Success)
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        image.Position = 0;
        return new AssemblyLoadContext("generator-run", isCollectible: true).LoadFromStream(image);
    }
}
