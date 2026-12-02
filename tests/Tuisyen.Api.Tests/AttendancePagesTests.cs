using System.Net;
using System.Text.RegularExpressions;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>The attendance page as served (prerendered HTML). Taps are checked with headless Chromium (tools/ui-check-attendance.mjs).</summary>
public sealed partial class AttendancePagesTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static async Task<string> HtmlAsync(SessionKit k, string url)
    {
        using var res = await k.Client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        return WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    private static string Text(string html) => Regex.Replace(Tags().Replace(html, " "), @"\s+", " ");

    [Fact]
    public async Task Sheet_shows_each_student_with_the_mark_pressed_and_the_credit()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var a = await k.Kit.NewStudentAsync("Present Pupil (demo)");
        var b = await k.Kit.NewStudentAsync("Absent Pupil (demo)");
        var c = await k.Kit.NewStudentAsync("Unmarked Pupil (demo)");
        foreach (var s in new[] { a, b, c })
        {
            await k.Kit.EnrolAsync(cls.Id, s.Id);
        }

        await k.MarkOkAsync(cls.Id, Jan18, a.Id, AttendanceMark.Present);
        await k.MarkOkAsync(cls.Id, Jan18, b.Id, AttendanceMark.Absent);

        var html = await HtmlAsync(k, $"/classes/{cls.Id}/attendance/2027-01-18");
        var text = Text(html);
        Assert.Contains("1 present", text, StringComparison.Ordinal);
        Assert.Contains("1 absent", text, StringComparison.Ordinal);
        Assert.Contains("1 not marked", text, StringComparison.Ordinal);
        Assert.Contains("Make-up credit until Fri 19 Mar", text, StringComparison.Ordinal);
        Assert.Contains("Book make-up", text, StringComparison.Ordinal);
        Assert.Contains("Mark the rest present", text, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(html, "aria-pressed=\"true\""));
        Assert.Contains("markrow present", html, StringComparison.Ordinal);
        Assert.Contains("markrow absent", html, StringComparison.Ordinal);
        Assert.Contains("markrow unmarked", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/classes/{cls.Id}/attendance/2027-01-11\"", html, StringComparison.Ordinal); // previous
        Assert.Contains($"href=\"/classes/{cls.Id}/attendance/2027-01-25\"", html, StringComparison.Ordinal); // next
    }

    [Fact]
    public async Task Without_a_date_the_page_opens_the_latest_session()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        await k.EnrolledStudentAsync(cls.Id);
        var text = Text(await HtmlAsync(k, $"/classes/{cls.Id}/attendance"));
        Assert.Contains("Mon 18 Jan 2027 (latest)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("can be taken on the day", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_future_session_shows_who_is_coming_but_cannot_be_marked()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        await k.EnrolledStudentAsync(cls.Id);
        var html = await HtmlAsync(k, $"/classes/{cls.Id}/attendance/2027-01-25");
        Assert.Contains("Attendance can be taken on the day", html, StringComparison.Ordinal);
        Assert.Equal(3, Regex.Count(html, "class=\"markbtn [a-z]+\"[^>]*disabled"));
        Assert.DoesNotContain("Mark the rest present", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2027-02-30", "is not a date")]
    [InlineData("18-01-2027", "is not a date")]
    [InlineData("2027-01-19", "does not meet on Tuesday")]
    [InlineData("2026-12-28", "does not meet")]
    public async Task Bad_or_wrong_dates_say_what_is_wrong(string date, string expected)
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var html = await HtmlAsync(k, $"/classes/{cls.Id}/attendance/{date}");
        Assert.Contains(expected, html, StringComparison.Ordinal);
        Assert.Contains("Go to the latest session", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_class_says_so()
    {
        using var k = await NewAsync(app);
        var html = await HtmlAsync(k, "/classes/987654/attendance");
        Assert.Contains("This class does not exist", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Roster_links_to_attendance()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var html = await HtmlAsync(k, $"/classes/{cls.Id}/roster");
        Assert.Contains($"href=\"/classes/{cls.Id}/attendance\"", html, StringComparison.Ordinal);
    }
}
