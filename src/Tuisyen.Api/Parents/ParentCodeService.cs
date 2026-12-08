using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Npgsql;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Sessions;
using Tuisyen.Api.Staff;
using Tuisyen.Core;

namespace Tuisyen.Api.Parents;

/// <summary>Wrong parent codes per client address (in memory), so codes cannot be guessed by trying many.</summary>
public sealed class ParentCodeThrottle(TimeProvider clock, IOptions<ParentCodeOptions> options)
    : ClientFailureThrottle(clock, () => options.Value.FailuresPerClient, () => TimeSpan.FromMinutes(options.Value.WindowMinutes));

/// <summary>
/// Issues, lists and revokes parent codes (front desk) and turns a code into one child's summary (anyone with the code,
/// once). See <see cref="ParentCodes"/> for the code format.
/// </summary>
public sealed class ParentCodeService(TuisyenDb db, TimeProvider clock, ParentCodeThrottle throttle, IStringLocalizer<Text> text)
{
    public const int UpcomingDays = 14;
    public const int RecentMarks = 10;

    /// <summary>Compared against when the selector is unknown, so a miss costs the same as a wrong verifier.</summary>
    private static readonly byte[] DummyHash = ParentCodes.HashVerifier(new string('0', ParentCodes.VerifierLength));

    public async Task<IssueOutcome> IssueAsync(int studentId, ParentCodeInput? input, int staffUserId, CancellationToken ct)
    {
        var hours = input?.Hours ?? ParentCodes.DefaultHours;
        if (hours is < ParentCodes.MinHours or > ParentCodes.MaxHours)
        {
            return new IssueOutcome.Invalid(new Dictionary<string, string[]>
            {
                ["hours"] = [text["Parent.HoursRule", ParentCodes.MinHours, ParentCodes.MaxHours]],
            });
        }

        if (!await db.Students.AnyAsync(s => s.Id == studentId && s.IsActive, ct))
        {
            return new IssueOutcome.NotFound();
        }

        for (var attempt = 1; ; attempt++)
        {
            var now = clock.GetUtcNow();
            var code = ParentCodes.NewCode();
            var row = new ParentCode
            {
                StudentId = studentId,
                Selector = ParentCodes.Selector(code),
                VerifierHash = ParentCodes.HashVerifier(ParentCodes.Verifier(code)),
                CreatedAt = now,
                ExpiresAt = now.AddHours(hours),
                CreatedById = staffUserId,
            };

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // One live code per student: a new one ends the earlier unused ones.
            await db.ParentCodes
                .Where(c => c.StudentId == studentId && c.UsedAt == null && c.RevokedAt == null && c.ExpiresAt > now)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.RevokedAt, now), ct);
            db.ParentCodes.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return new IssueOutcome.Issued(new ParentCodeIssued(row.Id, ParentCodes.Format(code), row.ExpiresAt));
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } && attempt < 5)
            {
                // The random selector is taken (1 in 33 million per live row): roll back and draw again.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<IReadOnlyList<ParentCodeView>?> ListAsync(int studentId, CancellationToken ct)
    {
        if (!await db.Students.AnyAsync(s => s.Id == studentId, ct))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var rows = await db.ParentCodes.AsNoTracking().Where(c => c.StudentId == studentId)
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
            .Select(c => new { c.Id, c.CreatedAt, c.ExpiresAt, c.UsedAt, c.RevokedAt })
            .ToListAsync(ct);
        return [.. rows.Select(c => new ParentCodeView(
            c.Id,
            c.UsedAt is not null ? ParentCodeState.Used
                : c.RevokedAt is not null ? ParentCodeState.Revoked
                : c.ExpiresAt <= now ? ParentCodeState.Expired
                : ParentCodeState.Active,
            c.CreatedAt, c.ExpiresAt, c.UsedAt, c.RevokedAt))];
    }

    /// <summary>Ends a live code; a used, expired or already revoked one stays as it is. False = no such code.</summary>
    public async Task<bool> RevokeAsync(int codeId, CancellationToken ct)
    {
        if (!await db.ParentCodes.AnyAsync(c => c.Id == codeId, ct))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await db.ParentCodes
            .Where(c => c.Id == codeId && c.UsedAt == null && c.RevokedAt == null && c.ExpiresAt > now)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.RevokedAt, now), ct);
        return true;
    }

    /// <summary>
    /// The summary for the code's student, once. Every failure looks the same and counts against the client's limit.
    /// </summary>
    public async Task<RedeemOutcome> RedeemAsync(string? typed, string client, CancellationToken ct)
    {
        if (throttle.BlockedUntil(client) is { } until)
        {
            return new RedeemOutcome.Throttled(until);
        }

        var studentId = await UseAsync(typed, ct);
        if (studentId is not { } id)
        {
            throttle.RecordFailure(client);
            return new RedeemOutcome.NotValid();
        }

        return new RedeemOutcome.Shown(await SummaryAsync(id, ct));
    }

    /// <summary>Checks the code and marks it used in one statement; the student's id, or null.</summary>
    private async Task<int?> UseAsync(string? typed, CancellationToken ct)
    {
        if (ParentCodes.Normalize(typed) is not { } code)
        {
            return null;
        }

        var selector = ParentCodes.Selector(code);
        var row = await db.ParentCodes.AsNoTracking().Where(c => c.Selector == selector)
            .Select(c => new { c.Id, c.VerifierHash, c.StudentId }).SingleOrDefaultAsync(ct);
        var matches = ParentCodes.Matches(row?.VerifierHash ?? DummyHash, ParentCodes.Verifier(code));
        if (row is null || !matches)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        // Atomic: of two tries at once, only one sees a row change.
        var used = await db.ParentCodes
            .Where(c => c.Id == row.Id && c.UsedAt == null && c.RevokedAt == null && c.ExpiresAt > now && c.Student.IsActive)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.UsedAt, now), ct);
        return used == 1 ? row.StudentId : null;
    }

    private async Task<ParentSummary> SummaryAsync(int studentId, CancellationToken ct)
    {
        var today = CentreClock.Today(clock);
        var last = today.AddDays(UpcomingDays - 1);
        var student = await db.Students.AsNoTracking().Where(s => s.Id == studentId)
            .Select(s => new { s.Name, s.SchoolLevel }).SingleAsync(ct);

        var classes = await db.Enrolments.AsNoTracking()
            .Where(e => e.StudentId == studentId && e.Status == EnrolmentStatus.Enrolled && (e.Class.LastSession == null || e.Class.LastSession >= today))
            .Select(e => new
            {
                e.Class.Name,
                Subject = e.Class.Subject.Name,
                e.Class.Day,
                e.Class.StartTime,
                e.Class.EndTime,
                Room = e.Class.Room.Name,
                Teacher = e.Class.Teacher.Name,
                e.Class.FirstSession,
                e.Class.LastSession,
            })
            .ToListAsync(ct);
        classes = [.. classes.OrderBy(c => (((int)c.Day + 6) % 7)).ThenBy(c => c.StartTime).ThenBy(c => c.Name, StringComparer.Ordinal)];

        var credits = await db.MakeUpCredits.AsNoTracking()
            .Where(c => c.StudentId == studentId
                && ((c.Status == CreditStatus.Open && c.ExpiresOn >= today) || (c.Status == CreditStatus.Booked && c.BookedOn >= today)))
            .OrderBy(c => c.AbsentOn).ThenBy(c => c.Id)
            .Select(c => new
            {
                FromClass = c.FromClass.Name,
                c.AbsentOn,
                c.ExpiresOn,
                c.Status,
                BookedClass = c.BookedClass == null ? null : c.BookedClass.Name,
                BookedStart = c.BookedClass == null ? (TimeOnly?)null : c.BookedClass.StartTime,
                BookedEnd = c.BookedClass == null ? (TimeOnly?)null : c.BookedClass.EndTime,
                BookedRoom = c.BookedClass == null ? null : c.BookedClass.Room.Name,
                c.BookedOn,
            })
            .ToListAsync(ct);

        var upcoming = classes
            .SelectMany(c => MakeUp.SessionsBetween(c.Day, c.FirstSession, c.LastSession, today, last)
                .Select(d => new ParentSession(d, c.StartTime, c.EndTime, c.Name, c.Room, IsMakeUp: false)))
            .Concat(credits
                .Where(c => c is { Status: CreditStatus.Booked, BookedOn: { } on } && on <= last)
                .Select(c => new ParentSession(c.BookedOn!.Value, c.BookedStart!.Value, c.BookedEnd!.Value, c.BookedClass!, c.BookedRoom!, IsMakeUp: true)))
            .OrderBy(s => s.Date).ThenBy(s => s.Start).ThenBy(s => s.ClassName, StringComparer.Ordinal)
            .ToList();

        var marks = await db.Attendance.AsNoTracking().Where(a => a.StudentId == studentId)
            .OrderByDescending(a => a.SessionDate).ThenByDescending(a => a.Class.StartTime).ThenByDescending(a => a.Id)
            .Take(RecentMarks)
            .Select(a => new ParentMark(a.SessionDate, a.Class.Name, a.Mark, a.IsMakeUp))
            .ToListAsync(ct);

        return new ParentSummary(
            student.Name,
            student.SchoolLevel,
            today,
            [.. classes.Select(c => new ParentClass(c.Name, c.Subject, c.Day, c.StartTime, c.EndTime, c.Room, c.Teacher))],
            upcoming,
            marks,
            [.. credits.Select(c => new ParentCredit(
                c.FromClass, c.AbsentOn, c.ExpiresOn, c.Status == CreditStatus.Booked ? CreditState.Booked : CreditState.Open, c.BookedClass, c.BookedOn))]);
    }
}
