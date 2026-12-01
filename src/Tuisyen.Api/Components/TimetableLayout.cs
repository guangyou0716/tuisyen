using Tuisyen.Core;

namespace Tuisyen.Api.Components;

/// <summary>
/// The visible hours of one day's grid, and where a class block sits in it: one column per room,
/// one grid row per <see cref="SlotRules.GridMinutes"/> minutes. Grid line 1 is above the room header,
/// line 2 is the top of <see cref="From"/>.
/// </summary>
public sealed record TimetableLayout(TimeOnly From, TimeOnly To)
{
    /// <summary>Shown when a day has no classes: a typical after-school window.</summary>
    public static readonly TimetableLayout Empty = new(new TimeOnly(14, 0), new TimeOnly(18, 0));

    /// <summary>
    /// Whole hours around the day's classes (earliest start rounded down, latest end rounded up),
    /// at least four hours tall and never outside opening hours, so a weekday that starts at 16:00
    /// is not mostly an empty morning.
    /// </summary>
    public static TimetableLayout For(IEnumerable<(TimeOnly Start, TimeOnly End)> classes)
    {
        ArgumentNullException.ThrowIfNull(classes);
        var list = classes.ToList();
        if (list.Count == 0)
        {
            return Empty;
        }

        var from = list.Min(c => c.Start.Hour);
        var to = list.Max(c => c.End.Minute == 0 ? c.End.Hour : c.End.Hour + 1);
        while (to - from < 4)
        {
            if (to < SlotRules.Closes.Hour)
            {
                to++;
            }
            else
            {
                from--;
            }
        }

        from = Math.Max(from, SlotRules.Opens.Hour);
        to = Math.Min(to, SlotRules.Closes.Hour);
        return new TimetableLayout(new TimeOnly(from, 0), new TimeOnly(to, 0));
    }

    private int Minutes => (int)(To - From).TotalMinutes;

    public int RowCount => Minutes / SlotRules.GridMinutes;

    /// <summary>CSS grid line at which <paramref name="time"/> falls (clamped to the window).</summary>
    public int Line(TimeOnly time)
    {
        // TimeOnly subtraction wraps around midnight (09:00 - 16:00 = 17 h), so subtract TimeSpans.
        var minutes = Math.Clamp((int)(time.ToTimeSpan() - From.ToTimeSpan()).TotalMinutes, 0, Minutes);
        return 2 + (minutes / SlotRules.GridMinutes);
    }

    public string GridRow(TimeOnly start, TimeOnly end) => $"{Line(start)} / {Line(end)}";

    /// <summary>Full hours shown down the left edge, e.g. 15:00 ... 19:00 for a 15:00-20:00 window.</summary>
    public IEnumerable<TimeOnly> HourMarks() =>
        Enumerable.Range(From.Hour, To.Hour - From.Hour).Select(h => new TimeOnly(h, 0));

    /// <summary>A stable colour (0-7) per subject so the same subject looks the same all week.</summary>
    public static int Hue(int subjectId) => ((subjectId % 8) + 8) % 8;
}
