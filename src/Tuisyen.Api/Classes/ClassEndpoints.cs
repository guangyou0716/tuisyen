using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Classes;

public static class ClassEndpoints
{
    public static IEndpointRouteBuilder MapClassEndpoints(this IEndpointRouteBuilder app)
    {
        var classes = app.MapGroup("/api/classes").WithTags("Classes");

        classes.MapGet("/", async (ClassService svc, DayOfWeek? day, int? teacherId, int? roomId, DateOnly? on, CancellationToken ct) =>
            TypedResults.Ok(await svc.ListAsync(day, teacherId, roomId, on, ct)));

        classes.MapGet("/{id:int}", async Task<Results<Ok<ClassView>, NotFound>> (int id, ClassService svc, CancellationToken ct) =>
            await svc.GetAsync(id, ct) is { } c ? TypedResults.Ok(c) : TypedResults.NotFound());

        classes.MapPost("/", async (ClassInput input, ClassService svc, CancellationToken ct) =>
            ToResult(await svc.CreateAsync(input, ct), created: true));

        classes.MapPut("/{id:int}", async (int id, ClassInput input, ClassService svc, CancellationToken ct) =>
            ToResult(await svc.UpdateAsync(id, input, ct), created: false));

        // Dry run for the form: "would this fit?" without saving. editingId skips the class being edited.
        classes.MapPost("/check", async (ClassInput input, int? editingId, ClassService svc, CancellationToken ct) =>
            TypedResults.Ok(await svc.CheckAsync(input, editingId, ct)));

        app.MapGet("/api/timetable", async (DateOnly? weekOf, TuisyenDb db, TimeProvider clock, CancellationToken ct) =>
        {
            var anyDay = weekOf ?? CentreClock.Today(clock);
            var monday = anyDay.AddDays(-(((int)anyDay.DayOfWeek + 6) % 7));
            var sunday = monday.AddDays(6);

            var rooms = await db.Rooms.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name)
                .Select(r => new RoomRef(r.Id, r.Name, r.Seats)).ToListAsync(ct);
            var week = await ClassService.Views(db.Classes.Where(c => c.StartsOn <= sunday && (c.EndsOn == null || c.EndsOn >= monday))
                    .OrderBy(c => c.StartTime).ThenBy(c => c.Room.Name))
                .ToListAsync(ct);

            var days = Enumerable.Range(0, 7)
                .Select(i => monday.AddDays(i))
                .Select(date => new TimetableDay(
                    date,
                    date.DayOfWeek,
                    week.Where(c => c.Day == date.DayOfWeek && c.StartsOn <= date && (c.EndsOn is null || c.EndsOn >= date)).ToList()))
                .ToList();
            return TypedResults.Ok(new Timetable(monday, rooms, days));
        }).WithTags("Timetable");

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
