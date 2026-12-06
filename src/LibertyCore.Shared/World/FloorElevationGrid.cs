using System.Text.Json;

namespace LibertyCore.World.Simulation;

/// <summary>
/// Walkable floor elevation (<c>Z</c>) lookup grid extracted from live retail captures
/// (<c>data/nav/zone_20212_floor.json</c>) and PostgreSQL <c>static_npc_spawns</c>.
/// Clamps NPC spawns, chases, and evade paths cleanly onto cave/terrain geometry.
/// </summary>
public sealed class FloorElevationGrid
{
    public readonly record struct FloorCell(float X, float Y, float Z);

    private readonly Dictionary<uint, FloorCell[]> _zones = [];

    public int TotalCellCount => _zones.Values.Sum(v => v.Length);

    public static FloorElevationGrid LoadFromDisk(string? explicitPath = null)
    {
        var grid = new FloorElevationGrid();
        string? resolvedPath = ResolveNavFilePath(explicitPath);
        if (resolvedPath is null || !File.Exists(resolvedPath))
        {
            return grid;
        }

        try
        {
            using FileStream fs = File.OpenRead(resolvedPath);
            using JsonDocument doc = JsonDocument.Parse(fs);
            if (!doc.RootElement.TryGetProperty("zones", out JsonElement zonesEl) ||
                zonesEl.ValueKind != JsonValueKind.Object)
            {
                return grid;
            }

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
                    if (item.TryGetProperty("x", out JsonElement xEl) && xEl.TryGetSingle(out float x) &&
                        item.TryGetProperty("y", out JsonElement yEl) && yEl.TryGetSingle(out float y) &&
                        item.TryGetProperty("z", out JsonElement zEl) && zEl.TryGetSingle(out float z))
                    {
                        cells.Add(new FloorCell(x, y, z));
                    }
                }

                if (cells.Count > 0)
                {
                    grid._zones[zoneId] = [.. cells];
                }
            }
        }
        catch (Exception)
        {
            // Keep empty grid so callers fall back cleanly to spawn-based IDW.
        }

        return grid;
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
    /// Ray-marches a dash path from <paramref name="startX"/>/<paramref name="startY"/> toward
    /// <paramref name="rawDestX"/>/<paramref name="rawDestY"/> and stops at the last step whose
    /// horizontal distance to a walkable floor node in <c>data/nav/zone_20212_floor.json</c> is
    /// within <paramref name="maxNodeDistCm"/> (default 150cm), preventing cave wall / out-of-bounds clips.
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

        const float StepCm = 75.0f;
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
