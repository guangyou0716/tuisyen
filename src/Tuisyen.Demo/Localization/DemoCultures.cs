using System.Globalization;

namespace Tuisyen.Demo.Localization;

/// <summary>
/// The demo's languages, the same three as the server: English (default), Bahasa Melayu and Simplified Chinese.
/// There is no server and no cookie: wwwroot/js/lang.js picks the visitor's stored choice (localStorage
/// <see cref="StorageKey"/>) or else the browser's language before the app starts, and the switcher stores a new
/// choice and reloads the page (the demo centre's own saved data is a different key and is kept).
/// </summary>
public static class DemoCultures
{
    public const string English = "en";
    public const string Malay = "ms";
    public const string Chinese = "zh-Hans";

    /// <summary>localStorage key for the chosen language (the demo centre itself is saved under "tuisyen-demo-v1").</summary>
    public const string StorageKey = "tuisyen-demo-lang";

    /// <summary>Code, short label for the switcher and the language's own name.</summary>
    public static readonly IReadOnlyList<(string Code, string Short, string Name)> All =
    [
        (English, "EN", "English"),
        (Malay, "BM", "Bahasa Melayu"),
        (Chinese, "中文", "简体中文"),
    ];

    /// <summary>One of our codes exactly as written, else null (anything read back from the browser is checked here).</summary>
    public static string? Known(string? code) => All.Select(c => c.Code).FirstOrDefault(c => c == code);

    /// <summary>Makes <paramref name="code"/> (or English for anything unknown) the culture of the whole app.</summary>
    public static CultureInfo Apply(string? code)
    {
        var culture = CultureInfo.GetCultureInfo(Known(code) ?? English);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        return culture;
    }

    /// <summary>The current UI language's code ("en", "ms" or "zh-Hans").</summary>
    public static string Current()
    {
        for (var c = CultureInfo.CurrentUICulture; c.Name.Length > 0; c = c.Parent)
        {
            if (Known(c.Name) is { } code)
            {
                return code;
            }
        }

        return English;
    }
}
