using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Enrolments;

/// <summary>
/// The class facts the seat rules need, read while the class row is locked. <see cref="GuestSeats"/> is the
/// most make-up guests booked into one coming session; permanent places only get what is left of the capacity
/// on that session (<see cref="PermanentSeats"/>), so a new student never pushes a booked date over capacity.
/// </summary>
public sealed record ClassSeats(int Id, string Name, int Capacity, DateOnly? EndsOn, int GuestSeats)
{
    public int PermanentSeats => MakeUp.PermanentSeats(Capacity, GuestSeats);
}

/// <summary>
/// Enrolment, the waiting list and timed offers. Every change to the places in a class runs in a
/// transaction that first locks that class's row (<c>SELECT ... FOR UPDATE</c>), so two staff
/// enrolling into the last seat at the same moment take turns: one gets the seat, the other joins
/// the queue. The rules themselves are in <see cref="WaitingList"/>.
/// </summary>
public sealed class EnrolmentService(TuisyenDb db, TimeProvider clock, IOptions<OfferOptions> options, IStringLocalizer<Text> text)
{
    private TimeSpan OfferFor => TimeSpan.FromHours(options.Value.Hours);

    public int OfferHours => options.Value.Hours;

    public async Task<Roster?> RosterAsync(int classId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cls = await LockAndSettleAsync(classId, ct);
        if (cls is null)
        {
            return null;
        }

        var places = await LivePlaceViewsAsync(classId, ct);
        await tx.CommitAsync(ct);

        var enrolled = places.Where(p => p.Status == EnrolmentStatus.Enrolled).OrderBy(p => p.Student.Name).ThenBy(p => p.Id).ToList();
        var offered = places.Where(p => p.Status == EnrolmentStatus.Offered).OrderBy(p => p.OfferExpiresAt).ThenBy(p => p.Id).ToList();
        var waiting = places.Where(p => p.Status == EnrolmentStatus.Waiting).ToList();
        var held = enrolled.Count + offered.Count;
        return new Roster(cls.Id, cls.Name, cls.Capacity, held, Math.Max(0, cls.PermanentSeats - held), OfferHours, enrolled, offered, waiting, cls.GuestSeats);
    }

    public async Task<PlaceView?> GetAsync(int id, CancellationToken ct)
    {
        var classId = await db.Enrolments.Where(e => e.Id == id).Select(e => (int?)e.ClassId).SingleOrDefaultAsync(ct);
        return classId is null ? null : await PlaceAsync(classId.Value, id, ct);
    }

    public async Task<PlaceOutcome> EnrolAsync(int classId, EnrolInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await StudentAdmin.LockStudentAsync(db, input.StudentId, ct); // student first, then the class (see StudentAdmin)
        var cls = await LockAndSettleAsync(classId, ct);
        if (cls is null)
        {
            return new PlaceOutcome.NotFound();
        }

        var problems = new Dictionary<string, string[]>();
        var student = await db.Students.AsNoTracking().Where(s => s.Id == input.StudentId)
            .Select(s => new { s.Name, s.IsActive }).SingleOrDefaultAsync(ct);
        if (student is null || !student.IsActive)
        {
            problems["studentId"] = [text["Enrol.PickStudent"]];
        }

        var today = CentreClock.Today(clock);
        if (cls.EndsOn is { } ends && ends < today)
        {
            problems["class"] = [text["Enrol.ClassEnded", cls.Name, CentreFormat.Date(ends)]];
        }

        if (problems.Count > 0)
        {
            await tx.CommitAsync(ct); // keep what settling changed
            return new PlaceOutcome.Invalid(problems);
        }

        var live = await LivePlacesAsync(classId, ct);
        if (live.FirstOrDefault(e => e.StudentId == input.StudentId) is { } already)
        {
            await tx.CommitAsync(ct); // keep what settling changed
            return new PlaceOutcome.Conflict(
                "Already in this class",
                Already(already.Status, student!.Name, cls.Name),
                await PlaceAsync(classId, already.Id, ct));
        }

        var place = new Enrolment
        {
            ClassId = classId,
            StudentId = input.StudentId,
            Status = WaitingList.Join(cls.PermanentSeats, live.Select(ToPlace)),
            JoinedAt = clock.GetUtcNow(),
        };
        db.Enrolments.Add(place);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: TuisyenDb.OneLivePlaceIndex })
        {
            // Backstop for writers that skip the class lock (another tool, manual SQL).
            await tx.RollbackAsync(ct);
            return new PlaceOutcome.Conflict("Already in this class", text["Enrol.AddedMeanwhile", student!.Name, cls.Name], null);
        }

        await tx.CommitAsync(ct);
        return new PlaceOutcome.Done((await PlaceAsync(classId, place.Id, ct))!);
    }

    public Task<PlaceOutcome> AcceptAsync(int id, CancellationToken ct) => MoveAsync(id, EnrolmentStatus.Enrolled, ct);

    public Task<PlaceOutcome> DeclineAsync(int id, CancellationToken ct) => MoveAsync(id, EnrolmentStatus.Declined, ct);

    public Task<PlaceOutcome> WithdrawAsync(int id, CancellationToken ct) => MoveAsync(id, EnrolmentStatus.Withdrawn, ct);

    /// <summary>
    /// Brings every class that may need it up to date, class by class: classes with an offer that is due, and
    /// classes with a waiting list (a seat held by a make-up guest comes back once that session has passed).
    /// Returns how many classes had something change.
    /// </summary>
    public async Task<int> SettleDueOffersAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var classIds = await db.Enrolments.AsNoTracking()
            .Where(e => (e.Status == EnrolmentStatus.Offered && e.OfferExpiresAt <= now) || e.Status == EnrolmentStatus.Waiting)
            .Select(e => e.ClassId).Distinct().OrderBy(id => id).ToListAsync(ct);
        var changed = 0;
        foreach (var classId in classIds)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if ((await SettleLockedAsync(classId, ct)).Changes > 0)
            {
                changed++;
            }

            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }

        return changed;
    }

    /// <summary>The most make-up guests booked into any one coming session of the class (0 when none).</summary>
    public async Task<int> GuestSeatsAsync(int classId, CancellationToken ct)
    {
        var today = CentreClock.Today(clock);
        var dates = await db.MakeUpCredits.AsNoTracking()
            .Where(c => c.Status == CreditStatus.Booked && c.BookedClassId == classId && c.BookedOn >= today)
            .Select(c => c.BookedOn!.Value).ToListAsync(ct);
        return MakeUp.GuestSeats(dates, today);
    }

    /// <summary>
    /// Locks the class row for the rest of the open transaction and brings its places up to date:
    /// due offers expire and free seats are offered to the queue. Null when there is no such class.
    /// </summary>
    public async Task<ClassSeats?> LockAndSettleAsync(int classId, CancellationToken ct) =>
        (await SettleLockedAsync(classId, ct)).Class;

    private async Task<(ClassSeats? Class, int Changes)> SettleLockedAsync(int classId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Call inside a transaction: the class lock lasts until it ends.");
        }

        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM classes WHERE id = {classId} FOR UPDATE", ct);
        var found = await db.Classes.AsNoTracking().Where(c => c.Id == classId)
            .Select(c => new { c.Id, c.Name, c.Capacity, c.EndsOn }).SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return (null, 0);
        }

        // Make-up bookings into this class also lock this row first, so the guest count cannot change under us.
        var cls = new ClassSeats(found.Id, found.Name, found.Capacity, found.EndsOn, await GuestSeatsAsync(classId, ct));
        var live = await LivePlacesAsync(classId, ct);
        var now = clock.GetUtcNow();
        var changes = WaitingList.Settle(cls.PermanentSeats, live.Select(ToPlace), now, OfferFor);
        if (changes.Count > 0)
        {
            var byId = live.ToDictionary(e => e.Id);
            foreach (var change in changes)
            {
                var e = byId[change.Id];
                e.Status = change.To;
                e.OfferExpiresAt = change.OfferExpiresAt;
                e.EndedAt = WaitingList.IsLive(change.To) ? null : now;
            }

            await db.SaveChangesAsync(ct);
        }

        return (cls, changes.Count);
    }

    private async Task<PlaceOutcome> MoveAsync(int id, EnrolmentStatus to, CancellationToken ct)
    {
        var classId = await db.Enrolments.Where(e => e.Id == id).Select(e => (int?)e.ClassId).SingleOrDefaultAsync(ct);
        if (classId is null)
        {
            return new PlaceOutcome.NotFound();
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cls = (await LockAndSettleAsync(classId.Value, ct))!; // classes are never deleted while they have places (FK restrict)
        var place = await db.Enrolments.SingleAsync(e => e.Id == id, ct);
        if (!WaitingList.CanMove(place.Status, to))
        {
            await tx.CommitAsync(ct); // keep what settling changed (e.g. this offer just expired)
            return new PlaceOutcome.Conflict(CannotTitle(place.Status, to), CannotDetail(place.Status, to, cls.Name), await PlaceAsync(cls.Id, id, ct));
        }

        var now = clock.GetUtcNow();
        place.Status = to;
        place.OfferExpiresAt = null;
        place.EndedAt = WaitingList.IsLive(to) ? null : now;
        await db.SaveChangesAsync(ct);
        await LockAndSettleAsync(cls.Id, ct); // a freed seat goes to the next in the queue
        await tx.CommitAsync(ct);
        return new PlaceOutcome.Done((await PlaceAsync(cls.Id, id, ct))!);
    }

    private static string CannotTitle(EnrolmentStatus now, EnrolmentStatus wanted) => (now, wanted) switch
    {
        (EnrolmentStatus.Expired, EnrolmentStatus.Enrolled or EnrolmentStatus.Declined) => "Offer expired",
        (_, EnrolmentStatus.Enrolled or EnrolmentStatus.Declined) => "No open offer",
        _ => "Already ended",
    };

    private string CannotDetail(EnrolmentStatus now, EnrolmentStatus wanted, string className) => (now, wanted) switch
    {
        (EnrolmentStatus.Expired, _) => text["Enrol.OfferExpired", className],
        (EnrolmentStatus.Enrolled, EnrolmentStatus.Enrolled) => text["Enrol.AlreadyEnrolledIn", className],
        (EnrolmentStatus.Enrolled, _) => text["Enrol.EnrolledNoOffer", className],
        (EnrolmentStatus.Waiting, _) => text["Enrol.StillWaiting", className],
        (EnrolmentStatus.Withdrawn, _) => text["Enrol.EndedWithdrawn", className],
        (EnrolmentStatus.Declined, _) => text["Enrol.EndedDeclined", className],
        _ => text["Enrol.CannotChange", className],
    };

    /// <summary>"Aiman is already enrolled in Form 4 Add Maths." for a live place.</summary>
    private string Already(EnrolmentStatus status, string student, string className) => status switch
    {
        EnrolmentStatus.Waiting => text["Enrol.Already.Waiting", student, className],
        EnrolmentStatus.Offered => text["Enrol.Already.Offered", student, className],
        _ => text["Enrol.Already.Enrolled", student, className],
    };

    private Task<List<Enrolment>> LivePlacesAsync(int classId, CancellationToken ct) =>
        db.Enrolments
            .Where(e => e.ClassId == classId
                && (e.Status == EnrolmentStatus.Waiting || e.Status == EnrolmentStatus.Offered || e.Status == EnrolmentStatus.Enrolled))
            .ToListAsync(ct);

    private static Place ToPlace(Enrolment e) => new(e.Id, e.Status, e.JoinedAt, e.OfferExpiresAt);

    /// <summary>Places of one class with queue positions filled in for the waiting ones.</summary>
    private async Task<List<PlaceView>> LivePlaceViewsAsync(int classId, CancellationToken ct)
    {
        var q = db.Enrolments.Where(e => e.ClassId == classId
            && (e.Status == EnrolmentStatus.Waiting || e.Status == EnrolmentStatus.Offered || e.Status == EnrolmentStatus.Enrolled));
        var rows = await Views(q.OrderBy(e => e.JoinedAt).ThenBy(e => e.Id)).ToListAsync(ct);
        var position = 0;
        return rows.Select(p => p.Status == EnrolmentStatus.Waiting ? p with { Position = ++position } : p).ToList();
    }

    private async Task<PlaceView?> PlaceAsync(int classId, int id, CancellationToken ct)
    {
        var one = await Views(db.Enrolments.Where(e => e.Id == id)).SingleOrDefaultAsync(ct);
        if (one is not { Status: EnrolmentStatus.Waiting })
        {
            return one;
        }

        var ahead = await db.Enrolments.CountAsync(
            e => e.ClassId == classId && e.Status == EnrolmentStatus.Waiting
                && (e.JoinedAt < one.JoinedAt || (e.JoinedAt == one.JoinedAt && e.Id < one.Id)),
            ct);
        return one with { Position = ahead + 1 };
    }

    private static IQueryable<PlaceView> Views(IQueryable<Enrolment> q) =>
        q.AsNoTracking().Select(e => new PlaceView(
            e.Id,
            e.ClassId,
            e.Class.Name,
            new StudentView(e.Student.Id, e.Student.Name, e.Student.SchoolLevel, new NamedRef(e.Student.Guardian.Id, e.Student.Guardian.Name)),
            e.Status,
            e.JoinedAt,
            e.OfferExpiresAt,
            e.EndedAt,
            null));
}
