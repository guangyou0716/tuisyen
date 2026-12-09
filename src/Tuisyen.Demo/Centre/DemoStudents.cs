using Tuisyen.Api.Localization;
using Tuisyen.Core;
using static Tuisyen.Demo.Localization.Words;

namespace Tuisyen.Demo.Centre;

/// <summary>A place that ended because the student left.</summary>
public sealed record DemoEndedPlace(int ClassId, string ClassName, EnrolmentStatus Was);

/// <summary>The answer of a student change: an error (nothing changed) or the student, with what ended when they left.</summary>
public sealed record StudentChange(string? Error, StudentRow? Student, IReadOnlyList<DemoEndedPlace> Ended, int CodesRevoked)
{
    public bool Ok => Error is null;

    public static StudentChange Failed(string error) => new(error, null, [], 0);
}

/// <summary>
/// Correct a student, mark them as left, bring them back: the browser demo's copy of the server's StudentAdmin, with
/// the same rules and messages. Leaving ends every waiting / offered / enrolled place (each class is then settled, so a
/// freed seat goes to its queue), cancels live parent codes and keeps history; a coming make-up booking must be
/// cancelled first. "Today" and "now" are passed in, so the rules are testable without a browser or the real date.
/// </summary>
public static class DemoStudents
{
    public const int NameMax = 80;
    public const int LevelMax = 20; // the demo's add form allows 20 (the server 40)

    public static IEnumerable<StudentRow> Active(CentreState s) => s.Students.Where(x => x.IsActive);

    public static IEnumerable<StudentRow> Left(CentreState s) => s.Students.Where(x => !x.IsActive);

    public static StudentChange Edit(CentreState s, int id, string? name, string? level, int guardianId)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Students.FirstOrDefault(x => x.Id == id) is not { } student)
        {
            return StudentChange.Failed(L["Students.Gone"]);
        }

        name = name?.Trim() ?? "";
        level = level?.Trim() ?? "";
        if (name.Length is 0 or > NameMax || name.Any(char.IsControl))
        {
            return StudentChange.Failed(L["Student.NameRule", NameMax]);
        }

        if (level.Length is 0 or > LevelMax || level.Any(char.IsControl))
        {
            return StudentChange.Failed(L["Student.LevelRule", LevelMax]);
        }

        if (s.Guardians.FirstOrDefault(g => g.Id == guardianId) is not { } guardian)
        {
            return StudentChange.Failed(L["Student.PickGuardian"]);
        }

        // As the server's unique (guardian, name) index.
        if (s.Students.Any(x => x.Id != id && x.GuardianId == guardianId && x.Name == name))
        {
            return StudentChange.Failed(L["Student.Duplicate", guardian.Name, name]);
        }

        (student.Name, student.SchoolLevel, student.GuardianId) = (name, level, guardianId);
        return new StudentChange(null, student, [], 0);
    }

    /// <summary>
    /// Marks the student as left. Already left: nothing to do. <paramref name="settle"/> brings a class's queue up to
    /// date (DemoCentre.SettleClass); it is called once per class the student had a place in. The caller saves.
    /// </summary>
    public static StudentChange Deactivate(CentreState s, int id, DateOnly today, DateTimeOffset now, Action<int> settle)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(settle);
        if (s.Students.FirstOrDefault(x => x.Id == id) is not { } student)
        {
            return StudentChange.Failed(L["Students.Gone"]);
        }

        if (!student.IsActive)
        {
            return new StudentChange(null, student, [], 0);
        }

        string ClassName(int classId) => s.Classes.FirstOrDefault(c => c.Id == classId)?.Name ?? "?";
        var coming = s.Credits
            .Where(c => c.StudentId == id && c.Status == CreditStatus.Booked && c.BookedOn >= today)
            .OrderBy(c => c.BookedOn).ThenBy(c => c.Id)
            .ToList();
        if (coming.Count > 0)
        {
            var list = string.Join(", ", coming.Select(c => L["Student.BookingOn", ClassName(c.BookedClassId!.Value), CentreFormat.Date(c.BookedOn!.Value)].Value));
            return StudentChange.Failed(L["Student.LeaveHasBookings", student.Name, list]);
        }

        var live = s.Enrolments.Where(e => e.StudentId == id && WaitingList.IsLive(e.Status)).OrderBy(e => e.ClassId).ToList();
        var ended = live.Select(e => new DemoEndedPlace(e.ClassId, ClassName(e.ClassId), e.Status)).ToList();
        foreach (var place in live)
        {
            place.Status = EnrolmentStatus.Withdrawn;
            place.OfferExpiresAt = null;
            place.EndedAt = now;
        }

        var codes = s.ParentCodes.Where(c => c.StudentId == id && c.UsedAt is null && c.RevokedAt is null && c.ExpiresAt > now).ToList();
        foreach (var code in codes)
        {
            code.RevokedAt = now;
        }

        student.IsActive = false;
        foreach (var classId in live.Select(e => e.ClassId).Distinct())
        {
            settle(classId); // each freed seat goes to the next in that class's queue
        }

        return new StudentChange(null, student, ended, codes.Count);
    }

    /// <summary>Brings a student who left back into the lists; their old places stay ended. The caller saves.</summary>
    public static StudentChange Reactivate(CentreState s, int id)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Students.FirstOrDefault(x => x.Id == id) is not { } student)
        {
            return StudentChange.Failed(L["Students.Gone"]);
        }

        student.IsActive = true;
        return new StudentChange(null, student, [], 0);
    }
}
