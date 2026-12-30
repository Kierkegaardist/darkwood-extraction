using System;
using System.Collections.Generic;
using System.Reflection;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using CustomCursorAction = global::CustomCursorAction;
    using Door = global::Door;
    using EventTrigger = global::EventTrigger;
    using EventTriggers = global::EventTriggers;
    using ExperienceMachine = global::ExperienceMachine;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using Generator = global::Generator;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using Item = global::Item;
    using Location = global::Location;
    using Locked = global::Locked;
    using NPC = global::NPC;
    using OnSelected = global::OnSelected;
    using Padlock = global::Padlock;
    using Saw = global::Saw;
    using Selectable = global::Selectable;
    using Workbench = global::Workbench;

    /// <summary>Unseals approved raid locations before sector capture, then neutralises stations, NPCs, triggers and keyed locks.</summary>
    /// <remarks>
    /// Distant locations are inactive, so everything here works on inactive objects. The raid world is thrown away
    /// afterwards, so nothing needs restoring.
    /// </remarks>
    public sealed class RaidSceneSanitizer : IRaidSceneSanitizer
    {
        private const float SweepMargin = 500f;
        private const string DustPrefix = "dust_particle";

        /// <summary>Places whose triggers only run story scenes, under both their border scene and Location names.</summary>
        private static readonly HashSet<string> ScriptedLocationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "border_main_trainWreck_01",
            "big_trainWreck_01",
            "border_main_wolfmanHideout_01",
            "med_wolfmanHideout_01",
            "med_musican_house_01", // the game's own spelling
            "med_mushroomGranny_01",
            "med_maskFamily_01",
            "border_doctor_01",
            "med_borderDoctor_01"
        };

        /// <summary>Places with a way into another map. Every prompt that uses a custom cursor is removed there.</summary>
        private static readonly HashSet<string> EntranceLocationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "med_bunker_enter_01",
            "big_church_ruins_01",
            "sub_mi17_01",
            "sub_burned_01",
            "sub_border_dziura_01"
        };

        /// <summary>Private and parameterless. It tags the doorway by whether the door is still locked.</summary>
        private static readonly MethodInfo DoorSetPathfindingClosed = AccessTools.Method(typeof(Door), "setPathfindingClosed", Type.EmptyTypes);

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Location> _unsealedLocations = new List<Location>();
        private ISectorContainment _sector;

        public RaidSceneSanitizer(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public void UnsealApprovedLocations(RaidDefinition raid)
        {
            _unsealedLocations.Clear();
            RaidMapLayoutConfig layout = raid?.MapLayout;
            if (layout == null || !layout.UnsealPlayerBaseLocations || layout.UnsealLocationIds == null || layout.UnsealLocationIds.Count == 0)
                return;

            HashSet<string> approved = new HashSet<string>(layout.UnsealLocationIds, StringComparer.OrdinalIgnoreCase);
            foreach (Location location in Resources.FindObjectsOfTypeAll<Location>())
            {
                if (location == null || !location.gameObject.scene.IsValid() || !approved.Contains(SectorLayout.CleanName(location.name)))
                    continue;
                location.playerBase = false;
                location.hideoutId = 0;
                _unsealedLocations.Add(location);
            }

            _diagnostics?.LogInfo("Scene sanitizer: unsealed " + _unsealedLocations.Count + " player base locations.");
        }

        public void SanitizeRaidWorld(long sessionGenerationId, RaidDefinition raid, ISectorContainment sector, int worldSeed)
        {
            if (sector == null || !sector.IsInitialized || raid == null)
                return;
            // Leave sectors without a custom map layout untouched.
            if (raid.MapLayout == null || !raid.MapLayout.Enabled)
                return;

            _sector = sector;
            int stations = 0, npcs = 0, triggers = 0, hatches = 0, locks = 0, doors = 0;
            bool passed = Run("stations", () => stations = DisableStations());
            passed &= Run("npcs", () => npcs = DisableStoryNpcs());
            Run("dust", ThinDust);
            // After the story characters and before their triggers: it still needs to see what the events are about.
            passed &= Run("native encounters", () => NativeEncounterStripper.Run(
                _diagnostics, PluginServices.Catalog?.Raids?.NativeEncounters, worldSeed, at => sector.IsPointInSector(at.x, at.z, SweepMargin)));
            passed &= Run("triggers", () => DisableStoryTriggers(out triggers, out hatches));
            passed &= Run("locks", () => OpenLocks(out locks, out doors));
            _sector = null;

            _diagnostics?.RecordCheck("scene_sanitizer", "sanitized", passed,
                _unsealedLocations.Count + " locations unsealed, " + stations + " stations, " + npcs + " NPCs, "
                + triggers + " triggers and " + hatches + " hatches disabled, " + locks + " locks opened, " + doors + " doors retagged");
        }

        public void Cleanup()
        {
            _unsealedLocations.Clear();
            _sector = null;
            NativeEncounterStripper.Forget();
        }

        // ---- Stations and NPCs ----

        /// <summary>
        /// Dust that computes its whole past in one frame when its landmark wakes up: 130 ms at the Mushroom House. The
        /// landmark wakes long before it is in sight, so the dust has time to gather by itself.
        /// </summary>
        private void ThinDust()
        {
            int thinned = 0;
            foreach (ParticleSystem dust in FindInSector<ParticleSystem>())
            {
                ParticleSystem.MainModule main = dust.main;
                if (!main.prewarm || !dust.name.StartsWith(DustPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                main.prewarm = false;
                thinned++;
            }

            _diagnostics?.LogInfo("Scene sanitizer: " + thinned + " dust clouds gather by themselves.");
        }

        private int DisableStations()
        {
            int count = DisableStations<Workbench>(null);
            count += DisableStations<Saw>(null);
            count += DisableStations<Generator>(null);
            // Its own Start would switch off light, sound and ward, but never runs once the component is disabled.
            count += DisableStations<ExperienceMachine>(machine => machine.disable());
            return count;
        }

        private int DisableStations<T>(Action<T> beforeDisable) where T : MonoBehaviour
        {
            int count = 0;
            foreach (T station in FindInSector<T>())
            {
                if (beforeDisable != null)
                    Guard(typeof(T).Name, () => beforeDisable(station));
                Guard(typeof(T).Name, () =>
                {
                    RemovePrompt(station.gameObject);
                    station.enabled = false;
                    count++;
                });
            }

            return count;
        }

        /// <summary>
        /// Only story characters, traders and talking props carry an NPC component. Native enemies, including the
        /// pigshed villagers and the mutant pig, do not. The component has to stay on the object: Character.npc is
        /// what keeps the doctor and the wolfman from attacking on sight.
        /// </summary>
        private int DisableStoryNpcs()
        {
            int count = 0;
            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            foreach (NPC npc in FindInSector<NPC>())
            {
                Guard("NPC", () =>
                {
                    if (npc.GetComponent<RaidEncounterIdentity>() != null)
                        return;

                    // Living story/trader NPCs (Piotrek, Wolfman, Doctor) are removed so they cannot be killed
                    // for vanilla firearms/trade goods or reactivated when entering a location.
                    // Static props (PigshedLever, Mirror) carry a Character component too, so exempt them by name.
                    if (npc.GetComponent<Character>() != null && !IsStaticNpcProp(npc.name))
                    {
                        npc.gameObject.SetActive(false);
                        Guard("NPC.inventory", () =>
                        {
                            foreach (Inventory inv in npc.GetComponentsInChildren<Inventory>(true))
                                inv.clear();
                        });
                        Guard("NPC.random", () =>
                        {
                            foreach (InventoryRandom rand in npc.GetComponentsInChildren<InventoryRandom>(true))
                            {
                                rand.disabled = true;
                                rand.spawnedItems = true;
                            }
                        });
                        if (spawner != null)
                            spawner.spawnedCharacters.Remove(npc.gameObject);
                        UnityEngine.Object.Destroy(npc.gameObject);
                        count++;
                        return;
                    }

                    // Static talking props (oven, pigshed lever/mirror): keep the NPC component in place so
                    // native references stay valid, and disable interaction.
                    npc.disabled = true;
                    npc.enabled = false;
                    if (npc.GetComponent<Item>() != null || npc.GetComponent<CustomCursorAction>() != null)
                        RemovePrompt(npc.gameObject);
                    count++;
                });
            }

            return count;
        }

        private static bool IsStaticNpcProp(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return name.IndexOf("pigshedlever", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("mirror", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Darkwood looks these components up with GetComponent, which also finds disabled ones, so they have to go.
        /// Without a Selectable the player cannot select an object at all; the game removes prompts the same way.
        /// Item and colliders stay, so the object remains solid and can still be hit.
        /// </summary>
        private static void RemovePrompt(GameObject go)
        {
            Item item = go.GetComponent<Item>();
            if (item != null)
                item.isSelectable = false;

            Remove(go.GetComponent<Selectable>());
            Remove(go.GetComponent<CustomCursorAction>());
            Remove(go.GetComponent<OnSelected>());
        }

        private static void Remove(Component component)
        {
            if (component != null)
                UnityEngine.Object.Destroy(component);
        }

        // ---- Story triggers ----

        private void DisableStoryTriggers(out int triggers, out int hatches)
        {
            HashSet<Transform> scripted = new HashSet<Transform>();
            HashSet<Transform> entrances = new HashSet<Transform>();
            HashSet<Transform> unsealed = new HashSet<Transform>();
            foreach (Location location in FindInSector<Location>())
            {
                string id = SectorLayout.CleanName(location.name);
                string sceneId;
                Transform borderScene = SectorLayout.FindBorderScene(location.transform, out sceneId);
                if (ScriptedLocationIds.Contains(sceneId) || ScriptedLocationIds.Contains(id))
                    scripted.Add(borderScene != null ? borderScene : location.transform);
                else if (EntranceLocationIds.Contains(id))
                    entrances.Add(location.transform);
                else if (_unsealedLocations.Contains(location))
                    unsealed.Add(location.transform);
            }

            int triggerCount = 0;
            int hatchCount = 0;
            foreach (Transform root in scripted)
                Guard("scripted location", () => triggerCount += DisableTriggers(root, false));
            foreach (Transform root in entrances)
                Guard("entrance", () => SealEntrances(root, true, ref triggerCount, ref hatchCount));
            // The farm hideout has a shortcut hole that works like the bunker hatch.
            foreach (Transform root in unsealed)
                Guard("unsealed location", () => SealEntrances(root, false, ref triggerCount, ref hatchCount));

            triggers = triggerCount;
            hatches = hatchCount;
        }

        /// <summary>
        /// The sector already disables the transition events themselves, but their triggers also fire events that
        /// black out the screen and lock input for the trip.
        /// </summary>
        private static void SealEntrances(Transform root, bool everyCursorAction, ref int triggers, ref int hatches)
        {
            foreach (CustomCursorAction action in root.GetComponentsInChildren<CustomCursorAction>(true))
            {
                if (!everyCursorAction && !LeadsAway(action))
                    continue;
                RemovePrompt(action.gameObject);
                hatches++;
            }

            triggers += DisableTriggers(root, true);
        }

        private static bool LeadsAway(CustomCursorAction action)
        {
            foreach (GameEvents events in action.GetComponentsInChildren<GameEvents>(true))
            {
                if (HasTransition(events))
                    return true;
            }

            EventTriggers owner = action.GetComponent<EventTriggers>();
            if (owner == null || owner.eventTriggers == null)
                return false;
            foreach (EventTrigger trigger in owner.eventTriggers)
            {
                if (trigger != null && IsTransitionTrigger(owner, trigger))
                    return true;
            }

            return false;
        }

        private static int DisableTriggers(Transform root, bool transitionsOnly)
        {
            int count = 0;
            foreach (EventTriggers owner in root.GetComponentsInChildren<EventTriggers>(true))
            {
                if (owner.eventTriggers == null)
                    continue;
                foreach (EventTrigger trigger in owner.eventTriggers)
                {
                    if (trigger == null || trigger.disabled || (transitionsOnly && !IsTransitionTrigger(owner, trigger)))
                        continue;
                    trigger.disabled = true;
                    count++;
                }
            }

            return count;
        }

        private static bool IsTransitionTrigger(EventTriggers owner, EventTrigger trigger)
        {
            return HasTransition(trigger.gameEvents) || HasTransition(trigger.gameEventsExit) || HasTransition(trigger.gameEventsElse)
                || (trigger.gameEvents == null && trigger.getGameEventsFromMe && HasTransition(owner.GetComponent<GameEvents>()));
        }

        private static bool HasTransition(GameEvents group)
        {
            if (group == null || group.events == null)
                return false;
            foreach (GameEvent gameEvent in group.events)
            {
                if (gameEvent != null && BiomeRaidSector.IsTransition(gameEvent.type))
                    return true;
            }

            return false;
        }

        // ---- Locks ----

        /// <summary>
        /// Keys and padlock codes come from the campaign, so those locks are opened. Locks without a key type stay:
        /// they take a lockpick.
        /// </summary>
        private void OpenLocks(out int locks, out int doors)
        {
            int opened = 0;
            HashSet<Door> affected = new HashSet<Door>();
            foreach (Locked locked in FindInSector<Locked>())
            {
                if (!locked.locked || string.IsNullOrEmpty(locked.keyType))
                    continue;
                Guard("keyed lock", () =>
                {
                    locked.unlock();
                    opened++;
                    AddDoor(locked, affected);
                });
            }

            foreach (Padlock padlock in FindInSector<Padlock>())
            {
                if (!padlock.locked)
                    continue;
                Guard("padlock", () =>
                {
                    // Not "manually": that path fires triggers, closes the padlock screen and unpauses the game.
                    padlock.unlock(false);
                    opened++;
                    AddDoor(padlock, affected);
                });
            }

            locks = opened;
            doors = RefreshDoorTags(affected);
        }

        private static void AddDoor(Component locked, HashSet<Door> doors)
        {
            Door door = locked.GetComponent<Door>();
            if (door == null && locked.transform.parent != null)
                door = locked.transform.parent.GetComponent<Door>();
            if (door != null)
                doors.Add(door);
        }

        /// <summary>Replaces the locked tag (9) with the plain closed-door tag (7). Open doorways keep their tag.</summary>
        private int RefreshDoorTags(HashSet<Door> doors)
        {
            if (doors.Count == 0)
                return 0;
            if (DoorSetPathfindingClosed == null)
                throw new MissingMethodException("Door", "setPathfindingClosed");

            int refreshed = 0;
            foreach (Door door in doors)
            {
                if (door.opened || door.destroyed)
                    continue;
                Guard("door", () =>
                {
                    DoorSetPathfindingClosed.Invoke(door, null);
                    refreshed++;
                });
            }

            // Graph updates are queued; the spawn and route checks that follow need them now.
            if (refreshed > 0 && AstarPath.active != null)
                AstarPath.active.FlushGraphUpdates();
            return refreshed;
        }

        // ---- Helpers ----

        private List<T> FindInSector<T>() where T : Component
        {
            List<T> found = new List<T>();
            foreach (T component in Resources.FindObjectsOfTypeAll<T>())
            {
                // Prefab assets are listed too; they belong to no scene.
                if (component == null || !component.gameObject.scene.IsValid())
                    continue;
                Vector3 position = component.transform.position;
                if (_sector.IsPointInSector(position.x, position.z, SweepMargin))
                    found.Add(component);
            }

            return found;
        }

        /// <summary>Runs one whole step. A failure is logged and never stops the deployment.</summary>
        private bool Run(string step, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Scene sanitizer: step '" + step + "' failed: " + ex);
                return false;
            }
        }

        /// <summary>Handles one object, so an odd prefab does not cost the rest of its step.</summary>
        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Scene sanitizer: " + what + " skipped: " + ex.Message);
            }
        }
    }
}
