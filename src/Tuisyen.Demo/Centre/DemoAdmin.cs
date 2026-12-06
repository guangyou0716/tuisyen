using Tuisyen.Core;

namespace Tuisyen.Demo.Centre;

/// <summary>A teacher as the demo's admin screen shows it (same fields as the server's TeacherAdminView).</summary>
public sealed record TeacherAdminRow(TeacherRow Teacher, int ComingClasses, string? AccountUserName);

/// <summary>A room as the demo's admin screen shows it; <see cref="LargestComingClass"/> is the fewest seats it may keep.</summary>
public sealed record RoomAdminRow(RoomRow Room, int ComingClasses, int LargestComingClass);

/// <summary>A staff account as the demo lists it (there is no password to show: every demo account uses the public one).</summary>
public sealed record AccountAdminRow(AccountRow Account, string? TeacherName, bool TeacherRetired);

/// <summary>
/// What an admin change came to. <see cref="Problems"/> are per-field input errors (nothing written);
/// <see cref="Refusal"/> is a rule that said no (nothing written), with the <see cref="Blocking"/> classes for a retire.
/// </summary>
public sealed record AdminOutcome(IReadOnlyDictionary<string, string[]> Problems, string? Refusal, IReadOnlyList<ClassRow> Blocking, int? Id)
{
    private static readonly IReadOnlyDictionary<string, string[]> None = System.Collections.ObjectModel.ReadOnlyDictionary<string, string[]>.Empty;

    public bool Ok => Problems.Count == 0 && Refusal is null;

    public static AdminOutcome Done(int id) => new(None, null, [], id);

    public static AdminOutcome Invalid(Dictionary<string, string[]> problems) => new(problems, null, [], null);

    public static AdminOutcome Invalid(string field, string message) => Invalid(new() { [field] = [message] });

    public static AdminOutcome Refused(string why, IReadOnlyList<ClassRow>? blocking = null) => new(None, why, blocking ?? [], null);
}

/// <summary>
/// The admin management rules of the server's CatalogAdmin and StaffAdmin, applied to the demo's saved state.
/// The rule decisions come from Tuisyen.Core (<see cref="AdminRules"/>, <see cref="SignInRules"/>); the messages are
/// the server's. Every input is checked before anything changes, and <c>today</c> is passed in so tests can move it.
/// Nothing here saves: <see cref="DemoCentre"/> checks the admin sign-in and saves after a change that worked.
/// </summary>
public static class DemoAdmin
{
    public const int TeacherNameMax = 80;
    public const int RoomNameMax = 40;
    public const int SeatsMax = 500;

    // ---------- lists ----------

    public static IReadOnlyList<TeacherAdminRow> Teachers(CentreState s, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        return [.. s.Teachers.OrderBy(t => !t.IsActive).ThenBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => new TeacherAdminRow(
                t,
                Coming(s, today, c => c.TeacherId == t.Id).Count,
                s.Accounts.FirstOrDefault(a => a.TeacherId == t.Id)?.UserName))];
    }

    public static IReadOnlyList<RoomAdminRow> Rooms(CentreState s, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        return [.. s.Rooms.OrderBy(r => !r.IsActive).ThenBy(r => r.Name, StringComparer.Ordinal)
            .Select(r =>
            {
                var coming = Coming(s, today, c => c.RoomId == r.Id);
                return new RoomAdminRow(r, coming.Count, coming.Count == 0 ? 0 : coming.Max(c => c.Capacity));
            })];
    }

    public static IReadOnlyList<AccountAdminRow> Accounts(CentreState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return [.. s.Accounts.OrderBy(a => !a.IsActive).ThenBy(a => a.Role).ThenBy(a => a.UserName, StringComparer.Ordinal)
            .Select(a =>
            {
                var teacher = s.Teachers.FirstOrDefault(t => t.Id == a.TeacherId);
                return new AccountAdminRow(a, teacher?.Name, teacher is { IsActive: false });
            })];
    }

    /// <summary>Classes still meeting (today or later, or no end date) that match, in timetable order.</summary>
    public static IReadOnlyList<ClassRow> Coming(CentreState s, DateOnly today, Func<ClassRow, bool> which)
    {
        ArgumentNullException.ThrowIfNull(s);
        return [.. s.Classes.Where(which).Where(c => AdminRules.StillRuns(c.LastSession, today))
            .OrderBy(c => c.Day).ThenBy(c => c.Start).ThenBy(c => c.Name, StringComparer.Ordinal)];
    }

    // ---------- teachers ----------

    public static AdminOutcome AddTeacher(CentreState s, string? rawName)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (Clean(rawName, TeacherNameMax) is not { } name)
        {
            return AdminOutcome.Invalid("name", $"Give a name of 1 to {TeacherNameMax} characters.");
        }

        if (s.Teachers.Any(t => t.Name == name))
        {
            return AdminOutcome.Refused($"There is already a teacher called {name}.");
        }

        var teacher = new TeacherRow { Id = s.NewId(), Name = name };
        s.Teachers.Add(teacher);
        return AdminOutcome.Done(teacher.Id);
    }

    public static AdminOutcome RenameTeacher(CentreState s, int id, string? rawName)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (Clean(rawName, TeacherNameMax) is not { } name)
        {
            return AdminOutcome.Invalid("name", $"Give a name of 1 to {TeacherNameMax} characters.");
        }

        if (s.Teachers.FirstOrDefault(t => t.Id == id) is not { } teacher)
        {
            return AdminOutcome.Refused(Gone);
        }

        if (s.Teachers.Any(t => t.Id != id && t.Name == name))
        {
            return AdminOutcome.Refused($"There is already a teacher called {name}.");
        }

        teacher.Name = name;
        return AdminOutcome.Done(id);
    }

    /// <summary>Retire (<paramref name="active"/> false) or bring back a teacher; retiring is refused while a class still meets with them.</summary>
    public static AdminOutcome SetTeacherActive(CentreState s, DateOnly today, int id, bool active)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Teachers.FirstOrDefault(t => t.Id == id) is not { } teacher)
        {
            return AdminOutcome.Refused(Gone);
        }

        if (!active && Coming(s, today, c => c.TeacherId == id) is { Count: > 0 } coming)
        {
            return AdminOutcome.Refused($"{teacher.Name} still teaches {Classes(coming.Count)}. Give them another teacher or end them first.", coming);
        }

        teacher.IsActive = active;
        return AdminOutcome.Done(id);
    }

    // ---------- rooms ----------

    public static AdminOutcome AddRoom(CentreState s, string? rawName, int seats)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (CheckRoom(rawName, seats, out var name) is { } invalid)
        {
            return invalid;
        }

        if (s.Rooms.Any(r => r.Name == name))
        {
            return AdminOutcome.Refused($"There is already a room called {name}.");
        }

        var room = new RoomRow { Id = s.NewId(), Name = name, Seats = seats };
        s.Rooms.Add(room);
        return AdminOutcome.Done(room.Id);
    }

    /// <summary>Rename a room or change its seats; seats cannot drop below a class that still meets there. All or nothing.</summary>
    public static AdminOutcome UpdateRoom(CentreState s, DateOnly today, int id, string? rawName, int seats)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (CheckRoom(rawName, seats, out var name) is { } invalid)
        {
            return invalid;
        }

        if (s.Rooms.FirstOrDefault(r => r.Id == id) is not { } room)
        {
            return AdminOutcome.Refused(Gone);
        }

        if (Coming(s, today, c => c.RoomId == id).OrderByDescending(c => c.Capacity).FirstOrDefault() is { } largest && largest.Capacity > seats)
        {
            return AdminOutcome.Invalid("seats", $"{largest.Name} still meets here with {largest.Capacity} seats; keep at least {largest.Capacity} or lower that class first.");
        }

        if (s.Rooms.Any(r => r.Id != id && r.Name == name))
        {
            return AdminOutcome.Refused($"There is already a room called {name}.");
        }

        room.Name = name;
        room.Seats = seats;
        return AdminOutcome.Done(id);
    }

    /// <summary>Retire (<paramref name="active"/> false) or bring back a room; retiring is refused while a class still meets there.</summary>
    public static AdminOutcome SetRoomActive(CentreState s, DateOnly today, int id, bool active)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Rooms.FirstOrDefault(r => r.Id == id) is not { } room)
        {
            return AdminOutcome.Refused(Gone);
        }

        if (!active && Coming(s, today, c => c.RoomId == id) is { Count: > 0 } coming)
        {
            return AdminOutcome.Refused(
                $"{Classes(coming.Count)} still meet{(coming.Count == 1 ? "s" : "")} in {room.Name}. Move them to another room or end them first.", coming);
        }

        room.IsActive = active;
        return AdminOutcome.Done(id);
    }

    // ---------- staff accounts ----------

    /// <summary>
    /// A new teacher sign-in, checked exactly as the server checks it (all fields at once). The demo does not keep
    /// the typed password: like every demo account, the new one signs in with the public demo password.
    /// </summary>
    public static AdminOutcome CreateTeacherAccount(CentreState s, string? rawUserName, string? rawDisplayName, string? password, int teacherId)
    {
        ArgumentNullException.ThrowIfNull(s);
        var problems = new Dictionary<string, string[]>();
        var userName = SignInRules.NormalizeUserName(rawUserName);
        if (AdminRules.CheckUserName(rawUserName) is { Count: > 0 } nameProblems)
        {
            problems["userName"] = [.. nameProblems];
        }

        var displayName = rawDisplayName?.Trim() ?? "";
        if (displayName.Length is 0 or > AdminRules.DisplayNameMax)
        {
            problems["displayName"] = [$"Give the name staff see, 1 to {AdminRules.DisplayNameMax} characters."];
        }

        if (SignInRules.CheckPassword(password, userName) is { Count: > 0 } passwordProblems)
        {
            problems["password"] = [.. passwordProblems];
        }

        var teacher = s.Teachers.FirstOrDefault(t => t.Id == teacherId);
        if (teacher is null)
        {
            problems["teacherId"] = ["Pick a teacher from the list."];
        }
        else if (!teacher.IsActive)
        {
            problems["teacherId"] = [$"{teacher.Name} is retired; bring them back first."];
        }

        if (problems.Count > 0)
        {
            return AdminOutcome.Invalid(problems);
        }

        if (s.Accounts.FirstOrDefault(a => a.TeacherId == teacherId) is { } existing)
        {
            return AdminOutcome.Refused($"{teacher!.Name} already signs in as {existing.UserName}; reset that password instead.");
        }

        if (s.Accounts.Any(a => a.UserName == userName))
        {
            return AdminOutcome.Refused($"The user name {userName} is taken.");
        }

        var account = new AccountRow { Id = s.NewId(), UserName = userName, DisplayName = displayName, Role = DemoRole.Teacher, TeacherId = teacherId };
        s.Accounts.Add(account);
        return AdminOutcome.Done(account.Id);
    }

    /// <summary>Checks a new password with the server's rules. The demo keeps no passwords, so nothing is stored.</summary>
    public static AdminOutcome ResetPassword(CentreState s, int id, string? password)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Accounts.FirstOrDefault(a => a.Id == id) is not { } account)
        {
            return AdminOutcome.Refused(Gone);
        }

        return SignInRules.CheckPassword(password, account.UserName) is { Count: > 0 } problems
            ? AdminOutcome.Invalid(new() { ["password"] = [.. problems] })
            : AdminOutcome.Done(id);
    }

    /// <summary>Turn an account off or back on; <paramref name="actorId"/> is the signed-in admin (self and last admin are refused).</summary>
    public static AdminOutcome SetAccountActive(CentreState s, int actorId, int id, bool active)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Accounts.FirstOrDefault(a => a.Id == id) is not { } account)
        {
            return AdminOutcome.Refused(Gone);
        }

        if (!active)
        {
            var activeAdmins = s.Accounts.Count(a => a.Role == DemoRole.Admin && a.IsActive);
            switch (AdminRules.CanDisable(actorId, id, account.Role == DemoRole.Admin && account.IsActive, activeAdmins))
            {
                case DisableRefusal.Self:
                    return AdminOutcome.Refused("You cannot turn off the account you are signed in with; ask another admin.");
                case DisableRefusal.LastAdmin:
                    return AdminOutcome.Refused($"{account.UserName} is the only active admin; turn on another admin first.");
            }
        }

        account.IsActive = active;
        return AdminOutcome.Done(id);
    }

    private const string Gone = "That was removed meanwhile; the list is reloaded.";

    private static AdminOutcome? CheckRoom(string? rawName, int seats, out string name)
    {
        var problems = new Dictionary<string, string[]>();
        name = Clean(rawName, RoomNameMax) ?? "";
        if (name.Length == 0)
        {
            problems["name"] = [$"Give the room a name of 1 to {RoomNameMax} characters."];
        }

        if (seats is < 1 or > SeatsMax)
        {
            problems["seats"] = [$"A room has 1 to {SeatsMax} seats."];
        }

        return problems.Count > 0 ? AdminOutcome.Invalid(problems) : null;
    }

    private static string Classes(int n) => n == 1 ? "1 class" : $"{n} classes";

    private static string? Clean(string? raw, int max)
    {
        var name = raw?.Trim() ?? "";
        return name.Length is > 0 and var n && n <= max ? name : null;
    }
}
