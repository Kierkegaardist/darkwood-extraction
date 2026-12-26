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
    /// or mutants by editing each instance's own enemyTypes list and sprite tint. Prefabs are never touched.
    /// </summary>
    public static class FactionCombatAdapter
    {
        private static readonly Faction[] AllCustomHumanFactions =
        {
            (Faction)301, // trader (The Couriers)
            (Faction)302, // piotrek (The Salvagers)
            (Faction)303, // wolfman (The Pack)
            (Faction)304  // the_three (The Swampfolk)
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
            for (int i = 0; i < AllCustomHumanFactions.Length; i++)
            {
                Faction other = AllCustomHumanFactions[i];
                if (other != native)
                    SetRelation(character, other, true, false);
            }
            SetRelation(character, Faction.army, true, false);
            SetRelation(character, Faction.mutant, true, false);
            SetRelation(character, Faction.animalAggressive, true, false);
            SetRelation(character, Faction.villagerNeutral, false, false);
            SetRelation(character, Faction.villagerPsycho, false, false);
            SetRelation(character, Faction.animalPassive, false, false);

            if (isHuman)
            {
                MakeFighter(character);
                ApplyFactionTint(character, descriptor.FactionId);
            }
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
                case "trader": return new Color(1.00f, 0.91f, 0.74f, 1f);
                case "piotrek": return new Color(0.76f, 0.88f, 1.00f, 1f);
                case "wolfman": return new Color(1.00f, 0.76f, 0.72f, 1f);
                case "the_three": return new Color(0.78f, 0.96f, 0.74f, 1f);
                default: return Color.white;
            }
        }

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

        /// <summary>Tints body and legs sprites only, preserving alpha. Never touches character.shadow.</summary>
        private static void ApplyFactionTint(Character character, string factionId)
        {
            Color tint = GetFactionTint(factionId);
            TintSprite(character.sprite, tint);
            if (character.legsAnimator != null)
                TintSprite(character.legsAnimator.GetComponent<tk2dBaseSprite>(), tint);
        }

        private static void TintSprite(tk2dBaseSprite sprite, Color tint)
        {
            if (sprite == null)
                return;
            Color current = sprite.color;
            sprite.color = new Color(tint.r, tint.g, tint.b, current.a);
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
