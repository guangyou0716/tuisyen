using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Enrolments;

/// <summary>What the front desk sends to correct a student's details.</summary>
public sealed record StudentEdit(string? Name, string? SchoolLevel, int GuardianId);

/// <summary>A place that ended because the student left: the class and what the place was.</summary>
public sealed record EndedPlace(int ClassId, string ClassName, EnrolmentStatus Was);

/// <summary>A make-up booking still to come; it stops a student from being marked as left until it is cancelled.</summary>
public sealed record ComingBooking(int CreditId, int ClassId, string ClassName, DateOnly Date);

/// <summary>The student as they are now, the places that ended and how many open parent codes were cancelled.</summary>
public sealed record LeftResult(StudentView Student, IReadOnlyList<EndedPlace> Ended, int CodesRevoked);

public abstract record StudentOutcome<T>
{
    public sealed record Done(T Value) : StudentOutcome<T>;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : StudentOutcome<T>;
    public sealed record NotFound : StudentOutcome<T>;
    public sealed record Duplicate(string Detail) : StudentOutcome<T>;

    /// <summary>The student still has coming make-up bookings (cancel them first; nothing was changed).</summary>
    public sealed record Blocked(string Detail, IReadOnlyList<ComingBooking> Bookings) : StudentOutcome<T>;
}

/// <summary>
/// Front-desk changes to a student: correct the details, mark as left (every waiting, offered or enrolled place ends
/// as withdrawn and its seat goes to the next in the queue; open parent codes are cancelled; history stays), and
/// bring back (places are not restored). Synthetic data only in this repo.
/// </summary>
/// <remarks>
/// Locks, always in this order: the student (transaction advisory lock <see cref="StudentLockKey"/>, also taken by
/// <see cref="EnrolmentService.EnrolAsync"/> before its class lock, so no new place can appear while a student is
/// being marked as left), then the class rows of the student's places in id order, then the student's credit rows
/// (a make-up booking locks its class, then the credit, and reads "still active" after that, so it either finishes
/// first and is found here, or waits and is refused).
/// </remarks>
public sealed class StudentAdmin(TuisyenDb db, EnrolmentService places, StudentService students, IStringLocalizer<Text> text, TimeProvider clock)
{
    /// <summary>First key of the per-student transaction advisory lock ("stud").</summary>
    public const int StudentLockKey = 0x73747564;

    public async Task<IReadOnlyList<StudentView>> LeftAsync(CancellationToken ct) =>
        await db.Students.AsNoTracking().Where(s => !s.IsActive).OrderBy(s => s.Name).ThenBy(s => s.Id)
            .Select(s => new StudentView(s.Id, s.Name, s.SchoolLevel, new NamedRef(s.Guardian.Id, s.Guardian.Name)))
            .ToListAsync(ct);

    public async Task<StudentOutcome<StudentView>> EditAsync(int id, StudentEdit input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var student = await db.Students.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (student is null)
        {
            return new StudentOutcome<StudentView>.NotFound();
        }

        var problems = students.CheckStudentFields(input.Name, input.SchoolLevel);
        var guardian = await db.Guardians.AsNoTracking().Where(g => g.Id == input.GuardianId)
            .Select(g => new NamedRef(g.Id, g.Name)).SingleOrDefaultAsync(ct);
        if (guardian is null)
        {
            problems["guardianId"] = [text["Student.PickGuardian"]];
        }

        if (problems.Count > 0)
        {
            return new StudentOutcome<StudentView>.Invalid(problems);
        }

        student.Name = StudentService.Clean(input.Name, StudentService.NameMax)!;
        student.SchoolLevel = StudentService.Clean(input.SchoolLevel, StudentService.SchoolLevelMax)!;
        student.GuardianId = guardian!.Id;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new StudentOutcome<StudentView>.Duplicate(text["Student.Duplicate", guardian.Name, student.Name]);
        }

        return new StudentOutcome<StudentView>.Done(new StudentView(student.Id, student.Name, student.SchoolLevel, guardian));
    }

    /// <summary>Marks the student as left. Already left: nothing to do (Done with no ended places).</summary>
    public async Task<StudentOutcome<LeftResult>> DeactivateAsync(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockStudentAsync(db, id, ct);
        var student = await db.Students.Include(s => s.Guardian).SingleOrDefaultAsync(s => s.Id == id, ct);
        if (student is null)
        {
            return new StudentOutcome<LeftResult>.NotFound();
        }

        if (!student.IsActive)
        {
            await tx.CommitAsync(ct);
            return new StudentOutcome<LeftResult>.Done(new LeftResult(View(student), [], 0));
        }

        // Lock every class the student has a live place in. New places cannot appear (enrolment waits for the student
        // lock), but a term roll-over that held one of these classes may just have carried the place into a new class:
        // look again until nothing new turns up.
        var locked = new HashSet<int>();
        for (var round = 0; ; round++)
        {
            var toLock = (await LivePlacesOf(id).Select(e => e.ClassId).Distinct().ToListAsync(ct)).Where(c => !locked.Contains(c)).Order().ToList();
            if (toLock.Count == 0)
            {
                break;
            }

            if (round == 5)
            {
                throw new InvalidOperationException($"Student {id}: places kept moving while marking as left.");
            }

            foreach (var classId in toLock)
            {
                await places.LockAndSettleAsync(classId, ct);
                locked.Add(classId);
            }
        }

        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM makeup_credits WHERE student_id = {id} ORDER BY id FOR UPDATE", ct);
        var today = CentreClock.Today(clock);
        var coming = await db.MakeUpCredits.AsNoTracking()
            .Where(c => c.StudentId == id && c.Status == CreditStatus.Booked && c.BookedOn >= today)
            .OrderBy(c => c.BookedOn).ThenBy(c => c.Id)
            .Select(c => new ComingBooking(c.Id, c.BookedClassId!.Value, c.BookedClass!.Name, c.BookedOn!.Value))
            .ToListAsync(ct);
        if (coming.Count > 0)
        {
            await tx.CommitAsync(ct); // only what settling the classes changed (e.g. an offer that ran out)
            var list = string.Join(", ", coming.Select(b => text["Student.BookingOn", b.ClassName, CentreFormat.Date(b.Date)].Value));
            return new StudentOutcome<LeftResult>.Blocked(text["Student.LeaveHasBookings", student.Name, list], coming);
        }

        var now = clock.GetUtcNow();
        student.IsActive = false;
        var live = await LivePlacesOf(id).Include(e => e.Class).OrderBy(e => e.ClassId).ToListAsync(ct);
        var ended = live.Select(e => new EndedPlace(e.ClassId, e.Class.Name, e.Status)).ToList();
        foreach (var place in live)
        {
            place.Status = EnrolmentStatus.Withdrawn;
            place.OfferExpiresAt = null;
            place.EndedAt = now;
        }

        var codes = await db.ParentCodes.Where(c => c.StudentId == id && c.UsedAt == null && c.RevokedAt == null && c.ExpiresAt > now).ToListAsync(ct);
        foreach (var code in codes)
        {
            code.RevokedAt = now;
        }

        await db.SaveChangesAsync(ct);
        foreach (var classId in locked.Order())
        {
            await places.LockAndSettleAsync(classId, ct); // each freed seat goes to the next in that class's queue
        }

        await tx.CommitAsync(ct);
        return new StudentOutcome<LeftResult>.Done(new LeftResult(View(student), ended, codes.Count));
    }

    /// <summary>Brings a student who left back into the lists (their old places stay ended). Already active: nothing to do.</summary>
    public async Task<StudentOutcome<StudentView>> ReactivateAsync(int id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockStudentAsync(db, id, ct);
        var student = await db.Students.Include(s => s.Guardian).SingleOrDefaultAsync(s => s.Id == id, ct);
        if (student is null)
        {
            return new StudentOutcome<StudentView>.NotFound();
        }

        student.IsActive = true;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new StudentOutcome<StudentView>.Done(View(student));
    }

    /// <summary>Takes the per-student lock until the open transaction ends.</summary>
    internal static Task LockStudentAsync(TuisyenDb db, int studentId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StudentLockKey}, {studentId})", ct);

    private IQueryable<Enrolment> LivePlacesOf(int studentId) =>
        db.Enrolments.Where(e => e.StudentId == studentId
            && (e.Status == EnrolmentStatus.Waiting || e.Status == EnrolmentStatus.Offered || e.Status == EnrolmentStatus.Enrolled));

    private static StudentView View(Student s) => new(s.Id, s.Name, s.SchoolLevel, new NamedRef(s.Guardian.Id, s.Guardian.Name));
}
