namespace Tuisyen.Core;

/// <summary>Why a class cannot be continued into a new term as asked.</summary>
public enum RolloverProblemKind
{
    /// <summary>The new term must start tomorrow or later (<see cref="RolloverProblem.Date"/> = earliest start).</summary>
    StartsTooSoon,

    /// <summary>The new term must start after the class's first session (<see cref="RolloverProblem.Date"/>).</summary>
    NotAfterFirstSession,

    /// <summary>Attendance is marked, or a make-up is booked, on <see cref="RolloverProblem.Date"/>, on or after the new start.</summary>
    NotAfterLastRecord,

    /// <summary><see cref="RolloverProblem.Count"/> enrolled students would not fit <see cref="RolloverProblem.Seats"/> seats.</summary>
    TooManyForSeats,
}

public sealed record RolloverProblem(RolloverProblemKind Kind, DateOnly? Date = null, int Count = 0, int Seats = 0);

/// <summary>One live place (waiting, offered or enrolled) in the class being continued.</summary>
public sealed record RolloverPlace(int Id, int StudentId, EnrolmentStatus Status, DateTimeOffset JoinedAt, bool StudentIsActive);

/// <summary>A place the new class starts with: <see cref="EnrolmentStatus.Enrolled"/> or <see cref="EnrolmentStatus.Waiting"/>.</summary>
public sealed record CarriedPlace(int StudentId, EnrolmentStatus Status, DateTimeOffset JoinedAt);

/// <summary>
/// The outcome of <see cref="TermRollover.Plan"/>. <see cref="TrimOldTo"/> is the old class's new end date when it would
/// otherwise run into the new term (null = it already ends before). <see cref="Skipped"/> counts students left behind
/// because they are no longer active.
/// </summary>
public sealed record RolloverPlan(IReadOnlyList<RolloverProblem> Problems, DateOnly? TrimOldTo, IReadOnlyList<CarriedPlace> Carried, int Skipped)
{
    public bool Ok => Problems.Count == 0;

    public int Enrolled => Carried.Count(p => p.Status == EnrolmentStatus.Enrolled);

    public int Waiting => Carried.Count(p => p.Status == EnrolmentStatus.Waiting);
}

/// <summary>
/// Continuing a weekly class into the next term, with no database: the new class takes the same slot from
/// <c>newRuns</c>, the old one ends the day before, enrolled students keep their seats and the queue keeps its order.
/// </summary>
public static class TermRollover
{
    /// <param name="oldRuns">The old class's dates as entered.</param>
    /// <param name="day">The weekday both classes meet on.</param>
    /// <param name="lastRecord">The latest date the old class has attendance marked or a make-up booked on (null = none).</param>
    /// <param name="newRuns">The new term's dates for the class.</param>
    /// <param name="newCapacity">Seats in the new class.</param>
    /// <param name="places">The old class's live places (settled).</param>
    /// <param name="carryWaiting">Also bring the waiting list (open offers always come along, as the head of the queue).</param>
    /// <param name="today">Today at the centre.</param>
    public static RolloverPlan Plan(
        DateSpan oldRuns,
        DayOfWeek day,
        DateOnly? lastRecord,
        DateSpan newRuns,
        int newCapacity,
        IEnumerable<RolloverPlace> places,
        bool carryWaiting,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(places);
        var problems = new List<RolloverProblem>();

        // Starting tomorrow at the earliest keeps today's session (marked or not) in the old class.
        if (newRuns.From <= today)
        {
            problems.Add(new RolloverProblem(RolloverProblemKind.StartsTooSoon, today.AddDays(1)));
        }

        // The old class must keep at least its first session, so it never becomes a class that never met.
        if (oldRuns.SessionsOn(day) is { } sessions && newRuns.From <= sessions.From)
        {
            problems.Add(new RolloverProblem(RolloverProblemKind.NotAfterFirstSession, sessions.From));
        }

        if (lastRecord is { } record && newRuns.From <= record)
        {
            problems.Add(new RolloverProblem(RolloverProblemKind.NotAfterLastRecord, record));
        }

        DateOnly? trimTo = oldRuns.To is not { } oldTo || oldTo >= newRuns.From ? newRuns.From.AddDays(-1) : null;

        var carried = new List<CarriedPlace>();
        var skipped = 0;
        foreach (var p in places.OrderBy(p => p.JoinedAt).ThenBy(p => p.Id))
        {
            EnrolmentStatus? to = p.Status switch
            {
                EnrolmentStatus.Enrolled => EnrolmentStatus.Enrolled,
                EnrolmentStatus.Offered => EnrolmentStatus.Waiting,
                EnrolmentStatus.Waiting when carryWaiting => EnrolmentStatus.Waiting,
                _ => null,
            };
            if (to is null)
            {
                continue;
            }

            if (!p.StudentIsActive)
            {
                skipped++;
                continue;
            }

            carried.Add(new CarriedPlace(p.StudentId, to.Value, p.JoinedAt));
        }

        var enrolled = carried.Count(c => c.Status == EnrolmentStatus.Enrolled);
        if (enrolled > newCapacity)
        {
            problems.Add(new RolloverProblem(RolloverProblemKind.TooManyForSeats, Count: enrolled, Seats: newCapacity));
        }

        return new RolloverPlan(problems, trimTo, carried, skipped);
    }
}
