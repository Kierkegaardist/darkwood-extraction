# Darkwood: Extraction

A **BepInEx 5** + **Harmony** singleplayer extraction overhaul mod for **Darkwood** (`v0.7.5`).

It turns Darkwood into a persistent extraction loop built around a safe hideout (`med_hideout_04`) with isolated saves, rotating merchants, 16-step merchant questlines, contracts, raid insurance, a secure case, locked vaults, base power/perks/fortifications/sieges, dynamic raid conditions, and four expanded dedicated single-biome raid maps.

> **Save safety:** Vanilla Darkwood saves (`1_4Save`) are **never modified**. Extraction stores its own isolated campaign under `%USERPROFILE%\AppData\LocalLow\Acid Wizard Studio\Darkwood\1_4Save_Extraction` and installs a fail-closed write guard on native `SaveManager` writes.

---

## Features (`v0.7.5`)

- **Four Raid Sectors:**
  - **Dry Meadow (`3×3`, 9 chunks, 14 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `med_cottage_tree_01` and `med_bunker_enter_01` exteriors, 6 major POIs, scaled micro-POIs, 6 patrol groups, POI defenders, 2 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **Silent Forest (`3×4`, 12 chunks, 17 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `big_farm_02` exterior, 8 major POIs, scaled micro-POIs, 8 patrol groups with armed scavs, POI defenders, 3 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **Old Woods (`3×4`, 12 chunks, 16 min daylight)** — dedicated single-biome map with physical sealed borders, unsealed `big_hideout_03` exterior, 8 major POIs, scaled micro-POIs, 8 patrol groups with chompers, banshees and armed shotgun raiders, POI defenders, 3 unmarked guarded field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
  - **The Swamp (`3×4`, 12 chunks, 15 min daylight, single-use `Swamp Pass` entry key)** — endgame sector generated cleanly inside `chapter1` (`Biome.Type.swamp`), sealed Chapter 2 borders, `med_hideout_05` unsealed exterior, Swampers, Centipedes, Banshees, and shotgun scavs, `THE DROWNED` boss HVT, `Drowned Vault`, 3 field stashes, and 3 standard extraction radios + 1 shortcut evac beacon.
- **Hot-Zone Loot, Treasures & Arsenal:** High-value compounds roll stronger loot tiers and boosted key drop odds; single-use sector keys open locked vaults (`safeFloor_01`). Includes 17 added native relics, gear, and consumables — high-value treasures (`Broken Scalpel`, `Gold Wedding Ring`, `Weird Stone`, `Tin Rocket`, etc.), `Submachine Gun`, `Assault Rifle`, `Pitchfork`, `Sickle`, `Padded Vest`, `Gas Bottle`, `Antidote`, `Jar of Meat`, and `Stale Bread`.
- **Dynamic Encounters, Nightfall & Raid Conditions:** Planned scav-vs-mutant clashes, human patrols and convoys that walk routes between landmarks and rest at stops, scavengers that empty up to 40% of the containers and drop the loot when killed, a hauler crew that carries loads from a field stash to an exit until the stash is raided, a faction camp with a fire and two guards, a hunting party that sets out from it, kills mutants, strips them and returns, groups that investigate gunfire within 150 m, wounded men that fall back once to bandage, rival groups that fight over the radio cache and loot it after 75 s, survivors that leave through an exit at nightfall, named men with traits (20 per faction, 12 outsiders) that stay dead for the whole save, wounded men that sit out 2 raids, factions that recruit up to 4 outsiders between raids, outsiders that search containers, need a bandage or are attacked by mutants and give a pouch when helped, men that attack on sight for 5 raids after being shot, distinct HVT boss behaviors, armed shotgun archetypes, mid-raid Last Transmission supply intercepts, escalating nightfall pursuit waves, enemy loot by chance (mutants about 25%, in the body; humans about 40%, in a backpack; bosses always), a 30% chance of a high-value item in backpacks dropped at night, and 6 deterministic rotating raid conditions (**Clear Skies**, **Dense Fog**, **Heavy Storm** with rain & night lightning, **Early Dusk** with `2×` night salvage, **Armed Convoy**, and **Signal Surge** with dual staggered radio drops).
- **Quests, Contracts & Raid Insurance:** 23 repeatable/milestone merchant-badged board contracts plus a 16-step **Merchant Questline** system (`Wolfman`, `Trader`, `Piotrek`, `The Three`) unlocking flag-gated offers and Swamp access, alongside crash-safe pre-raid **Gear Insurance** with deterministic KIA recovery and matured hideout deliveries.
- **Random Places:** Darkwood's own fixed enemies, fixed item spawns, image notes and unused quest items are removed from raids. Who stands at a place (type, number, spot) is rolled per raid, and at least about a third of the time nobody does; only the Sow's area is certain, and her pigs attack the player when she dies. Containers that had fixed contents get random loot or are empty. Every human belongs to a faction or is an outsider.
- **Living Hideout:** On-demand generator (`2:1` gasoline fueling, zero idle drain), Essence Lab (looks change at 3, 6 and 9 skills) & 3×3 perk tree (with active Rank III perks), 21-recipe workbench crafting, powered melee weapon upgrades, hideout-only discounted repairs, Emergency Treatment, one-click **Stash Auto-Sort**, 3 **Loadout Presets**, rotating merchants, hideout upgrades, persistent door/window barricades, placeable log and wire barricades with repair, traps, Heat gauge, live siege breach alerts/bonuses, and crash-safe base sieges.
- **Base Building:** Larger hideout without fences; full-screen build mode with a free camera for walls, doors, windows, floors, rooms, furniture, beds and lamps; the walkable grass and the siege spawn ring grow with the house. Lamps run whenever the generator runs and can be switched off one by one. All floor styles are available from the start and cheap. 23 pieces of furniture and rugs add comfort (first two of each type count): 10/25/45 comfort give the team +5/10/15% health, faster healing and more scavenging finds. The men use such rooms: they cook and eat together in every kitchen, see to their guns at weapon racks, to the devices in the control room and to the storage in the store room. A room with walls all around and the right furniture gives a bonus, shown on the room in build mode together with what is missing: kitchen (+5% team health, meals +20%), training room (+1 experience per training), control room (devices use half the extra fuel), living room (+25% health regeneration), bedroom (sleeper +25% health, wounds heal two raids faster), store room (+1 scavenging find). Overfilled rooms change: two beds make a bedroom a barracks (+5% health, one raid faster), five seats make a kitchen a cafeteria (meals +15%), and too many beds for the room halve its bonus. Living rooms only improve: a big one is a rec room (+50% regeneration, +5% health). Every kind of seat counts in every room. A stove cooks for the team; there can be several kitchens. Whoever has no seat eats standing (+5%); the stove window shows what each man gets and picks who is seated first, then comes the squad. Weapon racks count as storage, repair the team's guns after each raid and steady their aim. Pieces snap to walls and neighbours (`Alt` = free), furniture that came with the house can be moved and counts in rooms, a bought upgrade (pack bench, radio, med station, secure case) is placed right after the purchase and can be moved later, every standing piece can be dragged, workbench, essence lab, generator and table saw included, also in front of doors and windows, and gives way with a noise to the player and to attackers who run into it (barricades and sandbags do not; they have to be broken), the trader's place can be moved (team tab), the player picks which bed is his and can sit and lie down, `C` copies, `Shift` fills a whole room with floor, `Ctrl+Z` takes back up to 40 steps at full price. Dragging a box selects several pieces, `Shift` + click adds or removes one: they move, turn, copy (`C`, price shown) and scrap (`X` twice) together and count as one undo step.
- **Posts and Beds:** The build mode's team tab gives each man a post for sieges: click on floor or sandbags, drag to choose where he looks. He goes there when the siege starts, fights around it, and only leaves it to help a man who is down, when he is wounded in the yard, when sandbags are attacked from behind, or when he cannot get there. A click on a bed makes it his. Men without a post or bed choose for themselves.
- **Room Blueprints:** Seven furnished rooms (bedroom, bunk room, sleeping hall, store room, training room, kitchen, living room) are put down whole in the build mode's rooms tab. [R] turns, [F] leaves the furniture out, [Shift] places more. COPY ROOM takes any room of the house with its walls, doors, floor and furniture; up to 12 copies are kept for all saves. Room and furniture are one price and one undo. Pieces over a limit, without the workbench level or without space stay out and are not paid. Placed over the same empty room, only the furniture is added.
- **Defense View:** The build mode's defense tab marks every way into the house: red is open, yellow is damaged or only a door, green is boarded up. Each shows its health and the men, traps and cameras that cover it. All ranges of cameras, devices and sandbags and all posts are drawn at once. `F` on a window or door, inner doors too, boards it up, repairs it or rebuilds the door, `X` takes the boards off, both at the same prices as by hand. SEAL HOUSE does it for all windows and damaged doors as far as the materials go. Traps from the stash or backpack are placed, moved and taken back whole there. All of it can be undone. `Space` shows the whole house and goes back.
- **Siege Security:** Four devices in the build mode's defense tab. They only work while the generator runs, and each makes a siege burn more fuel (+5 to +15%). Alarm: every wave comes 8 s later and is marked for 6 s. Camera: marks the attackers it sees, up to 45 m, not through walls; the team also notices them from further away. Trap winder: resets sprung bear and chain traps within 16 m, one per 15 s, and all of them before and after a siege. Shock box: wire barricades within 21 m deal 20 more damage and interrupt the attack. While a device is placed, build mode shows its range and the traps or wire it reaches.
- **One Grid:** Floors, walls, doors and shading of old and new rooms share one 64-unit grid; floor always reaches the middle of the wall. The generator shed is a room like any other and can be changed or torn down. Build mode moves the generator and the table saw, indoors or in the yard, and the workbench and the essence lab indoors.
- **Sandbags and Yard Lamps:** Sandbags (240 HP) are a barricade to fire from. Whoever stands within about 5 m behind them, player included, takes 50% less damage from hits across them, and gunmen of the team aim 40% steadier. In a siege every gunman takes the free sandbags that face the attackers, one man each, and goes back into the house when he is wounded, out of ammo or overrun. [G] on sandbags sends the closest gunman there. Guards rest at them on their rounds, and men with repair duty also repair barricades in the yard. Everyone shoots over barricades and devices. Build mode shows which way sandbags face, where the man stands, and whether there is room for him. Yard lamps stand outdoors, light 1.8 times as far, and need the generator.
- **Dirt:** 34 dirty spots at the start, cleaned one by one by holding `E`; some give scraps. Men with the cleaning duty do the same at home, and up to 3 spots each during a raid. New floors and furniture need clean ground. A siege leaves up to 8 new spots of blood and mud.
- **Ammo:** Every magazine holds 20 rounds, in every gun and for every man. A reload takes loose rounds first, then opens a magazine; what does not fit into the gun stays as loose rounds. Any gun can be unloaded and any magazine opened (`R`). Men get and share single rounds.
- **Pinned:** Heavy fire (two shooters, or a burst) keeps a gunman of the team behind his cover, up to 4 s at a time, less with a higher rank.
- **Suppress, Flank, Pincer:** Under ATTACK in the command wheel. SUPPRESS: fires at the cover of a gunman and keeps him behind it for up to 10 s at a time; stops at 3 rounds. FLANK: runs around the enemy and attacks from the side. PINCER: one man suppresses, the others flank. Near misses by anyone, player included, make a gunman duck briefly.
- **Enemy Gunmen:** Three of four gunmen of factions, scavengers and cache guards use cover against an enemy with a gun: 2-3 shots in the open, then 2-4 s behind a tree or corner. A hit sends them back at once. They stay in the open against melee, within 8.5 m and in sieges.
- **Team:** Outsiders can be recruited in a raid (150 CR, one free bed each) and join on extraction. They keep the weapon they are given without wear and use up the ammo they are given. Up to 3 men come along on a raid and take orders (send, attack, hold, follow, single or all); the others stay home and defend it in a siege. A man whose health runs out goes down for 45 s and can be saved once per raid or siege with a bandage, by the player or by another man. Men share when it is quiet: whoever is below 5 rounds gets some from a man with the same ammo and more of it, and a badly hurt man without a bandage gets one from another. Each man carries a gun and a melee weapon and changes between them: he strikes within about 5 m, when he is out of ammo, and whomever he may not shoot. Per man, in the Team panel or on a raid: a rule (free fire; return fire; hold fire until the player attacks or orders an attack, with melee against attackers in reach) and whom he may shoot (gunmen, melee men, mutants, animals; animals are off at first). Last resort: he shoots anything when badly hurt or without a melee weapon. Shots at a target that moves sideways stray up to 14 degrees more, for everyone who is not the player. On a raid a man with a gun fights other gunmen from cover where there is some within about 10 m: he steps out, fires, and loads behind it. Men heal on their own (all health in 300 s, a quarter of that speed in a fight); a bandage gives 50% at once and the rest within 25 s, and they can bandage the player. Holding `G` opens the command wheel with every order. Gamepad: LB+Down opens the wheel (right stick aims, A chooses, RB opens the choices of an order, B goes back), LB+Right holds or follows, LB+Left picks a man; at home the same chords open deploy, build and team, and in build mode Y copies, X scraps, LB undoes and RB repairs. Formations: close, line, ahead, circle. Gunmen step back between shots when an enemy comes at them; wounded men with a bandage dress the wound behind cover. Kills and raids raise the rank (Rookie, Regular, Veteran, Elite): more health, steadier and faster shots. Sent to a container, the men search it and the others within 22 m (5 s each) and carry up to 5 stacks each (Carrier: 8): the most valuable first, ammo for their own gun is loaded. The bags reach the stash on extraction; a dead man drops his. Up to 3 spare bandages per man, for himself or a man who is down. SUPPLY ALL in the Team panel shares out ammo and bandages from storage in turns, squad first, and can do so after every raid and siege (4 of each ammo and 3 bandages stay). Men who hold together each watch another direction. They go for whoever attacks the player first, and enemies they fight off the screen are marked at its edge. On a raid they call out the enemies they see (direction, distance, number) up to 40 m away, Scouts 60 m, 40% less at night, mark those the player does not see, and turn to them. Men who return fire join in for 12 s as soon as the player hits someone. At home, men without a task sit on chairs, armchairs, sofas, benches and stools (rather beside someone), sleep in their own bed (one in three at most), stand at tables and stoves or talk; when the player comes back from a raid, the squad arrives with him and the others come to meet him. Work, a siege or moved furniture gets them up. Duties for the men at home: cleaning, scavenging or repairing barricades with materials from storage (8 s each, or 1 plus 1 per rank during a raid), guarding (up to 2 men walk around the house: 4 less Heat per raid each, attackers within 50 m are marked in a siege) or training at a dummy (2 men per dummy, +2 experience per raid each, up to Veteran). Wounded men stay in bed for 2 raids; dead men stay dead and drop their gear.
- **Meals:** With a working kitchen, MEAL in the Team panel feeds everyone at home from storage: +15% health until the end of the next raid or siege, +20% with two kinds of food. Men fed by one: odd mushroom, potato, egg 1; forest mushroom, bread 2; large odd mushroom, meat 3; jar of meat 4.
- **Mushroom Beds:** Build mode > LIVING, up to 4. One ordinary mushroom plants a bed for good; it bears 2 every 2 raids (large odd mushrooms: 3 raids). `E` plants and picks; a better kind can take the place of the old one right after picking. Men with FARMING duty see to 2 beds each and pick 1 more from each.
- **Mushrooms:** Ordinary ones are food. Essence comes from glowing and night mushrooms, odd meat, insects, red eggs and fish; the oven cooks up to 4 at once.
- **Raid Summary:** One line per man: state, rank, kills, shots, first aid.
- **Trips:** Up to 3 men go into a sector without the player (Team panel > TRIPS) and are back after 1 or 2 raids with finds. Six tasks: **Scavenge**, **Logging** (needs an axe; logs, wood), **Foraging** (food, medicine, mushrooms), **Hunting** (needs a gun with 6 rounds or a trap; meat, hides, trophies, and one mutant pack fewer on the next raid there), **Parts** (metal, tape, gun parts) and **Scouting** (no finds; enemies, camp and stashes on the map of the next raid there). A man brings more with the right tool in hand (axe, sickle or knife, gun, shovel) and after 2 and 4 trips for the same task. Each man takes 1 supply along (2 with `CARRIES +4`): traps, toolbox, lockpick, gasoline or lights for more finds, bread or a vest against wounds, a flare against going missing. The panel shows strength, finds, and the chance of wounds or of going missing for the picked party. A party can be called back until the next raid. A missing man lies in that sector for 3 raids: he is on the raid map, gets up with a bandage from the player or a squad man, and comes home on extraction. Another party can find him too.
- **Secure Case:** Combat-vulnerable mid-raid secure pouch persisted through crash-safe checkpoints.

---

## Quick Install (For Players)

### Installer (Steam and GOG)

1. Close Darkwood and run `DarkwoodExtraction-v<version>-Setup.exe` from [Releases](https://github.com/Kierkegaardist/darkwood-extraction/releases).
2. Pick the Steam or GOG copy, or `OTHER FOLDER`.

It adds BepInEx 5.4.23.6 if BepInEx 5 is missing or older than 5.4.23. Run a newer setup to update. Uninstall through Windows Settings > Apps: saves and other mods stay, and BepInEx is only removed if the installer added it and no other mod uses it.

The setup is not code-signed, so Windows SmartScreen may show a warning.

### Manual

1. **Install BepInEx 5 (x64):**
   - Download **BepInEx 5.4.23.x (win_x64)** from [BepInEx Releases](https://github.com/BepInEx/BepInEx/releases).
   - Extract it into your Darkwood folder (where `Darkwood.exe` is), typically:
     - Steam: `C:\Program Files (x86)\Steam\steamapps\common\Darkwood\`
     - GOG: `C:\GOG Games\Darkwood\` or `C:\Program Files (x86)\GOG Galaxy\Games\Darkwood\`
   - Launch Darkwood once and close it so BepInEx creates `BepInEx\plugins\`.
2. **Install Darkwood: Extraction:**
   - Download `DarkwoodExtraction-v0.7.5.zip` or the latest release zip from this repo's [Releases](https://github.com/Kierkegaardist/darkwood-extraction/releases) page.
   - Extract the zip into `<Darkwood>\BepInEx\plugins\` so you end up with:
     ```
     BepInEx\plugins\DarkwoodExtraction\Extraction.Plugin.dll
     BepInEx\plugins\DarkwoodExtraction\Extraction.Domain.dll
     BepInEx\plugins\DarkwoodExtraction\Extraction.Persistence.dll
     BepInEx\plugins\DarkwoodExtraction\content\*.json
     BepInEx\plugins\DarkwoodExtraction\content\art\*.png
     ```
3. **Launch Darkwood** and choose **Extraction** from the main menu.

---

## Key Controls

| Input | Action |
|---|---|
| `V` or `LB + D-pad Up` | Open / close **Secure Case** |
| `M` | Open sector map |
| `B` | Hideout: open / close **Build** mode |
| `T` | Hideout: open / close **Team** panel. Raid / siege: pick one man or everyone |
| `G` | Raid / siege: send the picked men to the cursor, or attack the enemy there. Raid: search the container there, or drop the bag of the man there |
| `G` (hold) | Raid / siege: command wheel. Let go on an order to give it, in the middle to cancel. Click switches targets and picks men |
| `ALT + G` | Raid / siege: plan. Adds a step (go, attack, search; up to 4 a man) for the picked men; `G` adds more, `N` makes the last stop wait for nobody, for all men or for a signal, `B` sets the fire rule from that step on (own, hold, return, free), `L` turns the man there to the pointer, `H` starts every man at once and gives the signal later. Clear or cancel in the wheel under PLAN |
| `H` | Raid / siege: hold position / follow |
| `B` | Raid / siege: fire rule (free, return, hold) |
| `N` | Raid / siege: formation of the men who follow (close, line, ahead, circle) |
| `E` (hold) | Hideout: clean the spot in front of you. Raid / siege: bandage a man of yours, or hand 6 rounds to one who is short |
| `R` (in the inventory) | Unload the gun or open the magazine under the cursor |
| Left click | Raid: recruit an outsider, bandage a wounded outsider |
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

```powershell
# Build the installer (needs Inno Setup 6; downloads BepInEx and checks its SHA256)
installer\build.ps1
```

This repository contains **only mod source, JSON content configs, and tests** — no Darkwood or BepInEx binaries. The installer on the Releases page includes unmodified [BepInEx](https://github.com/BepInEx/BepInEx) (LGPL-2.1).
