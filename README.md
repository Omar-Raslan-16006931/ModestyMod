# ModestyMod (GTA V Enhanced, single-player)

Removes nudity from GTA V single-player:
- **Dresses** NPCs in covered outfits (same person, works on mission NPCs and in cutscenes)
- NPCs with no covered outfit get swapped for a clothed NPC
- Vanilla Unicorn: dancers dressed (or swapped), private dances blocked
- Cutscenes are never skipped: characters are dressed live (hidden only if no outfit exists)
- Story/location NPCs that can't be deleted (like the cult camp) get a clothed stand-in that walks with them, so missions keep working
- Live keys: **F8** menu · **F10** on/off · **F11** test overlay · **F9** Outfit Studio
- **Looks-only mode** (on by default): only changes clothes on the same NPC, never deletes or replaces it
- **Outfit Lineup** (F8 > Modesty): spawns an NPC type in every clothing combo with numbers, pick the covered one and save it
- **F8 menu** (arrows + Enter): modesty toggles, auto-teleport to waypoint, god mode, never wanted, infinite ammo, super jump, fast run, teleport, spawn cars/weapons, time and weather

## Forced clothes (launcher)
Some NPCs only have nude or swimwear outfits in the game files (beach NPCs, strippers, the cult camp, Poppy).
The launcher's **Forced clothes** row gives those models the body and clothes of a fully dressed NPC
(women: scrubs, men: business clothes), written into the `mods` folder. Same NPC, same AI and missions.
Needs the **RageOpenV** mods loader (Get it from its GitHub release, then Pick file). **Remove** undoes it.

## Outfit Studio (F9)
Each NPC model only has the clothes Rockstar made for it, so you pick the covered combo once:
1. Walk up to an NPC, press **F9**. An arrow marks the NPC.
2. **Up/Down** pick the body part, **Left/Right** change clothing, **PgUp/PgDn** change color.
3. **Enter** saves it. Every NPC of that model (cutscenes too) wears it from now on.
4. **Tab** next NPC, **Delete** removes the saved outfit, **F9** close. (Numpad keys still work too.)

Outfits are stored in `scripts/ModestyMod.ini` under `[Outfits]` and survive updates.

> Single-player only. Never use mods in GTA Online, you can get banned.

## For players
1. Download `ModestyLauncher.exe` from the latest Release.
2. Run it. It finds your GTA V folder (or click Browse).
3. **Script Hook V**: click *Get it*, download the zip, then click *Pick zip...*
4. **Script Hook V .NET Enhanced**: click *Install* (downloads automatically).
5. **ModestyMod**: click *Install*.
6. Play. Press **F11** in-game to see the test overlay and **F10** to turn the mod on/off.

The launcher checks for updates every time it opens.

## For the dev (releasing an update)
Builds run on GitHub Actions (Windows), so you don't need Visual Studio.

1. Change the number in `VERSION` (e.g. `1.0.1`)
2. Commit and push to `main`

The workflow builds `ModestyMod.dll` + `ModestyLauncher.exe`, creates the Release `v1.0.1`,
and every launcher picks the update up the next time it opens.

## Tuning
- Model lists live in `scripts/ModestyMod.ini` (`[Models]`). Edits apply live.
- If "In club" on the F11 overlay is wrong, adjust `ClubCenter` / `ClubRadius`.
- The F11 overlay shows the nearest NPC's model hash, so you can find models to add.

## Project layout
```
src/ModestyMod/   in-game script (SHVDN v3 API, .NET Framework 4.8)
src/Launcher/     launcher exe (.NET 8 WinForms, single file, self-updating)
.github/workflows/release.yml
```
