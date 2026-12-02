using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Enrolments;

namespace Tuisyen.Api.Tests;

/// <summary>A clock the test moves by hand.</summary>
public sealed class MovableClock(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public DateTimeOffset Now => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

/// <summary>Builds a class and students for one test, through the API.</summary>
public sealed class EnrolmentKit(HttpClient client, Setup setup)
{
    public HttpClient Client => client;

    public Setup Setup => setup;

    public async Task<ClassView> NewClassAsync(int capacity, DayOfWeek day = DayOfWeek.Monday, DateOnly? endsOn = null)
    {
        // Each class gets its own hour so several can share one setup without clashing.
        var hour = 8 + Interlocked.Increment(ref _classes);
        var input = setup.Class(day, $"{hour:00}:00", $"{hour:00}:45", capacity: capacity, endsOn: endsOn, name: $"Class {hour}");
        return await PostAsync<ClassView>("/api/classes", input);
    }

    private int _classes;
    private int _students;

    public async Task<StudentView> NewStudentAsync(string? name = null)
    {
        var n = Interlocked.Increment(ref _students);
        var guardian = await PostAsync<GuardianView>("/api/guardians", new GuardianInput($"Guardian {n} (demo)", null));
        return await PostAsync<StudentView>("/api/students", new StudentInput(name ?? $"Student {n} (demo)", "Form 4", guardian.Id));
    }

    public async Task<PlaceView> EnrolAsync(int classId, int studentId) =>
        await PostAsync<PlaceView>($"/api/classes/{classId}/enrolments", new EnrolInput(studentId));

    public async Task<Roster> RosterAsync(int classId) =>
        (await client.GetFromJsonAsync<Roster>($"/api/classes/{classId}/roster", ApiFixture.Json))!;

    public async Task<HttpResponseMessage> MoveAsync(int placeId, string action) =>
        await client.PostAsync(new Uri($"/api/enrolments/{placeId}/{action}", UriKind.Relative), null);

    public async Task<T> PostAsync<T>(string url, object body)
    {
        using var res = await client.PostAsJsonAsync(url, body, ApiFixture.Json);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{url} -> {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        return (await res.Content.ReadFromJsonAsync<T>(ApiFixture.Json))!;
    }

    /// <summary>A host on the same test database whose clock the test controls.</summary>
    public static WebApplicationFactory<Program> WithClock(ApiFixture app, TimeProvider clock) =>
        app.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(clock)));
}
