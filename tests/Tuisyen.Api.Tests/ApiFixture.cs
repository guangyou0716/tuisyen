using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Tuisyen.Api;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Hosts the real API against a fresh, throw-away PostgreSQL database (migrations applied, no demo seed).
/// Needs TUISYEN_TEST_DB, a connection string without a database name,
/// for example "Host=localhost;Port=5432;Username=postgres;Password=postgres".
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(), new TimeOnlyHhMmConverter() },
    };

    private readonly string _server;
    private readonly string _database = $"tuisyen_test_{Guid.NewGuid():N}";
    private WebApplicationFactory<Program>? _factory;

    public ApiFixture()
    {
        _server = Environment.GetEnvironmentVariable("TUISYEN_TEST_DB")
            ?? throw new InvalidOperationException(
                "Set TUISYEN_TEST_DB to a PostgreSQL connection string without a database, e.g. "
                + "\"Host=localhost;Port=5432;Username=postgres;Password=postgres\". See README.md > Tests.");
    }

    public string ConnectionString => new NpgsqlConnectionStringBuilder(_server) { Database = _database }.ConnectionString;

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("Not started");

    /// <summary>Signed in as the fixture's admin, with the antiforgery header set.</summary>
    public HttpClient Client { get; private set; } = null!;

    public const string AdminUserName = "test.admin";

    /// <summary>Made up per run; never stored anywhere but this test database.</summary>
    public string AdminPassword { get; } = $"pw-{Guid.NewGuid():N}";

    public async ValueTask InitializeAsync()
    {
        await using (var conn = new NpgsqlConnection(_server))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {_database}", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Tuisyen", ConnectionString);
            b.UseSetting("Database:MigrateOnStartup", "true");
            b.UseSetting("Seed:Demo", "false");
            b.UseSetting("Offers:SweepSeconds", "0"); // tests move offers on explicitly
            b.UseSetting("SignIn:SessionHours", "9600"); // test clocks jump weeks ahead; expiry has its own test
        });
        await CreateAccountAsync(_factory, AdminUserName, AdminPassword, StaffRole.Admin, null);
        Client = await SignedInClientAsync(_factory, AdminUserName, AdminPassword);
    }

    /// <summary>A client of <paramref name="factory"/> (e.g. one with a test clock) signed in as the fixture's admin.</summary>
    public Task<HttpClient> AdminClientAsync(WebApplicationFactory<Program> factory) =>
        SignedInClientAsync(factory, AdminUserName, AdminPassword);

    public static async Task<StaffUser> CreateAccountAsync(WebApplicationFactory<Program> factory, string userName, string password, StaffRole role, int? teacherId)
    {
        ArgumentNullException.ThrowIfNull(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StaffAccounts>().CreateAsync(userName, userName, password, role, teacherId, default);
    }

    /// <summary>A new client that fetched an antiforgery token, signed in through the API and carries the signed-in token.</summary>
    public static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> factory, string userName, string password)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var client = factory.CreateClient();
        await UseCsrfAsync(client);
        using var res = await client.PostAsJsonAsync("/api/auth/sign-in", new SignInInput(userName, password), Json);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"sign-in {userName} -> {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        var signedIn = (await res.Content.ReadFromJsonAsync<SignedIn>(Json))!;
        client.DefaultRequestHeaders.Remove(StaffAuthSetup.CsrfHeader);
        client.DefaultRequestHeaders.Add(StaffAuthSetup.CsrfHeader, signedIn.Csrf.Token);
        return client;
    }

    /// <summary>Fetches an antiforgery token for whoever the client is now and sends it from then on.</summary>
    public static async Task UseCsrfAsync(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        var token = (await client.GetFromJsonAsync<CsrfToken>("/api/auth/csrf", Json))!;
        client.DefaultRequestHeaders.Remove(StaffAuthSetup.CsrfHeader);
        client.DefaultRequestHeaders.Add(StaffAuthSetup.CsrfHeader, token.Token);
    }

    public async ValueTask DisposeAsync()
    {
        Client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_server);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_database} WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public TuisyenDb NewDb() =>
        new(new DbContextOptionsBuilder<TuisyenDb>().UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options);

    /// <summary>A subject, teacher and room that belong to one test only, so tests can share the database.</summary>
    public async Task<Setup> NewSetupAsync(int seats = 12)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var subject = await PostAsync<NamedRef>("/api/subjects", new NameInput($"Subject {tag}"));
        var teacher = await PostAsync<NamedRef>("/api/teachers", new NameInput($"Teacher {tag}"));
        var teacher2 = await PostAsync<NamedRef>("/api/teachers", new NameInput($"Teacher {tag}-2"));
        var room = await PostAsync<RoomRef>("/api/rooms", new RoomInput($"Room {tag}", seats));
        var room2 = await PostAsync<RoomRef>("/api/rooms", new RoomInput($"Room {tag}-2", seats));
        return new Setup(subject.Id, teacher.Id, teacher2.Id, room.Id, room2.Id);
    }

    public async Task<T> PostAsync<T>(string url, object body)
    {
        using var res = await Client.PostAsJsonAsync(url, body, Json);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<T>(Json))!;
    }
}

public sealed record Setup(int SubjectId, int TeacherId, int Teacher2Id, int RoomId, int Room2Id)
{
    public static readonly DateOnly TermStart = new(2027, 1, 4); // Monday

    public ClassInput Class(
        DayOfWeek day = DayOfWeek.Monday,
        string start = "16:00",
        string end = "17:30",
        int? teacherId = null,
        int? roomId = null,
        int capacity = 10,
        DateOnly? startsOn = null,
        DateOnly? endsOn = null,
        string name = "Form 4 Add Maths") =>
        new(name, "Form 4", SubjectId, teacherId ?? TeacherId, roomId ?? RoomId, day,
            TimeOnly.ParseExact(start, "HH:mm", null), TimeOnly.ParseExact(end, "HH:mm", null), capacity, startsOn ?? TermStart, endsOn);
}
