namespace Tuisyen.Api.Staff;

/// <summary>Staff account management, admins only.</summary>
public static class StaffAdminEndpoints
{
    public static IEndpointRouteBuilder MapStaffAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var staff = app.MapGroup("/api/staff").WithTags("Staff accounts").RequireAuthorization(StaffClaims.AdminPolicy);

        staff.MapGet("", async (StaffAdmin svc, CancellationToken ct) => TypedResults.Ok(await svc.ListAsync(ct)));

        staff.MapPost("", async (NewTeacherAccountInput input, StaffAdmin svc, CancellationToken ct) =>
            ToResult(await svc.CreateTeacherAccountAsync(input, ct), created: true));

        staff.MapPost("/{id:int}/password", async (int id, PasswordInput input, StaffAdmin svc, CancellationToken ct) =>
            ToResult(await svc.ResetPasswordAsync(id, input.Password, ct)));

        staff.MapPost("/{id:int}/disable", async (int id, HttpContext ctx, StaffAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetActiveAsync(ctx.User.UserId() ?? 0, id, active: false, ct)));

        staff.MapPost("/{id:int}/enable", async (int id, HttpContext ctx, StaffAdmin svc, CancellationToken ct) =>
            ToResult(await svc.SetActiveAsync(ctx.User.UserId() ?? 0, id, active: true, ct)));

        return app;
    }

    private static IResult ToResult(StaffOutcome outcome, bool created = false) => outcome switch
    {
        StaffOutcome.Done d when created => TypedResults.Created($"/api/staff/{d.Account.Id}", d.Account),
        StaffOutcome.Done d => TypedResults.Ok(d.Account),
        StaffOutcome.NotFound => TypedResults.NotFound(),
        StaffOutcome.Invalid i => TypedResults.ValidationProblem(i.Problems),
        StaffOutcome.Refused r => TypedResults.Problem(title: r.Title, detail: r.Detail, statusCode: StatusCodes.Status409Conflict),
        _ => throw new InvalidOperationException($"Unhandled outcome {outcome}"),
    };
}
