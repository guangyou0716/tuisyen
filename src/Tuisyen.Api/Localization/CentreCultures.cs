using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Localization;

namespace Tuisyen.Api.Localization;

/// <summary>
/// The staff UI's languages: English (default), Bahasa Melayu and Simplified Chinese. The choice is kept in the
/// standard ASP.NET Core culture cookie; without it the browser's Accept-Language decides (<see cref="FromBrowser"/>),
/// and anything else gets English. Times stay Malaysia time (<see cref="CentreClock"/>); only the
/// words and date patterns change.
/// </summary>
public static class CentreCultures
{
    public const string English = "en";
    public const string Malay = "ms";
    public const string Chinese = "zh-Hans";

    /// <summary>Code, short label for the switcher and the language's own name.</summary>
    public static readonly IReadOnlyList<(string Code, string Short, string Name)> All =
    [
        (English, "EN", "English"),
        (Malay, "BM", "Bahasa Melayu"),
        (Chinese, "中文", "简体中文"),
    ];

    public static RequestLocalizationOptions Options()
    {
        var codes = All.Select(c => c.Code).ToArray();
        var options = new RequestLocalizationOptions()
            .SetDefaultCulture(English)
            .AddSupportedCultures(codes)
            .AddSupportedUICultures(codes);
        options.RequestCultureProviders =
        [
            new CookieRequestCultureProvider(),
            new CustomRequestCultureProvider(ctx => Task.FromResult(FromBrowser(ctx.Request.Headers.AcceptLanguage.ToString()) is { } code
                ? new ProviderCultureResult(code)
                : null)),
        ];
        return options;
    }

    /// <summary>
    /// The first of our languages in an Accept-Language header, by quality: any English is "en", any Malay "ms", and
    /// Chinese is "zh-Hans" unless it asks for Traditional script (zh-Hant, zh-TW, zh-HK, zh-MO). Malaysian browsers
    /// often send zh-MY or a plain zh, which the standard provider would not match. Null: none of ours.
    /// </summary>
    public static string? FromBrowser(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage)
            || !Microsoft.Net.Http.Headers.StringWithQualityHeaderValue.TryParseList(acceptLanguage.Split(','), out var tags))
        {
            return null;
        }

        foreach (var tag in tags.Where(t => t.Quality is not 0).OrderByDescending(t => t.Quality ?? 1))
        {
            var parts = tag.Value.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries);
            var language = parts.FirstOrDefault()?.ToUpperInvariant();
            switch (language)
            {
                case "EN":
                    return English;
                case "MS":
                    return Malay;
                case "ZH" when !parts.Skip(1).Any(p => p.ToUpperInvariant() is "HANT" or "TW" or "HK" or "MO"):
                    return Chinese;
            }
        }

        return null;
    }

    /// <summary>
    /// POST /culture from the language switcher (a plain form with the antiforgery field): stores the choice for a
    /// year and goes back to the page it came from (local paths only).
    /// </summary>
    public static IEndpointRouteBuilder MapCultureEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost("/culture", async (HttpContext ctx, IAntiforgery antiforgery, TimeProvider clock) =>
        {
            if (!await antiforgery.IsRequestValidAsync(ctx))
            {
                return Results.BadRequest();
            }

            if (!ctx.Request.HasFormContentType)
            {
                return Results.BadRequest();
            }

            var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
            var code = All.Select(c => c.Code).FirstOrDefault(c => c == form["culture"]);
            if (code is null)
            {
                return Results.BadRequest();
            }

            ctx.Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(code)),
                new CookieOptions
                {
                    Expires = clock.GetUtcNow().AddYears(1),
                    HttpOnly = true,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Path = "/",
                });
            return Results.LocalRedirect(LocalOrHome(form["returnUrl"]));
        }).AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    /// <summary>A local path such as "/manage" or "/login?returnUrl=%2F"; anything else (other hosts, "//", "\", control characters) is "/".</summary>
    public static string LocalOrHome(string? url) =>
        string.IsNullOrEmpty(url) || url[0] != '/' || url.StartsWith("//", StringComparison.Ordinal)
        || url.Contains('\\', StringComparison.Ordinal) || url.Any(char.IsControl)
            ? "/"
            : url;

    /// <summary>The current UI language's code as used by the switcher ("en", "ms" or "zh-Hans").</summary>
    public static string Current()
    {
        for (var c = CultureInfo.CurrentUICulture; c.Name.Length > 0; c = c.Parent)
        {
            if (All.Any(a => a.Code == c.Name))
            {
                return c.Name;
            }
        }

        return English;
    }
}
