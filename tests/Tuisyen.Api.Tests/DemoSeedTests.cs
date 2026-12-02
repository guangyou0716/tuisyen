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

        // Students and guardians: made up, no phone numbers.
        Assert.Equal(16, await db.Students.CountAsync());
        Assert.All(await db.Students.Select(s => s.Name).ToListAsync(), n => Assert.EndsWith("(demo)", n, StringComparison.Ordinal));
        Assert.All(await db.Guardians.ToListAsync(), g => Assert.True(g.Name.EndsWith("(demo)", StringComparison.Ordinal) && g.Phone is null));

        // Every class is in a settled state (the seed obeys the seat rules) until the open offer runs out.
        var places = await db.Enrolments.AsNoTracking().ToListAsync();
        var lastSecondOfOffer = places.Single(p => p.Status == EnrolmentStatus.Offered).OfferExpiresAt!.Value.AddSeconds(-1);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 21, 0, 0, TimeSpan.FromHours(8)), lastSecondOfOffer.AddSeconds(1));
        foreach (var c in classes)
        {
            var mine = places.Where(p => p.ClassId == c.Id).Select(p => new Place(p.Id, p.Status, p.JoinedAt, p.OfferExpiresAt)).ToList();
            Assert.Empty(WaitingList.Settle(c.Capacity, mine, lastSecondOfOffer, TimeSpan.FromHours(48)));
        }

        var full = classes.Single(c => c.Name == "Form 1 Bahasa Melayu");
        var counts = places.Where(p => p.ClassId == full.Id).GroupBy(p => p.Status).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal((7, 1, 3), (counts[EnrolmentStatus.Enrolled], counts[EnrolmentStatus.Offered], counts[EnrolmentStatus.Waiting]));

        // Last Monday's Form 4 Add Maths was marked: two absences, one credit open, one booked for Saturday.
        var marks = await db.Attendance.AsNoTracking().ToListAsync();
        Assert.Equal(5, marks.Count);
        Assert.All(marks, m => Assert.Equal(new DateOnly(2026, 11, 30), m.SessionDate));
        Assert.Equal(2, marks.Count(m => m.Mark == AttendanceMark.Absent));
        var credits = await db.MakeUpCredits.AsNoTracking().Include(c => c.Student).OrderBy(c => c.Student.Name).ToListAsync();
        Assert.Equal(["Marcus (demo)", "Owen (demo)"], credits.Select(c => c.Student.Name));
        Assert.Equal(CreditStatus.Open, credits[0].Status);
        Assert.Equal((CreditStatus.Booked, new DateOnly(2026, 12, 5)), (credits[1].Status, credits[1].BookedOn));
        Assert.Equal(new DateOnly(2027, 1, 29), credits[0].ExpiresOn);
    }
}
