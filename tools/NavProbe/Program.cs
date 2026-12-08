using System.Text.Json;
using LibertyCore.ProbeCore;

string repoRoot = ProbeEnvironment.ResolveRepoRoot();
string usmapPath = ProbeEnvironment.ResolveUsmapPath(repoRoot, ProbeEnvironment.GetArgValue(args, "--usmap"));
string collisionDir = Path.Combine(repoRoot, "data", "client_dump", "Exports", "TL", "Content", "Game", "Client", "CollisionShape");
string outDir = Path.Combine(repoRoot, "data", "probe_out", "nav");
Directory.CreateDirectory(outDir);

Console.WriteLine("LibertyCore.NavProbe — RecastNavMesh & CollisionShape Bounds Probe");
Console.WriteLine($"  UsmapPath    : {usmapPath} (exists={File.Exists(usmapPath)})");
Console.WriteLine($"  CollisionDir : {collisionDir} (exists={Directory.Exists(collisionDir)})");

var shapes = new List<object>();
if (Directory.Exists(collisionDir))
{
    foreach (string file in Directory.GetFiles(collisionDir, "ColCylinder*.json", SearchOption.TopDirectoryOnly).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
    {
        using FileStream fs = File.OpenRead(file);
        using JsonDocument doc = JsonDocument.Parse(fs);
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;
        int vertexCount = 0;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement el in doc.RootElement.EnumerateArray())
            {
                if (!el.TryGetProperty("Properties", out JsonElement props) ||
                    !props.TryGetProperty("AggGeom", out JsonElement agg) ||
                    !agg.TryGetProperty("ConvexElems", out JsonElement elems) ||
                    elems.ValueKind != JsonValueKind.Array) continue;

                foreach (JsonElement elem in elems.EnumerateArray())
                {
                    if (!elem.TryGetProperty("VertexData", out JsonElement verts) || verts.ValueKind != JsonValueKind.Array) continue;
                    foreach (JsonElement v in verts.EnumerateArray())
                    {
                        if (v.TryGetProperty("X", out JsonElement xEl) && xEl.TryGetSingle(out float x) &&
                            v.TryGetProperty("Z", out JsonElement zEl) && zEl.TryGetSingle(out float z))
                        {
                            minX = MathF.Min(minX, x); maxX = MathF.Max(maxX, x);
                            minZ = MathF.Min(minZ, z); maxZ = MathF.Max(maxZ, z);
                            vertexCount++;
                        }
                    }
                }
            }
        }

        if (vertexCount > 0)
        {
            shapes.Add(new
            {
                name = Path.GetFileNameWithoutExtension(file),
                radius_cm = MathF.Round((maxX - minX) * 0.5f, 2),
                half_height_cm = MathF.Round((maxZ - minZ) * 0.5f, 2),
                vertex_count = vertexCount
            });
        }
    }
}

var report = new
{
    probe = "NavProbe",
    schema_version = 1,
    usmap_path = usmapPath,
    collision_shape_count = shapes.Count,
    collision_shapes = shapes
};

string outPath = Path.Combine(outDir, "nav_probe.json");
await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine($"  Extracted {shapes.Count} collision shapes -> {outPath}");
return 0;
