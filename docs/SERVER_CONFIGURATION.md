# LibertyCore Server Configuration Guide

## 1. Repository & Project Layout

| Directory | Purpose |
| --- | --- |
| `server/LibertyCore.Shared/` | Compiled Protobuf contracts (`schemas/*.proto`), PostgreSQL runtime persistence, `EmbeddedJsonCatalogLoader`, combat/AI/tutorial handlers, and assembly-embedded `tools/data/*.json` resources (`LibertyCore.Data.*.json`). |
| `server/LibertyCore.ControlApi/` | ASP.NET Core 11 minimal API for bootstrap, launcher config, auth, and server list (`127.0.0.1:5000` / `5001`). |
| `server/LibertyCore.Gateway/` | TCP edge proxy on `127.0.0.1:7000` (`EnableEmbeddedWorld=false`). |
| `server/LibertyCore.World/` | Standalone 20Hz world simulation server (`127.0.0.1:11100` / `11103`) + localhost Dev Admin API (`http://127.0.0.1:11099/dev/...`). |
| `launcher/` | `LibertyCore.Launcher.csproj` â€” dual-mode launcher (`--mode local` / `--mode live`) with `launcher/launcher.json`. |
| `editor/` | `LibertyCore.GmTool.csproj` â€” WinForms Solisium GM Console (reads `data/client_dump/localization.json` on disk). |
| `tools/TLClientProbe/`, `AssetProbe/`, `WorldProbe/`, `TerrainProbe/`, `NavProbe/` | Focused `.NET 11` C# probes (sharing `tools/LibertyCore.ProbeCore`) extracting client opcodes, DataTables, level spawners, heightmaps, and nav collision shapes into `data/probe_out/`. |
| `tools/build_all.py` (`tools/*.py`) | Python 3 table builders compiling normalized `tools/data/*.json` catalogs (`{"table", "schema_version": 1, "count", "records": [...]}`). |
| `tools/LibertyCore.PacketLogger/` | Dual-mode MITM proxy (`10000->7000`, `11000/22000->11100`, `11003->11103`) and live `pktmon` capture utility. |
| `tools/data/` | Normalized, compact JSON static game-data tables embedded into `server/LibertyCore.Shared` at build time. |
| `research/local/tooling/mappings/` | Primary `.usmap` schema mapping directory auto-discovered by `LibertyCore.ProbeCore` (gitignored). |

## 2. Database Configuration (Mutable Runtime State Only)

PostgreSQL (`libertycore`) strictly stores **mutable runtime tables**:
- `accounts`
- `world_servers`
- `characters`
- `character_inventory`
- `character_equipment`
- `character_skills`

Configure your local password in gitignored `appsettings.Development.json` (never commit real passwords to `appsettings.json`):

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=libertycore;Username=postgres;Password=YOUR_PASSWORD"
  }
}
```

## 3. Static Game Data Pipeline (`tools/data/*.json`)

Static game data is extracted by C# probes (`tools/AssetProbe`, `tools/NavProbe`) and compiled by Python 3 builders (`tools/build_all.py`) from `data/client_dump/Exports/TL/Content/Game/Client/` using `.usmap` mappings from `research/local/tooling/mappings/*.usmap` (falling back to `tools/mappings/`, `data/client_dump/Mappings/`, and `data/mappings/`):

```powershell
dotnet run --project tools/AssetProbe
dotnet run --project tools/NavProbe
python tools/build_all.py
```

This generates normalized JSON tables in `tools/data/` (`skills.json`, `skill_effects.json`, `skill_sets.json`, `skillset_combos.json`, `npcs.json`, `world_npcs.json`, `world_objects.json`, `map_events.json`, `items.json`, `quests.json`, `nav_zone_20212.json`) and exports `data/probe_out/localization.json` strictly on disk for `editor/LibertyCore.GmTool`.

### Embedded Assembly Loading vs. Dev Disk Override
- **Production / Default:** `EmbeddedJsonCatalogLoader` reads `LibertyCore.Data.*.json` directly from `LibertyCore.Shared.dll` into `System.Collections.Frozen.FrozenDictionary` lookups on startup.
- **Development Hot-Override:** Set `World:DevDataOverrideDir` in `server/LibertyCore.World/appsettings.Development.json` (or run with `DOTNET_ENVIRONMENT=Development`, which auto-detects `tools/data/`) to load modified JSON files directly from disk without rebuilding.

## 4. Running the Local Stack

```powershell
# Start ControlApi, Gateway, World, and PacketLogger (add -LaunchGmTool to open editor/LibertyCore.GmTool)
.\start-stack.ps1

# Stop all services and restore Windows hosts to live retail
.\stop-stack.ps1
```
