using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal quest/codex DataTable JSON rows (including tutorial quest 404244) into quest_templates.
/// </summary>
public sealed class QuestDataTableAdapter : IDataTableAdapter<QuestTemplateEntity>
{
    public string DatasetName => "Quests";

    public bool MatchesFile(string filePath, string relativePath) =>
        relativePath.Contains("quest", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("codex", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("contract", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "QuestId", "CodexId", "Objectives", "Stages", "Chapter");

    public QuestTemplateEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        int questId = UnrealDataTableReader.ResolveIntId(
            row.RowKey,
            row.Properties,
            "QuestId", "CodexId", "TemplateId", "Id", "ID");
        if (questId <= 0)
        {
            return null;
        }

        string rowKey = string.IsNullOrWhiteSpace(row.RowKey) ? $"Quest_{questId}" : row.RowKey;
        string titleFallback = questId == 404244 ? "Knocking on the Guild Base Gate..." : rowKey;
        (string nameKey, string displayName) = UnrealDataTableReader.ResolveNamePair(
            row.Properties,
            rowKey,
            titleFallback,
            resolveText,
            "Title", "TitleText", "CodexTitle", "QuestTitle", "DisplayName", "QuestName", "CodexName", "Name");

        string chapterFallback = questId == 404244 ? "Prologue" : "Codex";
        string chapter = UnrealDataTableReader.Truncate(
            UnrealDataTableReader.StripEnumPrefix(
                UnrealDataTableReader.GetString(row.Properties, chapterFallback, "Chapter", "QuestType", "Category", "Type", "CodexType")),
            128);

        return new QuestTemplateEntity
        {
            QuestId = questId,
            NameKey = nameKey,
            DisplayName = displayName,
            Chapter = chapter,
            ObjectivesJson = UnrealDataTableReader.GetJsonFragmentOrDefault(row.Properties, "[]", "Objectives", "Stages", "Steps", "Tasks"),
            RewardsJson = UnrealDataTableReader.GetJsonFragmentOrDefault(row.Properties, "[]", "Rewards", "RewardItems")
        };
    }
}
