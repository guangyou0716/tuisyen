namespace Tuisyen.Core;

/// <summary>
/// CSV for spreadsheets (RFC 4180: comma-separated, CRLF line ends, quotes doubled inside quoted cells), safe to
/// open in Excel, LibreOffice or Google Sheets: a cell that a spreadsheet would read as a formula gets a leading
/// apostrophe, so a student or guardian named "=HYPERLINK(...)" stays text (OWASP "CSV injection").
/// </summary>
public static class Csv
{
    /// <summary>
    /// Characters that make a spreadsheet start a formula or a command when a cell begins with them (after any
    /// spaces), including their full-width forms, which some spreadsheets also accept.
    /// </summary>
    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\uFF1D', '\uFF0B', '\uFF0D', '\uFF20'];

    /// <summary>Control characters a cell must not start with: tab and line breaks can also open a formula.</summary>
    private static readonly char[] ControlStarts = ['\t', '\r', '\n'];

    /// <summary>One cell, escaped for formulas and quoted when it has to be.</summary>
    public static string Cell(string? value)
    {
        var text = value ?? "";
        if (NeedsApostrophe(text))
        {
            text = "'" + text;
        }

        return text.AsSpan().IndexOfAny(['"', ',', ';', '\r', '\n']) >= 0 || text.StartsWith(' ') || text.EndsWith(' ')
            ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : text;
    }

    /// <summary>One line: the cells joined by commas, ending in CRLF.</summary>
    public static string Row(params IEnumerable<string?> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return string.Join(',', cells.Select(Cell)) + "\r\n";
    }

    private static bool NeedsApostrophe(string text)
    {
        if (text.Length == 0)
        {
            return false;
        }

        if (Array.IndexOf(ControlStarts, text[0]) >= 0)
        {
            return true;
        }

        var first = text.TrimStart(' ');
        return first.Length > 0 && Array.IndexOf(FormulaStarts, first[0]) >= 0;
    }
}
