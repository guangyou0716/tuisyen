using System.Net;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Staff booking make-up classes at the same moment. Booking locks the session's class row, then the
/// credit row: the last make-up seat goes to exactly one student, and one credit is spent at most once.
/// (Removing the credit lock in booking makes the double-spend test fail, removing it in marking makes
/// the correction race end in a 500, and removing the class lock makes the last-seat test fail.)
/// </summary>
public sealed class MakeUpRaceTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly int[] Weeks = [0, 7];

    [Fact]
    public async Task Ten_credits_racing_for_the_last_make_up_seat_one_gets_it()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 12);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 3);
        await k.EnrolledStudentAsync(wednesday.Id);
        await k.EnrolledStudentAsync(wednesday.Id);
        var credits = new List<CreditView>();
        for (var i = 0; i < 10; i++)
        {
            credits.Add(await k.CreditAsync(monday.Id, (await k.EnrolledStudentAsync(monday.Id)).Id));
        }

        var codes = await AllAtOnceAsync(credits.Count, async i =>
        {
            using var res = await k.BookAsync(credits[i].Id, wednesday.Id, Jan27);
            return res.StatusCode;
        });

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(9, codes.Count(c => c == HttpStatusCode.Conflict));
        await using var db = app.NewDb();
        Assert.Equal(1, await db.MakeUpCredits.CountAsync(c => c.BookedClassId == wednesday.Id && c.BookedOn == Jan27 && c.Status == CreditStatus.Booked));
        Assert.Equal(0, (await k.SheetAsync(wednesday.Id, Jan27)).SeatsFree);
    }

    [Fact]
    public async Task One_credit_booked_into_six_sessions_at_once_is_spent_once()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 5);
        var targets = new[]
        {
            await k.ClassAsync(DayOfWeek.Wednesday, capacity: 5),
            await k.ClassAsync(DayOfWeek.Thursday, capacity: 5),
            await k.ClassAsync(DayOfWeek.Friday, capacity: 5),
        };
        var s = await k.EnrolledStudentAsync(monday.Id);
        var credit = await k.CreditAsync(monday.Id, s.Id);
        var sessions = targets.SelectMany(t => Weeks.Select(w => (t.Id, Date: NextOn(t.Day, w)))).ToList();

        var codes = await AllAtOnceAsync(sessions.Count, async i =>
        {
            using var res = await k.BookAsync(credit.Id, sessions[i].Id, sessions[i].Date);
            return res.StatusCode;
        });

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(sessions.Count - 1, codes.Count(c => c == HttpStatusCode.Conflict));
        var after = (await k.CreditsAsync(s.Id)).Single();
        Assert.Equal(CreditState.Booked, after.State);
        var sheets = await Task.WhenAll(sessions.Select(x => k.SheetAsync(x.Id, x.Date)));
        Assert.Equal(1, sheets.Sum(sh => sh.MakeUpsBooked)); // the student is a guest in exactly one session
    }

    [Fact]
    public async Task Correcting_an_absence_while_its_credit_is_booked_ends_one_way_or_the_other()
    {
        using var k = await NewAsync(app);
        var monday = await k.ClassAsync(DayOfWeek.Monday, capacity: 20);
        var wednesday = await k.ClassAsync(DayOfWeek.Wednesday, capacity: 20);
        for (var round = 0; round < 8; round++)
        {
            var s = await k.EnrolledStudentAsync(monday.Id);
            var credit = await k.CreditAsync(monday.Id, s.Id);
            var codes = await AllAtOnceAsync(2, async i =>
            {
                using var res = i == 0
                    ? await k.BookAsync(credit.Id, wednesday.Id, Jan27)
                    : await k.MarkAsync(monday.Id, Jan18, s.Id, AttendanceMark.Present);
                return res.StatusCode;
            });

            Assert.Equal(1, codes.Count(c => c == HttpStatusCode.OK));
            Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Conflict)); // the loser hears why, never a 500
            var state = (await k.CreditsAsync(s.Id)).Single().State;
            var mark = (await k.SheetAsync(monday.Id, Jan18)).Students.Single(r => r.Student.Id == s.Id).Mark;
            Assert.True(
                (codes[0] == HttpStatusCode.OK && state == CreditState.Booked && mark == AttendanceMark.Absent)
                || (codes[1] == HttpStatusCode.OK && state == CreditState.Void && mark == AttendanceMark.Present),
                $"round {round}: book {codes[0]}, mark {codes[1]}, credit {state}, mark {mark}");
        }
    }

    private static DateOnly NextOn(DayOfWeek day, int plusDays)
    {
        var d = new DateOnly(2027, 1, 21);
        while (d.DayOfWeek != day)
        {
            d = d.AddDays(1);
        }

        return d.AddDays(plusDays);
    }
}
