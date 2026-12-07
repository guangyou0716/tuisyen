namespace Tuisyen.Api.Components;

/// <summary>
/// Ties a form field to its error messages for screen readers: a field with a problem gets aria-invalid="true" and
/// aria-describedby pointing at the element that holds its messages (an Errors / Problems component given the same
/// id), so the label stays the field's name and the message is read as its description. Both return null when the
/// field is fine, and Blazor then leaves the attribute out. Shared with the browser demo (linked file).
/// </summary>
public static class FieldAria
{
    /// <summary>"true" when any of <paramref name="keys"/> has a message, otherwise null.</summary>
    public static string? Invalid(IEnumerable<KeyValuePair<string, string[]>>? problems, params string[] keys) =>
        Has(problems, keys) ? "true" : null;

    /// <summary><paramref name="errorId"/> when any of <paramref name="keys"/> has a message, otherwise null.</summary>
    public static string? DescribedBy(IEnumerable<KeyValuePair<string, string[]>>? problems, string errorId, params string[] keys) =>
        Has(problems, keys) ? errorId : null;

    private static bool Has(IEnumerable<KeyValuePair<string, string[]>>? problems, string[] keys) =>
        problems is not null && problems.Any(p => p.Value.Length > 0 && keys.Contains(p.Key, StringComparer.Ordinal));
}
