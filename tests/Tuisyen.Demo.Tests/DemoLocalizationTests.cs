using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Tuisyen.Api.Localization;
using Tuisyen.Demo.Centre;
using Tuisyen.Demo.Localization;
using Tuisyen.Demo.Ui;

namespace Tuisyen.Demo.Tests;

/// <summary>
/// The browser demo in English, Bahasa Melayu and Simplified Chinese: its own DemoText.resx has every key in all three
/// languages with the same placeholders, every key the demo asks for exists (in DemoText or in the server's linked
/// Text.resx), the translated pages have no hard-coded English left, and dates follow the language in Malaysia time.
/// </summary>
public sealed partial class DemoLocalizationTests
{
    private static readonly ResourceManager DemoResources = new("Tuisyen.Demo.Localization.DemoText", typeof(DemoText).Assembly);
    private static readonly ResourceManager ServerResources = new("Tuisyen.Api.Localization.Text", typeof(Text).Assembly);

    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string DemoRoot = Path.Combine(RepoRoot, "src", "Tuisyen.Demo");

    /// <summary>Same text in every language on purpose.</summary>
    private static readonly HashSet<string> SameEverywhere = [];

    /// <summary>Demo files already speaking the visitor's language (I20-8c-1); the admin screens follow in 8c-2.</summary>
    private static readonly string[] TranslatedFiles =
    [
        "Layout/MainLayout.razor", "Pages/Login.razor", "Pages/Timetable.razor", "Pages/NotFound.razor", "Pages/Credits.razor",
        "Pages/Students.razor", "Pages/Roster.razor", "Pages/Attendance.razor", "Ui/CreditLine.razor", "Ui/FrontDeskOnly.razor",
        "Ui/Errors.razor", "Ui/FieldProblems.razor", "Centre/DemoCentre.cs", "Ui/Fmt.cs", "Ui/SignedIn.cs",
        "Pages/ClassForm.razor", "Pages/Manage.razor", "Pages/Staff.razor", "Centre/DemoAdmin.cs", "Pages/Parent.razor", "Centre/DemoParents.cs",
    ];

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

    private static Dictionary<string, string> Strings(ResourceManager resources, CultureInfo culture)
    {
        var set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}'");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static List<string> Placeholders(string s) =>
        [.. Placeholder().Matches(s).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal)];

    private static IEnumerable<string> DemoSources() =>
        Directory.EnumerateFiles(DemoRoot, "*.*", SearchOption.AllDirectories)
            .Where(p => p.EndsWith(".razor", StringComparison.Ordinal) || p.EndsWith(".cs", StringComparison.Ordinal))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>Runs <paramref name="body"/> with this thread's culture set to <paramref name="code"/>, then puts it back.</summary>
    private static T In<T>(string code, Func<T> body)
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
            return body();
        }
        finally
        {
            (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui);
        }
    }

    // ---------- resource files ----------

    [Theory]
    [InlineData(DemoCultures.Malay)]
    [InlineData(DemoCultures.Chinese)]
    public void Every_demo_key_is_translated_with_the_same_placeholders(string code)
    {
        var english = Strings(DemoResources, CultureInfo.InvariantCulture);
        var other = Strings(DemoResources, new CultureInfo(code));

        Assert.True(english.Count > 20, $"only {english.Count} English demo strings");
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

            if (code == DemoCultures.Chinese)
            {
                Assert.True(value.Any(c => c is >= '\u4e00' and <= '\u9fff'), $"zh-Hans {key} has no Chinese characters: '{value}'");
            }
        }
    }

    [Fact]
    public void Demo_keys_do_not_shadow_server_keys()
    {
        var server = Strings(ServerResources, CultureInfo.InvariantCulture).Keys.ToHashSet(StringComparer.Ordinal);
        var demo = Strings(DemoResources, CultureInfo.InvariantCulture).Keys;
        Assert.DoesNotContain(demo, server.Contains);
    }

    [Fact]
    public void Every_key_the_demo_asks_for_exists()
    {
        var server = Strings(ServerResources, CultureInfo.InvariantCulture);
        var demo = Strings(DemoResources, CultureInfo.InvariantCulture);
        var used = DemoSources()
            .SelectMany(p => KeyUse().Matches(File.ReadAllText(p)).Select(m => (File: Path.GetFileName(p), Table: m.Groups[1].Value, Key: m.Groups[2].Value)))
            .ToList();

        Assert.True(used.Count > 100, $"only {used.Count} look-ups found");
        Assert.Contains(used, u => u.Table == "D");
        Assert.All(used, u => Assert.True(
            u.Table == "L" ? server.ContainsKey(u.Key) : demo.ContainsKey(u.Key),
            $"{u.File}: {u.Table}[\"{u.Key}\"] is not in {(u.Table == "L" ? "Text.resx" : "DemoText.resx")}"));

        // And no demo key is left unused.
        var demoUsed = used.Where(u => u.Table == "D").Select(u => u.Key).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(demo.Keys, k => !demoUsed.Contains(k));
    }

    [Theory]
    [InlineData(DemoCultures.English, "Timetable", "Reset demo")]
    [InlineData(DemoCultures.Malay, "Jadual waktu", "Set semula demo")]
    [InlineData(DemoCultures.Chinese, "课表", "重置演示")]
    public void Both_tables_answer_in_the_current_language(string code, string timetable, string reset)
    {
        Assert.Equal(timetable, In(code, () => Words.L["Nav.Timetable"].Value));
        Assert.Equal(reset, In(code, () => Words.D["Banner.Reset"].Value));
        Assert.False(In(code, () => Words.D["Banner.Reset"].ResourceNotFound));
    }

    // ---------- no English left ----------

    [Fact]
    public void Translated_demo_pages_have_no_hard_coded_english_text()
    {
        var found = new List<string>();
        foreach (var file in TranslatedFiles)
        {
            var source = File.ReadAllText(Path.Combine(DemoRoot, file));
            if (file.EndsWith(".razor", StringComparison.Ordinal))
            {
                var markup = RazorComment().Replace(source.Contains("@code", StringComparison.Ordinal) ? source[..source.IndexOf("@code", StringComparison.Ordinal)] : source, "");
                markup = StripRazorExpressions(markup);
                foreach (Match m in TextNode().Matches(markup))
                {
                    var text = Entity().Replace(m.Groups[1].Value, " ").Trim();
                    if (!CodeChars().IsMatch(text) && Word().IsMatch(text) && text != "tuisyen")
                    {
                        found.Add($"{file}: text '{text}'");
                    }
                }

                found.AddRange(TextAttribute().Matches(markup).Where(m => Word().IsMatch(m.Groups[2].Value)).Select(m => $"{file}: {m.Value}"));
            }

            // English sentences in code (messages, labels); comments and exceptions for developers are fine.
            foreach (var line in source.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.Contains("Exception(", StringComparison.Ordinal)))
            {
                found.AddRange(EnglishLiteral().Matches(line).Select(m => $"{file}: literal {m.Value}"));
            }
        }

        Assert.Empty(found);
    }

    [Fact]
    public void The_no_english_check_would_notice_english()
    {
        var markup = StripRazorExpressions("<p class=\"sub\">@D[\"X\"] Week of @Fmt.T(t) <a aria-label=\"Next week\">@L[\"Y\", a.B(c)]</a></p>");
        Assert.Contains(TextNode().Matches(markup), m => m.Groups[1].Value.Contains("Week of", StringComparison.Ordinal));
        Assert.Contains(TextAttribute().Matches(markup), m => m.Groups[2].Value == "Next week");
        Assert.Matches(EnglishLiteral(), "message = $\"Added {name}.\";");
        Assert.DoesNotMatch(EnglishLiteral(), "var kind = \"seat taken\";");
    }

    /// <summary>Takes out @(...), @Name, @Name.Member(...)[...] so only literal markup text is left.</summary>
    private static string StripRazorExpressions(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        for (var i = 0; i < s.Length;)
        {
            if (s[i] == '@' && i + 1 < s.Length && (s[i + 1] == '(' || char.IsLetter(s[i + 1]) || s[i + 1] == '_'))
            {
                var j = i + 1;
                if (s[j] == '(')
                {
                    j = SkipGroup(s, j);
                }
                else
                {
                    while (j < s.Length)
                    {
                        if (char.IsLetterOrDigit(s[j]) || s[j] == '_')
                        {
                            j++;
                        }
                        else if (s[j] is '(' or '[')
                        {
                            j = SkipGroup(s, j);
                        }
                        else if (s[j] == '.' && j + 1 < s.Length && char.IsLetter(s[j + 1]))
                        {
                            j++;
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                sb.Append(' ');
                i = j;
            }
            else
            {
                sb.Append(s[i++]);
            }
        }

        return sb.ToString();
    }

    /// <summary>Index just after the bracket group starting at <paramref name="i"/> (quotes respected).</summary>
    private static int SkipGroup(string s, int i)
    {
        var closers = new Stack<char>();
        do
        {
            var c = s[i];
            if (c == '"')
            {
                for (i++; i < s.Length && s[i] != '"'; i++)
                {
                    if (s[i] == '\\')
                    {
                        i++;
                    }
                }
            }
            else if (c is '(' or '[')
            {
                closers.Push(c == '(' ? ')' : ']');
            }
            else if (closers.Count > 0 && c == closers.Peek())
            {
                closers.Pop();
            }

            i++;
        }
        while (i < s.Length && closers.Count > 0);
        return i;
    }

    // ---------- languages ----------

    [Theory]
    [InlineData("en", "en")]
    [InlineData("ms", "ms")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("fr", null)]
    [InlineData("EN", null)]
    [InlineData("zh-hans", null)]
    [InlineData("zh-Hant", null)]
    [InlineData("en-US", null)]
    [InlineData("", null)]
    [InlineData(" ms", null)]
    [InlineData("<script>", null)]
    [InlineData(null, null)]
    public void Only_our_three_codes_are_known(string? code, string? expected) => Assert.Equal(expected, DemoCultures.Known(code));

    [Fact]
    public void The_language_script_and_the_app_agree_on_the_key_and_the_codes()
    {
        var script = File.ReadAllText(Path.Combine(DemoRoot, "wwwroot", "js", "lang.js"));
        Assert.Contains($"localStorage.getItem('{DemoCultures.StorageKey}')", script, StringComparison.Ordinal);
        Assert.Contains("var known = [" + string.Join(", ", DemoCultures.All.Select(c => $"'{c.Code}'")) + "];", script, StringComparison.Ordinal);
        Assert.DoesNotContain("setItem", script, StringComparison.Ordinal); // only the switcher writes, after checking the code
        Assert.DoesNotContain("tuisyen-demo-v1", script, StringComparison.Ordinal);

        // The language lives beside the demo centre's data, never in it: switching keeps the made-up centre.
        var centre = File.ReadAllText(Path.Combine(DemoRoot, "Centre", "DemoCentre.cs"));
        Assert.Contains("StoreKey = \"tuisyen-demo-v1\"", centre, StringComparison.Ordinal);
        Assert.NotEqual("tuisyen-demo-v1", DemoCultures.StorageKey);

        var index = File.ReadAllText(Path.Combine(DemoRoot, "wwwroot", "index.html"));
        Assert.True(index.IndexOf("js/lang.js", StringComparison.Ordinal) < index.IndexOf("blazor.webassembly", StringComparison.Ordinal), "lang.js must run before Blazor starts");
    }

    [Fact]
    public void The_switcher_checks_the_code_before_storing_it()
    {
        var layout = File.ReadAllText(Path.Combine(DemoRoot, "Layout", "MainLayout.razor"));
        var choose = layout[layout.IndexOf("private void Choose", StringComparison.Ordinal)..];
        Assert.True(
            choose.IndexOf("DemoCultures.Known(code)", StringComparison.Ordinal) is >= 0 and var check
            && check < choose.IndexOf("localStorage.setItem", StringComparison.Ordinal),
            "Choose must check the code before writing localStorage");
    }

    // ---------- dates in the chosen language, Malaysia time ----------

    [Theory]
    [InlineData(DemoCultures.English, "Wed 13 Jan", "Wed 13 Jan 2027", "Wed 13 Jan, 08:30")]
    [InlineData(DemoCultures.Malay, "Rab 13 Jan", "Rab 13 Jan 2027", "Rab 13 Jan, 08:30")]
    [InlineData(DemoCultures.Chinese, "1月13日周三", "2027年1月13日周三", "1月13日周三 08:30")]
    public void Dates_follow_the_language_in_malaysia_time(string code, string dayDate, string full, string moment)
    {
        var day = new DateOnly(2027, 1, 13);
        Assert.Equal(dayDate, In(code, () => Fmt.DayDate(day)));
        Assert.Equal(full, In(code, () => Fmt.DayFullDate(day)));

        // 00:30 UTC on the 13th is 08:30 in Malaysia, whatever the visitor's own time zone.
        Assert.Equal(moment, In(code, () => Fmt.Moment(new DateTimeOffset(2027, 1, 13, 0, 30, 0, TimeSpan.Zero))));
        Assert.Equal(moment, In(code, () => Fmt.Moment(new DateTimeOffset(2027, 1, 12, 16, 30, 0, TimeSpan.FromHours(-8)))));
    }

    [Fact]
    public void Core_rule_messages_reach_the_demo_in_the_chosen_language()
    {
        var english = Tuisyen.Core.SlotRules.Check(new Tuisyen.Core.WeeklySlot(DayOfWeek.Monday, new TimeOnly(16, 0), new TimeOnly(15, 0))).ToList();
        Assert.NotEmpty(english);
        var malay = In(DemoCultures.Malay, () => CoreText.Localize(Words.L, english));
        var chinese = In(DemoCultures.Chinese, () => CoreText.Localize(Words.L, english));
        Assert.All(malay, m => Assert.DoesNotContain(m, english));
        Assert.All(chinese, m => Assert.Contains(m, c => c is >= '\u4e00' and <= '\u9fff'));
    }

    [Fact]
    public void Admin_rule_messages_follow_the_language_with_the_names_in_them()
    {
        var today = new DateOnly(2027, 1, 20);
        string[] Messages()
        {
            var s = Seed.Build(today);
            var ezra = s.Teachers.Single(t => t.Name == "Teacher Ezra (demo)");
            var admin = s.Accounts.Single(a => a.UserName == "admin");
            var lab = s.Rooms.Single(r => r.Name == "Science Lab");
            var add = DemoAdmin.CreateTeacherAccount(s, "a b", "", "short", 9999);
            var room = DemoAdmin.AddRoom(s, "", 0);
            return
            [
                DemoAdmin.SetTeacherActive(s, today, ezra.Id, active: false).Refusal!,
                DemoAdmin.SetRoomActive(s, today, lab.Id, active: false).Refusal!,
                DemoAdmin.AddRoom(s, "Room B", 10).Refusal!,
                DemoAdmin.SetAccountActive(s, admin.Id, admin.Id, false).Refusal!,
                DemoAdmin.RenameTeacher(s, 9999, "X").Refusal!,
                .. add.Problems.OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => p.Value),
                .. room.Problems.OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => p.Value),
            ];
        }

        var english = In(DemoCultures.English, Messages);
        Assert.Contains("Teacher Ezra (demo) still teaches 2 classes. Give them another teacher or end them first.", english);
        foreach (var code in new[] { DemoCultures.Malay, DemoCultures.Chinese })
        {
            var translated = In(code, Messages);
            Assert.Equal(english.Length, translated.Length);
            Assert.All(translated.Zip(english), p => Assert.NotEqual(p.Second, p.First));
            Assert.Contains("Teacher Ezra (demo)", translated[0], StringComparison.Ordinal);
            Assert.Contains("Science Lab", translated[1], StringComparison.Ordinal);
            if (code == DemoCultures.Chinese)
            {
                Assert.All(translated, m => Assert.Contains(m, c => c is >= '\u4e00' and <= '\u9fff'));
            }
        }
    }

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\b([LD])\[""([A-Za-z0-9.]+)""")]
    private static partial Regex KeyUse();

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@">([^<>]*)<")]
    private static partial Regex TextNode();

    [GeneratedRegex(@"\b(aria-label|placeholder|title)=""([^""]*)""")]
    private static partial Regex TextAttribute();

    [GeneratedRegex(@"&\w+;")]
    private static partial Regex Entity();

    [GeneratedRegex(@"[{};=]")]
    private static partial Regex CodeChars();

    [GeneratedRegex(@"[A-Za-z]{2,}")]
    private static partial Regex Word();

    /// <summary>A string literal that reads like an English sentence or label: "Added {name}.", "Not your class".</summary>
    [GeneratedRegex(@"\$?""[A-Z][a-z]+ [A-Za-z{][^""]*""")]
    private static partial Regex EnglishLiteral();
}
