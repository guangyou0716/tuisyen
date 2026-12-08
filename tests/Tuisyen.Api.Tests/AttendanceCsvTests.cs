using System.Net;
using System.Text;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Staff;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// GET /api/classes/{id}/sessions/{date}/attendance.csv: one session's sheet, front desk only, in the caller's
/// language, safe to open in a spreadsheet.
/// </summary>
public sealed class AttendanceCsvTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private const string Formula = "=HYPERLINK(\"http://evil.example\",\"x\")";

    private sealed record Built(SessionKit Kit, ClassView Monday, ClassView Wednesday,
        StudentView Formula, StudentView Comma, StudentView Unmarked, StudentView Guest, StudentView Seated) : IDisposable
    {
        public void Dispose() => Kit.Dispose();
    }

    /// <summary>
    /// Monday class, 18 Jan: one present (a formula for a name), one late (a comma in the name), one not marked, one
    /// absent who then books a make-up into the Wednesday class on 27 Jan (one seat holder there).
    /// Marks are made at 10:00 Malaysia time on 20 Jan (the kit's clock).
    /// </summary>
    private async Task<Built> BuildAsync()
    {
        var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 2);
        async Task<StudentView> In(ClassView c, string? name)
        {
            var s = await k.Kit.NewStudentAsync(name);
            await k.Kit.EnrolAsync(c.Id, s.Id);
            return s;
        }

        var formula = await In(monday, Formula);
        var comma = await In(monday, "Tan, Mei Ling (demo)");
        var unmarked = await In(monday, "+60 Ali (demo)");
        var guest = await In(monday, "@cmd (demo)");
        var seated = await In(wednesday, null);
        await k.MarkOkAsync(monday.Id, Jan18, formula.Id, AttendanceMark.Present);
        await k.MarkOkAsync(monday.Id, Jan18, comma.Id, AttendanceMark.Late);
        var credit = await k.CreditAsync(monday.Id, guest.Id);
        using (var booked = await k.BookAsync(credit.Id, wednesday.Id, Jan27))
        {
            Assert.Equal(HttpStatusCode.OK, booked.StatusCode);
        }

        return new Built(k, monday, wednesday, formula, comma, unmarked, guest, seated);
    }

    private static async Task<(HttpResponseMessage Res, byte[] Bytes, string[] Lines)> CsvAsync(HttpClient client, int classId, string date, string? acceptLanguage = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/classes/{classId}/sessions/{date}/attendance.csv");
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
    public async Task Front_desk_gets_the_sheet_with_marks_times_and_formulas_defused()
    {
        using var b = await BuildAsync();
        var (res, bytes, lines) = await CsvAsync(b.Kit.Client, b.Monday.Id, "2027-01-18", "en-GB");
        using var owner = res;

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("text/csv", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal("utf-8", res.Content.Headers.ContentType?.CharSet);
        Assert.Equal("attachment", res.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"attendance-class-{b.Monday.Id}-2027-01-18.csv", res.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.True(res.Headers.CacheControl?.NoStore, "personal data must not be cached");
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]); // BOM, so Excel reads BM / 中文 correctly

        // Same students, same order as the sheet on screen.
        var sheet = await b.Kit.SheetAsync(b.Monday.Id, Jan18);
        var expected = new Dictionary<int, string>
        {
            [b.Formula.Id] = $"2027-01-18,{b.Monday.Name},\"'=HYPERLINK(\"\"http://evil.example\"\",\"\"x\"\")\",Form 4,Enrolled,Present,2027-01-20 10:00",
            [b.Comma.Id] = $"2027-01-18,{b.Monday.Name},\"Tan, Mei Ling (demo)\",Form 4,Enrolled,Late,2027-01-20 10:00",
            [b.Unmarked.Id] = $"2027-01-18,{b.Monday.Name},'+60 Ali (demo),Form 4,Enrolled,,",
            [b.Guest.Id] = $"2027-01-18,{b.Monday.Name},'@cmd (demo),Form 4,Enrolled,Absent,2027-01-20 10:00",
        };
        Assert.Equal(4, sheet.Students.Count);
        Assert.Equal(
            ["Date,Class,Student,School year,Place,Attendance,Marked at (MYT)", .. sheet.Students.Select(r => expected[r.Student.Id]), ""],
            lines);
    }

    [Fact]
    public async Task A_make_up_guest_is_marked_as_one_and_no_contact_details_leave()
    {
        using var b = await BuildAsync();
        var (res, _, lines) = await CsvAsync(b.Kit.Client, b.Wednesday.Id, "2027-01-27");
        using var owner = res;

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(4, lines.Length); // header, two students, final line end
        Assert.Contains($"2027-01-27,{b.Wednesday.Name},{b.Seated.Name},Form 4,Enrolled,,", lines);
        Assert.Contains($"2027-01-27,{b.Wednesday.Name},'@cmd (demo),Form 4,Make-up,,", lines);
        var all = string.Join("\n", lines);
        Assert.DoesNotContain(b.Guest.Guardian.Name, all, StringComparison.Ordinal);
        Assert.DoesNotContain(b.Seated.Guardian.Name, all, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ms-MY", "Tarikh,Kelas,Pelajar,Tahun persekolahan,Tempat,Kehadiran,Ditanda pada (MYT)", "Berdaftar,Hadir,", "Berdaftar,Lewat,", "Berdaftar,Tidak hadir,", "Kelas ganti,,")]
    [InlineData("zh-CN", "日期,班级,学生,就读年级,身份,考勤,标记时间（MYT）", "已报名,出席,", "已报名,迟到,", "已报名,缺席,", "补课,,")]
    public async Task Headers_places_and_marks_follow_the_language(string acceptLanguage, string header, string present, string late, string absent, string guest)
    {
        using var b = await BuildAsync();
        var (res, _, lines) = await CsvAsync(b.Kit.Client, b.Monday.Id, "2027-01-18", acceptLanguage);
        using var owner = res;
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(header, lines[0]);
        Assert.Single(lines, l => l.Contains(present, StringComparison.Ordinal));
        Assert.Single(lines, l => l.Contains(late, StringComparison.Ordinal));
        Assert.Single(lines, l => l.Contains(absent, StringComparison.Ordinal));

        var (wed, _, wedLines) = await CsvAsync(b.Kit.Client, b.Wednesday.Id, "2027-01-27", acceptLanguage);
        using var wedOwner = wed;
        Assert.Single(wedLines, l => l.EndsWith(guest, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Only_the_front_desk_can_download_it_and_bad_dates_are_refused()
    {
        using var b = await BuildAsync();
        var teacherName = $"attcsv.{Guid.NewGuid().ToString("N")[..8]}";
        var password = $"pw-{Guid.NewGuid():N}";
        await ApiFixture.CreateAccountAsync(b.Kit.Factory, teacherName, password, StaffRole.Teacher, b.Kit.Kit.Setup.Teacher2Id);
        using var teacher = await ApiFixture.SignedInClientAsync(b.Kit.Factory, teacherName, password);
        using (var sheet = await teacher.GetAsync(new Uri($"/api/classes/{b.Monday.Id}/sessions/2027-01-18", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, sheet.StatusCode); // it is this teacher's own class: the sheet, yes
        }

        var (own, _, _) = await CsvAsync(teacher, b.Monday.Id, "2027-01-18");
        using (own)
        {
            Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode); // the file, no: exports are front-desk work
        }

        using var anonymous = b.Kit.Factory.CreateClient();
        var (signedOut, _, _) = await CsvAsync(anonymous, b.Monday.Id, "2027-01-18");
        using (signedOut)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        }

        foreach (var (classId, date, status) in new[]
        {
            (987654, "2027-01-18", HttpStatusCode.NotFound),
            (b.Monday.Id, "2027-01-19", HttpStatusCode.BadRequest), // a Tuesday: no Monday class then
            (b.Monday.Id, "18-01-2027", HttpStatusCode.BadRequest),
        })
        {
            var (res, _, _) = await CsvAsync(b.Kit.Client, classId, date);
            using (res)
            {
                Assert.Equal(status, res.StatusCode);
                Assert.NotEqual("text/csv", res.Content.Headers.ContentType?.MediaType);
            }
        }
    }

    [Fact]
    public async Task The_attendance_page_links_the_file_for_the_front_desk_only()
    {
        using var b = await BuildAsync();
        var link = $"href=\"/api/classes/{b.Monday.Id}/sessions/2027-01-18/attendance.csv\" download";
        Assert.Contains(link, await b.Kit.Client.GetStringAsync(new Uri($"/classes/{b.Monday.Id}/attendance/2027-01-18", UriKind.Relative)), StringComparison.Ordinal);

        var teacherName = $"attpage.{Guid.NewGuid().ToString("N")[..8]}";
        var password = $"pw-{Guid.NewGuid():N}";
        await ApiFixture.CreateAccountAsync(b.Kit.Factory, teacherName, password, StaffRole.Teacher, b.Kit.Kit.Setup.Teacher2Id);
        using var teacher = await ApiFixture.SignedInClientAsync(b.Kit.Factory, teacherName, password);
        var html = await teacher.GetStringAsync(new Uri($"/classes/{b.Monday.Id}/attendance/2027-01-18", UriKind.Relative));
        Assert.Contains(b.Monday.Name, html, StringComparison.Ordinal); // the teacher does see the sheet
        Assert.DoesNotContain("attendance.csv", html, StringComparison.Ordinal);
    }
}
