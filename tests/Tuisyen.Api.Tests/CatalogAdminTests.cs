using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>Admin editing and retiring of teachers and rooms, with the "no class left without a teacher or room" rule.</summary>
public sealed class CatalogAdminTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    // Wednesday 20 Jan 2027, 10:00 Malaysia time.
    private static readonly DateOnly Wed20 = new(2027, 1, 20);

    private async Task<(HttpClient Client, Setup Setup, MovableClock Clock, WebApplicationFactory<Program> Factory)> NewAsync()
    {
        var clock = new MovableClock(Start);
        var factory = EnrolmentKit.WithClock(app, clock);
        return (await app.AdminClientAsync(factory), await app.NewSetupAsync(seats: 20), clock, factory);
    }

    private static async Task<ClassView> NewClassAsync(HttpClient c, ClassInput input)
    {
        using var res = await c.PostAsJsonAsync("/api/classes", input, ApiFixture.Json);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return (await res.Content.ReadFromJsonAsync<ClassView>(ApiFixture.Json))!;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == expected, $"{(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<(bool Active, string Name)> TeacherRowAsync(int id)
    {
        await using var db = app.NewDb();
        var t = await db.Teachers.AsNoTracking().SingleAsync(x => x.Id == id);
        return (t.IsActive, t.Name);
    }

    private async Task<Room> RoomRowAsync(int id)
    {
        await using var db = app.NewDb();
        return await db.Rooms.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    [Fact]
    public async Task A_teacher_can_be_renamed_with_the_usual_name_checks()
    {
        var (c, s, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            var other = (await TeacherRowAsync(s.Teacher2Id)).Name;
            foreach (var bad in new[] { "", "   ", new string('x', 81) })
            {
                using var res = await c.PutAsJsonAsync($"/api/teachers/{s.TeacherId}", new NameInput(bad), ApiFixture.Json);
                Assert.True((await ProblemAsync(res, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("name", out _));
            }

            using (var dup = await c.PutAsJsonAsync($"/api/teachers/{s.TeacherId}", new NameInput($" {other} "), ApiFixture.Json))
            {
                await ProblemAsync(dup, HttpStatusCode.Conflict);
            }

            using (var missing = await c.PutAsJsonAsync("/api/teachers/999999", new NameInput("Nobody"), ApiFixture.Json))
            {
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            }

            var before = (await TeacherRowAsync(s.TeacherId)).Name;
            Assert.NotEqual(other, before); // nothing above was written
            var renamed = $"{before} (renamed)";
            using var ok = await c.PutAsJsonAsync($"/api/teachers/{s.TeacherId}", new NameInput($"  {renamed}  "), ApiFixture.Json);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            Assert.Equal(renamed, (await TeacherRowAsync(s.TeacherId)).Name);
        }
    }

    [Fact]
    public async Task Retiring_a_teacher_is_refused_while_a_class_still_meets_and_allowed_the_day_after_it_ends()
    {
        var (c, s, clock, f) = await NewAsync();
        using (f)
        using (c)
        {
            // Last session is today (Wednesday 20 Jan); a second class ended last week.
            var endsToday = await NewClassAsync(c, s.Class(DayOfWeek.Wednesday, "16:00", "17:00", startsOn: new(2027, 1, 6), endsOn: Wed20, name: "Ends today"));
            await NewClassAsync(c, s.Class(DayOfWeek.Monday, "16:00", "17:00", startsOn: new(2027, 1, 4), endsOn: new(2027, 1, 11), name: "Ended"));

            using (var refused = await c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null))
            {
                var p = await ProblemAsync(refused, HttpStatusCode.Conflict);
                var classes = p.GetProperty("classes").EnumerateArray().Select(x => x.GetProperty("id").GetInt32()).ToList();
                Assert.Equal([endsToday.Id], classes); // only the class that still meets
                Assert.Contains("1 class", p.GetProperty("detail").GetString(), StringComparison.Ordinal);
            }

            Assert.True((await TeacherRowAsync(s.TeacherId)).Active);

            clock.Advance(TimeSpan.FromDays(1)); // Thursday: nothing meets with this teacher any more
            using (var ok = await c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            using (var twice = await c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, twice.StatusCode);
            }

            Assert.False((await TeacherRowAsync(s.TeacherId)).Active);
            var picker = await c.GetFromJsonAsync<List<NamedRef>>("/api/teachers", ApiFixture.Json);
            Assert.DoesNotContain(picker!, t => t.Id == s.TeacherId);
            var managed = await c.GetFromJsonAsync<List<TeacherAdminView>>("/api/manage/teachers", ApiFixture.Json);
            Assert.Equal((false, 0), managed!.Where(t => t.Id == s.TeacherId).Select(t => (t.IsActive, t.ComingClasses)).Single());

            // A retired teacher cannot be given a new class...
            using (var blocked = await c.PostAsJsonAsync("/api/classes", s.Class(DayOfWeek.Friday, "16:00", "17:00", startsOn: new(2027, 1, 22)), ApiFixture.Json))
            {
                Assert.True((await ProblemAsync(blocked, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("teacherId", out _));
            }

            // ...until they come back.
            using (var back = await c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/unretire", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            }

            Assert.True((await TeacherRowAsync(s.TeacherId)).Active);
            await NewClassAsync(c, s.Class(DayOfWeek.Friday, "16:00", "17:00", startsOn: new(2027, 1, 22)));
            managed = await c.GetFromJsonAsync<List<TeacherAdminView>>("/api/manage/teachers", ApiFixture.Json);
            Assert.Equal((true, 1), managed!.Where(t => t.Id == s.TeacherId).Select(t => (t.IsActive, t.ComingClasses)).Single());
        }
    }

    [Fact]
    public async Task Unknown_teachers_and_rooms_answer_404()
    {
        var (c, _, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            foreach (var url in new[] { "/api/teachers/999999/retire", "/api/teachers/999999/unretire", "/api/rooms/999999/retire", "/api/rooms/999999/unretire" })
            {
                using var res = await c.PostAsync(new Uri(url, UriKind.Relative), null);
                Assert.True(res.StatusCode == HttpStatusCode.NotFound, url);
            }

            using var put = await c.PutAsJsonAsync("/api/rooms/999999", new RoomEditInput("Nowhere", 5), ApiFixture.Json);
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        }
    }

    [Fact]
    public async Task Room_seats_cannot_drop_below_a_class_that_still_meets_there()
    {
        var (c, s, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            var room = await RoomRowAsync(s.RoomId);
            await NewClassAsync(c, s.Class(DayOfWeek.Monday, "16:00", "17:00", capacity: 12, name: "Twelve"));
            await NewClassAsync(c, s.Class(DayOfWeek.Monday, "18:00", "19:00", capacity: 20, startsOn: new(2027, 1, 4), endsOn: new(2027, 1, 11), name: "Ended twenty"));
            await NewClassAsync(c, s.Class(DayOfWeek.Tuesday, "16:00", "17:00", capacity: 8, name: "Eight"));

            using (var cut = await c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput("Renamed too", 11), ApiFixture.Json))
            {
                var seats = (await ProblemAsync(cut, HttpStatusCode.BadRequest)).GetProperty("errors").GetProperty("seats")[0].GetString();
                Assert.Contains("Twelve", seats, StringComparison.Ordinal);
                Assert.Contains("12", seats, StringComparison.Ordinal);
            }

            var unchanged = await RoomRowAsync(s.RoomId);
            Assert.Equal((room.Name, 20), (unchanged.Name, unchanged.Seats)); // the rename was not half-applied

            using (var ok = await c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput($" {room.Name} B ", 12), ApiFixture.Json))
            {
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
                Assert.Equal(new RoomRef(s.RoomId, $"{room.Name} B", 12), await ok.Content.ReadFromJsonAsync<RoomRef>(ApiFixture.Json));
            }

            var managed = await c.GetFromJsonAsync<List<RoomAdminView>>("/api/manage/rooms", ApiFixture.Json);
            Assert.Equal((2, 12), managed!.Where(r => r.Id == s.RoomId).Select(r => (r.ComingClasses, r.LargestComingClass)).Single());

            // A class save checks capacity against the new seats.
            using var tooBig = await c.PostAsJsonAsync("/api/classes", s.Class(DayOfWeek.Thursday, "16:00", "17:00", capacity: 13), ApiFixture.Json);
            Assert.True((await ProblemAsync(tooBig, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("capacity", out _));
        }
    }

    [Fact]
    public async Task Room_edits_check_every_field_before_writing_and_refuse_duplicate_names()
    {
        var (c, s, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            var room = await RoomRowAsync(s.RoomId);
            var other = await RoomRowAsync(s.Room2Id);
            using (var both = await c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput(" ", 0), ApiFixture.Json))
            {
                var errors = (await ProblemAsync(both, HttpStatusCode.BadRequest)).GetProperty("errors");
                Assert.True(errors.TryGetProperty("name", out _) && errors.TryGetProperty("seats", out _));
            }

            using (var many = await c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput("Big hall", 501), ApiFixture.Json))
            {
                await ProblemAsync(many, HttpStatusCode.BadRequest);
            }

            using (var dup = await c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput(other.Name, 5), ApiFixture.Json))
            {
                await ProblemAsync(dup, HttpStatusCode.Conflict);
            }

            foreach (var raw in new[] { "{\"name\":\"X\",\"seats\":\"many\"}", "{\"name\":", "not json" })
            {
                using var content = new StringContent(raw, Encoding.UTF8, "application/json");
                using var res = await c.PutAsync(new Uri($"/api/rooms/{s.RoomId}", UriKind.Relative), content);
                await ProblemAsync(res, HttpStatusCode.BadRequest);
            }

            var after = await RoomRowAsync(s.RoomId);
            Assert.Equal((room.Name, room.Seats, true), (after.Name, after.Seats, after.IsActive));
        }
    }

    [Fact]
    public async Task Retiring_a_room_is_refused_while_a_class_meets_there_and_it_leaves_the_class_form_when_retired()
    {
        var (c, s, clock, f) = await NewAsync();
        using (f)
        using (c)
        {
            var cls = await NewClassAsync(c, s.Class(DayOfWeek.Thursday, "16:00", "17:00", startsOn: new(2027, 1, 7), endsOn: new(2027, 1, 28)));
            using (var refused = await c.PostAsync(new Uri($"/api/rooms/{s.RoomId}/retire", UriKind.Relative), null))
            {
                var p = await ProblemAsync(refused, HttpStatusCode.Conflict);
                Assert.Equal(cls.Id, p.GetProperty("classes")[0].GetProperty("id").GetInt32());
                Assert.Equal("Thursday", p.GetProperty("classes")[0].GetProperty("day").GetString());
            }

            Assert.True((await RoomRowAsync(s.RoomId)).IsActive);

            clock.Advance(TimeSpan.FromDays(9)); // Fri 29 Jan: the last session (Thu 28 Jan) is over
            using (var ok = await c.PostAsync(new Uri($"/api/rooms/{s.RoomId}/retire", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            }

            Assert.DoesNotContain((await c.GetFromJsonAsync<List<RoomRef>>("/api/rooms", ApiFixture.Json))!, r => r.Id == s.RoomId);
            using (var blocked = await c.PostAsJsonAsync("/api/classes", s.Class(DayOfWeek.Friday, "16:00", "17:00", startsOn: new(2027, 2, 5)), ApiFixture.Json))
            {
                Assert.True((await ProblemAsync(blocked, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("roomId", out _));
            }

            using (var back = await c.PostAsync(new Uri($"/api/rooms/{s.RoomId}/unretire", UriKind.Relative), null))
            {
                Assert.Equal(HttpStatusCode.OK, back.StatusCode);
            }

            Assert.Contains((await c.GetFromJsonAsync<List<RoomRef>>("/api/rooms", ApiFixture.Json))!, r => r.Id == s.RoomId);
        }
    }

    /// <remarks>
    /// Checks that racing requests stay consistent. It rarely hits the narrow gap on its own; the test below holds a
    /// class save open on purpose and is the one that fails when the lock is removed.
    /// </remarks>
    [Fact]
    public async Task Retiring_a_teacher_while_classes_are_booked_onto_them_never_leaves_a_class_without_a_teacher()
    {
        var (c, s, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            for (var round = 0; round < 12; round++)
            {
                await using (var db = app.NewDb())
                {
                    await db.Teachers.Where(t => t.Id == s.TeacherId).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsActive, true));
                    await db.Classes.Where(x => x.TeacherId == s.TeacherId).ExecuteDeleteAsync();
                }

                // One retire against six class saves (one per weekday, so they do not wait on each other).
                var codes = await AllAtOnceAsync(7, async i =>
                {
                    using var res = i == 0
                        ? await c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null)
                        : await c.PostAsJsonAsync("/api/classes", s.Class((DayOfWeek)i, "07:00", "07:45", name: $"Race {round}.{i}"), ApiFixture.Json);
                    return res.StatusCode;
                });

                await using var check = app.NewDb();
                var retired = !(await check.Teachers.SingleAsync(t => t.Id == s.TeacherId)).IsActive;
                var classes = await check.Classes.CountAsync(x => x.TeacherId == s.TeacherId);
                Assert.True(!retired || classes == 0, $"round {round}: retired with {classes} classes, codes {string.Join(",", codes)}");
                Assert.Equal(retired ? HttpStatusCode.OK : HttpStatusCode.Conflict, codes[0]);
                Assert.Equal(classes, codes.Count(x => x == HttpStatusCode.Created));
            }
        }
    }

    [Theory]
    [InlineData("retire teacher")]
    [InlineData("retire room")]
    [InlineData("cut seats")]
    public async Task Retiring_or_cutting_seats_waits_for_a_class_save_in_progress_and_then_sees_its_class(string action)
    {
        var (c, s, _, f) = await NewAsync();
        using (f)
        using (c)
        {
            // Play a class save that holds Monday's write lock and has just inserted a class for this teacher.
            await using var saver = app.NewDb();
            await using var tx = await saver.Database.BeginTransactionAsync();
            await saver.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({ClassService.WriteLockKey}, {(int)DayOfWeek.Monday})");
            saver.Classes.Add(new TuitionClass
            {
                Name = "Saved meanwhile",
                Level = "Form 4",
                SubjectId = s.SubjectId,
                TeacherId = s.TeacherId,
                RoomId = s.RoomId,
                Day = DayOfWeek.Monday,
                StartTime = new TimeOnly(7, 0),
                EndTime = new TimeOnly(7, 45),
                Capacity = 15,
                StartsOn = Setup.TermStart,
                FirstSession = Setup.TermStart,
            });
            await saver.SaveChangesAsync();

            var request = action switch
            {
                "retire teacher" => c.PostAsync(new Uri($"/api/teachers/{s.TeacherId}/retire", UriKind.Relative), null),
                "retire room" => c.PostAsync(new Uri($"/api/rooms/{s.RoomId}/retire", UriKind.Relative), null),
                _ => c.PutAsJsonAsync($"/api/rooms/{s.RoomId}", new RoomEditInput($"Room {Guid.NewGuid():N}"[..20], 10), ApiFixture.Json),
            };
            Assert.NotSame(request, await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(1)))); // waits for the lock
            await tx.CommitAsync();

            using var res = await request;
            await ProblemAsync(res, action == "cut seats" ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict);
            Assert.True((await TeacherRowAsync(s.TeacherId)).Active);
            var room = await RoomRowAsync(s.RoomId);
            Assert.Equal((true, 20), (room.IsActive, room.Seats));
        }
    }
}
