using Tuisyen.Api.Sessions;
using Tuisyen.Core;

namespace Tuisyen.Api.Parents;

/// <summary>Issue a code valid for <see cref="Hours"/> (1 to 72; empty = 24).</summary>
public sealed record ParentCodeInput(int? Hours);

/// <summary>The new code, shown once (it is not stored and cannot be shown again).</summary>
public sealed record ParentCodeIssued(int Id, string Code, DateTimeOffset ExpiresAt);

public enum ParentCodeState
{
    Active,
    Used,
    Revoked,
    Expired,
}

/// <summary>A code as staff see it later: when and how it ended, never the code itself.</summary>
public sealed record ParentCodeView(int Id, ParentCodeState State, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt, DateTimeOffset? RevokedAt);

/// <summary>What a parent typed.</summary>
public sealed record ParentViewInput(string? Code);

/// <summary>One child's summary for a parent. No ids, no other students, no staff other than the teacher's display name.</summary>
public sealed record ParentSummary(
    string StudentName,
    string SchoolLevel,
    DateOnly Today,
    IReadOnlyList<ParentClass> Classes,
    IReadOnlyList<ParentSession> Upcoming,
    IReadOnlyList<ParentMark> RecentAttendance,
    IReadOnlyList<ParentCredit> Credits);

public sealed record ParentClass(string Name, string Subject, DayOfWeek Day, TimeOnly Start, TimeOnly End, string Room, string Teacher);

public sealed record ParentSession(DateOnly Date, TimeOnly Start, TimeOnly End, string ClassName, string Room, bool IsMakeUp);

public sealed record ParentMark(DateOnly Date, string ClassName, AttendanceMark Mark, bool IsMakeUp);

/// <summary>An open credit (<see cref="CreditState.Open"/>, book by <see cref="ExpiresOn"/>) or a coming booked one.</summary>
public sealed record ParentCredit(string FromClass, DateOnly AbsentOn, DateOnly ExpiresOn, CreditState State, string? BookedClass, DateOnly? BookedOn);

/// <summary>Settings under "ParentCodes": the limit on wrong codes per client address.</summary>
public sealed class ParentCodeOptions
{
    public int FailuresPerClient { get; set; } = 10;

    public int WindowMinutes { get; set; } = 15;
}

public abstract record RedeemOutcome
{
    public sealed record Shown(ParentSummary Summary) : RedeemOutcome;

    /// <summary>Malformed, unknown, wrong, used, revoked or expired: one answer for all, so nothing leaks.</summary>
    public sealed record NotValid : RedeemOutcome;

    public sealed record Throttled(DateTimeOffset Until) : RedeemOutcome;
}

public abstract record IssueOutcome
{
    public sealed record Issued(ParentCodeIssued Code) : IssueOutcome;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : IssueOutcome;
    public sealed record NotFound : IssueOutcome;
}
