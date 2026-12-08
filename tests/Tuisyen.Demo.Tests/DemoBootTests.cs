namespace Tuisyen.Demo.Tests;

/// <summary>
/// The demo starts Blazor itself (js/boot.js) so that the short window after a deploy, when an edge node still on the
/// previous version answers _framework/dotnet.*.js with its old index.html, ends in one reload instead of a dead page.
/// The browser behaviour is checked by tools/demo-skew-check.mjs; these tests keep the wiring from coming undone.
/// </summary>
public sealed class DemoBootTests
{
    private static readonly string DemoRoot = Path.Combine(FindRepoRoot(), "src", "Tuisyen.Demo", "wwwroot");
    private static readonly string Index = File.ReadAllText(Path.Combine(DemoRoot, "index.html"));
    private static readonly string Boot = File.ReadAllText(Path.Combine(DemoRoot, "js", "boot.js"));

    [Fact]
    public void Blazor_waits_for_boot_js_which_comes_right_after_it()
    {
        var blazor = Index.IndexOf("<script src=\"_framework/blazor.webassembly#[.{fingerprint}].js\" autostart=\"false\"></script>", StringComparison.Ordinal);
        var boot = Index.IndexOf("<script src=\"js/boot.js\"></script>", StringComparison.Ordinal);
        Assert.True(blazor >= 0, "blazor.webassembly.js must be loaded with autostart=\"false\"");
        Assert.True(boot > blazor, "boot.js must come after blazor.webassembly.js (it calls Blazor.start)");
        Assert.True(Index.IndexOf("js/lang.js", StringComparison.Ordinal) < blazor, "lang.js still runs first");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Index, "blazor\\.webassembly"));
    }

    [Fact]
    public void Boot_js_starts_blazor_and_retries_at_most_once_a_minute_per_tab()
    {
        Assert.Contains("window.Blazor.start()", Boot, StringComparison.Ordinal);
        Assert.Contains("addEventListener('unhandledrejection'", Boot, StringComparison.Ordinal);
        Assert.Contains("'Failed to start platform'", Boot, StringComparison.Ordinal);
        Assert.Contains("window.sessionStorage", Boot, StringComparison.Ordinal);
        Assert.DoesNotContain("localStorage", Boot, StringComparison.Ordinal); // never near the demo centre's saved data
        Assert.Contains("var retryWindowMs = 60000;", Boot, StringComparison.Ordinal);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Boot, "location\\.reload\\(\\)"));
        Assert.Contains("getElementById('blazor-error-ui')", Boot, StringComparison.Ordinal);
    }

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
