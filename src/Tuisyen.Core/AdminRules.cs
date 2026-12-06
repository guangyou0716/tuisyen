namespace Tuisyen.Core;

/// <summary>Why an admin may not turn a staff account off.</summary>
public enum DisableRefusal
{
    /// <summary>Allowed.</summary>
    None,

    /// <summary>Admins cannot turn off their own account (they would lock themselves out mid-task).</summary>
    Self,

    /// <summary>The account is the last active admin: nobody could manage the centre any more.</summary>
    LastAdmin,
}

/// <summary>Rules for the admin management screens, with no database.</summary>
public static class AdminRules
{
    public const int UserNameMin = 3;
    public const int UserNameMax = 40;
    public const int DisplayNameMax = 80;

    /// <summary>
    /// True while a class still meets on <paramref name="today"/> or later (<paramref name="lastSession"/> null = no end
    /// date). Today's session counts even when it is already over, so retiring is refused rather than guessed.
    /// </summary>
    public static bool StillRuns(DateOnly? lastSession, DateOnly today) => lastSession is not { } last || last >= today;

    /// <summary>Problems with a new user name as typed (empty = fine). Compared after <see cref="SignInRules.NormalizeUserName"/>.</summary>
    public static IReadOnlyList<string> CheckUserName(string? userName)
    {
        var name = SignInRules.NormalizeUserName(userName);
        if (name.Length is < UserNameMin or > UserNameMax)
        {
            return [$"Use {UserNameMin} to {UserNameMax} characters."];
        }

        if (!name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-'))
        {
            return ["Use only letters, digits, dots, dashes and underscores (no spaces)."];
        }

        return char.IsAsciiLetterOrDigit(name[0]) ? [] : ["Start with a letter or a digit."];
    }

    /// <summary>
    /// May <paramref name="actorId"/> turn off <paramref name="targetId"/>? <paramref name="activeAdmins"/> is the
    /// number of active admin accounts right now, counted under a lock on those rows.
    /// </summary>
    public static DisableRefusal CanDisable(int actorId, int targetId, bool targetIsActiveAdmin, int activeAdmins)
    {
        if (actorId == targetId)
        {
            return DisableRefusal.Self;
        }

        return targetIsActiveAdmin && activeAdmins <= 1 ? DisableRefusal.LastAdmin : DisableRefusal.None;
    }
}
