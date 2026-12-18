namespace EsbDemo.Web.Components.Pages.Tabs;

/// <summary>
/// Normalizes what the system tabs read from their edit boxes before they save it.
/// </summary>
internal static class TabFields
{
    /// <summary>
    /// Returns <see langword="null"/> for an empty or white-space edit box, so an optional field the user
    /// left blank is stored as "not set" (and shown with the tab's placeholder) rather than as an empty string.
    /// </summary>
    /// <param name="value">The edit box's text.</param>
    /// <returns><paramref name="value"/>, or <see langword="null"/> when it is blank.</returns>
    internal static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;



    /// <summary>
    /// Tells whether the user changed an edit box. A save writes only the fields that changed, so it never
    /// puts back a value another session has replaced since this tab loaded its list.
    /// </summary>
    /// <param name="value">The edit box's text.</param>
    /// <param name="original">The text the edit box started with.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> differs from <paramref name="original"/>.</returns>
    internal static bool IsEdited(string value, string original) =>
        !string.Equals(value, original, StringComparison.Ordinal);
}
