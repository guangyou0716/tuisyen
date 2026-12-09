using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Components.Pages;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Sessions;

namespace Tuisyen.Api.Tests;

/// <summary>
/// I20-16: the live (interactive) page takes over the prerendered page's data instead of loading again, so it does not
/// flash its Loading line or empty lists. The prerendered HTML carries the (protected) state; every interactive page
/// that loads data declares it the same way; the state survives the JSON round trip Blazor makes. The flash itself is
/// checked in a real browser by e2e/tests/prerender.spec.mjs.
/// </summary>
public sealed partial class PrerenderStateTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private const string Declaration = "[PersistentState(RestoreBehavior = RestoreBehavior.SkipLastSnapshot, AllowUpdates = true)]";

    private static readonly JsonSerializerOptions BlazorJson = new(JsonSerializerDefaults.Web);

    private async Task<string> HtmlAsync(string url)
    {
        using var res = await app.Client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Prerendered_interactive_pages_hand_their_data_to_the_live_page()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 3);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Handed Over (demo)")).Id);

        // Each page's Loaded record, by a property only it has (camelCase JSON).
        foreach (var (url, field) in new[]
        {
            ($"/classes/{cls.Id}/roster", "\"candidates\":"), ($"/classes/{cls.Id}/attendance", "\"sheet\":"),
            ($"/classes/{cls.Id}", "\"fields\":"), ("/classes/new", "\"fields\":"), ($"/classes/{cls.Id}/next-term", "\"preview\":"),
            ("/students", "\"guardians\":"), ("/staff", "\"teachersWithout\":"), ("/manage", "\"rooms\":"),
        })
        {
            var html = await HtmlAsync(url);
            Assert.DoesNotContain("data-loading", html, StringComparison.Ordinal); // the prerender waits for its data
            var state = Unprotect(StateComment().Match(html).Groups["state"].Value);
            Assert.True(state.Values.Any(v => v.Contains(field, StringComparison.Ordinal)), $"{url}: handed-over state with {field}");
            if (url.EndsWith("/roster", StringComparison.Ordinal) || url == "/students")
            {
                Assert.Contains(state.Values, v => v.Contains("Handed Over (demo)", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public async Task The_handed_over_state_is_protected_not_plain_text()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 3);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Secret Pupil (demo)")).Id);

        var html = await HtmlAsync($"/classes/{cls.Id}/roster");
        var state = StateComment().Match(html).Groups["state"].Value;
        Assert.NotEmpty(state);
        Assert.DoesNotContain("Secret", state, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret Pupil", DecodeOrEmpty(state), StringComparison.Ordinal); // data-protected, not just base64
    }

    [Fact]
    public void Every_interactive_page_that_loads_data_takes_over_the_prerendered_data()
    {
        var pages = Directory.EnumerateFiles(Path.Combine(FindRepoRoot(), "src", "Tuisyen.Api", "Components", "Pages"), "*.razor")
            .Select(f => (File: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(p => p.Text.Contains("@rendermode InteractiveServer", StringComparison.Ordinal))
            .Where(p => p.Text.Contains("OnInitializedAsync", StringComparison.Ordinal) || p.Text.Contains("OnParametersSetAsync", StringComparison.Ordinal))
            .ToList();
        Assert.True(pages.Count >= 7, $"the seven interactive pages were found ({pages.Count})");
        foreach (var (file, text) in pages)
        {
            Assert.True(text.Contains(Declaration, StringComparison.Ordinal), $"{file}: declares {Declaration}");
            Assert.True(text.Contains("public Loaded? Prerendered { get; set; }", StringComparison.Ordinal), $"{file}: public Prerendered property");

            // Uses it before anything that could wait (a wait would render the empty page first)...
            var start = Math.Max(text.IndexOf("protected override async Task OnInitializedAsync()", StringComparison.Ordinal),
                text.IndexOf("protected override async Task OnParametersSetAsync()", StringComparison.Ordinal));
            Assert.True(start > 0, $"{file}: async OnInitializedAsync/OnParametersSetAsync");
            var body = text[start..];
            var use = body.IndexOf("Prerendered is { } p", StringComparison.Ordinal);
            var load = body.IndexOf("await Load", StringComparison.Ordinal);
            Assert.True(use > 0 && load > use, $"{file}: checks Prerendered before loading");
            Assert.DoesNotContain("Scopes.CreateAsyncScope", body[..use], StringComparison.Ordinal);

            // ...and records what it loaded for the live page.
            Assert.Matches(@"Prerendered = new\(", body[load..]);
        }
    }

    [Fact]
    public async Task Roster_and_attendance_state_survive_the_json_round_trip()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 1);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Round Trip (demo)")).Id);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Queued Trip (demo)")).Id);
        var roster = await kit.RosterAsync(cls.Id);
        var students = await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students", ApiFixture.Json);
        var dates = await app.Client.GetFromJsonAsync<SessionDates>($"/api/classes/{cls.Id}/sessions", ApiFixture.Json);
        var sheet = await app.Client.GetFromJsonAsync<SessionSheet>($"/api/classes/{cls.Id}/sessions/{dates!.Dates[0]:yyyy-MM-dd}", ApiFixture.Json);

        AssertRoundTrip(new RosterPage.Loaded(false, cls, roster, students!));
        AssertRoundTrip(new AttendancePage.Loaded(cls.Id, null, null, sheet, dates, new DateOnly(2027, 1, 4)));
        AssertRoundTrip(new ClassForm.Loaded(false, new CatalogLists([new(1, "Maths")], [new(2, "Teacher (demo)")], [new(3, "Room A", 12)]),
            new ClassInput("Form 1 (demo)", "Form 1", 1, 2, 3, DayOfWeek.Monday, new(16, 0), new(17, 30), 10, new(2027, 1, 4), null, 7u),
            new CheckResult(false, new Dictionary<string, string[]> { ["capacity"] = ["Too many."] }, [])));
        AssertRoundTrip(new RolloverPage.Loaded(false, cls, new RolloverInput(new(2027, 6, 7), null, 3, true, cls.Version),
            new RolloverPreview(true, new Dictionary<string, string[]>(), [], new(2027, 6, 6), 1, 1, 0, null), null));
    }

    private static void AssertRoundTrip<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, BlazorJson);
        var back = JsonSerializer.Deserialize<T>(json, BlazorJson);
        Assert.NotNull(back);
        Assert.Equal(json, JsonSerializer.Serialize(back, BlazorJson));
    }

    /// <summary>Reads the handed-over state as the live page will (Blazor Server's purpose string): key -> JSON.</summary>
    private Dictionary<string, string> Unprotect(string comment)
    {
        Assert.NotEmpty(comment);
        var protector = app.Factory.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Microsoft.AspNetCore.Components.Server.State");
        var json = protector.Unprotect(comment);
        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        return raw.ToDictionary(kv => kv.Key, kv => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(kv.Value)));
    }

    private static string DecodeOrEmpty(string text)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text));
        }
        catch (FormatException)
        {
            return "";
        }
    }

    [GeneratedRegex("<!--Blazor-Server-Component-State:(?<state>[A-Za-z0-9+/=_-]{40,})-->")]
    private static partial Regex StateComment();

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
