using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>I20-8b-2: students, roster and attendance pages and their service messages in EN / BM / 简体中文.</summary>
public sealed partial class LocalizationTests
{
    private static async Task<string> PageTextAsync(HttpClient c, string url)
    {
        using var res = await c.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        return Regex.Replace(Regex.Replace(html, "<[^>]+>", " "), @"\s+", " ");
    }

    private static async Task<HttpResponseMessage> SendInAsync(HttpClient c, HttpMethod method, string url, object? body, string language)
    {
        using var req = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body, options: ApiFixture.Json) };
        req.Headers.Add("Accept-Language", language);
        return await c.SendAsync(req);
    }

    private static void NoEnglish(string text, params string[] english)
    {
        foreach (var e in english)
        {
            Assert.DoesNotContain(e, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Attendance_page_follows_the_language_with_culture_dates()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var a = await k.Kit.NewStudentAsync("Hadir Pupil (demo)");
        var b = await k.Kit.NewStudentAsync("Absent Pupil (demo)");
        var c = await k.Kit.NewStudentAsync("Unmarked Pupil (demo)");
        foreach (var s in new[] { a, b, c })
        {
            await k.Kit.EnrolAsync(cls.Id, s.Id);
        }

        await k.MarkOkAsync(cls.Id, Jan18, a.Id, AttendanceMark.Present);
        await k.MarkOkAsync(cls.Id, Jan18, b.Id, AttendanceMark.Absent);

        await SwitchAsync(k.Client, CentreCultures.Malay);
        var ms = await PageTextAsync(k.Client, $"/classes/{cls.Id}/attendance/2027-01-18");
        Assert.Contains("Kehadiran · Isnin 08:", ms, StringComparison.Ordinal);
        Assert.Contains("1 hadir 0 lewat", ms, StringComparison.Ordinal);
        Assert.Contains("1 tidak hadir", ms, StringComparison.Ordinal);
        Assert.Contains("1 belum ditanda", ms, StringComparison.Ordinal);
        Assert.Contains("Kredit kelas ganti sehingga Jum 19 Mac", ms, StringComparison.Ordinal);
        Assert.Contains("Tempah kelas ganti", ms, StringComparison.Ordinal);
        Assert.Contains("Tandakan selebihnya hadir", ms, StringComparison.Ordinal);
        Assert.Contains("Isn 18 Jan 2027 (terkini)", ms, StringComparison.Ordinal);
        Assert.Contains(" Hadir Lewat Tidak hadir ", ms, StringComparison.Ordinal); // the mark buttons
        NoEnglish(ms, "present", "not marked", "Book make-up", "Mark the rest", "Make-up credit", "(latest)", "Roster");

        await SwitchAsync(k.Client, CentreCultures.Chinese);
        var zh = await PageTextAsync(k.Client, $"/classes/{cls.Id}/attendance/2027-01-18");
        Assert.Contains("考勤 · 星期一 08:", zh, StringComparison.Ordinal);
        Assert.Contains("1 人出席", zh, StringComparison.Ordinal);
        Assert.Contains("1 人缺席", zh, StringComparison.Ordinal);
        Assert.Contains("补课额度有效期至 3月19日周五", zh, StringComparison.Ordinal);
        Assert.Contains("2027年1月18日周一（最近）", zh, StringComparison.Ordinal);
        Assert.Contains(" 出席 迟到 缺席 ", zh, StringComparison.Ordinal);
        NoEnglish(zh, "present", "absent", "Book make-up", "Make-up", "Attendance", "Roster");

        var wrong = await PageTextAsync(k.Client, $"/classes/{cls.Id}/attendance/2027-01-19");
        Assert.Contains($"{cls.Name} 在 2027年1月19日星期二不上课；该班级每星期一上课。", wrong, StringComparison.Ordinal);
        Assert.Contains("前往最近一节课", wrong, StringComparison.Ordinal);
        Assert.Contains("“2027-02-30”不是日期（请使用 YYYY-MM-DD 格式）。", await PageTextAsync(k.Client, $"/classes/{cls.Id}/attendance/2027-02-30"), StringComparison.Ordinal);

        await SwitchAsync(k.Client, CentreCultures.English);
        Assert.Contains("Make-up credit until Fri 19 Mar", await PageTextAsync(k.Client, $"/classes/{cls.Id}/attendance/2027-01-18"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attendance_and_make_up_refusals_come_in_the_callers_language()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var other = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5, level: $"Form 5 {Guid.NewGuid():N}"[..14]);
        var full = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 1);
        var s = await k.EnrolledStudentAsync(monday.Id);
        await k.EnrolledStudentAsync(full.Id);

        using (var res = await SendInAsync(k.Client, HttpMethod.Put, $"/api/classes/{monday.Id}/sessions/2027-01-25/attendance/{s.Id}", new MarkInput(AttendanceMark.Present), "zh-CN"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(["2027年1月25日的课还没开始；当天才能点名。"], problem!.Errors["date"]);
        }

        var credit = await k.CreditAsync(monday.Id, s.Id);
        using (var res = await SendInAsync(k.Client, HttpMethod.Post, $"/api/credits/{credit.Id}/book", new BookInput(other.Id, Jan27), "ms-MY"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal([$"{other.Name} bukan subjek dan tahap yang sama dengan {monday.Name}; kelas ganti mestilah kursus yang sama."], problem!.Errors["classId"]);
        }

        using (var res = await SendInAsync(k.Client, HttpMethod.Post, $"/api/credits/{credit.Id}/book", new BookInput(full.Id, Jan27), "zh-CN"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Equal("No free seat", problem!.Title); // titles stay English for API clients
            Assert.Equal($"2027年1月27日的 {full.Name} 已满；请选择其他课。", problem.Detail);
        }

        using (var res = await k.BookAsync(credit.Id, full.Id, Jan27))
        {
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal($"{full.Name} on 27 Jan 2027 is full; pick another session.", problem!.Detail); // English unchanged
        }
    }

    [Fact]
    public async Task Roster_page_and_enrolment_answers_follow_the_language()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 1);
        var first = await k.EnrolledStudentAsync(cls.Id);
        var second = await k.Kit.NewStudentAsync();
        Assert.Equal(EnrolmentStatus.Waiting, (await k.Kit.EnrolAsync(cls.Id, second.Id)).Status);

        using (var res = await SendInAsync(k.Client, HttpMethod.Post, $"/api/classes/{cls.Id}/enrolments", new EnrolInput(first.Id), "zh-CN"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Equal($"{first.Name} 已报名 {cls.Name}。", problem!.Detail);
        }

        using (var res = await SendInAsync(k.Client, HttpMethod.Post, $"/api/classes/{cls.Id}/enrolments", new EnrolInput(0), "ms"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(["Pilih pelajar daripada senarai."], problem!.Errors["studentId"]);
        }

        await k.Kit.NewStudentAsync(); // someone left to enrol, so the enrol form shows
        await SwitchAsync(k.Client, CentreCultures.Chinese);
        var zh = await PageTextAsync(k.Client, $"/classes/{cls.Id}/roster");
        Assert.Contains("星期一 08:", zh, StringComparison.Ordinal);
        Assert.Contains("1 人已报名", zh, StringComparison.Ordinal);
        Assert.Contains("1 个名额中空 0 个", zh, StringComparison.Ordinal);
        Assert.Contains("1 人候补", zh, StringComparison.Ordinal);
        Assert.Contains("候补名单", zh, StringComparison.Ordinal);
        Assert.Contains(" 退出 ", zh, StringComparison.Ordinal);
        Assert.Contains(" 移除 ", zh, StringComparison.Ordinal);
        Assert.Contains("班级已满：学生将排在候补名单第 2 位。", zh, StringComparison.Ordinal);
        Assert.Matches(@"\d+月\d+日周[一二三四五六日] \d\d:\d\d 加入", zh); // joined date in Chinese order
        NoEnglish(zh, "enrolled", "waiting", "Waiting list", "Withdraw", "Remove", "Enrol", "Attendance", "Timetable");

        await SwitchAsync(k.Client, CentreCultures.Malay);
        var ms = await PageTextAsync(k.Client, $"/classes/{cls.Id}/roster");
        Assert.Contains("1 berdaftar", ms, StringComparison.Ordinal);
        Assert.Contains("Senarai menunggu", ms, StringComparison.Ordinal);
        Assert.Contains("Daftarkan pelajar", ms, StringComparison.Ordinal);
        NoEnglish(ms, "Waiting list", "Withdraw", "Enrol a student", "Nobody");
    }

    [Fact]
    public async Task Students_page_and_student_rules_follow_the_language()
    {
        using (var res = await SendInAsync(app.Client, HttpMethod.Post, "/api/guardians", new GuardianInput("Guardian zh (demo)", "abc"), "zh-CN"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(["电话号码只能填写数字，例如 012-345 6789 或 +60 12-345 6789（也可以留空）。"], problem!.Errors["phone"]);
        }

        using (var res = await SendInAsync(app.Client, HttpMethod.Post, "/api/students", new StudentInput(" ", "", 0), "ms"))
        {
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(["Berikan nama pelajar dalam 1 hingga 80 aksara."], problem!.Errors["name"]);
            Assert.Equal(["Berikan tahun persekolahan (contohnya \"Tingkatan 4\") dalam 1 hingga 40 aksara."], problem.Errors["schoolLevel"]);
            Assert.Equal(["Pilih penjaga daripada senarai (tambah penjaga dahulu)."], problem.Errors["guardianId"]);
        }

        // The page checks the fields itself before writing anything, in the page's language.
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        using (new UiCulture(CentreCultures.Chinese))
        {
            var svc = scope.ServiceProvider.GetRequiredService<StudentService>();
            Assert.Equal(["请输入监护人姓名，1 至 80 个字符。"], svc.CheckGuardianFields(" ", null)["name"]);
            Assert.Equal(["请输入学生姓名，1 至 80 个字符。"], svc.CheckStudentFields("", "Form 4")["name"]);
        }

        using var c = await app.AdminClientAsync(app.Factory);
        await SwitchAsync(c, CentreCultures.Malay);
        var ms = await PageTextAsync(c, "/students");
        Assert.Contains("Pelajar", ms, StringComparison.Ordinal);
        Assert.Contains("Semua pelajar", ms, StringComparison.Ordinal);
        Assert.Contains("Tahun persekolahan", ms, StringComparison.Ordinal);
        Assert.Contains("Tambah pelajar", ms, StringComparison.Ordinal);
        Assert.Contains("Penjaga baharu…", ms, StringComparison.Ordinal);
        NoEnglish(ms, "All students", "School year", "Add a student", "New guardian", "Use made-up names");

        await SwitchAsync(c, CentreCultures.Chinese);
        var zh = await PageTextAsync(c, "/students");
        Assert.Contains("全部学生", zh, StringComparison.Ordinal);
        Assert.Matches(@"\d+ 名学生 · \d+ 位监护人", zh);
        NoEnglish(zh, "All students", "School year", "Add student", "Phone", "Search");
    }
}
