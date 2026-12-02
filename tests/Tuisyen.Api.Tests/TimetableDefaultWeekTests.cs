using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Tuisyen.Api.Classes;

namespace Tuisyen.Api.Tests;

public sealed class TimetableDefaultWeekTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Theory]
    // 2026-12-06 17:30 UTC is Monday 7 Dec 01:30 in Malaysia: the week has already turned over.
    [InlineData("2026-12-06T17:30:00Z", "2026-12-07")]
    // 2026-12-06 15:59 UTC is Sunday 6 Dec 23:59 in Malaysia: still the old week.
    [InlineData("2026-12-06T15:59:00Z", "2026-11-30")]
    public async Task Without_a_date_the_timetable_shows_this_week_in_malaysia_time(string utcNow, string expectedMonday)
    {
        using var factory = app.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new FixedClock(DateTimeOffset.Parse(utcNow, null)))));
        using var client = await app.AdminClientAsync(factory);

        var week = await client.GetFromJsonAsync<Timetable>("/api/timetable", ApiFixture.Json);

        Assert.Equal(DateOnly.Parse(expectedMonday, null), week!.WeekStart);
    }
}
