using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Several staff pressing "Enrol" at the same moment. Every request first locks the class row, so
/// requests take turns: the last seat goes to exactly one student and the rest queue in order.
/// (Removing the lock makes the first test fail: several students get the "last" seat.)
/// </summary>
public sealed class LastSeatRaceTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private EnrolmentKit Kit(Setup s) => new(app.Client, s);

    private static async Task<T[]> AllAtOnceAsync<T>(int count, Func<int, Task<T>> run)
    {
        using var gate = new SemaphoreSlim(0);
        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            await gate.WaitAsync();
            return await run(i);
        }).ToList();
        gate.Release(count);
        return await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task Twelve_students_racing_for_the_last_seat_one_gets_it_and_eleven_queue()
    {
        var kit = Kit(await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 3);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var racers = new List<StudentView>();
        for (var i = 0; i < 12; i++)
        {
            racers.Add(await kit.NewStudentAsync());
        }

        var results = await AllAtOnceAsync(racers.Count, async i =>
        {
            using var res = await app.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(racers[i].Id), ApiFixture.Json);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            return (await res.Content.ReadFromJsonAsync<PlaceView>(ApiFixture.Json))!;
        });

        Assert.Equal(1, results.Count(p => p.Status == EnrolmentStatus.Enrolled));
        Assert.Equal(Enumerable.Range(1, 11), results.Where(p => p.Status == EnrolmentStatus.Waiting).Select(p => p.Position!.Value).Order());

        var roster = await kit.RosterAsync(cls.Id);
        Assert.Equal((3, 0, 11), (roster.Enrolled.Count, roster.SeatsFree, roster.Waiting.Count));
        await using var db = app.NewDb();
        Assert.Equal(3, await db.Enrolments.CountAsync(e => e.ClassId == cls.Id && e.Status == EnrolmentStatus.Enrolled));
    }

    [Fact]
    public async Task Same_student_enrolled_twice_at_once_gets_one_place()
    {
        var kit = Kit(await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 5);
        var s = await kit.NewStudentAsync();

        var codes = await AllAtOnceAsync(8, async _ =>
        {
            using var res = await app.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(s.Id), ApiFixture.Json);
            return res.StatusCode;
        });

        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Created));
        Assert.Equal(7, codes.Count(c => c == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task A_seat_freed_while_others_enrol_still_goes_to_the_queue_first()
    {
        var kit = Kit(await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 1);
        var seated = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var firstInQueue = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var newcomers = new List<StudentView>();
        for (var i = 0; i < 6; i++)
        {
            newcomers.Add(await kit.NewStudentAsync());
        }

        await AllAtOnceAsync(newcomers.Count + 1, async i =>
        {
            using var res = i == 0
                ? await kit.MoveAsync(seated.Id, "withdraw")
                : await app.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(newcomers[i - 1].Id), ApiFixture.Json);
            Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}");
            return 0;
        });

        var roster = await kit.RosterAsync(cls.Id);
        Assert.Empty(roster.Enrolled);
        Assert.Equal(firstInQueue.Id, Assert.Single(roster.Offered).Id);
        Assert.Equal(6, roster.Waiting.Count);
    }

    [Fact]
    public async Task Cutting_seats_while_a_student_enrols_never_leaves_more_seats_held_than_the_class_has()
    {
        var kit = Kit(await app.NewSetupAsync(seats: 20));
        for (var round = 0; round < 6; round++)
        {
            var cls = await kit.NewClassAsync(capacity: 2);
            await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
            var newcomer = await kit.NewStudentAsync();
            var cut = kit.Setup.Class(cls.Day, cls.Start.ToString("HH:mm", null), cls.End.ToString("HH:mm", null), capacity: 1, name: cls.Name) with { Version = cls.Version };

            var codes = await AllAtOnceAsync(2, async i =>
            {
                using var res = i == 0
                    ? await app.Client.PutAsJsonAsync($"/api/classes/{cls.Id}", cut, ApiFixture.Json)
                    : await app.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(newcomer.Id), ApiFixture.Json);
                return res.StatusCode;
            });

            var roster = await kit.RosterAsync(cls.Id);
            Assert.True(roster.SeatsHeld <= roster.Capacity, $"round {round}: {roster.SeatsHeld} held of {roster.Capacity} ({string.Join(", ", codes)})");
            // Either the cut won (newcomer queues) or the newcomer won (cut refused).
            Assert.True(
                (codes[0] == HttpStatusCode.OK && roster.Capacity == 1 && roster.Waiting.Count == 1)
                || (codes[0] == HttpStatusCode.BadRequest && roster.Capacity == 2 && roster.Enrolled.Count == 2),
                $"round {round}: {string.Join(", ", codes)} capacity {roster.Capacity}");
        }
    }
}
