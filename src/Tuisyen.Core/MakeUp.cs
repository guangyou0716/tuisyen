namespace Tuisyen.Core;

/// <summary>How a student was marked for one session of a class.</summary>
public enum AttendanceMark
{
    Present,
    Absent,
    Late,
}

/// <summary>Where a make-up credit stands, as stored.</summary>
public enum CreditStatus
{
    /// <summary>Earned by an absence and not used yet.</summary>
    Open,

    /// <summary>Booked into one session of another class; the seat is held for that date.</summary>
    Booked,

    /// <summary>The absence was corrected (marked present or late), so the credit no longer counts.</summary>
    Void,
}

/// <summary>What happens to the absence's make-up credit when a mark is saved.</summary>
public enum CreditEffect
{
    /// <summary>Nothing changes.</summary>
    None,

    /// <summary>An absence earns a credit: create it (or reopen a voided one).</summary>
    Earn,

    /// <summary>The absence was corrected; the unused credit is voided.</summary>
    Void,

    /// <summary>The absence was corrected but its credit is already booked: refuse until the booking is cancelled.</summary>
    Refuse,
}

/// <summary>Why a credit cannot be booked into a session (<see cref="None"/> = it can).</summary>
public enum MakeUpRefusal
{
    None,
    CreditNotOpen,
    CreditExpired,
    NotASession,
    InThePast,
    AfterExpiry,
    /// <summary>The session is a different subject or level from the class that was missed.</summary>
    DifferentCourse,
    AlreadyInClass,
    AlreadyBookedThere,
    NoFreeSeat,
}

/// <summary>What a class teaches: a subject at a level, e.g. Additional Mathematics at "Form 4".</summary>
public sealed record Course(int SubjectId, string Level)
{
    /// <summary>Same subject and same level; levels match ignoring case and surrounding spaces ("Form 4" = "form 4 ").</summary>
    public bool Matches(Course other) =>
        other is not null && SubjectId == other.SubjectId && MakeUp.SameLevel(Level, other.Level);
}

/// <summary>Everything <see cref="MakeUp.Check"/> needs, read while the target class row is locked.</summary>
public sealed record MakeUpRequest(
    CreditStatus Status,
    DateOnly ExpiresOn,
    Course Credit,
    Course Target,
    bool TargetIsSession,
    DateOnly Date,
    DateOnly Today,
    bool HasPlaceInTarget,
    bool AlreadyBookedThere,
    int SeatsFree);

/// <summary>
/// Weekly session dates, attendance and make-up class credits, with no database. An absence
/// earns one credit; a credit can be booked into one future session of a class with the same subject and level
/// that still has a free seat, before the credit expires. A credit is spent at most once.
/// </summary>
public static class MakeUp
{
    /// <summary>True when the class really meets on <paramref name="date"/>.</summary>
    public static bool IsSession(DayOfWeek day, DateOnly firstSession, DateOnly? lastSession, DateOnly date) =>
        date.DayOfWeek == day && date >= firstSession && (lastSession is null || date <= lastSession.Value);

    /// <summary>Meeting dates from <paramref name="from"/> to <paramref name="to"/> (both inclusive), oldest first.</summary>
    public static IEnumerable<DateOnly> SessionsBetween(DayOfWeek day, DateOnly firstSession, DateOnly? lastSession, DateOnly from, DateOnly to)
    {
        var start = from < firstSession ? firstSession : from;
        var end = lastSession is { } last && last < to ? last : to;
        if (start > end)
        {
            yield break;
        }

        for (var d = start.AddDays(((int)day - (int)start.DayOfWeek + 7) % 7); d <= end; d = d.AddDays(7))
        {
            yield return d;
        }
    }

    /// <summary>Seats a make-up student can still take in one session; never negative.</summary>
    public static int FreeSeats(int capacity, int seatsHeld, int makeUpsBooked) =>
        Math.Max(0, capacity - Math.Max(0, seatsHeld) - Math.Max(0, makeUpsBooked));

    /// <summary>
    /// Seats that booked make-up guests take away from permanent places: the most guests booked into any one
    /// session from <paramref name="today"/> on (past sessions no longer matter). A permanent place needs a seat
    /// in every coming session, so it can only use what is left on the busiest one.
    /// </summary>
    public static int GuestSeats(IEnumerable<DateOnly> bookedSessions, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(bookedSessions);
        return bookedSessions.Where(d => d >= today).GroupBy(d => d).Select(g => g.Count()).DefaultIfEmpty(0).Max();
    }

    /// <summary>Seats left for permanent places (enrolled students and open offers) once make-up guests are counted; never negative.</summary>
    public static int PermanentSeats(int capacity, int guestSeats) => Math.Max(0, capacity - Math.Max(0, guestSeats));

    /// <summary>Levels match when they are the same text, ignoring case and surrounding spaces ("Form 4" = "form 4 ").</summary>
    public static bool SameLevel(string a, string b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>What a newly saved mark does to the credit of that attendance (null = no credit yet).</summary>
    public static CreditEffect OnMark(AttendanceMark mark, bool earnsCredits, CreditStatus? credit)
    {
        if (!earnsCredits)
        {
            return CreditEffect.None; // a make-up student who misses the make-up does not earn another credit
        }

        if (mark == AttendanceMark.Absent)
        {
            return credit is null or CreditStatus.Void ? CreditEffect.Earn : CreditEffect.None;
        }

        return credit switch
        {
            CreditStatus.Open => CreditEffect.Void,
            CreditStatus.Booked => CreditEffect.Refuse,
            _ => CreditEffect.None,
        };
    }

    /// <summary>The first rule a booking breaks, in the order staff should hear about it.</summary>
    public static MakeUpRefusal Check(MakeUpRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Status != CreditStatus.Open)
        {
            return MakeUpRefusal.CreditNotOpen;
        }

        if (r.ExpiresOn < r.Today)
        {
            return MakeUpRefusal.CreditExpired;
        }

        if (!r.Credit.Matches(r.Target))
        {
            return MakeUpRefusal.DifferentCourse;
        }

        if (!r.TargetIsSession)
        {
            return MakeUpRefusal.NotASession;
        }

        if (r.Date < r.Today)
        {
            return MakeUpRefusal.InThePast;
        }

        if (r.Date > r.ExpiresOn)
        {
            return MakeUpRefusal.AfterExpiry;
        }

        if (r.HasPlaceInTarget)
        {
            return MakeUpRefusal.AlreadyInClass;
        }

        if (r.AlreadyBookedThere)
        {
            return MakeUpRefusal.AlreadyBookedThere;
        }

        return r.SeatsFree > 0 ? MakeUpRefusal.None : MakeUpRefusal.NoFreeSeat;
    }
}
