using System.Collections.Generic;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using Cowardiness = global::Cowardiness;
    using Faction = global::Faction;

    /// <summary>
    /// Puts director-owned characters on one of two sides by editing that instance's own enemyTypes list.
    /// Unity copies the list with every Instantiate, so prefabs and native characters are never affected.
    /// </summary>
    public static class FactionCombatAdapter
    {
        /// <summary>
        /// Humans fight as Faction.army. No vanilla merchant or story NPC uses it, and the neutral and psycho
        /// villager factions are explicitly left alone.
        /// </summary>
        public static void ConfigureScav(Character character)
        {
            if (character == null)
                return;

            JoinScavSide(character);

            // Redneck02 ships with Cowardiness.always and would flee from the first hit.
            if (character.cowardiness != Cowardiness.never)
                character.cowardiness = Cowardiness.low;
            // Defensive characters only posture in daylight; patrols should open the fight themselves.
            if (character.aggressiveness == Aggressiveness.defensive)
                character.aggressiveness = Aggressiveness.attackOnSight;
            character.aggressive = true;
        }

        public static void ConfigureMutant(Character character)
        {
            if (character == null)
                return;

            character.faction = Faction.mutant;
            SetRelation(character, Faction.player, true, false);
            SetRelation(character, Faction.army, true, false);
            SetRelation(character, Faction.mutant, false, false);
        }

        /// <summary>
        /// Boss and guards must stand together. A human boss with dogs would otherwise be mauled by its own guards.
        /// </summary>
        public static void ConfigureGroupMember(Character character, bool isHuman, bool groupIsHuman)
        {
            if (isHuman && groupIsHuman)
                ConfigureScav(character);
            else if (groupIsHuman)
                JoinScavSide(character);
            else
                ConfigureMutant(character);
        }

        private static void JoinScavSide(Character character)
        {
            if (character == null)
                return;

            character.faction = Faction.army;
            SetRelation(character, Faction.player, true, false);
            SetRelation(character, Faction.army, false, false);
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
