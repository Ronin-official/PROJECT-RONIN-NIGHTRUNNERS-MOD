# Ronin NR Mods

Small client-side BepInEx 6 (IL2CPP) plugins for **NIGHT-RUNNERS PRIVATE ALPHA 3.2.8**.

Built against BepInEx `6.0.0-be.791` (Unity 6000.6, interop metadata 108).
Tested with NRMP `0.1.4b2` and the REDUX patcher `1.0.1`.

| Plugin | Folder | What it does |
|---|---|---|
| Neon Flow | `plugins/neonflow` | 5 underglow gradient modes in the neon shop |
| Music | `plugins/music` | custom per-state music + manual switching (← / → with phone raised) |
| Engine Heat Skip | `plugins/engine-heat` | F4 pins water/oil temperature |
| Real Names | `plugins/real-names` | real car names in UI, USS sheet and NRMP's F7 menu |
| Auto AWD | `plugins/auto-awd` | player car → AWD, drift-part cars stay RWD |
| UV Export | `plugins/uv-export` | F11 exports the player car's UV layout to a 2048² PNG (black = paint, blue = glass) for making liveries |
| Gearbox | `plugins/gearbox` | long-ratio final drive toggled from the feature menu (`LongGear`), with a hard top-speed cap |
| Feature Menu | `plugins/feature-menu` | F2 overlay that toggles the other plugins from one list (keys 1–6) |
| Park Car Remover | `plugins/park-car` | hides parking-area NPC vehicles (`Props_ParkedTraffic*`), so service areas become empty lots |
| No Dirt | `plugins/no-dirt` | stops the car body from accumulating dirt (paint stays clean, including the garage view) |
| Permanent Sunset | `plugins/sunset` | forces a warm sunset sky (Azure Sky globals + fog/ambient tint); F2 row 7, restores everything when off |
| No Plate | `plugins/no-plate` | hides the front license plate (name/material match on the player car); F2 row 9 |

Download the compiled DLLs from the [Releases](../../releases) page.
Install: drop the DLLs into `BepInEx/plugins/`.

## Changelog

**1.0.9 (3.2.8)**

- **Feature Menu 1.6.4** — the keyboard/click handlers still used hard-coded row indices
  (`i == 5` / `i == 6`), so after inserting row 7 pressing **7** ran "AWD repair" instead of
  toggling the sunset. Action rows are now detected by "no plugin type name".
- **Permanent Sunset** — turning it off now restores the Azure time it captured
  (`m_timeProgression` / `timeline`) in addition to fog and ambient light, so the sky
  actually returns to its original time.
- Everything else unchanged from 1.0.8.

**1.0.8 (3.2.8)**

- **No Plate** — now also works in the garage / showroom: when there is no `playerCar`,
  it scans renderers within `GarageRadius` (default 20 m) of the camera. Config:
  `IncludeGarage` / `GarageRadius`.
- Everything else unchanged from 1.0.7.

**1.0.7 (3.2.8)**

- **Permanent Sunset** — default exposure lowered to 0.25 (0.32 was too bright on some monitors).
  If your screen still looks blown out, open `ronin.nrpermanentsunset.cfg` and lower
  `[Look] Exposure`, then press **F9** in game.
- **Feature Menu 1.6.3** — no more per-frame allocations: `GUIStyle`s and button labels are
  cached, and drawing is limited to Layout/Repaint events (opening F2 no longer causes a
  frame drop).
- Everything else unchanged from 1.0.6.

**1.0.6 (3.2.8)**

- New: **Permanent Sunset** — writes Azure Sky's shader globals (`_Azure_RayleighColor`,
  `_Azure_MieColor`, `_Azure_TransmittanceColor`, scattering, exposure, sun direction) from
  `LateUpdate`, then tints fog and ambient light. Turning it off restores the captured
  fog / ambient values. Config: `BepInEx/config/ronin.nrpermanentsunset.cfg`
  (colors, exposure, cloud colours/density). Hot-reload the config with **F9**.
- New: **No Plate** — hides the player car's front license plate by disabling the
  renderers whose object or material name contains `numberPlate` (`Target` = Front / Rear / Both).
  Re-scans every second, so it follows car changes. Config: `ronin.nrnoplate.cfg`.
- **Feature Menu 1.6.2** — taller window, notes moved under the list, rows 7 (sunset)
  and 9 (hide plate) added, row 8 is the AWD repair action.
- Music: race playlist switch (from 1.0.5) unchanged.
- Everything else unchanged from 1.0.5.

**1.0.5 (3.2.8)**

- New: **No Dirt** — keeps the car body clean. Skips `CarLocalCustom.carDirt_getColors`
  (the paint-side dirt tinting) and `update_carDirt` (the per-frame dirt update), and
  re-zeroes `car_dirtAmount` on every loaded car every 2 seconds, because other systems
  can write it back.
  Config: `BepInEx/config/ronin.nodirt.cfg` (`Enabled`, `PollSeconds`).
- Music: entering Race / RaceWin / RaceLoss now always switches to the race playlist
  (previously the PA track kept playing into the race), and the race playlist is picked
  at random instead of sequentially. Scene changes now switch immediately instead of
  after the 2.5 s settling delay.
- Everything else unchanged from 1.0.4.

**1.0.4 (3.2.8)**

- New: **Park Car Remover** — hides the `Props_ParkedTraffic` / `Props_ParkedTraffic_Trucks`
  containers of the current chunk, so parking areas and service stops become empty lots.
  Re-applies every second, because the map streams chunks in and out.
  Config: `BepInEx/config/ronin.nrparkcar.cfg` (`Enabled`, `MatchName`, `ScanIntervalSeconds`).
  `MatchName` defaults to `Props_ParkedTraffic`; set it to a longer path to clear only one area.
- Everything else unchanged from 1.0.3.

**1.0.3 (3.2.8)

- New: **Gearbox** — scales `maxSpeedForGear` / `targetSpeedForGear` / `maxspeed` so the car
  reaches roughly `RatioScale ×` its stock top speed, then clamps every gear and the
  speedometer to `TargetTopSpeed` (default 615 km/h). Off restores the exact stock values.
  Starts disabled; toggle with key 6 in the feature menu.
- New: **Feature Menu** — F2 overlay; keys 1–5 toggle the older plugins, 6 toggles the gearbox,
  5 writes AWD into the current car and saves it. All features default to off.
- Everything else unchanged from 1.0.2.

## Building

Each folder has its own `.csproj`. The projects reference BepInEx and interop
assemblies through `BepCore` / `BepInterop` properties — edit them to point at your
own install, then:

```powershell
dotnet build plugins/auto-awd/Ronin.NRAutoAWD328.csproj -c Release
```

## Notes

- All plugins are client-side. Nothing is uploaded and no server mod is required.
- Neon gradients and drivetrain changes are not synced by NRMP; other players may not
  see them (both players need Neon Flow to see each other's gradients).
- No game files, models, textures or music are included in this repository.

## Known issues

Music plugin:

- Inside the 24/7 garage the custom track keeps playing (it should be silent) and it is
  louder than expected.
- In the PA the custom music overlaps with the game music instead of replacing it.

Both are known and currently not planned to be fixed. Everything else in the pack works
as described.

## License

MIT — see [LICENSE](LICENSE).

Made by Ronin-official (in-game: 玉玉症好了).
