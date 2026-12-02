using Microsoft.Extensions.Options;

namespace Tuisyen.Api.Enrolments;

/// <summary>
/// Moves expired offers on to the next student in the background, so a seat does not sit empty
/// until somebody happens to open the class. (Every read and write of a class settles it too.)
/// </summary>
public sealed partial class OfferSweeper(
    IServiceScopeFactory scopes, IOptions<OfferOptions> options, TimeProvider clock, ILogger<OfferSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.SweepSeconds <= 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.SweepSeconds), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settled = await scope.ServiceProvider.GetRequiredService<EnrolmentService>().SettleDueOffersAsync(stoppingToken);
                if (settled > 0)
                {
                    LogSettled(log, settled);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep sweeping: one failed round (database restart, etc.) must not stop the next.
                LogFailed(log, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Settled seats (expired offers, freed seats) in {Classes} class(es)")]
    private static partial void LogSettled(ILogger logger, int classes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Offer sweep failed; trying again next round")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
