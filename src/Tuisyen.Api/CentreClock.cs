namespace Tuisyen.Api;

/// <summary>The centre runs on Malaysia time (UTC+8, no daylight saving).</summary>
public static class CentreClock
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    public static DateOnly Today(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(Offset).DateTime);
    }
}
