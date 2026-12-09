using System.Text.Json.Serialization;
using Tuisyen.Core;

namespace Tuisyen.Demo.Centre;

/// <summary>A class as the form edits it (the demo's ClassInput).</summary>
public sealed record ClassDraft(
    string Name, string Level, int SubjectId, int TeacherId, int RoomId, DayOfWeek Day,
    TimeOnly Start, TimeOnly End, int Capacity, DateOnly StartsOn, DateOnly? EndsOn);

public sealed record ClashView(ClassRow Other, ClashKind Kind, string Teacher, string Room);

public sealed record ClassCheck(IReadOnlyDictionary<string, string[]> Problems, IReadOnlyList<ClashView> Clashes)
{
    public bool CanSave => Problems.Count == 0 && Clashes.Count == 0;
}

/// <summary>Everything the demo centre knows, saved as one JSON document in this browser's localStorage.</summary>
public sealed class CentreState
{
    /// <summary>Bumped when the shape changes; an older saved copy is replaced by a fresh seed.</summary>
    public const int CurrentVersion = 2; // 2: account ids + turned off, retired rooms

    public int Version { get; set; } = CurrentVersion;
    public int NextId { get; set; } = 1;
    public DateOnly SeededOn { get; set; }
    public List<SubjectRow> Subjects { get; set; } = [];
    public List<TeacherRow> Teachers { get; set; } = [];
    public List<RoomRow> Rooms { get; set; } = [];
    public List<ClassRow> Classes { get; set; } = [];
    public List<GuardianRow> Guardians { get; set; } = [];
    public List<StudentRow> Students { get; set; } = [];
    public List<EnrolmentRow> Enrolments { get; set; } = [];
    public List<AttendanceRow> Attendance { get; set; } = [];
    public List<CreditRow> Credits { get; set; } = [];
    public List<AccountRow> Accounts { get; set; } = [];

    /// <summary>Parent one-time codes (added after version 2; an older saved copy simply has none yet).</summary>
    public List<ParentCodeRow> ParentCodes { get; set; } = [];

    public int NewId() => NextId++;
}

public sealed class SubjectRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class TeacherRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public sealed class RoomRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Seats { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class ClassRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Level { get; set; } = "";
    public int SubjectId { get; set; }
    public int TeacherId { get; set; }
    public int RoomId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly Start { get; set; }
    public TimeOnly End { get; set; }
    public int Capacity { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    public DateOnly FirstSession { get; set; }
    public DateOnly? LastSession { get; set; }

    /// <summary>The class this one continues from the previous term (term roll-over); null in copies saved before it.</summary>
    public int? RolledFromId { get; set; }

    public ScheduledClass ToScheduled() =>
        new(Id, Name, TeacherId, RoomId, new WeeklySlot(Day, Start, End), new DateSpan(StartsOn, EndsOn));

    public bool MeetsOn(DateOnly date) => MakeUp.IsSession(Day, FirstSession, LastSession, date);
}

public sealed class GuardianRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class StudentRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string SchoolLevel { get; set; } = "";
    public int GuardianId { get; set; }

    /// <summary>False once the student left (added after version 2; an older saved copy reads as true).</summary>
    public bool IsActive { get; set; } = true;
}

public sealed class EnrolmentRow
{
    public int Id { get; set; }
    public int ClassId { get; set; }
    public int StudentId { get; set; }
    public EnrolmentStatus Status { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
    public DateTimeOffset? OfferExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }

    public Place ToPlace() => new(Id, Status, JoinedAt, OfferExpiresAt);
}

public sealed class AttendanceRow
{
    public int Id { get; set; }
    public int ClassId { get; set; }
    public int StudentId { get; set; }
    public DateOnly SessionDate { get; set; }
    public AttendanceMark Mark { get; set; }
    public bool IsMakeUp { get; set; }
    public DateTimeOffset MarkedAt { get; set; }
}

public sealed class CreditRow
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public int AttendanceId { get; set; }
    public int FromClassId { get; set; }
    public DateOnly AbsentOn { get; set; }
    public DateOnly ExpiresOn { get; set; }
    public CreditStatus Status { get; set; }
    public int? BookedClassId { get; set; }
    public DateOnly? BookedOn { get; set; }
}

/// <summary>
/// A parent one-time code as the server keeps it: the selector finds the row, only a hash of the verifier is kept
/// (<see cref="Tuisyen.Core.ParentCodes"/>). The code itself is shown once and never saved.
/// </summary>
public sealed class ParentCodeRow
{
    public int Id { get; set; }
    public int StudentId { get; set; }
    public string Selector { get; set; } = "";
    public byte[] VerifierHash { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public enum DemoRole
{
    Admin,
    Teacher,
}

/// <summary>A demo sign-in. The password is public (printed on the sign-in page), so nothing secret is kept.</summary>
public sealed class AccountRow
{
    public int Id { get; set; }
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public DemoRole Role { get; set; }
    public int? TeacherId { get; set; }
    public bool IsActive { get; set; } = true;
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(CentreState))]
[JsonSerializable(typeof(AccountRow))]
internal sealed partial class CentreJson : JsonSerializerContext;
