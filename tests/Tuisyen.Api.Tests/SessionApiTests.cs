using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;
using static Tuisyen.Core.AttendanceMark;

namespace Tuisyen.Api.Tests;

public sealed class SessionApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        Assert.Equal(expected, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Taking_attendance_marks_each_student_and_an_absence_earns_a_credit()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var a = await k.EnrolledStudentAsync(cls.Id);
        var b = await k.EnrolledStudentAsync(cls.Id);
        var c = await k.EnrolledStudentAsync(cls.Id);

        var before = await k.SheetAsync(cls.Id, Jan18);
        Assert.True(before.CanMark);
        Assert.Equal(new DateOnly(2027, 1, 11), before.Previous);
        Assert.Equal(Jan25, before.Next);
        Assert.Equal(3, before.Students.Count);
        Assert.All(before.Students, r => Assert.Null(r.Mark));

        Assert.Equal(Present, (await k.MarkOkAsync(cls.Id, Jan18, a.Id, Present)).Mark);
        Assert.Null((await k.MarkOkAsync(cls.Id, Jan18, b.Id, Late)).Credit);
        var absent = await k.MarkOkAsync(cls.Id, Jan18, c.Id, Absent);
        Assert.Equal(CreditState.Open, absent.Credit!.State);
        Assert.Equal((Jan18, Jan18.AddDays(60)), (absent.Credit.AbsentOn, absent.Credit.ExpiresOn));
        Assert.Equal(cls.Id, absent.Credit.FromClass.Id);

        var after = await k.SheetAsync(cls.Id, Jan18);
        Assert.Equal([Present, Late, Absent], after.Students.OrderBy(r => r.Student.Id).Select(r => r.Mark!.Value));
        Assert.Single(await k.CreditsAsync(c.Id));
        Assert.Empty(await k.CreditsAsync(a.Id));

        // Marking again replaces the mark, it does not add a second one.
        await k.MarkOkAsync(cls.Id, Jan18, c.Id, Absent);
        await using var db = app.NewDb();
        Assert.Equal(3, await db.Attendance.CountAsync(x => x.ClassId == cls.Id));
        Assert.Equal(1, await db.MakeUpCredits.CountAsync(x => x.StudentId == c.Id));
    }

    [Fact]
    public async Task Correcting_an_absence_voids_the_credit_and_marking_absent_again_reopens_it()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var s = await k.EnrolledStudentAsync(cls.Id);
        var credit = await k.CreditAsync(cls.Id, s.Id);

        var present = await k.MarkOkAsync(cls.Id, Jan18, s.Id, Present);
        Assert.Equal(CreditState.Void, present.Credit!.State);
        Assert.Equal(credit.Id, present.Credit.Id);
        Assert.Empty((await k.ChoicesAsync(credit.Id)).Options);

        var again = await k.MarkOkAsync(cls.Id, Jan18, s.Id, Absent);
        Assert.Equal((credit.Id, CreditState.Open), (again.Credit!.Id, again.Credit.State));
    }

    [Fact]
    public async Task Only_real_past_sessions_can_be_marked_and_only_for_students_on_the_list()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var s = await k.EnrolledStudentAsync(cls.Id);
        var stranger = await k.Kit.NewStudentAsync();

        var tuesday = await ProblemAsync(await k.MarkAsync(cls.Id, new DateOnly(2027, 1, 19), s.Id, Present), HttpStatusCode.BadRequest);
        Assert.Contains("does not meet", tuesday.GetProperty("errors").GetProperty("date")[0].GetString(), StringComparison.Ordinal);
        await ProblemAsync(await k.MarkAsync(cls.Id, new DateOnly(2026, 12, 28), s.Id, Present), HttpStatusCode.BadRequest); // before the first session
        var future = await ProblemAsync(await k.MarkAsync(cls.Id, Jan25, s.Id, Present), HttpStatusCode.BadRequest);
        Assert.Contains("not happened yet", future.GetProperty("errors").GetProperty("date")[0].GetString(), StringComparison.Ordinal);
        await ProblemAsync(await k.MarkAsync(cls.Id, Jan18, stranger.Id, Present), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NotFound, (await k.MarkAsync(999_999, Jan18, s.Id, Present)).StatusCode);

        // A future sheet can be opened (to see who is coming) but not marked.
        Assert.False((await k.SheetAsync(cls.Id, Jan25)).CanMark);
        await using var db = app.NewDb();
        Assert.Equal(0, await db.Attendance.CountAsync(x => x.ClassId == cls.Id));
    }

    [Fact]
    public async Task A_credit_books_a_seat_in_another_class_at_the_same_level_and_the_guest_shows_on_that_sheet()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 2);
        var form5 = await k.ClassAsync(DayOfWeek.Thursday, capacity: 5, level: k.Level.Replace("Form 4", "Form 5", StringComparison.Ordinal));
        var physics = await k.ClassAsync(DayOfWeek.Friday, capacity: 5, subjectId: await k.NewSubjectAsync()); // same level, other subject
        var s = await k.EnrolledStudentAsync(monday.Id);
        await k.EnrolledStudentAsync(wednesday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);

        var choices = await k.ChoicesAsync(credit.Id);
        Assert.NotEmpty(choices.Options);
        Assert.All(choices.Options, o => Assert.Equal(wednesday.Id, o.ClassId)); // not the own class (has a seat), not Form 5, not Physics
        Assert.Equal(new DateOnly(2027, 1, 20), choices.Options[0].Date); // today's session still counts
        Assert.All(choices.Options, o => Assert.InRange(o.Date, new DateOnly(2027, 1, 20), credit.ExpiresOn));
        Assert.DoesNotContain(choices.Options, o => o.ClassId == form5.Id || o.ClassId == physics.Id);
        await ProblemAsync(await k.BookAsync(credit.Id, physics.Id, new DateOnly(2027, 1, 22)), HttpStatusCode.BadRequest);

        using var res = await k.BookAsync(credit.Id, wednesday.Id, Jan27);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var booked = (await res.Content.ReadFromJsonAsync<CreditView>(ApiFixture.Json))!;
        Assert.Equal(CreditState.Booked, booked.State);
        Assert.Equal(new BookingView(wednesday.Id, wednesday.Name, Jan27), booked.Booking);

        var sheet = await k.SheetAsync(wednesday.Id, Jan27);
        Assert.Equal((2, 1, 1, 0), (sheet.Students.Count, sheet.SeatsHeld, sheet.MakeUpsBooked, sheet.SeatsFree));
        Assert.True(sheet.Students.Single(r => r.Student.Id == s.Id).IsMakeUp);
        Assert.Equal(1, (await k.SheetAsync(wednesday.Id, new DateOnly(2027, 2, 3))).SeatsFree); // other dates unaffected
        Assert.DoesNotContain((await k.ChoicesAsync(credit.Id)).Options, o => o.Date == Jan27); // booked credit has no options
    }

    [Fact]
    public async Task A_booked_credit_blocks_correcting_the_absence_until_the_booking_is_cancelled()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5);
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);
        (await k.BookAsync(credit.Id, wednesday.Id, Jan27)).Dispose();

        var refused = await ProblemAsync(await k.MarkAsync(monday.Id, Jan18, s.Id, Present), HttpStatusCode.Conflict);
        Assert.Contains("Cancel that booking first", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(Absent, (await k.SheetAsync(monday.Id, Jan18)).Students.Single().Mark);

        using var cancel = await k.Client.PostAsync(new Uri($"/api/credits/{credit.Id}/cancel", UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(CreditState.Open, (await cancel.Content.ReadFromJsonAsync<CreditView>(ApiFixture.Json))!.State);
        Assert.DoesNotContain((await k.SheetAsync(wednesday.Id, Jan27)).Students, r => r.Student.Id == s.Id);
        Assert.Equal(CreditState.Void, (await k.MarkOkAsync(monday.Id, Jan18, s.Id, Present)).Credit!.State);

        await ProblemAsync(await k.Client.PostAsync(new Uri($"/api/credits/{credit.Id}/cancel", UriKind.Relative), null), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_guest_who_misses_the_make_up_earns_no_new_credit_and_a_held_make_up_cannot_be_cancelled()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5);
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);
        (await k.BookAsync(credit.Id, wednesday.Id, Jan27)).Dispose();

        k.Clock.Advance(TimeSpan.FromDays(7)); // now 27 Jan
        var row = await k.MarkOkAsync(wednesday.Id, Jan27, s.Id, Absent);
        Assert.True(row.IsMakeUp);
        Assert.Null(row.Credit);
        Assert.Single(await k.CreditsAsync(s.Id));
        await ProblemAsync(await k.Client.PostAsync(new Uri($"/api/credits/{credit.Id}/cancel", UriKind.Relative), null), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Bookings_that_break_a_rule_are_refused_and_change_nothing()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var full = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 1);
        var open = await k.ClassAsync(DayOfWeek.Friday, capacity: 5);
        var form5 = await k.ClassAsync(DayOfWeek.Thursday, capacity: 5, level: k.Level.Replace("Form 4", "Form 5", StringComparison.Ordinal));
        await k.EnrolledStudentAsync(full.Id);
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);

        Assert.Equal("No free seat", (await ProblemAsync(await k.BookAsync(credit.Id, full.Id, Jan27), HttpStatusCode.Conflict)).GetProperty("title").GetString());
        await ProblemAsync(await k.BookAsync(credit.Id, form5.Id, new DateOnly(2027, 1, 28)), HttpStatusCode.BadRequest);
        await ProblemAsync(await k.BookAsync(credit.Id, open.Id, new DateOnly(2027, 1, 27)), HttpStatusCode.BadRequest); // Friday class, Wednesday date
        await ProblemAsync(await k.BookAsync(credit.Id, open.Id, new DateOnly(2027, 1, 15)), HttpStatusCode.BadRequest); // past
        await ProblemAsync(await k.BookAsync(credit.Id, open.Id, new DateOnly(2027, 3, 26)), HttpStatusCode.BadRequest); // after the last day (18 Jan + 60 = 19 Mar)
        await ProblemAsync(await k.BookAsync(credit.Id, monday.Id, Jan25), HttpStatusCode.Conflict); // has a seat there
        await ProblemAsync(await k.BookAsync(credit.Id, 999_999, Jan27), HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.NotFound, (await k.BookAsync(999_999, open.Id, new DateOnly(2027, 1, 22))).StatusCode);
        Assert.Equal(CreditState.Open, (await k.CreditsAsync(s.Id)).Single().State);

        Assert.Equal(HttpStatusCode.OK, (await k.BookAsync(credit.Id, open.Id, new DateOnly(2027, 1, 22))).StatusCode);
        Assert.Equal("Credit not available", (await ProblemAsync(await k.BookAsync(credit.Id, open.Id, new DateOnly(2027, 1, 29)), HttpStatusCode.Conflict)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task An_unused_credit_expires_after_its_last_day()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var friday = await k.ClassAsync(DayOfWeek.Friday, capacity: 5);
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);
        Assert.Equal(new DateOnly(2027, 3, 19), credit.ExpiresOn);

        k.Clock.Advance(TimeSpan.FromDays(58)); // Friday 19 Mar: the last day still counts
        Assert.Equal(CreditState.Open, (await k.CreditsAsync(s.Id)).Single().State);
        Assert.Equal(new DateOnly(2027, 3, 19), Assert.Single((await k.ChoicesAsync(credit.Id)).Options).Date);

        k.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(CreditState.Expired, (await k.CreditsAsync(s.Id)).Single().State);
        Assert.Empty((await k.ChoicesAsync(credit.Id)).Options);
        Assert.Equal("Credit expired", (await ProblemAsync(await k.BookAsync(credit.Id, friday.Id, new DateOnly(2027, 3, 26)), HttpStatusCode.Conflict)).GetProperty("title").GetString());
    }

    [Theory]
    [InlineData("{\"mark\":\"Sick\"}")]
    [InlineData("{\"mark\":7}")]
    [InlineData("{\"mark\":null}")]
    [InlineData("{}")]
    [InlineData("{\"mark\":\"Present\"")]
    [InlineData("not json")]
    public async Task Unreadable_or_unknown_marks_are_refused_and_nothing_is_written(string body)
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var s = await k.EnrolledStudentAsync(cls.Id);

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await k.Client.PutAsync(new Uri($"/api/classes/{cls.Id}/sessions/2027-01-18/attendance/{s.Id}", UriKind.Relative), content);
        await ProblemAsync(res, HttpStatusCode.BadRequest);
        await using var db = app.NewDb();
        Assert.Equal(0, await db.Attendance.CountAsync(x => x.ClassId == cls.Id));
    }

    [Theory]
    [InlineData("2027-02-30")]
    [InlineData("not-a-date")]
    [InlineData("99999-01-01")]
    public async Task Impossible_dates_in_the_address_are_a_bad_request(string date)
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        await ProblemAsync(await k.Client.GetAsync(new Uri($"/api/classes/{cls.Id}/sessions/{date}", UriKind.Relative)), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_booking_body_with_a_bad_date_is_refused()
    {
        using var k = await NewAsync(app);
        using var content = new StringContent("{\"classId\":1,\"date\":\"27/01/2027\"}", Encoding.UTF8, "application/json");
        await ProblemAsync(await k.Client.PostAsync(new Uri("/api/credits/1/book", UriKind.Relative), content), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Session_dates_list_recent_and_coming_sessions()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var dates = (await k.Client.GetFromJsonAsync<SessionDates>($"/api/classes/{cls.Id}/sessions", ApiFixture.Json))!;
        Assert.Equal(Jan18, dates.Latest);
        Assert.Equal(new DateOnly(2027, 1, 4), dates.Dates[0]); // nothing before the first session
        Assert.Equal(7, dates.Dates.Count); // 3 past + 4 coming
        Assert.All(dates.Dates, d => Assert.Equal(DayOfWeek.Monday, d.DayOfWeek));
        Assert.Equal(HttpStatusCode.NotFound, (await k.Client.GetAsync(new Uri("/api/classes/999999/sessions", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Rows_written_around_the_api_do_not_break_the_sheet_and_impossible_credits_are_refused_by_the_database()
    {
        using var k = await NewAsync(app);
        var cls = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var other = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5);
        var s = await k.EnrolledStudentAsync(cls.Id);
        var credit = await k.CreditAsync(cls.Id, s.Id);

        await using (var db = app.NewDb())
        {
            // A mark on a Tuesday the class never meets, written by hand.
            await db.Database.ExecuteSqlAsync($"INSERT INTO attendance (class_id, student_id, session_date, mark, is_make_up, marked_at) VALUES ({cls.Id}, {s.Id}, {new DateOnly(2027, 1, 19)}, 'Late', false, now())");
        }

        var sheet = await k.SheetAsync(cls.Id, Jan18);
        Assert.Equal(Absent, sheet.Students.Single().Mark);

        await using var db2 = app.NewDb();
        async Task Refused(FormattableString sql) =>
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db2.Database.ExecuteSqlAsync(sql));
        await Refused($"UPDATE makeup_credits SET status = 'Booked' WHERE id = {credit.Id}"); // booked without a session
        await Refused($"UPDATE makeup_credits SET status = 'Spent' WHERE id = {credit.Id}");
        await Refused($"UPDATE makeup_credits SET booked_class_id = {other.Id} WHERE id = {credit.Id}"); // half a booking
        await Refused($"UPDATE makeup_credits SET status = 'Booked', booked_class_id = {other.Id}, booked_on = {new DateOnly(2027, 1, 13)}, booked_at = now() WHERE id = {credit.Id}"); // before the absence
        await Refused($"UPDATE makeup_credits SET expires_on = {new DateOnly(2027, 1, 1)} WHERE id = {credit.Id}");
        await Refused($"UPDATE attendance SET mark = 'Sick' WHERE class_id = {cls.Id}");
        await Refused($"INSERT INTO makeup_credits (student_id, attendance_id, from_class_id, absent_on, expires_on, status) SELECT student_id, attendance_id, from_class_id, absent_on, expires_on, status FROM makeup_credits WHERE id = {credit.Id}"); // second credit for one absence
        Assert.Equal(CreditStatus.Open, (await db2.MakeUpCredits.AsNoTracking().SingleAsync(c => c.Id == credit.Id)).Status);
    }
}
