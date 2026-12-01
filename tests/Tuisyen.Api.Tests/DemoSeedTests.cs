using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

public sealed class DemoSeedTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly DateOnly Today = new(2026, 12, 2); // a Wednesday

    [Fact]
    public async Task Seed_builds_a_clash_free_centre_once()
    {
        await using var db = app.NewDb();

        Assert.True(await DemoSeed.RunAsync(db, Today));
        Assert.False(await DemoSeed.RunAsync(db, Today)); // not again

        var classes = await db.Classes.AsNoTracking().ToListAsync();
        Assert.Equal(14, classes.Count);
        var scheduled = classes.Select(c => new ScheduledClass(
            c.Id, c.Name, c.TeacherId, c.RoomId, new WeeklySlot(c.Day, c.StartTime, c.EndTime), new DateSpan(c.StartsOn, c.EndsOn))).ToList();
        foreach (var c in scheduled)
        {
            Assert.Empty(ClashChecker.Find(c, scheduled));
            Assert.Empty(SlotRules.Check(c.Slot));
        }

        var rooms = await db.Rooms.AsNoTracking().ToDictionaryAsync(r => r.Id);
        Assert.All(classes, c => Assert.InRange(c.Capacity, 1, rooms[c.RoomId].Seats));
        Assert.All(await db.Teachers.Select(t => t.Name).ToListAsync(), n => Assert.EndsWith("(demo)", n, StringComparison.Ordinal));

        // Classes started four Mondays before this week, so this week's timetable is full.
        Assert.All(classes, c => Assert.Equal(new DateOnly(2026, 11, 2), c.StartsOn));
        var week = await app.Client.GetFromJsonAsync<Timetable>("/api/timetable?weekOf=2026-12-02", ApiFixture.Json);
        Assert.Equal(14, week!.Days.Sum(d => d.Classes.Count));
    }
}
