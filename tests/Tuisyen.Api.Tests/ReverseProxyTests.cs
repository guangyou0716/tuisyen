using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Tuisyen.Api.Hosting;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Behind an HTTPS reverse proxy: X-Forwarded-For / X-Forwarded-Proto count only when the request comes from a
/// configured proxy (never by default, never loopback by itself), and HSTS is sent on HTTPS answers outside Development.
/// The test server has no TCP peer, so a startup filter sets the peer address from the X-Test-Peer header first.
/// </summary>
public sealed class ReverseProxyTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private const string Peer = "X-Test-Peer";
    private const string Host = "http://tuisyen.example"; // HSTS is never sent for localhost

    private WebApplicationFactory<Program> Factory(string? environment = null, params (string Key, string Value)[] settings) =>
        app.Factory.WithWebHostBuilder(b =>
        {
            if (environment is not null)
            {
                b.UseEnvironment(environment);
            }

            b.UseSetting("SignIn:FailuresPerClient", "2");
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }

            b.ConfigureServices(s => s.AddTransient<IStartupFilter, TestPeerFilter>());
        });

    private static HttpRequestMessage Request(HttpMethod method, string path, string peer, string? forwardedFor = null, string? forwardedProto = null)
    {
        var req = new HttpRequestMessage(method, Host + path);
        req.Headers.Add(Peer, peer);
        if (forwardedFor is not null)
        {
            req.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        if (forwardedProto is not null)
        {
            req.Headers.Add("X-Forwarded-Proto", forwardedProto);
        }

        return req;
    }

    private static async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> factory)
    {
        var c = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(Host) });
        c.DefaultRequestHeaders.Add(Peer, "198.51.100.1");
        await ApiFixture.UseCsrfAsync(c);
        c.DefaultRequestHeaders.Remove(Peer);
        return c;
    }

    private static async Task<HttpStatusCode> WrongSignInAsync(HttpClient c, string peer, string? forwardedFor)
    {
        using var req = Request(HttpMethod.Post, "/api/auth/sign-in", peer, forwardedFor);
        req.Content = JsonContent.Create(new SignInInput($"nobody.{Guid.NewGuid():N}"[..20], "wrong-password"), options: ApiFixture.Json);
        using var res = await c.SendAsync(req);
        return res.StatusCode;
    }

    private static async Task<bool> HstsAsync(HttpClient c, string peer, string? forwardedProto, string? forwardedFor = null)
    {
        using var req = Request(HttpMethod.Get, "/health", peer, forwardedFor, forwardedProto);
        using var res = await c.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        if (!res.Headers.TryGetValues("Strict-Transport-Security", out var values))
        {
            return false;
        }

        Assert.Equal("max-age=31536000", Assert.Single(values)); // one year, no includeSubDomains / preload
        return true;
    }

    [Fact]
    public async Task By_default_forwarded_headers_are_ignored_so_a_caller_cannot_dodge_the_sign_in_limit_or_fake_https()
    {
        using var factory = Factory();
        using var c = await ClientAsync(factory);
        const string peer = "203.0.113.10";

        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, peer, "192.0.2.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, peer, "192.0.2.2"));
        // A third "client" behind the same address is still the same address.
        Assert.Equal(HttpStatusCode.TooManyRequests, await WrongSignInAsync(c, peer, "192.0.2.3"));

        Assert.False(await HstsAsync(c, peer, "https"));
    }

    [Fact]
    public async Task Loopback_is_not_trusted_unless_listed()
    {
        using var factory = Factory(settings: ("ReverseProxy:KnownProxies:0", "10.0.0.5"));
        using var c = await ClientAsync(factory);

        Assert.False(await HstsAsync(c, "127.0.0.1", "https"));
        Assert.False(await HstsAsync(c, "::1", "https"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, "127.0.0.1", "192.0.2.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, "127.0.0.1", "192.0.2.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await WrongSignInAsync(c, "127.0.0.1", "192.0.2.3"));
    }

    [Fact]
    public async Task From_a_known_proxy_each_forwarded_client_is_counted_on_its_own_and_https_gets_hsts()
    {
        using var factory = Factory(settings: ("ReverseProxy:KnownProxies:0", "10.0.0.5"));
        using var c = await ClientAsync(factory);
        const string proxy = "10.0.0.5";

        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, proxy, "192.0.2.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, proxy, "192.0.2.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await WrongSignInAsync(c, proxy, "192.0.2.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, proxy, "192.0.2.2")); // another family, not blocked

        Assert.True(await HstsAsync(c, proxy, "https", "192.0.2.4"));
        Assert.False(await HstsAsync(c, proxy, "http", "192.0.2.4"));
        Assert.False(await HstsAsync(c, proxy, null));
    }

    [Fact]
    public async Task Only_the_last_hop_is_believed_so_a_client_cannot_prepend_its_own_address()
    {
        using var factory = Factory(settings: ("ReverseProxy:KnownProxies:0", "10.0.0.5"));
        using var c = await ClientAsync(factory);
        const string proxy = "10.0.0.5";

        // The proxy appends the real client (192.0.2.9); the client sent a made-up first entry that changes every time.
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, proxy, "198.18.0.1, 192.0.2.9"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, proxy, "198.18.0.2, 192.0.2.9"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await WrongSignInAsync(c, proxy, "198.18.0.3, 192.0.2.9"));
    }

    [Fact]
    public async Task A_request_from_an_address_that_is_not_a_known_proxy_cannot_use_the_headers()
    {
        using var factory = Factory(settings: ("ReverseProxy:KnownNetworks:0", "10.0.0.0/8"));
        using var c = await ClientAsync(factory);

        Assert.True(await HstsAsync(c, "10.20.30.40", "https")); // inside the network
        Assert.True(await HstsAsync(c, "::ffff:10.20.30.40", "https")); // same, as Kestrel reports it on a dual-stack socket
        Assert.False(await HstsAsync(c, "192.0.2.50", "https"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, "192.0.2.50", "10.9.9.1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await WrongSignInAsync(c, "192.0.2.50", "10.9.9.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await WrongSignInAsync(c, "192.0.2.50", "10.9.9.3"));
    }

    [Fact]
    public async Task Sign_in_cookie_is_secure_when_the_proxy_says_https()
    {
        using var factory = Factory(settings: ("ReverseProxy:KnownProxies:0", "10.0.0.5"));
        using var c = await ClientAsync(factory);

        async Task<string> CookieAsync(string peer)
        {
            using var req = Request(HttpMethod.Post, "/api/auth/sign-in", peer, "192.0.2.77", "https");
            req.Content = JsonContent.Create(new SignInInput(ApiFixture.AdminUserName, app.AdminPassword), options: ApiFixture.Json);
            using var res = await c.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return res.Headers.GetValues("Set-Cookie").Single(v => v.StartsWith(StaffAuthSetup.CookieName + "=", StringComparison.Ordinal));
        }

        Assert.Contains("; secure", await CookieAsync("10.0.0.5"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("; secure", await CookieAsync("192.0.2.50"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Development_sends_no_hsts()
    {
        using var factory = Factory("Development", ("ReverseProxy:KnownProxies:0", "10.0.0.5"));
        using var c = await ClientAsync(factory);
        Assert.False(await HstsAsync(c, "10.0.0.5", "https"));
    }

    [Theory]
    [InlineData("ReverseProxy:KnownNetworks:0", "0.0.0.0/0", "would trust every address")]
    [InlineData("ReverseProxy:KnownNetworks:0", "::/0", "would trust every address")]
    [InlineData("ReverseProxy:KnownNetworks:0", "10.0.0.0", "not a network in CIDR form")]
    [InlineData("ReverseProxy:KnownProxies:0", "proxy.local", "not an IP address")]
    [InlineData("ReverseProxy:ForwardLimit", "0", "ForwardLimit must be 1 to 10")]
    public void Bad_settings_stop_the_app_at_start_with_a_clear_message(string key, string value, string message)
    {
        using var factory = Factory(settings: (key, value));
        var ex = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Blank_entries_from_an_unset_compose_variable_leave_the_headers_off()
    {
        var o = new ForwardedHeadersOptions();
        ReverseProxy.Apply(o, new ReverseProxyOptions { KnownProxies = [" "], KnownNetworks = [""] });
        Assert.Equal(ForwardedHeaders.None, o.ForwardedHeaders);
        Assert.Empty(o.KnownProxies); // the framework's default loopback entries are gone too
        Assert.Empty(o.KnownIPNetworks);
    }

    [Fact]
    public void Configured_entries_replace_the_framework_defaults()
    {
        var o = new ForwardedHeadersOptions();
        ReverseProxy.Apply(o, new ReverseProxyOptions { KnownProxies = ["10.0.0.5"], KnownNetworks = ["172.16.0.0/12"], ForwardLimit = 2 });
        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, o.ForwardedHeaders);
        Assert.Equal([IPAddress.Parse("10.0.0.5")], o.KnownProxies);
        Assert.Equal([System.Net.IPNetwork.Parse("172.16.0.0/12")], o.KnownIPNetworks);
        Assert.Equal(2, o.ForwardLimit);
    }

    /// <summary>Stands in for the TCP connection: the request's peer address comes from X-Test-Peer.</summary>
    private sealed class TestPeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => builder =>
        {
            builder.Use((ctx, nextMiddleware) =>
            {
                if (ctx.Request.Headers.TryGetValue(Peer, out var peer) && IPAddress.TryParse(peer.ToString(), out var address))
                {
                    ctx.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(ctx);
            });
            next(builder);
        };
    }
}
