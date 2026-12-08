using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Tuisyen.Api.Components;
using Tuisyen.Api.Components.Pages;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>
/// The plumbing that keeps the keyboard focus in place after in-place changes (I20-9). Where the focus lands is
/// checked in a real browser by e2e/tests/keyboard.spec.mjs (Playwright, in CI).
/// </summary>
public sealed partial class KeyboardFocusTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Theory]
    [InlineData(typeof(AttendancePage))]
    [InlineData(typeof(ClassForm))]
    [InlineData(typeof(ManagePage))]
    [InlineData(typeof(RosterPage))]
    [InlineData(typeof(StaffPage))]
    [InlineData(typeof(StudentsPage))]
    public void Every_page_that_changes_in_place_can_move_the_focus(Type page) =>
        Assert.True(page.IsSubclassOf(typeof(FocusingComponent)), $"{page.Name} should inherit FocusingComponent");

    [Fact]
    public async Task Pages_load_the_focus_script_before_blazor_and_it_is_served()
    {
        using var page = await app.Client.GetAsync(new Uri("/staff", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();

        var focus = FocusScript().Match(html);
        Assert.True(focus.Success, "the page should load js/focus.js");
        var blazor = html.IndexOf("<script src=\"_framework/blazor.web", StringComparison.Ordinal);
        Assert.True(blazor > 0 && focus.Index < blazor, "focus.js must load before Blazor starts");

        using var script = await app.Client.GetAsync(new Uri(focus.Groups["src"].Value, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        var js = await script.Content.ReadAsStringAsync();
        Assert.Contains("window.tuisyenFocus", js, StringComparison.Ordinal);
        Assert.Contains("window.tuisyenInteractive", js, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_rows_carry_the_ids_the_focus_moves_between()
    {
        var s = await app.NewSetupAsync();
        var name = $"kb.{Guid.NewGuid().ToString("N")[..8]}";
        using (var res = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(name, "Teacher Keyboard (demo)", $"pw-{Guid.NewGuid():N}", s.TeacherId), ApiFixture.Json))
        {
            res.EnsureSuccessStatusCode();
        }

        var html = await (await app.Client.GetAsync(new Uri("/staff", UriKind.Relative))).Content.ReadAsStringAsync();

        Assert.Matches("<button id=\"reset-\\d+\"", html);
        Assert.Matches("<button id=\"off-\\d+\"", html); // other accounts than your own
        Assert.Contains("id=\"add-teacher\"", html, StringComparison.Ordinal); // the setup's second teacher has no sign-in
    }

    [Theory]
    [InlineData("Monday")]
    [InlineData("Wednesday")] // the seed's teachers have days without classes: the grid then holds no link to tab to
    [InlineData("Sunday")]
    public async Task The_timetable_room_grid_can_be_reached_with_the_keyboard_on_every_day(string day)
    {
        await app.NewSetupAsync(); // at least one room, so the grid is drawn
        var html = await app.Client.GetStringAsync(new Uri($"/?day={day}", UriKind.Relative));

        var grid = GridSection().Match(html);
        Assert.True(grid.Success, "the timetable should draw the room grid");
        Assert.Contains("tabindex=\"0\"", grid.Value, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"", grid.Value, StringComparison.Ordinal); // a named region, so the focus stop is announced
    }

    [Fact]
    public void The_browser_demo_timetable_grid_is_focusable_too()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Tuisyen.slnx")))
        {
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Tuisyen.slnx not found");
        }

        var page = File.ReadAllText(Path.Combine(root, "src", "Tuisyen.Demo", "Pages", "Timetable.razor"));
        var grid = GridSection().Match(page);
        Assert.True(grid.Success, "the demo timetable should have the room grid");
        Assert.Contains("tabindex=\"0\"", grid.Value, StringComparison.Ordinal);
    }

    [GeneratedRegex("<section class=\"grid\"[^>]*>")]
    private static partial Regex GridSection();

    [GeneratedRegex("<script src=\"/?(?<src>js/focus(\\.[a-z0-9]+)?\\.js)\"")]
    private static partial Regex FocusScript();
}
