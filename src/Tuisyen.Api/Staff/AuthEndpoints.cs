using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Staff;

public sealed record SignInInput(string? UserName, string? Password);

public sealed record CsrfToken(string Token, string HeaderName);

public sealed record SignedIn(StaffProfile User, CsrfToken Csrf);

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").WithTags("Sign-in");

        // The token is tied to who is signed in: fetch a new one after signing in or out.
        auth.MapGet("/csrf", (HttpContext ctx, IAntiforgery antiforgery) => TypedResults.Ok(Token(ctx, antiforgery)))
            .AllowAnonymous();

        auth.MapPost("/sign-in", async Task<IResult> (SignInInput input, HttpContext ctx, StaffAccounts accounts, IAntiforgery antiforgery, TimeProvider clock, IStringLocalizer<Text> text, CancellationToken ct) =>
        {
            switch (await accounts.SignInAsync(input.UserName, input.Password, StaffAuthSetup.ClientOf(ctx), ct))
            {
                case SignInOutcome.Ok ok:
                    var principal = StaffClaims.Principal(ok.User, CookieAuthenticationDefaults.AuthenticationScheme);
                    await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
                    ctx.User = principal; // so the token below already belongs to the signed-in user
                    var u = ok.User;
                    return TypedResults.Ok(new SignedIn(new StaffProfile(u.Id, u.UserName, u.DisplayName, u.Role, u.TeacherId), Token(ctx, antiforgery)));
                case SignInOutcome.Throttled t:
                    ctx.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling((t.Until - clock.GetUtcNow()).TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return TypedResults.Problem(title: "Too many tries", detail: text["Auth.Throttled"], statusCode: StatusCodes.Status429TooManyRequests);
                default:
                    return TypedResults.Problem(title: "Not signed in", detail: Wrong(text), statusCode: StatusCodes.Status401Unauthorized);
            }
        }).AllowAnonymous();

        auth.MapPost("/sign-out", async (HttpContext ctx) =>
        {
            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return TypedResults.NoContent();
        });

        auth.MapGet("/me", async Task<Results<Ok<StaffProfile>, UnauthorizedHttpResult>> (HttpContext ctx, StaffAccounts accounts, CancellationToken ct) =>
            ctx.User.UserId() is { } id && await accounts.MeAsync(id, ct) is { } me ? TypedResults.Ok(me) : TypedResults.Unauthorized());

        // Sign-out from the staff pages: a plain form post carrying the antiforgery field.
        app.MapPost("/account/sign-out", async (HttpContext ctx, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(ctx))
            {
                return Results.BadRequest();
            }

            await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.LocalRedirect("/login?signedOut=1");
        }).ExcludeFromDescription();

        return app;
    }

    /// <summary>One answer for a wrong name, a wrong password, a turned-off account and a locked account.</summary>
    public const string WrongDetail = "Wrong user name or password. After 5 wrong tries in a row an account waits 15 minutes.";

    /// <summary><see cref="WrongDetail"/> in the caller's language.</summary>
    public static string Wrong(IStringLocalizer<Text> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text["Auth.Wrong", SignInRules.MaxFailures, (int)SignInRules.LockFor.TotalMinutes];
    }

    private static CsrfToken Token(HttpContext ctx, IAntiforgery antiforgery) =>
        new(antiforgery.GetAndStoreTokens(ctx).RequestToken!, StaffAuthSetup.CsrfHeader);
}
