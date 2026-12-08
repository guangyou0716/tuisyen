using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Parents;

public static class ParentEndpoints
{
    public static IServiceCollection AddParentCodes(this IServiceCollection services, IConfiguration config)
    {
        services.AddOptions<ParentCodeOptions>()
            .Bind(config.GetSection("ParentCodes"))
            .Validate(o => o.FailuresPerClient >= 1 && o.WindowMinutes is >= 1 and <= 1440, "ParentCodes:FailuresPerClient must be 1 or more and ParentCodes:WindowMinutes 1 to 1440.")
            .ValidateOnStart();
        services.AddSingleton<ParentCodeThrottle>();
        services.AddScoped<ParentCodeService>();
        return services;
    }

    public static IEndpointRouteBuilder MapParentEndpoints(this IEndpointRouteBuilder app)
    {
        // Front desk only: issue, list and revoke a student's codes.
        var desk = app.MapGroup("/api").WithTags("Parent codes").RequireAuthorization(StaffClaims.AdminPolicy);

        desk.MapPost("/students/{id:int}/parent-codes", async Task<IResult> (int id, ParentCodeInput? input, ClaimsPrincipal user, ParentCodeService svc, HttpContext ctx, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            return await svc.IssueAsync(id, input, user.UserId()!.Value, ct) switch
            {
                IssueOutcome.Issued i => TypedResults.Created($"/api/students/{id}/parent-codes", i.Code),
                IssueOutcome.Invalid v => TypedResults.ValidationProblem(v.Problems),
                _ => TypedResults.NotFound(),
            };
        });

        desk.MapGet("/students/{id:int}/parent-codes", async (int id, ParentCodeService svc, CancellationToken ct) =>
            await svc.ListAsync(id, ct) is { } list ? Results.Ok(list) : Results.NotFound());

        desk.MapPost("/parent-codes/{id:int}/revoke", async (int id, ParentCodeService svc, CancellationToken ct) =>
            await svc.RevokeAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // Anyone with a code (no sign-in); state-changing, so it needs the antiforgery header like every /api write.
        app.MapPost("/api/parent/view", async Task<IResult> (ParentViewInput input, ParentCodeService svc, HttpContext ctx, TimeProvider clock, IStringLocalizer<Text> text, CancellationToken ct) =>
            {
                ctx.Response.Headers.CacheControl = "no-store"; // a child's data: not kept by the browser or a proxy
                switch (await svc.RedeemAsync(input.Code, StaffAuthSetup.ClientOf(ctx), ct))
                {
                    case RedeemOutcome.Shown s:
                        return TypedResults.Ok(s.Summary);
                    case RedeemOutcome.Throttled t:
                        ctx.Response.Headers.RetryAfter = RetryAfterSeconds(t.Until, clock);
                        return TypedResults.Problem(title: "Too many tries", detail: text["Parent.Throttled"], statusCode: StatusCodes.Status429TooManyRequests);
                    default:
                        return TypedResults.Problem(title: "Code not valid", detail: text["Parent.CodeNotValid"], statusCode: StatusCodes.Status404NotFound);
                }
            })
            .WithTags("Parent view")
            .AllowAnonymous();

        return app;
    }

    public static string RetryAfterSeconds(DateTimeOffset until, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return Math.Max(1, (int)Math.Ceiling((until - clock.GetUtcNow()).TotalSeconds)).ToString(CultureInfo.InvariantCulture);
    }
}
