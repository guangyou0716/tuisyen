using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>GET /api/classes/{id}/roster.csv: front desk only, in the caller's language, safe to open in a spreadsheet.</summary>
public sealed class RosterCsvTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    // 10:00 Malaysia time on Sunday 10 January 2027.
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 2, 0, 0, TimeSpan.Zero);

    private const string Formula = "=HYPERLINK(\"http://evil.example\",\"x\")";

    private sealed record Built(EnrolmentKit Kit, MovableClock Clock, WebApplicationFactory<Program> Factory, int ClassId,
        StudentViewSet Students) : IDisposable
    {
        public void Dispose() => Factory.Dispose();
    }

    private sealed record StudentViewSet(StudentView Formula, StudentView Comma, StudentView At, StudentView Plus);

    /// <summary>Capacity 2: two enrolled, two waiting; an hour later one withdraws, so the first in the queue is offered the seat.</summary>
    private async Task<Built> BuildAsync()
    {
        var clock = new MovableClock(Start);
        var factory = EnrolmentKit.WithClock(app, clock);
        var kit = new EnrolmentKit(await app.AdminClientAsync(factory), await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 2);
        var s = new StudentViewSet(
            await kit.NewStudentAsync(Formula),
            await kit.NewStudentAsync("Tan, Mei Ling (demo)"),
            await kit.NewStudentAsync("@cmd (demo)"),
            await kit.NewStudentAsync("+60 Ali (demo)"));
        await kit.EnrolAsync(cls.Id, s.Formula.Id);
        var comma = await kit.EnrolAsync(cls.Id, s.Comma.Id);
        await kit.EnrolAsync(cls.Id, s.At.Id);
        await kit.EnrolAsync(cls.Id, s.Plus.Id);
        clock.Advance(TimeSpan.FromHours(1));
        (await kit.MoveAsync(comma.Id, "withdraw")).Dispose();
        return new Built(kit, clock, factory, cls.Id, s);
    }

    private static async Task<(HttpResponseMessage Res, byte[] Bytes, string[] Lines)> CsvAsync(HttpClient client, int classId, string? acceptLanguage = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/classes/{classId}/roster.csv");
        if (acceptLanguage is not null)
        {
            req.Headers.Add("Accept-Language", acceptLanguage);
        }

        var res = await client.SendAsync(req);
        var bytes = await res.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(bytes.AsSpan(Math.Min(3, bytes.Length)));
        return (res, bytes, text.Split("\r\n"));
    }

    [Fact]
    public async Task Front_desk_gets_enrolled_offered_then_waiting_with_formulas_defused()
    {
        using var b = await BuildAsync();
        var (res, bytes, lines) = await CsvAsync(b.Kit.Client, b.ClassId, "en-GB");
        using var owner = res;

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", res.Content.Headers.ContentType?.CharSet);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"roster-class-{b.ClassId}-2027-01-10.csv", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(res.Headers.CacheControl?.NoStore, "personal data must not be cached");
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]); // BOM, so Excel reads BM / 中文 correctly

        var g = (StudentView s) => s.Guardian.Name;
        Assert.Equal(
        [
            "Status,Queue position,Student,School year,Guardian,Joined (MYT),Answer by (MYT)",
            $"Enrolled,,\"'=HYPERLINK(\"\"http://evil.example\"\",\"\"x\"\")\",Form 4,{g(b.Students.Formula)},2027-01-10 10:00,",
            $"Seat offered,,'@cmd (demo),Form 4,{g(b.Students.At)},2027-01-10 10:00,2027-01-12 11:00",
            $"Waiting,1,'+60 Ali (demo),Form 4,{g(b.Students.Plus)},2027-01-10 10:00,",
            "",
        ], lines);
        Assert.DoesNotContain(lines, l => l.Contains("Tan, Mei Ling", StringComparison.Ordinal)); // withdrawn: not on the roster
    }

    [Theory]
    [InlineData("ms-MY", "Status tempat,Kedudukan giliran,Pelajar,Tahun persekolahan,Penjaga,Masuk senarai (MYT),Jawab sebelum (MYT)", "Berdaftar,", "Ditawarkan tempat,", "Menunggu,1,")]
    [InlineData("zh-CN", "状态,候补位置,学生,就读年级,监护人,加入时间（MYT）,答复期限（MYT）", "已报名,", "名额邀请中,", "候补中,1,")]
    public async Task Headers_and_statuses_follow_the_language(string acceptLanguage, string header, string enrolled, string offered, string waiting)
    {
        using var b = await BuildAsync();
        var (res, _, lines) = await CsvAsync(b.Kit.Client, b.ClassId, acceptLanguage);
        using var owner = res;

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(header, lines[0]);
        Assert.StartsWith(enrolled, lines[1], StringComparison.Ordinal);
        Assert.StartsWith(offered, lines[2], StringComparison.Ordinal);
        Assert.StartsWith(waiting, lines[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_the_front_desk_can_download_it()
    {
        using var b = await BuildAsync();
        var cls = await b.Kit.Client.GetStringAsync(new Uri($"/api/classes/{b.ClassId}", UriKind.Relative));
        var teacherName = $"csv.{Guid.NewGuid().ToString("N")[..8]}";
        var password = $"pw-{Guid.NewGuid():N}";
        await ApiFixture.CreateAccountAsync(b.Factory, teacherName, password, StaffRole.Teacher, b.Kit.Setup.TeacherId);
        Assert.Contains($"\"teacher\":{{\"id\":{b.Kit.Setup.TeacherId},", cls, StringComparison.Ordinal); // it is this teacher's own class
        using var teacher = await ApiFixture.SignedInClientAsync(b.Factory, teacherName, password);

        var (own, _, _) = await CsvAsync(teacher, b.ClassId);
        using (own)
        {
            Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode); // teachers see the roster page, but not the file with guardians
        }

        using var anonymous = b.Factory.CreateClient();
        var (signedOut, _, _) = await CsvAsync(anonymous, b.ClassId);
        using (signedOut)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        }

        var (unknown, _, _) = await CsvAsync(b.Kit.Client, 987654);
        using (unknown)
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task The_roster_page_links_the_file_for_the_front_desk_only()
    {
        using var b = await BuildAsync();
        var link = $"href=\"/api/classes/{b.ClassId}/roster.csv\" download";

        Assert.Contains(link, await b.Kit.Client.GetStringAsync(new Uri($"/classes/{b.ClassId}/roster", UriKind.Relative)), StringComparison.Ordinal);

        var teacherName = $"csvpage.{Guid.NewGuid().ToString("N")[..8]}";
        var password = $"pw-{Guid.NewGuid():N}";
        await ApiFixture.CreateAccountAsync(b.Factory, teacherName, password, StaffRole.Teacher, b.Kit.Setup.TeacherId);
        using var teacher = await ApiFixture.SignedInClientAsync(b.Factory, teacherName, password);
        var html = await teacher.GetStringAsync(new Uri($"/classes/{b.ClassId}/roster", UriKind.Relative));
        Assert.Contains("Form 4", html, StringComparison.Ordinal); // the teacher does see the roster
        Assert.DoesNotContain("roster.csv", html, StringComparison.Ordinal);
    }
}
