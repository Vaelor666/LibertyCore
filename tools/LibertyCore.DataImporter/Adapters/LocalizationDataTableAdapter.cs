using System.Security.Cryptography;
using System.Text;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal StringTable / Locres JSON entries into localization_strings.
/// </summary>
public sealed class LocalizationDataTableAdapter : IDataTableAdapter<LocalizationStringEntity>
{
    public string DatasetName => "LocalizationStrings";

    public bool MatchesFile(string filePath, string relativePath) =>
        relativePath.Contains("string", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("local", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("locres", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("text", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("i18n", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("en_us", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("en-us", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "EnText", "StringKey", "KeysToEntries", "StringTable");

    public LocalizationStringEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        if (row.DirectText is not null)
        {
            if (string.IsNullOrWhiteSpace(row.RowKey) || string.IsNullOrWhiteSpace(row.DirectText))
            {
                return null;
            }

            string directSafeKey = row.RowKey.Length <= 192 ? row.RowKey : TruncateWithDeterministicHash(row.RowKey, 192);
            return new LocalizationStringEntity
            {
                StringKey = directSafeKey,
                EnText = row.DirectText
            };
        }

        string key = UnrealDataTableReader.GetString(row.Properties, row.RowKey, "StringKey", "Key", "Id");
        string enText = UnrealDataTableReader.GetString(row.Properties, string.Empty, "EnText", "Text", "SourceString", "LocalizedString", "Value");

        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(enText))
        {
            return null;
        }

        string safeKey = key.Length <= 192 ? key : TruncateWithDeterministicHash(key, 192);
        return new LocalizationStringEntity
        {
            StringKey = safeKey,
            EnText = enText
        };
    }

    private static string TruncateWithDeterministicHash(string key, int maxLen)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        string suffix = "_" + Convert.ToHexString(hash.AsSpan(0, 8));
        return key[..(maxLen - suffix.Length)] + suffix;
    }
}
