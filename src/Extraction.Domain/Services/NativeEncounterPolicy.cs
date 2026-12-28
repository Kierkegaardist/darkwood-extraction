using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public enum EncounterSiteClass
    {
        /// <summary>Its own creatures always go.</summary>
        Ordinary,
        /// <summary>Its own creatures stay in some raids.</summary>
        Sometimes,
        /// <summary>Its own creatures always stay.</summary>
        Boss
    }

    /// <summary>What happens to the enemies that the game itself puts at a place.</summary>
    public static class NativeEncounterPolicy
    {
        private const int SeedSalt = 0x4E415449;

        // The game's own character types.
        private const int FirstHumanType = 500;
        private const int LastHumanType = 650;
        private const int KidType = 300;
        private const int BurningVillagerType = 1300;
        private const int WolfmanType = 1400;

        // The game's own factions.
        private const int VillagerPsycho = 100;
        private const int VillagerNeutral = 200;
        private const int Army = 300;
        private const int FirstModFaction = 301;
        private const int LastModFaction = 305;

        // Creatures first: some of them have a human word in their name, and some stand on a human side.
        private static readonly string[] CreatureNames =
        {
            "HumanSpider", "Dog", "Chomper", "Swamper", "Banshee", "Kamikaze", "Spider", "Centipede", "Pig", "Deer", "Rabbit", "Chicken",
            "Lizard", "Ghost", "Tank", "Crow", "Bird", "Mirror"
        };

        private static readonly string[] HumanNames =
        {
            "Villager", "crazy_villager", "Redneck", "Robber", "Kid", "Wolfman", "Priest", "Antagonist", "Muzyk", "Musician", "Musican",
            "Doctor", "Piotrek", "Granny", "Soldier", "Human"
        };

        private static readonly string[] CreatureClasses = { "Dog", "Chomper", "Pig", "Lizard", "Rabbit", "Banshee" };

        /// <summary>By every place an object lies in: a boss area wins over any other.</summary>
        public static EncounterSiteClass Classify(NativeEncountersConfig config, IEnumerable<string> placeNames)
        {
            var names = (placeNames ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (names.Any(n => Lists(config?.BossSites, n)))
                return EncounterSiteClass.Boss;
            return names.Any(n => Lists(config?.SometimesSites, n)) ? EncounterSiteClass.Sometimes : EncounterSiteClass.Ordinary;
        }

        /// <summary>Whether a "sometimes" site keeps its own creatures. The ordinal tells several of the same id apart.</summary>
        public static bool KeepsNative(NativeEncountersConfig config, int worldSeed, string siteId, int ordinal)
        {
            return config != null && Roll(worldSeed ^ SeedSalt, siteId, ordinal) < config.KeepNativeChance;
        }

        public static bool IsHuman(string name, string className, int characterType, int faction)
        {
            var clean = (name ?? string.Empty).Trim();
            // Prefabs come with their folder: "NPC/Wolfman_att".
            clean = clean.Substring(clean.LastIndexOf('/') + 1);
            if (StartsWithAny(clean, CreatureNames))
                return false;
            if (StartsWithAny(clean, HumanNames) || string.Equals(className, "Human", StringComparison.Ordinal))
                return true;
            if (characterType != 0)
                return IsHumanType(characterType);
            if (CreatureClasses.Contains(className, StringComparer.Ordinal))
                return false;
            return faction == VillagerPsycho || faction == VillagerNeutral || faction == Army
                || (faction >= FirstModFaction && faction <= LastModFaction);
        }

        public static bool IsHumanType(int characterType)
        {
            return (characterType >= FirstHumanType && characterType <= LastHumanType)
                || characterType == KidType || characterType == BurningVillagerType || characterType == WolfmanType;
        }

        public static bool IsHumanPrefab(string prefabName)
        {
            return !string.IsNullOrEmpty(prefabName) && IsHuman(prefabName, string.Empty, 0, 0);
        }

        /// <summary>0 to 1, evenly spread even for seeds and names that differ only a little.</summary>
        internal static double Roll(int seed, string text, int ordinal)
        {
            unchecked
            {
                var hash = 2166136261u;
                foreach (var c in (text ?? string.Empty).ToLowerInvariant())
                    hash = (hash ^ c) * 16777619u;
                hash = Mix(hash ^ (uint)ordinal);
                return Mix(hash ^ (uint)seed) / 4294967296.0;
            }
        }

        private static uint Mix(uint h)
        {
            unchecked
            {
                h ^= h >> 16;
                h *= 0x85EBCA6B;
                h ^= h >> 13;
                h *= 0xC2B2AE35;
                return h ^ (h >> 16);
            }
        }

        private static bool Lists(List<string> ids, string name)
        {
            return ids != null && ids.Contains(name, StringComparer.OrdinalIgnoreCase);
        }

        private static bool StartsWithAny(string name, string[] prefixes)
        {
            return prefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }
    }
}
