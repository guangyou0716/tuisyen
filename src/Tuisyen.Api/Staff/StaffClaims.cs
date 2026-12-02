using System.Globalization;
using System.Security.Claims;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Staff;

/// <summary>Names of the authorization policies and the claims a signed-in staff member carries.</summary>
public static class StaffClaims
{
    /// <summary>Policy: any signed-in, active staff account.</summary>
    public const string StaffPolicy = "Staff";

    /// <summary>Policy: admins only.</summary>
    public const string AdminPolicy = "Admin";

    public const string Stamp = "tuisyen:stamp";
    public const string TeacherId = "tuisyen:teacher";
    public const string DisplayName = "tuisyen:display";

    public static ClaimsPrincipal Principal(StaffUser user, string scheme)
    {
        ArgumentNullException.ThrowIfNull(user);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString(CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, user.UserName),
            new(DisplayName, user.DisplayName),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(Stamp, user.SecurityStamp),
        };
        if (user.TeacherId is { } t)
        {
            claims.Add(new Claim(TeacherId, t.ToString(CultureInfo.InvariantCulture)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, scheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    public static int? UserId(this ClaimsPrincipal user) => Int(user, ClaimTypes.NameIdentifier);

    public static bool IsAdmin(this ClaimsPrincipal user) =>
        user?.Identity?.IsAuthenticated == true && user.IsInRole(nameof(StaffRole.Admin));

    /// <summary>The teacher a teacher account belongs to (null for admins and anonymous users).</summary>
    public static int? TeacherIdOf(this ClaimsPrincipal user) =>
        user?.Identity?.IsAuthenticated == true && user.IsInRole(nameof(StaffRole.Teacher)) ? Int(user, TeacherId) : null;

    private static int? Int(ClaimsPrincipal user, string type) =>
        int.TryParse(user?.FindFirst(type)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
}
