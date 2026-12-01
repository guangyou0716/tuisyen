namespace Tuisyen.Core;

/// <summary>House rules for when a class may be scheduled.</summary>
public static class SlotRules
{
    public static readonly TimeOnly Opens = new(8, 0);
    public static readonly TimeOnly Closes = new(22, 0);
    public const int MinMinutes = 30;
    public const int MaxMinutes = 240;
    public const int GridMinutes = 5;

    /// <summary>Plain-language problems with <paramref name="slot"/>; empty when it is fine.</summary>
    public static IReadOnlyList<string> Check(WeeklySlot slot)
    {
        var problems = new List<string>();
        if (!Enum.IsDefined(slot.Day))
        {
            problems.Add("Day must be Monday to Sunday.");
        }

        if (!OnGrid(slot.Start) || !OnGrid(slot.End))
        {
            problems.Add($"Times must be on a {GridMinutes}-minute mark (for example 16:00 or 16:05).");
        }

        if (slot.End <= slot.Start)
        {
            problems.Add("The class must end after it starts.");
            return problems;
        }

        if (slot.Start < Opens || slot.End > Closes)
        {
            problems.Add($"Classes must be between {Opens:HH\\:mm} and {Closes:HH\\:mm}.");
        }

        if (slot.Minutes < MinMinutes || slot.Minutes > MaxMinutes)
        {
            problems.Add($"A class must be {MinMinutes} to {MaxMinutes} minutes long.");
        }

        return problems;
    }

    /// <summary>Problems with the run dates of a class held on <paramref name="day"/>; empty when they are fine.</summary>
    public static IReadOnlyList<string> Check(DateSpan runs, DayOfWeek day)
    {
        if (runs.To is { } to && to < runs.From)
        {
            return ["The end date cannot be before the start date."];
        }

        return Enum.IsDefined(day) && runs.SessionsOn(day) is null
            ? [$"The class would never meet: there is no {day} between {runs.From:yyyy-MM-dd} and {runs.To:yyyy-MM-dd}."]
            : [];
    }

    private static bool OnGrid(TimeOnly t) => t.Second == 0 && t.Millisecond == 0 && t.Microsecond == 0 && t.Minute % GridMinutes == 0;
}
