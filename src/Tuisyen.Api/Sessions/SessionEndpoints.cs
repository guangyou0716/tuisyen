using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Sessions;

public static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        // Teachers see and mark the sessions of the classes they teach (every route here has the class {id}).
        var sessions = app.MapGroup("/api").WithTags("Attendance").AddEndpointFilter(StaffAccess.OwnClassOnly);

        sessions.MapGet("/classes/{id:int}/sessions", async (int id, SessionService svc, CancellationToken ct) =>
            await svc.DatesAsync(id, ct) is { } dates ? Results.Ok(dates) : Results.NotFound());

        sessions.MapGet("/classes/{id:int}/sessions/{date}", async (int id, DateOnly date, SessionService svc, CancellationToken ct) =>
            ToResult(await svc.SheetAsync(id, date, ct)));

        sessions.MapPut("/classes/{id:int}/sessions/{date}/attendance/{studentId:int}", async (int id, DateOnly date, int studentId, MarkInput input, SessionService svc, CancellationToken ct) =>
            ToResult(await svc.MarkAsync(id, date, studentId, input, ct)));

        // Booking make-ups is front-desk (admin) work.
        var credits = app.MapGroup("/api").WithTags("Make-up credits").RequireAuthorization(StaffClaims.AdminPolicy);

        credits.MapGet("/students/{id:int}/credits", async (int id, SessionService svc, CancellationToken ct) =>
            await svc.CreditsAsync(id, ct) is { } list ? Results.Ok(list) : Results.NotFound());

        credits.MapGet("/credits/{id:int}/options", async (int id, SessionService svc, CancellationToken ct) =>
            await svc.ChoicesAsync(id, ct) is { } choices ? Results.Ok(choices) : Results.NotFound());

        credits.MapPost("/credits/{id:int}/book", async (int id, BookInput input, SessionService svc, CancellationToken ct) =>
            ToResult(await svc.BookAsync(id, input, ct)));

        credits.MapPost("/credits/{id:int}/cancel", async (int id, SessionService svc, CancellationToken ct) =>
            ToResult(await svc.CancelAsync(id, ct)));

        return app;
    }

    private static IResult ToResult<T>(SessionOutcome<T> outcome) => outcome switch
    {
        SessionOutcome<T>.Done d => TypedResults.Ok(d.Value),
        SessionOutcome<T>.Invalid i => TypedResults.ValidationProblem(i.Problems),
        SessionOutcome<T>.NotFound => TypedResults.NotFound(),
        SessionOutcome<T>.Conflict c => TypedResults.Problem(title: c.Title, detail: c.Detail, statusCode: StatusCodes.Status409Conflict),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };
}
