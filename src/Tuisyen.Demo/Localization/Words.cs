using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tuisyen.Api.Localization;

namespace Tuisyen.Demo.Localization;

/// <summary>
/// The demo's two string tables: <see cref="L"/> = the server's words (Text.resx, linked), <see cref="D"/> = the
/// demo's own (DemoText.resx). Static so the plain C# rules (DemoCentre, DemoAdmin) and the pages share them; each
/// look-up uses the current UI culture, which <see cref="DemoCultures.Apply"/> sets once at start-up.
/// </summary>
public static class Words
{
    private static readonly ResourceManagerStringLocalizerFactory Factory =
        new(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);

    public static IStringLocalizer<Text> L { get; } = new StringLocalizer<Text>(Factory);

    public static IStringLocalizer<DemoText> D { get; } = new StringLocalizer<DemoText>(Factory);
}
