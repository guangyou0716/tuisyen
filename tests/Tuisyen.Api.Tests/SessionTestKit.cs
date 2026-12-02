using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;
using Tuisyen.Api.Sessions;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Attendance and make-up helpers. The clock starts on Wednesday 20 Jan 2027, 10:00 Malaysia time,
/// so Monday classes have met on 4, 11 and 18 Jan and next meet on 25 Jan.
/// </summary>
public sealed class SessionKit : IDisposable
{
    public static readonly DateTimeOffset Start = new(2027, 1, 20, 2, 0, 0, TimeSpan.Zero);
    public static readonly DateOnly Jan18 = new(2027, 1, 18);
    public static readonly DateOnly Jan25 = new(2027, 1, 25);
    public static readonly DateOnly Jan27 = new(2027, 1, 27);

    private readonly WebApplicationFactory<Program> _factory;

    public WebApplicationFactory<Program> Factory => _factory;
    private int _slot = -1;

    private SessionKit(WebApplicationFactory<Program> factory, MovableClock clock, EnrolmentKit kit)
    {
        _factory = factory;
        Clock = clock;
        Kit = kit;
    }

    public MovableClock Clock { get; }

    /// <summary>A level of this kit's own, so make-up options never include other tests' classes.</summary>
    public string Level { get; } = $"Form 4 {Guid.NewGuid().ToString("N")[..6]}";

    public EnrolmentKit Kit { get; }

    public HttpClient Client => Kit.Client;

    public static async Task<SessionKit> NewAsync(ApiFixture app)
    {
        var clock = new MovableClock(Start);
        var factory = EnrolmentKit.WithClock(app, clock);
        var setup = await app.NewSetupAsync(seats: 40);
        return new SessionKit(factory, clock, new EnrolmentKit(await app.AdminClientAsync(factory), setup));
    }

    /// <summary>A class with its own half hour, in the second room with the second teacher, at the kit's level unless told.</summary>
    public async Task<ClassView> ClassAsync(DayOfWeek day, int capacity, string? level = null, int? subjectId = null)
    {
        level ??= Level;
        // Half-hour slots from 08:00, one per class, so classes in one kit never clash.
        var slot = Interlocked.Increment(ref _slot);
        var start = new TimeOnly(8, 0).AddMinutes(30 * slot);
        var input = Kit.Setup.Class(day, $"{start:HH:mm}", $"{start.AddMinutes(30):HH:mm}", teacherId: Kit.Setup.Teacher2Id, roomId: Kit.Setup.Room2Id,
            capacity: capacity, name: $"{level} class {slot + 1}") with
        { Level = level, SubjectId = subjectId ?? Kit.Setup.SubjectId };
        return await Kit.PostAsync<ClassView>("/api/classes", input);
    }

    public async Task<int> NewSubjectAsync() =>
        (await Kit.PostAsync<NamedRef>("/api/subjects", new NameInput($"Subject {Guid.NewGuid():N}"[..20]))).Id;

    public async Task<StudentView> EnrolledStudentAsync(int classId)
    {
        var s = await Kit.NewStudentAsync();
        var place = await Kit.EnrolAsync(classId, s.Id);
        Assert.Equal(EnrolmentStatus.Enrolled, place.Status);
        return s;
    }

    public Task<HttpResponseMessage> MarkAsync(int classId, DateOnly date, int studentId, AttendanceMark mark) =>
        Client.PutAsJsonAsync($"/api/classes/{classId}/sessions/{date:yyyy-MM-dd}/attendance/{studentId}", new MarkInput(mark), ApiFixture.Json);

    public async Task<SheetRow> MarkOkAsync(int classId, DateOnly date, int studentId, AttendanceMark mark)
    {
        using var res = await MarkAsync(classId, date, studentId, mark);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"mark -> {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        return (await res.Content.ReadFromJsonAsync<SheetRow>(ApiFixture.Json))!;
    }

    public async Task<SessionSheet> SheetAsync(int classId, DateOnly date) =>
        (await Client.GetFromJsonAsync<SessionSheet>($"/api/classes/{classId}/sessions/{date:yyyy-MM-dd}", ApiFixture.Json))!;

    public async Task<IReadOnlyList<CreditView>> CreditsAsync(int studentId) =>
        (await Client.GetFromJsonAsync<List<CreditView>>($"/api/students/{studentId}/credits", ApiFixture.Json))!;

    /// <summary>Marks the student absent on 18 Jan and returns the credit that earned.</summary>
    public async Task<CreditView> CreditAsync(int classId, int studentId)
    {
        var row = await MarkOkAsync(classId, Jan18, studentId, AttendanceMark.Absent);
        return row.Credit!;
    }

    public Task<HttpResponseMessage> BookAsync(int creditId, int classId, DateOnly date) =>
        Client.PostAsJsonAsync($"/api/credits/{creditId}/book", new BookInput(classId, date), ApiFixture.Json);

    public async Task<MakeUpChoices> ChoicesAsync(int creditId) =>
        (await Client.GetFromJsonAsync<MakeUpChoices>($"/api/credits/{creditId}/options", ApiFixture.Json))!;

    public static async Task<T[]> AllAtOnceAsync<T>(int count, Func<int, Task<T>> run)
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

    public void Dispose()
    {
        Client.Dispose();
        _factory.Dispose();
    }
}
