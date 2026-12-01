namespace Tuisyen.Core;

/// <summary>The parts of a class that matter for clash checks.</summary>
public sealed record ScheduledClass(int Id, string Name, int TeacherId, int RoomId, WeeklySlot Slot, DateSpan Runs);

[Flags]
public enum ClashKind
{
    None = 0,
    Teacher = 1,
    Room = 2,
}

/// <summary><paramref name="Other"/> is already booked at an overlapping time with the same teacher and/or room.</summary>
public sealed record Clash(ScheduledClass Other, ClashKind Kind);
