using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Tuisyen.Api.Components;

namespace Tuisyen.Api.Tests;

/// <summary>
/// Field errors are tied to their fields (I20-9b): the field names itself by its label only, and a wrong field says
/// so (aria-invalid) and points at its messages (aria-describedby). What a screen reader gets for a wrong field is
/// checked in a real browser by e2e/tests/keyboard.spec.mjs.
/// </summary>
public sealed partial class FieldErrorsTests(ApiFixture app) : IClassFixture<ApiFixture>
{
    private static readonly Dictionary<string, string[]> Wrong = new(StringComparer.Ordinal)
    {
        ["name"] = ["Enter the name."],
        ["time"] = ["Ends before it starts.", "Shorter than 30 minutes."],
        ["empty"] = [],
    };

    [Fact]
    public void A_field_with_a_message_is_invalid_and_described_by_its_messages()
    {
        Assert.Equal("true", FieldAria.Invalid(Wrong, "name"));
        Assert.Equal("name-error", FieldAria.DescribedBy(Wrong, "name-error", "name"));
    }

    [Fact]
    public void A_field_without_messages_gets_neither_attribute()
    {
        Assert.Null(FieldAria.Invalid(Wrong, "level"));
        Assert.Null(FieldAria.DescribedBy(Wrong, "level-error", "level"));
        Assert.Null(FieldAria.Invalid(Wrong, "empty")); // an empty list is no problem
        Assert.Null(FieldAria.DescribedBy(Wrong, "empty-error", "empty"));
        Assert.Null(FieldAria.Invalid(null, "name"));
        Assert.Null(FieldAria.DescribedBy(null, "name-error", "name"));
        Assert.Null(FieldAria.Invalid(Wrong, "Name")); // keys are exact, like the API's problem keys
    }

    [Fact]
    public void Any_of_several_keys_counts()
    {
        Assert.Equal("true", FieldAria.Invalid(Wrong, "level", "time"));
        Assert.Equal("t-error", FieldAria.DescribedBy(Wrong, "t-error", "level", "time"));
    }

    [Fact]
    public async Task Errors_renders_every_message_inside_one_element_with_the_given_id()
    {
        var html = await RenderAsync<Errors>(new() { ["For"] = "time", ["Of"] = Wrong, ["Id"] = "class-time-error" });

        Assert.Equal(
            "<span class=\"fielderrors\" id=\"class-time-error\"><span class=\"fielderror\">Ends before it starts.</span>"
            + "<span class=\"fielderror\">Shorter than 30 minutes.</span></span>",
            Squash(html));
    }

    [Theory]
    [InlineData("level")]
    [InlineData("empty")]
    public async Task Errors_renders_nothing_for_a_field_without_messages(string key)
    {
        var html = await RenderAsync<Errors>(new() { ["For"] = key, ["Of"] = Wrong, ["Id"] = "x-error" });
        Assert.Equal("", Squash(html));
    }

    [Fact]
    public async Task Problems_renders_like_errors()
    {
        var check = new Tuisyen.Api.Classes.CheckResult(false, Wrong, []);
        var html = await RenderAsync<Problems>(new() { ["For"] = "name", ["Of"] = check, ["Id"] = "class-name-error" });

        Assert.Equal("<span class=\"fielderrors\" id=\"class-name-error\"><span class=\"fielderror\">Enter the name.</span></span>", Squash(html));
    }

    [Theory]
    [InlineData("/students", "student-name,student-level,student-guardian,guardian-name,guardian-phone")]
    [InlineData("/staff", "add-teacher,add-user-name,add-display-name,add-password")]
    [InlineData("/classes/new", "class-name,class-level,class-subject,class-teacher,class-room,class-seats")]
    public async Task Form_fields_are_named_by_a_label_for_them_and_nothing_else(string path, string fields)
    {
        await app.NewSetupAsync(); // the staff page has a teacher without a sign-in, so its add form shows
        using var res = await app.Client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var html = await res.Content.ReadAsStringAsync();

        foreach (var id in fields.Split(','))
        {
            var label = LabelFor().Matches(html).SingleOrDefault(m => m.Groups["id"].Value == id);
            Assert.True(label is not null, $"{path}: one <label for=\"{id}\">");
            Assert.DoesNotContain("<input", label.Groups["inner"].Value, StringComparison.Ordinal);
            Assert.DoesNotContain("<select", label.Groups["inner"].Value, StringComparison.Ordinal);
            Assert.DoesNotContain("fielderror", label.Groups["inner"].Value, StringComparison.Ordinal);
            Assert.Matches($"<(input|select) id=\"{id}\"", html);
        }

        Assert.DoesNotContain("aria-invalid", html, StringComparison.Ordinal); // nothing is wrong before saving
        Assert.DoesNotContain("aria-describedby", html, StringComparison.Ordinal);
    }

    private static string Squash(string html) => BetweenTags().Replace(html, "><").Trim();

    private static async Task<string> RenderAsync<T>(Dictionary<string, object?> parameters) where T : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters))).ToHtmlString());
    }

    [GeneratedRegex("<label for=\"(?<id>[^\"]+)\">(?<inner>.*?)</label>", RegexOptions.Singleline)]
    private static partial Regex LabelFor();

    [GeneratedRegex(@">\s+<")]
    private static partial Regex BetweenTags();
}
