namespace Tuisyen.Core;

/// <summary>Where an account stands after a sign-in attempt, as stored.</summary>
public sealed record SignInState(int Failures, DateTimeOffset? LockedUntil);

/// <summary>
/// Guessing limits for staff sign-in, with no database: after <see cref="MaxFailures"/> wrong passwords in a row an
/// account waits <see cref="LockFor"/>; while it waits, attempts are refused without looking at the password (so
/// they neither count nor reveal whether the password was right). A right password resets the count.
/// </summary>
public static class SignInRules
{
    public const int MaxFailures = 5;
    public const int PasswordMin = 10;
    public const int PasswordMax = 128;
    public static readonly TimeSpan LockFor = TimeSpan.FromMinutes(15);

    public static bool IsLocked(SignInState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.LockedUntil is { } until && until > now;
    }

    /// <summary>The state after a wrong password at <paramref name="now"/> (call only when not locked).</summary>
    public static SignInState AfterFailure(SignInState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        var failures = state.LockedUntil is null ? state.Failures + 1 : 1; // an ended lock starts a fresh count
        return failures >= MaxFailures ? new SignInState(0, now + LockFor) : new SignInState(failures, null);
    }

    public static SignInState AfterSuccess() => new(0, null);

    /// <summary>Problems with a new password (empty = fine): long enough, not too long, not the user name.</summary>
    public static IReadOnlyList<string> CheckPassword(string? password, string userName)
    {
        var problems = new List<string>();
        if (string.IsNullOrEmpty(password) || password.Length < PasswordMin)
        {
            problems.Add($"Use at least {PasswordMin} characters.");
        }
        else if (password.Length > PasswordMax)
        {
            problems.Add($"Use at most {PasswordMax} characters.");
        }
        else if (string.Equals(password.Trim(), userName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            problems.Add("The password cannot be the user name.");
        }

        return problems;
    }

    /// <summary>User names are compared lower-case and trimmed ("Admin " = "admin").</summary>
    public static string NormalizeUserName(string? userName) => (userName ?? "").Trim().ToLowerInvariant();
}
