using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>Start-up accounts: a bootstrap admin from settings and the demo accounts, on a fresh database of its own.</summary>
public sealed class StaffSeedTests
{
    [Fact]
    public async Task Bootstrap_admin_and_demo_accounts_come_from_settings_and_teachers_see_their_own_classes()
    {
        var server = Environment.GetEnvironmentVariable("TUISYEN_TEST_DB") ?? throw new InvalidOperationException("Set TUISYEN_TEST_DB");
        var database = $"tuisyen_test_{Guid.NewGuid():N}";
        await using (var conn = new NpgsqlConnection(server))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE {database}", conn);
            await cmd.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(server) { Database = database }.ConnectionString;
        var demoPassword = $"demo-{Guid.NewGuid():N}";
        var ownerPassword = $"owner-{Guid.NewGuid():N}";
        try
        {
            await using (var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Testing");
                b.UseSetting("ConnectionStrings:Tuisyen", connectionString);
                b.UseSetting("Database:MigrateOnStartup", "true");
                b.UseSetting("Seed:Demo", "true");
                b.UseSetting("Seed:DemoPassword", demoPassword);
                b.UseSetting("Bootstrap:AdminUserName", "Owner");
                b.UseSetting("Bootstrap:AdminPassword", ownerPassword);
                b.UseSetting("Offers:SweepSeconds", "0");
            }))
            {
                using var owner = await ApiFixture.SignedInClientAsync(factory, "owner", ownerPassword);
                Assert.Equal(StaffRole.Admin, (await owner.GetFromJsonAsync<StaffProfile>("/api/auth/me", ApiFixture.Json))!.Role);
                using var admin = await ApiFixture.SignedInClientAsync(factory, "admin", demoPassword);
                Assert.Equal(14, (await admin.GetFromJsonAsync<List<ClassView>>("/api/classes", ApiFixture.Json))!.Count);

                using var aina = await ApiFixture.SignedInClientAsync(factory, "aina", demoPassword);
                var me = (await aina.GetFromJsonAsync<StaffProfile>("/api/auth/me", ApiFixture.Json))!;
                Assert.Equal((StaffRole.Teacher, "Teacher Aina (demo)"), (me.Role, me.DisplayName));
                var classes = (await aina.GetFromJsonAsync<List<ClassView>>("/api/classes", ApiFixture.Json))!;
                Assert.Equal(5, classes.Count); // the seed gives Aina five classes
                Assert.All(classes, c => Assert.Equal("Teacher Aina (demo)", c.Teacher.Name));
                using var res = await aina.GetAsync(new Uri("/api/students", UriKind.Relative));
                Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            }

            await using var db = new TuisyenDb(new DbContextOptionsBuilder<TuisyenDb>().UseNpgsql(connectionString).UseSnakeCaseNamingConvention().Options);
            var users = await db.StaffUsers.AsNoTracking().OrderBy(u => u.UserName).Select(u => new { u.UserName, u.Role, u.PasswordHash }).ToListAsync();
            Assert.Equal(["admin", "aina", "boon", "chandra", "dewi", "ezra", "owner"], users.Select(u => u.UserName));
            Assert.All(users, u => Assert.DoesNotContain(demoPassword, u.PasswordHash, StringComparison.Ordinal));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var conn = new NpgsqlConnection(server);
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
