using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Parents;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Front desk corrects a student's details, marks a student as left (every live place ends, seats go to the queue,
/// open parent codes are cancelled, coming make-up bookings must be cancelled first) and brings one back.
/// </summary>
public sealed class StudentAdminTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static Task<HttpResponseMessage> EditAsync(HttpClient c, int id, object body) =>
        c.PutAsJsonAsync($"/api/students/{id}", body, ApiFixture.Json);

    private static Task<HttpResponseMessage> DeactivateAsync(HttpClient c, int id) =>
        c.PostAsync(new Uri($"/api/students/{id}/deactivate", UriKind.Relative), null);

    private static Task<HttpResponseMessage> ReactivateAsync(HttpClient c, int id) =>
        c.PostAsync(new Uri($"/api/students/{id}/reactivate", UriKind.Relative), null);

    private static async Task<T> OkAsync<T>(HttpResponseMessage res)
    {
        using (res)
        {
            Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
            return (await res.Content.ReadFromJsonAsync<T>(ApiFixture.Json))!;
        }
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        using (res)
        {
            Assert.Equal(expected, res.StatusCode);
            return await res.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [Fact]
    public async Task Front_desk_corrects_name_school_year_and_guardian()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 5);
        var s = await kit.NewStudentAsync("Typo Nme (demo)");
        await kit.EnrolAsync(cls.Id, s.Id);
        var other = await kit.NewStudentAsync("Other Pupil (demo)");

        var edited = await OkAsync<StudentView>(await EditAsync(app.Client, s.Id, new StudentEdit("  Typo Name (demo) ", "Form 5", other.Guardian.Id)));
        Assert.Equal(("Typo Name (demo)", "Form 5", other.Guardian.Id), (edited.Name, edited.SchoolLevel, edited.Guardian.Id));
        Assert.Equal("Typo Name (demo)", (await kit.RosterAsync(cls.Id)).Enrolled.Single().Student.Name); // the place stays

        var bad = await ProblemAsync(await EditAsync(app.Client, s.Id, new StudentEdit(" ", new string('x', 41), 987654)), HttpStatusCode.BadRequest);
        var errors = bad.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("schoolLevel", out _));
        Assert.True(errors.TryGetProperty("guardianId", out _));

        // Same guardian already has a student with that name.
        var dup = await ProblemAsync(await EditAsync(app.Client, s.Id, new StudentEdit("Other Pupil (demo)", "Form 4", other.Guardian.Id)), HttpStatusCode.Conflict);
        Assert.Contains("already has a student called Other Pupil (demo)", dup.GetProperty("detail").GetString(), StringComparison.Ordinal);
        using var missing = await EditAsync(app.Client, 987654, new StudentEdit("X (demo)", "Form 4", other.Guardian.Id));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Marking_as_left_ends_every_place_and_gives_the_seat_to_the_queue()
    {
        using var k = await NewAsync(app);
        var full = await k.ClassAsync(DayOfWeek.Monday, capacity: 1);
        var other = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 1);
        var leaver = await k.EnrolledStudentAsync(full.Id);
        var next = await k.Kit.NewStudentAsync();
        Assert.Equal(EnrolmentStatus.Waiting, (await k.Kit.EnrolAsync(full.Id, next.Id)).Status);
        await k.EnrolledStudentAsync(other.Id);
        Assert.Equal(EnrolmentStatus.Waiting, (await k.Kit.EnrolAsync(other.Id, leaver.Id)).Status);
        var code = await k.Kit.PostAsync<ParentCodeIssued>($"/api/students/{leaver.Id}/parent-codes", new ParentCodeInput(null));

        var left = await OkAsync<LeftResult>(await DeactivateAsync(k.Client, leaver.Id));
        Assert.Equal(leaver.Id, left.Student.Id);
        Assert.Equal([(full.Id, EnrolmentStatus.Enrolled), (other.Id, EnrolmentStatus.Waiting)], left.Ended.Select(e => (e.ClassId, e.Was)).Order().ToList());
        Assert.Equal(1, left.CodesRevoked);

        await using (var db = app.NewDb())
        {
            // Straight from the database (reading the roster would settle the class itself): the freed seat is
            // already offered to the next in the queue.
            Assert.Equal(EnrolmentStatus.Offered, (await db.Enrolments.SingleAsync(e => e.ClassId == full.Id && e.StudentId == next.Id)).Status);
        }

        var roster = await k.Kit.RosterAsync(full.Id);
        Assert.Empty(roster.Enrolled);
        Assert.Equal(next.Id, roster.Offered.Single().Student.Id);
        Assert.DoesNotContain((await k.Kit.RosterAsync(other.Id)).Waiting, p => p.Student.Id == leaver.Id);

        var list = await k.Client.GetFromJsonAsync<List<StudentView>>("/api/students", ApiFixture.Json);
        Assert.DoesNotContain(list!, x => x.Id == leaver.Id);
        Assert.Contains((await k.Client.GetFromJsonAsync<List<StudentView>>("/api/students/left", ApiFixture.Json))!, x => x.Id == leaver.Id);

        await using (var db = app.NewDb())
        {
            Assert.All(await db.Enrolments.Where(e => e.StudentId == leaver.Id).ToListAsync(), e => Assert.Equal(EnrolmentStatus.Withdrawn, e.Status));
            Assert.NotNull((await db.ParentCodes.SingleAsync(c => c.Id == code.Id)).RevokedAt);
        }

        // Cannot be enrolled while gone; marking again changes nothing.
        using (var enrol = await k.Client.PostAsJsonAsync($"/api/classes/{other.Id}/enrolments", new EnrolInput(leaver.Id), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.BadRequest, enrol.StatusCode);
        }

        var again = await OkAsync<LeftResult>(await DeactivateAsync(k.Client, leaver.Id));
        Assert.Empty(again.Ended);
        Assert.Equal(0, again.CodesRevoked);
        using var missing = await DeactivateAsync(k.Client, 987654);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_coming_make_up_booking_must_be_cancelled_first_and_nothing_changes_until_then()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5);
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);
        (await k.BookAsync(credit.Id, wednesday.Id, Jan27)).EnsureSuccessStatusCode().Dispose();

        var blocked = await ProblemAsync(await DeactivateAsync(k.Client, s.Id), HttpStatusCode.Conflict);
        Assert.Contains(wednesday.Name, blocked.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Contains("Cancel them on the attendance page first", blocked.GetProperty("detail").GetString(), StringComparison.Ordinal);
        var booking = blocked.GetProperty("bookings")[0];
        Assert.Equal((credit.Id, wednesday.Id, "2027-01-27"), (booking.GetProperty("creditId").GetInt32(), booking.GetProperty("classId").GetInt32(), booking.GetProperty("date").GetString()));
        Assert.Single((await k.Kit.RosterAsync(monday.Id)).Enrolled); // still enrolled
        Assert.Contains((await k.Client.GetFromJsonAsync<List<StudentView>>("/api/students", ApiFixture.Json))!, x => x.Id == s.Id);

        // A booking in the past does not count: once the session has passed, leaving works.
        k.Clock.Advance(TimeSpan.FromDays(8));
        var left = await OkAsync<LeftResult>(await DeactivateAsync(k.Client, s.Id));
        Assert.Equal(monday.Id, left.Ended.Single().ClassId);
    }

    [Fact]
    public async Task Bringing_back_lists_the_student_again_without_the_old_places()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 5);
        var s = await kit.NewStudentAsync();
        await kit.EnrolAsync(cls.Id, s.Id);
        await OkAsync<LeftResult>(await DeactivateAsync(app.Client, s.Id));

        var back = await OkAsync<StudentView>(await ReactivateAsync(app.Client, s.Id));
        Assert.Equal(s.Id, back.Id);
        Assert.Contains((await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students", ApiFixture.Json))!, x => x.Id == s.Id);
        Assert.DoesNotContain((await app.Client.GetFromJsonAsync<List<StudentView>>("/api/students/left", ApiFixture.Json))!, x => x.Id == s.Id);
        Assert.Empty((await kit.RosterAsync(cls.Id)).Enrolled); // old place stays ended
        Assert.Equal(EnrolmentStatus.Enrolled, (await kit.EnrolAsync(cls.Id, s.Id)).Status); // can join again
        await OkAsync<StudentView>(await ReactivateAsync(app.Client, s.Id)); // already back: fine
        using var missing = await ReactivateAsync(app.Client, 987654);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Enrolment_waits_for_the_student_lock_and_then_sees_that_the_student_left()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 5);
        var s = await kit.NewStudentAsync();

        // Play the part of a "mark as left" that is half way: it holds the student lock and has turned the student off.
        await using var db = app.NewDb();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StudentAdmin.StudentLockKey}, {s.Id})");
        await db.Database.ExecuteSqlAsync($"UPDATE students SET is_active = false WHERE id = {s.Id}");

        var enrol = app.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(s.Id), ApiFixture.Json);
        await Task.Delay(800);
        Assert.False(enrol.IsCompleted, "enrolment went ahead while the student was locked");
        await tx.CommitAsync();

        using var res = await enrol;
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode); // it read "left" after the lock, so no place was made
        Assert.Empty((await kit.RosterAsync(cls.Id)).Enrolled);
    }

    [Fact]
    public async Task Leaving_and_enrolling_at_the_same_moment_never_leave_a_gone_student_in_a_class()
    {
        var kit = new EnrolmentKit(app.Client, await app.NewSetupAsync(seats: 40));
        var classes = new[] { await kit.NewClassAsync(capacity: 30), await kit.NewClassAsync(capacity: 30), await kit.NewClassAsync(capacity: 30) };
        for (var round = 0; round < 8; round++)
        {
            var s = await kit.NewStudentAsync();
            await kit.EnrolAsync(classes[0].Id, s.Id);
            var results = await AllAtOnceAsync(3, async i => i == 0
                ? (int)(await DeactivateAsync(app.Client, s.Id)).StatusCode
                : (int)(await app.Client.PostAsJsonAsync($"/api/classes/{classes[i].Id}/enrolments", new EnrolInput(s.Id), ApiFixture.Json)).StatusCode);
            Assert.Equal(200, results[0]);
            Assert.All(results.Skip(1), code => Assert.True(code is 201 or 400, $"enrol -> {code}"));

            await using var db = app.NewDb();
            var live = await db.Enrolments.CountAsync(e => e.StudentId == s.Id
                && (e.Status == EnrolmentStatus.Waiting || e.Status == EnrolmentStatus.Offered || e.Status == EnrolmentStatus.Enrolled));
            Assert.False((await db.Students.SingleAsync(x => x.Id == s.Id)).IsActive);
            Assert.Equal(0, live);
        }
    }
}
