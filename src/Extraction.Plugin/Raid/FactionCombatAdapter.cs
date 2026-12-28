using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using Cowardiness = global::Cowardiness;
    using Faction = global::Faction;
    using NPC = global::NPC;

    /// <summary>
    /// Assigns director-owned characters to one of the four human factions (301..304), unaligned outlaws (army),
    /// or mutants by editing each instance's own enemyTypes list and clothes. Prefabs are never touched.
    /// </summary>
    public static class FactionCombatAdapter
    {
        /// <summary>People without a faction. Only mutants, animals and outlaws are after them.</summary>
        internal const Faction OutsiderFaction = (Faction)305;

        private static readonly Faction[] AllCustomHumanFactions =
        {
            (Faction)301, // trader (The Couriers)
            (Faction)302, // piotrek (The Salvagers)
            (Faction)303, // wolfman (The Pack)
            (Faction)304, // the_three (The Swampfolk)
            OutsiderFaction
        };

        public static Faction NativeFactionFor(string factionId)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            return descriptor != null ? (Faction)descriptor.NativeFactionCode : Faction.army;
        }

        public static void ConfigureScav(Character character)
        {
            ConfigureOutlaw(character);
        }

        /// <summary>Unaligned outlaw (HVTs and untagged scavs): hostile to player, all four factions, and mutants.</summary>
        public static void ConfigureOutlaw(Character character)
        {
            if (character == null)
                return;

            JoinArmySide(character);
            MakeFighter(character);
        }

        /// <summary>Assigns a character to a specific merchant faction with tiered hostility toward the player.</summary>
        public static void ConfigureFactionMember(Character character, bool isHuman, string factionId, bool hostileToPlayer)
        {
            if (character == null)
                return;
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (descriptor == null)
            {
                ConfigureGroupMember(character, isHuman, true);
                return;
            }

            Faction native = (Faction)descriptor.NativeFactionCode;
            character.faction = native;
            SetRelation(character, Faction.player, hostileToPlayer, false);
            SetRelation(character, native, false, false);
            var war = Runtime.PluginServices.Coordinator?.CurrentProfile?.War;
            foreach (FactionDescriptor other in FactionStandingPolicy.All)
            {
                if (other != descriptor)
                    SetRelation(character, (Faction)other.NativeFactionCode, !DiplomacyPolicy.AreAtPeace(war, descriptor.FactionId, other.FactionId), false);
            }
            SetRelation(character, OutsiderFaction, false, false);
            SetRelation(character, Faction.army, true, false);
            SetRelation(character, Faction.mutant, true, false);
            SetRelation(character, Faction.animalAggressive, true, false);
            SetRelation(character, Faction.villagerNeutral, false, false);
            SetRelation(character, Faction.villagerPsycho, false, false);
            SetRelation(character, Faction.animalPassive, false, false);

            if (isHuman)
            {
                MakeFighter(character);
                FactionClothes.Dress(character, descriptor.FactionId, GetFactionTint(descriptor.FactionId));
            }
        }

        /// <summary>By side, except that a boss and its crew, dogs included, are after the player even while their faction is not.</summary>
        internal static bool IsEnemy(Character character, global::CharBase other)
        {
            if (character.attacksFaction(other.faction))
                return true;
            if (character.faction != Faction.player || TeamMate.IsOwnSide(other))
                return false;
            // Whoever goes for them, whatever he is: the pigs count as peaceful animals even then.
            Character attacker = other as Character;
            if (attacker != null && attacker.behaviour == Character.Behaviour.chasingTarget && TeamMate.IsOwnSide(attacker.target))
                return true;
            RaidEncounterIdentity identity = other.GetComponent<RaidEncounterIdentity>();
            if (identity == null)
                return false;
            // One that lives there minds its own business until somebody starts on it.
            if (identity.IsResident)
                return identity.HitByPlayer || character.target == other.transform;
            return identity.IsRenegade || identity.Origin == EncounterOrigin.HvtBoss || identity.Origin == EncounterOrigin.HvtGuard;
        }

        /// <summary>The faction's clothes, without its ties.</summary>
        internal static void DressAs(Component character, string factionId)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (character != null && descriptor != null)
                FactionClothes.Dress(character, descriptor.FactionId, GetFactionTint(descriptor.FactionId));
        }

        /// <summary>At peace with all four factions, which recruit from people like him.</summary>
        internal static void ConfigureOutsider(Character character)
        {
            JoinArmySide(character);
            MakeFighter(character);
            character.faction = OutsiderFaction;
            SetRelation(character, Faction.player, false, false);
            SetRelation(character, Faction.army, true, false);
            foreach (Faction human in AllCustomHumanFactions)
                SetRelation(character, human, false, false);
        }

        /// <summary>
        /// One of the player's men. Whoever attacks the player attacks him as well, and he fights whoever is hostile.
        /// </summary>
        internal static void ConfigureTeammate(Character character, Func<string, bool> isHostile, bool outsidersHostile)
        {
            character.faction = Faction.player;
            character.cowardiness = Cowardiness.never;
            if (character.aggressiveness == Aggressiveness.defensive)
                character.aggressiveness = Aggressiveness.attackOnSight;
            character.aggressive = true;
            SetRelation(character, Faction.player, false, false);
            SetRelation(character, Faction.army, true, false);
            SetRelation(character, Faction.mutant, true, false);
            SetRelation(character, Faction.animalAggressive, true, false);
            SetRelation(character, Faction.villagerNeutral, false, false);
            SetRelation(character, Faction.villagerPsycho, true, false);
            SetRelation(character, Faction.animalPassive, false, false);
            foreach (var faction in FactionStandingPolicy.All)
                SetRelation(character, (Faction)faction.NativeFactionCode, isHostile(faction.FactionId), false);
            SetRelation(character, OutsiderFaction, outsidersHostile, false);
        }

        internal static void SetPeaceful(Character character)
        {
            SetRelation(character, Faction.player, false, false);
        }

        /// <summary>Hostile to everyone but one faction, without being a member of it: the Wolfman among the Pack.</summary>
        public static void ConfigureFactionAlly(Character character, string factionId)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (character == null || descriptor == null)
                return;
            ConfigureMutant(character);
            character.faction = (Faction)descriptor.NativeFactionCode;
            SetRelation(character, character.faction, false, false);
            SetRelation(character, Faction.mutant, true, false);
        }

        /// <summary>For a boss that cannot move and would only waste itself on whoever comes to help it.</summary>
        public static void AttackOnlyPlayer(Character character)
        {
            if (character == null)
                return;
            foreach (Faction faction in Enum.GetValues(typeof(Faction)))
                SetRelation(character, faction, faction == Faction.player, false);
            for (int i = 0; i < AllCustomHumanFactions.Length; i++)
                SetRelation(character, AllCustomHumanFactions[i], false, false);
        }

        public static void ConfigureMutant(Character character)
        {
            if (character == null)
                return;

            character.faction = Faction.mutant;
            SetRelation(character, Faction.player, true, false);
            SetRelation(character, Faction.army, true, false);
            SetRelation(character, Faction.mutant, false, false);
            for (int i = 0; i < AllCustomHumanFactions.Length; i++)
                SetRelation(character, AllCustomHumanFactions[i], true, false);
        }

        /// <summary>Ensures native ambient mutants and hostile animals recognize and attack all four human factions.</summary>
        public static void EnsureAmbientHostileSeesFactions(Character character)
        {
            if (character == null || character.npc != null || character.GetComponent<NPC>() != null || character.isNightTrader)
                return;
            if (character.faction != Faction.mutant && character.faction != Faction.animalAggressive)
                return;
            for (int i = 0; i < AllCustomHumanFactions.Length; i++)
                SetRelation(character, AllCustomHumanFactions[i], true, false);
        }

        /// <summary>
        /// Boss and guards must stand together. A human boss with dogs would otherwise be mauled by its own guards.
        /// </summary>
        public static void ConfigureGroupMember(Character character, bool isHuman, bool groupIsHuman)
        {
            if (isHuman && groupIsHuman)
                ConfigureOutlaw(character);
            else if (groupIsHuman)
                JoinArmySide(character);
            else
                ConfigureMutant(character);
        }

        public static void SetHostileToPlayer(Character character, bool alertNow, Transform playerTransform)
        {
            if (character == null)
                return;
            SetRelation(character, Faction.player, true, false);
            if (alertNow && playerTransform != null && character.alive && !character.dying && character.gameObject.activeInHierarchy)
                character.attackCharacter(playerTransform);
        }

        public static Color GetFactionTint(string factionId)
        {
            switch ((factionId ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return new Color(1.00f, 0.73f, 0.32f, 1f);
                case "piotrek": return new Color(0.42f, 0.66f, 1.00f, 1f);
                case "wolfman": return new Color(1.00f, 0.34f, 0.28f, 1f);
                case "the_three": return new Color(0.44f, 0.80f, 0.36f, 1f);
                default: return Color.white;
            }
        }

        /// <summary>The player's own men: pale, which no faction wears.</summary>
        internal static readonly Color OwnTint = new Color(1.35f, 1.27f, 1.06f, 1f);

        public static Color GetFactionAccentColor(string factionId)
        {
            switch ((factionId ?? string.Empty).ToLowerInvariant())
            {
                case "trader": return new Color32(0xD6, 0xB4, 0x6E, 255);
                case "piotrek": return new Color32(0x7B, 0xA8, 0xC7, 255);
                case "wolfman": return new Color32(0xCC, 0x6B, 0x5A, 255);
                case "the_three": return new Color32(0x7F, 0xB0, 0x74, 255);
                default: return new Color32(0xE4, 0xE4, 0xE0, 255);
            }
        }

        private static void MakeFighter(Character character)
        {
            // Redneck02 ships with Cowardiness.always and would flee from the first hit.
            if (character.cowardiness != Cowardiness.never)
                character.cowardiness = Cowardiness.low;
            // Defensive characters only posture in daylight; patrols should engage threats themselves.
            if (character.aggressiveness == Aggressiveness.defensive)
                character.aggressiveness = Aggressiveness.attackOnSight;
            character.aggressive = true;
        }

        private static void JoinArmySide(Character character)
        {
            if (character == null)
                return;

            character.faction = Faction.army;
            SetRelation(character, Faction.player, true, false);
            SetRelation(character, Faction.army, false, false);
            for (int i = 0; i < AllCustomHumanFactions.Length; i++)
                SetRelation(character, AllCustomHumanFactions[i], true, false);
            SetRelation(character, Faction.mutant, true, false);
            SetRelation(character, Faction.animalAggressive, true, false);
            SetRelation(character, Faction.villagerNeutral, false, false);
            SetRelation(character, Faction.villagerPsycho, false, false);
            SetRelation(character, Faction.animalPassive, false, false);
        }

        private static void SetRelation(Character character, Faction faction, bool attacks, bool runsAwayFrom)
        {
            if (character.enemyTypes == null)
                character.enemyTypes = new List<Character.EnemyType>();

            bool found = false;
            foreach (Character.EnemyType entry in character.enemyTypes)
            {
                if (entry == null || entry.faction != faction)
                    continue;
                entry.attacks = attacks;
                entry.runsAwayFrom = runsAwayFrom;
                found = true;
            }

            if (!found)
                character.enemyTypes.Add(new Character.EnemyType { faction = faction, attacks = attacks, runsAwayFrom = runsAwayFrom });
        }
    }
}
