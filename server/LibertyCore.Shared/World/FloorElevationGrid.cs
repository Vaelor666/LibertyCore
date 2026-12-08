using System.Text.Json;
using LibertyCore.Shared.Persistence;

namespace LibertyCore.World.Simulation;

/// <summary>
/// Walkable floor elevation (<c>Z</c>) and corridor boundary lookup grid loaded from embedded
/// <c>LibertyCore.Data.nav_zone_20212.json</c> (with optional dev-mode disk override).
/// Clamps player dashes and NPC spawns, patrols, chases, and evade paths onto walkable geometry.
/// </summary>
public sealed class FloorElevationGrid
{
    public readonly record struct FloorCell(float X, float Y, float Z);

    private readonly Dictionary<uint, FloorCell[]> _zones = [];

    public int TotalCellCount => _zones.Values.Sum(v => v.Length);

    public bool HasZone(uint zoneId) =>
        _zones.TryGetValue(zoneId, out FloorCell[]? cells) && cells.Length > 0;

    public static FloorElevationGrid LoadFromCatalogOrDisk(IGameDataRepository? repository, string? explicitPath = null)
    {
        Stream? catalogStream = repository?.OpenNavGridStream();
        if (catalogStream is not null)
        {
            return LoadFromStream(catalogStream);
        }

        return LoadFromDisk(explicitPath);
    }

    public static FloorElevationGrid LoadFromStream(Stream? stream)
    {
        var grid = new FloorElevationGrid();
        if (stream is null)
        {
            return grid;
        }

        try
        {
            using Stream fs = stream;
            using JsonDocument doc = JsonDocument.Parse(fs);
            JsonElement root = doc.RootElement;

            // 1. Legacy/native map format: { "zones": { "20202": [ { "x": ..., "y": ..., "z": ... } ], "20212": [...] } }
            if (root.TryGetProperty("zones", out JsonElement zonesEl) &&
                zonesEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty zoneProp in zonesEl.EnumerateObject())
                {
                    if (!uint.TryParse(zoneProp.Name, out uint zoneId) ||
                        zoneProp.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    List<FloorCell> cells = [];
                    foreach (JsonElement item in zoneProp.Value.EnumerateArray())
                    {
                        if (TryReadCell(item, out FloorCell cell))
                        {
                            cells.Add(cell);
                        }
                    }

                    if (cells.Count > 0)
                    {
                        grid._zones[zoneId] = [.. cells];
                    }
                }
            }

            // 2. Table envelope fallback: { "table": "nav_zone_20212", "records": [ { "zone_id": 20212, "pos_x": ..., "pos_y": ..., "pos_z": ... } ] }
            if (grid._zones.Count == 0 &&
                root.TryGetProperty("records", out JsonElement recordsEl) &&
                recordsEl.ValueKind == JsonValueKind.Array)
            {
                var grouped = new Dictionary<uint, List<FloorCell>>();
                foreach (JsonElement item in recordsEl.EnumerateArray())
                {
                    if (!TryReadCell(item, out FloorCell cell))
                    {
                        continue;
                    }

                    uint zoneId = 20212u;
                    if ((item.TryGetProperty("zone_id", out JsonElement zIdEl) || item.TryGetProperty("zoneId", out zIdEl)) &&
                        zIdEl.ValueKind == JsonValueKind.Number &&
                        zIdEl.TryGetUInt32(out uint parsedZone) &&
                        parsedZone > 0)
                    {
                        zoneId = parsedZone;
                    }

                    if (!grouped.TryGetValue(zoneId, out List<FloorCell>? list))
                    {
                        list = [];
                        grouped[zoneId] = list;
                    }

                    list.Add(cell);
                }

                foreach ((uint zid, List<FloorCell> cells) in grouped)
                {
                    if (cells.Count > 0)
                    {
                        grid._zones[zid] = [.. cells];
                    }
                }
            }
        }
        catch (Exception)
        {
            // Keep empty grid so callers fall back cleanly to spawn-based IDW.
        }

        return grid;
    }

private static bool TryReadCell(JsonElement item, out FloorCell cell)
    {
        cell = default;
        if (item.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        float x = 0.0f;
        float y = 0.0f;
        float z = 0.0f;

        bool hasX = (item.TryGetProperty("x", out JsonElement xEl) || item.TryGetProperty("pos_x", out xEl)) && xEl.TryGetSingle(out x);
        bool hasY = (item.TryGetProperty("y", out JsonElement yEl) || item.TryGetProperty("pos_y", out yEl)) && yEl.TryGetSingle(out y);
        bool hasZ = (item.TryGetProperty("z", out JsonElement zEl) || item.TryGetProperty("pos_z", out zEl)) && zEl.TryGetSingle(out z);
        if (!hasX || !hasY || !hasZ)
        {
            return false;
        }

        cell = new FloorCell(x, y, z);
        return true;
    }

    public static FloorElevationGrid LoadFromDisk(string? explicitPath = null)
    {
        Stream? stream = null;
        string? resolvedPath = ResolveNavFilePath(explicitPath);
        if (resolvedPath is not null && File.Exists(resolvedPath))
        {
            stream = File.OpenRead(resolvedPath);
        }
        else
        {
            stream = typeof(FloorElevationGrid).Assembly.GetManifestResourceStream("LibertyCore.Data.nav_zone_20212.json");
        }

        return LoadFromStream(stream);
    }

    public bool TryResolveFloorZ(uint zoneId, float x, float y, out float resolvedZ)
    {
        if (!_zones.TryGetValue(zoneId, out FloorCell[]? cells) || cells.Length == 0)
        {
            resolvedZ = 0.0f;
            return false;
        }

        const float MaxIdwDistSq = 1200.0f * 1200.0f;
        const float MaxNearestDistSq = 2500.0f * 2500.0f;

        double weightedZ = 0.0;
        double weightSum = 0.0;
        float nearestDistSq = float.MaxValue;
        float nearestZ = 0.0f;

        for (int i = 0; i < cells.Length; i++)
        {
            FloorCell c = cells[i];
            float dx = c.X - x;
            float dy = c.Y - y;
            float distSq = (dx * dx) + (dy * dy);

            if (distSq < nearestDistSq)
            {
                nearestDistSq = distSq;
                nearestZ = c.Z;
            }

            if (distSq <= MaxIdwDistSq)
            {
                double w = 1.0 / (distSq + 2500.0);
                weightedZ += c.Z * w;
                weightSum += w;
            }
        }

        if (weightSum > 0.0)
        {
            resolvedZ = (float)(weightedZ / weightSum);
            return true;
        }

        if (nearestDistSq <= MaxNearestDistSq)
        {
            resolvedZ = nearestZ;
            return true;
        }

        resolvedZ = 0.0f;
        return false;
    }

    /// <summary>
    /// Ray-marches a movement segment from <paramref name="startX"/>/<paramref name="startY"/> toward
    /// <paramref name="rawDestX"/>/<paramref name="rawDestY"/> and stops at the last step whose
    /// horizontal distance to a walkable floor node is within <paramref name="maxNodeDistCm"/>,
    /// preventing cave wall / out-of-bounds clips.
    /// </summary>
    public bool TryClampDashPath(
        uint zoneId,
        float startX,
        float startY,
        float startZ,
        float rawDestX,
        float rawDestY,
        float maxNodeDistCm,
        out float clampedX,
        out float clampedY,
        out float clampedZ)
    {
        clampedX = startX;
        clampedY = startY;
        clampedZ = startZ;

        if (!_zones.TryGetValue(zoneId, out FloorCell[]? cells) || cells.Length == 0)
        {
            return false;
        }

        float dx = rawDestX - startX;
        float dy = rawDestY - startY;
        float totalDist = MathF.Sqrt((dx * dx) + (dy * dy));
        if (totalDist < 1.0f)
        {
            if (TryFindNearestCell(cells, startX, startY, maxNodeDistCm * maxNodeDistCm, out float startFloorZ))
            {
                clampedZ = startFloorZ;
                return true;
            }

            return false;
        }

        const float StepCm = 60.0f;
        int steps = Math.Clamp((int)MathF.Ceiling(totalDist / StepCm), 1, 32);
        float maxDistSq = maxNodeDistCm * maxNodeDistCm;
        bool anyValid = false;

        for (int s = 1; s <= steps; s++)
        {
            float t = (float)s / steps;
            float sampleX = startX + (dx * t);
            float sampleY = startY + (dy * t);
            if (!TryFindNearestCell(cells, sampleX, sampleY, maxDistSq, out float sampleZ))
            {
                break;
            }

            if (MathF.Abs(sampleZ - clampedZ) > 250.0f)
            {
                break;
            }

            clampedX = sampleX;
            clampedY = sampleY;
            clampedZ = sampleZ;
            anyValid = true;
        }

        return anyValid;
    }

    private static bool TryFindNearestCell(FloorCell[] cells, float x, float y, float maxDistSq, out float floorZ)
    {
        float bestDistSq = float.MaxValue;
        float bestZ = 0.0f;
        for (int i = 0; i < cells.Length; i++)
        {
            FloorCell c = cells[i];
            float ddx = c.X - x;
            float ddy = c.Y - y;
            float dSq = (ddx * ddx) + (ddy * ddy);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestZ = c.Z;
            }
        }

        if (bestDistSq <= maxDistSq)
        {
            floorZ = bestZ;
            return true;
        }

        floorZ = 0.0f;
        return false;
    }

    private static string? ResolveNavFilePath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return explicitPath;
        }

        string[] roots = [Directory.GetCurrentDirectory(), AppContext.BaseDirectory];
        foreach (string start in roots)
        {
            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 7 && dir is not null; depth++, dir = dir.Parent)
            {
                string toolsNav = Path.Combine(dir.FullName, "tools", "data", "nav_zone_20212.json");
                if (File.Exists(toolsNav))
                {
                    return toolsNav;
                }

                string candidate = Path.Combine(dir.FullName, "data", "nav", "zone_20212_floor.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}