using System.Text.Json;
using LibertyCore.ProbeCore;

string repoRoot = ProbeEnvironment.ResolveRepoRoot();
string usmapPath = ProbeEnvironment.ResolveUsmapPath(repoRoot, ProbeEnvironment.GetArgValue(args, "--usmap"));
string exportsDir = Path.Combine(repoRoot, "data", "client_dump", "Exports");
string outDir = Path.Combine(repoRoot, "data", "probe_out", "world");
Directory.CreateDirectory(outDir);

Console.WriteLine("LibertyCore.WorldProbe — Level Spawners, Props & Map Event Probe");
Console.WriteLine($"  UsmapPath : {usmapPath} (exists={File.Exists(usmapPath)})");

string guidDir = Path.Combine(exportsDir, "TL", "Content", "Game", "Client", "GuidTable");
string worldNpcGuid = Path.Combine(guidDir, "WorldNpcGuid.json");
string mapGuid = Path.Combine(guidDir, "MapGuid.json");
string codexGuid = Path.Combine(guidDir, "CodexGuid.json");

var report = new
{
    probe = "WorldProbe",
    schema_version = 1,
    usmap_path = usmapPath,
    sources = new
    {
        world_npc_guid = worldNpcGuid,
        world_npc_guid_exists = File.Exists(worldNpcGuid),
        map_guid = mapGuid,
        map_guid_exists = File.Exists(mapGuid),
        codex_guid = codexGuid,
        codex_guid_exists = File.Exists(codexGuid)
    }
};

string outPath = Path.Combine(outDir, "world_probe.json");
await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
Console.WriteLine($"  Wrote world probe manifest -> {outPath}");
return 0;
