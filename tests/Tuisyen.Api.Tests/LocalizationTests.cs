using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Resources;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Tuisyen.Api.Catalog;
using Tuisyen.Api.Classes;
using Tuisyen.Api.Localization;
using Tuisyen.Api.Staff;
using Tuisyen.Core;

namespace Tuisyen.Api.Tests;

/// <summary>
/// English, Bahasa Melayu and Simplified Chinese: every key in all three resource files with the same placeholders,
/// every key the code asks for exists, the culture cookie picks the language of the pages and of server messages.
/// </summary>
public sealed partial class LocalizationTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly ResourceManager Resources = new("Tuisyen.Api.Localization.Text", typeof(Text).Assembly);

    private static readonly string RepoRoot = FindRepoRoot();

    /// <summary>Same text in every language on purpose.</summary>
    private static readonly HashSet<string> SameEverywhere = ["Common.TitleSuffix", "Format.DayTime", "Format.DayDate", "Roster.StudentOption"];

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tuisyen.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Tuisyen.slnx not found above the test output folder.");
    }

    private static Dictionary<string, string> Strings(CultureInfo culture)
    {
        var set = Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}'");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static List<string> Placeholders(string s) =>
        [.. Placeholder().Matches(s).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(CentreCultures.Malay)]
    [InlineData(CentreCultures.Chinese)]
    public void Every_key_is_translated_with_the_same_placeholders(string code)
    {
        var english = Strings(CultureInfo.InvariantCulture);
        var other = Strings(new CultureInfo(code));

        Assert.True(english.Count > 100, $"only {english.Count} English strings");
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), other.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, en) in english)
        {
            var value = other[key];
            Assert.False(string.IsNullOrWhiteSpace(value), $"{code} {key} is empty");
            Assert.True(Placeholders(en).SequenceEqual(Placeholders(value)), $"{code} {key}: '{value}' has other placeholders than '{en}'");
            if (!SameEverywhere.Contains(key))
            {
                Assert.True(en != value, $"{code} {key} is still English: '{value}'");
            }

            if (code == CentreCultures.Chinese && !SameEverywhere.Contains(key))
            {
                Assert.True(value.Any(c => c is >= '\u4e00' and <= '\u9fff'), $"zh-Hans {key} has no Chinese characters: '{value}'");
            }
        }
    }

    [Fact]
    public void Every_key_the_code_asks_for_exists()
    {
        var keys = Strings(CultureInfo.InvariantCulture).Keys.ToHashSet();
        var src = Path.Combine(RepoRoot, "src", "Tuisyen.Api");
        var used = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => UsedKey().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)))
            .ToList();

        Assert.True(used.Count > 100, $"only {used.Count} keys found in the code");
        Assert.Empty(used.Where(u => !keys.Contains(u.Key)).Select(u => $"{u.File}: {u.Key}"));
    }

    [Fact]
    public void Every_core_rule_message_has_a_translation()
    {
        string[] all =
        [
            .. AdminRules.CheckUserName("ab"),
            .. AdminRules.CheckUserName("two words"),
            .. AdminRules.CheckUserName("-dash"),
            .. SignInRules.CheckPassword("short", "aina"),
            .. SignInRules.CheckPassword(new string('x', SignInRules.PasswordMax + 1), "aina"),
            .. SignInRules.CheckPassword("aina.teacher", "Aina.Teacher"),
        ];
        Assert.Equal(6, all.Distinct().Count());
        Assert.All(all, m => Assert.True(CoreText.IsKnown(m), $"no translation for '{m}'"));

        var localizer = app.Factory.Services.GetRequiredService<IStringLocalizer<Text>>();
        using (new UiCulture(CentreCultures.English))
        {
            Assert.Equal(all, CoreText.Localize(localizer, all)); // English is the rule's own text
        }

        using (new UiCulture(CentreCultures.Malay))
        {
            Assert.Equal("Gunakan 3 hingga 40 aksara.", CoreText.Localize(localizer, all[0]));
            Assert.Equal("Kata laluan tidak boleh sama dengan nama pengguna.", CoreText.Localize(localizer, all[5]));
        }

        using (new UiCulture(CentreCultures.Chinese))
        {
            Assert.Equal("请至少使用 10 个字符。", CoreText.Localize(localizer, all[3]));
            Assert.Equal("unknown text stays", CoreText.Localize(localizer, "unknown text stays"));
        }
    }

    [Fact]
    public void English_wrong_sign_in_text_is_unchanged()
    {
        var localizer = app.Factory.Services.GetRequiredService<IStringLocalizer<Text>>();
        using var _ = new UiCulture(CentreCultures.English);
        Assert.Equal(AuthEndpoints.WrongDetail, AuthEndpoints.Wrong(localizer));
    }

    [Theory]
    [InlineData(null, "en", "Staff sign-in", "User name")]
    [InlineData("c=ms|uic=ms", "ms", "Log masuk kakitangan", "Nama pengguna")]
    [InlineData("c=zh-Hans|uic=zh-Hans", "zh-Hans", "员工登录", "用户名")]
    [InlineData("c=fr|uic=fr", "en", "Staff sign-in", "User name")] // not offered: English
    public async Task The_culture_cookie_picks_the_sign_in_page_language(string? cookie, string lang, string heading, string label)
    {
        using var c = Anonymous();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/login");
        if (cookie is not null)
        {
            req.Headers.Add("Cookie", $".AspNetCore.Culture={Uri.EscapeDataString(cookie)}");
        }

        using var res = await c.SendAsync(req);
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains($"<html lang=\"{lang}\">", html, StringComparison.Ordinal);
        Assert.Contains($"<h1>{heading}</h1>", html, StringComparison.Ordinal);
        Assert.Contains(label, html, StringComparison.Ordinal);
        Assert.Matches($"value=\"{Regex.Escape(lang)}\"[^>]*aria-current=\"true\"", html);
        Assert.Single(Regex.Matches(html, "class=\"lang active\""));
    }

    [Theory]
    [InlineData("ms-MY,ms;q=0.9,en;q=0.8", "ms")]
    [InlineData("zh-CN,zh;q=0.9", "zh-Hans")]
    [InlineData("zh-MY", "zh-Hans")]
    [InlineData("zh", "zh-Hans")]
    [InlineData("zh-TW", "en")] // Traditional Chinese is not offered
    [InlineData("zh-TW,zh;q=0.9", "zh-Hans")] // ... but a plain "zh" fallback gets Simplified
    [InlineData("ta-MY,en;q=0.5,ms;q=0.8", "ms")]
    [InlineData("ta-MY", "en")]
    public async Task Without_a_choice_the_browser_language_decides(string acceptLanguage, string lang)
    {
        using var c = Anonymous();
        using var req = new HttpRequestMessage(HttpMethod.Get, "/login");
        req.Headers.Add("Accept-Language", acceptLanguage);
        using var res = await c.SendAsync(req);

        Assert.Contains($"<html lang=\"{lang}\">", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_switcher_stores_the_choice_and_goes_back_to_local_pages_only()
    {
        using var c = Anonymous();
        var page = await c.GetStringAsync(new Uri("/login?returnUrl=%2Fmanage", UriKind.Relative));
        var token = WebUtility.HtmlDecode(AntiforgeryField().Match(page).Groups[1].Value);
        Assert.Contains("name=\"returnUrl\" value=\"/login?returnUrl=%2Fmanage\"", page, StringComparison.Ordinal);

        async Task<HttpResponseMessage> SwitchAsync(string culture, string returnUrl, bool withToken = true)
        {
            var fields = new Dictionary<string, string> { ["culture"] = culture, ["returnUrl"] = returnUrl };
            if (withToken)
            {
                fields["__RequestVerificationToken"] = token;
            }

            using var form = new FormUrlEncodedContent(fields);
            return await c.PostAsync(new Uri("/culture", UriKind.Relative), form);
        }

        using (var noToken = await SwitchAsync("ms", "/", withToken: false))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode); // a cross-site form cannot switch it
            Assert.False(noToken.Headers.Contains("Set-Cookie"));
        }

        using (var unknown = await SwitchAsync("fr", "/"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }

        using (var json = new HttpRequestMessage(HttpMethod.Post, "/culture") { Content = JsonContent.Create(new { culture = "ms" }) })
        {
            json.Headers.Add(StaffAuthSetup.CsrfHeader, token);
            using var res = await c.SendAsync(json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode); // only the form, not a 500
        }

        using (var ok = await SwitchAsync("zh-Hans", "/login?returnUrl=%2Fmanage"))
        {
            Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);
            Assert.Equal("/login?returnUrl=%2Fmanage", ok.Headers.Location!.OriginalString);
            var cookie = Assert.Single(ok.Headers.GetValues("Set-Cookie"));
            Assert.StartsWith(".AspNetCore.Culture=c%3Dzh-Hans%7Cuic%3Dzh-Hans;", cookie, StringComparison.Ordinal);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("<h1>员工登录</h1>", WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/login", UriKind.Relative))), StringComparison.Ordinal);

        foreach (var evil in new[] { "//evil.example/x", "https://evil.example/", "/\\evil.example", "/\t/evil.example", "" })
        {
            using var res = await SwitchAsync("ms", evil);
            Assert.Equal(HttpStatusCode.Redirect, res.StatusCode);
            Assert.Equal("/", res.Headers.Location!.OriginalString);
        }
    }

    [Fact]
    public async Task Signed_in_pages_follow_the_switch_with_culture_dates()
    {
        var s = await app.NewSetupAsync();
        await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Wednesday, "16:00", "17:30", name: "Form 4 Physics zh test"));
        using var c = await app.AdminClientAsync(app.Factory);

        await SwitchAsync(c, CentreCultures.Chinese);
        var zh = WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/?week=2027-01-13&day=Wednesday", UriKind.Relative)));
        Assert.Contains("<h1>课表</h1>", zh, StringComparison.Ordinal);
        Assert.Contains("2027年1月11日起的一周", zh, StringComparison.Ordinal);
        Assert.Contains("<span class=\"dname\">周三</span>", zh, StringComparison.Ordinal);
        Assert.Contains("<span class=\"ddate\">1月13日</span>", zh, StringComparison.Ordinal);
        Assert.Contains(">老师与教室</a>", zh, StringComparison.Ordinal);
        Assert.Contains("16:00–17:30", zh, StringComparison.Ordinal); // times stay 24-hour
        Assert.Contains("Form 4 Physics zh test", zh, StringComparison.Ordinal); // data is never translated

        await SwitchAsync(c, CentreCultures.Malay);
        var ms = WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/?week=2027-01-13&day=Wednesday", UriKind.Relative)));
        Assert.Contains("<h1>Jadual waktu</h1>", ms, StringComparison.Ordinal);
        Assert.Contains("Minggu 11 Jan 2027", ms, StringComparison.Ordinal);
        Assert.Contains("<span class=\"dname\">Rab</span>", ms, StringComparison.Ordinal);
        Assert.Contains("<h1>Guru dan bilik</h1>", WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/manage", UriKind.Relative))), StringComparison.Ordinal);
        Assert.Contains("<h1>Akaun kakitangan</h1>", WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/staff", UriKind.Relative))), StringComparison.Ordinal);
        Assert.Contains("Tiada kelas pada Ahad 8 Jun.", WebUtility.HtmlDecode(await c.GetStringAsync(new Uri("/?week=2031-06-02&day=Sunday", UriKind.Relative))), StringComparison.Ordinal);

        await SwitchAsync(c, CentreCultures.English);
        Assert.Contains("Week of 11 Jan 2027", await c.GetStringAsync(new Uri("/?week=2027-01-13&day=Wednesday", UriKind.Relative)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Server_messages_come_in_the_callers_language()
    {
        var s = await app.NewSetupAsync();
        await app.PostAsync<ClassView>("/api/classes", s.Class(DayOfWeek.Friday, "16:00", "17:00", name: "Still running class"));

        // API answers follow Accept-Language (or the cookie) too.
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/teachers") { Content = JsonContent.Create(new NameInput(" ")) })
        {
            req.Headers.Add("Accept-Language", "ms");
            using var res = await app.Client.SendAsync(req);
            var problem = await res.Content.ReadFromJsonAsync<ValidationProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal(["Berikan nama sepanjang 1 hingga 80 aksara."], problem!.Errors["name"]);
        }

        using (var req = new HttpRequestMessage(HttpMethod.Post, $"/api/teachers/{s.TeacherId}/retire"))
        {
            req.Headers.Add("Accept-Language", "zh-CN");
            using var res = await app.Client.SendAsync(req);
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>(ApiFixture.Json);
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.EndsWith("仍在教 1 个班级。请先为这些班级换老师，或先结束这些班级。", problem!.Detail, StringComparison.Ordinal);
        }

        // The admin screens call the services in the page's language.
        await using var scope = app.Factory.Services.CreateAsyncScope();
        using (new UiCulture(CentreCultures.Malay))
        {
            var staff = scope.ServiceProvider.GetRequiredService<StaffAdmin>();
            var o = Assert.IsType<StaffOutcome.Invalid>(await staff.CreateTeacherAccountAsync(new NewTeacherAccountInput("x", "", "short", 0), default));
            Assert.Equal(["Gunakan 3 hingga 40 aksara."], o.Problems["userName"]);
            Assert.Equal(["Berikan nama yang dilihat kakitangan, 1 hingga 80 aksara."], o.Problems["displayName"]);
            Assert.Equal(["Gunakan sekurang-kurangnya 10 aksara."], o.Problems["password"]);
            Assert.Equal(["Pilih guru daripada senarai."], o.Problems["teacherId"]);
        }

        using (new UiCulture(CentreCultures.Chinese))
        {
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogAdmin>();
            var o = Assert.IsType<CatalogOutcome.StillScheduled>(await catalog.SetRoomActiveAsync(s.RoomId, false, default));
            Assert.StartsWith("仍有 1 个班级在 Room ", o.Detail, StringComparison.Ordinal);
        }
    }

    private static async Task SwitchAsync(HttpClient c, string culture)
    {
        var token = c.DefaultRequestHeaders.GetValues(StaffAuthSetup.CsrfHeader).Single(); // same token works as the form field
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["culture"] = culture,
            ["returnUrl"] = "/",
        });
        using var res = await c.PostAsync(new Uri("/culture", UriKind.Relative), form);
        Assert.True(res.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.OK, $"switch to {culture}: {(int)res.StatusCode}");
    }

    private HttpClient Anonymous() => app.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\b(?:L|l|text)\[""([A-Za-z]+\.[A-Za-z.]+)""")]
    private static partial Regex UsedKey();

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();

    /// <summary>Sets the UI culture for one block (it flows with this test's async calls only).</summary>
    internal sealed class UiCulture : IDisposable
    {
        private readonly CultureInfo _ui = CultureInfo.CurrentUICulture;
        private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

        public UiCulture(string code) => CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = new CultureInfo(code);

        public void Dispose() => (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (_ui, _culture);
    }
}
