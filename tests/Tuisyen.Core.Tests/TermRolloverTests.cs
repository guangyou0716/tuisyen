using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

/// <summary>Continuing a class into the next term. The clock is pinned: "today" is always <see cref="Today"/>.</summary>
public class TermRolloverTests
{
    private static readonly DateOnly Today = new(2027, 3, 10); // Wednesday
    private static readonly DateSpan Term1 = new(new DateOnly(2027, 1, 4), null); // first Monday session 4 Jan
    private static readonly DateSpan Term2 = new(new DateOnly(2027, 3, 22), new DateOnly(2027, 5, 28));
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 2, 0, 0, TimeSpan.Zero);

    private static RolloverPlace P(int id, EnrolmentStatus status, int minutes = 0, bool active = true) =>
        new(id, 100 + id, status, T0.AddMinutes(minutes), active);

    private static RolloverPlan Plan(
        IEnumerable<RolloverPlace>? places = null,
        DateSpan? oldRuns = null,
        DateSpan? newRuns = null,
        DateOnly? lastRecord = null,
        int capacity = 10,
        bool carryWaiting = true,
        DateOnly? today = null) =>
        TermRollover.Plan(oldRuns ?? Term1, DayOfWeek.Monday, lastRecord, newRuns ?? Term2, capacity, places ?? [], carryWaiting, today ?? Today);

    [Fact]
    public void An_open_ended_class_ends_the_day_before_the_new_term()
    {
        var plan = Plan();
        Assert.True(plan.Ok);
        Assert.Equal(new DateOnly(2027, 3, 21), plan.TrimOldTo);
    }

    [Fact]
    public void A_class_that_already_ends_before_the_new_term_is_left_alone()
    {
        var plan = Plan(oldRuns: new DateSpan(Term1.From, new DateOnly(2027, 3, 12)));
        Assert.True(plan.Ok);
        Assert.Null(plan.TrimOldTo);
    }

    [Fact]
    public void A_class_ending_on_the_new_start_day_is_trimmed()
    {
        var plan = Plan(oldRuns: new DateSpan(Term1.From, Term2.From));
        Assert.Equal(Term2.From.AddDays(-1), plan.TrimOldTo);
    }

    [Theory]
    [InlineData(0)] // today
    [InlineData(-7)] // last week
    public void The_new_term_starts_tomorrow_at_the_earliest(int days)
    {
        var plan = Plan(newRuns: new DateSpan(Today.AddDays(days), null));
        var problem = Assert.Single(plan.Problems);
        Assert.Equal(RolloverProblemKind.StartsTooSoon, problem.Kind);
        Assert.Equal(Today.AddDays(1), problem.Date);
    }

    [Fact]
    public void Tomorrow_is_allowed()
    {
        Assert.True(Plan(newRuns: new DateSpan(Today.AddDays(1), null)).Ok);
    }

    [Fact]
    public void The_new_term_must_start_after_the_first_session()
    {
        // Old class starts on a Wednesday; its first Monday session is 11 Jan.
        var old = new DateSpan(new DateOnly(2027, 1, 6), null);
        var plan = Plan(oldRuns: old, newRuns: new DateSpan(new DateOnly(2027, 1, 11), null), today: new DateOnly(2027, 1, 1));
        var problem = Assert.Single(plan.Problems);
        Assert.Equal(RolloverProblemKind.NotAfterFirstSession, problem.Kind);
        Assert.Equal(new DateOnly(2027, 1, 11), problem.Date);

        Assert.True(Plan(oldRuns: old, newRuns: new DateSpan(new DateOnly(2027, 1, 12), null), today: new DateOnly(2027, 1, 1)).Ok);
    }

    [Fact]
    public void Marked_or_booked_dates_stay_in_the_old_class()
    {
        var booked = Term2.From.AddDays(7);
        var problem = Assert.Single(Plan(lastRecord: booked).Problems);
        Assert.Equal(RolloverProblemKind.NotAfterLastRecord, problem.Kind);
        Assert.Equal(booked, problem.Date);

        Assert.Equal(RolloverProblemKind.NotAfterLastRecord, Assert.Single(Plan(lastRecord: Term2.From).Problems).Kind);
        Assert.True(Plan(lastRecord: Term2.From.AddDays(-1)).Ok);
    }

    [Fact]
    public void Enrolled_keep_seats_offers_and_queue_wait_in_the_old_order()
    {
        RolloverPlace[] places =
        [
            P(4, EnrolmentStatus.Waiting, minutes: 40),
            P(1, EnrolmentStatus.Enrolled, minutes: 10),
            P(3, EnrolmentStatus.Offered, minutes: 30),
            P(2, EnrolmentStatus.Enrolled, minutes: 20),
            P(5, EnrolmentStatus.Waiting, minutes: 40), // same time as 4: id breaks the tie
        ];

        var plan = Plan(places);

        Assert.Equal(
            [(101, EnrolmentStatus.Enrolled), (102, EnrolmentStatus.Enrolled), (103, EnrolmentStatus.Waiting), (104, EnrolmentStatus.Waiting), (105, EnrolmentStatus.Waiting)],
            plan.Carried.Select(c => (c.StudentId, c.Status)));
        Assert.Equal(T0.AddMinutes(30), plan.Carried[2].JoinedAt);
        Assert.Equal(2, plan.Enrolled);
        Assert.Equal(3, plan.Waiting);
        Assert.Equal(0, plan.Skipped);
    }

    [Fact]
    public void Waiting_list_can_be_left_behind_but_open_offers_still_come()
    {
        var plan = Plan([P(1, EnrolmentStatus.Enrolled), P(2, EnrolmentStatus.Offered, 1), P(3, EnrolmentStatus.Waiting, 2)], carryWaiting: false);
        Assert.Equal([101, 102], plan.Carried.Select(c => c.StudentId));
        Assert.Equal(1, plan.Waiting);
    }

    [Fact]
    public void Inactive_students_are_skipped_and_counted()
    {
        var plan = Plan([P(1, EnrolmentStatus.Enrolled, active: false), P(2, EnrolmentStatus.Enrolled, 1), P(3, EnrolmentStatus.Waiting, 2, active: false)]);
        Assert.Equal([102], plan.Carried.Select(c => c.StudentId));
        Assert.Equal(2, plan.Skipped);

        // Not carried anyway: not counted as skipped.
        Assert.Equal(1, Plan([P(1, EnrolmentStatus.Enrolled, active: false), P(3, EnrolmentStatus.Waiting, 2, active: false)], carryWaiting: false).Skipped);
    }

    [Fact]
    public void Ended_places_never_come_along()
    {
        var plan = Plan([P(1, EnrolmentStatus.Withdrawn), P(2, EnrolmentStatus.Declined), P(3, EnrolmentStatus.Expired)]);
        Assert.Empty(plan.Carried);
        Assert.Equal(0, plan.Skipped);
    }

    [Fact]
    public void Enrolled_students_must_fit_the_new_capacity()
    {
        RolloverPlace[] places = [P(1, EnrolmentStatus.Enrolled), P(2, EnrolmentStatus.Enrolled, 1), P(3, EnrolmentStatus.Enrolled, 2), P(4, EnrolmentStatus.Waiting, 3)];

        var problem = Assert.Single(Plan(places, capacity: 2).Problems);
        Assert.Equal(new RolloverProblem(RolloverProblemKind.TooManyForSeats, Count: 3, Seats: 2), problem);

        Assert.True(Plan(places, capacity: 3).Ok); // the waiting student does not need a seat
    }

    [Fact]
    public void Several_problems_are_all_reported()
    {
        var plan = Plan([P(1, EnrolmentStatus.Enrolled), P(2, EnrolmentStatus.Enrolled, 1)], newRuns: new DateSpan(Term1.From, null), lastRecord: Today, capacity: 1);
        Assert.Equal(
            [RolloverProblemKind.StartsTooSoon, RolloverProblemKind.NotAfterFirstSession, RolloverProblemKind.NotAfterLastRecord, RolloverProblemKind.TooManyForSeats],
            plan.Problems.Select(p => p.Kind));
    }

    /// <summary>Property: when the plan is fine, the trimmed old class and the new class never share a date and the old one keeps a session.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_fine_plan_never_overlaps_and_keeps_an_old_session(int seed)
    {
        var rng = new Random(seed);
        for (var i = 0; i < 2000; i++)
        {
            var day = (DayOfWeek)rng.Next(7);
            var oldFrom = new DateOnly(2027, 1, 1).AddDays(rng.Next(120));
            DateOnly? oldTo = rng.Next(3) == 0 ? null : oldFrom.AddDays(rng.Next(200));
            var newFrom = new DateOnly(2027, 1, 1).AddDays(rng.Next(300));
            var today = new DateOnly(2027, 1, 1).AddDays(rng.Next(200));
            var old = new DateSpan(oldFrom, oldTo);
            if (old.SessionsOn(day) is null)
            {
                continue;
            }

            var plan = TermRollover.Plan(old, day, null, new DateSpan(newFrom, null), 5, [], true, today);
            if (!plan.Ok)
            {
                continue;
            }

            var trimmed = new DateSpan(oldFrom, plan.TrimOldTo ?? oldTo);
            Assert.NotNull(trimmed.SessionsOn(day));
            Assert.True(trimmed.To < newFrom, $"seed {seed} #{i}: {trimmed} vs {newFrom}");
            Assert.True(newFrom > today);
        }
    }
}
