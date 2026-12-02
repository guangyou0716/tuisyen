using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;
using Tuisyen.Core;

namespace Tuisyen.Api.Staff;

/// <summary>What a sign-in attempt came to.</summary>
public abstract record SignInOutcome
{
    private SignInOutcome()
    {
    }

    public sealed record Ok(StaffUser User) : SignInOutcome;

    /// <summary>Wrong user name or password, a turned-off account, or an account waiting out its lock (one answer for all).</summary>
    public sealed record Failed : SignInOutcome;

    /// <summary>Too many wrong sign-ins from this client address.</summary>
    public sealed record Throttled(DateTimeOffset Until) : SignInOutcome;
}

/// <summary>The signed-in staff member as the API shows it.</summary>
public sealed record StaffProfile(int Id, string UserName, string DisplayName, StaffRole Role, int? TeacherId);

/// <summary>Staff accounts: sign-in with guessing limits, creating accounts, checking a session is still valid.</summary>
public sealed class StaffAccounts(TuisyenDb db, IPasswordHasher<StaffUser> hasher, SignInThrottle throttle, TimeProvider clock)
{
    // Verified against when the user name is unknown, so a wrong name takes as long as a wrong password.
    private static readonly StaffUser Placeholder = new() { UserName = "-", DisplayName = "-", PasswordHash = "-", SecurityStamp = "-" };
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<StaffUser>().HashPassword(Placeholder, Guid.NewGuid().ToString("N")));

    public async Task<SignInOutcome> SignInAsync(string? userName, string? password, string client, CancellationToken ct)
    {
        if (throttle.BlockedUntil(client) is { } until)
        {
            return new SignInOutcome.Throttled(until);
        }

        var name = SignInRules.NormalizeUserName(userName);
        password ??= "";
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Lock the account row so two wrong passwords at once both count.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM staff_users WHERE user_name = {name} FOR UPDATE", ct);
        var user = await db.StaffUsers.Include(u => u.Teacher).SingleOrDefaultAsync(u => u.UserName == name, ct);
        var now = clock.GetUtcNow();
        if (user is null || !CanUse(user))
        {
            hasher.VerifyHashedPassword(Placeholder, DummyHash.Value, password);
            throttle.RecordFailure(client);
            return new SignInOutcome.Failed();
        }

        var state = new SignInState(user.FailedSignIns, user.LockedUntil);
        if (SignInRules.IsLocked(state, now))
        {
            throttle.RecordFailure(client);
            return new SignInOutcome.Failed();
        }

        var check = password.Length > SignInRules.PasswordMax
            ? PasswordVerificationResult.Failed
            : hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (check == PasswordVerificationResult.Failed)
        {
            Save(user, SignInRules.AfterFailure(state, now));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            throttle.RecordFailure(client);
            return new SignInOutcome.Failed();
        }

        if (check == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
        }

        Save(user, SignInRules.AfterSuccess());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SignInOutcome.Ok(user);
    }

    /// <summary>Adds an account (seed / bootstrap). Throws when the input breaks the rules: callers pass checked values.</summary>
    public async Task<StaffUser> CreateAsync(string userName, string displayName, string password, StaffRole role, int? teacherId, CancellationToken ct)
    {
        var name = SignInRules.NormalizeUserName(userName);
        if (SignInRules.CheckPassword(password, name) is { Count: > 0 } problems)
        {
            throw new ArgumentException($"Password for {name}: {string.Join(" ", problems)}", nameof(password));
        }

        var user = new StaffUser
        {
            UserName = name,
            DisplayName = displayName.Trim(),
            PasswordHash = "",
            Role = role,
            TeacherId = role == StaffRole.Teacher ? teacherId ?? throw new ArgumentException("A teacher account needs a teacher.", nameof(teacherId)) : null,
            SecurityStamp = NewStamp(),
            CreatedAt = clock.GetUtcNow(),
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.StaffUsers.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>True while the account is active and its security stamp is still the one the session was issued with.</summary>
    /// <summary>A teacher account also needs its teacher to still be active.</summary>
    public Task<bool> IsCurrentAsync(int id, string? stamp, CancellationToken ct) =>
        db.StaffUsers.AsNoTracking().AnyAsync(
            u => u.Id == id && u.IsActive && u.SecurityStamp == stamp && (u.Role != StaffRole.Teacher || (u.Teacher != null && u.Teacher.IsActive)),
            ct);

    /// <summary>Account turned on, and for a teacher account, the teacher not retired.</summary>
    private static bool CanUse(StaffUser user) =>
        user.IsActive && (user.Role != StaffRole.Teacher || user.Teacher is { IsActive: true });

    public Task<StaffProfile?> MeAsync(int id, CancellationToken ct) =>
        db.StaffUsers.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new StaffProfile(u.Id, u.UserName, u.DisplayName, u.Role, u.TeacherId)).SingleOrDefaultAsync(ct);

    public static string NewStamp() => Guid.NewGuid().ToString("N");

    private static void Save(StaffUser user, SignInState state)
    {
        user.FailedSignIns = state.Failures;
        user.LockedUntil = state.LockedUntil;
    }
}
