using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Staff;

/// <summary>
/// Creates staff accounts at start-up, only when there are none yet. Passwords never live in the repository:
/// <list type="bullet">
/// <item><c>Bootstrap:AdminUserName</c> + <c>Bootstrap:AdminPassword</c> (environment / secret store) create the first admin.</item>
/// <item>With the demo seed (<c>Seed:Demo</c>, Development), demo accounts "admin" and one per demo teacher
/// ("aina", "boon", ...) share <c>Seed:DemoPassword</c>; without it a random password is made and written to the log once.</item>
/// </list>
/// </summary>
public static partial class StaffSeed
{
    public static async Task RunAsync(IServiceProvider services, IConfiguration config, bool demo, ILogger logger, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);
        var db = services.GetRequiredService<TuisyenDb>();
        if (await db.StaffUsers.AnyAsync(ct))
        {
            return;
        }

        var accounts = services.GetRequiredService<StaffAccounts>();
        if (config["Bootstrap:AdminUserName"] is { Length: > 0 } adminName && config["Bootstrap:AdminPassword"] is { Length: > 0 } adminPassword)
        {
            await accounts.CreateAsync(adminName, "Administrator", adminPassword, StaffRole.Admin, null, ct);
            LogBootstrap(logger, adminName);
        }

        if (!demo)
        {
            return;
        }

        var password = config["Seed:DemoPassword"];
        var generated = string.IsNullOrEmpty(password);
        if (generated)
        {
            password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        }

        if (!await db.StaffUsers.AnyAsync(u => u.UserName == "admin", ct))
        {
            await accounts.CreateAsync("admin", "Front desk (demo)", password!, StaffRole.Admin, null, ct);
        }

        var teachers = await db.Teachers.AsNoTracking().Where(t => t.Name.StartsWith("Teacher ") && t.Name.EndsWith(" (demo)"))
            .OrderBy(t => t.Id).ToListAsync(ct);
        foreach (var t in teachers)
        {
            var first = t.Name["Teacher ".Length..^" (demo)".Length].Trim().ToLowerInvariant();
            await accounts.CreateAsync(first, t.Name, password!, StaffRole.Teacher, t.Id, ct);
        }

        if (generated)
        {
            LogDemoPassword(logger, password!);
        }
        else
        {
            LogDemoAccounts(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created the first admin account {UserName} from Bootstrap settings")]
    private static partial void LogBootstrap(ILogger logger, string userName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Demo staff accounts created (admin, aina, boon, ...). No Seed:DemoPassword was set, so their password is: {Password}")]
    private static partial void LogDemoPassword(ILogger logger, string password);

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo staff accounts created (admin, aina, boon, ...) with the password from Seed:DemoPassword")]
    private static partial void LogDemoAccounts(ILogger logger);
}
