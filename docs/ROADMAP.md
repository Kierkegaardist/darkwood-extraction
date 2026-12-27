# Darkwood: Extraction — Long-Term Roadmap

## North Star
Connect the existing systems (four sectors, four merchant-tied factions, economy, radio, sieges, weather, crafting, Essence Oven, quests) so they **interact unpredictably** and players come back from raids with unscripted stories — while keeping **the forest itself as the most dangerous faction**.

> **Pre-requisite before starting new pillars:** Live playtest and polish pass on what is already shipped (D1–D4, E1–E4, Table Saw, Essence Oven, no-rotting, and Milestone 15 Factions — specifically sprite tint strength, floating HUD tag offsets/legibility, weapon handling, sound mix, UI consistency, enemy AI balance, and economy pacing).

---

## Pillar 1 — Living Faction War (Dynamic Territory Control)
Each of the four factions starts dominant on its home map (`trader` Dry Meadow, `piotrek` Silent Forest, `wolfman` Old Woods, `the_three` The Swamp), and control shifts over the campaign.

| Control | Effects |
|---|---|
| **Dominant (70–100%)** | Fortified camps, frequent patrols, plentiful supplies |
| **Contested (40–69%)** | Checkpoints, ambushes, frequent firefights |
| **Losing control (10–39%)** | Desperate squads, abandoned positions, scarce supplies |
| **Overrun (0–9%)** | Rival occupation or mutant infestation |

**Player & world drivers:**
- Wiping out a patrol shifts ground to rivals (e.g., hurting Salvagers helps The Pack).
- Supplying a faction (e.g., delivering ammo to Couriers) equips its next patrol better.
- Killing a commander leaves territory vulnerable.
- Ignoring mutant pressure causes human factions to retreat over time.
- Restrained off-screen drift advances the war while the player raids elsewhere.

**Darkwood engine notes & guardrails:**
- Clean fit on top of `CampaignProfile`, `EncounterDirector`, `RaidConditionService`, and `DeployBriefingPanel` — no fragile Unity AI overhaul required.
- Add **anti-softlock bounds** (slow rubber-band floor or guaranteed supply recovery missions) so a map never becomes permanently unplayable or economically starved.
- Keep `EncounterDirector` seeded deterministically per raid, adjusting patrol counts/composition/stash ownership by the territory snapshot frozen at deployment.

---

## Pillar 2 — Intelligence System (Radio, Documents & Intel Board)
Turn **information itself into loot** and tie the other systems together.

- **Physical radio & intelligence board** in the hideout.
- **Intercepted transmissions** tied directly to real events happening in the raid (e.g., lost eastern patrol near a broken tractor, northern-road shipment with two escorts, eerie `"UNKNOWN"` warnings).
- Higher faction standing unlocks clearer/better intel; Field Radio upgrades enable intercepting rival transmissions.
- **Lootable intel documents** on dead scavs reveal unmarked Field Stashes and planned operations.
- **Creepy untraceable `"UNKNOWN"` signals** that do not belong to any faction (hooks directly into *False Distress* and Endgame mystery).

**Darkwood engine notes & guardrails:**
- Very high payoff for medium complexity — builds straight onto `LastTransmissionDirector`, `EncounterDirector`, `RaidHudOverlay` banners/toasts, and `QuartermasterPanel`.
- Store active raid event summaries alongside `EncounterDirector` spawns so intercepts always match real world coordinates and landmarks.

---

## Pillar 3 — Dynamic Horror Events ("Make the Forest Terrifying Again")
As players unlock better guns, armor, and faction ties, preserve Darkwood's dread.

| Event | What Happens |
|---|---|
| **The Silence** | Ambient wildlife disappears; even human patrols go unusually quiet |
| **The Migration** | Large groups of mutants move across the sector |
| **False Distress** | A radio transmission lures the player toward something imitating a human survivor |
| **The Bloom** | Valuable Essence mushrooms appear in heavily infested areas |
| **Blackout** | Artificial light sources begin failing across the sector |
| **The Hunt** | Something powerful tracks the player through the woods |
| **The Massacre** | A freshly slaughtered faction patrol discovered with its killer still nearby |

**Darkwood engine notes & guardrails:**
- **No HUD pill, objective marker, or explanation** for the dread events — players should simply notice something is wrong.
- Leverages existing systems: `RaidAtmosphereController`, `LastTransmissionDirector`, native `Light2D` toggling, mushroom/specimen catalogs (already non-rotting), and `EncounterDirector` / `NightfallDirector`.
- Keep horror events gated/weighted separately from `RaidConditionService` weather so they can layer cleanly and never break settlement fairness.

---

## Pillar 4 — Scavs With Actual Lives (Squad Objectives)
Move scavs beyond static combat/patrol encounters by giving squads distinct goals:

- **Scavenging parties** — search buildings, collect loot, and attempt to extract.
- **Hunters** — track mutants and harvest remains.
- **Convoys** — transport valuable supplies between camps.
- **Raiders** — deliberately attack rival positions.
- **Wounded survivors** — retreat from combat and seek shelter.
- **Bounty hunters** — pursue players with very low standing.

*(Signature emergent story: walk into a house another squad already looted, catch them slipping out the back carrying the haul, and choose whether to follow, ambush, or let friendly allies go.)*

**Darkwood engine notes & guardrails:**
- **Key engine constraint (`WorldGrid` culling):** Darkwood deactivates distant characters until the player approaches, so full physical off-screen AI simulation won't run across the whole 7×7 grid.
- **Practical hybrid design:**
  - Run a lightweight **abstract simulation** (timers/positions/looted-house state) in C# while squads are culled.
  - Materialize visible state when the player arrives (e.g., containers already opened, bodies left behind, fleeing/looting `AIPath` waypoints, active convoy escorts).
  - *Bounty hunters* and *Raiders* can spawn/route cleanly using existing `EncounterDirector` + `FactionCombatAdapter` hostility rules.
- Keep `RaidWorldUtil` / `EncounterPatches` death & loot attribution safe so off-screen/ambient deaths never double-drop or corrupt kill credit.

---

## Pillar 5 — Persistent Named Survivors (Veteran / Nemesis Roster)
A tight roster (e.g., **8–12** named faction veterans persisted in `CampaignProfile`, such as *Marek — The Salvagers: veteran, shotgun, 3 raids survived, limp, recognizes you*).

- Survivors persist across raids, acquire gear, suffer lasting wounds/traits, gain experience, and die permanently.
- Commanders can emerge organically from surviving veterans (connecting into Pillar 1 territory vulnerability).
- **Hostile nemesis payoff:** track `LastKiller` on KIA so the player can later encounter the scav who killed them carrying their **lost weapon** (carefully preserving item-conservation rules so insurance/reclaim cannot duplicate items).
- **Friendly recognition:** recurring allies remember past raids and mutual mutant fights.

**Darkwood engine notes & guardrails:**
- Requires a new persisted roster section + reader milestone bump in `JsonCampaignStore`.
- **Important economy/conservation check:** any "reclaim lost weapon from killer" mechanic must reconcile explicitly with `RaidInsurancePolicy` so insured items are never duplicated (e.g., only unrecovered/uninsured KIA gear transfers to the killer's trophy slot).
- Keep the roster small so players actually remember names and faces.

---

## Pillar 6 — Physical, Evolving Hideout
Move progression out of menus and into `med_hideout_04` so the base visually tells the story of the campaign:

- Purchased upgrades/furniture physically appearing inside the hideout.
- Expanding workshop.
- Weapon racks displaying collected firearms/melee gear.
- Trophy wall displaying defeated HVTs (*The Packmaster*, *The Poacher Captain*, *The Alpha Stalker*, *The Drowned*).
- Functioning radio station and map table reflecting changing faction territory.
- Merchants setting up permanent stalls at high standing.
- Friendly faction guards occasionally patrolling/defending the perimeter (at Friendly `3+`).
- Later stretch: mushroom cultivation greenhouse and a rescueable survivor who becomes the mechanic.

**Darkwood engine notes & guardrails:**
- Requires **pre-surveyed placement anchors** inside `med_hideout_04` (similar to the south window seal audit) so spawned props never stack, block doors/pathing, or clip into stations.
- Keep physical displays strictly visual projections of `CampaignProfile` — no native container persistence.

---

## Pillar 7 — Campaign Endgame & Four Faction Endings
Give players with full gear, upgrades, and credits a reason to push toward a climax built around **why nobody can leave the forest**:

- **The Trader (Couriers)** — establish a sustainable sanctuary.
- **Piotrek (Salvagers)** — escape mechanically.
- **Wolfman (The Pack)** — hunt whatever controls the forest.
- **The Three (Swampfolk)** — understand and embrace the forest.
- Each merchant holds part of the truth; final expedition requires preparation, rare gear, intelligence, and faction support.
- Always allow continuing in endless sandbox mode after reaching an ending.

**Darkwood engine notes & guardrails:**
- Build last so it can draw directly on Territory, Intel, Horror events, Veterans, and existing 16-step questlines.
- Reuse `chapter1` assets and existing safe-isolation architecture (never load `chapter2` directly or touch vanilla `1_4Save`).

---

## Recommended Build Order (Engine-Grounded)

| Order | Pillar | Why Here | Impact | Complexity |
|---|---|---|---|---|
| **0** | **Live Playtest & Polish Pass** | Validate tints, floating tags, combat feel, audio, UI & economy on all shipped features (D1–D4, E1–E4, Saw, Oven, M15) before piling on new systems | Essential | Low–Medium |
| **1** | **Living Faction War (Territory)** | Pure domain + `EncounterDirector` hookup; immediately makes every raid feel connected and sets up Intel & Endings | Very High | Medium–High |
| **2** | **Intelligence System** | Cheap leverage over existing radio/banners/logs; makes Territory & hidden world events legible and exciting | Very High | Medium |
| **3** | **Dynamic Horror Events** | High atmosphere payoff using `RaidAtmosphereController`, `Light2D`, and spawns; protects Darkwood's horror identity | Very High | Medium |
| **4** | **Scavs With Actual Lives** | Hybrid abstract off-screen sim + on-screen `AIPath`/looted-house projection around `WorldGrid` culling | Very High | High |
| **5** | **Persistent Named Survivors** | Tight 8–12 veteran roster + safe `LastKiller` gear link reconciled with insurance | High | High |
| **6** | **Physical Evolving Hideout** | Pre-surveyed `med_hideout_04` visual anchors driven by `CampaignProfile` | High | High |
| **7** | **Campaign Endgame (4 Endings)** | Synthesizes Territory, Intel, Veterans, Horror, and questlines; allows endless play after | High | Very High |
