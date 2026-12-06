using LibertyCore.Shared.Persistence;

namespace LibertyCore.DataImporter.Adapters;

/// <summary>
/// Maps exported Unreal safe-zone / resurrection / waypoint DataTable JSON rows into zone_safe_points.
/// </summary>
public sealed class SafePointDataTableAdapter : IDataTableAdapter<ZoneSafePointEntity>
{
    public string DatasetName => "SafePoints";

    public bool MatchesFile(string filePath, string relativePath) =>
        relativePath.Contains("safepoint", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("safe_point", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("safezone", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("respawn", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("resurrection", StringComparison.OrdinalIgnoreCase) ||
        relativePath.Contains("waypoint", StringComparison.OrdinalIgnoreCase);

    public bool MatchesSignature(IReadOnlyList<UnrealDataTableRow> rows) =>
        UnrealDataTableReader.HasAnyProperty(rows, "SafePointId", "WaypointId", "RespawnId", "IsDefaultSpawn", "IsDefaultRespawn");

    public ZoneSafePointEntity? MapRow(UnrealDataTableRow row, LocalizationLookup? resolveText)
    {
        int safePointId = UnrealDataTableReader.ResolveIntId(
            row.RowKey,
            row.Properties,
            "Id", "SafePointId", "WaypointId", "RespawnId", "ID");
        if (safePointId <= 0)
        {
            return null;
        }

        string rowKey = string.IsNullOrWhiteSpace(row.RowKey) ? $"SafePoint_{safePointId}" : row.RowKey;
        (_, string displayName) = UnrealDataTableReader.ResolveNamePair(
            row.Properties,
            rowKey,
            rowKey,
            resolveText,
            "DisplayName", "Name", "ZoneName");

        int zoneId = UnrealDataTableReader.GetInt(row.Properties, 20212, "ZoneId", "MapId", "AreaId");
        (float x, float y, float z) = UnrealDataTableReader.GetVector3(
            row.Properties,
            "Coordinates", "Location", "SpawnLocation", "Position", "SafePosition", "Pos", "RelativeLocation");

        return new ZoneSafePointEntity
        {
            Id = safePointId,
            ZoneId = zoneId,
            Name = UnrealDataTableReader.Truncate(displayName, 128),
            PosX = x,
            PosY = y,
            PosZ = z,
            Yaw = UnrealDataTableReader.GetInt(row.Properties, 0, "Yaw", "Heading", "RotationZ"),
            IsDefaultSpawn = UnrealDataTableReader.GetBool(row.Properties, false, "IsDefaultSpawn", "IsDefaultRespawn", "IsDefault", "Default")
        };
    }
}
