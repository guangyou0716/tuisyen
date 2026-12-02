using System.Globalization;

namespace Tuisyen.Demo.Ui;

/// <summary>Dates and times as the centre writes them (invariant culture, 24-hour clock).</summary>
public static class Fmt
{
    public static string D(DateOnly d, string format = "ddd d MMM yyyy") => d.ToString(format, CultureInfo.InvariantCulture);

    public static string T(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly? ParseIso(string? s) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
