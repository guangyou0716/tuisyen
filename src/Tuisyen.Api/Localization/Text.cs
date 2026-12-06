namespace Tuisyen.Api.Localization;

/// <summary>
/// Marker for the staff UI and message strings: Text.resx (English, the default), Text.ms.resx (Bahasa Melayu) and
/// Text.zh-Hans.resx (Simplified Chinese). Use it as <c>IStringLocalizer&lt;Text&gt;</c>. Every key and every {n}
/// placeholder must exist in all three files (LocalizationTests).
/// </summary>
public sealed class Text
{
    private Text()
    {
    }
}
