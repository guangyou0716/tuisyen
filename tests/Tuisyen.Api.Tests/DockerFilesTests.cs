using System.Text.RegularExpressions;

namespace Tuisyen.Api.Tests;

/// <summary>
/// The Docker files (Dockerfile, compose.yaml, .dockerignore) keep secrets out of the repository and the
/// image, run the app as non-root, expose only what they must, and use the setting names the app reads.
/// CI's "Docker Compose smoke test" job then builds and starts the stack for real.
/// </summary>
public sealed partial class DockerFilesTests
{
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

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([RepoRoot, .. path]));

    /// <summary>Non-comment lines of a YAML / Dockerfile / ignore file, trimmed at the end.</summary>
    private static List<string> Lines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r', ' ')).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).ToList();

    /// <summary>The lines of one top-level service block in compose.yaml ("  db:" up to the next "  name:" at the same depth).</summary>
    private static List<string> Service(string name)
    {
        var lines = Lines(Read("compose.yaml"));
        var start = lines.FindIndex(l => l == $"  {name}:");
        Assert.True(start >= 0, $"service {name} not found in compose.yaml");
        return lines.Skip(start + 1).TakeWhile(l => l.StartsWith("    ", StringComparison.Ordinal)).ToList();
    }

    [Fact]
    public void Every_password_in_compose_comes_from_a_required_environment_variable()
    {
        var passwordLines = Lines(Read("compose.yaml")).Where(l => PasswordSetting().IsMatch(l)).ToList();
        Assert.Equal(3, passwordLines.Count); // POSTGRES_PASSWORD, the connection string, Seed__DemoPassword
        Assert.All(passwordLines, l => Assert.Matches(RequiredVariable(), l));
        Assert.Contains(passwordLines, l => l.Contains("POSTGRES_PASSWORD: ${TUISYEN_DB_PASSWORD:?", StringComparison.Ordinal));
        Assert.Contains(passwordLines, l => l.Contains("Password=${TUISYEN_DB_PASSWORD:?", StringComparison.Ordinal));
        Assert.Contains(passwordLines, l => l.Contains("Seed__DemoPassword: ${TUISYEN_DEMO_PASSWORD:?", StringComparison.Ordinal));
    }

    [Fact]
    public void Compose_uses_the_setting_names_the_app_reads()
    {
        var app = string.Join('\n', Service("app"));
        foreach (var key in new[] { "ConnectionStrings__Tuisyen", "Database__MigrateOnStartup", "Seed__Demo", "Seed__DemoPassword" })
        {
            Assert.Contains($"{key}:", app, StringComparison.Ordinal);
        }

        Assert.Contains("GetConnectionString(\"Tuisyen\")", Read("src", "Tuisyen.Api", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("\"Database:MigrateOnStartup\"", Read("src", "Tuisyen.Api", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("\"Seed:Demo\"", Read("src", "Tuisyen.Api", "Program.cs"), StringComparison.Ordinal);
        Assert.Contains("config[\"Seed:DemoPassword\"]", Read("src", "Tuisyen.Api", "Staff", "StaffSeed.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_trusts_no_proxy_unless_TUISYEN_PROXY_NETWORK_is_set()
    {
        var proxyLines = Service("app").Where(l => l.Contains("ReverseProxy__", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();
        Assert.Equal(["ReverseProxy__KnownNetworks__0: ${TUISYEN_PROXY_NETWORK:-}"], proxyLines); // empty default, never a fixed network
        Assert.DoesNotContain(Lines(Read("compose.yaml")), l => l.Contains("FORWARDEDHEADERS_ENABLED", StringComparison.OrdinalIgnoreCase)); // that switch trusts everyone
        Assert.Equal("ReverseProxy", Hosting.ReverseProxyOptions.Section);
        Assert.Contains("public List<string> KnownNetworks", Read("src", "Tuisyen.Api", "Hosting", "ReverseProxy.cs"), StringComparison.Ordinal);

        var smoke = Read("tools", "compose-smoke.sh");
        Assert.Contains("EXPECT_TRUSTED_PROXY", smoke, StringComparison.Ordinal);
        var ci = Read(".github", "workflows", "ci.yml");
        Assert.Contains("TUISYEN_PROXY_NETWORK=172.16.0.0/12 docker compose up -d --no-deps --wait app", ci, StringComparison.Ordinal);
        Assert.Contains("EXPECT_TRUSTED_PROXY=1 tools/compose-smoke.sh", ci, StringComparison.Ordinal);
        Assert.Contains("### Behind an HTTPS reverse proxy", Read("README.md"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_database_is_not_published_and_the_app_only_on_localhost()
    {
        Assert.DoesNotContain(Service("db"), l => l.Trim() == "ports:");
        Assert.Contains(Service("db"), l => l.Trim() == "image: postgres:17");

        var app = Service("app");
        var ports = app.SkipWhile(l => l.Trim() != "ports:").Skip(1).TakeWhile(l => l.TrimStart().StartsWith('-')).ToList();
        Assert.NotEmpty(ports);
        Assert.All(ports, p => Assert.StartsWith("- \"127.0.0.1:", p.Trim(), StringComparison.Ordinal));
    }

    [Fact]
    public void The_image_builds_only_the_server_and_runs_as_non_root()
    {
        var lines = Lines(Read("Dockerfile"));
        var copies = lines.Where(l => l.StartsWith("COPY ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(copies);
        Assert.DoesNotContain(copies, c => c.Contains("Tuisyen.Demo", StringComparison.Ordinal) || c.StartsWith("COPY . ", StringComparison.Ordinal)
            || c.Contains("tests/", StringComparison.Ordinal) || c.Contains(".env", StringComparison.Ordinal));

        // The last USER before the entry point is not root.
        var lastUser = lines.Last(l => l.StartsWith("USER ", StringComparison.Ordinal));
        Assert.Equal("USER $APP_UID", lastUser);
        Assert.True(lines.IndexOf(lastUser) < lines.FindIndex(l => l.StartsWith("ENTRYPOINT ", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, l => PasswordSetting().IsMatch(l));
    }

    [Fact]
    public void The_build_context_leaves_out_env_files_and_local_build_output()
    {
        var ignore = Lines(Read(".dockerignore")).Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in new[] { ".env", ".env.*", "**/bin/", "**/obj/", ".git/", "artifacts/", "**/appsettings.*.local.json" })
        {
            Assert.Contains(entry, ignore);
        }

        // And git keeps them out of the repository too.
        var gitignore = Lines(Read(".gitignore")).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(".env", gitignore);
        Assert.Contains(".env.*", gitignore);
    }

    [Fact]
    public void The_readme_and_smoke_script_use_the_same_variables_and_never_print_the_password()
    {
        var readme = Read("README.md");
        Assert.Contains("## Run with Docker", readme, StringComparison.Ordinal);
        Assert.Contains("export TUISYEN_DB_PASSWORD=$(openssl rand", readme, StringComparison.Ordinal);
        Assert.Contains("export TUISYEN_DEMO_PASSWORD=$(openssl rand", readme, StringComparison.Ordinal);

        var smoke = Read("tools", "compose-smoke.sh");
        Assert.StartsWith("#!/usr/bin/env bash", smoke, StringComparison.Ordinal);
        Assert.Contains("set -euo pipefail", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain(Lines(smoke), l => l.Contains("echo", StringComparison.Ordinal) && l.Contains("$DEMO_PASSWORD", StringComparison.Ordinal));
        Assert.DoesNotContain("set -x", smoke, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"(?i)pass(word)?\s*[:=]")]
    private static partial Regex PasswordSetting();

    [GeneratedRegex(@"\$\{TUISYEN_[A-Z_]+:\?[^}]*\}")]
    private static partial Regex RequiredVariable();
}
