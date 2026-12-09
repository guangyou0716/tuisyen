using System.Net.Http.Json;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Localization;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// I20-15b: the "next term" page as served (prerendered) in EN / BM / 简体中文. The test clock is Wednesday 20 Jan 2027,
/// so the suggested first date (the class's next Monday after today) never depends on the real date.
/// </summary>
public sealed partial class LocalizationTests
{
    [Fact]
    public async Task Next_term_page_suggests_a_date_and_previews_the_roll_over_in_each_language()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        await k.EnrolledStudentAsync(cls.Id);
        var url = $"/classes/{cls.Id}/next-term";

        var html = await k.Client.GetStringAsync(new Uri(url, UriKind.Relative));
        Assert.Contains("id=\"next-starts\" type=\"date\" value=\"2027-01-25\"", html, StringComparison.Ordinal);
        Assert.Contains("type=\"number\" min=\"1\" value=\"5\"", html, StringComparison.Ordinal);

        var en = await PageTextAsync(k.Client, url);
        Assert.Contains("Continue into the next term", en, StringComparison.Ordinal);
        Assert.Contains("Runs from 4 Jan 2027 (no end date)", en, StringComparison.Ordinal);
        Assert.Contains("Comes along: 1 enrolled, 0 waiting", en, StringComparison.Ordinal);
        Assert.Contains("The current class will end on 24 Jan 2027.", en, StringComparison.Ordinal);
        Assert.Contains("Continue class", en, StringComparison.Ordinal);

        await SwitchAsync(k.Client, CentreCultures.Malay);
        var ms = await PageTextAsync(k.Client, url);
        Assert.Contains("Teruskan ke penggal seterusnya", ms, StringComparison.Ordinal);
        Assert.Contains("Berjalan dari 4 Jan 2027 (tiada tarikh tamat)", ms, StringComparison.Ordinal);
        Assert.Contains("Dibawa bersama: 1 berdaftar, 0 menunggu", ms, StringComparison.Ordinal);
        Assert.Contains("Kelas semasa akan tamat pada 24 Jan 2027.", ms, StringComparison.Ordinal);
        NoEnglish(ms, "Continue", "Comes along", "current class", "waiting list", "First date");

        await SwitchAsync(k.Client, CentreCultures.Chinese);
        var zh = await PageTextAsync(k.Client, url);
        Assert.Contains("延续到下一学期", zh, StringComparison.Ordinal);
        Assert.Contains("将转入：1 名已报名，0 名候补", zh, StringComparison.Ordinal);
        Assert.Contains("当前班级将于 2027年1月24日 结束。", zh, StringComparison.Ordinal);
        NoEnglish(zh, "Continue", "Comes along", "current class", "waiting list", "First date");

        // The class's own pages link to it.
        Assert.Contains($"href=\"{url}\"", await k.Client.GetStringAsync(new Uri($"/classes/{cls.Id}", UriKind.Relative)), StringComparison.Ordinal);
        Assert.Contains($"href=\"{url}\"", await k.Client.GetStringAsync(new Uri($"/classes/{cls.Id}/roster", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Next_term_page_of_a_class_already_continued_links_to_the_new_one()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{cls.Id}/rollover", new RolloverInput(new DateOnly(2027, 3, 22), null, null, true, cls.Version));

        var html = await k.Client.GetStringAsync(new Uri($"/classes/{cls.Id}/next-term", UriKind.Relative));

        Assert.Contains("This class was already continued into a new term.", html, StringComparison.Ordinal);
        Assert.Contains($"href=\"/classes/{done.Class.Id}/roster\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"next-starts\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Next_term_page_suggests_the_day_after_a_future_end_date()
    {
        using var k = await NewAsync(app);
        var input = k.Kit.Setup.Class(DayOfWeek.Monday, "21:00", "21:45", teacherId: k.Kit.Setup.Teacher2Id, roomId: k.Kit.Setup.Room2Id, endsOn: new DateOnly(2027, 3, 19));
        var cls = await k.Kit.PostAsync<ClassView>("/api/classes", input);

        var html = await k.Client.GetStringAsync(new Uri($"/classes/{cls.Id}/next-term", UriKind.Relative));

        Assert.Contains("value=\"2027-03-22\"", html, StringComparison.Ordinal); // first Monday after Fri 19 Mar
        Assert.Contains("The current class will end on 19 Mar 2027.", html, StringComparison.Ordinal); // unchanged: already ends before
    }

    [Fact]
    public async Task Next_term_page_for_an_unknown_class_says_so()
    {
        using var k = await NewAsync(app);
        var text = await PageTextAsync(k.Client, $"/classes/{int.MaxValue}/next-term");
        Assert.Contains("This class does not exist", text, StringComparison.Ordinal);
    }
}
