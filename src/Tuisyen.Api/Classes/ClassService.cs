using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Data;
using Tuisyen.Api.Enrolments;
using Tuisyen.Core;

namespace Tuisyen.Api.Classes;

public abstract record SaveOutcome
{
    public sealed record Saved(ClassView Class) : SaveOutcome;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : SaveOutcome;
    public sealed record Clashes(IReadOnlyList<ClashView> With) : SaveOutcome;
    public sealed record NotFound : SaveOutcome;
    public sealed record Stale : SaveOutcome;
}

public sealed class ClassService(TuisyenDb db, EnrolmentService enrolments)
{
    public const int NameMax = 120;

    /// <summary>First key of the PostgreSQL advisory lock taken per weekday while a class is written ("tuis").</summary>
    public const int WriteLockKey = 0x74756973;
    public const int LevelMax = 60;

    public async Task<ClassView?> GetAsync(int id, CancellationToken ct) =>
        await Views(db.Classes.Where(c => c.Id == id)).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ClassView>> ListAsync(DayOfWeek? day, int? teacherId, int? roomId, DateOnly? on, CancellationToken ct)
    {
        var q = db.Classes.AsQueryable();
        if (day is { } d)
        {
            q = q.Where(c => c.Day == d);
        }

        if (teacherId is { } t)
        {
            q = q.Where(c => c.TeacherId == t);
        }

        if (roomId is { } r)
        {
            q = q.Where(c => c.RoomId == r);
        }

        if (on is { } date)
        {
            q = q.Where(c => c.Day == date.DayOfWeek && c.StartsOn <= date && (c.EndsOn == null || c.EndsOn >= date));
        }

        return await Views(q.OrderBy(c => c.Day).ThenBy(c => c.StartTime).ThenBy(c => c.Room.Name)).ToListAsync(ct);
    }

    /// <summary>Monday to Sunday of the week containing <paramref name="anyDay"/>, with the classes that meet on each date.</summary>
    /// <remarks><paramref name="onlyTeacherId"/> keeps only that teacher's classes (a teacher's own view).</remarks>
    public async Task<Timetable> TimetableAsync(DateOnly anyDay, CancellationToken ct, int? onlyTeacherId = null)
    {
        var monday = anyDay.AddDays(-(((int)anyDay.DayOfWeek + 6) % 7));
        var sunday = monday.AddDays(6);

        var rooms = await db.Rooms.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name)
            .Select(r => new RoomRef(r.Id, r.Name, r.Seats)).ToListAsync(ct);
        var week = await Views(db.Classes.Where(c => c.StartsOn <= sunday && (c.EndsOn == null || c.EndsOn >= monday))
                .Where(c => onlyTeacherId == null || c.TeacherId == onlyTeacherId)
                .OrderBy(c => c.StartTime).ThenBy(c => c.Room.Name))
            .ToListAsync(ct);

        var days = Enumerable.Range(0, 7)
            .Select(i => monday.AddDays(i))
            .Select(date => new TimetableDay(
                date,
                date.DayOfWeek,
                week.Where(c => c.Day == date.DayOfWeek && c.StartsOn <= date && (c.EndsOn is null || c.EndsOn >= date)).ToList()))
            .ToList();
        return new Timetable(monday, rooms, days);
    }

    public async Task<CatalogLists> CatalogAsync(CancellationToken ct) =>
        new(
            await db.Subjects.AsNoTracking().OrderBy(s => s.Name).Select(s => new NamedRef(s.Id, s.Name)).ToListAsync(ct),
            await db.Teachers.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name).Select(t => new NamedRef(t.Id, t.Name)).ToListAsync(ct),
            await db.Rooms.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name).Select(r => new RoomRef(r.Id, r.Name, r.Seats)).ToListAsync(ct));

    /// <summary>Validates and finds clashes without saving anything.</summary>
    public async Task<CheckResult> CheckAsync(ClassInput input, int? editingId, CancellationToken ct)
    {
        var problems = await ValidateAsync(input, editingId ?? 0, ct);
        var clashes = problems.Count == 0 ? await FindClashesAsync(input, editingId ?? 0, ct) : [];
        return new CheckResult(problems.Count == 0 && clashes.Count == 0, problems, clashes);
    }

    public async Task<SaveOutcome> CreateAsync(ClassInput input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockDaysAsync([input.Day], ct);
        var outcome = await CreateLockedAsync(input, ct);
        await CommitIfOpenAsync(ct);
        return outcome;
    }

    public async Task<SaveOutcome> UpdateAsync(int id, ClassInput input, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var oldDay = await db.Classes.Where(c => c.Id == id).Select(c => (DayOfWeek?)c.Day).SingleOrDefaultAsync(ct);
        await LockDaysAsync(oldDay is { } d ? [d, input.Day] : [input.Day], ct);

        // Lock the class row too (after the weekday locks; enrolment only ever takes this one), so a
        // student cannot take a seat between the capacity check below and the save.
        await enrolments.LockAndSettleAsync(id, ct);
        var outcome = await UpdateLockedAsync(id, input, ct);
        if (outcome is SaveOutcome.Saved)
        {
            // More seats: offer them to the waiting list straight away.
            await enrolments.LockAndSettleAsync(id, ct);
        }

        await CommitIfOpenAsync(ct);
        return outcome;
    }

    /// <summary>The constraint backstop in <see cref="SaveAsync"/> rolls back early; otherwise commit.</summary>
    private async Task CommitIfOpenAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is { } open)
        {
            await open.CommitAsync(ct);
        }
    }

    /// <summary>
    /// Takes every weekday's class-write lock (in day order, like <see cref="LockDaysAsync"/>), for changes that
    /// class saves must not interleave with: retiring a teacher or room, or cutting a room's seats.
    /// Call inside a transaction.
    /// </summary>
    public Task LockAllDaysAsync(CancellationToken ct) => LockDaysAsync(Enum.GetValues<DayOfWeek>(), ct);

    /// <summary>
    /// Writers of classes on the same weekday take turns (transaction-scoped advisory lock), so the
    /// clash check and the save act as one step. Without this, two saves racing for the same slot could
    /// each pass the check and then deadlock inside PostgreSQL between the teacher and room constraints.
    /// Locks are taken in day order so a class moved from Monday to Tuesday cannot deadlock with one
    /// moved the other way. Tuition centres write timetables rarely, so serialising per weekday is cheap.
    /// </summary>
    private async Task LockDaysAsync(IEnumerable<DayOfWeek> days, CancellationToken ct)
    {
        foreach (var day in days.Where(Enum.IsDefined).Distinct().Order())
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({WriteLockKey}, {(int)day})", ct);
        }
    }

    private async Task<SaveOutcome> CreateLockedAsync(ClassInput input, CancellationToken ct)
    {
        var problems = await ValidateAsync(input, 0, ct);
        if (problems.Count > 0)
        {
            return new SaveOutcome.Invalid(problems);
        }

        var clashes = await FindClashesAsync(input, 0, ct);
        if (clashes.Count > 0)
        {
            return new SaveOutcome.Clashes(clashes);
        }

        var entity = new TuitionClass { Name = "", Level = "" };
        Apply(entity, input);
        db.Classes.Add(entity);
        return await SaveAsync(entity, input, ct);
    }

    private async Task<SaveOutcome> UpdateLockedAsync(int id, ClassInput input, CancellationToken ct)
    {
        var entity = await db.Classes.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (entity is null)
        {
            return new SaveOutcome.NotFound();
        }

        var problems = await ValidateAsync(input, id, ct);
        if (input.Version is null)
        {
            problems["version"] = ["Send the version you loaded, so edits by someone else are not overwritten."];
        }

        if (problems.Count > 0)
        {
            return new SaveOutcome.Invalid(problems);
        }

        if (input.Version != entity.Version)
        {
            return new SaveOutcome.Stale();
        }

        var clashes = await FindClashesAsync(input, id, ct);
        if (clashes.Count > 0)
        {
            return new SaveOutcome.Clashes(clashes);
        }

        // Compare against the version the caller loaded, not the one just read: closes the gap
        // between the check above and the UPDATE.
        db.Entry(entity).Property(c => c.Version).OriginalValue = input.Version.Value;
        Apply(entity, input);
        return await SaveAsync(entity, input, ct);
    }

    private async Task<SaveOutcome> SaveAsync(TuitionClass entity, ClassInput input, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new SaveOutcome.Stale();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
        {
            // Backstop: something that does not take the weekday lock (another tool, a manual SQL edit)
            // booked the same teacher or room. The database constraint refused it; report the clash.
            // EF Core has already rolled back to its savepoint; end the whole transaction anyway so
            // nothing else can be written in it, then ask (outside it) what we clash with.
            if (db.Database.CurrentTransaction is { } aborted)
            {
                await aborted.RollbackAsync(ct);
            }

            db.ChangeTracker.Clear();
            var clashes = await FindClashesAsync(input, entity.Id, ct);
            return new SaveOutcome.Clashes(clashes);
        }

        return new SaveOutcome.Saved((await GetAsync(entity.Id, ct))!);
    }

    private static void Apply(TuitionClass entity, ClassInput input)
    {
        var runs = new DateSpan(input.StartsOn, input.EndsOn);
        var sessions = runs.SessionsOn(input.Day)!.Value;
        entity.Name = input.Name!.Trim();
        entity.Level = input.Level!.Trim();
        entity.SubjectId = input.SubjectId;
        entity.TeacherId = input.TeacherId;
        entity.RoomId = input.RoomId;
        entity.Day = input.Day;
        entity.StartTime = input.Start;
        entity.EndTime = input.End;
        entity.Capacity = input.Capacity;
        entity.StartsOn = input.StartsOn;
        entity.EndsOn = input.EndsOn;
        entity.FirstSession = sessions.From;
        entity.LastSession = sessions.To;
    }

    private async Task<Dictionary<string, string[]>> ValidateAsync(ClassInput input, int editingId, CancellationToken ct)
    {
        var problems = new Dictionary<string, string[]>();
        void Add(string field, string message) =>
            problems[field] = problems.TryGetValue(field, out var existing) ? [.. existing, message] : [message];

        var name = input.Name?.Trim() ?? "";
        if (name.Length == 0 || name.Length > NameMax)
        {
            Add("name", $"Give the class a name of 1 to {NameMax} characters.");
        }

        var level = input.Level?.Trim() ?? "";
        if (level.Length == 0 || level.Length > LevelMax)
        {
            Add("level", $"Give the level (for example \"Form 4\") in 1 to {LevelMax} characters.");
        }

        if (!await db.Subjects.AnyAsync(s => s.Id == input.SubjectId, ct))
        {
            Add("subjectId", "Pick a subject from the list.");
        }

        var teacher = await db.Teachers.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.TeacherId, ct);
        if (teacher is null)
        {
            Add("teacherId", "Pick a teacher from the list.");
        }
        else if (!teacher.IsActive)
        {
            Add("teacherId", $"{teacher.Name} is no longer teaching here.");
        }

        var room = await db.Rooms.AsNoTracking().SingleOrDefaultAsync(r => r.Id == input.RoomId, ct);
        if (room is null)
        {
            Add("roomId", "Pick a room from the list.");
        }
        else if (!room.IsActive)
        {
            Add("roomId", $"{room.Name} is not in use any more.");
        }

        if (input.Capacity < 1)
        {
            Add("capacity", "A class needs at least 1 seat.");
        }
        else if (room is not null && input.Capacity > room.Seats)
        {
            Add("capacity", $"{room.Name} has only {room.Seats} seats.");
        }
        else if (editingId > 0)
        {
            var held = await db.Enrolments.CountAsync(
                e => e.ClassId == editingId && (e.Status == EnrolmentStatus.Enrolled || e.Status == EnrolmentStatus.Offered), ct);
            var guests = await enrolments.GuestSeatsAsync(editingId, ct);
            if (input.Capacity < held)
            {
                Add("capacity", $"{held} students hold seats (enrolled or offered); keep at least {held} seats or withdraw someone first.");
            }
            else if (input.Capacity < held + guests)
            {
                Add("capacity", $"{held} students hold seats and {guests} make-up guest{(guests == 1 ? " is" : "s are")} booked into one coming session; keep at least {held + guests} seats or cancel a make-up first.");
            }
        }

        foreach (var p in SlotRules.Check(new WeeklySlot(input.Day, input.Start, input.End)))
        {
            Add("time", p);
        }

        foreach (var p in SlotRules.Check(new DateSpan(input.StartsOn, input.EndsOn), input.Day))
        {
            Add("dates", p);
        }

        return problems;
    }

    private async Task<IReadOnlyList<ClashView>> FindClashesAsync(ClassInput input, int editingId, CancellationToken ct)
    {
        // Narrow in SQL (same weekday, same teacher or room), then apply the exact rule in memory.
        var nearby = await db.Classes.AsNoTracking()
            .Where(c => c.Day == input.Day && (c.TeacherId == input.TeacherId || c.RoomId == input.RoomId))
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.TeacherId,
                c.RoomId,
                c.Day,
                c.StartTime,
                c.EndTime,
                c.StartsOn,
                c.EndsOn,
                Teacher = c.Teacher.Name,
                Room = c.Room.Name,
            })
            .ToListAsync(ct);

        var candidate = new ScheduledClass(
            editingId,
            input.Name ?? "",
            input.TeacherId,
            input.RoomId,
            new WeeklySlot(input.Day, input.Start, input.End),
            new DateSpan(input.StartsOn, input.EndsOn));

        var byId = nearby.ToDictionary(c => c.Id);
        var existing = nearby.Select(c => new ScheduledClass(
            c.Id, c.Name, c.TeacherId, c.RoomId, new WeeklySlot(c.Day, c.StartTime, c.EndTime), new DateSpan(c.StartsOn, c.EndsOn)));

        return ClashChecker.Find(candidate, existing)
            .Select(clash =>
            {
                var c = byId[clash.Other.Id];
                return new ClashView(c.Id, c.Name, KindNames(clash.Kind), c.Teacher, c.Room, c.Day, c.StartTime, c.EndTime, c.StartsOn, c.EndsOn);
            })
            .ToList();
    }

    private static List<string> KindNames(ClashKind kind)
    {
        var names = new List<string>(2);
        if (kind.HasFlag(ClashKind.Teacher))
        {
            names.Add("teacher");
        }

        if (kind.HasFlag(ClashKind.Room))
        {
            names.Add("room");
        }

        return names;
    }

    internal static IQueryable<ClassView> Views(IQueryable<TuitionClass> q) =>
        q.AsNoTracking().Select(c => new ClassView(
            c.Id,
            c.Name,
            c.Level,
            new NamedRef(c.Subject.Id, c.Subject.Name),
            new NamedRef(c.Teacher.Id, c.Teacher.Name),
            new RoomRef(c.Room.Id, c.Room.Name, c.Room.Seats),
            c.Day,
            c.StartTime,
            c.EndTime,
            c.Capacity,
            c.StartsOn,
            c.EndsOn,
            c.Version));
}
