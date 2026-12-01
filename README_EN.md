# SequentialBossSpawn

[中文](README.md) | [English](README_EN.md)

A client-side BepInEx plugin (v1.2.0) for Single Player Tarkov (**SPT 4.1.6** / Client `40743` / BepInEx 5 + HarmonyX). When multiple bosses are assigned to the **same spawn zone** in a map's `base.json`, this mod changes them from spawning all at once at raid start to **"kill one group, wait N seconds, then spawn the next group"** — restoring the sequential boss experience from SPT 3.7.1.

## Features

- **Sequential Boss Chaining**: Takes over boss waves inside `chainZones` and spawns them one group at a time in your configured `order`. Only after every active member of the current group (boss + escorts with count > 0) is eliminated does the next group spawn after the configured delay.
- **Other Zones Untouched**: Bosses whose `BossZone` is not in `chainZones` (e.g., the Goons `bossKnight` at `ZoneScavBase`) keep their vanilla spawn behavior.
- **Spawn Point Lock Bypass (v1.2.0)**: Patches `SpawnPoint.IsInPlayersIndividualLimits` for `chainZones`, replacing the vanilla 150m player lock radius with a configurable `minSpawnDistance` (default `8m`) so you no longer have to leave Dorms for the next wave to spawn.
- **Fallback Zone & Nudge**: If the main zone fails to spawn a group within `timeoutSeconds`, automatically falls back to the nearest boss-capable zone and optionally nudges spawned bosses back toward the main zone (`nudgeBackToChainZone`).
- **Hot-Reloadable JSONC Config**: Supports `//` and `/* */` comments and trailing commas. Changes apply automatically on the **next raid without restarting the game**, alongside a BepInEx `F12` master toggle.

---

## Prerequisites & Compatibility

- **Prerequisite**: This plugin **does not add new bosses by itself**. It is meant to be paired with a map `base.json` or spawn mod that places multiple bosses in the same `BossZone` (for example, multiple bosses in Customs `ZoneDormitory`). No specific server mod is strictly required.
- **Verified on**: SPT `4.1.6` (Client `40743`, BepInEx 5). Other SPT 4.x releases are untested.

---

## Installation (For Players)

This is a client-only BepInEx plugin.

1. Download `SequentialBossSpawn.dll` and `SequentialBossSpawn.jsonc` from the **Releases** page (or build from source below).
2. Place both files into a dedicated subfolder under your SPT BepInEx plugins directory:
   ```text
   <SPT_ROOT>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.dll
   <SPT_ROOT>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.jsonc
   ```
   > **Note**: Copy **only** these two files (never copy any `System.*.dll` into the plugins folder). If `SequentialBossSpawn.jsonc` is omitted, a default commented config is generated automatically on first launch.
3. Launch the game and enter a raid. Check `<SPT_ROOT>\BepInEx\LogOutput.log` for `[Chain]` entries to confirm it is active.

---

## Configuration

The config file is located at `<SPT_ROOT>\BepInEx\plugins\SequentialBossSpawn\SequentialBossSpawn.jsonc` (reloaded automatically every raid). You can also toggle the entire mod via BepInEx Configuration Manager (**`F12`**) or `BepInEx\config\com.local.spt.sequentialbossspawn.cfg` (`[1-总开关] Enable`).

| Option | Default | Description |
| :--- | :--- | :--- |
| `enabled` | `true` | Enable this JSONC config (both this and the BepInEx master toggle must be `true`) |
| `chainZones` | `["ZoneDormitory"]` | Spawn zones managed sequentially; bosses in other zones remain vanilla |
| `firstGroupDelay` | `5` | Seconds after raid start before spawning the first group |
| `defaultDelay` | `10` | Default delay (seconds) after clearing a group before spawning the next |
| `order` | 7 Customs bosses | Ordered list of boss entries (supports per-boss `"delay"` and `"enabled": false`); set `[]` to use `base.json` order |
| `unlistedBoss` | `"append"` | Handling for same-zone bosses omitted from `order`: `"append"`, `"exclude"`, or `"keep"` (leave to vanilla) |
| `minSpawnDistance` | `8` | Minimum player distance (meters) for chain-zone spawn points, bypassing the 150m lock while avoiding face-spawns |
| `fallback.enabled` | `true` | Enable fallback spawn zone if the main zone times out |
| `fallback.timeoutSeconds` | `60` | Seconds to wait before falling back to an alternate zone |
| `fallback.zones` | Customs fallback list | Candidate fallback zones (automatically sorted by distance to the main zone) |
| `fallback.nudgeBackToChainZone` | `true` | Continuously guide fallback-spawned bosses back toward the main zone |
| `verboseLog` | `true` | Write detailed `[Chain]` diagnostics to `LogOutput.log` |

---

## Building from Source

### Prerequisites
- [.NET SDK](https://dotnet.microsoft.com/download) capable of building `net471` (references `Microsoft.NETFramework.ReferenceAssemblies`).
- A local SPT 4.1.6 installation (references assemblies from `EscapeFromTarkov_Data/Managed/` and `BepInEx/core/`).

### Build Commands

**Windows (PowerShell / CMD):**
```powershell
dotnet build -c Release -p:GamePath="C:\Games\SPT"
```

**Linux / WSL (or use `build.sh`):**
```bash
dotnet build -c Release -p:GamePath="/mnt/e/GAME/EFT"
# or:
GAME_PATH=/mnt/e/GAME/EFT bash build.sh
```

> For offline environments without NuGet access, pass `-p:FrameworkPathOverride="<SPT_ROOT>/EscapeFromTarkov_Data/Managed"`.

### Build Output
The compiled files are placed in `bin/` (the `.csproj` includes `StripNetStandardFacadesFromOutput` to strip unnecessary `System.*.dll` shims):
```text
bin/SequentialBossSpawn.dll
bin/SequentialBossSpawn.jsonc
```
Copy both files to `<SPT_ROOT>\BepInEx\plugins\SequentialBossSpawn\`.

---

## Troubleshooting

- **Next wave still spawns in a fallback zone**: Check if `minSpawnDistance` is too large (`8`–`12` recommended for Dorms). You can also set `LockSpawnCheckRadius` / `LockSpawnCheckRadiusPvE` to `0` in the map's `base.json` and restart the SPT server.
- **A group stalls waiting for units to appear**: Usually caused by the map's `maxBotCap` being filled by regular scavs. Add `"IgnoreMaxBots": true` to the boss entry or increase `maxBotCap`.
- **Invalid JSON syntax in config**: The plugin will not crash; it logs the parse error and keeps using the last valid configuration.

---

## Project Structure

```text
SequentialBossSpawn/
├── SequentialBossSpawn.csproj   # .NET Framework 4.7.1 plugin project
├── build.sh                     # WSL/Linux build helper script
├── res/
│   └── default.jsonc            # Default config template (embedded in DLL & copied to bin/)
├── src/
│   ├── Plugin.cs                # BepInEx entry point & master toggle
│   ├── Patches.cs               # Harmony patches (scenario capture, spawn block, spawn lock)
│   ├── BossChainController.cs   # Sequential spawn state machine & fallback logic
│   └── JsoncConfig.cs           # JSONC config loader & hot-reload
├── tools/
│   └── mdparse.py               # Read-only .NET metadata parser (dev utility, not compiled)
├── .gitignore
├── LICENSE                      # MIT License
├── README.md                    # Chinese README
└── README_EN.md                 # English README
```

---

## License

This project is licensed under the [MIT License](LICENSE).
