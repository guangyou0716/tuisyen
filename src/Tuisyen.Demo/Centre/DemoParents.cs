using Tuisyen.Core;

namespace Tuisyen.Demo.Centre;

/// <summary>The code just made: shown once on the Students page, then gone.</summary>
public sealed record IssuedParentCode(int Id, int StudentId, string StudentName, string Code, DateTimeOffset ExpiresAt);

/// <summary>One child's summary for a parent (same content as the server's ParentSummary): no ids, no other students.</summary>
public sealed record ParentView(
    string StudentName,
    string SchoolLevel,
    DateOnly Today,
    IReadOnlyList<ParentClassLine> Classes,
    IReadOnlyList<ParentSessionLine> Upcoming,
    IReadOnlyList<ParentMarkLine> RecentAttendance,
    IReadOnlyList<ParentCreditLine> Credits);

public sealed record ParentClassLine(string Name, string Subject, DayOfWeek Day, TimeOnly Start, TimeOnly End, string Room, string Teacher);

public sealed record ParentSessionLine(DateOnly Date, TimeOnly Start, TimeOnly End, string ClassName, string Room, bool IsMakeUp);

public sealed record ParentMarkLine(DateOnly Date, string ClassName, AttendanceMark Mark, bool IsMakeUp);

/// <summary>An open credit (book by <see cref="ExpiresOn"/>) or a coming booked one (<see cref="BookedClass"/> on <see cref="BookedOn"/>).</summary>
public sealed record ParentCreditLine(string FromClass, DateOnly AbsentOn, DateOnly ExpiresOn, string? BookedClass, DateOnly? BookedOn);

/// <summary>What a parent's code came to: the summary, or why not (one answer for every kind of wrong code).</summary>
public sealed record ParentRedeem(ParentView? View, DateTimeOffset? ThrottledUntil)
{
    public bool NotValid => View is null && ThrottledUntil is null;
}

/// <summary>Wrong codes in this tab (the server counts them per client address): 10 in 15 minutes, then a wait.</summary>
public sealed class ParentTries
{
    public const int Allowed = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Queue<DateTimeOffset> failures = new();

    public DateTimeOffset? BlockedUntil(DateTimeOffset now)
    {
        while (failures.Count > 0 && failures.Peek() + Window <= now)
        {
            failures.Dequeue();
        }

        return failures.Count >= Allowed ? failures.Peek() + Window : null;
    }

    public void RecordFailure(DateTimeOffset now)
    {
        _ = BlockedUntil(now);
        failures.Enqueue(now);
    }
}

/// <summary>
/// Parent one-time codes in the browser demo, with the server's rules (ParentCodeService): the code format, hashing and
/// constant-time check come from <see cref="ParentCodes"/> in Tuisyen.Core; one live code per student; a code works
/// once, until it expires or is cancelled; every failure looks the same. The clock is passed in so tests can move it.
/// In the demo the hash only mirrors the real design: the saved copy in localStorage can be read and edited by the visitor.
/// </summary>
public static class DemoParents
{
    public const int UpcomingDays = 14;
    public const int RecentMarks = 10;

    private static readonly byte[] DummyHash = ParentCodes.HashVerifier(new string('0', ParentCodes.VerifierLength));

    /// <summary>
    /// A new code for the student, valid for <see cref="ParentCodes.DefaultHours"/> hours; ends the student's earlier live
    /// codes. Null when there is no such student. <paramref name="newCode"/> is for tests (default: cryptographic random).
    /// </summary>
    public static IssuedParentCode? Issue(CentreState s, int studentId, DateTimeOffset now, Func<string>? newCode = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Students.FirstOrDefault(x => x.Id == studentId) is not { IsActive: true } student)
        {
            return null;
        }

        newCode ??= ParentCodes.NewCode;
        string code;
        var attempt = 0;
        do
        {
            // A taken selector (1 in 33 million per row) is drawn again, as the server's unique index makes it do.
            code = newCode();
            if (++attempt > 5)
            {
                throw new InvalidOperationException("No free parent-code selector after 5 tries.");
            }
        }
        while (s.ParentCodes.Any(c => c.Selector == ParentCodes.Selector(code)));

        foreach (var live in s.ParentCodes.Where(c => c.StudentId == studentId && IsLive(c, now)))
        {
            live.RevokedAt = now;
        }

        var row = new ParentCodeRow
        {
            Id = s.NewId(),
            StudentId = studentId,
            Selector = ParentCodes.Selector(code),
            VerifierHash = ParentCodes.HashVerifier(ParentCodes.Verifier(code)),
            CreatedAt = now,
            ExpiresAt = now.AddHours(ParentCodes.DefaultHours),
        };
        s.ParentCodes.Add(row);
        return new IssuedParentCode(row.Id, studentId, student.Name, ParentCodes.Format(code), row.ExpiresAt);
    }

    /// <summary>Ends a live code; a used, expired or already cancelled one stays as it is. False = nothing changed.</summary>
    public static bool Revoke(CentreState s, int codeId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.ParentCodes.FirstOrDefault(c => c.Id == codeId) is not { } row || !IsLive(row, now))
        {
            return false;
        }

        row.RevokedAt = now;
        return true;
    }

    /// <summary>
    /// The summary for the code's student, once (the code is marked used). Malformed, unknown, wrong, used, cancelled
    /// and expired codes all give <see cref="ParentRedeem.NotValid"/> and count against <paramref name="tries"/>.
    /// </summary>
    public static ParentRedeem Redeem(CentreState s, ParentTries tries, string? typed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(tries);
        if (tries.BlockedUntil(now) is { } until)
        {
            return new ParentRedeem(null, until);
        }

        if (Use(s, typed, now) is not { } studentId)
        {
            tries.RecordFailure(now);
            return new ParentRedeem(null, null);
        }

        return new ParentRedeem(Summary(s, studentId, DateOnly.FromDateTime(now.ToOffset(Clock.Offset).DateTime)), null);
    }

    private static bool IsLive(ParentCodeRow c, DateTimeOffset now) => c.UsedAt is null && c.RevokedAt is null && c.ExpiresAt > now;

    private static int? Use(CentreState s, string? typed, DateTimeOffset now)
    {
        if (ParentCodes.Normalize(typed) is not { } code)
        {
            return null;
        }

        var row = s.ParentCodes.FirstOrDefault(c => c.Selector == ParentCodes.Selector(code));
        var matches = ParentCodes.Matches(row?.VerifierHash ?? DummyHash, ParentCodes.Verifier(code));
        if (row is null || !matches || !IsLive(row, now) || !s.Students.Any(x => x.Id == row.StudentId && x.IsActive))
        {
            return null;
        }

        row.UsedAt = now;
        return row.StudentId;
    }

    /// <summary>Classes now, sessions in the next <see cref="UpcomingDays"/> days, the last <see cref="RecentMarks"/> marks, open or coming make-ups.</summary>
    public static ParentView Summary(CentreState s, int studentId, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        var last = today.AddDays(UpcomingDays - 1);
        var student = s.Students.Single(x => x.Id == studentId);
        string ClassName(int id) => s.Classes.FirstOrDefault(c => c.Id == id)?.Name ?? "?";
        string RoomName(int id) => s.Rooms.FirstOrDefault(r => r.Id == id)?.Name ?? "?";

        var classes = s.Enrolments
            .Where(e => e.StudentId == studentId && e.Status == EnrolmentStatus.Enrolled)
            .Select(e => s.Classes.First(c => c.Id == e.ClassId))
            .Where(c => c.LastSession is null || c.LastSession >= today)
            .OrderBy(c => ((int)c.Day + 6) % 7).ThenBy(c => c.Start).ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

        var credits = s.Credits
            .Where(c => c.StudentId == studentId
                && ((c.Status == CreditStatus.Open && c.ExpiresOn >= today) || (c.Status == CreditStatus.Booked && c.BookedOn >= today)))
            .OrderBy(c => c.AbsentOn).ThenBy(c => c.Id)
            .ToList();

        var upcoming = classes
            .SelectMany(c => MakeUp.SessionsBetween(c.Day, c.FirstSession, c.LastSession, today, last)
                .Select(d => new ParentSessionLine(d, c.Start, c.End, c.Name, RoomName(c.RoomId), IsMakeUp: false)))
            .Concat(credits
                .Where(c => c is { Status: CreditStatus.Booked, BookedOn: { } on } && on <= last)
                .Select(c => (Credit: c, Booked: s.Classes.FirstOrDefault(x => x.Id == c.BookedClassId)))
                .Where(x => x.Booked is not null)
                .Select(x => new ParentSessionLine(x.Credit.BookedOn!.Value, x.Booked!.Start, x.Booked.End, x.Booked.Name, RoomName(x.Booked.RoomId), IsMakeUp: true)))
            .OrderBy(x => x.Date).ThenBy(x => x.Start).ThenBy(x => x.ClassName, StringComparer.Ordinal)
            .ToList();

        var marks = s.Attendance.Where(a => a.StudentId == studentId)
            .Select(a => (Row: a, Class: s.Classes.FirstOrDefault(c => c.Id == a.ClassId)))
            .OrderByDescending(x => x.Row.SessionDate).ThenByDescending(x => x.Class?.Start).ThenByDescending(x => x.Row.Id)
            .Take(RecentMarks)
            .Select(x => new ParentMarkLine(x.Row.SessionDate, x.Class?.Name ?? "?", x.Row.Mark, x.Row.IsMakeUp))
            .ToList();

        return new ParentView(
            student.Name,
            student.SchoolLevel,
            today,
            [.. classes.Select(c => new ParentClassLine(
                c.Name, s.Subjects.FirstOrDefault(x => x.Id == c.SubjectId)?.Name ?? "?", c.Day, c.Start, c.End, RoomName(c.RoomId),
                s.Teachers.FirstOrDefault(t => t.Id == c.TeacherId)?.Name ?? "?"))],
            upcoming,
            marks,
            [.. credits.Select(c => new ParentCreditLine(
                ClassName(c.FromClassId), c.AbsentOn, c.ExpiresOn,
                c.Status == CreditStatus.Booked ? ClassName(c.BookedClassId ?? 0) : null,
                c.Status == CreditStatus.Booked ? c.BookedOn : null))]);
    }
}
