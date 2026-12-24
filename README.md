# Ronin NR Mods

Small client-side BepInEx 6 (IL2CPP) plugins for **NIGHT-RUNNERS PRIVATE ALPHA 3.3.12**
(Unity 6000.7, IL2CPP metadata 111).

Built against **BepInEx 6.0.0-be.793** with **patched LibCpp2IL / Cpp2IL** for IL2CPP
metadata 111.

> **IMPORTANT — metadata 111:** stock official BepInEx 6 (including the current
> bleeding-edge **6.0.0-be.794**) does **not** parse NIGHT-RUNNERS 3.3.12's IL2CPP
> metadata 111 yet. Installing stock BepInEx will fail before any plugin loads.
> You need a **metadata-111-capable BepInEx setup** (patched LibCpp2IL / Cpp2IL.Core
> and matching generated interop). This repository does **not** bundle BepInEx,
> game assemblies, generated interop DLLs, the patched core, or any AZX777 framework
> files — only source for plugins we wrote ourselves. Ask Ronin for the current
> 3.3.12 metadata-111 BepInEx compatibility pack (or build it from upstream
> BepInEx/LibCpp2IL sources with the v111 metadata changes).
>
> Official [BepInEx Bleeding Edge](https://builds.bepinex.dev/projects/bepinex_be)
> (`BepInEx-Unity.IL2CPP-win-x64-*.zip`) is the right place to watch for future
> upstream metadata-111 support.

> **Heads-up:** some plugins were removed and several new ones were added in this
> 3.3.12 refresh — explore freely!  
> 部分插件有增有减，尽情探索。

## Install

1. Set up a **metadata-111-capable** BepInEx 6 IL2CPP environment for NR 3.3.12
   (patched core + generated interop). Stock official BepInEx 6 — including be.794 —
   is **not** sufficient for metadata 111. Launch the game once so `BepInEx/interop`
   exists for your game version.
2. Grab the plugin-only release zip from the **Releases** page (or build from source
   below) and drop the desired DLLs into `BepInEx/plugins/`.
3. Start the game and check `BepInEx/LogOutput.log` for the plugin load lines.

Some plugins are configuration-driven and create their `.cfg` under `BepInEx/config/`.
Plugins that target specific custom cars, sound packs, NRCG character files or map
routes only work when you supply those assets yourself — **none of those assets are
included here**.

## Plugins (NR 3.3.12)

### Garage, cars & character

| Plugin | Folder | What it does |
|---|---|---|
| Car Girl | `plugins/car-girl` | Displays a static posed 3D character (`NRCG` mesh) next to your car in the garage / photo studio. F7 toggles; Shift+F7 / double-tap F7 cycles poses. Poses + textures go in `BepInEx/plugins/RoninCarGirl/` (not included). |
| Garage Spawn Fix | `plugins/garage-fix` | Fixes garage spawn/switch failures: clears stale customization/resource caches, syncs a stale `player_currentDrivingCarSaveID` to the real player car, and guards the invalid neon index that aborts `OwnedCarSpawn`. |
| Car Spec Calibrate | `plugins/car-spec` | Per-car horsepower/torque/gearbox calibration for custom cars; supports engine swaps, forced-induction scaling, downforce and weight changes. Config-driven; see `ronin.carspeccalibrate.cfg`. |
| Car Sound Replace | `plugins/car-sound` | Maps cars to custom engine sound packs loaded from `BepInEx/CarSound/packs` (no audio assets included). |
| Hide Driver | `plugins/seat-fix` | Hides the driver (and censor driver) for selected custom-car save IDs — useful for clean photos. Config-driven. |
| Leak Fix | `plugins/leak-fix` | Event-driven steering-wheel hide after a custom car mounts; removes the old per-frame full-scene scan. |
| Sky Off Reset | `plugins/sky-off-reset` | Cleanly turns Sky Modes off and restores the original time; also stops the `CarReflection.PreBake` retry loop when URP baking fails. |

### Driving & tuning

| Plugin | Folder | What it does |
|---|---|---|
| Forced Induction Unlock | `plugins/forced-induction` | Unlocks the 3.3.12 Conversions menu's forced-induction option (NA / turbo / twin turbo / supercharger), writes the choice to `CarData` and saves through the game. |
| GR86 Varis Tune | `plugins/gr86-tune` | Dedicated tune for `gr86_varis_arising` (~1413 hp, 650 kg downforce, long 6-speed, rear-biased AWD, etc.). |
| R35 LB17 Tune | `plugins/r35-tune` | Dedicated tune for `r35_lb17` (450 kg downforce, 410 km/h cap, stronger brakes and grip). |
| Wheel Size Unlock | `plugins/wheel-size-unlock` | Unlocks wider ranges for rim diameter (10–32 in) and tire width (up to 450 mm) in the wheel shop. Config-driven; toggle in the F2 menu. |
| Engine Heat Skip | `plugins/engine-heat` | Keeps engine oil/water temperature pinned so the car never overheats. F4 toggle (rebindable); config-driven. |

### Time attack

| Plugin | Folder | What it does |
|---|---|---|
| C1 Time Attack | `plugins/c1-time-attack` | Time-attack timer/HUD with sector gates, start-line setup and persistent records for the C1 route. Map/route data is not included. |
| C1TA NRMP Bridge | `plugins/c1-nrmp-bridge` | Compatibility shim between C1TA and NightRunnersMP (origin offset handling, skip jump checks in C1). Requires NRMP and the C1 map. |

### UI, photo & media

| Plugin | Folder | What it does |
|---|---|---|
| Menu UI | `plugins/menu-ui` | Unified in-game menu: **F2** plugin toggles, **F3** map switching, **F4** sky modes (1–4 select, 0/8/9/`-`/F6 for map tools). Drives the configs of the matching plugins. |
| UV Export 2 | `plugins/uv-export` | **F10** exports the player car's UV layout to `UVExport/<car>_uv.png` — black lines = paint, blue = glass — for drawing liveries. |
| Music Replace | `plugins/music` | Custom per-state music and manual playlist switching; no audio files included. |
| Chat IME | `plugins/chat-ime` | Adds IME composition (Chinese / Japanese) and clipboard paste/copy to the in-game/NRMP chat box. |
| Real Names Lite | `plugins/real-names` | Shows real-world car names instead of the fictional ones in UI, USS sheet and NRMP lists. |
| No Dirt | `plugins/no-dirt` | Prevents the body from accumulating dirt so paint stays clean. |
| No Plate | `plugins/no-plate` | Hides the front/rear/both license plate(s), including in the garage. Config-driven. |
| Park Car Remover | `plugins/park-car` | Hides parked NPC traffic containers so service areas become empty lots. Config-driven. |

## Build from source

Requirements: .NET SDK capable of targeting `net6.0`; an installed NR 3.3.12 with a
metadata-111-capable BepInEx 6 IL2CPP setup (so `BepInEx/core` and generated
`BepInEx/interop` exist). Stock official BepInEx cannot generate interop for
metadata 111 yet — see the note at the top.

```powershell
dotnet build plugins/car-girl/Ronin.CarGirl.csproj -c Release `
  -p:BepCore="D:\NR3312\BepInEx\core" `
  -p:BepInterop="D:\NR3312\BepInEx\interop"
```

`Directory.Build.props` centralizes the shared reference paths:

- `BepCore` / `BepInterop` — point at your own BepInEx core and generated interop.
- `Net6Ref` — path to the .NET 6 shared framework runtime (default `6.0.31`).
- `LoggingAbstractions` — `Microsoft.Extensions.Logging.Abstractions.dll`; auto-detected
  from `<BepCore>\..\dotnet\` or `<BepCore>\`, otherwise pass it explicitly with
  `-p:LoggingAbstractions=...`.

All 22 active projects were compiled successfully against a NR 3.3.12 + BepInEx
6.0.0-be.793 environment.

## What is deliberately not in this repository

- BepInEx binaries, game assemblies, generated `interop` DLLs or a bundled BepInEx pack.
- **AZX777's CustomCars / PhotoStudio / FrontEndSwap / CarSwap frameworks** or any
  files derived from them. Some plugins here can coexist with them, but no AZX code
  is redistributed.
- Map mods (Fukuoka Wangan, Hanshin/Kobe, C1), custom-car packages, character models,
  liveries, textures, sound packs, save files and personal configs. Those are shared
  privately.

Removed 3.2.8-era plugins (`auto-awd`, `feature-menu`, `gearbox`, `neonflow`, `sunset`)
are kept under `legacy/3.2.8/plugins/` for reference only — they are not built or
tested for 3.3.12. The full old 1.0.9 source set remains available in git history and
at the `v1.0.9` tag.

## Credits & licenses

- Plugin code in this repository: **MIT** (see [LICENSE](LICENSE)).
- [BepInEx](https://github.com/BepInEx/BepInEx) — LGPL-2.1 (not bundled).
- [HarmonyX](https://github.com/BepInEx/HarmonyX) — MIT (not bundled).
- NIGHT-RUNNERS PRIVATE ALPHA and its assets belong to PLANET JEM / their respective
  owners. This repository contains no game assets.

## Changelog

### 2.0.0 — 2026-12-24 — NR 3.3.12 refresh

- Retargeted the repository from NR 3.2.8 to **NR 3.3.12** (Unity 6000.7, metadata 111).
- Added 17 new 3.3.12 plugin sources: **Car Girl**, **Garage Spawn Fix**, **Car Spec
  Calibrate**, **Car Sound Replace**, **GR86 Varis Tune**, **R35 LB17 Tune**,
  **Forced Induction Unlock**, **Hide Driver**, **C1 Time Attack**, **C1TA NRMP Bridge**,
  **Menu UI**, **UV Export 2**, **Music Replace**, **Chat IME**, **Leak Fix**,
  **Sky Off Reset**, **Wheel Size Unlock**.
- Kept and refreshed five carried-over plugins: **Engine Heat Skip** (1.2.0), **No Plate**,
  **Park Car Remover**, **No Dirt**, **Real Names Lite**.
- Removed 3.2.8-only plugins from `plugins/` and archived them under `legacy/3.2.8/`
  (`auto-awd`, `feature-menu`, `gearbox`, `neonflow`, `sunset`).
- Removed old binary `dist/` dumps from the repository; use GitHub Releases for
  plugin-only DLL packages.
- Stopped bundling BepInEx; README now points to the official bleeding-edge builds
  (`6.0.0-be.793` tested, `6.0.0-be.794` latest).
- Added `Directory.Build.props` for portable reference paths and deleted hard-coded
  machine paths from active projects.
- Fixed Music Replace's compile on 3.3.12 interop (`UnityEngine.Unstripped.Event`).
- **Plugin lineup changed: some plugins removed, several added — explore freely!**

### 1.0.9 — 2026-11-30 — NR 3.2.8

The previous 3.2.8 release (12 plugins: Neon Flow, Music, Engine Heat Skip, Real Names,
Auto AWD, UV Export, Gearbox, Feature Menu, Park Car Remover, No Dirt, Permanent Sunset,
No Plate). See git history / `v1.0.9` tag for details.
