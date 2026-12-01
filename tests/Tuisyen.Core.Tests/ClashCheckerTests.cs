using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public class ClashCheckerTests
{
    private static readonly DateSpan Term = new(new DateOnly(2027, 1, 4), new DateOnly(2027, 3, 26));

    private static ScheduledClass Class(int id, int teacher, int room, DayOfWeek day, string start, string end, DateSpan? runs = null) =>
        new(id, $"Class {id}", teacher, room, new WeeklySlot(day, TimeOnly.Parse(start, null), TimeOnly.Parse(end, null)), runs ?? Term);

    [Fact]
    public void Same_teacher_overlapping_time_is_a_teacher_clash()
    {
        var existing = Class(1, teacher: 7, room: 1, DayOfWeek.Monday, "16:00", "17:30");
        var candidate = Class(0, teacher: 7, room: 2, DayOfWeek.Monday, "17:00", "18:00");

        var clash = Assert.Single(ClashChecker.Find(candidate, [existing]));

        Assert.Equal(1, clash.Other.Id);
        Assert.Equal(ClashKind.Teacher, clash.Kind);
    }

    [Fact]
    public void Same_room_overlapping_time_is_a_room_clash()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:30");
        var candidate = Class(0, teacher: 8, room: 3, DayOfWeek.Monday, "15:00", "16:30");

        Assert.Equal(ClashKind.Room, Assert.Single(ClashChecker.Find(candidate, [existing])).Kind);
    }

    [Fact]
    public void Same_teacher_and_room_reports_both_in_one_clash()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:30");
        var candidate = Class(0, teacher: 7, room: 3, DayOfWeek.Monday, "16:30", "17:00");

        Assert.Equal(ClashKind.Teacher | ClashKind.Room, Assert.Single(ClashChecker.Find(candidate, [existing])).Kind);
    }

    [Fact]
    public void Back_to_back_classes_do_not_clash()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:00");

        Assert.Empty(ClashChecker.Find(Class(0, 7, 3, DayOfWeek.Monday, "17:00", "18:00"), [existing]));
        Assert.Empty(ClashChecker.Find(Class(0, 7, 3, DayOfWeek.Monday, "15:00", "16:00"), [existing]));
    }

    [Fact]
    public void Different_day_does_not_clash()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:00");

        Assert.Empty(ClashChecker.Find(Class(0, 7, 3, DayOfWeek.Tuesday, "16:00", "17:00"), [existing]));
    }

    [Fact]
    public void Different_teacher_and_room_does_not_clash()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:00");

        Assert.Empty(ClashChecker.Find(Class(0, 8, 4, DayOfWeek.Monday, "16:00", "17:00"), [existing]));
    }

    [Fact]
    public void Class_inside_another_class_clashes()
    {
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Saturday, "09:00", "12:00");

        Assert.Single(ClashChecker.Find(Class(0, 7, 9, DayOfWeek.Saturday, "10:00", "10:30"), [existing]));
    }

    [Fact]
    public void Classes_in_terms_that_do_not_overlap_do_not_clash()
    {
        var term1 = new DateSpan(new DateOnly(2027, 1, 4), new DateOnly(2027, 3, 26));
        var term2 = new DateSpan(new DateOnly(2027, 3, 27), new DateOnly(2027, 6, 30));
        var existing = Class(1, teacher: 7, room: 3, DayOfWeek.Monday, "16:00", "17:00", term1);

        Assert.Empty(ClashChecker.Find(Class(0, 7, 3, DayOfWeek.Monday, "16:00", "17:00", term2), [existing]));
    }

    [Fact]
    public void Runs_sharing_one_monday_clash()
    {
        // 29 Mar 2027 is a Monday: the last session of one class and the first of the other.
        var existing = Class(1, 7, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2027, 1, 4), new DateOnly(2027, 3, 29)));
        var candidate = Class(0, 7, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2027, 3, 29), null));

        Assert.Single(ClashChecker.Find(candidate, [existing]));
    }

    [Fact]
    public void Open_ended_class_clashes_with_any_later_class()
    {
        var existing = Class(1, 7, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2027, 1, 4), null));
        var candidate = Class(0, 7, 5, DayOfWeek.Monday, "16:30", "17:30", new DateSpan(new DateOnly(2030, 1, 1), new DateOnly(2030, 2, 1)));

        Assert.Single(ClashChecker.Find(candidate, [existing]));
    }

    [Fact]
    public void Class_that_ended_before_the_new_one_starts_does_not_clash()
    {
        var existing = Class(1, 7, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2026, 1, 5), new DateOnly(2026, 11, 30)));
        var candidate = Class(0, 7, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2026, 12, 1), null));

        Assert.Empty(ClashChecker.Find(candidate, [existing]));
    }

    [Fact]
    public void Editing_a_class_does_not_clash_with_itself()
    {
        var existing = Class(5, 7, 3, DayOfWeek.Monday, "16:00", "17:00");
        var moved = existing with { Slot = existing.Slot with { End = new TimeOnly(17, 30) } };

        Assert.Empty(ClashChecker.Find(moved, [existing]));
    }

    [Fact]
    public void New_classes_with_id_zero_still_clash_with_each_other()
    {
        var a = Class(0, 7, 3, DayOfWeek.Monday, "16:00", "17:00");

        Assert.Single(ClashChecker.Find(a, [a]));
    }

    [Fact]
    public void Clashes_are_listed_by_start_time()
    {
        var late = Class(1, 7, 1, DayOfWeek.Monday, "18:00", "19:00");
        var early = Class(2, 8, 3, DayOfWeek.Monday, "15:00", "16:30");
        var candidate = Class(0, 7, 3, DayOfWeek.Monday, "16:00", "18:30");

        var clashes = ClashChecker.Find(candidate, [late, early]);

        Assert.Equal([2, 1], clashes.Select(c => c.Other.Id));
        Assert.Equal([ClashKind.Room, ClashKind.Teacher], clashes.Select(c => c.Kind));
    }

    [Fact]
    public void Overlapping_dates_without_a_shared_session_do_not_clash()
    {
        // Found by the property test: 23-28 Feb 2027 contains no Monday, so the second class never meets
        // while the first one runs. A plain date-range overlap check would wrongly call this a clash.
        var existing = Class(1, 2, 3, DayOfWeek.Monday, "10:00", "12:30", new DateSpan(new DateOnly(2027, 2, 4), new DateOnly(2027, 3, 14)));
        var candidate = Class(0, 2, 3, DayOfWeek.Monday, "11:30", "14:00", new DateSpan(new DateOnly(2027, 2, 23), new DateOnly(2027, 2, 28)));

        Assert.Empty(ClashChecker.Find(candidate, [existing]));
    }

    [Fact]
    public void Spans_that_overlap_only_between_sessions_do_not_clash()
    {
        // A meets Mondays up to 1 Feb (Wed 3 Feb is its last run date); B starts Tue 2 Feb.
        var a = Class(1, 2, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2027, 1, 4), new DateOnly(2027, 2, 3)));
        var b = Class(0, 2, 3, DayOfWeek.Monday, "16:00", "17:00", new DateSpan(new DateOnly(2027, 2, 2), null));

        Assert.Empty(ClashChecker.Find(b, [a]));
    }
}
