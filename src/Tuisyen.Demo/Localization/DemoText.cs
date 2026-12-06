namespace Tuisyen.Demo.Localization;

/// <summary>
/// Marker for the words only the browser demo has (its banner, its own messages): DemoText.resx (English),
/// DemoText.ms.resx (Bahasa Melayu) and DemoText.zh-Hans.resx (Simplified Chinese). Everything the server also says
/// comes from the server's Text.resx (linked); DemoLocalizationTests checks keys and {n} placeholders in all three.
/// </summary>
public sealed class DemoText
{
    private DemoText()
    {
    }
}
