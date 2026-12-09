using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Term roll-over through the API. The clock is pinned by <see cref="SessionKit"/> (Wednesday 20 Jan 2027, Malaysia
/// time), so "tomorrow at the earliest" never depends on the day the tests run. Classes meet on Mondays from 4 Jan.
/// </summary>
public sealed class RolloverApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly Mar22 = new(2027, 3, 22); // Monday
    private static readonly DateOnly Mar21 = new(2027, 3, 21);
    private static readonly DateOnly May31 = new(2027, 5, 31);

    private static RolloverInput Next(ClassView c, DateOnly? startsOn = null, int? capacity = null, bool carryWaiting = true, uint? version = 0) =>
        new(startsOn ?? Mar22, May31, capacity, carryWaiting, version == 0 ? c.Version : version);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, int classId, RolloverInput input, bool check = false) =>
        client.PostAsJsonAsync($"/api/classes/{classId}/rollover{(check ? "/check" : "")}", input, ApiFixture.Json);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode status)
    {
        Assert.Equal(status, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Errors(JsonElement problem, string field) =>
        [.. problem.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public async Task Continues_the_class_with_its_students_and_ends_the_old_one_the_day_before()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 2);
        var a = await k.EnrolledStudentAsync(old.Id);
        var b = await k.EnrolledStudentAsync(old.Id);
        var w1 = await k.Kit.NewStudentAsync();
        var w2 = await k.Kit.NewStudentAsync();
        await k.Kit.EnrolAsync(old.Id, w1.Id);
        k.Clock.Advance(TimeSpan.FromMinutes(1));
        await k.Kit.EnrolAsync(old.Id, w2.Id);

        using var res = await PostAsync(k.Client, old.Id, Next(old));

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var done = (await res.Content.ReadFromJsonAsync<RolloverDone>(ApiFixture.Json))!;
        Assert.Equal($"/api/classes/{done.Class.Id}", res.Headers.Location?.OriginalString);
        Assert.NotEqual(old.Id, done.Class.Id);
        Assert.Equal((old.Name, old.Level, old.Subject, old.Teacher, old.Room, old.Day, old.Start, old.End, old.Capacity),
            (done.Class.Name, done.Class.Level, done.Class.Subject, done.Class.Teacher, done.Class.Room, done.Class.Day, done.Class.Start, done.Class.End, done.Class.Capacity));
        Assert.Equal((Mar22, (DateOnly?)May31), (done.Class.StartsOn, done.Class.EndsOn));
        Assert.Equal(Mar21, done.From.EndsOn);
        Assert.Equal((2, 2, 0), (done.Enrolled, done.Waiting, done.Skipped));

        var roster = await k.Kit.RosterAsync(done.Class.Id);
        Assert.Equal([a.Id, b.Id], roster.Enrolled.Select(p => p.Student.Id).Order());
        Assert.Equal([w1.Id, w2.Id], roster.Waiting.Select(p => p.Student.Id)); // queue order kept
        Assert.Empty(roster.Offered);

        // The old class keeps its students (history) and its sessions up to 15 Mar.
        var oldRoster = await k.Kit.RosterAsync(old.Id);
        Assert.Equal(2, oldRoster.Enrolled.Count);
        await using var db = app.NewDb();
        var oldRow = await db.Classes.AsNoTracking().SingleAsync(c => c.Id == old.Id);
        Assert.Equal(new DateOnly(2027, 3, 15), oldRow.LastSession);
        Assert.Equal(old.Id, (await db.Classes.AsNoTracking().SingleAsync(c => c.Id == done.Class.Id)).RolledFromId);
    }

    [Fact]
    public async Task More_seats_in_the_new_term_go_to_the_head_of_the_queue()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 1);
        await k.EnrolledStudentAsync(old.Id);
        var w1 = await k.Kit.NewStudentAsync();
        var w2 = await k.Kit.NewStudentAsync();
        await k.Kit.EnrolAsync(old.Id, w1.Id);
        k.Clock.Advance(TimeSpan.FromMinutes(1));
        await k.Kit.EnrolAsync(old.Id, w2.Id);

        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{old.Id}/rollover", Next(old, capacity: 2));

        Assert.Equal(2, done.Class.Capacity);

        // Settled in the roll-over itself (not only when the roster is read next).
        await using (var db = app.NewDb())
        {
            var offered = await db.Enrolments.AsNoTracking().SingleAsync(e => e.ClassId == done.Class.Id && e.Status == EnrolmentStatus.Offered);
            Assert.Equal(w1.Id, offered.StudentId);
        }

        var roster = await k.Kit.RosterAsync(done.Class.Id);
        Assert.Equal(w1.Id, Assert.Single(roster.Offered).Student.Id);
        Assert.Equal(w2.Id, Assert.Single(roster.Waiting).Student.Id);
    }

    [Fact]
    public async Task Waiting_list_can_stay_behind_and_inactive_students_are_skipped()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 2);
        var keep = await k.EnrolledStudentAsync(old.Id);
        var gone = await k.EnrolledStudentAsync(old.Id);
        var waiting = await k.Kit.NewStudentAsync();
        await k.Kit.EnrolAsync(old.Id, waiting.Id);
        await using (var db = app.NewDb())
        {
            await db.Students.Where(s => s.Id == gone.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        }

        var preview = await k.Kit.PostAsync<RolloverPreview>($"/api/classes/{old.Id}/rollover/check", Next(old, carryWaiting: false));
        Assert.True(preview.Ok);
        Assert.Equal((1, 0, 1, (DateOnly?)Mar21), (preview.Enrolled, preview.Waiting, preview.Skipped, preview.OldEndsOn));

        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{old.Id}/rollover", Next(old, carryWaiting: false));
        var roster = await k.Kit.RosterAsync(done.Class.Id);
        Assert.Equal(keep.Id, Assert.Single(roster.Enrolled).Student.Id);
        Assert.Empty(roster.Waiting);
        Assert.Empty(roster.Offered);
    }

    [Fact]
    public async Task The_check_saves_nothing()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        await k.EnrolledStudentAsync(old.Id);

        var preview = await k.Kit.PostAsync<RolloverPreview>($"/api/classes/{old.Id}/rollover/check", Next(old));

        Assert.True(preview.Ok);
        Assert.Equal((1, 0, 0), (preview.Enrolled, preview.Waiting, preview.Skipped));
        Assert.Null(preview.RolledInto);
        var after = await k.Client.GetFromJsonAsync<ClassView>($"/api/classes/{old.Id}", ApiFixture.Json);
        Assert.Equal(old, after);
        await using var db = app.NewDb();
        Assert.False(await db.Classes.AnyAsync(c => c.RolledFromId == old.Id));
    }

    [Fact]
    public async Task A_class_is_continued_only_once()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{old.Id}/rollover", Next(old));

        using var again = await PostAsync(k.Client, old.Id, Next(done.From, startsOn: new DateOnly(2027, 6, 7)));
        var problem = await ProblemAsync(again, HttpStatusCode.Conflict);
        Assert.Equal("Already continued", problem.GetProperty("title").GetString());
        Assert.Equal(done.Class.Id, problem.GetProperty("rolledInto").GetInt32());

        var preview = await k.Kit.PostAsync<RolloverPreview>($"/api/classes/{old.Id}/rollover/check", Next(done.From, startsOn: new DateOnly(2027, 6, 7)));
        Assert.False(preview.Ok);
        Assert.Equal(done.Class.Id, preview.RolledInto);

        // The new class can itself be continued into the term after.
        using var next = await PostAsync(k.Client, done.Class.Id, Next(done.Class, startsOn: new DateOnly(2027, 6, 7)) with { EndsOn = null });
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
    }

    [Fact]
    public async Task Two_admins_continuing_at_once_make_one_new_class()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        await k.EnrolledStudentAsync(old.Id);

        var codes = await SessionKit.AllAtOnceAsync(6, async _ =>
        {
            using var res = await PostAsync(k.Client, old.Id, Next(old));
            return res.StatusCode;
        });

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Created));
        Assert.All(codes.Where(c => c != HttpStatusCode.Created), c => Assert.Equal(HttpStatusCode.Conflict, c));
        await using var db = app.NewDb();
        var created = await db.Classes.AsNoTracking().SingleAsync(c => c.RolledFromId == old.Id);
        Assert.Equal(1, await db.Enrolments.CountAsync(e => e.ClassId == created.Id));
    }

    [Theory]
    [InlineData("2027-01-20")] // today
    [InlineData("2027-01-11")] // a past session
    public async Task The_new_term_starts_tomorrow_at_the_earliest(string startsOn)
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);

        using var res = await PostAsync(k.Client, old.Id, Next(old, startsOn: DateOnly.Parse(startsOn, null)));

        var problem = await ProblemAsync(res, HttpStatusCode.BadRequest);
        Assert.Contains("The new term must start on 21 Jan 2027 or later.", Errors(problem, "startsOn"));
    }

    [Fact]
    public async Task The_new_term_must_start_after_the_first_session()
    {
        using var k = await SessionKit.NewAsync(app);
        var input = k.Kit.Setup.Class(DayOfWeek.Monday, "20:00", "21:00", teacherId: k.Kit.Setup.Teacher2Id, roomId: k.Kit.Setup.Room2Id, startsOn: new DateOnly(2027, 2, 1));
        var future = await k.Kit.PostAsync<ClassView>("/api/classes", input);

        using var res = await PostAsync(k.Client, future.Id, Next(future, startsOn: new DateOnly(2027, 2, 1)));

        var problem = await ProblemAsync(res, HttpStatusCode.BadRequest);
        Assert.Equal(["The new term must start after this class's first session on 1 Feb 2027."], Errors(problem, "startsOn"));
    }

    [Fact]
    public async Task A_booked_make_up_keeps_its_date_in_the_old_class()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        var other = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        var s = await k.EnrolledStudentAsync(other.Id);
        var credit = await k.CreditAsync(other.Id, s.Id);
        using (var booked = await k.BookAsync(credit.Id, old.Id, SessionKit.Jan25))
        {
            Assert.True(booked.IsSuccessStatusCode, await booked.Content.ReadAsStringAsync());
        }

        using var refused = await PostAsync(k.Client, old.Id, Next(old, startsOn: SessionKit.Jan25));
        var problem = await ProblemAsync(refused, HttpStatusCode.BadRequest);
        Assert.Equal(["Attendance is marked or a make-up is booked on 25 Jan 2027; start the new term after that date."], Errors(problem, "startsOn"));

        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{old.Id}/rollover", Next(old, startsOn: SessionKit.Jan25.AddDays(1)));
        Assert.Equal(SessionKit.Jan25, done.From.EndsOn);
    }

    [Fact]
    public async Task Marked_attendance_keeps_its_date_in_the_old_class()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 4);
        var s = await k.EnrolledStudentAsync(old.Id);
        await k.MarkOkAsync(old.Id, SessionKit.Jan18, s.Id, AttendanceMark.Present);

        // 18 Jan is in the past, so "tomorrow at the earliest" also fires; the record rule must be reported too.
        using var refused = await PostAsync(k.Client, old.Id, Next(old, startsOn: SessionKit.Jan18));
        var problem = await ProblemAsync(refused, HttpStatusCode.BadRequest);
        Assert.Contains("Attendance is marked or a make-up is booked on 18 Jan 2027; start the new term after that date.", Errors(problem, "startsOn"));
    }

    [Fact]
    public async Task Enrolled_students_must_fit_the_new_seats()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 3);
        await k.EnrolledStudentAsync(old.Id);
        await k.EnrolledStudentAsync(old.Id);
        await k.EnrolledStudentAsync(old.Id);

        using var res = await PostAsync(k.Client, old.Id, Next(old, capacity: 2));

        var problem = await ProblemAsync(res, HttpStatusCode.BadRequest);
        Assert.Equal(["3 enrolled students would carry over but the new class has only 2 seats."], Errors(problem, "capacity"));
    }

    [Fact]
    public async Task The_normal_class_rules_apply_to_the_new_class()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 3);

        using var res = await PostAsync(k.Client, old.Id, Next(old, capacity: 41) with { EndsOn = Mar22.AddDays(-1) });

        var problem = await ProblemAsync(res, HttpStatusCode.BadRequest);
        Assert.Single(Errors(problem, "capacity")); // the room has 40 seats
        Assert.Single(Errors(problem, "dates")); // ends before it starts
    }

    [Fact]
    public async Task A_clash_in_the_new_term_is_refused()
    {
        using var k = await SessionKit.NewAsync(app);
        var s = k.Kit.Setup;
        var old = await k.Kit.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Monday, "20:00", "21:00", endsOn: new DateOnly(2027, 3, 15)));
        var taken = await k.Kit.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Monday, "20:30", "21:30", roomId: s.Room2Id, startsOn: Mar22, name: "Other class"));

        var preview = await k.Kit.PostAsync<RolloverPreview>($"/api/classes/{old.Id}/rollover/check", Next(old));
        Assert.False(preview.Ok);
        Assert.Equal(["teacher"], Assert.Single(preview.Clashes, c => c.ClassId == taken.Id).Kinds);
        using var res = await PostAsync(k.Client, old.Id, Next(old));

        var problem = await ProblemAsync(res, HttpStatusCode.Conflict);
        Assert.Equal("Double-booked", problem.GetProperty("title").GetString());
        Assert.Equal(taken.Id, Assert.Single(problem.GetProperty("clashes").EnumerateArray()).GetProperty("classId").GetInt32());
        await using var db = app.NewDb();
        Assert.False(await db.Classes.AnyAsync(c => c.RolledFromId == old.Id));
    }

    [Fact]
    public async Task An_old_class_already_ending_before_the_new_term_keeps_its_dates()
    {
        using var k = await SessionKit.NewAsync(app);
        var s = k.Kit.Setup;
        var old = await k.Kit.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Monday, "20:00", "21:00", endsOn: new DateOnly(2027, 3, 12)));

        var done = await k.Kit.PostAsync<RolloverDone>($"/api/classes/{old.Id}/rollover", Next(old));

        Assert.Equal(old with { }, done.From);
    }

    [Fact]
    public async Task An_edit_meanwhile_or_a_missing_version_is_refused()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 3);
        using (var edit = await k.Client.PutAsJsonAsync($"/api/classes/{old.Id}",
            new ClassInput(old.Name, old.Level, old.Subject.Id, old.Teacher.Id, old.Room.Id, old.Day, old.Start, old.End, 4, old.StartsOn, old.EndsOn, old.Version), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        }

        using var stale = await PostAsync(k.Client, old.Id, Next(old));
        Assert.Equal("Changed by someone else", (await ProblemAsync(stale, HttpStatusCode.Conflict)).GetProperty("title").GetString());

        using var missing = await PostAsync(k.Client, old.Id, Next(old, version: null));
        Assert.Single(Errors(await ProblemAsync(missing, HttpStatusCode.BadRequest), "version"));

        using var unknown = await PostAsync(k.Client, int.MaxValue, Next(old));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var unknownCheck = await PostAsync(k.Client, int.MaxValue, Next(old), check: true);
        Assert.Equal(HttpStatusCode.NotFound, unknownCheck.StatusCode);
    }

    [Fact]
    public async Task Only_admins_may_continue_a_class()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 3);
        var password = $"pw-{Guid.NewGuid():N}";
        var userName = $"t{Guid.NewGuid():N}"[..12];
        await ApiFixture.CreateAccountAsync(k.Factory, userName, password, StaffRole.Teacher, k.Kit.Setup.Teacher2Id);
        using var teacher = await ApiFixture.SignedInClientAsync(k.Factory, userName, password);

        using var res = await PostAsync(teacher, old.Id, Next(old));
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        using var check = await PostAsync(teacher, old.Id, Next(old), check: true);
        Assert.Equal(HttpStatusCode.Forbidden, check.StatusCode);

        using var anonymous = k.Factory.CreateClient();
        await ApiFixture.UseCsrfAsync(anonymous);
        using var signedOut = await PostAsync(anonymous, old.Id, Next(old));
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        await using var db = app.NewDb();
        Assert.False(await db.Classes.AnyAsync(c => c.RolledFromId == old.Id));
    }

    [Fact]
    public async Task Problems_are_in_the_chosen_language()
    {
        using var k = await SessionKit.NewAsync(app);
        var old = await k.ClassAsync(DayOfWeek.Monday, capacity: 2);
        await k.EnrolledStudentAsync(old.Id);
        await k.EnrolledStudentAsync(old.Id);
        await using var scope = k.Factory.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<ClassService>();
        var input = Next(old, startsOn: Setup.TermStart, capacity: 1);

        using (new LocalizationTests.UiCulture(CentreCultures.Malay))
        {
            var p = (await svc.CheckRolloverAsync(old.Id, input, default))!;
            Assert.Contains("Penggal baharu mesti bermula pada 21 Jan 2027 atau selepasnya.", p.Problems["startsOn"]);
            Assert.Equal(["2 pelajar berdaftar akan dibawa ke kelas baharu tetapi kelas itu hanya ada 1 tempat."], p.Problems["capacity"]);
        }

        using (new LocalizationTests.UiCulture(CentreCultures.Chinese))
        {
            var p = (await svc.CheckRolloverAsync(old.Id, input, default))!;
            Assert.Contains("新学期最早只能从 2027年1月21日 开始。", p.Problems["startsOn"]);
            Assert.Contains("新学期必须在此班级第一堂课（2027年1月4日）之后开始。", p.Problems["startsOn"]);
            Assert.Equal(["将有 2 名已报名学生转入，但新班级只有 1 个名额。"], p.Problems["capacity"]);
        }
    }
}
