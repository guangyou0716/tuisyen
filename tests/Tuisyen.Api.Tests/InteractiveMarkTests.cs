using System.Text.RegularExpressions;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Browser tests wait for the "interactive" mark on &lt;body&gt; (FocusingComponent -> wwwroot/js/focus.js) before they
/// click or run axe. The live page's first render can be its Loading line, so the mark waits while a
/// [data-loading] element is on the page; every Loading line must carry that attribute. Checked in a real browser
/// by e2e/tests/ready.spec.mjs.
/// </summary>
public sealed partial class InteractiveMarkTests
{
    private static readonly string ApiRoot = Path.Combine(FindRepoRoot(), "src", "Tuisyen.Api");

    [Fact]
    public void Every_loading_line_is_marked_data_loading()
    {
        var pages = Directory.EnumerateFiles(Path.Combine(ApiRoot, "Components"), "*.razor", SearchOption.AllDirectories)
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(p => p.Text.Contains("L[\"Common.Loading\"]", StringComparison.Ordinal))
            .ToList();
        Assert.True(pages.Count >= 4, "the four pages with a Loading line were found");
        foreach (var (file, text) in pages)
        {
            var uses = Regex.Count(text, Regex.Escape("L[\"Common.Loading\"]"));
            var marked = LoadingLine().Matches(text).Count(m => m.Groups["tag"].Value.Contains(" data-loading", StringComparison.Ordinal));
            Assert.True(uses == marked, $"{file}: {uses} Loading line(s), {marked} with data-loading on the element right around it");
        }
    }

    [Fact]
    public void The_mark_waits_for_the_loading_line_to_go()
    {
        var script = File.ReadAllText(Path.Combine(ApiRoot, "wwwroot", "js", "focus.js"));
        var mark = script[script.IndexOf("window.tuisyenInteractive", StringComparison.Ordinal)..];
        Assert.Contains("document.querySelector('[data-loading]')", mark, StringComparison.Ordinal);
        Assert.Contains("new MutationObserver", mark, StringComparison.Ordinal);
        Assert.Contains("location.pathname !== path", mark, StringComparison.Ordinal);
    }

    [GeneratedRegex("""(?<tag><[a-z0-9]+[^>]*>)\s*@L\["Common\.Loading"\]""")]
    private static partial Regex LoadingLine();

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
}
