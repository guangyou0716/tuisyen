namespace Tuisyen.Core;

/// <summary>
/// The dates a class runs: from <see cref="From"/> to <see cref="To"/>, both inclusive.
/// A null <see cref="To"/> means the class has no end date yet.
/// </summary>
public readonly record struct DateSpan(DateOnly From, DateOnly? To)
{
    public bool Contains(DateOnly date) => date >= From && (To is null || date <= To.Value);

    public bool Overlaps(DateSpan other) =>
        From <= (other.To ?? DateOnly.MaxValue) && other.From <= (To ?? DateOnly.MaxValue);

    /// <summary>
    /// The first and last date in this span that fall on <paramref name="day"/>, or null when
    /// the span has no such date (for example 23-28 Feb 2027 contains no Monday).
    /// Two classes on the same weekday share a real session exactly when these spans overlap.
    /// </summary>
    public DateSpan? SessionsOn(DayOfWeek day)
    {
        var first = From.AddDays(((int)day - (int)From.DayOfWeek + 7) % 7);
        if (To is not { } to)
        {
            return new DateSpan(first, null);
        }

        if (first > to)
        {
            return null;
        }

        var last = to.AddDays(-(((int)to.DayOfWeek - (int)day + 7) % 7));
        return new DateSpan(first, last);
    }
}
