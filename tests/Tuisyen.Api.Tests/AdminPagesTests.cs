using System.Net;
using System.Net.Http.Json;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>The admin management pages as served (server-side rendered). Clicking through them is checked with headless Chromium (tools/ui-check-admin.mjs).</summary>
public sealed class AdminPagesTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private async Task<string> HtmlAsync(string url)
    {
        using var res = await app.Client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Teachers_and_rooms_page_lists_retired_ones_too_with_their_coming_classes()
    {
        var s = await app.NewSetupAsync();
        await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Wednesday, "16:00", "17:00", name: "Manage page class"));
        using (var retire = await app.Client.PostAsync(new Uri($"/api/teachers/{s.Teacher2Id}/retire", UriKind.Relative), null))
        {
            retire.EnsureSuccessStatusCode();
        }

        var teachers = await app.Client.GetFromJsonAsync<List<TeacherAdminView>>("/api/manage/teachers", ApiFixture.Json);
        var busy = teachers!.Single(t => t.Id == s.TeacherId);
        var retired = teachers!.Single(t => t.Id == s.Teacher2Id);

        var html = await HtmlAsync("/manage");

        Assert.Contains("Teachers and rooms", html, StringComparison.Ordinal);
        Assert.Matches($"{busy.Name}</strong>\\s*<span class=\"meta\">\\s*1 coming class", html);
        Assert.Matches($"<li class=\"retired\">\\s*<span class=\"who\">\\s*<strong>{retired.Name}</strong>\\s*<span class=\"meta\">\\s*<span class=\"badge off\">Retired</span>", html);
        Assert.Contains("Bring back", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_page_marks_your_own_account_and_offers_no_way_to_turn_it_off()
    {
        var html = await HtmlAsync("/staff");

        Assert.Contains("Staff accounts", html, StringComparison.Ordinal);
        var own = html[html.IndexOf("(you)", StringComparison.Ordinal)..];
        own = own[..own.IndexOf("</li>", StringComparison.Ordinal)];
        Assert.Contains(ApiFixture.AdminUserName, own, StringComparison.Ordinal);
        Assert.Contains("Reset password", own, StringComparison.Ordinal);
        Assert.DoesNotContain("Turn off", own, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_page_shows_turned_off_and_retired_teacher_accounts()
    {
        var s = await app.NewSetupAsync();
        var name = $"pg.{Guid.NewGuid().ToString("N")[..8]}";
        using (var res = await app.Client.PostAsJsonAsync("/api/staff", new NewTeacherAccountInput(name, "Teacher Page (demo)", $"pw-{Guid.NewGuid():N}", s.TeacherId), ApiFixture.Json))
        {
            var made = (await res.Content.ReadFromJsonAsync<StaffAccountView>(ApiFixture.Json))!;
            (await app.Client.PostAsync(new Uri($"/api/staff/{made.Id}/disable", UriKind.Relative), null)).EnsureSuccessStatusCode();
        }

        (await app.Client.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null)).EnsureSuccessStatusCode();

        var html = await HtmlAsync("/staff");
        var row = html[html.IndexOf($"{name} ·", StringComparison.Ordinal)..];
        row = row[..row.IndexOf("</li>", StringComparison.Ordinal)];
        Assert.Contains("Turned off", row, StringComparison.Ordinal);
        Assert.Contains("Teacher retired", row, StringComparison.Ordinal);
        Assert.Contains("Turn on", row, StringComparison.Ordinal);
        Assert.Equal(StaffRole.Teacher, (await app.Client.GetFromJsonAsync<List<StaffAccountView>>("/api/staff", ApiFixture.Json))!.Single(a => a.UserName == name).Role);
    }
}
