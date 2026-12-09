using Tuisyen.Api.Localization;
using Tuisyen.Core;
using static Tuisyen.Demo.Localization.Words;

namespace Tuisyen.Demo.Centre;

/// <summary>What the front desk asks for when continuing a class into the next term.</summary>
public sealed record RolloverRequest(DateOnly StartsOn, DateOnly? EndsOn, int Capacity, bool CarryWaiting);

/// <summary>
/// The answer of <see cref="DemoRollover.Preview"/>: the normal class check of the new class plus the roll-over
/// problems (in <see cref="Check"/>), the counts, the old class's end date afterwards, and the follow-on class when the
/// class was already continued.
/// </summary>
public sealed record DemoRolloverPreview(ClassCheck Check, RolloverPlan Plan, DateOnly? OldEndsOn, int? RolledInto)
{
    public bool Ok => Check.CanSave && RolledInto is null;
}

/// <summary>
/// Term roll-over in the browser demo, with the server's rules (<see cref="TermRollover"/> from Tuisyen.Core, the same
/// messages as ClassService.Rollover): the new class takes the old one's slot from the new dates, the old one ends the
/// day before, enrolled students keep their seats and the queue keeps its order. Each class is continued once.
/// The normal class check is passed in (<c>DemoCentre.Check</c>), so this stays testable without a browser.
/// </summary>
public static class DemoRollover
{
    public static DemoRolloverPreview? Preview(CentreState s, int classId, RolloverRequest r, DateOnly today, Func<ClassDraft, int, ClassCheck> check)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(check);
        var old = s.Classes.FirstOrDefault(c => c.Id == classId);
        if (old is null)
        {
            return null;
        }

        var rolledInto = s.Classes.FirstOrDefault(c => c.RolledFromId == old.Id)?.Id;
        var draft = Draft(old, r);

        // As the server: the normal rules for a new class; the old class is left out of the clashes, because once
        // it ends the day before the new term it no longer shares a date with it.
        var basic = check(draft, 0);
        var problems = basic.Problems.ToDictionary(p => p.Key, p => p.Value);
        IReadOnlyList<ClashView> clashes = [.. basic.Clashes.Where(c => c.Other.Id != old.Id)];

        var lastMark = s.Attendance.Where(a => a.ClassId == old.Id).Select(a => (DateOnly?)a.SessionDate).Max();
        var lastBooking = s.Credits.Where(c => c.BookedClassId == old.Id && c.Status == CreditStatus.Booked).Select(c => c.BookedOn).Max();
        DateOnly? lastRecord = lastMark is null ? lastBooking : lastBooking is null ? lastMark : (lastMark > lastBooking ? lastMark : lastBooking);

        var places = s.Enrolments
            .Where(e => e.ClassId == old.Id && WaitingList.IsLive(e.Status))
            .Select(e => new RolloverPlace(e.Id, e.StudentId, e.Status, e.JoinedAt, StudentIsActive: s.Students.Any(x => x.Id == e.StudentId && x.IsActive)))
            .ToList();

        var plan = TermRollover.Plan(new DateSpan(old.StartsOn, old.EndsOn), old.Day, lastRecord, new DateSpan(r.StartsOn, r.EndsOn), r.Capacity, places, r.CarryWaiting, today);
        foreach (var p in plan.Problems)
        {
            var (field, message) = Message(p);
            problems[field] = problems.TryGetValue(field, out var existing) ? [.. existing, message] : [message];
        }

        if (problems.Count > 0)
        {
            clashes = []; // the server only looks for clashes once the fields are fine
        }

        return new DemoRolloverPreview(new ClassCheck(problems, clashes), plan, plan.TrimOldTo ?? old.EndsOn, rolledInto);
    }

    /// <summary>
    /// Continues the class; returns the new class, or null (nothing changed) while the preview is not fine.
    /// <paramref name="settle"/> offers free seats in the new class to the head of the queue. The caller saves.
    /// </summary>
    public static ClassRow? Apply(
        CentreState s,
        int classId,
        RolloverRequest r,
        DateOnly today,
        Func<ClassDraft, int, ClassCheck> check,
        Action<int> settle,
        out DemoRolloverPreview? preview)
    {
        ArgumentNullException.ThrowIfNull(settle);
        preview = Preview(s, classId, r, today, check);
        if (preview is not { Ok: true })
        {
            return null;
        }

        var old = s.Classes.Single(c => c.Id == classId);
        if (preview.Plan.TrimOldTo is { } trimTo)
        {
            old.EndsOn = trimTo;
            old.LastSession = new DateSpan(old.StartsOn, trimTo).SessionsOn(old.Day)!.Value.To;
        }

        var sessions = new DateSpan(r.StartsOn, r.EndsOn).SessionsOn(old.Day)!.Value;
        var created = new ClassRow
        {
            Id = s.NewId(),
            Name = old.Name,
            Level = old.Level,
            SubjectId = old.SubjectId,
            TeacherId = old.TeacherId,
            RoomId = old.RoomId,
            Day = old.Day,
            Start = old.Start,
            End = old.End,
            Capacity = r.Capacity,
            StartsOn = r.StartsOn,
            EndsOn = r.EndsOn,
            FirstSession = sessions.From,
            LastSession = sessions.To,
            RolledFromId = old.Id,
        };
        s.Classes.Add(created);
        foreach (var p in preview.Plan.Carried)
        {
            s.Enrolments.Add(new EnrolmentRow { Id = s.NewId(), ClassId = created.Id, StudentId = p.StudentId, Status = p.Status, JoinedAt = p.JoinedAt });
        }

        settle(created.Id);
        return created;
    }

    private static ClassDraft Draft(ClassRow old, RolloverRequest r) =>
        new(old.Name, old.Level, old.SubjectId, old.TeacherId, old.RoomId, old.Day, old.Start, old.End, r.Capacity, r.StartsOn, r.EndsOn);

    private static (string Field, string Message) Message(RolloverProblem p) => p.Kind switch
    {
        RolloverProblemKind.StartsTooSoon => ("startsOn", L["Rollover.StartsTooSoon", CentreFormat.Date(p.Date!.Value)]),
        RolloverProblemKind.NotAfterFirstSession => ("startsOn", L["Rollover.NotAfterFirstSession", CentreFormat.Date(p.Date!.Value)]),
        RolloverProblemKind.NotAfterLastRecord => ("startsOn", L["Rollover.NotAfterLastRecord", CentreFormat.Date(p.Date!.Value)]),
        RolloverProblemKind.TooManyForSeats => ("capacity", L["Rollover.TooManyForSeats", p.Count, p.Seats]),
        _ => throw new InvalidOperationException($"Unhandled roll-over problem {p.Kind}"),
    };
}
