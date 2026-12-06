using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal world NPC spawn / level-actor JSON rows into static_npc_spawns.
/// </summary>
public sealed class StaticNpcSpawnDataTableAdapter : IDataTableAdapter<StaticNpcSpawnEntity>
{
    public string DatasetName => "StaticNpcSpawns";

    public bool MatchesFile(string filePath, string relativePath) =>
        relativePath.Contains("npcspawn", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("npc_spawn", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("spawn", StringComparison.OrdinalIgnoreCase) ||
        relativePath.EndsWith(".umap.json", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "NpcSpawnId", "SpawnId") ||
        (UnrealDataTableReader.HasAnyProperty(rows, "NpcId", "NpcTemplateId") &&
         UnrealDataTableReader.HasAnyProperty(rows, "Location", "SpawnLocation", "Position", "RelativeLocation", "PosX"));

    public StaticNpcSpawnEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        long spawnId = UnrealDataTableReader.ResolveLongId(
            row.RowKey,
            row.Properties,
            "Id", "NpcSpawnId", "SpawnId", "ID");
        if (spawnId <= 0)
        {
            return null;
        }

        int npcId = UnrealDataTableReader.GetInt(row.Properties, unchecked((int)spawnId), "NpcId", "NpcTemplateId", "MonsterId", "TemplateId");
        int zoneId = UnrealDataTableReader.GetInt(row.Properties, 20212, "ZoneId", "MapId", "AreaId");
        (float x, float y, float z) = UnrealDataTableReader.GetVector3(
            row.Properties,
            "Location", "SpawnLocation", "Position", "Coordinates", "Pos", "RelativeLocation");

        int yaw = UnrealDataTableReader.GetInt(row.Properties, 0, "Yaw", "Heading", "RotationZ");
        if (yaw == 0 && UnrealDataTableReader.TryGetProperty(row.Properties, out var rotEl, "RelativeRotation", "Rotation") &&
            rotEl.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            float rotYaw = UnrealDataTableReader.GetFloat(rotEl, 0f, "Yaw", "Z");
            yaw = (int)MathF.Round(rotYaw);
        }

        return new StaticNpcSpawnEntity
        {
            Id = spawnId,
            ZoneId = zoneId,
            NpcId = npcId,
            PosX = x,
            PosY = y,
            PosZ = z,
            Yaw = yaw
        };
    }
}
