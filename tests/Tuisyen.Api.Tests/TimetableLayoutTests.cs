using Tuisyen.Api.Components;

namespace Tuisyen.Api.Tests;

public class TimetableLayoutTests
{
    private static (TimeOnly, TimeOnly) C(int sh, int sm, int eh, int em) => (new TimeOnly(sh, sm), new TimeOnly(eh, em));

    [Fact]
    public void Window_wraps_the_days_classes_in_whole_hours()
    {
        var grid = TimetableLayout.For([C(16, 0, 17, 30), C(17, 45, 19, 15)]);

        Assert.Equal(new TimeOnly(16, 0), grid.From);
        Assert.Equal(new TimeOnly(20, 0), grid.To);
        Assert.Equal([16, 17, 18, 19], grid.HourMarks().Select(h => h.Hour));
    }

    [Fact]
    public void Window_is_at_least_four_hours_and_stays_inside_opening_hours()
    {
        Assert.Equal(new TimeOnly(18, 0), TimetableLayout.For([C(20, 0, 21, 30)]).From);
        Assert.Equal(new TimeOnly(22, 0), TimetableLayout.For([C(20, 0, 21, 30)]).To);
        Assert.Equal(new TimeOnly(8, 0), TimetableLayout.For([C(8, 0, 9, 0)]).From);
        Assert.Equal(new TimeOnly(12, 0), TimetableLayout.For([C(8, 0, 9, 0)]).To);
    }

    [Fact]
    public void Empty_day_shows_an_after_school_window() =>
        Assert.Equal(TimetableLayout.Empty, TimetableLayout.For([]));

    [Fact]
    public void Blocks_use_five_minute_grid_rows_below_the_header()
    {
        var grid = new TimetableLayout(new TimeOnly(16, 0), new TimeOnly(20, 0));

        Assert.Equal(48, grid.RowCount);
        Assert.Equal(2, grid.Line(new TimeOnly(16, 0)));
        Assert.Equal("2 / 20", grid.GridRow(new TimeOnly(16, 0), new TimeOnly(17, 30)));
        Assert.Equal("23 / 41", grid.GridRow(new TimeOnly(17, 45), new TimeOnly(19, 15)));
        Assert.Equal(50, grid.Line(new TimeOnly(21, 0))); // clamped to the bottom
        Assert.Equal(2, grid.Line(new TimeOnly(9, 0)));   // clamped to the top
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 0)]
    [InlineData(13, 5)]
    public void Subject_colour_is_stable(int subjectId, int hue) => Assert.Equal(hue, TimetableLayout.Hue(subjectId));
}
