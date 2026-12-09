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

    /// <summary>The class this one continues from the previous term (see <c>Core.TermRollover</c>); each class is continued at most once.</summary>
    public int? RolledFromId { get; set; }
    public TuitionClass? RolledFrom { get; set; }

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

/// <summary>
/// One student's mark for one session (date) of a class. <see cref="IsMakeUp"/> is true when the
/// student came as a make-up guest (they hold a booked credit for this session, not a seat).
/// </summary>
public sealed class Attendance
{
    public int Id { get; set; }
    public int ClassId { get; set; }
    public TuitionClass Class { get; set; } = null!;
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public DateOnly SessionDate { get; set; }
    public AttendanceMark Mark { get; set; }
    public bool IsMakeUp { get; set; }
    public DateTimeOffset MarkedAt { get; set; }
}

/// <summary>
/// A make-up class credit, earned by one absence (<see cref="AttendanceId"/>, at most one credit per
/// absence) and spent by booking it into one session of a class with the same subject and level. Never deleted.
/// </summary>
public sealed class MakeUpCredit
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public int AttendanceId { get; set; }
    public Attendance Attendance { get; set; } = null!;

    /// <summary>The class that was missed.</summary>
    public int FromClassId { get; set; }
    public TuitionClass FromClass { get; set; } = null!;
    public DateOnly AbsentOn { get; set; }

    /// <summary>Last day a make-up session can be on (inclusive).</summary>
    public DateOnly ExpiresOn { get; set; }
    public CreditStatus Status { get; set; }
    public int? BookedClassId { get; set; }
    public TuitionClass? BookedClass { get; set; }
    public DateOnly? BookedOn { get; set; }
    public DateTimeOffset? BookedAt { get; set; }
}

/// <summary>What a staff account may do.</summary>
public enum StaffRole
{
    /// <summary>Front desk / owner: everything.</summary>
    Admin,

    /// <summary>Sees and marks only the classes they teach.</summary>
    Teacher,
}

/// <summary>A staff sign-in. Passwords are stored only as ASP.NET Core Identity hashes (PBKDF2).</summary>
public sealed class StaffUser
{
    public int Id { get; set; }

    /// <summary>Lower-case, trimmed (see <c>SignInRules.NormalizeUserName</c>).</summary>
    public required string UserName { get; set; }
    public required string DisplayName { get; set; }
    public required string PasswordHash { get; set; }
    public StaffRole Role { get; set; }

    /// <summary>The teacher this account belongs to; required for <see cref="StaffRole.Teacher"/>, empty for admins.</summary>
    public int? TeacherId { get; set; }
    public Teacher? Teacher { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>Changes when the password or role changes or the account is turned off, which ends existing sessions.</summary>
    public required string SecurityStamp { get; set; }
    public int FailedSignIns { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A one-time code that shows a parent one student's summary (see <c>Core.ParentCodes</c>). The code itself is never
/// stored: only its selector (to find the row) and a SHA-256 hash of its verifier. Used once; never deleted.
/// </summary>
public sealed class ParentCode
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public Student Student { get; set; } = null!;
    public required string Selector { get; set; }
    public required byte[] VerifierHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The staff account that issued it.</summary>
    public int CreatedById { get; set; }
    public StaffUser CreatedBy { get; set; } = null!;
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
