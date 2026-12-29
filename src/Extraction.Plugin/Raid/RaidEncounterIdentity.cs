using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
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
        FieldCacheGuard,
        /// <summary>A random group at one of the sector's places.</summary>
        LandmarkEncounter,
        /// <summary>Lives at the base of his faction.</summary>
        BaseResident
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
        /// <summary>Set for every boss, also for one that is no HVT.</summary>
        public string BossId = string.Empty;
        public string CategoryTag = MutantCategory;
        public string DropTierId = string.Empty;
        public string FactionId = string.Empty;
        public string GuardedCacheId = string.Empty;
        public bool LastAttackerIsPlayer;
        public float LastPlayerHitTime = float.NegativeInfinity;
        /// <summary>Who hurt him last, unless it was the player or one of his men.</summary>
        public RaidEncounterIdentity LastAttacker;
        public bool TerminalProcessed;

        /// <summary>Set by Character.removeMe, which calls die() on characters that merely despawn.</summary>
        public bool Despawning;

        /// <summary>The banshee blew itself up. Never a player kill, however recently the player hit it.</summary>
        public bool SelfDestructed;

        /// <summary>Share of the damage he takes from mutants. Hunters know what they are doing.</summary>
        public float MutantDamageTaken = 1f;

        /// <summary>He has fallen back and sees to his wounds.</summary>
        public bool Wounded;

        /// <summary>Who he is in the campaign. Null for bosses, animals and siege attackers.</summary>
        public Person Person;

        /// <summary>The player has hurt him during this raid.</summary>
        public bool HitByPlayer;

        /// <summary>The player has helped him during this raid.</summary>
        public bool Helped;

        /// <summary>The player has seen to his wounds during this raid.</summary>
        public bool Treated;

        /// <summary>By how much closer he has come to the player during this raid.</summary>
        public int RaidBond;

        /// <summary>The player has made him hand over his things. He has nothing more to say to him.</summary>
        public bool Robbed;

        /// <summary>Of a boss's crew: his faction neither sends nor misses him.</summary>
        public bool IsRenegade;

        /// <summary>The boss that lives at its place, whom the player's men let be until the fight is on.</summary>
        public bool IsResident;

        /// <summary>Leads his faction from its base.</summary>
        public bool IsChief;

        /// <summary>Leads the attack on the hideout or on a base.</summary>
        public bool IsLeader;

        /// <summary>Held in the base of another faction.</summary>
        public bool IsPrisoner;

        /// <summary>One of the player's own men.</summary>
        public bool IsTeammate;

        /// <summary>He has gone for the player in this raid.</summary>
        public bool CameAfterPlayer;

        public bool IsOutsider
        {
            get { return Person != null && string.IsNullOrEmpty(FactionId) && !IsTeammate; }
        }

        /// <summary>Never attacks the player first, whatever his faction thinks.</summary>
        public bool IsFriend
        {
            get { return Person != null && !HitByPlayer && (Helped || Person.Grateful); }
        }

        /// <summary>0 to PersonBondPolicy.FriendBond.</summary>
        public int Bond
        {
            get { return Person == null || HitByPlayer ? 0 : IsFriend ? PersonBondPolicy.FriendBond : PersonBondPolicy.Add(Person.Bond, RaidBond); }
        }

        /// <summary>Came into this raid with a score to settle with the player.</summary>
        public bool HasGrudge
        {
            get { return Person != null && Person.GrudgeFor > 0; }
        }

        /// <summary>Outsiders are on nobody's side but each other's.</summary>
        public bool IsSameSide(RaidEncounterIdentity other)
        {
            return other != null && other.IsOutsider == IsOutsider
                && string.Equals(other.FactionId, FactionId, System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Taken out of containers during this raid. It is in his body when he dies.</summary>
        public readonly List<SerializedItem> Carried = new List<SerializedItem>();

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

            // Darkwood puts something in nearly every body, a pitchfork included. It only stays in animals that leave
            // something, and in bosses.
            bool inBody;
            bool leavesLoot = identity.LeavesLoot(out inBody);
            if (lootPolicy == EncounterLootPolicy.DenyAll
                || (origin != EncounterOrigin.HvtBoss && identity.DropTierId.Length > 0 && !(leavesLoot && inBody)))
                identity.RemoveNativeLoot();
            return identity;
        }

        /// <summary>Follows from the raid's seed and the spawn id, so it is the same at spawn and at death.</summary>
        public bool LeavesLoot(out bool inBody)
        {
            inBody = false;
            return PluginServices.LootService != null
                && PluginServices.LootService.RollEnemyDrop(DropTierId, EncounterDropService.StableHash(SpawnId), out inBody);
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
