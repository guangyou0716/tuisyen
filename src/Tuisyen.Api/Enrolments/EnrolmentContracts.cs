using Tuisyen.Api.Classes;
using Tuisyen.Core;

namespace Tuisyen.Api.Enrolments;

public sealed record GuardianInput(string? Name, string? Phone);

public sealed record GuardianView(int Id, string Name, string? Phone);

public sealed record StudentInput(string? Name, string? SchoolLevel, int GuardianId);

public sealed record StudentView(int Id, string Name, string SchoolLevel, NamedRef Guardian);

public sealed record EnrolInput(int StudentId);

/// <summary>
/// One place in a class. <see cref="Position"/> is 1 for the first student in the queue (waiting only).
/// Times are UTC; the screens show them in Malaysia time.
/// </summary>
public sealed record PlaceView(
    int Id,
    int ClassId,
    string ClassName,
    StudentView Student,
    EnrolmentStatus Status,
    DateTimeOffset JoinedAt,
    DateTimeOffset? OfferExpiresAt,
    DateTimeOffset? EndedAt,
    int? Position);

/// <summary>
/// Who holds the seats in a class and who is queueing for one. <see cref="SeatsFree"/> is what a new permanent
/// student can take; <see cref="MakeUpGuestSeats"/> seats are held by make-up guests on the busiest coming session.
/// </summary>
public sealed record Roster(
    int ClassId,
    string ClassName,
    int Capacity,
    int SeatsHeld,
    int SeatsFree,
    int OfferHours,
    IReadOnlyList<PlaceView> Enrolled,
    IReadOnlyList<PlaceView> Offered,
    IReadOnlyList<PlaceView> Waiting,
    int MakeUpGuestSeats);

/// <summary>Settings under "Offers" in configuration.</summary>
public sealed class OfferOptions
{
    /// <summary>How long a freed seat is held for the next student in the queue.</summary>
    public int Hours { get; set; } = 48;

    /// <summary>How often expired offers are moved on in the background; 0 turns the sweep off (tests).</summary>
    public int SweepSeconds { get; set; } = 60;
}

public abstract record PlaceOutcome
{
    public sealed record Done(PlaceView Place) : PlaceOutcome;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : PlaceOutcome;
    public sealed record NotFound : PlaceOutcome;

    /// <summary>The move is not possible from where the place is now (e.g. accepting an offer that expired).</summary>
    public sealed record Conflict(string Title, string Detail, PlaceView? Current) : PlaceOutcome;
}
