namespace LibertyCore.Shared.Persistence;

/// <summary>
/// Client StringTable / localization entry stored in localization_strings.
/// </summary>
public sealed class LocalizationStringEntity
{
    public string StringKey { get; set; } = string.Empty;

    public string EnText { get; set; } = string.Empty;
}
