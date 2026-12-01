using Tuisyen.Core;

namespace Tuisyen.Core.Tests;

public class SlotRulesTests
{
    private static WeeklySlot Slot(string start, string end, DayOfWeek day = DayOfWeek.Monday) =>
        new(day, TimeOnly.Parse(start, null), TimeOnly.Parse(end, null));

    [Theory]
    [InlineData("08:00", "08:30")]
    [InlineData("16:00", "17:30")]
    [InlineData("18:00", "22:00")]
    [InlineData("09:05", "10:00")]
    public void Normal_slots_are_fine(string start, string end) =>
        Assert.Empty(SlotRules.Check(Slot(start, end)));

    [Theory]
    [InlineData("17:00", "17:00", "end after it starts")]
    [InlineData("17:00", "16:00", "end after it starts")]
    [InlineData("07:30", "09:00", "between 08:00 and 22:00")]
    [InlineData("21:00", "22:30", "between 08:00 and 22:00")]
    [InlineData("16:00", "16:20", "30 to 240 minutes")]
    [InlineData("08:00", "12:30", "30 to 240 minutes")]
    [InlineData("16:03", "17:00", "5-minute mark")]
    [InlineData("16:00", "17:00:30", "5-minute mark")]
    public void Bad_slots_are_explained(string start, string end, string expected)
    {
        var problems = SlotRules.Check(Slot(start, end));
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Undefined_day_is_refused() =>
        Assert.Contains("Monday to Sunday", SlotRules.Check(Slot("16:00", "17:00", (DayOfWeek)9))[0], StringComparison.Ordinal);

    [Fact]
    public void End_date_before_start_date_is_refused()
    {
        Assert.Single(SlotRules.Check(new DateSpan(new DateOnly(2027, 2, 1), new DateOnly(2027, 1, 31)), DayOfWeek.Monday));
        Assert.Empty(SlotRules.Check(new DateSpan(new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 1)), DayOfWeek.Monday));
        Assert.Empty(SlotRules.Check(new DateSpan(new DateOnly(2027, 2, 1), null), DayOfWeek.Monday));
    }

    [Fact]
    public void Run_dates_without_a_single_session_are_refused()
    {
        // 23-28 Feb 2027 is Tuesday to Sunday.
        var problems = SlotRules.Check(new DateSpan(new DateOnly(2027, 2, 23), new DateOnly(2027, 2, 28)), DayOfWeek.Monday);

        Assert.Contains("never meet", Assert.Single(problems), StringComparison.Ordinal);
        Assert.Empty(SlotRules.Check(new DateSpan(new DateOnly(2027, 2, 23), new DateOnly(2027, 2, 28)), DayOfWeek.Sunday));
    }

    [Theory]
    [InlineData("2027-02-01", "2027-02-28", DayOfWeek.Monday, "2027-02-01", "2027-02-22")]
    [InlineData("2027-02-02", "2027-02-28", DayOfWeek.Monday, "2027-02-08", "2027-02-22")]
    [InlineData("2027-02-02", "2027-02-28", DayOfWeek.Sunday, "2027-02-07", "2027-02-28")]
    [InlineData("2027-02-06", "2027-02-06", DayOfWeek.Saturday, "2027-02-06", "2027-02-06")]
    public void Sessions_on_finds_first_and_last_meeting(string from, string to, DayOfWeek day, string first, string last)
    {
        var sessions = new DateSpan(DateOnly.Parse(from, null), DateOnly.Parse(to, null)).SessionsOn(day);

        Assert.Equal(new DateSpan(DateOnly.Parse(first, null), DateOnly.Parse(last, null)), sessions);
    }

    [Fact]
    public void Sessions_on_keeps_open_end_open() =>
        Assert.Equal(new DateSpan(new DateOnly(2027, 1, 8), null), new DateSpan(new DateOnly(2027, 1, 4), null).SessionsOn(DayOfWeek.Friday));

    [Fact]
    public void Date_span_contains_both_ends()
    {
        var span = new DateSpan(new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 10));
        Assert.True(span.Contains(new DateOnly(2027, 1, 4)));
        Assert.True(span.Contains(new DateOnly(2027, 1, 10)));
        Assert.False(span.Contains(new DateOnly(2027, 1, 11)));
        Assert.False(span.Contains(new DateOnly(2027, 1, 3)));
    }

    [Fact]
    public void Minutes_do_not_wrap_around_midnight()
    {
        Assert.Equal(90, Slot("16:00", "17:30").Minutes);
        Assert.Equal(-60, Slot("17:00", "16:00").Minutes);
    }
}
