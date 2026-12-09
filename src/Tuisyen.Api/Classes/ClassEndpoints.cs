using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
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

        classes.MapPost("/", async (ClassInput input, ClassService svc, IStringLocalizer<Text> text, CancellationToken ct) =>
            ToResult(await svc.CreateAsync(input, ct), created: true, text))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        classes.MapPut("/{id:int}", async (int id, ClassInput input, ClassService svc, IStringLocalizer<Text> text, CancellationToken ct) =>
            ToResult(await svc.UpdateAsync(id, input, ct), created: false, text))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        // Dry run for the form: "would this fit?" without saving. editingId skips the class being edited.
        classes.MapPost("/check", async (ClassInput input, int? editingId, ClassService svc, CancellationToken ct) =>
            TypedResults.Ok(await svc.CheckAsync(input, editingId, ct)))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        // Term roll-over: continue the class into the next term (dry run first, then for real).
        classes.MapPost("/{id:int}/rollover/check", async Task<Results<Ok<RolloverPreview>, NotFound>> (int id, RolloverInput input, ClassService svc, CancellationToken ct) =>
            await svc.CheckRolloverAsync(id, input, ct) is { } preview ? TypedResults.Ok(preview) : TypedResults.NotFound())
            .RequireAuthorization(StaffClaims.AdminPolicy);

        classes.MapPost("/{id:int}/rollover", async (int id, RolloverInput input, ClassService svc, IStringLocalizer<Text> text, CancellationToken ct) =>
            ToResult(await svc.RolloverAsync(id, input, ct), text))
            .RequireAuthorization(StaffClaims.AdminPolicy);

        app.MapGet("/api/timetable", async (DateOnly? weekOf, ClaimsPrincipal user, ClassService svc, TimeProvider clock, CancellationToken ct) =>
            TypedResults.Ok(await svc.TimetableAsync(weekOf ?? CentreClock.Today(clock), ct, onlyTeacherId: user.TeacherIdOf())))
            .WithTags("Timetable");

        return app;
    }

    private static IResult ToResult(RolloverOutcome outcome, IStringLocalizer<Text> text) => outcome switch
    {
        RolloverOutcome.Done d => TypedResults.Created($"/api/classes/{d.Result.Class.Id}", d.Result),
        RolloverOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        RolloverOutcome.Clashes c => TypedResults.Problem(
            title: "Double-booked",
            detail: c.With.Count == 0 ? text["Class.ClashRace"] : text["Class.Clash"],
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["clashes"] = c.With }),
        RolloverOutcome.Already a => TypedResults.Problem(
            title: "Already continued",
            detail: text["Rollover.Already"],
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["rolledInto"] = a.RolledInto }),
        RolloverOutcome.Stale => TypedResults.Problem(
            title: "Changed by someone else",
            detail: text["Class.Stale"],
            statusCode: StatusCodes.Status409Conflict),
        RolloverOutcome.NotFound => TypedResults.NotFound(),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };

    private static IResult ToResult(SaveOutcome outcome, bool created, IStringLocalizer<Text> text) => outcome switch
    {
        SaveOutcome.Saved s when created => TypedResults.Created($"/api/classes/{s.Class.Id}", s.Class),
        SaveOutcome.Saved s => TypedResults.Ok(s.Class),
        SaveOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        SaveOutcome.Clashes c => TypedResults.Problem(
            title: "Double-booked",
            detail: c.With.Count == 0
                ? text["Class.ClashRace"]
                : text["Class.Clash"],
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["clashes"] = c.With }),
        SaveOutcome.Stale => TypedResults.Problem(
            title: "Changed by someone else",
            detail: text["Class.Stale"],
            statusCode: StatusCodes.Status409Conflict),
        SaveOutcome.NotFound => TypedResults.NotFound(),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };
}
