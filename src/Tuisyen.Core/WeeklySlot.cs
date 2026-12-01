namespace Tuisyen.Core;

/// <summary>
/// A class that meets every week on <see cref="Day"/> from <see cref="Start"/> (inclusive)
/// to <see cref="End"/> (exclusive). A 16:00-17:00 class and a 17:00-18:00 class do not overlap.
/// </summary>
public readonly record struct WeeklySlot(DayOfWeek Day, TimeOnly Start, TimeOnly End)
{
    /// <summary>Length in minutes; negative when End is before Start (TimeOnly subtraction would wrap around midnight).</summary>
    public int Minutes => (int)(End.ToTimeSpan() - Start.ToTimeSpan()).TotalMinutes;

    public bool Overlaps(WeeklySlot other) =>
        Day == other.Day && Start < other.End && other.Start < End;
}
