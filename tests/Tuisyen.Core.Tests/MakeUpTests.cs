using Tuisyen.Core;
using static Tuisyen.Core.AttendanceMark;

namespace Tuisyen.Core.Tests;

public class MakeUpTests
{
    private static readonly DateOnly Mon = new(2027, 1, 4);

    private static MakeUpRequest Ok() => new(
        CreditStatus.Open, ExpiresOn: Mon.AddDays(60), Credit: new Course(1, "Form 4"), Target: new Course(1, "Form 4"),
        TargetIsSession: true, Date: Mon.AddDays(9), Today: Mon.AddDays(2),
        HasPlaceInTarget: false, AlreadyBookedThere: false, SeatsFree: 1);

    [Fact]
    public void A_valid_booking_passes() => Assert.Equal(MakeUpRefusal.None, MakeUp.Check(Ok()));

    [Fact]
    public void Each_rule_refuses_on_its_own()
    {
        Assert.Equal(MakeUpRefusal.CreditNotOpen, MakeUp.Check(Ok() with { Status = CreditStatus.Booked }));
        Assert.Equal(MakeUpRefusal.CreditNotOpen, MakeUp.Check(Ok() with { Status = CreditStatus.Void }));
        Assert.Equal(MakeUpRefusal.CreditExpired, MakeUp.Check(Ok() with { Today = Mon.AddDays(61), Date = Mon.AddDays(61) }));
        Assert.Equal(MakeUpRefusal.DifferentCourse, MakeUp.Check(Ok() with { Target = new Course(1, "Form 5") }));
        Assert.Equal(MakeUpRefusal.DifferentCourse, MakeUp.Check(Ok() with { Target = new Course(2, "Form 4") })); // same level, other subject
        Assert.Equal(MakeUpRefusal.NotASession, MakeUp.Check(Ok() with { TargetIsSession = false }));
        Assert.Equal(MakeUpRefusal.InThePast, MakeUp.Check(Ok() with { Date = Mon.AddDays(1) }));
        Assert.Equal(MakeUpRefusal.AfterExpiry, MakeUp.Check(Ok() with { Date = Mon.AddDays(61) }));
        Assert.Equal(MakeUpRefusal.AlreadyInClass, MakeUp.Check(Ok() with { HasPlaceInTarget = true }));
        Assert.Equal(MakeUpRefusal.AlreadyBookedThere, MakeUp.Check(Ok() with { AlreadyBookedThere = true }));
        Assert.Equal(MakeUpRefusal.NoFreeSeat, MakeUp.Check(Ok() with { SeatsFree = 0 }));
    }

    [Fact]
    public void The_last_day_and_today_still_count()
    {
        var r = Ok();
        Assert.Equal(MakeUpRefusal.None, MakeUp.Check(r with { Date = r.ExpiresOn }));
        Assert.Equal(MakeUpRefusal.None, MakeUp.Check(r with { Date = r.Today }));
        Assert.Equal(MakeUpRefusal.None, MakeUp.Check(r with { Today = r.ExpiresOn, Date = r.ExpiresOn }));
    }

    [Fact]
    public void Courses_match_on_subject_and_level_ignoring_case_and_spaces()
    {
        Assert.True(new Course(1, "Form 4").Matches(new Course(1, " form 4 ")));
        Assert.False(new Course(1, "Form 4").Matches(new Course(1, "Form 4A")));
        Assert.False(new Course(1, "Form 4").Matches(new Course(2, "Form 4")));
    }

    [Theory]
    [InlineData(Absent, true, null, CreditEffect.Earn)]
    [InlineData(Absent, true, CreditStatus.Void, CreditEffect.Earn)]
    [InlineData(Absent, true, CreditStatus.Open, CreditEffect.None)]
    [InlineData(Absent, true, CreditStatus.Booked, CreditEffect.None)]
    [InlineData(Present, true, CreditStatus.Open, CreditEffect.Void)]
    [InlineData(Late, true, CreditStatus.Open, CreditEffect.Void)]
    [InlineData(Present, true, CreditStatus.Booked, CreditEffect.Refuse)]
    [InlineData(Late, true, CreditStatus.Booked, CreditEffect.Refuse)]
    [InlineData(Present, true, null, CreditEffect.None)]
    [InlineData(Present, true, CreditStatus.Void, CreditEffect.None)]
    [InlineData(Absent, false, null, CreditEffect.None)]
    [InlineData(Present, false, null, CreditEffect.None)]
    public void Marks_earn_void_or_refuse(AttendanceMark mark, bool earns, CreditStatus? credit, CreditEffect expected) =>
        Assert.Equal(expected, MakeUp.OnMark(mark, earns, credit));

    [Fact]
    public void Free_seats_are_never_negative()
    {
        Assert.Equal(2, MakeUp.FreeSeats(5, 2, 1));
        Assert.Equal(0, MakeUp.FreeSeats(5, 5, 1));
        Assert.Equal(0, MakeUp.FreeSeats(3, 7, 0)); // corrupted: more held than capacity
        Assert.Equal(3, MakeUp.FreeSeats(3, -2, -1)); // corrupted counts are clamped
    }

    [Fact]
    public void Session_dates_respect_the_first_and_last_session()
    {
        Assert.True(MakeUp.IsSession(DayOfWeek.Monday, Mon, null, Mon.AddDays(70)));
        Assert.False(MakeUp.IsSession(DayOfWeek.Monday, Mon, null, Mon.AddDays(-7)));
        Assert.False(MakeUp.IsSession(DayOfWeek.Monday, Mon, Mon.AddDays(14), Mon.AddDays(21)));
        Assert.False(MakeUp.IsSession(DayOfWeek.Monday, Mon, null, Mon.AddDays(1)));
        Assert.Equal([Mon.AddDays(7), Mon.AddDays(14)], MakeUp.SessionsBetween(DayOfWeek.Monday, Mon, Mon.AddDays(14), Mon.AddDays(1), Mon.AddDays(40)));
        Assert.Empty(MakeUp.SessionsBetween(DayOfWeek.Monday, Mon, null, Mon.AddDays(1), Mon.AddDays(6)));
    }

    /// <summary>SessionsBetween agrees with a day-by-day oracle on random windows (fixed seeds).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Sessions_between_matches_a_day_by_day_oracle(int seed)
    {
        var rng = new Random(seed);
        for (var run = 0; run < 500; run++)
        {
            var day = (DayOfWeek)rng.Next(7);
            var first = Mon.AddDays(rng.Next(0, 60));
            DateOnly? last = rng.Next(3) == 0 ? null : first.AddDays(rng.Next(-3, 90));
            var from = Mon.AddDays(rng.Next(-20, 120));
            var to = from.AddDays(rng.Next(-5, 60));
            var oracle = new List<DateOnly>();
            for (var d = from; d <= to; d = d.AddDays(1))
            {
                if (MakeUp.IsSession(day, first, last, d))
                {
                    oracle.Add(d);
                }
            }

            Assert.Equal(oracle, MakeUp.SessionsBetween(day, first, last, from, to).ToList());
        }
    }
}
