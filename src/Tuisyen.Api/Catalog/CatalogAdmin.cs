using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Catalog;

/// <summary>A teacher as the admin screens show it: whether retired, how many classes still run, their sign-in.</summary>
public sealed record TeacherAdminView(int Id, string Name, bool IsActive, int ComingClasses, string? AccountUserName);

/// <summary>A room as the admin screens show it; <see cref="LargestComingClass"/> is the fewest seats it may keep.</summary>
public sealed record RoomAdminView(int Id, string Name, int Seats, bool IsActive, int ComingClasses, int LargestComingClass);

/// <summary>A class that still meets (today or later), named in a refusal so staff know what to move first.</summary>
public sealed record ComingClassRef(int Id, string Name, DayOfWeek Day, TimeOnly Start, TimeOnly End, int Capacity, DateOnly? LastSession);

public sealed record RoomEditInput(string? Name, int Seats);

public abstract record CatalogOutcome
{
    private CatalogOutcome()
    {
    }

    public sealed record Done(object Item) : CatalogOutcome;

    public sealed record NotFound : CatalogOutcome;

    public sealed record Invalid(IDictionary<string, string[]> Problems) : CatalogOutcome;

    public sealed record Duplicate(string Detail) : CatalogOutcome;

    /// <summary>Retiring refused: these classes still meet with this teacher / in this room.</summary>
    public sealed record StillScheduled(string Detail, IReadOnlyList<ComingClassRef> Classes) : CatalogOutcome;
}

/// <summary>
/// Editing and retiring teachers and rooms. Retiring is refused while classes still meet with that teacher or in that
/// room (a retired teacher cannot sign in to mark them, and a retired room drops out of the class form), so the
/// timetable never shows a class nobody can run. Retiring and seat cuts take every weekday's class-write lock, the
/// same lock class saves take, so a class cannot be booked onto the teacher or room between the check and the save.
/// Messages are in the caller's language (<see cref="CentreCultures"/>).
/// </summary>
public sealed class CatalogAdmin(TuisyenDb db, ClassService classes, TimeProvider clock, IStringLocalizer<Text> text)
{
    public const int TeacherNameMax = 80;
    public const int RoomNameMax = 40;
    public const int SeatsMax = 500;

    /// <summary>Same rule as <see cref="AdminRules.StillRuns"/>, as SQL.</summary>
    private static Expression<Func<TuitionClass, bool>> Runs(DateOnly today) => c => c.LastSession == null || c.LastSession >= today;

    public async Task<IReadOnlyList<TeacherAdminView>> TeachersAsync(CancellationToken ct)
    {
        var today = CentreClock.Today(clock);
        return await db.Teachers.AsNoTracking().OrderBy(t => !t.IsActive).ThenBy(t => t.Name)
            .Select(t => new TeacherAdminView(
                t.Id,
                t.Name,
                t.IsActive,
                db.Classes.Where(c => c.TeacherId == t.Id).Count(c => c.LastSession == null || c.LastSession >= today),
                db.StaffUsers.Where(u => u.TeacherId == t.Id).Select(u => u.UserName).FirstOrDefault()))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RoomAdminView>> RoomsAsync(CancellationToken ct)
    {
        var today = CentreClock.Today(clock);
        return await db.Rooms.AsNoTracking().OrderBy(r => !r.IsActive).ThenBy(r => r.Name)
            .Select(r => new RoomAdminView(
                r.Id,
                r.Name,
                r.Seats,
                r.IsActive,
                db.Classes.Where(c => c.RoomId == r.Id).Count(c => c.LastSession == null || c.LastSession >= today),
                db.Classes.Where(c => c.RoomId == r.Id && (c.LastSession == null || c.LastSession >= today)).Max(c => (int?)c.Capacity) ?? 0))
            .ToListAsync(ct);
    }

    public async Task<CatalogOutcome> AddTeacherAsync(string? rawName, CancellationToken ct)
    {
        if (Clean(rawName, TeacherNameMax) is not { } name)
        {
            return Problem("name", text["Catalog.TeacherName", TeacherNameMax]);
        }

        var teacher = new Teacher { Name = name };
        db.Teachers.Add(teacher);
        return await SaveUniqueAsync(text["Catalog.TeacherTaken", name], ct)
            ?? new CatalogOutcome.Done(new NamedRef(teacher.Id, teacher.Name));
    }

    public async Task<CatalogOutcome> AddRoomAsync(RoomEditInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (CheckRoom(input, out var name) is { } invalid)
        {
            return invalid;
        }

        var room = new Room { Name = name, Seats = input.Seats };
        db.Rooms.Add(room);
        return await SaveUniqueAsync(text["Catalog.RoomTaken", name], ct)
            ?? new CatalogOutcome.Done(new RoomRef(room.Id, room.Name, room.Seats));
    }

    public async Task<CatalogOutcome> RenameTeacherAsync(int id, string? rawName, CancellationToken ct)
    {
        if (Clean(rawName, TeacherNameMax) is not { } name)
        {
            return Problem("name", text["Catalog.TeacherName", TeacherNameMax]);
        }

        var teacher = await db.Teachers.SingleOrDefaultAsync(t => t.Id == id, ct);
        if (teacher is null)
        {
            return new CatalogOutcome.NotFound();
        }

        teacher.Name = name;
        return await SaveUniqueAsync(text["Catalog.TeacherTaken", name], ct)
            ?? new CatalogOutcome.Done(new NamedRef(teacher.Id, teacher.Name));
    }

    /// <summary>Retire (<paramref name="active"/> false) or bring back a teacher. Retiring twice is fine.</summary>
    public async Task<CatalogOutcome> SetTeacherActiveAsync(int id, bool active, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await classes.LockAllDaysAsync(ct);
        var teacher = await db.Teachers.SingleOrDefaultAsync(t => t.Id == id, ct);
        if (teacher is null)
        {
            return new CatalogOutcome.NotFound();
        }

        if (!active && await ComingAsync(db.Classes.Where(c => c.TeacherId == id), ct) is { Count: > 0 } coming)
        {
            return new CatalogOutcome.StillScheduled(
                text["Catalog.StillTeaches", teacher.Name, Classes(coming.Count)], coming);
        }

        teacher.IsActive = active;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new CatalogOutcome.Done(new NamedRef(teacher.Id, teacher.Name));
    }

    /// <summary>Rename a room or change its seats; seats cannot drop below a class that still meets there.</summary>
    public async Task<CatalogOutcome> UpdateRoomAsync(int id, RoomEditInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (CheckRoom(input, out var name) is { } invalid)
        {
            return invalid;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await classes.LockAllDaysAsync(ct); // a class save checks capacity against the seats under this lock
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (room is null)
        {
            return new CatalogOutcome.NotFound();
        }

        var coming = await ComingAsync(db.Classes.Where(c => c.RoomId == id), ct);
        if (coming.OrderByDescending(c => c.Capacity).FirstOrDefault() is { } largest && largest.Capacity > input.Seats)
        {
            return Problem("seats", text["Catalog.SeatFloor", largest.Name, largest.Capacity]);
        }

        room.Name = name;
        room.Seats = input.Seats;
        if (await SaveUniqueAsync(text["Catalog.RoomTaken", name], ct) is { } duplicate)
        {
            return duplicate;
        }

        await tx.CommitAsync(ct);
        return new CatalogOutcome.Done(new RoomRef(room.Id, room.Name, room.Seats));
    }

    /// <summary>Retire (<paramref name="active"/> false) or bring back a room. Retiring twice is fine.</summary>
    public async Task<CatalogOutcome> SetRoomActiveAsync(int id, bool active, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await classes.LockAllDaysAsync(ct);
        var room = await db.Rooms.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (room is null)
        {
            return new CatalogOutcome.NotFound();
        }

        if (!active && await ComingAsync(db.Classes.Where(c => c.RoomId == id), ct) is { Count: > 0 } coming)
        {
            return new CatalogOutcome.StillScheduled(
                text[coming.Count == 1 ? "Catalog.StillMeetsIn.One" : "Catalog.StillMeetsIn.Many", room.Name, coming.Count], coming);
        }

        room.IsActive = active;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new CatalogOutcome.Done(new RoomRef(room.Id, room.Name, room.Seats));
    }

    private async Task<List<ComingClassRef>> ComingAsync(IQueryable<TuitionClass> q, CancellationToken ct) =>
        await q.Where(Runs(CentreClock.Today(clock))).OrderBy(c => c.Day).ThenBy(c => c.StartTime)
            .Select(c => new ComingClassRef(c.Id, c.Name, c.Day, c.StartTime, c.EndTime, c.Capacity, c.LastSession))
            .ToListAsync(ct);

    /// <summary>Name and seats problems together, or null (then <paramref name="name"/> is the trimmed name).</summary>
    private CatalogOutcome.Invalid? CheckRoom(RoomEditInput input, out string name)
    {
        var problems = new Dictionary<string, string[]>();
        name = Clean(input.Name, RoomNameMax) ?? "";
        if (name.Length == 0)
        {
            problems["name"] = [text["Catalog.RoomName", RoomNameMax]];
        }

        if (input.Seats is < 1 or > SeatsMax)
        {
            problems["seats"] = [text["Catalog.RoomSeats", SeatsMax]];
        }

        return problems.Count > 0 ? new CatalogOutcome.Invalid(problems) : null;
    }

    private string Classes(int n) => n == 1 ? text["Count.Class.One"] : text["Count.Class.Many", n];

    private static string? Clean(string? raw, int max)
    {
        var name = raw?.Trim() ?? "";
        return name.Length is > 0 and var n && n <= max ? name : null;
    }

    private static CatalogOutcome.Invalid Problem(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });

    private async Task<CatalogOutcome?> SaveUniqueAsync(string duplicateMessage, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new CatalogOutcome.Duplicate(duplicateMessage);
        }
    }
}
