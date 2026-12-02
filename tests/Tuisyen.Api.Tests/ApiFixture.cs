using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;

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

    public HttpClient Client { get; private set; } = null!;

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
        });
        Client = _factory.CreateClient();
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
