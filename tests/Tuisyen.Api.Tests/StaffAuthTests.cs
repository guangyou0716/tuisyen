using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Sessions;
using Tuisyen.Api.Staff;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>Staff sign-in: who gets in, what each role may do, guessing limits, antiforgery and ended sessions.</summary>
public sealed partial class StaffAuthTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static string NewName(string prefix) => $"{prefix}.{Guid.NewGuid().ToString("N")[..8]}";

    private static string NewPassword() => $"pw-{Guid.NewGuid():N}";

    private HttpClient Anonymous(WebApplicationFactory<Program>? factory = null) =>
        (factory ?? app.Factory).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Task<HttpResponseMessage> SignInAsync(HttpClient c, string user, string password) =>
        c.PostAsJsonAsync("/api/auth/sign-in", new SignInInput(user, password), ApiFixture.Json);

    private static async Task<string?> DetailAsync(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();

    public static TheoryData<string, string> ProtectedEndpoints => new()
    {
        { "GET", "/api/classes" },
        { "GET", "/api/classes/1" },
        { "GET", "/api/timetable" },
        { "GET", "/api/subjects" },
        { "GET", "/api/students" },
        { "GET", "/api/classes/1/roster" },
        { "GET", "/api/classes/1/sessions" },
        { "GET", "/api/auth/me" },
        { "POST", "/api/classes" },
        { "POST", "/api/rooms" },
        { "POST", "/api/students" },
        { "POST", "/api/classes/1/enrolments" },
        { "POST", "/api/enrolments/1/withdraw" },
        { "PUT", "/api/classes/1/sessions/2027-01-18/attendance/1" },
        { "POST", "/api/credits/1/book" },
        { "POST", "/api/auth/sign-out" },
        { "GET", "/api/staff" },
        { "POST", "/api/staff" },
        { "POST", "/api/staff/1/password" },
        { "POST", "/api/staff/1/disable" },
        { "GET", "/api/manage/teachers" },
        { "GET", "/api/manage/rooms" },
        { "PUT", "/api/teachers/1" },
        { "POST", "/api/teachers/1/retire" },
        { "PUT", "/api/rooms/1" },
        { "POST", "/api/rooms/1/unretire" },
    };

    [Theory]
    [MemberData(nameof(ProtectedEndpoints))]
    public async Task Without_signing_in_every_api_answers_401(string method, string url)
    {
        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c); // a valid token is not a sign-in
        using var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = method == "GET" ? null : JsonContent.Create(new { }) };
        using var res = await c.SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/students")]
    [InlineData("/classes/1/attendance")]
    [InlineData("/manage")]
    [InlineData("/staff")]
    public async Task Staff_pages_send_anonymous_visitors_to_the_sign_in_page(string url)
    {
        using var c = Anonymous();
        using var res = await c.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
        Assert.StartsWith("/login?ReturnUrl=", res.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_the_sign_in_page_and_its_stylesheet_are_open()
    {
        using var c = Anonymous();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri("/health", UriKind.Relative))).StatusCode);
        using var login = await c.GetAsync(new Uri("/login", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var html = await login.Content.ReadAsStringAsync();
        Assert.Contains("Staff sign-in", html, StringComparison.Ordinal);
        var css = CssLink().Match(html).Groups[1].Value;
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri(css, UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Passwords_are_stored_only_as_hashes_and_user_names_ignore_case()
    {
        var name = NewName("hash");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Admin, null);
        await using (var db = app.NewDb())
        {
            var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
            Assert.DoesNotContain(password, row.PasswordHash, StringComparison.Ordinal);
            Assert.StartsWith("AQAAAA", row.PasswordHash, StringComparison.Ordinal); // Identity v3 format (PBKDF2)
        }

        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c);
        using var res = await SignInAsync(c, $"  {name.ToUpperInvariant()} ", password);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var me = await c.GetFromJsonAsync<StaffProfile>("/api/auth/me", ApiFixture.Json);
        Assert.Equal((name, StaffRole.Admin), (me!.UserName, me.Role));
    }

    [Fact]
    public async Task Wrong_password_and_unknown_user_get_the_same_answer()
    {
        var name = NewName("same");
        await ApiFixture.CreateAccountAsync(app.Factory, name, NewPassword(), StaffRole.Admin, null);
        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c);
        using var wrong = await SignInAsync(c, name, "not-the-password");
        using var unknown = await SignInAsync(c, NewName("nobody"), "not-the-password");
        using var empty = await c.PostAsJsonAsync("/api/auth/sign-in", new { }, ApiFixture.Json);
        Assert.All(new[] { wrong, unknown, empty }, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.Equal(await DetailAsync(wrong), await DetailAsync(unknown));
        Assert.Null(c.DefaultRequestHeaders.Contains("Cookie") ? "cookie" : null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_for_fifteen_minutes()
    {
        var clock = new MovableClock(Start);
        using var factory = EnrolmentKit.WithClock(app, clock);
        var name = NewName("lock");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(factory, name, password, StaffRole.Admin, null);
        using var c = Anonymous(factory);
        await ApiFixture.UseCsrfAsync(c);
        for (var i = 0; i < SignInRules.MaxFailures; i++)
        {
            using var r = await SignInAsync(c, name, "wrong-password");
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        using (var locked = await SignInAsync(c, name, password))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode); // right password, but the account waits
            Assert.Equal(AuthEndpoints.WrongDetail, await DetailAsync(locked));
        }

        clock.Advance(TimeSpan.FromMinutes(14));
        using (var still = await SignInAsync(c, name, password))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, still.StatusCode);
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        using var ok = await SignInAsync(c, name, password);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        await using var db = app.NewDb();
        var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
        Assert.Equal((0, (DateTimeOffset?)null), (row.FailedSignIns, row.LockedUntil));
    }

    [Fact]
    public async Task Wrong_passwords_racing_for_one_account_all_count()
    {
        var name = NewName("race");
        await ApiFixture.CreateAccountAsync(app.Factory, name, NewPassword(), StaffRole.Admin, null);
        var clients = new List<HttpClient>();
        for (var i = 0; i < 8; i++)
        {
            var c = Anonymous();
            await ApiFixture.UseCsrfAsync(c);
            clients.Add(c);
        }

        var codes = await AllAtOnceAsync(clients.Count, async i =>
        {
            using var r = await SignInAsync(clients[i], name, $"wrong-{i}");
            return r.StatusCode;
        });

        Assert.All(codes, s => Assert.Equal(HttpStatusCode.Unauthorized, s));
        await using var db = app.NewDb();
        var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
        Assert.NotNull(row.LockedUntil); // 8 wrong at once: the 5th locks it (no lost counts)
        clients.ForEach(c => c.Dispose());
    }

    [Fact]
    public async Task Too_many_wrong_sign_ins_from_one_client_are_throttled_with_retry_after()
    {
        using var factory = app.Factory.WithWebHostBuilder(b => b.UseSetting("SignIn:FailuresPerClient", "3"));
        var name = NewName("throttle");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(factory, name, password, StaffRole.Admin, null);
        using var c = Anonymous(factory);
        await ApiFixture.UseCsrfAsync(c);
        for (var i = 0; i < 3; i++)
        {
            using var r = await SignInAsync(c, NewName("guess"), "wrong-password"); // different accounts each time
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        }

        using var blocked = await SignInAsync(c, name, password);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    [Fact]
    public async Task Writes_need_the_antiforgery_header_of_the_signed_in_user()
    {
        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c);
        var anonymousToken = c.DefaultRequestHeaders.GetValues(StaffAuthSetup.CsrfHeader).Single();
        using (var res = await SignInAsync(c, ApiFixture.AdminUserName, app.AdminPassword))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var body = new { name = $"Subject {Guid.NewGuid():N}"[..20] };

        // Still sending the token fetched before signing in: refused.
        using (var stale = await c.PostAsJsonAsync("/api/subjects", body, ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
            Assert.Equal("Missing or stale security token", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }

        c.DefaultRequestHeaders.Remove(StaffAuthSetup.CsrfHeader);
        using (var none = await c.PostAsJsonAsync("/api/subjects", body, ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri("/api/subjects", UriKind.Relative))).StatusCode); // reads need no token
        await ApiFixture.UseCsrfAsync(c);
        Assert.NotEqual(anonymousToken, c.DefaultRequestHeaders.GetValues(StaffAuthSetup.CsrfHeader).Single());
        using var ok = await c.PostAsJsonAsync("/api/subjects", body, ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Turning_an_account_off_or_changing_its_stamp_ends_its_sessions()
    {
        var name = NewName("off");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Admin, null);
        using var a = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        using var b = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);

        await using (var db = app.NewDb())
        {
            var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
            row.SecurityStamp = StaffAccounts.NewStamp(); // e.g. password changed
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await a.GetAsync(new Uri("/api/classes", UriKind.Relative))).StatusCode);
        using var again = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync(new Uri("/api/classes", UriKind.Relative))).StatusCode);

        await using (var db = app.NewDb())
        {
            var row = await db.StaffUsers.SingleAsync(u => u.UserName == name);
            row.IsActive = false;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await again.GetAsync(new Uri("/api/classes", UriKind.Relative))).StatusCode);
        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c);
        using var res = await SignInAsync(c, name, password);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Retiring_a_teacher_shuts_their_account_out_and_ends_their_sessions()
    {
        int teacherId;
        await using (var db = app.NewDb())
        {
            var teacher = new Teacher { Name = NewName("Cikgu Retired") };
            db.Teachers.Add(teacher);
            await db.SaveChangesAsync();
            teacherId = teacher.Id;
        }

        var name = NewName("retired");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Teacher, teacherId);
        using var open = await ApiFixture.SignedInClientAsync(app.Factory, name, password);
        Assert.Equal(HttpStatusCode.OK, (await open.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);

        await using (var db = app.NewDb())
        {
            var teacher = await db.Teachers.SingleAsync(t => t.Id == teacherId);
            teacher.IsActive = false; // the account row itself stays turned on
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await open.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
        using var c = Anonymous();
        await ApiFixture.UseCsrfAsync(c);
        using var res = await SignInAsync(c, name, password);
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(AuthEndpoints.WrongDetail, await DetailAsync(res));
    }

    [Fact]
    public async Task Signing_out_ends_the_session_and_an_unused_session_expires()
    {
        var clock = new MovableClock(Start);
        using var factory = EnrolmentKit.WithClock(app, clock).WithWebHostBuilder(b => b.UseSetting("SignIn:SessionHours", "10"));
        var name = NewName("out");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(factory, name, password, StaffRole.Admin, null);

        using var a = await ApiFixture.SignedInClientAsync(factory, name, password);
        using (var res = await a.PostAsync(new Uri("/api/auth/sign-out", UriKind.Relative), null))
        {
            Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await a.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);

        using var b = await ApiFixture.SignedInClientAsync(factory, name, password);
        clock.Advance(TimeSpan.FromHours(9));
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode); // used: slides on
        clock.Advance(TimeSpan.FromHours(10).Add(TimeSpan.FromMinutes(1)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task A_teacher_sees_and_marks_only_their_own_classes()
    {
        using var k = await NewAsync(app);
        var own = await k.ClassAsync(DayOfWeek.Monday, capacity: 5); // the kit's classes are Teacher2's
        var other = await k.Kit.PostAsync<ClassView>("/api/classes",
            k.Kit.Setup.Class(DayOfWeek.Monday, "19:00", "19:45", teacherId: k.Kit.Setup.TeacherId, roomId: k.Kit.Setup.RoomId, capacity: 5, name: $"{k.Level} other") with { Level = k.Level });
        var student = await k.EnrolledStudentAsync(own.Id);
        var otherStudent = await k.EnrolledStudentAsync(other.Id);
        var credit = await k.CreditAsync(other.Id, otherStudent.Id);

        var name = NewName("teacher");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(k.Factory, name, password, StaffRole.Teacher, k.Kit.Setup.Teacher2Id);
        using var t = await ApiFixture.SignedInClientAsync(k.Factory, name, password);

        // Sees: own classes only, whatever filter is asked for.
        var list = await t.GetFromJsonAsync<List<ClassView>>("/api/classes", ApiFixture.Json);
        Assert.Contains(list!, c => c.Id == own.Id);
        Assert.All(list!, c => Assert.Equal(k.Kit.Setup.Teacher2Id, c.Teacher.Id));
        Assert.Empty((await t.GetFromJsonAsync<List<ClassView>>($"/api/classes?teacherId={k.Kit.Setup.TeacherId}", ApiFixture.Json))!);
        var week = await t.GetFromJsonAsync<Timetable>("/api/timetable?weekOf=2027-01-18", ApiFixture.Json);
        Assert.All(week!.Days.SelectMany(d => d.Classes), c => Assert.Equal(k.Kit.Setup.Teacher2Id, c.Teacher.Id));
        Assert.Equal(HttpStatusCode.OK, (await t.GetAsync(new Uri($"/api/classes/{own.Id}", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await t.GetAsync(new Uri($"/api/classes/{own.Id}/roster", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await t.GetAsync(new Uri($"/api/classes/{own.Id}/sessions/2027-01-18", UriKind.Relative))).StatusCode);

        // Marks own class.
        using (var mark = await t.PutAsJsonAsync($"/api/classes/{own.Id}/sessions/2027-01-18/attendance/{student.Id}", new MarkInput(AttendanceMark.Late), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, mark.StatusCode);
        }

        // Another teacher's class: 403 for reads and the mark, and nothing written.
        foreach (var url in new[] { $"/api/classes/{other.Id}", $"/api/classes/{other.Id}/roster", $"/api/classes/{other.Id}/sessions", $"/api/classes/{other.Id}/sessions/2027-01-18" })
        {
            using var res = await t.GetAsync(new Uri(url, UriKind.Relative));
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        using (var mark = await t.PutAsJsonAsync($"/api/classes/{other.Id}/sessions/2027-01-18/attendance/{otherStudent.Id}", new MarkInput(AttendanceMark.Present), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.Forbidden, mark.StatusCode);
            Assert.Equal("Not your class", (await mark.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        }

        await using (var db = app.NewDb())
        {
            Assert.Equal(AttendanceMark.Absent, (await db.Attendance.SingleAsync(a => a.ClassId == other.Id && a.StudentId == otherStudent.Id)).Mark);
        }

        // Front-desk work is admin only.
        var forbidden = new (string Method, string Url, object? Body)[]
        {
            ("POST", "/api/classes", k.Kit.Setup.Class(DayOfWeek.Sunday, "08:00", "09:00")),
            ("PUT", $"/api/classes/{own.Id}", k.Kit.Setup.Class() with { Version = own.Version }),
            ("POST", "/api/classes/check", k.Kit.Setup.Class()),
            ("POST", "/api/subjects", new { name = "Teacher-made subject" }),
            ("POST", "/api/rooms", new { name = "Teacher room", seats = 4 }),
            ("GET", "/api/students", null),
            ("POST", "/api/students", new { name = "X (demo)", schoolLevel = "Form 4", guardianId = 1 }),
            ("GET", "/api/students/left", null),
            ("PUT", $"/api/students/{otherStudent.Id}", new { name = "X (demo)", schoolLevel = "Form 4", guardianId = 1 }),
            ("POST", $"/api/students/{otherStudent.Id}/deactivate", null),
            ("POST", $"/api/students/{otherStudent.Id}/reactivate", null),
            ("POST", $"/api/classes/{own.Id}/enrolments", new EnrolInput(otherStudent.Id)),
            ("POST", "/api/enrolments/1/withdraw", null),
            ("GET", $"/api/students/{otherStudent.Id}/credits", null),
            ("POST", $"/api/credits/{credit.Id}/book", new BookInput(own.Id, Jan25)),
        };
        foreach (var (method, url, body) in forbidden)
        {
            using var req = new HttpRequestMessage(new HttpMethod(method), url) { Content = body is null ? null : JsonContent.Create(body, options: ApiFixture.Json) };
            using var res = await t.SendAsync(req);
            Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"{method} {url} -> {(int)res.StatusCode}");
        }

        await using var after = app.NewDb();
        Assert.Equal(CreditStatus.Open, (await after.MakeUpCredits.SingleAsync(c => c.Id == credit.Id)).Status);
        Assert.False(await after.Enrolments.AnyAsync(e => e.ClassId == own.Id && e.StudentId == otherStudent.Id));
    }

    [Fact]
    public async Task A_teacher_is_kept_out_of_the_front_desk_pages()
    {
        using var k = await NewAsync(app);
        var name = NewName("tpages");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(k.Factory, name, password, StaffRole.Teacher, k.Kit.Setup.Teacher2Id);
        using var c = k.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await ApiFixture.UseCsrfAsync(c);
        (await SignInAsync(c, name, password)).EnsureSuccessStatusCode();

        foreach (var url in new[] { "/students", "/classes/new", "/classes/1", "/classes/1/next-term", "/manage", "/staff" })
        {
            using var res = await c.GetAsync(new Uri(url, UriKind.Relative));
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.StartsWith("/denied", res.Headers.Location!.PathAndQuery, StringComparison.Ordinal);
        }

        var denied = await c.GetStringAsync(new Uri("/denied", UriKind.Relative));
        Assert.Contains("Not for this account", denied, StringComparison.Ordinal);
        Assert.Contains(name, denied, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_teacher_gets_their_own_timetable_a_read_only_roster_and_marking_without_front_desk_actions()
    {
        using var k = await NewAsync(app);
        var own = await k.ClassAsync(DayOfWeek.Monday, capacity: 5); // Teacher2's
        var other = await k.Kit.PostAsync<ClassView>("/api/classes",
            k.Kit.Setup.Class(DayOfWeek.Monday, "19:00", "19:45", teacherId: k.Kit.Setup.TeacherId, roomId: k.Kit.Setup.RoomId, capacity: 5, name: $"{k.Level} other") with { Level = k.Level });
        var mine = await k.Kit.NewStudentAsync("Mine Student (demo)");
        Assert.Equal(EnrolmentStatus.Enrolled, (await k.Kit.EnrolAsync(own.Id, mine.Id)).Status);
        await k.CreditAsync(own.Id, mine.Id); // absent 18 Jan: an open credit an admin could book
        var theirs = await k.Kit.NewStudentAsync("Theirs Student (demo)");
        await k.Kit.EnrolAsync(other.Id, theirs.Id);

        var name = NewName("tscreens");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(k.Factory, name, password, StaffRole.Teacher, k.Kit.Setup.Teacher2Id);
        using var t = await ApiFixture.SignedInClientAsync(k.Factory, name, password);

        var timetable = await t.GetStringAsync(new Uri("/?week=2027-01-18&day=Monday", UriKind.Relative));
        Assert.Contains("My timetable", timetable, StringComparison.Ordinal);
        Assert.Contains(own.Name, timetable, StringComparison.Ordinal);
        Assert.DoesNotContain(other.Name, timetable, StringComparison.Ordinal);
        Assert.DoesNotContain("+ New class", timetable, StringComparison.Ordinal);
        Assert.Contains($"href=\"/classes/{own.Id}/attendance\"", timetable, StringComparison.Ordinal);
        Assert.DoesNotContain(">Students<", timetable, StringComparison.Ordinal);

        var roster = await t.GetStringAsync(new Uri($"/classes/{own.Id}/roster", UriKind.Relative));
        Assert.Contains("Mine Student (demo)", roster, StringComparison.Ordinal);
        foreach (var adminOnly in new[] { "Enrol a student", "Edit class", "Withdraw", ">Accept<" })
        {
            Assert.DoesNotContain(adminOnly, roster, StringComparison.Ordinal);
        }

        var sheet = await t.GetStringAsync(new Uri($"/classes/{own.Id}/attendance/2027-01-18", UriKind.Relative));
        Assert.Contains("Mine Student (demo)", sheet, StringComparison.Ordinal);
        Assert.Contains("aria-pressed=\"true\"", sheet, StringComparison.Ordinal); // the absence is shown pressed
        Assert.DoesNotContain("Book make-up", sheet, StringComparison.Ordinal);

        foreach (var url in new[] { $"/classes/{other.Id}/roster", $"/classes/{other.Id}/attendance/2027-01-18" })
        {
            var html = await t.GetStringAsync(new Uri(url, UriKind.Relative));
            Assert.Contains("Not your class", html, StringComparison.Ordinal);
            Assert.DoesNotContain("Theirs Student (demo)", html, StringComparison.Ordinal);
        }

        // The same pages as an admin still offer the front-desk actions.
        var adminSheet = await k.Client.GetStringAsync(new Uri($"/classes/{own.Id}/attendance/2027-01-18", UriKind.Relative));
        Assert.Contains("Book make-up", adminSheet, StringComparison.Ordinal);
        var adminRoster = await k.Client.GetStringAsync(new Uri($"/classes/{own.Id}/roster", UriKind.Relative));
        Assert.Contains("Enrol a student", adminRoster, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_in_form_signs_in_and_only_returns_to_local_pages()
    {
        var name = NewName("form");
        var password = NewPassword();
        await ApiFixture.CreateAccountAsync(app.Factory, name, password, StaffRole.Admin, null);

        async Task<HttpResponseMessage> PostFormAsync(HttpClient c, string returnUrl, string pw)
        {
            var page = await c.GetStringAsync(new Uri($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}", UriKind.Relative));
            var token = AntiforgeryField().Match(page).Groups[1].Value;
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "sign-in",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
                ["Input.UserName"] = name,
                ["Input.Password"] = pw,
            });
            return await c.PostAsync(new Uri($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}", UriKind.Relative), form);
        }

        using (var c = Anonymous())
        {
            using var wrong = await PostFormAsync(c, "/students", "wrong-password");
            Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
            Assert.Contains("Wrong user name or password", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
        }

        using (var c = Anonymous())
        {
            using var ok = await PostFormAsync(c, "/students", password);
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            Assert.Equal(new Uri("http://localhost/students"), new Uri(new Uri("http://localhost/"), ok.Headers.Location!));
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode);
        }

        foreach (var evil in new[] { "//evil.example/x", "https://evil.example/", "/\\evil.example", "/\t/evil.example", "/login" })
        {
            using var c = Anonymous();
            using var res = await PostFormAsync(c, evil, password);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal(new Uri("http://localhost/"), new Uri(new Uri("http://localhost/"), res.Headers.Location!));
        }
    }

    [Fact]
    public async Task The_sign_out_form_needs_its_antiforgery_field()
    {
        using var c = await ApiFixture.SignedInClientAsync(app.Factory, ApiFixture.AdminUserName, app.AdminPassword);
        var header = c.DefaultRequestHeaders.GetValues(StaffAuthSetup.CsrfHeader).Single();
        c.DefaultRequestHeaders.Remove(StaffAuthSetup.CsrfHeader); // a cross-site form post has neither the header nor the field
        using var res = await c.PostAsync(new Uri("/account/sign-out", UriKind.Relative), new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode); // still signed in

        using var withField = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = header });
        using var ok = await c.PostAsync(new Uri("/account/sign-out", UriKind.Relative), withField);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync(new Uri("/api/auth/me", UriKind.Relative))).StatusCode); // signed out
    }

    [GeneratedRegex("<link rel=\"stylesheet\" href=\"([^\"]+)\"")]
    private static partial Regex CssLink();

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}
