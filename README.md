<p align="center">
  <img src="eee834d2-3a16-4927-b0f7-524add622bb3.jpg" alt="LibertyCore Logo" width="400">
</p>

# LibertyCore

Local modular-monolith server emulator and packet-capture tooling for *Throne and Liberty* built with C# 15 / .NET 11 (`net11.0`) on Windows.

## Repository Layout

- `src/LibertyCore.Shared/` — Compiled Google.Protobuf (`proto3`) contracts (`schemas/*.proto`), session stores, and IPC models.
- `src/LibertyCore.ControlApi/` — Local HTTPS/HTTP bootstrap, launcher config, auth, and cloud storage API (`127.0.0.1:5000` / `5001`).
- `src/LibertyCore.Gateway/` — TCP edge proxy using `System.IO.Pipelines` (`127.0.0.1:7000`).
- `src/LibertyCore.World/` — Fixed-timestep (20Hz) world/zone simulation service.
- `tools/LibertyCore.PacketLogger/` — Dual-mode capture tool (`LocalEmulator` MITM proxy vs `LivePassive` Windows `pktmon` capture).
- `tools/LibertyCore.Launcher/` — Dual-mode game launcher with reversible `hosts` redirection, `/32` loopback alias management, CA bundle prep, and Steam account verification.
- `tools/LibertyCore.DataImporter/` — Imports exported Unreal `DataTable` JSON dumps from `data/raw/` into PostgreSQL (`item_templates`, `skill_templates`, `quest_templates`, `zone_safe_points`, etc.).

## Dual-Mode Workflow (`LocalEmulator` vs `LivePassive`)

Both `LibertyCore.PacketLogger` and `LibertyCore.Launcher` support `--mode local` (`LocalEmulator`) and `--mode live` (`LivePassive`), configured in `tools/LibertyCore.Launcher/launcher.json` and `tools/LibertyCore.PacketLogger/`.

### 1. Local Emulator Mode (`--mode local`)

Redirects client HTTPS (`hosts`) and Gate TCP (`193.203.4.8:10000` loopback `/32` alias) traffic to `PacketLogger` → `ControlApi` & `Gateway`:

```powershell
# Terminal 1 & 2: Start local backend services (Gateway embeds World on 11100/11103 automatically)
dotnet run --project src/LibertyCore.ControlApi
dotnet run --project src/LibertyCore.Gateway

# Optional: Standalone World host (only needed if disabling Gateway's embedded World)
# dotnet run --project src/LibertyCore.World

# Terminal 3 (Elevated): Start PacketLogger in LocalEmulator MITM mode (proxies 80/443/10000/11000/11003)
dotnet run --project tools/LibertyCore.PacketLogger -- --mode local

# Terminal 4 (Elevated): Redirect hosts/loopback/CA and launch via Steam
dotnet run --project tools/LibertyCore.Launcher -- --mode local
```

### 2. Live Passive Capture Mode (`--mode live`)

Captures untruncated traffic (`--pkt-size 0`) from live servers cleanly without modifying `hosts`, binding loopback aliases, injecting custom CAs, or running MITM listeners:

1. Optionally set `"liveSteamAccountName"` in `tools/LibertyCore.Launcher/launcher.json` to your secondary Steam test account so `LibertyCore.Launcher` verifies `HKCU\Software\Valve\Steam\AutoLoginUser`.
2. Start `PacketLogger` and `Launcher` in `LivePassive` mode from elevated PowerShell terminals:

```powershell
# Terminal 1 (Elevated): Automated pktmon --pkt-size 0 capture on LiveCapturePorts (default [10000])
# Waits for TL.exe to exit (or Ctrl+C), converts to captures\tcp_10000_live_<timestamp>.pcapng,
# deletes the temporary .etl, and clears pktmon filters automatically.
dotnet run --project tools/LibertyCore.PacketLogger -- --mode live

# Terminal 2 (Elevated): Cleans any leftover hosts/loopback/CA overrides, checks Steam AutoLoginUser, and launches TL
dotnet run --project tools/LibertyCore.Launcher -- --mode live
```

> [!NOTE]
> Use `dotnet run --project tools/LibertyCore.Launcher -- --cleanup` at any time to strip leftover `hosts` entries, `193.203.4.8` / `206.127.147.8` loopback `/32` aliases, and patched game `.pem` files.

## Seeding Static Game Data (`LibertyCore.DataImporter`)

`LibertyCore.DataImporter` populates PostgreSQL client reference tables including `item_templates`, `skill_templates`, `quest_templates`, `npc_templates`, `zone_safe_points`, `static_npc_spawns`, and localization strings.

1. Configure `tools/LibertyCore.DataImporter/appsettings.json` (`ClientPaksPath`, optional `AesKey`, and `UsmapPath` pointing to `data/mappings/mappings.usmap`).
2. Export Unreal `DataTable` / `StringTable` / world actor JSON files (via FModel / CUE4Parse / UE4SS) into the gitignored `data/client_dump/` directory (baseline fallback files in `data/raw/` are available).

```powershell
# Preview CUE4Parse Pak/usmap discovery and parsed row summary without database writes
dotnet run --project tools/LibertyCore.DataImporter -- --inspect

# Mount TL\Content\Paks via CUE4Parse, dump Locres/StringTables/DataTables to data/client_dump/, and import into PostgreSQL
dotnet run --project tools/LibertyCore.DataImporter -- --dump-json

# Apply EF Core migrations only
dotnet run --project tools/LibertyCore.DataImporter -- --migrate-only

# Apply migrations and batch-upsert all discovered JSON tables into PostgreSQL
dotnet run --project tools/LibertyCore.DataImporter
```

> [!NOTE]
> If restoring on a host with NuGet access, pass `-p:UseCUE4Parse=true` (`dotnet restore -p:UseCUE4Parse=true`) to enable optional native CUE4Parse container mounting alongside JSON dumps.

## Build Verification

```powershell
dotnet build LibertyCore.sln
```
