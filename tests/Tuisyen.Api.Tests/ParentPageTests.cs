using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Tuisyen.Api.Parents;
using Tuisyen.Core;
using static Tuisyen.Api.Tests.SessionKit;

namespace Tuisyen.Api.Tests;

/// <summary>
/// The public /parent page (static form, no sign-in) shows one child's summary for a valid code, once, in the
/// visitor's language, and never echoes the code; the Students page offers the front desk a code per student.
/// </summary>
public sealed partial class ParentPageTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static HttpClient Anonymous(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<HttpResponseMessage> PostCodeAsync(HttpClient c, string code, string language = "en")
    {
        using var get = new HttpRequestMessage(HttpMethod.Get, "/parent");
        get.Headers.AcceptLanguage.ParseAdd(language);
        using var page = await c.SendAsync(get);
        var token = AntiforgeryField().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
        var post = new HttpRequestMessage(HttpMethod.Post, "/parent")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["_handler"] = "parent-code",
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(token),
                ["Input.Code"] = code,
            }),
        };
        post.Headers.AcceptLanguage.ParseAdd(language);
        return await c.SendAsync(post);
    }

    [Fact]
    public async Task The_page_is_open_to_everyone_and_not_cached()
    {
        using var c = Anonymous(app.Factory);
        using var res = await c.GetAsync(new Uri("/parent", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("no-store", res.Headers.CacheControl?.ToString());
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("<h1 id=\"parent-h\">Parent view</h1>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"parent-code\"", html, StringComparison.Ordinal);
        Assert.Contains("autocomplete=\"off\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_valid_code_shows_the_child_once_and_is_not_echoed()
    {
        using var kit = await NewAsync(app);
        var monday = await kit.ClassAsync(DayOfWeek.Monday, 10);
        var child = await kit.EnrolledStudentAsync(monday.Id);
        var classmate = await kit.EnrolledStudentAsync(monday.Id);
        await kit.MarkOkAsync(monday.Id, Jan18, child.Id, AttendanceMark.Late);
        var issued = await kit.Kit.PostAsync<ParentCodeIssued>($"/api/students/{child.Id}/parent-codes", new ParentCodeInput(null));
        using var c = Anonymous(kit.Factory);

        using var res = await PostCodeAsync(c, issued.Code);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("no-store", res.Headers.CacheControl?.ToString());
        var html = WebUtility.HtmlDecode(await res.Content.ReadAsStringAsync());
        Assert.Contains(child.Name, html, StringComparison.Ordinal);
        Assert.Contains(monday.Name, html, StringComparison.Ordinal);
        Assert.Contains("Monday, ", html, StringComparison.Ordinal);
        Assert.Contains("Late", html, StringComparison.Ordinal);
        Assert.Contains("Coming sessions (next 14 days)", html, StringComparison.Ordinal);
        Assert.Contains("Mon 25 Jan", html, StringComparison.Ordinal);
        Assert.Contains("This code is now used.", html, StringComparison.Ordinal);
        Assert.DoesNotContain(classmate.Name, html, StringComparison.Ordinal);
        Assert.DoesNotContain(child.Guardian.Name, html, StringComparison.Ordinal);
        Assert.DoesNotContain(issued.Code, html, StringComparison.Ordinal);
        Assert.DoesNotContain(ParentCodes.Normalize(issued.Code)!, html, StringComparison.Ordinal);

        using var again = await PostCodeAsync(c, issued.Code);
        var second = WebUtility.HtmlDecode(await again.Content.ReadAsStringAsync());
        Assert.Contains("This code is not valid.", second, StringComparison.Ordinal);
        Assert.DoesNotContain(child.Name, second, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_code_gets_an_alert_tied_to_the_field_in_the_visitors_language()
    {
        using var c = Anonymous(app.Factory);
        using var res = await PostCodeAsync(c, "ZZZZ-ZZZZ-ZZZZ-ZZZY");
        var html = await res.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-invalid=\"true\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"parent-code-hint parent-code-error\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ZZZZ-ZZZZ-ZZZZ-ZZZY", html, StringComparison.Ordinal);

        using var bm = await PostCodeAsync(c, "nope", "ms-MY");
        Assert.Contains("Kod ini tidak sah.", WebUtility.HtmlDecode(await bm.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        using var zh = await PostCodeAsync(c, "nope", "zh-CN");
        var zhHtml = WebUtility.HtmlDecode(await zh.Content.ReadAsStringAsync());
        Assert.Contains("家长查看", zhHtml, StringComparison.Ordinal);
        Assert.Contains("此代码无效", zhHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_page_shares_the_wrong_code_limit()
    {
        using var kit = await NewAsync(app);
        using var factory = kit.Factory.WithWebHostBuilder(b => b.UseSetting("ParentCodes:FailuresPerClient", "2"));
        using var c = Anonymous(factory);
        for (var i = 0; i < 2; i++)
        {
            using var wrong = await PostCodeAsync(c, ParentCodes.NewCode());
            Assert.Contains("This code is not valid.", WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        }

        using var blocked = await PostCodeAsync(c, ParentCodes.NewCode());
        Assert.Contains("Too many wrong codes from this device", WebUtility.HtmlDecode(await blocked.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        Assert.True(blocked.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    [Fact]
    public async Task The_students_page_offers_a_parent_code_button_per_student()
    {
        using var kit = await NewAsync(app);
        var child = await kit.Kit.NewStudentAsync($"Code Kid {Guid.NewGuid():N}"[..16]);
        var html = WebUtility.HtmlDecode(await kit.Client.GetStringAsync(new Uri("/students", UriKind.Relative)));
        Assert.Contains("<th scope=\"col\">Parent view</th>", html, StringComparison.Ordinal);
        Assert.Contains($"id=\"code-btn-{child.Id}\"", html, StringComparison.Ordinal);
        Assert.Contains($"aria-label=\"Parent code for {child.Name}\"", html, StringComparison.Ordinal);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}
