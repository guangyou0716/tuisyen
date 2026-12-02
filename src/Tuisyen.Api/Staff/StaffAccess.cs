using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Staff;

/// <summary>Who may see which class: admins every class, a teacher only the classes they teach.</summary>
public sealed class StaffAccess(TuisyenDb db)
{
    public async Task<bool> CanSeeClassAsync(ClaimsPrincipal user, int classId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.IsAdmin())
        {
            return true;
        }

        return user.TeacherIdOf() is { } teacherId
            && await db.Classes.AsNoTracking().AnyAsync(c => c.Id == classId && c.TeacherId == teacherId, ct);
    }

    /// <summary>
    /// Endpoint filter for routes with a class <c>{id}</c>: a teacher who does not teach that class gets 403
    /// (admins pass; unknown classes then answer 404 as before).
    /// </summary>
    public static async ValueTask<object?> OwnClassOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var id = http.Request.RouteValues.TryGetValue("id", out var raw) && int.TryParse(raw?.ToString(), out var v) ? v : 0;
        var access = http.RequestServices.GetRequiredService<StaffAccess>();
        if (!await access.CanSeeClassAsync(http.User, id, http.RequestAborted))
        {
            return TypedResults.Problem(
                title: "Not your class",
                detail: "Teachers can only see and mark the classes they teach.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        return await next(context);
    }
}
