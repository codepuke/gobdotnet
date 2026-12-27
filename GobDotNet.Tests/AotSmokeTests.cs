using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GobDotNet.Tests;

/// <summary>
/// Publishes GobDotNet.AotSmoke with NativeAOT, then trimmed, runs each, and has Go
/// read what each wrote. Slow (two publishes), so it runs only when
/// GOBDOTNET_AOT_SMOKE=1; every build of the solution still runs the AOT analyzers
/// over the smoke app, whose warnings are errors.
/// </summary>
[Trait("Category", "AotSmoke")]
public class AotSmokeTests
{
    private static readonly string[] Fixtures =
        ["struct_simple", "struct_mixed", "struct_nested", "recursive_type", "struct_event", "nested_slice_of_structs"];

    [Fact]
    public void SmokeApp_NativeAotAndTrimmed_PassEveryCheck_AndGoReadsWhatTheyWrite()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GOBDOTNET_AOT_SMOKE") == "1",
            "set GOBDOTNET_AOT_SMOKE=1 to publish and run the AOT smoke app");
        Assert.SkipUnless(GoVerifyTests.GoAvailable(), "go not on PATH");

        string root = RepositoryRoot();
        string work = Path.Combine(Path.GetTempPath(), "gobdotnet-aot-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (mode, extra) in new[] { ("aot", ""), ("trimmed", " -p:SmokeTrimmed=true") })
            {
                string bin = Path.Combine(work, mode, "bin");
                string written = Path.Combine(work, mode, "go");
                Run("dotnet", $"publish GobDotNet.AotSmoke -c Release -r {RuntimeInformation.RuntimeIdentifier} -o \"{bin}\"{extra}", root);
                string output = Run(Path.Combine(bin, "GobDotNet.AotSmoke"),
                    $"\"{Path.Combine(AppContext.BaseDirectory, "testdata")}\" \"{written}\"", root);
                Assert.Contains("all checks passed", output);

                foreach (var fixture in Fixtures)
                {
                    var expected = GoVerifyTests.RunGoVerify(fixture,
                        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", fixture + ".gob")));
                    var actual = GoVerifyTests.RunGoVerify(fixture, File.ReadAllBytes(Path.Combine(written, fixture + ".gob")));
                    Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
                }
            }
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "GobDotNet.slnx")))
                return dir.FullName;
        throw new InvalidOperationException("Could not find GobDotNet.slnx above the test directory.");
    }

    private static string Run(string file, string arguments, string workingDirectory)
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        var stderr = process.StandardError.ReadToEndAsync();
        string stdout = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(10)), $"{file} {arguments} did not finish");
        Assert.True(process.ExitCode == 0,
            $"{file} {arguments} exited {process.ExitCode}:\n{stdout}\n{stderr.Result}");
        return stdout;
    }
}
