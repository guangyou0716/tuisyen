using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Sessions;

/// <summary>
/// Attendance per session date and make-up class credits.
/// <para>
/// Locking: every write first locks the class row it changes seats or marks in (the same
/// <c>FOR UPDATE</c> lock enrolment uses, through <see cref="EnrolmentService.LockAndSettleAsync"/>), and only
/// then the credit row. Marking locks the class that was missed; booking and cancelling lock the class
/// of the make-up session. No path takes two class locks or locks a credit before a class, so there is
/// no lock cycle. Two bookings for the last seat take turns on the class lock; two bookings of the same
/// credit take turns on the credit lock, so a credit is spent at most once.
/// </para>
/// </summary>
public sealed class SessionService(TuisyenDb db, EnrolmentService places, TimeProvider clock, IOptions<MakeUpSettings> settings, IStringLocalizer<Text> text)
{
    private const int PastDates = 8;
    private const int ComingDates = 4;
    private const int MaxOptions = 20;

    private sealed record ClassFacts(int Id, string Name, int SubjectId, string Level, DayOfWeek Day, TimeOnly Start, TimeOnly End, int Capacity, DateOnly FirstSession, DateOnly? LastSession);

    private DateOnly Today => CentreClock.Today(clock);

    public async Task<SessionDates?> DatesAsync(int classId, CancellationToken ct)
    {
        var cls = await FactsAsync(classId, ct);
        if (cls is null)
        {
            return null;
        }

        var today = Today;
        var past = MakeUp.SessionsBetween(cls.Day, cls.FirstSession, cls.LastSession, today.AddDays(-7 * PastDates), today).ToList();
        var coming = MakeUp.SessionsBetween(cls.Day, cls.FirstSession, cls.LastSession, today.AddDays(1), today.AddDays(7 * ComingDates));
        DateOnly? latest = past.Count > 0 ? past[^1] : null;
        return new SessionDates(cls.Id, cls.Name, cls.Day, latest, [.. past, .. coming]);
    }

    public async Task<SessionOutcome<SessionSheet>> SheetAsync(int classId, DateOnly date, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await places.LockAndSettleAsync(classId, ct) is null)
        {
            return new SessionOutcome<SessionSheet>.NotFound();
        }

        var cls = (await FactsAsync(classId, ct))!;
        if (NotASession(cls, date) is { } problems)
        {
            await tx.CommitAsync(ct);
            return new SessionOutcome<SessionSheet>.Invalid(problems);
        }

        var sheet = await BuildSheetAsync(cls, date, ct);
        await tx.CommitAsync(ct);
        return new SessionOutcome<SessionSheet>.Done(sheet);
    }

    public async Task<SessionOutcome<SheetRow>> MarkAsync(int classId, DateOnly date, int studentId, MarkInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Mark is not { } mark || !Enum.IsDefined(mark))
        {
            return new SessionOutcome<SheetRow>.Invalid(new Dictionary<string, string[]>
            {
                ["mark"] = [text["Session.PickMark"]],
            });
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await places.LockAndSettleAsync(classId, ct) is null)
        {
            return new SessionOutcome<SheetRow>.NotFound();
        }

        var cls = (await FactsAsync(classId, ct))!;
        if (NotASession(cls, date) is { } problems)
        {
            await tx.CommitAsync(ct);
            return new SessionOutcome<SheetRow>.Invalid(problems);
        }

        var today = Today;
        if (date > today)
        {
            await tx.CommitAsync(ct);
            return new SessionOutcome<SheetRow>.Invalid(new Dictionary<string, string[]>
            {
                ["date"] = [text["Session.NotYet", CentreFormat.Date(date)]],
            });
        }

        var row = await db.Attendance.SingleOrDefaultAsync(a => a.ClassId == classId && a.SessionDate == date && a.StudentId == studentId, ct);
        if (row is null)
        {
            var enrolled = await db.Enrolments.AnyAsync(e => e.ClassId == classId && e.StudentId == studentId && e.Status == EnrolmentStatus.Enrolled, ct);
            var guest = !enrolled && await db.MakeUpCredits.AnyAsync(
                c => c.StudentId == studentId && c.Status == CreditStatus.Booked && c.BookedClassId == classId && c.BookedOn == date, ct);
            if (!enrolled && !guest)
            {
                await tx.CommitAsync(ct);
                return new SessionOutcome<SheetRow>.Invalid(new Dictionary<string, string[]>
                {
                    ["studentId"] = [text["Session.NotOnList", cls.Name, CentreFormat.Date(date)]],
                });
            }

            row = new Attendance { ClassId = classId, StudentId = studentId, SessionDate = date, IsMakeUp = guest };
            db.Attendance.Add(row);
        }

        MakeUpCredit? credit = null;
        if (row.Id != 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM makeup_credits WHERE attendance_id = {row.Id} FOR UPDATE", ct);
            credit = await db.MakeUpCredits.SingleOrDefaultAsync(c => c.AttendanceId == row.Id, ct);
        }

        switch (MakeUp.OnMark(mark, earnsCredits: !row.IsMakeUp, credit?.Status))
        {
            case CreditEffect.Refuse:
                await tx.RollbackAsync(ct);
                var booking = await BookingTextAsync(credit!, ct);
                return new SessionOutcome<SheetRow>.Conflict(
                    "Make-up already booked",
                    text["Session.CreditBookedFor", booking]);
            case CreditEffect.Earn when credit is null:
                db.MakeUpCredits.Add(new MakeUpCredit
                {
                    StudentId = studentId,
                    Attendance = row,
                    FromClassId = classId,
                    AbsentOn = date,
                    ExpiresOn = date.AddDays(settings.Value.CreditDays),
                    Status = CreditStatus.Open,
                });
                break;
            case CreditEffect.Earn:
                credit!.Status = CreditStatus.Open;
                credit.ExpiresOn = date.AddDays(settings.Value.CreditDays);
                break;
            case CreditEffect.Void:
                credit!.Status = CreditStatus.Void;
                break;
            default:
                break;
        }

        row.Mark = mark;
        row.MarkedAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Backstop for writers that skip the class lock (another tool, manual SQL).
            await tx.RollbackAsync(ct);
            return new SessionOutcome<SheetRow>.Conflict("Marked just now", text["Session.MarkedMeanwhile"]);
        }

        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var sheet = await BuildSheetAsync(cls, date, ct);
        return new SessionOutcome<SheetRow>.Done(sheet.Students.Single(s => s.Student.Id == studentId));
    }

    public async Task<IReadOnlyList<CreditView>?> CreditsAsync(int studentId, CancellationToken ct)
    {
        if (!await db.Students.AnyAsync(s => s.Id == studentId, ct))
        {
            return null;
        }

        return await CreditViewsAsync(db.MakeUpCredits.Where(c => c.StudentId == studentId), ct);
    }

    public async Task<MakeUpChoices?> ChoicesAsync(int creditId, CancellationToken ct)
    {
        var credit = (await CreditViewsAsync(db.MakeUpCredits.Where(c => c.Id == creditId), ct)).SingleOrDefault();
        if (credit is null)
        {
            return null;
        }

        if (credit.State != CreditState.Open)
        {
            return new MakeUpChoices(credit, []);
        }

        var today = Today;
        var from = today > credit.AbsentOn ? today : credit.AbsentOn;
        var studentId = credit.Student.Id;
        var subjectId = await db.Classes.Where(c => c.Id == credit.FromClass.Id).Select(c => c.SubjectId).SingleAsync(ct);
        var classes = await db.Classes.AsNoTracking()
            .Where(c => c.SubjectId == subjectId && c.FirstSession <= credit.ExpiresOn && (c.LastSession == null || c.LastSession >= from))
            .Where(c => !db.Enrolments.Any(e => e.ClassId == c.Id && e.StudentId == studentId
                && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered)))
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Level,
                c.Day,
                c.StartTime,
                c.EndTime,
                c.Capacity,
                c.FirstSession,
                c.LastSession,
                Teacher = c.Teacher.Name,
                Room = c.Room.Name,
                Held = db.Enrolments.Count(e => e.ClassId == c.Id && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered)),
            })
            .ToListAsync(ct);
        classes = [.. classes.Where(c => MakeUp.SameLevel(c.Level, credit.Level))];
        var ids = classes.Select(c => c.Id).ToList();
        var booked = await db.MakeUpCredits.AsNoTracking()
            .Where(m => m.Status == CreditStatus.Booked && ids.Contains(m.BookedClassId!.Value) && m.BookedOn >= from)
            .Select(m => new { ClassId = m.BookedClassId!.Value, Date = m.BookedOn!.Value, m.StudentId })
            .ToListAsync(ct);

        var options = classes
            .SelectMany(c => MakeUp.SessionsBetween(c.Day, c.FirstSession, c.LastSession, from, credit.ExpiresOn).Select(d => new MakeUpOption(
                c.Id, c.Name, c.Teacher, c.Room, c.Day, c.StartTime, c.EndTime, d,
                MakeUp.FreeSeats(c.Capacity, c.Held, booked.Count(b => b.ClassId == c.Id && b.Date == d)))))
            .Where(o => o.SeatsFree > 0 && !booked.Any(b => b.StudentId == studentId && b.ClassId == o.ClassId && b.Date == o.Date))
            .OrderBy(o => o.Date).ThenBy(o => o.Start).ThenBy(o => o.ClassId)
            .Take(MaxOptions)
            .ToList();
        return new MakeUpChoices(credit, options);
    }

    public async Task<SessionOutcome<CreditView>> BookAsync(int creditId, BookInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await db.MakeUpCredits.AnyAsync(c => c.Id == creditId, ct))
        {
            return new SessionOutcome<CreditView>.NotFound();
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await places.LockAndSettleAsync(input.ClassId, ct) is null)
        {
            return new SessionOutcome<CreditView>.Invalid(new Dictionary<string, string[]> { ["classId"] = [text["Session.PickClass"]] });
        }

        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM makeup_credits WHERE id = {creditId} FOR UPDATE", ct);
        var credit = await db.MakeUpCredits.Include(c => c.FromClass).Include(c => c.Student).SingleAsync(c => c.Id == creditId, ct);
        var target = (await FactsAsync(input.ClassId, ct))!;
        var today = Today;
        var held = await db.Enrolments.CountAsync(e => e.ClassId == target.Id && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered), ct);
        var makeUps = await db.MakeUpCredits.CountAsync(c => c.Status == CreditStatus.Booked && c.BookedClassId == target.Id && c.BookedOn == input.Date, ct);
        var request = new MakeUpRequest(
            credit.Status,
            credit.ExpiresOn,
            new Course(credit.FromClass.SubjectId, credit.FromClass.Level),
            new Course(target.SubjectId, target.Level),
            MakeUp.IsSession(target.Day, target.FirstSession, target.LastSession, input.Date),
            input.Date,
            today,
            HasPlaceInTarget: await db.Enrolments.AnyAsync(
                e => e.ClassId == target.Id && e.StudentId == credit.StudentId && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered), ct),
            AlreadyBookedThere: await db.MakeUpCredits.AnyAsync(
                c => c.StudentId == credit.StudentId && c.Status == CreditStatus.Booked && c.BookedClassId == target.Id && c.BookedOn == input.Date, ct),
            SeatsFree: MakeUp.FreeSeats(target.Capacity, held, makeUps));
        var refusal = credit.Student.IsActive ? MakeUp.Check(request) : MakeUpRefusal.CreditNotOpen;
        if (refusal != MakeUpRefusal.None)
        {
            await tx.CommitAsync(ct); // keep what settling changed
            return Refused(refusal, credit, target, input.Date);
        }

        credit.Status = CreditStatus.Booked;
        credit.BookedClassId = target.Id;
        credit.BookedOn = input.Date;
        credit.BookedAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: TuisyenDb.OneBookingPerSessionIndex })
        {
            await tx.RollbackAsync(ct);
            return new SessionOutcome<CreditView>.Conflict("Already booked", text["Session.BookedMeanwhile"]);
        }

        await tx.CommitAsync(ct);
        return new SessionOutcome<CreditView>.Done((await CreditViewsAsync(db.MakeUpCredits.Where(c => c.Id == creditId), ct)).Single());
    }

    public async Task<SessionOutcome<CreditView>> CancelAsync(int creditId, CancellationToken ct)
    {
        var before = await db.MakeUpCredits.AsNoTracking().Where(c => c.Id == creditId)
            .Select(c => new { c.Status, c.BookedClassId }).SingleOrDefaultAsync(ct);
        if (before is null)
        {
            return new SessionOutcome<CreditView>.NotFound();
        }

        if (before is not { Status: CreditStatus.Booked, BookedClassId: { } classId })
        {
            return new SessionOutcome<CreditView>.Conflict("Not booked", text["Session.NotBooked"]);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await places.LockAndSettleAsync(classId, ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM makeup_credits WHERE id = {creditId} FOR UPDATE", ct);
        var credit = await db.MakeUpCredits.SingleAsync(c => c.Id == creditId, ct);
        if (credit.Status != CreditStatus.Booked || credit.BookedClassId != classId)
        {
            await tx.RollbackAsync(ct);
            return new SessionOutcome<CreditView>.Conflict("Changed just now", text["Session.ChangedMeanwhile"]);
        }

        var date = credit.BookedOn!.Value;
        var marked = await db.Attendance.AnyAsync(a => a.ClassId == classId && a.SessionDate == date && a.StudentId == credit.StudentId, ct);
        if (date < Today || marked)
        {
            await tx.RollbackAsync(ct);
            return new SessionOutcome<CreditView>.Conflict("Make-up already happened", text["Session.MakeUpHappened", CentreFormat.Date(date)]);
        }

        credit.Status = CreditStatus.Open;
        credit.BookedClassId = null;
        credit.BookedOn = null;
        credit.BookedAt = null;
        await db.SaveChangesAsync(ct);
        await places.LockAndSettleAsync(classId, ct); // the guest's seat may let the next student in the queue in
        await tx.CommitAsync(ct);
        return new SessionOutcome<CreditView>.Done((await CreditViewsAsync(db.MakeUpCredits.Where(c => c.Id == creditId), ct)).Single());
    }

    private SessionOutcome<CreditView> Refused(MakeUpRefusal refusal, MakeUpCredit credit, ClassFacts target, DateOnly date)
    {
        var when = When(target.Name, date);
        static Dictionary<string, string[]> Field(string key, string message) => new() { [key] = [message] };
        return refusal switch
        {
            MakeUpRefusal.CreditNotOpen => new SessionOutcome<CreditView>.Conflict("Credit not available", credit.Status switch
            {
                CreditStatus.Booked => text["MakeUp.CreditBooked"],
                CreditStatus.Void => text["MakeUp.CreditVoid"],
                _ => text["MakeUp.StudentInactive"],
            }),
            MakeUpRefusal.CreditExpired => new SessionOutcome<CreditView>.Conflict("Credit expired", text["MakeUp.CreditExpired", CentreFormat.Date(credit.ExpiresOn)]),
            MakeUpRefusal.DifferentCourse => new SessionOutcome<CreditView>.Invalid(Field("classId", text["MakeUp.DifferentCourse", target.Name, credit.FromClass.Name])),
            MakeUpRefusal.NotASession => new SessionOutcome<CreditView>.Invalid(Field("date", text["MakeUp.NotASession", target.Name, WeekdayDate(date)])),
            MakeUpRefusal.InThePast => new SessionOutcome<CreditView>.Invalid(Field("date", text["MakeUp.InThePast", when])),
            MakeUpRefusal.AfterExpiry => new SessionOutcome<CreditView>.Invalid(Field("date", text["MakeUp.AfterExpiry", CentreFormat.Date(credit.ExpiresOn)])),
            MakeUpRefusal.AlreadyInClass => new SessionOutcome<CreditView>.Conflict("Already in this class", text["MakeUp.AlreadyInClass", credit.Student.Name, target.Name]),
            MakeUpRefusal.AlreadyBookedThere => new SessionOutcome<CreditView>.Conflict("Already booked", text["MakeUp.AlreadyBookedThere", credit.Student.Name, when]),
            _ => new SessionOutcome<CreditView>.Conflict("No free seat", text["MakeUp.Full", when]),
        };
    }

    private Dictionary<string, string[]>? NotASession(ClassFacts cls, DateOnly date) =>
        MakeUp.IsSession(cls.Day, cls.FirstSession, cls.LastSession, date)
            ? null
            : new Dictionary<string, string[]> { ["date"] = [text["Session.NotASession", cls.Name, WeekdayDate(date), CentreFormat.Weekday(cls.Day)]] };

    /// <summary>"Form 4 Add Maths on 13 Jan 2027" / "2027年1月13日的 Form 4 Add Maths".</summary>
    private string When(string className, DateOnly date) => text["Session.When", className, CentreFormat.Date(date)];

    /// <summary>"Tuesday 19 Jan 2027" / "Selasa 19 Jan 2027" / "2027年1月19日星期二".</summary>
    private string WeekdayDate(DateOnly date) => text["Format.DayDate", CentreFormat.Weekday(date.DayOfWeek), CentreFormat.Date(date)];

    private Task<ClassFacts?> FactsAsync(int classId, CancellationToken ct) =>
        db.Classes.AsNoTracking().Where(c => c.Id == classId)
            .Select(c => new ClassFacts(c.Id, c.Name, c.SubjectId, c.Level, c.Day, c.StartTime, c.EndTime, c.Capacity, c.FirstSession, c.LastSession))
            .SingleOrDefaultAsync(ct);

    private async Task<string> BookingTextAsync(MakeUpCredit credit, CancellationToken ct)
    {
        var name = await db.Classes.Where(c => c.Id == credit.BookedClassId).Select(c => c.Name).SingleAsync(ct);
        return When(name, credit.BookedOn!.Value);
    }

    private async Task<SessionSheet> BuildSheetAsync(ClassFacts cls, DateOnly date, CancellationToken ct)
    {
        var enrolled = await db.Enrolments.AsNoTracking()
            .Where(e => e.ClassId == cls.Id && e.Status == EnrolmentStatus.Enrolled).Select(e => e.StudentId).ToListAsync(ct);
        var guests = await db.MakeUpCredits.AsNoTracking()
            .Where(c => c.Status == CreditStatus.Booked && c.BookedClassId == cls.Id && c.BookedOn == date).Select(c => c.StudentId).ToListAsync(ct);
        var marks = await db.Attendance.AsNoTracking()
            .Where(a => a.ClassId == cls.Id && a.SessionDate == date)
            .Select(a => new { a.Id, a.StudentId, a.Mark, a.IsMakeUp, a.MarkedAt }).ToListAsync(ct);
        var ids = enrolled.Concat(guests).Concat(marks.Select(m => m.StudentId)).Distinct().ToList();
        var students = await db.Students.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new StudentView(s.Id, s.Name, s.SchoolLevel, new NamedRef(s.Guardian.Id, s.Guardian.Name)))
            .ToListAsync(ct);
        var attendanceIds = marks.Select(m => m.Id).ToList();
        var credits = (await CreditViewsAsync(db.MakeUpCredits.Where(c => attendanceIds.Contains(c.AttendanceId)), ct))
            .ToDictionary(c => (c.Student.Id, c.AbsentOn));

        var rows = students
            .Select(s =>
            {
                var m = marks.SingleOrDefault(x => x.StudentId == s.Id);
                var isMakeUp = m?.IsMakeUp ?? (!enrolled.Contains(s.Id) && guests.Contains(s.Id));
                return new SheetRow(s, isMakeUp, m?.Mark, m?.MarkedAt, m is null ? null : credits.GetValueOrDefault((s.Id, date)));
            })
            .OrderBy(r => r.IsMakeUp).ThenBy(r => r.Student.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Student.Id)
            .ToList();
        var held = await db.Enrolments.CountAsync(e => e.ClassId == cls.Id && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered), ct);
        DateOnly? previous = MakeUp.IsSession(cls.Day, cls.FirstSession, cls.LastSession, date.AddDays(-7)) ? date.AddDays(-7) : null;
        DateOnly? next = MakeUp.IsSession(cls.Day, cls.FirstSession, cls.LastSession, date.AddDays(7)) ? date.AddDays(7) : null;
        return new SessionSheet(
            cls.Id, cls.Name, cls.Level, cls.Day, cls.Start, cls.End, date, date <= Today, previous, next,
            cls.Capacity, held, guests.Count, MakeUp.FreeSeats(cls.Capacity, held, guests.Count), rows);
    }

    private async Task<List<CreditView>> CreditViewsAsync(IQueryable<MakeUpCredit> q, CancellationToken ct)
    {
        var today = Today;
        var rows = await q.AsNoTracking()
            .OrderBy(c => c.AbsentOn).ThenBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                Student = new NamedRef(c.Student.Id, c.Student.Name),
                FromClass = new NamedRef(c.FromClass.Id, c.FromClass.Name),
                c.FromClass.Level,
                c.AbsentOn,
                c.ExpiresOn,
                c.Status,
                c.BookedClassId,
                BookedName = c.BookedClass == null ? null : c.BookedClass.Name,
                c.BookedOn,
            })
            .ToListAsync(ct);
        return [.. rows.Select(c => new CreditView(
            c.Id,
            c.Student,
            c.FromClass,
            c.Level,
            c.AbsentOn,
            c.ExpiresOn,
            c.Status switch
            {
                CreditStatus.Booked => CreditState.Booked,
                CreditStatus.Void => CreditState.Void,
                _ => c.ExpiresOn < today ? CreditState.Expired : CreditState.Open,
            },
            c is { Status: CreditStatus.Booked, BookedClassId: { } bid, BookedOn: { } on } ? new BookingView(bid, c.BookedName ?? "", on) : null))];
    }
}
