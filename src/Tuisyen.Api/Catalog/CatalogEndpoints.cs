using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;
using Tuisyen.Api.Staff;

namespace Tuisyen.Api.Catalog;

public sealed record NameInput(string? Name);

public sealed record RoomInput(string? Name, int Seats);

/// <summary>Subjects, teachers and rooms: the lists a class is built from.</summary>
public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/subjects", async (TuisyenDb db, CancellationToken ct) =>
            TypedResults.Ok(await db.Subjects.AsNoTracking().OrderBy(s => s.Name).Select(s => new NamedRef(s.Id, s.Name)).ToListAsync(ct)))
            .WithTags("Catalog");

        app.MapPost("/api/subjects", async (NameInput input, TuisyenDb db, CancellationToken ct) =>
        {
            if (CleanName(input.Name, 80) is not { } name)
            {
                return NameProblem(80);
            }

            var subject = new Subject { Name = name };
            db.Subjects.Add(subject);
            return await SaveUniqueAsync(db, $"There is already a subject called {name}.", ct)
                ?? TypedResults.Created($"/api/subjects/{subject.Id}", new NamedRef(subject.Id, subject.Name));
        }).WithTags("Catalog").RequireAuthorization(StaffClaims.AdminPolicy);

        app.MapGet("/api/teachers", async (TuisyenDb db, CancellationToken ct) =>
            TypedResults.Ok(await db.Teachers.AsNoTracking().Where(t => t.IsActive).OrderBy(t => t.Name)
                .Select(t => new NamedRef(t.Id, t.Name)).ToListAsync(ct)))
            .WithTags("Catalog");

        app.MapPost("/api/teachers", async (NameInput input, TuisyenDb db, CancellationToken ct) =>
        {
            if (CleanName(input.Name, 80) is not { } name)
            {
                return NameProblem(80);
            }

            var teacher = new Teacher { Name = name };
            db.Teachers.Add(teacher);
            return await SaveUniqueAsync(db, $"There is already a teacher called {name}.", ct)
                ?? TypedResults.Created($"/api/teachers/{teacher.Id}", new NamedRef(teacher.Id, teacher.Name));
        }).WithTags("Catalog").RequireAuthorization(StaffClaims.AdminPolicy);

        app.MapGet("/api/rooms", async (TuisyenDb db, CancellationToken ct) =>
            TypedResults.Ok(await db.Rooms.AsNoTracking().Where(r => r.IsActive).OrderBy(r => r.Name)
                .Select(r => new RoomRef(r.Id, r.Name, r.Seats)).ToListAsync(ct)))
            .WithTags("Catalog");

        app.MapPost("/api/rooms", async (RoomInput input, TuisyenDb db, CancellationToken ct) =>
        {
            var problems = new Dictionary<string, string[]>();
            var name = CleanName(input.Name, 40);
            if (name is null)
            {
                problems["name"] = ["Give the room a name of 1 to 40 characters."];
            }

            if (input.Seats is < 1 or > 500)
            {
                problems["seats"] = ["A room has 1 to 500 seats."];
            }

            if (problems.Count > 0)
            {
                return TypedResults.ValidationProblem(problems);
            }

            var room = new Room { Name = name!, Seats = input.Seats };
            db.Rooms.Add(room);
            return await SaveUniqueAsync(db, $"There is already a room called {name}.", ct)
                ?? TypedResults.Created($"/api/rooms/{room.Id}", new RoomRef(room.Id, room.Name, room.Seats));
        }).WithTags("Catalog").RequireAuthorization(StaffClaims.AdminPolicy);

        // Admin management: every teacher and room (retired ones too), editing, retiring and bringing back.
        var manage = app.MapGroup("/api").WithTags("Catalog").RequireAuthorization(StaffClaims.AdminPolicy);

        manage.MapGet("/manage/teachers", async (CatalogAdmin svc, CancellationToken ct) => TypedResults.Ok(await svc.TeachersAsync(ct)));

        manage.MapGet("/manage/rooms", async (CatalogAdmin svc, CancellationToken ct) => TypedResults.Ok(await svc.RoomsAsync(ct)));

        manage.MapPut("/teachers/{id:int}", async (int id, NameInput input, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.RenameTeacherAsync(id, input.Name, ct)));

        manage.MapPost("/teachers/{id:int}/retire", async (int id, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetTeacherActiveAsync(id, active: false, ct)));

        manage.MapPost("/teachers/{id:int}/unretire", async (int id, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetTeacherActiveAsync(id, active: true, ct)));

        manage.MapPut("/rooms/{id:int}", async (int id, RoomEditInput input, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.UpdateRoomAsync(id, input, ct)));

        manage.MapPost("/rooms/{id:int}/retire", async (int id, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetRoomActiveAsync(id, active: false, ct)));

        manage.MapPost("/rooms/{id:int}/unretire", async (int id, CatalogAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetRoomActiveAsync(id, active: true, ct)));

        return app;
    }

    private static IResult ToResult(CatalogOutcome outcome) => outcome switch
    {
        CatalogOutcome.Done d => TypedResults.Ok(d.Item),
        CatalogOutcome.NotFound => TypedResults.NotFound(),
        CatalogOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        CatalogOutcome.Duplicate d => TypedResults.Problem(title: "Already exists", detail: d.Detail, statusCode: StatusCodes.Status409Conflict),
        CatalogOutcome.StillScheduled s => TypedResults.Problem(
            title: "Still has classes",
            detail: s.Detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["classes"] = s.Classes }),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };

    private static string? CleanName(string? raw, int max)
    {
        var name = raw?.Trim() ?? "";
        return name.Length is > 0 and var n && n <= max ? name : null;
    }

    private static ValidationProblem NameProblem(int max) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [$"Give a name of 1 to {max} characters."] });

    /// <summary>Saves; on a unique-name violation returns a 409 instead (the database decides, so two quick requests cannot both win).</summary>
    private static async Task<IResult?> SaveUniqueAsync(TuisyenDb db, string duplicateMessage, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.Problem(title: "Already exists", detail: duplicateMessage, statusCode: StatusCodes.Status409Conflict);
        }
    }
}
