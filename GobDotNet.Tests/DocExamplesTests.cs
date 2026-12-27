using System.Text.RegularExpressions;
using GobDotNet.SourceGenerators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GobDotNet.Tests;

/// <summary>
/// Compiles the C# blocks in README.md and docs/*.md, with the source generator, as a
/// consumer's project would (implicit usings, nullable enabled). A block that starts
/// with <c>using GobDotNet;</c> is a whole program and must compile as one. In any
/// other block, the type declarations must compile on their own, which is where the
/// generator's diagnostics (GOB002 for a mixed <c>Order</c>, say) show up, and a block
/// that declares types must put its statements first, as C# requires of a program.
/// The remaining blocks are fragments that name variables they do not declare
/// (<c>stream</c>, <c>bytes</c>); the <c>:::examples</c> snippets they sit beside are
/// compiled and run by <see cref="ExampleSnippets"/>.
/// </summary>
public partial class DocExamplesTests
{
    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GobDotNet.slnx")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("GobDotNet.slnx not found.");
        }
    }

    [GeneratedRegex(@"```csharp\n(.*?)```", RegexOptions.Singleline)]
    private static partial Regex CSharpBlock();

    /// <summary>Every C# block: its file, the line it starts on, and its code.</summary>
    private static IEnumerable<(string File, int Line, string Code)> Blocks()
    {
        var files = new[] { "README.md" }
            .Concat(Directory.GetFiles(Path.Combine(RepoRoot, "docs"), "*.md")
                .Select(f => Path.GetRelativePath(RepoRoot, f)).Order());
        foreach (var file in files)
        {
            string text = File.ReadAllText(Path.Combine(RepoRoot, file));
            foreach (Match m in CSharpBlock().Matches(text))
                yield return (file, text[..m.Index].Count(c => c == '\n') + 1, m.Groups[1].Value);
        }
    }

    public static TheoryData<string, int> Programs()
    {
        var data = new TheoryData<string, int>();
        foreach (var (file, line, code) in Blocks())
            if (code.StartsWith("using GobDotNet;"))
                data.Add(file, line);
        return data;
    }

    public static TheoryData<string, int> Declarations()
    {
        var data = new TheoryData<string, int>();
        foreach (var (file, line, code) in Blocks())
            if (!code.StartsWith("using GobDotNet;") && TypeDeclarations(code).Any())
                data.Add(file, line);
        return data;
    }

    private static string Block(string file, int line) => Blocks().Single(b => b.File == file && b.Line == line).Code;

    private static IEnumerable<MemberDeclarationSyntax> TypeDeclarations(string code) =>
        CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot().Members
            .Where(m => m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);

    [Theory]
    [MemberData(nameof(Programs))]
    public void Program_Compiles(string file, int line)
    {
        AssertCompiles(Block(file, line), OutputKind.ConsoleApplication, $"{file}:{line}");
    }

    [Theory]
    [MemberData(nameof(Declarations))]
    public void TypeDeclarations_Compile(string file, int line)
    {
        string code = Block(file, line);
        var cancel = TestContext.Current.CancellationToken;
        var members = CSharpSyntaxTree.ParseText(code, cancellationToken: cancel).GetCompilationUnitRoot(cancel).Members;

        // C# wants a program's statements before its type declarations.
        int firstType = members.IndexOf(m => m is BaseTypeDeclarationSyntax);
        Assert.False(members.Skip(firstType).Any(m => m is GlobalStatementSyntax),
            $"{file}:{line} has statements after a type declaration (CS8803 in a program).");

        var usings = CSharpSyntaxTree.ParseText(code, cancellationToken: cancel).GetCompilationUnitRoot(cancel)
            .Usings.Select(u => u.ToFullString());
        string declarations = "using GobDotNet;\n" + string.Join("", usings)
            + string.Join("\n", TypeDeclarations(code).Select(d => d.ToFullString()));
        AssertCompiles(declarations, OutputKind.DynamicallyLinkedLibrary, $"{file}:{line}");
    }

    private const string ImplicitUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private static void AssertCompiles(string code, OutputKind kind, string where)
    {
        // The framework, as a consumer's project references it, and GobDotNet.
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path).StartsWith("System.") || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
            .Append(typeof(GobDecoder).Assembly.Location)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("DocExample",
            [CSharpSyntaxTree.ParseText(ImplicitUsings), CSharpSyntaxTree.ParseText(code)],
            refs,
            new CSharpCompilationOptions(kind, nullableContextOptions: NullableContextOptions.Enable));

        CSharpGeneratorDriver.Create(new GobStructGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        var errors = generatorDiagnostics.Concat(output.GetDiagnostics())
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToList();
        Assert.True(errors.Count == 0, $"{where}:\n{string.Join("\n", errors)}");
    }
}
