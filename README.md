# Darkwood: Extraction

A **BepInEx 5** + **Harmony** singleplayer extraction overhaul mod for **Darkwood** (`v0.7.0`).

It turns Darkwood into a persistent extraction loop built around a safe hideout (`med_hideout_04`) with isolated saves, rotating merchants, 16-step merchant questlines, contracts, raid insurance, a secure case, locked vaults, base power/perks/fortifications/sieges, dynamic raid conditions, and four expanded dedicated single-biome raid maps.

> **Save safety:** Vanilla Darkwood saves (`1_4Save`) are **never modified**. Extraction stores its own isolated campaign under `%USERPROFILE%\AppData\LocalLow\Acid Wizard Studio\Darkwood\1_4Save_Extraction` and installs a fail-closed write guard on native `SaveManager` writes.

---

## Features (`v0.7.0`)

- **Four Raid Sectors:**
  - **Dry Meadow (`3×3`, 9 chunks, 14 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `med_cottage_tree_01` and `med_bunker_enter_01` exteriors, 6 major POIs, scaled micro-POIs, 6 patrol groups, POI defenders, 2 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **Silent Forest (`3×4`, 12 chunks, 17 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `big_farm_02` exterior, 8 major POIs, scaled micro-POIs, 8 patrol groups with armed scavs, POI defenders, 3 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **Old Woods (`3×4`, 12 chunks, 16 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `big_hideout_03` exterior, 8 major POIs, scaled micro-POIs, 8 patrol groups with chompers, banshees and armed shotgun raiders, POI defenders, 3 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **The Swamp (`3×4`, 12 chunks, 15 min daylight, single-use `Swamp Pass` entry key)** — endgame sector generated cleanly inside `chapter1` (`Biome.Type.swamp`), sealed Chapter 2 borders, `med_hideout_05` unsealed exterior, Swampers, Centipedes, Banshees, and shotgun scavs, `THE DROWNED` boss HVT, `Drowned Vault`, 3 field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
- **Hot-Zone Loot, Treasures & Arsenal:** High-value compounds roll stronger loot tiers and boosted key drop odds; single-use sector keys open locked vaults (`safeFloor_01`). Includes 17 added native relics, gear, and consumables — high-value treasures (`Broken Scalpel`, `Gold Wedding Ring`, `Weird Stone`, `Tin Rocket`, etc.), `Submachine Gun`, `Assault Rifle`, `Pitchfork`, `Sickle`, `Padded Vest`, `Gas Bottle`, `Antidote`, `Jar of Meat`, and `Stale Bread`.
- **Dynamic Encounters, Nightfall & Raid Conditions:** Planned scav-vs-mutant clashes, distinct HVT boss behaviors, armed shotgun archetypes, mid-raid Last Transmission supply intercepts, escalating nightfall pursuit waves, night-runner bonus salvage, and 6 deterministic rotating raid conditions (**Clear Skies**, **Dense Fog**, **Heavy Storm** with rain & night lightning, **Early Dusk** with `2×` night salvage, **Armed Convoy**, and **Signal Surge** with dual staggered radio drops).
- **Quests, Contracts & Raid Insurance:** 23 repeatable/milestone merchant-badged board contracts plus a 16-step **Merchant Questline** system (`Wolfman`, `Trader`, `Piotrek`, `The Three`) unlocking flag-gated offers and Swamp access, alongside crash-safe pre-raid **Gear Insurance** with deterministic KIA recovery and matured hideout deliveries.
- **Living Hideout:** On-demand generator (`2:1` gasoline fueling, zero idle drain), Essence Oven & 3×3 perk tree (with active Rank III perks), 21-recipe workbench crafting, powered melee weapon upgrades, hideout-only discounted repairs, Emergency Treatment, one-click **Stash Auto-Sort**, 3 **Loadout Presets**, rotating merchants, hideout upgrades, persistent door/window barricades, traps, Heat gauge, live siege breach alerts/bonuses, and crash-safe base sieges.
- **Secure Case:** Combat-vulnerable mid-raid secure pouch persisted through crash-safe checkpoints.

---

## Quick Install (For Players)

1. **Install BepInEx 5 (x64):**
   - Download **BepInEx 5.4.23.x (win_x64)** from [BepInEx Releases](https://github.com/BepInEx/BepInEx/releases).
   - Extract it into your Darkwood folder (where `Darkwood.exe` is), typically:
     `C:\Program Files (x86)\Steam\steamapps\common\Darkwood\`
   - Launch Darkwood once and close it so BepInEx creates `BepInEx\plugins\`.
2. **Install Darkwood: Extraction:**
   - Download `DarkwoodExtraction-v0.7.0.zip` (when tagged) or the latest release zip from this repo's [Releases](https://github.com/Kierkegaardist/darkwood-extraction/releases) page.
   - Extract the zip into `<Darkwood>\BepInEx\plugins\` so you end up with:
     ```
     BepInEx\plugins\DarkwoodExtraction\Extraction.Plugin.dll
     BepInEx\plugins\DarkwoodExtraction\Extraction.Domain.dll
     BepInEx\plugins\DarkwoodExtraction\Extraction.Persistence.dll
     BepInEx\plugins\DarkwoodExtraction\content\*.json
     ```
3. **Launch Darkwood** and choose **Extraction** from the main menu.

---

## Key Controls

| Input | Action |
|---|---|
| `V` or `LB + D-pad Up` | Open / close **Secure Case** |
| `M` | Open sector map |
| `F9` | Toggle Extraction diagnostics overlay |
| `ESC` / `B` | Close open mod panels |

---

## Building From Source

Requires the **.NET 8 SDK** and a local copy of Darkwood with BepInEx 5 installed.

```powershell
# Build & auto-deploy to default Steam path
dotnet build DarkwoodExtraction.sln -c Release

# Build against a custom Darkwood install path (or skip deploying)
dotnet build DarkwoodExtraction.sln -c Release -p:DarkwoodDir="D:\Games\Darkwood" -p:SkipDeploy=true

# Run Domain & Persistence test suites
dotnet test tests\Extraction.Domain.Tests\Extraction.Domain.Tests.csproj -c Release
dotnet test tests\Extraction.Persistence.Tests\Extraction.Persistence.Tests.csproj -c Release
```

This repository contains **only mod source, JSON content configs, and tests** — no Darkwood or BepInEx binaries are distributed here.
