using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Npgsql;
using Tuisyen.Api.Data;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Staff;

/// <summary>A staff account as the admin screen lists it. No password hash, no security stamp.</summary>
public sealed record StaffAccountView(
    int Id,
    string UserName,
    string DisplayName,
    StaffRole Role,
    int? TeacherId,
    string? TeacherName,
    bool IsActive,
    bool TeacherRetired,
    bool IsLocked);

/// <summary>A new sign-in for a teacher (admin accounts come from configuration, not from this screen).</summary>
public sealed record NewTeacherAccountInput(string? UserName, string? DisplayName, string? Password, int TeacherId);

public sealed record PasswordInput(string? Password);

public abstract record StaffOutcome
{
    private StaffOutcome()
    {
    }

    public sealed record Done(StaffAccountView Account) : StaffOutcome;

    public sealed record NotFound : StaffOutcome;

    public sealed record Invalid(IDictionary<string, string[]> Problems) : StaffOutcome;

    /// <summary>Refused by a rule (409): duplicate user name, teacher already has an account, self / last admin.</summary>
    public sealed record Refused(string Title, string Detail) : StaffOutcome;
}

/// <summary>
/// Admin work on staff accounts: list, add a teacher's sign-in, reset a password, turn an account off or on.
/// Every input is checked before anything is written. Turning off locks the admin rows first, so two admins
/// turning each other off at once cannot leave the centre with no admin. Messages are in the caller's language.
/// </summary>
public sealed class StaffAdmin(TuisyenDb db, IPasswordHasher<StaffUser> hasher, TimeProvider clock, IStringLocalizer<Text> text)
{
    private const string UserNameIndex = "ix_staff_users_user_name";
    private const string TeacherIndex = "ix_staff_users_teacher_id";

    public async Task<IReadOnlyList<StaffAccountView>> ListAsync(CancellationToken ct) =>
        await Views(db.StaffUsers.OrderBy(u => !u.IsActive).ThenBy(u => u.Role).ThenBy(u => u.UserName)).ToListAsync(ct);

    private IQueryable<StaffAccountView> Views(IQueryable<StaffUser> q)
    {
        var now = clock.GetUtcNow();
        return q.AsNoTracking()
            .Select(u => new StaffAccountView(
                u.Id,
                u.UserName,
                u.DisplayName,
                u.Role,
                u.TeacherId,
                u.Teacher == null ? null : u.Teacher.Name,
                u.IsActive,
                u.Teacher != null && !u.Teacher.IsActive,
                u.LockedUntil != null && u.LockedUntil > now));
    }

    public async Task<StaffOutcome> CreateTeacherAccountAsync(NewTeacherAccountInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new Dictionary<string, string[]>();
        var userName = SignInRules.NormalizeUserName(input.UserName);
        if (AdminRules.CheckUserName(input.UserName) is { Count: > 0 } nameProblems)
        {
            problems["userName"] = CoreText.Localize(text, nameProblems);
        }

        var displayName = input.DisplayName?.Trim() ?? "";
        if (displayName.Length is 0 or > AdminRules.DisplayNameMax)
        {
            problems["displayName"] = [text["StaffRule.DisplayName", AdminRules.DisplayNameMax]];
        }

        if (SignInRules.CheckPassword(input.Password, userName) is { Count: > 0 } passwordProblems)
        {
            problems["password"] = CoreText.Localize(text, passwordProblems);
        }

        var teacher = await db.Teachers.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.TeacherId, ct);
        if (teacher is null)
        {
            problems["teacherId"] = [text["StaffRule.PickTeacher"]];
        }
        else if (!teacher.IsActive)
        {
            problems["teacherId"] = [text["StaffRule.TeacherRetired", teacher.Name]];
        }

        if (problems.Count > 0)
        {
            return new StaffOutcome.Invalid(problems);
        }

        if (await db.StaffUsers.AsNoTracking().Where(u => u.TeacherId == input.TeacherId).Select(u => u.UserName).FirstOrDefaultAsync(ct) is { } existing)
        {
            return new StaffOutcome.Refused("Already has a sign-in", text["StaffRule.SignsInAs", teacher!.Name, existing]);
        }

        var user = new StaffUser
        {
            UserName = userName,
            DisplayName = displayName,
            PasswordHash = "",
            Role = StaffRole.Teacher,
            TeacherId = input.TeacherId,
            SecurityStamp = StaffAccounts.NewStamp(),
            CreatedAt = clock.GetUtcNow(),
        };
        user.PasswordHash = hasher.HashPassword(user, input.Password!);
        db.StaffUsers.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // The unique indexes decide, so two quick requests cannot both win.
            return pg.ConstraintName == TeacherIndex
                ? new StaffOutcome.Refused("Already has a sign-in", text["StaffRule.HasSignIn", teacher!.Name])
                : new StaffOutcome.Refused("Already exists", text["StaffRule.UserNameTaken", userName]);
        }

        return new StaffOutcome.Done(await ViewAsync(user.Id, ct));
    }

    /// <summary>Sets a new password, clears a lock, and ends the account's open sessions.</summary>
    public async Task<StaffOutcome> ResetPasswordAsync(int id, string? password, CancellationToken ct)
    {
        var user = await db.StaffUsers.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return new StaffOutcome.NotFound();
        }

        if (SignInRules.CheckPassword(password, user.UserName) is { Count: > 0 } problems)
        {
            return new StaffOutcome.Invalid(new Dictionary<string, string[]> { ["password"] = CoreText.Localize(text, problems) });
        }

        user.PasswordHash = hasher.HashPassword(user, password!);
        user.SecurityStamp = StaffAccounts.NewStamp();
        user.FailedSignIns = 0;
        user.LockedUntil = null;
        await db.SaveChangesAsync(ct);
        return new StaffOutcome.Done(await ViewAsync(id, ct));
    }

    /// <summary>Turns an account off (ending its sessions) or back on. <paramref name="actorId"/> is the signed-in admin.</summary>
    public async Task<StaffOutcome> SetActiveAsync(int actorId, int id, bool active, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Lock the target and every admin row, in id order (no deadlock between two of these), then count.
        await db.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM staff_users WHERE id = {id} OR role = {nameof(StaffRole.Admin)} ORDER BY id FOR UPDATE", ct);
        var user = await db.StaffUsers.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return new StaffOutcome.NotFound();
        }

        if (!active)
        {
            var activeAdmins = await db.StaffUsers.CountAsync(u => u.Role == StaffRole.Admin && u.IsActive, ct);
            switch (AdminRules.CanDisable(actorId, id, user.Role == StaffRole.Admin && user.IsActive, activeAdmins))
            {
                case DisableRefusal.Self:
                    return new StaffOutcome.Refused("Not your own account", text["StaffRule.NotSelf"]);
                case DisableRefusal.LastAdmin:
                    return new StaffOutcome.Refused("Last admin", text["StaffRule.LastAdmin", user.UserName]);
            }
        }

        if (user.IsActive != active)
        {
            user.IsActive = active;
            user.SecurityStamp = StaffAccounts.NewStamp(); // turning off ends sessions at once; turning on starts fresh
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new StaffOutcome.Done(await ViewAsync(id, ct));
    }

    private async Task<StaffAccountView> ViewAsync(int id, CancellationToken ct) =>
        await Views(db.StaffUsers.Where(u => u.Id == id)).SingleAsync(ct);
}
