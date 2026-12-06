using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Localization;

/// <summary>
/// Tuisyen.Core has no dependencies, so its rules answer in English. This turns each of those sentences into the
/// current language (fixed sentences by text, sentences with a weekday or dates by pattern, re-formatting the values);
/// an unknown sentence is shown as it is (LocalizationTests checks that every Core message is known here).
/// </summary>
public static partial class CoreText
{
    private static readonly (string English, Func<IStringLocalizer<Text>, string> Localized)[] Known =
    [
        ($"Use {AdminRules.UserNameMin} to {AdminRules.UserNameMax} characters.", l => l["Rule.UserNameLength", AdminRules.UserNameMin, AdminRules.UserNameMax]),
        ("Use only letters, digits, dots, dashes and underscores (no spaces).", l => l["Rule.UserNameChars"]),
        ("Start with a letter or a digit.", l => l["Rule.UserNameStart"]),
        ($"Use at least {SignInRules.PasswordMin} characters.", l => l["Rule.PasswordMin", SignInRules.PasswordMin]),
        ($"Use at most {SignInRules.PasswordMax} characters.", l => l["Rule.PasswordMax", SignInRules.PasswordMax]),
        ("The password cannot be the user name.", l => l["Rule.PasswordNotUserName"]),
        ("Day must be Monday to Sunday.", l => l["Rule.DayRange"]),
        ($"Times must be on a {SlotRules.GridMinutes}-minute mark (for example 16:00 or 16:05).", l => l["Rule.TimeGrid", SlotRules.GridMinutes]),
        ("The class must end after it starts.", l => l["Rule.EndAfterStart"]),
        (string.Create(CultureInfo.InvariantCulture, $"Classes must be between {SlotRules.Opens:HH\\:mm} and {SlotRules.Closes:HH\\:mm}."),
            l => l["Rule.OpeningHours", CentreFormat.Time(SlotRules.Opens), CentreFormat.Time(SlotRules.Closes)]),
        ($"A class must be {SlotRules.MinMinutes} to {SlotRules.MaxMinutes} minutes long.", l => l["Rule.Length", SlotRules.MinMinutes, SlotRules.MaxMinutes]),
        ("The end date cannot be before the start date.", l => l["Rule.EndBeforeStart"]),
    ];

    /// <summary>Core sentences that carry values (a weekday, dates): matched by pattern, values re-formatted.</summary>
    private static readonly (Regex Pattern, Func<IStringLocalizer<Text>, Match, string> Localized)[] Patterns =
    [
        (NeverMeets(), (l, m) => l["Rule.NeverMeets",
            CentreFormat.Weekday(Enum.Parse<DayOfWeek>(m.Groups[1].Value)),
            CentreFormat.Date(DateOnly.ParseExact(m.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
            CentreFormat.Date(DateOnly.ParseExact(m.Groups[3].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture))]),
    ];

    public static bool IsKnown(string message) => Known.Any(k => k.English == message) || Patterns.Any(p => p.Pattern.IsMatch(message));

    public static string Localize(IStringLocalizer<Text> localizer, string message)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        foreach (var (english, localized) in Known)
        {
            if (english == message)
            {
                return localized(localizer);
            }
        }

        foreach (var (pattern, localized) in Patterns)
        {
            if (pattern.Match(message) is { Success: true } match)
            {
                return localized(localizer, match);
            }
        }

        return message;
    }

    public static string[] Localize(IStringLocalizer<Text> localizer, IEnumerable<string> messages) =>
        [.. messages.Select(m => Localize(localizer, m))];

    [GeneratedRegex(@"^The class would never meet: there is no (Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday) between (\d{4}-\d{2}-\d{2}) and (\d{4}-\d{2}-\d{2})\.$")]
    private static partial Regex NeverMeets();
}
