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
