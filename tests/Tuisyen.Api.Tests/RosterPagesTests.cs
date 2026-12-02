using System.Net;
using System.Net.Http.Json;

namespace Tuisyen.Api.Tests;

/// <summary>The roster and students pages as served (prerendered HTML). Clicks are checked with headless Chromium (tools/ui-check-roster.mjs).</summary>
public sealed class RosterPagesTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private async Task<string> HtmlAsync(string url)
    {
        using var res = await app.Client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        return WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Roster_page_shows_seats_offers_and_the_queue_in_order()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 1);
        var seated = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Seated Pupil (demo)")).Id);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Offered Pupil (demo)")).Id);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync("Queued Pupil (demo)")).Id);
        (await kit.MoveAsync(seated.Id, "withdraw")).Dispose();

        var html = await HtmlAsync($"/classes/{cls.Id}/roster");

        var summary = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", "");
        Assert.Contains("0 enrolled", summary, StringComparison.Ordinal);
        Assert.Contains("1 seat on offer", summary, StringComparison.Ordinal);
        Assert.Contains("0 free of 1", summary, StringComparison.Ordinal);
        Assert.Contains("Offered Pupil (demo)", html, StringComparison.Ordinal);
        Assert.Contains("Answer by", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Position 1\"", html, StringComparison.Ordinal);
        Assert.Contains("Queued Pupil (demo)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Seated Pupil (demo)</strong>", html, StringComparison.Ordinal); // withdrawn: not listed
        Assert.Contains("joins the waiting list at position 2", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/classes/{cls.Id}\"", html, StringComparison.Ordinal); // edit link
    }

    [Fact]
    public async Task Roster_page_for_an_unknown_class_says_so()
    {
        var html = await HtmlAsync("/classes/987654/roster");
        Assert.Contains("This class does not exist", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_form_links_to_the_roster()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 2);

        var html = await HtmlAsync($"/classes/{cls.Id}");

        Assert.Contains($"href=\"/classes/{cls.Id}/roster\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Students_page_lists_students_with_their_guardian()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync());
        var s = await kit.NewStudentAsync("Listed Pupil (demo)");

        var html = await HtmlAsync("/students");

        Assert.Contains("Listed Pupil (demo)", html, StringComparison.Ordinal);
        Assert.Contains(s.Guardian.Name, html, StringComparison.Ordinal);
        var guardians = await app.Client.GetFromJsonAsync<List<Enrolments.GuardianView>>("/api/guardians", ApiFixture.Json);
        Assert.Contains($"{guardians!.Count} guardians", html, StringComparison.Ordinal);
    }
}
