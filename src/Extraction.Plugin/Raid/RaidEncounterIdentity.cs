using System.Collections.Generic;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using InventoryRandomPreset = global::InventoryRandomPreset;
    using NPC = global::NPC;

    public enum EncounterOrigin
    {
        DaytimePatrol,
        HvtBoss,
        HvtGuard,
        TransmissionGuard,
        NightPursuit,
        PoiDefender,
        FieldCacheGuard
    }

    public enum EncounterLootPolicy
    {
        AllowSalvageAndCorpse,
        DenyAll
    }

    /// <summary>
    /// Marks a character this mod spawned. Every encounter patch does nothing without it, so native characters
    /// keep their vanilla behaviour.
    /// </summary>
    public sealed class RaidEncounterIdentity : MonoBehaviour
    {
        public const string ScavCategory = "scav";
        public const string MutantCategory = "mutant";

        public string RunId = string.Empty;
        public long SessionGenerationId;
        public string EncounterId = string.Empty;
        public string SpawnId = string.Empty;
        public EncounterOrigin Origin;
        public EncounterLootPolicy LootPolicy;
        public bool KillCreditEligible;
        public bool IsHvt;
        public string HvtName = string.Empty;
        public string CategoryTag = MutantCategory;
        public string DropTierId = string.Empty;
        public string FactionId = string.Empty;
        public string GuardedCacheId = string.Empty;
        public bool LastAttackerIsPlayer;
        public float LastPlayerHitTime = float.NegativeInfinity;
        public bool TerminalProcessed;

        /// <summary>Set by Character.removeMe, which calls die() on characters that merely despawn.</summary>
        public bool Despawning;

        /// <summary>The banshee blew itself up. Never a player kill, however recently the player hit it.</summary>
        public bool SelfDestructed;

        /// <summary>
        /// Native loot was removed at spawn, so anything in the inventory by now is the player's own
        /// (thrown knives stick in the target and move into its inventory).
        /// </summary>
        public bool NativeLootRemoved;

        public static RaidEncounterIdentity Attach(
            Character character,
            long sessionGenerationId,
            string encounterId,
            string spawnId,
            EncounterOrigin origin,
            EncounterLootPolicy lootPolicy,
            string categoryTag,
            string dropTierId)
        {
            return Attach(character, sessionGenerationId, encounterId, spawnId, origin, lootPolicy, categoryTag, dropTierId, string.Empty);
        }

        public static RaidEncounterIdentity Attach(
            Character character,
            long sessionGenerationId,
            string encounterId,
            string spawnId,
            EncounterOrigin origin,
            EncounterLootPolicy lootPolicy,
            string categoryTag,
            string dropTierId,
            string factionId)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (identity == null)
                identity = character.gameObject.AddComponent<RaidEncounterIdentity>();

            var coordinator = PluginServices.Coordinator;
            var profile = coordinator != null ? coordinator.CurrentProfile : null;
            identity.RunId = profile != null && profile.ActiveRun != null ? profile.ActiveRun.RunId : string.Empty;
            identity.SessionGenerationId = sessionGenerationId;
            identity.EncounterId = encounterId ?? string.Empty;
            identity.SpawnId = spawnId ?? string.Empty;
            identity.Origin = origin;
            identity.LootPolicy = lootPolicy;
            identity.KillCreditEligible = true;
            identity.CategoryTag = categoryTag;
            identity.DropTierId = dropTierId ?? string.Empty;
            identity.FactionId = factionId ?? string.Empty;

            if (lootPolicy == EncounterLootPolicy.DenyAll)
                identity.RemoveNativeLoot();
            return identity;
        }

        /// <summary>
        /// Stops every native loot roll on this character and, the first time, empties what was already rolled.
        /// Safe before Awake-time initialisers have run: InventoryRandom.init only rolls when spawnedItems is false.
        /// </summary>
        public void RemoveNativeLoot()
        {
            foreach (InventoryRandom roll in GetComponentsInChildren<InventoryRandom>(true))
            {
                roll.disabled = true;
                roll.spawnedItems = true;
                // A forced roll ignores "disabled", so it must find nothing to roll either.
                roll.presets = new List<InventoryRandomPreset>();
                roll.permittedItems = new List<PermittedItem>();
                roll.enabled = false;
            }

            NPC npc = GetComponent<NPC>();
            if (npc != null)
            {
                npc.deathInventory = null;
                npc.deathInventoryChapter2 = null;
            }

            if (NativeLootRemoved)
                return;
            NativeLootRemoved = true;
            foreach (Inventory inventory in GetComponentsInChildren<Inventory>(true))
            {
                inventory.init();
                inventory.clear();
            }
        }

        /// <summary>Vanilla human prefabs are the Villager and Redneck families; everything else counts as a mutant.</summary>
        public static string CategoryForPrefab(string prefabName)
        {
            return IsHumanPrefab(prefabName) ? ScavCategory : MutantCategory;
        }

        public static bool IsHumanPrefab(string prefabName)
        {
            return !string.IsNullOrEmpty(prefabName)
                && (prefabName.StartsWith("Villager", System.StringComparison.OrdinalIgnoreCase)
                    || prefabName.StartsWith("Redneck", System.StringComparison.OrdinalIgnoreCase));
        }
    }
}
