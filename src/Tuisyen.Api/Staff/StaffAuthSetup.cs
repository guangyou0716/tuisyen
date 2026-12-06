using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Staff;

/// <summary>
/// Staff sign-in wiring: an HttpOnly, SameSite=Strict cookie; every endpoint needs a signed-in staff member unless it
/// says otherwise; /api answers 401 / 403 instead of redirecting; a session ends when its account is turned off or its
/// security stamp changes; state-changing /api calls need the antiforgery token in a header.
/// </summary>
public static class StaffAuthSetup
{
    public const string CookieName = "tuisyen.staff";
    public const string CsrfHeader = "X-CSRF-TOKEN";

    public static IServiceCollection AddStaffAuth(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<SignInOptions>()
            .Bind(config.GetSection("SignIn"))
            .Validate(o => o.FailuresPerClient >= 1 && o.WindowMinutes is >= 1 and <= 1440 && o.SessionHours is >= 1 and <= 24 * 400,
                "SignIn:FailuresPerClient must be 1 or more, SignIn:WindowMinutes 1 to 1440 and SignIn:SessionHours 1 to 9600.")
            .ValidateOnStart();
        services.AddSingleton<SignInThrottle>();
        services.AddSingleton<IPasswordHasher<StaffUser>, PasswordHasher<StaffUser>>();
        services.AddScoped<StaffAccounts>();
        services.AddScoped<StaffAccess>();
        services.AddScoped<StaffAdmin>();
        services.AddAntiforgery(o => o.HeaderName = CsrfHeader);

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(o =>
            {
                o.Cookie.Name = CookieName;
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // Secure behind HTTPS; plain http only for local runs and tests
                o.SlidingExpiration = true;
                o.LoginPath = "/login";
                o.AccessDeniedPath = "/denied";
                o.Events = new CookieAuthenticationEvents
                {
                    OnRedirectToLogin = ctx => ApiOrRedirect(ctx, StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = ctx => ApiOrRedirect(ctx, StatusCodes.Status403Forbidden),
                    OnValidatePrincipal = ValidateAsync,
                };
            });

        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<IOptions<SignInOptions>>((o, s) => o.ExpireTimeSpan = TimeSpan.FromHours(s.Value.SessionHours));

        services.AddAuthorizationBuilder()
            .AddPolicy(StaffClaims.StaffPolicy, p => p.RequireAuthenticatedUser().RequireRole(nameof(StaffRole.Admin), nameof(StaffRole.Teacher)))
            .AddPolicy(StaffClaims.AdminPolicy, p => p.RequireAuthenticatedUser().RequireRole(nameof(StaffRole.Admin)))
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireRole(nameof(StaffRole.Admin), nameof(StaffRole.Teacher)).Build());

        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, StaffCircuitAuthState>();
        return services;
    }

    /// <summary>After authentication and authorization: state-changing /api requests must carry the antiforgery header.</summary>
    public static IApplicationBuilder UseApiAntiforgery(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method)
            && !HttpMethods.IsHead(ctx.Request.Method) && !HttpMethods.IsOptions(ctx.Request.Method))
        {
            var antiforgery = ctx.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await antiforgery.IsRequestValidAsync(ctx))
            {
                await Results.Problem(
                    title: "Missing or stale security token",
                    detail: $"Send the token from GET /api/auth/csrf in the {CsrfHeader} header (fetch a new one after signing in).",
                    statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(ctx);
                return;
            }
        }

        await next(ctx);
    });

    /// <summary>Remote address of the caller, used to count wrong sign-ins per client.</summary>
    public static string ClientOf(HttpContext ctx) => ctx?.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static Task ApiOrRedirect(RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        if (ctx.Request.Path.StartsWithSegments("/api"))
        {
            ctx.Response.StatusCode = status;
            return Task.CompletedTask;
        }

        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    }

    private static async Task ValidateAsync(CookieValidatePrincipalContext ctx)
    {
        var principal = ctx.Principal;
        var accounts = ctx.HttpContext.RequestServices.GetRequiredService<StaffAccounts>();
        if (principal?.UserId() is not { } id
            || !await accounts.IsCurrentAsync(id, principal.FindFirstValue(StaffClaims.Stamp), ctx.HttpContext.RequestAborted))
        {
            ctx.RejectPrincipal();
            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }
}

/// <summary>
/// Re-checks a live Blazor circuit's staff member every minute, so turning an account off (or changing its
/// stamp) also ends an interactive page that is already open.
/// </summary>
public sealed class StaffCircuitAuthState(ILoggerFactory logs, IServiceScopeFactory scopes)
    : RevalidatingServerAuthenticationStateProvider(logs)
{
    protected override TimeSpan RevalidationInterval => TimeSpan.FromMinutes(1);

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authenticationState);
        var user = authenticationState.User;
        if (user.UserId() is not { } id)
        {
            return false;
        }

        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StaffAccounts>()
            .IsCurrentAsync(id, user.FindFirstValue(StaffClaims.Stamp), cancellationToken);
    }
}
