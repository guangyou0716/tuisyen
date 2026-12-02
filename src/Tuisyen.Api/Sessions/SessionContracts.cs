using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;
using Tuisyen.Core;

namespace Tuisyen.Api.Sessions;

/// <summary>A mark from the tablet. Null or an unknown value is refused.</summary>
public sealed record MarkInput(AttendanceMark? Mark);

/// <summary>Book a make-up credit into the session of <see cref="ClassId"/> on <see cref="Date"/>.</summary>
public sealed record BookInput(int ClassId, DateOnly Date);

/// <summary>A credit as staff see it: <see cref="Expired"/> is an open credit past its last day.</summary>
public enum CreditState
{
    Open,
    Expired,
    Booked,
    Void,
}

public sealed record BookingView(int ClassId, string ClassName, DateOnly Date);

public sealed record CreditView(
    int Id,
    NamedRef Student,
    NamedRef FromClass,
    string Level,
    DateOnly AbsentOn,
    DateOnly ExpiresOn,
    CreditState State,
    BookingView? Booking);

/// <summary>One line on the attendance sheet. <see cref="IsMakeUp"/> = a guest using a credit, not a seat holder.</summary>
public sealed record SheetRow(
    StudentView Student,
    bool IsMakeUp,
    AttendanceMark? Mark,
    DateTimeOffset? MarkedAt,
    CreditView? Credit);

/// <summary>
/// The attendance sheet of one session (one date) of a class. <see cref="CanMark"/> is false for
/// future dates. <see cref="SeatsFree"/> is what a make-up student could still take.
/// </summary>
public sealed record SessionSheet(
    int ClassId,
    string ClassName,
    string Level,
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End,
    DateOnly Date,
    bool CanMark,
    DateOnly? Previous,
    DateOnly? Next,
    int Capacity,
    int SeatsHeld,
    int MakeUpsBooked,
    int SeatsFree,
    IReadOnlyList<SheetRow> Students);

/// <summary>Recent and coming session dates of a class; <see cref="Latest"/> is the last one on or before today.</summary>
public sealed record SessionDates(int ClassId, string ClassName, DayOfWeek Day, DateOnly? Latest, IReadOnlyList<DateOnly> Dates);

/// <summary>A session a credit could be booked into.</summary>
public sealed record MakeUpOption(
    int ClassId,
    string ClassName,
    string Teacher,
    string Room,
    DayOfWeek Day,
    TimeOnly Start,
    TimeOnly End,
    DateOnly Date,
    int SeatsFree);

public sealed record MakeUpChoices(CreditView Credit, IReadOnlyList<MakeUpOption> Options);

/// <summary>Settings under "MakeUp" in configuration.</summary>
public sealed class MakeUpSettings
{
    /// <summary>How many days after the absence a make-up session can be on.</summary>
    public int CreditDays { get; set; } = 60;
}

public abstract record SessionOutcome<T>
{
    public sealed record Done(T Value) : SessionOutcome<T>;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : SessionOutcome<T>;
    public sealed record NotFound : SessionOutcome<T>;
    public sealed record Conflict(string Title, string Detail) : SessionOutcome<T>;
}
