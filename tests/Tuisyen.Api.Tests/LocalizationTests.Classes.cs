using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>I20-8b: the class form, its live clash check and the class rule messages in EN / BM / 简体中文.</summary>
public sealed partial class LocalizationTests
{
    private static string[] AllSlotRuleMessages() =>
    [
        .. SlotRules.Check(new WeeklySlot((DayOfWeek)9, new(16, 0), new(17, 0))),
        .. SlotRules.Check(new WeeklySlot(DayOfWeek.Monday, new(16, 3), new(17, 0))),
        .. SlotRules.Check(new WeeklySlot(DayOfWeek.Monday, new(17, 0), new(16, 0))),
        .. SlotRules.Check(new WeeklySlot(DayOfWeek.Monday, new(7, 0), new(7, 20))),
        .. SlotRules.Check(new DateSpan(new(2027, 1, 10), new(2027, 1, 4)), DayOfWeek.Monday),
        .. SlotRules.Check(new DateSpan(new(2027, 1, 5), new(2027, 1, 9)), DayOfWeek.Monday),
    ];

    [Fact]
    public void Every_class_rule_message_has_a_translation()
    {
        var all = AllSlotRuleMessages();
        Assert.Equal(7, all.Distinct().Count()); // day, grid, end<=start, hours, length, end<start, never meets
        Assert.All(all, m => Assert.True(CoreText.IsKnown(m), $"no translation for '{m}'"));

        var localizer = app.Factory.Services.GetRequiredService<IStringLocalizer<Text>>();
        using (new UiCulture(CentreCultures.English))
        {
            var en = CoreText.Localize(localizer, all);
            Assert.Equal(all[..6], en[..6]); // English is the rule's own text ...
            Assert.Equal("The class would never meet: there is no Monday between 5 Jan 2027 and 9 Jan 2027.", en[6]); // ... with page-style dates
        }

        using (new UiCulture(CentreCultures.Malay))
        {
            var ms = CoreText.Localize(localizer, all);
            Assert.Contains("Masa mestilah pada setiap 5 minit (contohnya 16:00 atau 16:05).", ms);
            Assert.Contains("Kelas mestilah antara 08:00 dan 22:00.", ms);
            Assert.Contains("Kelas ini tidak akan pernah berjalan: tiada hari Isnin antara 5 Jan 2027 dan 9 Jan 2027.", ms);
        }

        using (new UiCulture(CentreCultures.Chinese))
        {
            var zh = CoreText.Localize(localizer, all);
            Assert.Contains("每节课须为 30 至 240 分钟。", zh);
            Assert.Contains("该班级永远不会上课：2027年1月5日至2027年1月9日之间没有星期一。", zh);
            Assert.All(zh, m => Assert.True(m.Any(c => c is >= '\u4e00' and <= '\u9fff'), $"still English: '{m}'"));
        }
    }

    [Fact]
    public async Task Class_api_answers_in_the_callers_language()
    {
        var s = await app.NewSetupAsync(seats: 8);
        await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Tuesday, "16:00", "17:00", capacity: 8, name: "Clash target zh"));

        // Validation: every field message in Chinese, the "never meets" dates in Chinese order.
        var bad = s.Class(DayOfWeek.Monday, "16:03", "16:10", capacity: 9, startsOn: new(2027, 1, 5), endsOn: new(2027, 1, 9), name: " ") with { SubjectId = 0 };
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/classes") { Content = JsonContent.Create(bad, options: ApiFixture.Json) })
        {
            req.Headers.Add("Accept-Language", "zh-CN");
            using var res = await app.Client.SendAsync(req);
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(["请为班级输入 1 至 120 个字符的名称。"], problem!.Errors["name"]);
            Assert.Equal(["请从列表中选择科目。"], problem.Errors["subjectId"]);
            Assert.EndsWith(" 只有 8 个座位。", problem.Errors["capacity"][0], StringComparison.Ordinal);
            Assert.Equal(["时间须以 5 分钟为单位（例如 16:00 或 16:05）。", "每节课须为 30 至 240 分钟。"], problem.Errors["time"]);
            Assert.Equal(["该班级永远不会上课：2027年1月5日至2027年1月9日之间没有星期一。"], problem.Errors["dates"]);
        }

        // A clash refusal in Malay; the clash list itself is data (names) and stays as it is.
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/classes") { Content = JsonContent.Create(s.Class(DayOfWeek.Tuesday, "16:30", "17:30", roomId: s.Room2Id, capacity: 8, name: "Same teacher"), options: ApiFixture.Json) })
        {
            req.Headers.Add("Accept-Language", "ms-MY");
            using var res = await app.Client.SendAsync(req);
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Equal("Guru atau bilik ini sudah ditempah pada masa itu.", problem!.Detail);
        }

        // English stays word for word what it was.
        using (var res = await app.Client.PostAsJsonAsync("/api/classes", s.Class(DayOfWeek.Tuesday, "16:30", "17:30", roomId: s.Room2Id, capacity: 8), ApiFixture.Json))
        {
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal("This teacher or room is already booked at that time.", problem!.Detail);
        }
    }

    [Fact]
    public async Task Class_check_and_seat_messages_follow_the_page_language()
    {
        var s = await app.NewSetupAsync();
        var target = await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Thursday, "16:00", "17:00", name: "Seat floor zh"));
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<ClassService>();

        using (new UiCulture(CentreCultures.Chinese))
        {
            var check = await svc.CheckAsync(s.Class(DayOfWeek.Thursday, "16:00", "17:00", capacity: 0), editingId: null, default);
            Assert.Equal(["班级至少需要 1 个名额。"], check.Problems["capacity"]);
            var clash = await svc.CheckAsync(s.Class(DayOfWeek.Thursday, "16:30", "17:30", roomId: s.Room2Id), editingId: null, default);
            Assert.False(clash.Ok);
            Assert.Equal(["teacher"], Assert.Single(clash.Clashes).Kinds); // kinds stay codes; the page words them
        }

        using (new UiCulture(CentreCultures.Malay))
        {
            var o = Assert.IsType<SaveOutcome.Invalid>(await svc.UpdateAsync(target.Id, s.Class(DayOfWeek.Thursday, "16:00", "22:30") with { Version = target.Version }, default));
            Assert.Equal(["Kelas mestilah antara 08:00 dan 22:00.", "Sebuah kelas mestilah 30 hingga 240 minit."], o.Problems["time"]);
        }
    }

    [Theory]
    [InlineData(CentreCultures.Chinese, "新增班级", "课表检查", "星期三", "个座位）", "请选择…")]
    [InlineData(CentreCultures.Malay, "Kelas baharu", "Semakan jadual waktu", "Rabu", "tempat duduk)", "Pilih…")]
    [InlineData(CentreCultures.English, "New class", "Timetable check", "Wednesday", "seats)", "Choose…")]
    public async Task The_class_form_is_in_the_chosen_language(string culture, string heading, string check, string weekday, string roomOption, string choose)
    {
        var s = await app.NewSetupAsync();
        using var c = await app.AdminClientAsync(app.Factory);
        await SwitchAsync(c, culture);

        var html = WebUtility.HtmlDecode(await c.GetStringAsync(new Uri($"/classes/new?day=Wednesday&room={s.RoomId}", UriKind.Relative)));
        Assert.Contains($"<h1>{heading}</h1>", html, StringComparison.Ordinal);
        Assert.Contains($"<h2>{check}</h2>", html, StringComparison.Ordinal);
        Assert.Matches($"<option value=\"Wednesday\"[^>]*>{weekday}</option>", html);
        Assert.Contains(roomOption, html, StringComparison.Ordinal);
        Assert.Contains(choose, html, StringComparison.Ordinal);
        if (culture != CentreCultures.English)
        {
            foreach (var english in new[] { "Class name", "Timetable check", "Save class", "Back to timetable", "First date", "(optional)", "Fill in the teacher" })
            {
                Assert.DoesNotContain(english, html, StringComparison.Ordinal);
            }
        }
    }
}
