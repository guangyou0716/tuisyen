using Microsoft.Extensions.Options;

namespace Tuisyen.Api.Staff;

/// <summary>Settings under "SignIn" in configuration.</summary>
public sealed class SignInOptions
{
    /// <summary>Wrong sign-ins allowed from one client address in <see cref="WindowMinutes"/> before it must wait.</summary>
    public int FailuresPerClient { get; set; } = 20;

    public int WindowMinutes { get; set; } = 15;

    /// <summary>How long a sign-in lasts without use (sliding).</summary>
    public int SessionHours { get; set; } = 10;
}

/// <summary>
/// Counts wrong sign-ins per client address in memory (one app instance), so one address cannot try many
/// accounts. The per-account limit lives in the database (<see cref="Core.SignInRules"/>).
/// </summary>
public sealed class SignInThrottle(TimeProvider clock, IOptions<SignInOptions> options)
    : ClientFailureThrottle(clock, () => options.Value.FailuresPerClient, () => TimeSpan.FromMinutes(options.Value.WindowMinutes));

/// <summary>
/// Failures per client address in a sliding window, in memory (one app instance). After <c>limit</c> failures in
/// <c>window</c> the client must wait until the oldest one leaves the window. Bounded: under a flood of addresses it forgets.
/// </summary>
public abstract class ClientFailureThrottle(TimeProvider clock, Func<int> limit, Func<TimeSpan> window)
{
    private const int MaxClients = 10_000;
    private readonly Dictionary<string, Queue<DateTimeOffset>> _failures = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private TimeSpan Window => window();

    /// <summary>When the client may try again (null = now).</summary>
    public DateTimeOffset? BlockedUntil(string client)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (!_failures.TryGetValue(client, out var q))
            {
                return null;
            }

            Prune(q, now);
            return q.Count >= limit() ? q.Peek() + Window : null;
        }
    }

    public void RecordFailure(string client)
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            if (!_failures.TryGetValue(client, out var q))
            {
                if (_failures.Count >= MaxClients)
                {
                    PruneAll(now);
                }

                q = new Queue<DateTimeOffset>();
                _failures[client] = q;
            }

            Prune(q, now);
            q.Enqueue(now);
        }
    }

    private void Prune(Queue<DateTimeOffset> q, DateTimeOffset now)
    {
        while (q.Count > 0 && q.Peek() + Window <= now)
        {
            q.Dequeue();
        }
    }

    private void PruneAll(DateTimeOffset now)
    {
        foreach (var (key, q) in _failures.ToList())
        {
            Prune(q, now);
            if (q.Count == 0)
            {
                _failures.Remove(key);
            }
        }

        if (_failures.Count >= MaxClients)
        {
            _failures.Clear(); // under a flood of addresses, forget rather than grow without bound
        }
    }
}
