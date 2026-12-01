using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Data;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>
/// The API checks for clashes before saving, but two requests can pass that check at the same time.
/// These tests prove the PostgreSQL exclusion constraints catch what the check cannot.
/// </summary>
public sealed class DoubleBookingRaceTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    [Fact]
    public async Task Many_simultaneous_bookings_of_one_slot_save_exactly_one()
    {
        var s = await app.NewSetupAsync();
        const int racers = 12;
        using var gate = new SemaphoreSlim(0);

        var tasks = Enumerable.Range(0, racers).Select(async i =>
        {
            await gate.WaitAsync();
            // Alternate: half race for the teacher (different rooms), half for the room (different teachers).
            var input = i % 2 == 0 ? s.Class(name: $"Racer {i}") : s.Class(name: $"Racer {i}", teacherId: s.Teacher2Id);
            using var res = await app.Client.PostAsJsonAsync("/api/classes", input, ApiFixture.Json);
            return res.StatusCode;
        }).ToList();
        gate.Release(racers);
        var codes = await Task.WhenAll(tasks);

        Assert.True(codes.All(c => c is HttpStatusCode.Created or HttpStatusCode.Conflict), string.Join(", ", codes));
        Assert.Equal(1, codes.Count(c => c == HttpStatusCode.Created));
        Assert.Equal(racers - 1, codes.Count(c => c == HttpStatusCode.Conflict));
        await using var db = app.NewDb();
        Assert.Equal(1, await db.Classes.CountAsync(c => c.RoomId == s.RoomId || c.TeacherId == s.TeacherId));
    }

    private static TuitionClass Row(Setup s, int teacherId, int roomId, string start, string end, DateOnly startsOn, DateOnly? endsOn = null)
    {
        var sessions = new DateSpan(startsOn, endsOn).SessionsOn(DayOfWeek.Monday)!.Value;
        return new TuitionClass
        {
            Name = "Direct insert",
            Level = "Form 4",
            SubjectId = s.SubjectId,
            TeacherId = teacherId,
            RoomId = roomId,
            Day = DayOfWeek.Monday,
            StartTime = TimeOnly.Parse(start, null),
            EndTime = TimeOnly.Parse(end, null),
            Capacity = 5,
            StartsOn = startsOn,
            EndsOn = endsOn,
            FirstSession = sessions.From,
            LastSession = sessions.To,
        };
    }

    [Theory]
    [InlineData(true, false, "ex_classes_teacher_double_booked")]
    [InlineData(false, true, "ex_classes_room_double_booked")]
    public async Task Database_refuses_a_double_booking_written_around_the_api(bool sameTeacher, bool sameRoom, string constraint)
    {
        var s = await app.NewSetupAsync();
        await using var db = app.NewDb();
        db.Classes.Add(Row(s, s.TeacherId, s.RoomId, "16:00", "17:00", Setup.TermStart));
        await db.SaveChangesAsync();

        db.Classes.Add(Row(s, sameTeacher ? s.TeacherId : s.Teacher2Id, sameRoom ? s.RoomId : s.Room2Id, "16:30", "17:30", Setup.TermStart));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, pg.SqlState);
        Assert.Equal(constraint, pg.ConstraintName);
    }

    [Fact]
    public async Task Database_allows_what_the_rules_allow()
    {
        var s = await app.NewSetupAsync();
        await using var db = app.NewDb();
        db.Classes.Add(Row(s, s.TeacherId, s.RoomId, "16:00", "17:00", Setup.TermStart, new DateOnly(2027, 2, 3)));
        // Back to back.
        db.Classes.Add(Row(s, s.TeacherId, s.RoomId, "17:00", "18:00", Setup.TermStart));
        // Run dates overlap (2-3 Feb) but no Monday is shared: last session 1 Feb, first session 8 Feb.
        db.Classes.Add(Row(s, s.TeacherId, s.RoomId, "16:00", "17:00", new DateOnly(2027, 2, 2)));

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Booking_written_around_the_api_mid_save_is_a_409_not_a_500()
    {
        var s = await app.NewSetupAsync();

        // Another tool (not the API, so no weekday lock) inserts a clashing class but has not committed yet.
        await using var other = new NpgsqlConnection(app.ConnectionString);
        await other.OpenAsync();
        await using var otherTx = await other.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO classes (name, level, subject_id, teacher_id, room_id, day, start_time, end_time, capacity, starts_on, first_session)
            VALUES ('Booked elsewhere', 'Form 4', @subject, @teacher, @room, 1, '16:00', '17:00', 5, '2027-01-04', '2027-01-04')
            """, other, otherTx))
        {
            insert.Parameters.AddWithValue("subject", s.SubjectId);
            insert.Parameters.AddWithValue("teacher", s.Teacher2Id);
            insert.Parameters.AddWithValue("room", s.RoomId);
            await insert.ExecuteNonQueryAsync();
        }

        // The API cannot see the uncommitted row, passes its own check, and its INSERT waits on the constraint.
        var post = app.Client.PostAsJsonAsync("/api/classes", s.Class(start: "16:30", end: "17:30"), ApiFixture.Json);
        await Task.Delay(500);
        Assert.False(post.IsCompleted);
        await otherTx.CommitAsync();

        using var res = await post;
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var problem = await res.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var clash = Assert.Single(problem.GetProperty("clashes").EnumerateArray());
        Assert.Equal("Booked elsewhere", clash.GetProperty("name").GetString());
        Assert.Equal(["room"], clash.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
    }
}
