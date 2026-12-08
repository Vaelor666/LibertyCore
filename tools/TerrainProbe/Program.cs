using System.Text.Json;
using LibertyCore.ProbeCore;

string repoRoot = ProbeEnvironment.ResolveRepoRoot();
string paksPath = ProbeEnvironment.GetArgValue(args, "--paks") ?? ProbeEnvironment.DefaultClientPaksPath;
string aesKey = ProbeEnvironment.GetArgValue(args, "--aes") ?? string.Empty;
string usmapPath = ProbeEnvironment.ResolveUsmapPath(repoRoot, ProbeEnvironment.GetArgValue(args, "--usmap"));
string outDir = Path.Combine(repoRoot, "data", "probe_out", "terrain");
bool extractFromPaks = args.Contains("--extract-paks", StringComparer.OrdinalIgnoreCase);

Directory.CreateDirectory(outDir);

Console.WriteLine("LibertyCore.TerrainProbe — Landscape Heightmap & Floor Grid Probe");
Console.WriteLine($"  UsmapPath : {usmapPath} (exists={File.Exists(usmapPath)})");

string terrainFloorPath = Path.Combine(outDir, "zone_20212_heightmap.json");
if (extractFromPaks && Directory.Exists(paksPath))
{
    Cue4ParsePakExtractor.MountAndOptionallyDump(
        paksPath,
        aesKey,
        usmapPath,
        Path.Combine(repoRoot, "data", "client_dump"),
        dumpJson: false,
        extractZoneFloorNav: true,
        zoneFloorNavOutputPath: terrainFloorPath);
}

var manifest = new
{
    probe = "TerrainProbe",
    schema_version = 1,
    usmap_path = usmapPath,
    heightmap_path = terrainFloorPath,
    heightmap_exists = File.Exists(terrainFloorPath)
};

string outPath = Path.Combine(outDir, "terrain_probe.json");
await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine($"  Wrote terrain probe manifest -> {outPath}");
return 0;
