using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Tuisyen.Api.Classes;

namespace Tuisyen.Api.Tests;

public sealed class ClassApiTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private HttpClient Client => app.Client;

    private async Task<ClassView> CreateAsync(ClassInput input) => await app.PostAsync<ClassView>("/api/classes", input);

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage res)
    {
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Health_answers_ok()
    {
        using var res = await Client.GetAsync(new Uri("/health", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Created_class_can_be_read_back()
    {
        var s = await app.NewSetupAsync();

        using var res = await Client.PostAsJsonAsync("/api/classes", s.Class(), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var created = (await res.Content.ReadFromJsonAsync<ClassView>(ApiFixture.Json))!;
        Assert.Equal($"/api/classes/{created.Id}", res.Headers.Location?.OriginalString);

        var read = await Client.GetFromJsonAsync<ClassView>($"/api/classes/{created.Id}", ApiFixture.Json);
        Assert.Equal(created, read);
        Assert.Equal(new TimeOnly(16, 0), read!.Start);
        Assert.Equal(s.TeacherId, read.Teacher.Id);
        Assert.NotEqual(0u, read.Version);
    }

    [Fact]
    public async Task Times_and_days_use_plain_text_on_the_wire()
    {
        var s = await app.NewSetupAsync();
        var created = await CreateAsync(s.Class(DayOfWeek.Saturday, "09:05", "10:00"));

        var raw = await Client.GetFromJsonAsync<JsonElement>($"/api/classes/{created.Id}");

        Assert.Equal("Saturday", raw.GetProperty("day").GetString());
        Assert.Equal("09:05", raw.GetProperty("start").GetString());
        Assert.Equal("2027-01-04", raw.GetProperty("startsOn").GetString());
    }

    [Fact]
    public async Task Same_teacher_at_an_overlapping_time_is_refused_with_the_clash()
    {
        var s = await app.NewSetupAsync();
        var first = await CreateAsync(s.Class(start: "16:00", end: "17:30"));

        using var res = await Client.PostAsJsonAsync("/api/classes", s.Class(start: "17:00", end: "18:00", roomId: s.Room2Id), ApiFixture.Json);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var problem = await ProblemAsync(res);
        Assert.Equal("Double-booked", problem.GetProperty("title").GetString());
        var clash = Assert.Single(problem.GetProperty("clashes").EnumerateArray());
        Assert.Equal(first.Id, clash.GetProperty("classId").GetInt32());
        Assert.Equal(["teacher"], clash.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
    }

    [Fact]
    public async Task Same_room_at_an_overlapping_time_is_refused()
    {
        var s = await app.NewSetupAsync();
        await CreateAsync(s.Class(start: "16:00", end: "17:30"));

        using var res = await Client.PostAsJsonAsync("/api/classes", s.Class(start: "15:00", end: "16:30", teacherId: s.Teacher2Id), ApiFixture.Json);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var clash = Assert.Single((await ProblemAsync(res)).GetProperty("clashes").EnumerateArray());
        Assert.Equal(["room"], clash.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
    }

    [Fact]
    public async Task Back_to_back_and_other_rooms_are_fine()
    {
        var s = await app.NewSetupAsync();
        await CreateAsync(s.Class(start: "16:00", end: "17:00"));

        await CreateAsync(s.Class(start: "17:00", end: "18:00"));
        await CreateAsync(s.Class(start: "16:00", end: "17:00", teacherId: s.Teacher2Id, roomId: s.Room2Id));
        await CreateAsync(s.Class(DayOfWeek.Tuesday, "16:00", "17:00"));
    }

    [Fact]
    public async Task Next_term_in_the_same_slot_is_fine_once_this_term_has_an_end_date()
    {
        var s = await app.NewSetupAsync();
        await CreateAsync(s.Class(endsOn: new DateOnly(2027, 3, 26)));

        var nextTerm = await CreateAsync(s.Class(startsOn: new DateOnly(2027, 3, 29)));

        Assert.Equal(new DateOnly(2027, 3, 29), nextTerm.StartsOn);
    }

    [Theory]
    [InlineData("17:00", "16:00", "time", "end after it starts")]
    [InlineData("07:00", "08:30", "time", "between 08:00 and 22:00")]
    [InlineData("16:00", "16:15", "time", "30 to 240 minutes")]
    [InlineData("16:02", "17:00", "time", "5-minute mark")]
    public async Task Bad_times_are_explained(string start, string end, string field, string expected)
    {
        var s = await app.NewSetupAsync();

        using var res = await Client.PostAsJsonAsync("/api/classes", s.Class(start: start, end: end), ApiFixture.Json);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await ProblemAsync(res)).GetProperty("errors").GetProperty(field);
        Assert.Contains(errors.EnumerateArray(), e => e.GetString()!.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Capacity_cannot_exceed_the_room()
    {
        var s = await app.NewSetupAsync(seats: 8);

        using var res = await Client.PostAsJsonAsync("/api/classes", s.Class(capacity: 9), ApiFixture.Json);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var message = (await ProblemAsync(res)).GetProperty("errors").GetProperty("capacity")[0].GetString();
        Assert.EndsWith("has only 8 seats.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_teacher_room_and_subject_are_refused()
    {
        var s = await app.NewSetupAsync();
        var input = s.Class() with { TeacherId = 999_999, RoomId = 999_999, SubjectId = 999_999 };

        using var res = await Client.PostAsJsonAsync("/api/classes", input, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var errors = (await ProblemAsync(res)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("teacherId", out _));
        Assert.True(errors.TryGetProperty("roomId", out _));
        Assert.True(errors.TryGetProperty("subjectId", out _));
    }

    [Fact]
    public async Task Dates_with_no_meeting_day_are_refused()
    {
        var s = await app.NewSetupAsync();
        var input = s.Class(DayOfWeek.Monday, startsOn: new DateOnly(2027, 2, 23), endsOn: new DateOnly(2027, 2, 28));

        using var res = await Client.PostAsJsonAsync("/api/classes", input, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Contains("never meet", (await ProblemAsync(res)).GetProperty("errors").GetProperty("dates")[0].GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"start":"4pm"}""")]
    [InlineData("""{"day":"Funday"}""")]
    [InlineData("""{"startsOn":"04/01/2027"}""")]
    [InlineData("""{"name": """)]
    public async Task Unreadable_bodies_are_a_400_not_a_500(string body)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var res = await Client.PostAsync(new Uri("/api/classes", UriKind.Relative), content);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("Bad request", (await ProblemAsync(res)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Moving_a_class_into_a_taken_slot_is_refused_and_nothing_changes()
    {
        var s = await app.NewSetupAsync();
        await CreateAsync(s.Class(start: "16:00", end: "17:00"));
        var second = await CreateAsync(s.Class(start: "18:00", end: "19:00"));

        using var res = await Client.PutAsJsonAsync($"/api/classes/{second.Id}", s.Class(start: "16:30", end: "17:30") with { Version = second.Version }, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        var unchanged = await Client.GetFromJsonAsync<ClassView>($"/api/classes/{second.Id}", ApiFixture.Json);
        Assert.Equal(new TimeOnly(18, 0), unchanged!.Start);
    }

    [Fact]
    public async Task Moving_a_class_within_its_own_slot_is_not_a_clash_with_itself()
    {
        var s = await app.NewSetupAsync();
        var c = await CreateAsync(s.Class(start: "16:00", end: "17:00"));

        using var res = await Client.PutAsJsonAsync($"/api/classes/{c.Id}", s.Class(start: "16:30", end: "17:30") with { Version = c.Version }, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var moved = (await res.Content.ReadFromJsonAsync<ClassView>(ApiFixture.Json))!;
        Assert.Equal(new TimeOnly(16, 30), moved.Start);
        Assert.NotEqual(c.Version, moved.Version);
    }

    [Fact]
    public async Task Edit_with_an_old_version_is_refused()
    {
        var s = await app.NewSetupAsync();
        var c = await CreateAsync(s.Class());
        using (var first = await Client.PutAsJsonAsync($"/api/classes/{c.Id}", s.Class(capacity: 11) with { Version = c.Version }, ApiFixture.Json))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using var stale = await Client.PutAsJsonAsync($"/api/classes/{c.Id}", s.Class(capacity: 5) with { Version = c.Version }, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("Changed by someone else", (await ProblemAsync(stale)).GetProperty("title").GetString());
        Assert.Equal(11, (await Client.GetFromJsonAsync<ClassView>($"/api/classes/{c.Id}", ApiFixture.Json))!.Capacity);
    }

    [Fact]
    public async Task Edit_without_a_version_is_refused()
    {
        var s = await app.NewSetupAsync();
        var c = await CreateAsync(s.Class());

        using var res = await Client.PutAsJsonAsync($"/api/classes/{c.Id}", s.Class(), ApiFixture.Json);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.True((await ProblemAsync(res)).GetProperty("errors").TryGetProperty("version", out _));
    }

    [Fact]
    public async Task Unknown_class_is_404()
    {
        var s = await app.NewSetupAsync();
        using var get = await Client.GetAsync(new Uri("/api/classes/999999", UriKind.Relative));
        using var put = await Client.PutAsJsonAsync("/api/classes/999999", s.Class() with { Version = 1 }, ApiFixture.Json);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
    }

    [Fact]
    public async Task Check_reports_clashes_without_saving()
    {
        var s = await app.NewSetupAsync();
        var existing = await CreateAsync(s.Class(start: "16:00", end: "17:30"));

        var clash = await app.PostAsync<CheckResult>("/api/classes/check", s.Class(start: "17:00", end: "18:00"));
        var fine = await app.PostAsync<CheckResult>("/api/classes/check", s.Class(start: "17:30", end: "18:30"));
        var self = await app.PostAsync<CheckResult>($"/api/classes/check?editingId={existing.Id}", s.Class(start: "16:30", end: "17:30"));
        var bad = await app.PostAsync<CheckResult>("/api/classes/check", s.Class(start: "17:00", end: "16:00"));

        Assert.False(clash.Ok);
        Assert.Equal(["teacher", "room"], Assert.Single(clash.Clashes).Kinds);
        Assert.True(fine.Ok);
        Assert.True(self.Ok);
        Assert.False(bad.Ok);
        Assert.True(bad.Problems.ContainsKey("time"));
        var mine = await Client.GetFromJsonAsync<List<ClassView>>($"/api/classes?teacherId={s.TeacherId}", ApiFixture.Json);
        Assert.Single(mine!);
    }

    [Fact]
    public async Task List_filters_by_day_room_and_date()
    {
        var s = await app.NewSetupAsync();
        var mon = await CreateAsync(s.Class(DayOfWeek.Monday, endsOn: new DateOnly(2027, 2, 1)));
        var tue = await CreateAsync(s.Class(DayOfWeek.Tuesday));

        var mondays = await Client.GetFromJsonAsync<List<ClassView>>($"/api/classes?roomId={s.RoomId}&day=Monday", ApiFixture.Json);
        var onFeb8 = await Client.GetFromJsonAsync<List<ClassView>>($"/api/classes?roomId={s.RoomId}&on=2027-02-08", ApiFixture.Json);
        var onFeb9 = await Client.GetFromJsonAsync<List<ClassView>>($"/api/classes?roomId={s.RoomId}&on=2027-02-09", ApiFixture.Json);

        Assert.Equal([mon.Id], mondays!.Select(c => c.Id));
        Assert.Empty(onFeb8!); // Monday class ended on 1 Feb
        Assert.Equal([tue.Id], onFeb9!.Select(c => c.Id));
    }

    [Fact]
    public async Task Timetable_shows_each_class_on_the_right_dates_of_the_week()
    {
        var s = await app.NewSetupAsync();
        var running = await CreateAsync(s.Class(DayOfWeek.Wednesday, "16:00", "17:00"));
        var ended = await CreateAsync(s.Class(DayOfWeek.Thursday, "16:00", "17:00", endsOn: new DateOnly(2027, 1, 7)));
        var later = await CreateAsync(s.Class(DayOfWeek.Friday, "16:00", "17:00", startsOn: new DateOnly(2027, 2, 1)));
        var startsMidWeek = await CreateAsync(s.Class(DayOfWeek.Saturday, "10:00", "11:00", startsOn: new DateOnly(2027, 1, 13)));

        // Any date in the week works; the week runs Monday 11 Jan to Sunday 17 Jan 2027.
        var week = await Client.GetFromJsonAsync<Timetable>("/api/timetable?weekOf=2027-01-14", ApiFixture.Json);

        Assert.Equal(new DateOnly(2027, 1, 11), week!.WeekStart);
        Assert.Equal(7, week.Days.Count);
        Assert.Equal(DayOfWeek.Monday, week.Days[0].Day);
        IEnumerable<int> Mine(DayOfWeek d) => week.Days.Single(x => x.Day == d).Classes.Where(c => c.Room.Id == s.RoomId).Select(c => c.Id);
        Assert.Equal([running.Id], Mine(DayOfWeek.Wednesday));
        Assert.Empty(Mine(DayOfWeek.Thursday));
        Assert.Empty(Mine(DayOfWeek.Friday));
        Assert.Equal([startsMidWeek.Id], Mine(DayOfWeek.Saturday));
        Assert.Contains(week.Rooms, r => r.Id == s.RoomId);
        Assert.NotEqual(ended.Id, later.Id);
    }
}
