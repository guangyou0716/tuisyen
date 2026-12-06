using System.Text;

namespace Tuisyen.Api.Tests;

/// <summary>
/// The browser-only demo (src/Tuisyen.Demo) must never reach the real server: the server build has no
/// reference to it, ships none of its files, and holds neither its public password nor its code.
/// CI also publishes the server and searches the published files the same way.
/// </summary>
public sealed class DemoIsolationTests
{
    private const string DemoPassword = "demo-tuisyen";
    private const string DemoAssembly = "Tuisyen.Demo";

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tuisyen.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Tuisyen.slnx not found above the test output folder.");
    }

    [Fact]
    public void The_demo_password_checked_here_is_the_one_the_demo_uses()
    {
        var seed = File.ReadAllText(Path.Combine(RepoRoot, "src", "Tuisyen.Demo", "Centre", "Seed.cs"));
        Assert.Contains($"Password = \"{DemoPassword}\"", seed, StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_assembly_does_not_reference_the_demo()
    {
        var refs = typeof(Program).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain(DemoAssembly, refs);
        Assert.Contains("Tuisyen.Core", refs);

        var project = File.ReadAllText(Path.Combine(RepoRoot, "src", "Tuisyen.Api", "Tuisyen.Api.csproj"));
        Assert.DoesNotContain(DemoAssembly, project, StringComparison.Ordinal);
    }

    [Fact]
    public void The_server_build_output_has_no_demo_files_password_or_code()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        Assert.Empty(output.EnumerateFiles($"{DemoAssembly}*", SearchOption.AllDirectories));

        // Only the server's own files: this test assembly itself contains the strings it looks for.
        var serverFiles = output.EnumerateFiles("Tuisyen.Api.*")
            .Concat(output.EnumerateFiles("Tuisyen.Core.*"))
            .Where(f => !f.Name.StartsWith("Tuisyen.Api.Tests", StringComparison.Ordinal))
            .ToList();
        Assert.Contains(serverFiles, f => f.Name == "Tuisyen.Api.dll");
        foreach (var file in serverFiles)
        {
            var bytes = File.ReadAllBytes(file.FullName);
            Assert.False(Contains(bytes, DemoPassword), $"{file.Name} contains the demo password");
            Assert.False(Contains(bytes, "Tuisyen.Demo"), $"{file.Name} mentions the demo assembly");
            Assert.False(Contains(bytes, "DemoCentre"), $"{file.Name} contains demo code");
            Assert.False(Contains(bytes, "DemoAdmin"), $"{file.Name} contains demo admin code");
        }
    }

    [Fact]
    public void The_server_source_has_no_demo_password()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "Tuisyen.Api"), "*", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(sources);
        Assert.All(sources, p => Assert.DoesNotContain(DemoPassword, File.ReadAllText(p), StringComparison.Ordinal));
    }

    /// <summary>Plain UTF-8 and UTF-16 (how .NET stores string literals in an assembly).</summary>
    private static bool Contains(byte[] haystack, string text) =>
        haystack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0 || haystack.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;
}
