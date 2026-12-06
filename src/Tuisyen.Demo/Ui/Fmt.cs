using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Tuisyen.Api.Localization;
using Tuisyen.Demo.Centre;
using Tuisyen.Demo.Localization;

namespace Tuisyen.Demo.Ui;

/// <summary>
/// Dates and times in the chosen language (the server's <see cref="CentreFormat"/>: culture day and month names,
/// Chinese date order, 24-hour HH:mm), always in Malaysia time; plus the ISO dates used in links.
/// </summary>
public static class Fmt
{
    public static string T(TimeOnly t) => CentreFormat.Time(t);

    /// <summary>"Wed 13 Jan, 16:00" / "Rab 13 Jan, 16:00" / "1月13日周三 16:00", in Malaysia time.</summary>
    public static string Moment(DateTimeOffset t) => CentreFormat.DayTime(t.ToOffset(Clock.Offset).DateTime, Words.L);

    /// <summary>"Wed 13 Jan" / "Rab 13 Jan" / "1月13日周三".</summary>
    public static string DayDate(DateOnly d) => Words.L["Format.DayDate", CentreFormat.DayShort(d), CentreFormat.DayMonth(d)];

    /// <summary>"Wed 13 Jan 2027" / "Rab 13 Jan 2027" / "2027年1月13日周三".</summary>
    public static string DayFullDate(DateOnly d) => Words.L["Format.DayDate", CentreFormat.DayShort(d), CentreFormat.Date(d)];

    /// <summary>A short code sample for <see cref="CentreFormat.Markup"/>.</summary>
    public static MarkupString Code(string text) => new($"<code>{WebUtility.HtmlEncode(text)}</code>");

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly? ParseIso(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
