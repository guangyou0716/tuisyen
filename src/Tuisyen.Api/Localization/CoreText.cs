using Microsoft.Extensions.Localization;
using Tuisyen.Core;

namespace Tuisyen.Api.Localization;

/// <summary>
/// Tuisyen.Core has no dependencies, so its rules answer in English. This turns each of those fixed sentences into
/// the current language; an unknown sentence is shown as it is (LocalizationTests checks that every Core message is
/// known here).
/// </summary>
public static class CoreText
{
    private static readonly (string English, Func<IStringLocalizer<Text>, string> Localized)[] Known =
    [
        ($"Use {AdminRules.UserNameMin} to {AdminRules.UserNameMax} characters.", l => l["Rule.UserNameLength", AdminRules.UserNameMin, AdminRules.UserNameMax]),
        ("Use only letters, digits, dots, dashes and underscores (no spaces).", l => l["Rule.UserNameChars"]),
        ("Start with a letter or a digit.", l => l["Rule.UserNameStart"]),
        ($"Use at least {SignInRules.PasswordMin} characters.", l => l["Rule.PasswordMin", SignInRules.PasswordMin]),
        ($"Use at most {SignInRules.PasswordMax} characters.", l => l["Rule.PasswordMax", SignInRules.PasswordMax]),
        ("The password cannot be the user name.", l => l["Rule.PasswordNotUserName"]),
    ];

    public static bool IsKnown(string message) => Known.Any(k => k.English == message);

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

        return message;
    }

    public static string[] Localize(IStringLocalizer<Text> localizer, IEnumerable<string> messages) =>
        [.. messages.Select(m => Localize(localizer, m))];
}
