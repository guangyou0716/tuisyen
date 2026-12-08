using System.Globalization;
using System.Text;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Sessions;

/// <summary>
/// One session's attendance sheet as a CSV file for the front desk: one line per student, in the order the sheet
/// shows them on screen, with the mark and when it was made. Headers, place and marks are in the
/// request's language; times are Malaysia time. Only names and school year: no phone numbers, guardians or ids.
/// </summary>
public static class AttendanceCsv
{
    public const string ContentType = "text/csv; charset=utf-8";

    /// <summary>The file as bytes: UTF-8 with a byte-order mark, so Excel shows BM and 中文 text correctly.</summary>
    public static byte[] Bytes(SessionSheet sheet, IStringLocalizer<Text> text) =>
        [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(Write(sheet, text))];

    public static string Write(SessionSheet sheet, IStringLocalizer<Text> text)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(text);
        var date = Day(sheet.Date);
        var csv = new StringBuilder();
        csv.Append(Csv.Row(text["Csv.Date"], text["Csv.Class"], text["Csv.Student"], text["Csv.SchoolLevel"],
            text["Csv.Place"], text["Csv.Mark"], text["Csv.MarkedAt"]));
        foreach (var row in sheet.Students)
        {
            csv.Append(Csv.Row(
                date,
                sheet.ClassName,
                row.Student.Name,
                row.Student.SchoolLevel,
                row.IsMakeUp ? text["Attendance.MakeUpBadge"] : text["Csv.Enrolled"],
                row.Mark is { } mark ? text[$"Mark.{mark}"] : null,
                row.MarkedAt is { } at ? at.ToOffset(CentreClock.Offset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : null));
        }

        return csv.ToString();
    }

    /// <summary>attendance-class-12-2026-12-07.csv (the session's date): ASCII only, so every browser keeps the name.</summary>
    public static string FileName(int classId, DateOnly date) =>
        string.Create(CultureInfo.InvariantCulture, $"attendance-class-{classId}-{Day(date)}.csv");

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
