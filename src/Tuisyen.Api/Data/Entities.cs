using Tuisyen.Core;

namespace Tuisyen.Api.Data;

public sealed class Subject
{
    public int Id { get; set; }
    public required string Name { get; set; }
}

public sealed class Teacher
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Room
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public int Seats { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>A weekly class, e.g. "Form 4 Add Maths" every Monday 16:00-17:30 in Room B.</summary>
public sealed class TuitionClass
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string Level { get; set; }
    public int SubjectId { get; set; }
    public Subject Subject { get; set; } = null!;
    public int TeacherId { get; set; }
    public Teacher Teacher { get; set; } = null!;
    public int RoomId { get; set; }
    public Room Room { get; set; } = null!;
    public DayOfWeek Day { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public int Capacity { get; set; }

    /// <summary>Dates as entered by staff (inclusive). Null <see cref="EndsOn"/> = no end date yet.</summary>
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }

    /// <summary>
    /// First and last real meeting date, derived from the dates above and <see cref="Day"/>.
    /// The database exclusion constraints compare these, so two classes only collide there
    /// when they truly meet on a shared date (same rule as <c>ClashChecker</c>).
    /// </summary>
    public DateOnly FirstSession { get; set; }
    public DateOnly? LastSession { get; set; }

    /// <summary>PostgreSQL xmin, used for optimistic concurrency on edits.</summary>
    public uint Version { get; set; }
}

/// <summary>A parent or guardian. Synthetic data only in this repo; the phone number is optional.</summary>
public sealed class Guardian
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string? Phone { get; set; }
}

public sealed class Student
{
    public int Id { get; set; }
    public required string Name { get; set; }

    /// <summary>School year, e.g. "Form 4" or "Standard 6".</summary>
    public required string SchoolLevel { get; set; }
    public int GuardianId { get; set; }
    public Guardian Guardian { get; set; } = null!;
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// A student's place in one class: waiting, offered (seat held until <see cref="OfferExpiresAt"/>),
/// enrolled, or ended (withdrawn / declined / expired). Rows are never deleted, so the history stays.
/// </summary>
public sealed class Enrolment
{
    public int Id { get; set; }
    public int ClassId { get; set; }
    public TuitionClass Class { get; set; } = null!;
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public EnrolmentStatus Status { get; set; }

    /// <summary>When the student asked for a place; the waiting list is in this order.</summary>
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? OfferExpiresAt { get; set; }

    /// <summary>When the place ended (withdrawn, declined or expired).</summary>
    public DateTimeOffset? EndedAt { get; set; }
}
