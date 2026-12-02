using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

public sealed class EnrolmentApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly DateTimeOffset Start = new(2027, 1, 10, 2, 0, 0, TimeSpan.Zero);

    private async Task<(EnrolmentKit Kit, MovableClock Clock, IDisposable Host)> NewKitAsync()
    {
        var clock = new MovableClock(Start);
        var factory = EnrolmentKit.WithClock(app, clock);
        var client = await app.AdminClientAsync(factory);
        var setup = await app.NewSetupAsync(seats: 20);
        return (new EnrolmentKit(client, setup), clock, factory);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res, HttpStatusCode expected)
    {
        Assert.Equal(expected, res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Seats_fill_in_order_then_students_queue_with_positions()
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 2);
        var students = new List<StudentView>();
        for (var i = 0; i < 4; i++)
        {
            students.Add(await kit.NewStudentAsync());
        }

        var places = new List<PlaceView>();
        foreach (var s in students)
        {
            places.Add(await kit.EnrolAsync(cls.Id, s.Id));
        }

        Assert.Equal([EnrolmentStatus.Enrolled, EnrolmentStatus.Enrolled, EnrolmentStatus.Waiting, EnrolmentStatus.Waiting], places.Select(p => p.Status));
        Assert.Equal([null, null, 1, 2], places.Select(p => p.Position));

        var roster = await kit.RosterAsync(cls.Id);
        Assert.Equal((2, 2, 0, 48), (roster.Capacity, roster.SeatsHeld, roster.SeatsFree, roster.OfferHours));
        Assert.Equal([students[2].Id, students[3].Id], roster.Waiting.Select(p => p.Student.Id));
        Assert.Equal([1, 2], roster.Waiting.Select(p => p.Position!.Value));
        Assert.Empty(roster.Offered);
    }

    [Fact]
    public async Task A_freed_seat_is_offered_to_the_first_in_the_queue_for_48_hours_and_accepting_takes_it()
    {
        var (kit, clock, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 1);
        var seated = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var first = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var second = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);

        clock.Advance(TimeSpan.FromMinutes(5));
        using (var res = await kit.MoveAsync(seated.Id, "withdraw"))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var withdrawn = (await res.Content.ReadFromJsonAsync<PlaceView>(ApiFixture.Json))!;
            Assert.Equal(EnrolmentStatus.Withdrawn, withdrawn.Status);
            Assert.Equal(clock.Now, withdrawn.EndedAt);
        }

        var roster = await kit.RosterAsync(cls.Id);
        var offer = Assert.Single(roster.Offered);
        Assert.Equal(first.Id, offer.Id);
        Assert.Equal(clock.Now.AddHours(48), offer.OfferExpiresAt);
        Assert.Equal(1, Assert.Single(roster.Waiting).Position); // the second student moved up
        Assert.Equal(0, roster.SeatsFree); // the offer holds the seat

        // A new student does not jump the queue while the seat is on offer.
        var late = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        Assert.Equal((EnrolmentStatus.Waiting, 2), (late.Status, late.Position));

        using (var res = await kit.MoveAsync(first.Id, "accept"))
        {
            var accepted = (await res.Content.ReadFromJsonAsync<PlaceView>(ApiFixture.Json))!;
            Assert.Equal((EnrolmentStatus.Enrolled, (DateTimeOffset?)null), (accepted.Status, accepted.OfferExpiresAt));
        }

        roster = await kit.RosterAsync(cls.Id);
        Assert.Equal([first.Id], roster.Enrolled.Select(p => p.Id));
        Assert.Equal([second.Id, late.Id], roster.Waiting.Select(p => p.Id));
    }

    [Fact]
    public async Task Declining_passes_the_offer_on_and_an_unanswered_offer_expires_after_48_hours()
    {
        var (kit, clock, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 1);
        var seated = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var a = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var b = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var c = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        (await kit.MoveAsync(seated.Id, "withdraw")).Dispose();

        using (var res = await kit.MoveAsync(a.Id, "decline"))
        {
            Assert.Equal(EnrolmentStatus.Declined, (await res.Content.ReadFromJsonAsync<PlaceView>(ApiFixture.Json))!.Status);
        }

        Assert.Equal(b.Id, Assert.Single((await kit.RosterAsync(cls.Id)).Offered).Id);

        // One second before the end the offer is still open...
        clock.Advance(TimeSpan.FromHours(48) - TimeSpan.FromSeconds(1));
        Assert.Equal(b.Id, Assert.Single((await kit.RosterAsync(cls.Id)).Offered).Id);

        // ...at the deadline it expires, and the seat moves on to c with a fresh 48 hours.
        clock.Advance(TimeSpan.FromSeconds(1));
        var roster = await kit.RosterAsync(cls.Id);
        var next = Assert.Single(roster.Offered);
        Assert.Equal((c.Id, clock.Now.AddHours(48)), (next.Id, next.OfferExpiresAt!.Value));

        using var late = await kit.MoveAsync(b.Id, "accept");
        var problem = await ProblemAsync(late, HttpStatusCode.Conflict);
        Assert.Equal("Offer expired", problem.GetProperty("title").GetString());
        Assert.Equal("Expired", problem.GetProperty("place").GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_background_sweep_moves_expired_offers_on_without_anyone_opening_the_class()
    {
        var clock = new MovableClock(Start);
        using var factory = EnrolmentKit.WithClock(app, clock);
        var kit = new EnrolmentKit(await app.AdminClientAsync(factory), await app.NewSetupAsync(seats: 20));
        var cls = await kit.NewClassAsync(capacity: 1);
        var seated = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var a = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var b = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        (await kit.MoveAsync(seated.Id, "withdraw")).Dispose();

        clock.Advance(TimeSpan.FromHours(49));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<EnrolmentService>();
            Assert.True(await svc.SettleDueOffersAsync(default) >= 1);
            Assert.Equal(0, await svc.SettleDueOffersAsync(default)); // nothing left to do
        }

        await using var db = app.NewDb();
        var rows = db.Enrolments.Where(e => e.ClassId == cls.Id).ToDictionary(e => e.Id);
        Assert.Equal(EnrolmentStatus.Expired, rows[a.Id].Status);
        Assert.Equal(clock.Now, rows[a.Id].EndedAt);
        Assert.Equal(EnrolmentStatus.Offered, rows[b.Id].Status);
        Assert.Equal(clock.Now.AddHours(48), rows[b.Id].OfferExpiresAt);
    }

    [Fact]
    public async Task A_student_cannot_hold_two_places_in_one_class_but_may_rejoin_after_leaving()
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 1);
        var s = await kit.NewStudentAsync();
        var place = await kit.EnrolAsync(cls.Id, s.Id);

        using (var again = await kit.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(s.Id), ApiFixture.Json))
        {
            var problem = await ProblemAsync(again, HttpStatusCode.Conflict);
            Assert.Equal("Already in this class", problem.GetProperty("title").GetString());
            Assert.Equal(place.Id, problem.GetProperty("place").GetProperty("id").GetInt32());
        }

        (await kit.MoveAsync(place.Id, "withdraw")).Dispose();
        var rejoined = await kit.EnrolAsync(cls.Id, s.Id);
        Assert.NotEqual(place.Id, rejoined.Id);
        Assert.Equal(EnrolmentStatus.Enrolled, rejoined.Status);
    }

    [Theory]
    [InlineData("accept", "No open offer")]
    [InlineData("decline", "No open offer")]
    public async Task Answering_without_an_offer_is_refused(string action, string title)
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 1);
        await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        var waiting = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);

        using var res = await kit.MoveAsync(waiting.Id, action);
        var problem = await ProblemAsync(res, HttpStatusCode.Conflict);
        Assert.Equal(title, problem.GetProperty("title").GetString());
        Assert.Equal(EnrolmentStatus.Waiting, (await kit.RosterAsync(cls.Id)).Waiting.Single().Status);
    }

    [Fact]
    public async Task Withdrawing_twice_is_refused_and_changes_nothing()
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 1);
        var place = await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        (await kit.MoveAsync(place.Id, "withdraw")).Dispose();

        using var res = await kit.MoveAsync(place.Id, "withdraw");
        Assert.Equal("Already ended", (await ProblemAsync(res, HttpStatusCode.Conflict)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task More_seats_go_to_the_queue_at_once_and_seats_cannot_be_cut_below_those_held()
    {
        var (kit, clock, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 2);
        for (var i = 0; i < 5; i++)
        {
            await kit.EnrolAsync(cls.Id, (await kit.NewStudentAsync()).Id);
        }

        var edit = kit.Setup.Class(cls.Day, cls.Start.ToString("HH:mm", null), cls.End.ToString("HH:mm", null), capacity: 4, name: cls.Name) with { Version = cls.Version };
        using (var res = await kit.Client.PutAsJsonAsync($"/api/classes/{cls.Id}", edit, ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            cls = (await res.Content.ReadFromJsonAsync<ClassView>(ApiFixture.Json))!;
        }

        var roster = await kit.RosterAsync(cls.Id);
        Assert.Equal((2, 2, 1), (roster.Enrolled.Count, roster.Offered.Count, roster.Waiting.Count));
        Assert.All(roster.Offered, o => Assert.Equal(clock.Now.AddHours(48), o.OfferExpiresAt));

        using var cut = await kit.Client.PutAsJsonAsync($"/api/classes/{cls.Id}", edit with { Capacity = 3, Version = cls.Version }, ApiFixture.Json);
        var problem = await ProblemAsync(cut, HttpStatusCode.BadRequest);
        Assert.Contains("4 students hold seats", problem.GetProperty("errors").GetProperty("capacity")[0].GetString(), StringComparison.Ordinal);

        // The dry-run check used by the form says the same.
        var check = await kit.PostAsync<CheckResult>($"/api/classes/check?editingId={cls.Id}", edit with { Capacity = 3 });
        Assert.False(check.Ok);
        Assert.True(check.Problems.ContainsKey("capacity"));
    }

    [Fact]
    public async Task Enrolling_into_a_class_that_has_ended_is_refused()
    {
        var (kit, _, host) = await NewKitAsync(); // the clock says 10 Jan 2027
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 3, endsOn: new DateOnly(2027, 1, 4));
        var s = await kit.NewStudentAsync();

        using var res = await kit.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(s.Id), ApiFixture.Json);
        var problem = await ProblemAsync(res, HttpStatusCode.BadRequest);
        Assert.Contains("ended on 4 Jan 2027", problem.GetProperty("errors").GetProperty("class")[0].GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"studentId":"abc"}""")]
    [InlineData("""{"studentId":""")]
    [InlineData("not json at all")]
    [InlineData("""{"studentId":99999999999}""")]
    public async Task Unreadable_enrolment_requests_are_a_400_not_a_500(string body)
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 3);

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        using var res = await kit.Client.PostAsync(new Uri($"/api/classes/{cls.Id}/enrolments", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Empty((await kit.RosterAsync(cls.Id)).Enrolled);
    }

    [Fact]
    public async Task Unknown_ids_are_404_or_a_field_problem()
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 3);
        var s = await kit.NewStudentAsync();

        using (var res = await kit.Client.PostAsJsonAsync("/api/classes/987654/enrolments", new EnrolInput(s.Id), ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using (var res = await kit.Client.PostAsJsonAsync($"/api/classes/{cls.Id}/enrolments", new EnrolInput(987654), ApiFixture.Json))
        {
            Assert.True((await ProblemAsync(res, HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("studentId", out _));
        }

        foreach (var url in new[] { "/api/classes/987654/roster", "/api/enrolments/987654" })
        {
            using var res = await kit.Client.GetAsync(new Uri(url, UriKind.Relative));
            Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        }

        using var move = await kit.MoveAsync(987654, "accept");
        Assert.Equal(HttpStatusCode.NotFound, move.StatusCode);
    }

    [Fact]
    public async Task Corrupted_rows_written_around_the_api_do_not_break_the_roster()
    {
        var (kit, clock, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 3);
        var students = new List<StudentView>();
        for (var i = 0; i < 4; i++)
        {
            students.Add(await kit.NewStudentAsync());
        }

        await kit.EnrolAsync(cls.Id, students[0].Id);
        await kit.EnrolAsync(cls.Id, students[1].Id);

        // By hand: an offer that ran out long ago, a waiting student, and the capacity cut to 1
        // (below the two enrolled), all without the API's checks.
        await using (var conn = new NpgsqlConnection(app.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO enrolments (class_id, student_id, status, joined_at, offer_expires_at)
                VALUES (@c, @s2, 'Offered', @old, @old), (@c, @s3, 'Waiting', @old, NULL);
                UPDATE classes SET capacity = 1 WHERE id = @c;
                """, conn);
            cmd.Parameters.AddWithValue("c", cls.Id);
            cmd.Parameters.AddWithValue("s2", students[2].Id);
            cmd.Parameters.AddWithValue("s3", students[3].Id);
            cmd.Parameters.AddWithValue("old", clock.Now.AddDays(-30));
            await cmd.ExecuteNonQueryAsync();
        }

        var roster = await kit.RosterAsync(cls.Id);

        Assert.Equal((1, 2, 0), (roster.Capacity, roster.SeatsHeld, roster.SeatsFree)); // nobody is thrown out
        Assert.Equal(2, roster.Enrolled.Count);
        Assert.Empty(roster.Offered); // the stale offer expired and was not passed on: no free seat
        Assert.Equal(students[3].Id, Assert.Single(roster.Waiting).Student.Id);
    }

    [Theory]
    [InlineData("INSERT INTO enrolments (class_id, student_id, status, joined_at) VALUES (@c, @s, 'Bogus', now())", "ck_enrolments_status")]
    [InlineData("INSERT INTO enrolments (class_id, student_id, status, joined_at) VALUES (@c, @s, 'Offered', now())", "ck_enrolments_offer_expiry")]
    [InlineData("INSERT INTO enrolments (class_id, student_id, status, joined_at) VALUES (@c, @s, 'Withdrawn', now())", "ck_enrolments_ended")]
    [InlineData("INSERT INTO enrolments (class_id, student_id, status, joined_at) VALUES (@c, @s, 'Waiting', now()), (@c, @s, 'Enrolled', now())", "ux_enrolments_one_live_place")]
    public async Task The_database_refuses_impossible_places(string sql, string constraint)
    {
        var (kit, _, host) = await NewKitAsync();
        using var owner = host;
        var cls = await kit.NewClassAsync(capacity: 3);
        var s = await kit.NewStudentAsync();

        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("c", cls.Id);
        cmd.Parameters.AddWithValue("s", s.Id);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal(constraint, ex.ConstraintName);
    }
}
