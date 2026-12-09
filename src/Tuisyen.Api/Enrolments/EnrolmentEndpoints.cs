using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Enrolments;

public static class EnrolmentEndpoints
{
    public static IEndpointRouteBuilder MapEnrolmentEndpoints(this IEndpointRouteBuilder app)
    {
        var people = app.MapGroup("/api").WithTags("Students").RequireAuthorization(StaffClaims.AdminPolicy);

        people.MapGet("/guardians", async (StudentService svc, CancellationToken ct) => TypedResults.Ok(await svc.GuardiansAsync(ct)));

        people.MapPost("/guardians", async (GuardianInput input, StudentService svc, CancellationToken ct) =>
            ToResult(await svc.AddGuardianAsync(input, ct), g => $"/api/guardians/{g.Id}"));

        people.MapGet("/students", async (string? q, StudentService svc, CancellationToken ct) => TypedResults.Ok(await svc.StudentsAsync(q, ct)));

        people.MapPost("/students", async (StudentInput input, StudentService svc, CancellationToken ct) =>
            ToResult(await svc.AddStudentAsync(input, ct), s => $"/api/students/{s.Id}"));

        people.MapGet("/students/left", async (StudentAdmin svc, CancellationToken ct) => TypedResults.Ok(await svc.LeftAsync(ct)));

        people.MapPut("/students/{id:int}", async (int id, StudentEdit input, StudentAdmin svc, CancellationToken ct) =>
            ToResult(await svc.EditAsync(id, input, ct)));

        people.MapPost("/students/{id:int}/deactivate", async (int id, StudentAdmin svc, CancellationToken ct) =>
            ToResult(await svc.DeactivateAsync(id, ct)));

        people.MapPost("/students/{id:int}/reactivate", async (int id, StudentAdmin svc, CancellationToken ct) =>
            ToResult(await svc.ReactivateAsync(id, ct)));

        // A teacher may look at the roster of a class they teach; every change is front-desk (admin) work.
        app.MapGet("/api/classes/{id:int}/roster", async (int id, EnrolmentService svc, CancellationToken ct) =>
            await svc.RosterAsync(id, ct) is { } roster ? Results.Ok(roster) : Results.NotFound())
            .WithTags("Enrolment")
            .AddEndpointFilter(StaffAccess.OwnClassOnly);

        // The roster as a spreadsheet file: front desk only (it lists guardians too), in the caller's language.
        app.MapGet("/api/classes/{id:int}/roster.csv", async Task<IResult> (int id, EnrolmentService svc, IStringLocalizer<Text> text, TimeProvider clock, HttpContext ctx, CancellationToken ct) =>
            {
                if (await svc.RosterAsync(id, ct) is not { } roster)
                {
                    return Results.NotFound();
                }

                ctx.Response.Headers.CacheControl = "no-store"; // personal data: not kept by the browser or a proxy
                return Results.File(RosterCsv.Bytes(roster, text), RosterCsv.ContentType, RosterCsv.FileName(id, CentreClock.Today(clock)));
            })
            .WithTags("Enrolment")
            .RequireAuthorization(StaffClaims.AdminPolicy);

        var places = app.MapGroup("/api").WithTags("Enrolment").RequireAuthorization(StaffClaims.AdminPolicy);

        places.MapPost("/classes/{id:int}/enrolments", async (int id, EnrolInput input, EnrolmentService svc, CancellationToken ct) =>
            ToResult(await svc.EnrolAsync(id, input, ct), created: true));

        places.MapGet("/enrolments/{id:int}", async (int id, EnrolmentService svc, CancellationToken ct) =>
            await svc.GetAsync(id, ct) is { } place ? Results.Ok(place) : Results.NotFound());

        places.MapPost("/enrolments/{id:int}/accept", async (int id, EnrolmentService svc, CancellationToken ct) =>
            ToResult(await svc.AcceptAsync(id, ct), created: false));

        places.MapPost("/enrolments/{id:int}/decline", async (int id, EnrolmentService svc, CancellationToken ct) =>
            ToResult(await svc.DeclineAsync(id, ct), created: false));

        places.MapPost("/enrolments/{id:int}/withdraw", async (int id, EnrolmentService svc, CancellationToken ct) =>
            ToResult(await svc.WithdrawAsync(id, ct), created: false));

        return app;
    }

    private static IResult ToResult<T>(AddOutcome<T> outcome, Func<T, string> location) => outcome switch
    {
        AddOutcome<T>.Added a => TypedResults.Created(location(a.Item), a.Item),
        AddOutcome<T>.Invalid i => TypedResults.ValidationProblem(i.Problems),
        AddOutcome<T>.Duplicate d => TypedResults.Problem(title: "Already exists", detail: d.Detail, statusCode: StatusCodes.Status409Conflict),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };

    private static IResult ToResult<T>(StudentOutcome<T> outcome) => outcome switch
    {
        StudentOutcome<T>.Done d => TypedResults.Ok(d.Value),
        StudentOutcome<T>.Invalid i => TypedResults.ValidationProblem(i.Problems),
        StudentOutcome<T>.NotFound => TypedResults.NotFound(),
        StudentOutcome<T>.Duplicate d => TypedResults.Problem(title: "Already exists", detail: d.Detail, statusCode: StatusCodes.Status409Conflict),
        StudentOutcome<T>.Blocked b => TypedResults.Problem(
            title: "Coming make-up bookings",
            detail: b.Detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["bookings"] = b.Bookings }),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };

    private static IResult ToResult(PlaceOutcome outcome, bool created) => outcome switch
    {
        PlaceOutcome.Done d when created => TypedResults.Created($"/api/enrolments/{d.Place.Id}", d.Place),
        PlaceOutcome.Done d => TypedResults.Ok(d.Place),
        PlaceOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        PlaceOutcome.NotFound => TypedResults.NotFound(),
        PlaceOutcome.Conflict c => TypedResults.Problem(
            title: c.Title,
            detail: c.Detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["place"] = c.Current }),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };
}
