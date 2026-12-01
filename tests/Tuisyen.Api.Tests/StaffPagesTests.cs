using System.Net;
using System.Net.Http.Json;
using Tuisyen.Api.Classes;

namespace Tuisyen.Api.Tests;

/// <summary>The Blazor pages as served (server-side rendered HTML). Interactive behaviour is checked with headless Chromium, see README.</summary>
public sealed class StaffPagesTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private async Task<string> HtmlAsync(string url)
    {
        using var res = await app.Client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Timetable_page_draws_the_days_classes_in_their_room_and_time()
    {
        var s = await app.NewSetupAsync();
        var c = await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Wednesday, "16:00", "17:30", name: "Form 4 Physics grid test"));

        var html = await HtmlAsync("/?week=2027-01-13&day=Wednesday");

        Assert.Contains("Week of 11 Jan 2027", html, StringComparison.Ordinal);
        Assert.Contains("Form 4 Physics grid test", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/classes/{c.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains("16:00&#x2013;17:30", html.Replace("–", "&#x2013;", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("grid-row: 2 / 20", html, StringComparison.Ordinal); // window starts 16:00
        Assert.Contains("aria-current=\"page\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timetable_page_says_when_a_day_is_empty()
    {
        await app.NewSetupAsync();

        var html = await HtmlAsync("/?week=2031-06-02&day=Sunday");

        Assert.Contains("No classes on Sunday 8 June", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timetable_page_highlights_a_just_saved_class()
    {
        var s = await app.NewSetupAsync();
        var c = await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Thursday, "18:00", "19:00", name: "Saved highlight test"));

        var html = await HtmlAsync($"/?week=2027-01-14&day=Thursday&saved={c.Id}");

        Assert.Contains("Saved <strong>Saved highlight test</strong>", html, StringComparison.Ordinal);
        Assert.Contains("just-saved", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_query_values_fall_back_instead_of_failing()
    {
        await app.NewSetupAsync();

        var html = await HtmlAsync("/?week=not-a-date&day=Funday");

        Assert.Contains("Timetable", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_class_form_lists_teachers_and_rooms_and_preselects_the_room()
    {
        var s = await app.NewSetupAsync();

        var html = await HtmlAsync($"/classes/new?day=Friday&room={s.RoomId}");

        Assert.Contains("New class", html, StringComparison.Ordinal);
        Assert.Contains($"value=\"{s.TeacherId}\"", html, StringComparison.Ordinal);
        Assert.Contains($"<option value=\"{s.RoomId}\" selected", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"Friday\" selected", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_form_loads_the_class_and_unknown_ids_say_so()
    {
        var s = await app.NewSetupAsync();
        var c = await app.PostAsync<ClassView>("/api/classes", s.Class(name: "Edit form test"));

        var edit = await HtmlAsync($"/classes/{c.Id}");
        var missing = await HtmlAsync("/classes/999999");

        Assert.Contains("value=\"Edit form test\"", edit, StringComparison.Ordinal);
        Assert.Contains("Fits.", edit, StringComparison.Ordinal);
        Assert.Contains("does not exist", missing, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_still_returns_json_next_to_the_pages()
    {
        using var res = await app.Client.GetAsync(new Uri("/api/timetable?weekOf=2027-01-11", UriKind.Relative));
        Assert.Equal("application/json", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new DateOnly(2027, 1, 11), (await res.Content.ReadFromJsonAsync<Timetable>(ApiFixture.Json))!.WeekStart);
    }
}
