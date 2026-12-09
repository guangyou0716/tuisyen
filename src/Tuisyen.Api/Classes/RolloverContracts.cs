namespace Tuisyen.Api.Classes;

/// <summary>
/// Continue a class into the next term: same subject, teacher, room, weekday and time from <see cref="StartsOn"/>.
/// <see cref="Capacity"/> null keeps the old capacity. <see cref="Version"/> is the old class's version as loaded.
/// </summary>
public sealed record RolloverInput(DateOnly StartsOn, DateOnly? EndsOn, int? Capacity, bool CarryWaiting, uint? Version);

/// <summary>
/// What a roll-over would do (dry run) or the problems stopping it. <see cref="OldEndsOn"/> is the old class's end date
/// afterwards; <see cref="RolledInto"/> is set when the class was already continued (then <see cref="Ok"/> is false).
/// </summary>
public sealed record RolloverPreview(
    bool Ok,
    IDictionary<string, string[]> Problems,
    IReadOnlyList<ClashView> Clashes,
    DateOnly? OldEndsOn,
    int Enrolled,
    int Waiting,
    int Skipped,
    int? RolledInto);

/// <summary>The new class, the old one as it is now, and how many places came along.</summary>
public sealed record RolloverDone(ClassView Class, ClassView From, int Enrolled, int Waiting, int Skipped);

public abstract record RolloverOutcome
{
    public sealed record Done(RolloverDone Result) : RolloverOutcome;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : RolloverOutcome;
    public sealed record Clashes(IReadOnlyList<ClashView> With) : RolloverOutcome;
    public sealed record Already(int RolledInto) : RolloverOutcome;
    public sealed record NotFound : RolloverOutcome;
    public sealed record Stale : RolloverOutcome;
}
