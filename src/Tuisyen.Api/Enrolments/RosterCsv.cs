using System.Globalization;
using System.Text;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Enrolments;

/// <summary>
/// A class roster as a CSV file for the front desk: enrolled students (by name), open seat offers (by deadline),
/// then the waiting list (by queue position). Headers and statuses are in the request's language; times are
/// Malaysia time. Only names, school year and guardian name: no phone numbers or ids leave the system.
/// </summary>
public static class RosterCsv
{
    public const string ContentType = "text/csv; charset=utf-8";

    /// <summary>The file as bytes: UTF-8 with a byte-order mark, so Excel shows BM and 中文 text correctly.</summary>
    public static byte[] Bytes(Roster roster, IStringLocalizer<Text> text) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Write(roster, text))];

    public static string Write(Roster roster, IStringLocalizer<Text> text)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(text);
        var csv = new StringBuilder();
        csv.Append(Csv.Row(text["Csv.Status"], text["Csv.Position"], text["Csv.Student"], text["Csv.SchoolLevel"],
            text["Csv.Guardian"], text["Csv.Joined"], text["Csv.AnswerBy"]));
        foreach (var p in roster.Enrolled)
        {
            csv.Append(Line(p, text["Csv.Enrolled"]));
        }

        foreach (var p in roster.Offered)
        {
            csv.Append(Line(p, text["Csv.Offered"]));
        }

        foreach (var p in roster.Waiting)
        {
            csv.Append(Line(p, text["Csv.Waiting"]));
        }

        return csv.ToString();
    }

    /// <summary>roster-class-12-2026-12-09.csv: ASCII only, so every browser keeps the name.</summary>
    public static string FileName(int classId, DateOnly today) =>
        string.Create(CultureInfo.InvariantCulture, $"roster-class-{classId}-{today:yyyy-MM-dd}.csv");

    private static string Line(PlaceView p, string status) => Csv.Row(
        status,
        p.Position?.ToString(CultureInfo.InvariantCulture),
        p.Student.Name,
        p.Student.SchoolLevel,
        p.Student.Guardian.Name,
        Myt(p.JoinedAt),
        p.OfferExpiresAt is { } due ? Myt(due) : null);

    private static string Myt(DateTimeOffset at) =>
        at.ToOffset(CentreClock.Offset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
