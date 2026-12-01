namespace Tuisyen.Core;

/// <summary>
/// A class that meets every week on <see cref="Day"/> from <see cref="Start"/> (inclusive)
/// to <see cref="End"/> (exclusive). A 16:00-17:00 class and a 17:00-18:00 class do not overlap.
/// </summary>
public readonly record struct WeeklySlot(DayOfWeek Day, TimeOnly Start, TimeOnly End)
{
    public int Minutes => (int)(End - Start).TotalMinutes;

    public bool Overlaps(WeeklySlot other) =>
        Day == other.Day && Start < other.End && other.Start < End;
}
