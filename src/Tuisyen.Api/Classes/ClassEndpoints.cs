using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Classes;

public static class ClassEndpoints
{
    public static IEndpointRouteBuilder MapClassEndpoints(this IEndpointRouteBuilder app)
    {
        var classes = app.MapGroup("/api/classes").WithTags("Classes");

        // A teacher only ever sees the classes they teach, whatever filter they ask for.
        classes.MapGet("/", async (ClassService svc, ClaimsPrincipal user, DayOfWeek? day, int? teacherId, int? roomId, DateOnly? on, CancellationToken ct) =>
            TypedResults.Ok(user.TeacherIdOf() is { } own
                ? (teacherId is null || teacherId == own ? await svc.ListAsync(day, own, roomId, on, ct) : [])
                : await svc.ListAsync(day, teacherId, roomId, on, ct)));

        classes.MapGet("/{id:int}", async Task<Results<Ok<ClassView>, NotFound>> (int id, ClassService svc, CancellationToken ct) =>
            await svc.GetAsync(id, ct) is { } c ? TypedResults.Ok(c) : TypedResults.NotFound())
            .AddEndpointFilter(StaffAccess.OwnClassOnly);

        classes.MapPost("/", async (ClassInput input, ClassService svc, CancellationToken ct) =>
            ToResult(await svc.CreateAsync(input, ct), created: true))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        classes.MapPut("/{id:int}", async (int id, ClassInput input, ClassService svc, CancellationToken ct) =>
            ToResult(await svc.UpdateAsync(id, input, ct), created: false))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        // Dry run for the form: "would this fit?" without saving. editingId skips the class being edited.
        classes.MapPost("/check", async (ClassInput input, int? editingId, ClassService svc, CancellationToken ct) =>
            TypedResults.Ok(await svc.CheckAsync(input, editingId, ct)))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        app.MapGet("/api/timetable", async (DateOnly? weekOf, ClaimsPrincipal user, ClassService svc, TimeProvider clock, CancellationToken ct) =>
            TypedResults.Ok(await svc.TimetableAsync(weekOf ?? CentreClock.Today(clock), ct, onlyTeacherId: user.TeacherIdOf())))
            .WithTags("Timetable");

        return app;
    }

    private static IResult ToResult(SaveOutcome outcome, bool created) => outcome switch
    {
        SaveOutcome.Saved s when created => TypedResults.Created($"/api/classes/{s.Class.Id}", s.Class),
        SaveOutcome.Saved s => TypedResults.Ok(s.Class),
        SaveOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        SaveOutcome.Clashes c => TypedResults.Problem(
            title: "Double-booked",
            detail: c.With.Count == 0
                ? "Someone booked this teacher or room at the same time just now. Reload and try again."
                : "This teacher or room is already booked at that time.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["clashes"] = c.With }),
        SaveOutcome.Stale => TypedResults.Problem(
            title: "Changed by someone else",
            detail: "This class was changed after you opened it. Reload it and make your change again.",
            statusCode: StatusCodes.Status409Conflict),
        SaveOutcome.NotFound => TypedResults.NotFound(),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };
}
