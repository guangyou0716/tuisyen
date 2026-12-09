using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Classes;

/// <summary>Term roll-over: continue a class into the next term (rules in <see cref="TermRollover"/>).</summary>
public sealed partial class ClassService
{
    private sealed record RolloverDraft(
        TuitionClass Old,
        ClassInput NewClass,
        RolloverPlan Plan,
        Dictionary<string, string[]> Problems,
        IReadOnlyList<ClashView> Clashes,
        int? RolledInto);

    /// <summary>The same checks as <see cref="RolloverAsync"/>, without saving or locking. Null when there is no such class.</summary>
    public async Task<RolloverPreview?> CheckRolloverAsync(int id, RolloverInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var old = await db.Classes.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (old is null)
        {
            return null;
        }

        var d = await DraftRolloverAsync(old, input, ct);
        return new RolloverPreview(
            d.Problems.Count == 0 && d.Clashes.Count == 0 && d.RolledInto is null,
            d.Problems,
            d.Clashes,
            d.Plan.TrimOldTo ?? old.EndsOn,
            d.Plan.Enrolled,
            d.Plan.Waiting,
            d.Plan.Skipped,
            d.RolledInto);
    }

    /// <summary>
    /// Creates the next term's class, ends the old one the day before (when it would run on) and brings its students
    /// along, as one transaction under the weekday lock and the old class's row lock.
    /// </summary>
    public async Task<RolloverOutcome> RolloverAsync(int id, RolloverInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var day = await db.Classes.Where(c => c.Id == id).Select(c => (DayOfWeek?)c.Day).SingleOrDefaultAsync(ct);
        if (day is null)
        {
            return new RolloverOutcome.NotFound();
        }

        // Same order as class edits: weekday lock, then the class row (which also settles its offers).
        await LockDaysAsync([day.Value], ct);
        await enrolments.LockAndSettleAsync(id, ct);
        var old = await db.Classes.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (old is null)
        {
            return new RolloverOutcome.NotFound();
        }

        var d = await DraftRolloverAsync(old, input, ct);
        if (d.RolledInto is { } into)
        {
            return new RolloverOutcome.Already(into);
        }

        if (input.Version is not { } version)
        {
            d.Problems["version"] = ["Send the version you loaded, so edits by someone else are not overwritten."];
        }
        else if (version != old.Version)
        {
            return new RolloverOutcome.Stale();
        }

        if (d.Problems.Count > 0)
        {
            return new RolloverOutcome.Invalid(d.Problems);
        }

        if (d.Clashes.Count > 0)
        {
            return new RolloverOutcome.Clashes(d.Clashes);
        }

        try
        {
            // 1. End the old class first, in its own statement, so the exclusion constraints never see both classes
            //    on a shared date.
            if (d.Plan.TrimOldTo is { } trimTo)
            {
                db.Entry(old).Property(c => c.Version).OriginalValue = input.Version!.Value;
                old.EndsOn = trimTo;
                old.LastSession = new DateSpan(old.StartsOn, trimTo).SessionsOn(old.Day)!.Value.To;
                await db.SaveChangesAsync(ct);
            }

            // 2. The new class.
            var created = new TuitionClass { Name = "", Level = "", RolledFromId = old.Id };
            Apply(created, d.NewClass);
            db.Classes.Add(created);
            await db.SaveChangesAsync(ct);

            // 3. Its places, keeping the old queue order (JoinedAt).
            db.Enrolments.AddRange(d.Plan.Carried.Select(p => new Enrolment
            {
                ClassId = created.Id,
                StudentId = p.StudentId,
                Status = p.Status,
                JoinedAt = p.JoinedAt,
            }));
            await db.SaveChangesAsync(ct);

            // 4. Free seats go to the head of the carried queue straight away.
            await enrolments.LockAndSettleAsync(created.Id, ct);
            await tx.CommitAsync(ct);

            return new RolloverOutcome.Done(new RolloverDone(
                (await GetAsync(created.Id, ct))!,
                (await GetAsync(old.Id, ct))!,
                d.Plan.Enrolled,
                d.Plan.Waiting,
                d.Plan.Skipped));
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync(ct);
            return new RolloverOutcome.Stale();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
        {
            // Backstop: a writer that skips the weekday lock booked the teacher or room meanwhile.
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return new RolloverOutcome.Clashes(await FindClashesAsync(d.NewClass, id, ct));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: TuisyenDb.OneRolloverIndex })
        {
            // Backstop: continued meanwhile by a writer that skips the class lock.
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var winner = await db.Classes.Where(c => c.RolledFromId == id).Select(c => c.Id).SingleAsync(ct);
            return new RolloverOutcome.Already(winner);
        }
    }

    private async Task<RolloverDraft> DraftRolloverAsync(TuitionClass old, RolloverInput input, CancellationToken ct)
    {
        var rolledInto = await db.Classes.Where(c => c.RolledFromId == old.Id).Select(c => (int?)c.Id).SingleOrDefaultAsync(ct);

        var newClass = new ClassInput(
            old.Name, old.Level, old.SubjectId, old.TeacherId, old.RoomId, old.Day, old.StartTime, old.EndTime,
            input.Capacity ?? old.Capacity, input.StartsOn, input.EndsOn);

        // The normal class rules for the new one (teacher and room still in use, seats, dates that meet).
        var problems = await ValidateAsync(newClass, 0, ct);

        var lastMark = await db.Attendance.Where(a => a.ClassId == old.Id).MaxAsync(a => (DateOnly?)a.SessionDate, ct);
        var lastBooking = await db.MakeUpCredits
            .Where(c => c.BookedClassId == old.Id && c.Status == CreditStatus.Booked)
            .MaxAsync(c => c.BookedOn, ct);
        DateOnly? lastRecord = lastMark is null ? lastBooking : lastBooking is null ? lastMark : (lastMark > lastBooking ? lastMark : lastBooking);

        var places = await db.Enrolments.AsNoTracking()
            .Where(e => e.ClassId == old.Id
                && (e.Status == EnrolmentStatus.Waiting || e.Status == EnrolmentStatus.Offered || e.Status == EnrolmentStatus.Enrolled))
            .Select(e => new RolloverPlace(e.Id, e.StudentId, e.Status, e.JoinedAt, e.Student.IsActive))
            .ToListAsync(ct);

        var plan = TermRollover.Plan(
            new DateSpan(old.StartsOn, old.EndsOn),
            old.Day,
            lastRecord,
            new DateSpan(input.StartsOn, input.EndsOn),
            newClass.Capacity,
            places,
            input.CarryWaiting,
            CentreClock.Today(clock));

        foreach (var p in plan.Problems)
        {
            var (field, message) = p.Kind switch
            {
                RolloverProblemKind.StartsTooSoon => ("startsOn", text["Rollover.StartsTooSoon", CentreFormat.Date(p.Date!.Value)].Value),
                RolloverProblemKind.NotAfterFirstSession => ("startsOn", text["Rollover.NotAfterFirstSession", CentreFormat.Date(p.Date!.Value)].Value),
                RolloverProblemKind.NotAfterLastRecord => ("startsOn", text["Rollover.NotAfterLastRecord", CentreFormat.Date(p.Date!.Value)].Value),
                RolloverProblemKind.TooManyForSeats => ("capacity", text["Rollover.TooManyForSeats", p.Count, p.Seats].Value),
                _ => throw new InvalidOperationException($"Unhandled roll-over problem {p.Kind}"),
            };
            problems[field] = problems.TryGetValue(field, out var existing) ? [.. existing, message] : [message];
        }

        // The old class is skipped: once trimmed it no longer shares a date with the new one.
        var clashes = problems.Count == 0 ? await FindClashesAsync(newClass, old.Id, ct) : [];
        return new RolloverDraft(old, newClass, plan, problems, clashes, rolledInto);
    }
}
