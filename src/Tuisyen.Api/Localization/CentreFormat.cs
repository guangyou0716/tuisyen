using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace Tuisyen.Api.Localization;

/// <summary>
/// Dates and times as staff read them in the current language. Times are 24-hour HH:mm everywhere (Malaysia time,
/// see <see cref="CentreClock"/>); day and month names come from the culture; Chinese uses its own date order
/// (2027年1月11日) instead of "11 Jan 2027".
/// </summary>
public static class CentreFormat
{
    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    private static bool Chinese => Culture.TwoLetterISOLanguageName == "zh";

    public static string Time(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"Wed" / "Rab" / "周三".</summary>
    public static string DayShort(DateOnly d) => d.ToString("ddd", Culture);

    /// <summary>"13 Jan" / "13 Jan" / "1月13日".</summary>
    public static string DayMonth(DateOnly d) => d.ToString(Chinese ? "M月d日" : "d MMM", Culture);

    /// <summary>"11 Jan 2027" / "11 Jan 2027" / "2027年1月11日".</summary>
    public static string Date(DateOnly d) => d.ToString(Chinese ? "yyyy年M月d日" : "d MMM yyyy", Culture);

    /// <summary>"Sunday 8 June" / "Ahad 8 Jun" / "6月8日星期日".</summary>
    public static string WeekdayDate(DateOnly d) => d.ToString(Chinese ? "M月d日dddd" : "dddd d MMMM", Culture);

    /// <summary>"Wed 13 Jan, 16:00" / "Rab 13 Jan, 16:00" / "1月13日周三 16:00" (a Malaysia-time moment).</summary>
    public static string DayTime(DateTime local, IStringLocalizer<Text> text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var d = DateOnly.FromDateTime(local);
        return text["Format.DayTime", DayShort(d), DayMonth(d), Time(TimeOnly.FromDateTime(local))];
    }

    /// <summary>"Wednesday" / "Rabu" / "星期三".</summary>
    public static string Weekday(DayOfWeek day) => Culture.DateTimeFormat.GetDayName(day);

    /// <summary>
    /// A translated sentence with some parts in markup (e.g. a bold name or a link): the sentence and plain arguments
    /// are HTML-encoded, <see cref="MarkupString"/> arguments are inserted as they are.
    /// </summary>
    public static MarkupString Markup(string format, params object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var encoded = args.Select(a => a is MarkupString m ? m.Value : WebUtility.HtmlEncode(Convert.ToString(a, Culture))).ToArray<object?>();
        return new MarkupString(string.Format(Culture, WebUtility.HtmlEncode(format), encoded));
    }

    /// <summary>Bold text for <see cref="Markup"/>.</summary>
    public static MarkupString Strong(string text) => new($"<strong>{WebUtility.HtmlEncode(text)}</strong>");
}
