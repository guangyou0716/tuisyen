namespace Tuisyen.Core;

public static class ClashChecker
{
    /// <summary>
    /// Every existing class that would be double-booked with <paramref name="candidate"/>:
    /// same weekday, overlapping times, at least one real date on which both classes meet,
    /// and the same teacher or room.
    /// A class never clashes with itself (same id), so the check also works when editing.
    /// </summary>
    public static IReadOnlyList<Clash> Find(ScheduledClass candidate, IEnumerable<ScheduledClass> existing)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(existing);

        var clashes = new List<Clash>();
        foreach (var other in existing)
        {
            if (other.Id == candidate.Id && candidate.Id != 0)
            {
                continue;
            }

            if (!candidate.Slot.Overlaps(other.Slot) || !ShareASession(candidate, other))
            {
                continue;
            }

            var kind = ClashKind.None;
            if (other.TeacherId == candidate.TeacherId)
            {
                kind |= ClashKind.Teacher;
            }

            if (other.RoomId == candidate.RoomId)
            {
                kind |= ClashKind.Room;
            }

            if (kind != ClashKind.None)
            {
                clashes.Add(new Clash(other, kind));
            }
        }

        return clashes
            .OrderBy(c => c.Other.Slot.Start)
            .ThenBy(c => c.Other.Id)
            .ToList();
    }

    /// <summary>
    /// Overlapping run dates are not enough: 23-28 Feb never has a Monday, so a Monday class
    /// running only those days never meets. Compare the first-to-last session dates instead.
    /// </summary>
    private static bool ShareASession(ScheduledClass a, ScheduledClass b) =>
        a.Runs.SessionsOn(a.Slot.Day) is { } sa
        && b.Runs.SessionsOn(b.Slot.Day) is { } sb
        && sa.Overlaps(sb);
}
