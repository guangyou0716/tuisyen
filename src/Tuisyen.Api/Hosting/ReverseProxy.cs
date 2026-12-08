using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using IPNetwork = System.Net.IPNetwork;

namespace Tuisyen.Api.Hosting;

/// <summary>
/// Settings under "ReverseProxy". Empty by default: the app then reads no X-Forwarded-* header at all, so a caller
/// cannot pretend to be another address (to dodge the sign-in limit) or to have come over HTTPS.
/// List the proxy that terminates HTTPS to turn the headers on for requests from it only.
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string Section = "ReverseProxy";

    /// <summary>Addresses of trusted proxies, e.g. "10.0.0.5". Blank entries are ignored.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>Networks of trusted proxies in CIDR form, e.g. "172.16.0.0/12". Blank entries are ignored; "/0" is refused.</summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>How many proxies in a row to unwrap (1 = one proxy in front of the app).</summary>
    public int ForwardLimit { get; set; } = 1;

    public IEnumerable<string> Proxies => Entries(KnownProxies);

    public IEnumerable<string> Networks => Entries(KnownNetworks);

    /// <summary>True only when at least one proxy or network is listed.</summary>
    public bool Enabled => Proxies.Any() || Networks.Any();

    private static IEnumerable<string> Entries(IEnumerable<string?> values) =>
        values.Select(v => v?.Trim() ?? "").Where(v => v.Length > 0);

    /// <summary>What is wrong with the settings, or null when they are usable.</summary>
    public string? Problem()
    {
        if (ForwardLimit is < 1 or > 10)
        {
            return "ReverseProxy:ForwardLimit must be 1 to 10.";
        }

        if (Proxies.FirstOrDefault(p => !IPAddress.TryParse(p, out _)) is { } badProxy)
        {
            return $"ReverseProxy:KnownProxies has \"{badProxy}\", which is not an IP address.";
        }

        foreach (var n in Networks)
        {
            if (!IPNetwork.TryParse(n, out var network))
            {
                return $"ReverseProxy:KnownNetworks has \"{n}\", which is not a network in CIDR form (e.g. 172.16.0.0/12).";
            }

            if (network.PrefixLength == 0)
            {
                return $"ReverseProxy:KnownNetworks has \"{n}\", which would trust every address. List only your proxy's network.";
            }
        }

        return null;
    }
}

/// <summary>
/// Running behind an HTTPS reverse proxy: X-Forwarded-For and X-Forwarded-Proto are read only from the proxies
/// listed in <see cref="ReverseProxyOptions"/> (never from everyone), and outside Development the app sends HSTS
/// on HTTPS answers.
/// </summary>
public static class ReverseProxy
{
    public static readonly TimeSpan HstsMaxAge = TimeSpan.FromDays(365);

    public static IServiceCollection AddReverseProxySupport(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<ReverseProxyOptions>()
            .Bind(config.GetSection(ReverseProxyOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ReverseProxyOptions>, ExplainReverseProxy>();

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ReverseProxyOptions>>((o, proxy) => Apply(o, proxy.Value));

        services.AddHsts(o =>
        {
            o.MaxAge = HstsMaxAge;
            o.IncludeSubDomains = false;
            o.Preload = false;
        });
        return services;
    }

    /// <summary>
    /// The framework trusts loopback by default and, with empty lists, every address: both lists are cleared and
    /// only the configured entries added; with none configured no header is read.
    /// </summary>
    public static void Apply(ForwardedHeadersOptions o, ReverseProxyOptions proxy)
    {
        ArgumentNullException.ThrowIfNull(o);
        ArgumentNullException.ThrowIfNull(proxy);
        o.KnownProxies.Clear();
        o.KnownIPNetworks.Clear();
        if (!proxy.Enabled || proxy.Problem() is not null)
        {
            o.ForwardedHeaders = ForwardedHeaders.None;
            return;
        }

        foreach (var p in proxy.Proxies)
        {
            o.KnownProxies.Add(IPAddress.Parse(p));
        }

        foreach (var n in proxy.Networks)
        {
            o.KnownIPNetworks.Add(IPNetwork.Parse(n));
        }

        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = proxy.ForwardLimit;
    }

    /// <summary>First in the pipeline: forwarded headers (when configured), then HSTS outside Development.</summary>
    public static WebApplication UseReverseProxySupport(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        return app;
    }

    private sealed class ExplainReverseProxy : IValidateOptions<ReverseProxyOptions>
    {
        public ValidateOptionsResult Validate(string? name, ReverseProxyOptions options) =>
            options.Problem() is { } problem ? ValidateOptionsResult.Fail(problem) : ValidateOptionsResult.Success;
    }
}
