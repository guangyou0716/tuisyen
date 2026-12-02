using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Data;

namespace Tuisyen.Api.Enrolments;

public abstract record AddOutcome<T>
{
    public sealed record Added(T Item) : AddOutcome<T>;
    public sealed record Invalid(IDictionary<string, string[]> Problems) : AddOutcome<T>;
    public sealed record Duplicate(string Detail) : AddOutcome<T>;
}

/// <summary>Guardians and students (synthetic data only in this repo).</summary>
public sealed partial class StudentService(TuisyenDb db)
{
    public const int NameMax = 80;
    public const int SchoolLevelMax = 40;

    public async Task<IReadOnlyList<GuardianView>> GuardiansAsync(CancellationToken ct) =>
        await db.Guardians.AsNoTracking().OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new GuardianView(g.Id, g.Name, g.Phone)).ToListAsync(ct);

    public async Task<AddOutcome<GuardianView>> AddGuardianAsync(GuardianInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = CheckGuardianFields(input.Name, input.Phone);
        var name = Clean(input.Name, NameMax);
        var phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim();
        if (problems.Count > 0)
        {
            return new AddOutcome<GuardianView>.Invalid(problems);
        }

        var guardian = new Guardian { Name = name!, Phone = phone };
        db.Guardians.Add(guardian);
        await db.SaveChangesAsync(ct);
        return new AddOutcome<GuardianView>.Added(new GuardianView(guardian.Id, guardian.Name, guardian.Phone));
    }

    public async Task<IReadOnlyList<StudentView>> StudentsAsync(string? search, CancellationToken ct)
    {
        var q = db.Students.AsNoTracking().Where(s => s.IsActive);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            q = q.Where(s => EF.Functions.ILike(s.Name, pattern, "\\"));
        }

        return await q.OrderBy(s => s.Name).ThenBy(s => s.Id)
            .Select(s => new StudentView(s.Id, s.Name, s.SchoolLevel, new NamedRef(s.Guardian.Id, s.Guardian.Name)))
            .ToListAsync(ct);
    }

    public async Task<AddOutcome<StudentView>> AddStudentAsync(StudentInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = CheckStudentFields(input.Name, input.SchoolLevel);
        var name = Clean(input.Name, NameMax);
        var level = Clean(input.SchoolLevel, SchoolLevelMax);

        var guardian = await db.Guardians.AsNoTracking().Where(g => g.Id == input.GuardianId)
            .Select(g => new NamedRef(g.Id, g.Name)).SingleOrDefaultAsync(ct);
        if (guardian is null)
        {
            problems["guardianId"] = ["Pick a guardian from the list (add the guardian first)."];
        }

        if (problems.Count > 0)
        {
            return new AddOutcome<StudentView>.Invalid(problems);
        }

        var student = new Student { Name = name!, SchoolLevel = level!, GuardianId = input.GuardianId };
        db.Students.Add(student);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new AddOutcome<StudentView>.Duplicate($"{guardian!.Name} already has a student called {name}.");
        }

        return new AddOutcome<StudentView>.Added(new StudentView(student.Id, student.Name, student.SchoolLevel, guardian!));
    }

    /// <summary>Guardian name and phone problems (no database needed).</summary>
    public static Dictionary<string, string[]> CheckGuardianFields(string? name, string? phone)
    {
        var problems = new Dictionary<string, string[]>();
        if (Clean(name, NameMax) is null)
        {
            problems["name"] = [$"Give the guardian's name in 1 to {NameMax} characters."];
        }

        if (!string.IsNullOrWhiteSpace(phone) && !IsPhone(phone.Trim()))
        {
            problems["phone"] = ["Write the phone number with digits only, e.g. 012-345 6789 or +60 12-345 6789 (or leave it empty)."];
        }

        return problems;
    }

    /// <summary>Name and school-year problems (no database needed).</summary>
    public static Dictionary<string, string[]> CheckStudentFields(string? name, string? schoolLevel)
    {
        var problems = new Dictionary<string, string[]>();
        if (Clean(name, NameMax) is null)
        {
            problems["name"] = [$"Give the student's name in 1 to {NameMax} characters."];
        }

        if (Clean(schoolLevel, SchoolLevelMax) is null)
        {
            problems["schoolLevel"] = [$"Give the school year (for example \"Form 4\") in 1 to {SchoolLevelMax} characters."];
        }

        return problems;
    }

    internal static string? Clean(string? raw, int max)
    {
        var text = raw?.Trim() ?? "";
        return text.Length > 0 && text.Length <= max && !text.Any(char.IsControl) ? text : null;
    }

    /// <summary>Digits with optional spaces or dashes and a leading "+", 9 to 15 digits in all.</summary>
    internal static bool IsPhone(string phone) =>
        PhoneShape().IsMatch(phone) && phone.Count(char.IsAsciiDigit) is >= 9 and <= 15;

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    [GeneratedRegex(@"^\+?[0-9]([0-9 -]{0,22}[0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex PhoneShape();
}
