namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Resolves exported Unreal StringTable keys into localized English strings during import.
/// </summary>
public delegate string? LocalizationLookup(string? key);

/// <summary>
/// Maps a category of exported Unreal DataTable / StringTable / World JSON files into PostgreSQL template entities.
/// </summary>
public interface IDataTableAdapter<out TEntity>
{
    string DatasetName { get; }

    bool MatchesFile(string filePath, string relativePath);

    bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) => false;

    TEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText);
}
