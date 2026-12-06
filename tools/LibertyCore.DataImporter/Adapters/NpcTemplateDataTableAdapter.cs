using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal NPC / creature DataTable JSON rows into npc_templates.
/// </summary>
public sealed class NpcTemplateDataTableAdapter : IDataTableAdapter<NpcTemplateEntity>
{
    public string DatasetName => "NpcTemplates";

    public bool MatchesFile(string filePath, string relativePath) =>
        (relativePath.Contains("npc", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("monster", StringComparison.OrdinalIgnoreCase) ||
         relativePath.Contains("character", StringComparison.OrdinalIgnoreCase)) &&
        !relativePath.Contains("spawn", StringComparison.OrdinalIgnoreCase) &&
        !relativePath.EndsWith(".umap.json", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "NpcTemplateId", "MonsterId", "MaxHp", "MoveSpeed", "IsHostile") &&
        !UnrealDataTableReader.HasAnyProperty(rows, "RelativeLocation", "SpawnLocation", "PosX");

    public NpcTemplateEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        int npcId = UnrealDataTableReader.ResolveIntId(
            row.RowKey,
            row.Properties,
            "NpcId", "NpcTemplateId", "MonsterId", "TemplateId", "Id", "ID");
        if (npcId <= 0)
        {
            return null;
        }

        string rowKey = string.IsNullOrWhiteSpace(row.RowKey) ? $"Npc_{npcId}" : row.RowKey;
        (string nameKey, string displayName) = UnrealDataTableReader.ResolveNamePair(
            row.Properties,
            rowKey,
            rowKey,
            resolveText,
            "DisplayName", "NpcName", "MonsterName", "UIName", "NpcUIName", "Name");

        bool isHostile = UnrealDataTableReader.TryGetProperty(row.Properties, out _, "IsHostile", "Hostile", "Aggressive")
            ? UnrealDataTableReader.GetBool(row.Properties, false, "IsHostile", "Hostile", "Aggressive")
            : !UnrealDataTableReader.GetBool(row.Properties, true, "IsFriendly", "Friendly");

        return new NpcTemplateEntity
        {
            NpcId = npcId,
            NameKey = nameKey,
            DisplayName = displayName,
            Level = Math.Max(1, UnrealDataTableReader.GetInt(row.Properties, 1, "Level", "NpcLevel", "BaseLevel")),
            MaxHp = Math.Max(1, UnrealDataTableReader.GetInt(row.Properties, 1000, "MaxHp", "MaxHealth", "BaseHp", "Hp", "Health")),
            MoveSpeed = Math.Max(0.0f, UnrealDataTableReader.GetFloat(row.Properties, 400.0f, "MoveSpeed", "RunSpeed", "WalkSpeed", "Speed")),
            IsHostile = isHostile,
            RawPropertiesJson = row.Properties.GetRawText()
        };
    }
}
