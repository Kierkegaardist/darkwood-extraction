using System;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public enum RaidContainerAction
    {
        Ignore,
        /// <summary>Only items that are not in the catalog are taken out.</summary>
        PurgeOnly,
        Reroll,
        /// <summary>A single item lying in the world, taken with one click.</summary>
        LooseItem
    }

    /// <summary>What the raid sweep knows about one native inventory.</summary>
    public sealed class RaidContainerFacts
    {
        public string Name { get; set; } = string.Empty;
        /// <summary>An item container or a corpse, with at least one slot.</summary>
        public bool IsStandardInventory { get; set; }
        public bool HasItemComponent { get; set; }
        /// <summary>Belongs to a character, or to a prop that talks like one.</summary>
        public bool IsCharacter { get; set; }
        public bool IsTeammate { get; set; }
        public bool HasTrigger { get; set; }
        public bool HasLure { get; set; }
        public bool IsStation { get; set; }
        public bool IsDroppedItem { get; set; }
        public bool IsInPlayerBase { get; set; }
        public bool IsUnderEvents { get; set; }
        /// <summary>Filled by the mod: a rolled container, a vault, a cache or a pouch.</summary>
        public bool IsPopulated { get; set; }
        /// <summary>Darkwood's own randomizer is on. The loot patches replace what it rolls.</summary>
        public bool HasEnabledRandomizer { get; set; }
    }

    /// <summary>Which native content may stay in a raid.</summary>
    public static class RaidLootPolicy
    {
        /// <summary>Share of the mushrooms inside buildings that stays.</summary>
        public const double IndoorMushroomKeepChance = 0.5;

        /// <summary>A dead man opens like a backpack: this many slots, empty or not.</summary>
        public const int BodySlots = 12;
        public const int BodyColumns = 4;

        private static readonly string[] AnimalBodies = { "animal", "cow", "deer", "dog_", "horse", "pig" };

        private const string LarvaEggPrefix = "larva_egg";
        private const string IndoorMushroomPrefix = "expObj_mushroom_interior";

        /// <summary>The catalog is the allow-list, so notes, quest parts and native keys need no list of their own.</summary>
        public static bool IsAllowedRaidItem(string typeId, ContentCatalog catalog)
        {
            return catalog?.FindItem(typeId) != null;
        }

        public static RaidContainerAction ClassifyContainer(RaidContainerFacts facts)
        {
            if (facts == null || !facts.IsStandardInventory || facts.IsInPlayerBase || facts.IsUnderEvents)
                return RaidContainerAction.Ignore;
            if (facts.IsCharacter)
                return facts.IsTeammate ? RaidContainerAction.Ignore : RaidContainerAction.PurgeOnly;
            if (!facts.HasItemComponent || facts.HasTrigger || facts.HasLure || facts.IsStation)
                return RaidContainerAction.Ignore;
            if (StartsWith(facts.Name, LarvaEggPrefix))
                return RaidContainerAction.PurgeOnly;
            // Before the populated check: a loose item with a randomizer has been rolled, but its spot is still fixed.
            if (facts.IsDroppedItem)
                return RaidContainerAction.LooseItem;
            if (facts.IsPopulated)
                return RaidContainerAction.Ignore;
            return facts.HasEnabledRandomizer ? RaidContainerAction.PurgeOnly : RaidContainerAction.Reroll;
        }

        /// <summary>Chance that a container holds nothing in this sector.</summary>
        public static float ContainerEmptyChance(LootTableConfig table, string sectorId)
        {
            if (table.ContainerEmptyChanceBySector != null)
            {
                foreach (var pair in table.ContainerEmptyChanceBySector)
                {
                    if (string.Equals(pair.Key, sectorId, StringComparison.OrdinalIgnoreCase))
                        return pair.Value;
                }
            }

            return table.ContainerEmptyChance;
        }

        /// <summary>The rule for containers of this name, or null.</summary>
        public static ContainerKindConfig KindOf(LootTableConfig table, string objectName)
        {
            return string.IsNullOrEmpty(objectName) ? null
                : table?.ContainerKinds?.Find(k => k != null && string.Equals(k.ObjectName, objectName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Chance that a container which would stand empty in this sector holds building material.</summary>
        public static float SalvageChance(LootTableConfig table, string sectorId)
        {
            foreach (var pair in table.SalvageChanceBySector ?? new System.Collections.Generic.Dictionary<string, float>())
            {
                if (string.Equals(pair.Key, sectorId, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            }

            return 0f;
        }

        /// <summary>
        /// A chance of its own around the given one. The spread shrinks near 0 and 1, so the average stays the same.
        /// </summary>
        public static float Vary(float chance, float spread, Random rng)
        {
            var reach = Math.Min(spread, Math.Min(chance, 1f - chance));
            return chance + (float)(rng.NextDouble() * 2.0 - 1.0) * reach;
        }

        /// <summary>The chance that a container is empty in one place of a raid. A few places have been left alone.</summary>
        public static float PlaceEmptyChance(LootTableConfig table, float raidChance, Random placeRng)
        {
            var chance = Vary(raidChance, table.ContainerEmptyPlaceSpread, placeRng);
            return placeRng.NextDouble() < table.RichPlaceChance ? Math.Min(chance, table.RichPlaceEmptyChance) : chance;
        }

        /// <summary>How many stacks one container of this tier holds. Mostly few, now and then many.</summary>
        public static int RollCount(LootTierConfig tier, Random rng)
        {
            var least = Math.Max(0, tier.MinRolls);
            var most = Math.Max(least, tier.MaxRolls);
            if (tier.ExtraRollChance <= 0f)
                return rng.Next(least, most + 1);
            var count = least;
            while (count < most && rng.NextDouble() < tier.ExtraRollChance)
                count++;
            return count;
        }

        /// <summary>Whether this enemy leaves anything. The raid's generator moves the chance, the enemy's decides.</summary>
        public static bool EnemyDrops(LootTierConfig tier, float raidSpread, Random raidRng, Random enemyRng)
        {
            return tier != null && enemyRng.NextDouble() < Vary(tier.DropChance, raidSpread, raidRng);
        }

        /// <summary>Slots of a dead man who has this many stacks on him. Always whole rows.</summary>
        public static int SlotsOfBody(int stacks)
        {
            return Math.Max(BodySlots, (stacks + BodyColumns - 1) / BodyColumns * BodyColumns);
        }

        /// <summary>Darkwood's own dead people, which lie in the world as containers.</summary>
        public static bool IsHumanBody(string name)
        {
            if (string.IsNullOrEmpty(name) || Array.Exists(AnimalBodies, animal => Contains(name, animal)))
                return false;
            return StartsWith(name, "deadbody") || StartsWith(name, "dead_body") || Contains(name, "corpse");
        }

        public static bool IsIndoorMushroom(string name)
        {
            return StartsWith(name, IndoorMushroomPrefix);
        }

        private static bool Contains(string name, string part)
        {
            return name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsValidChance(float chance)
        {
            return chance >= 0f && chance <= 1f;
        }

        private static bool StartsWith(string name, string prefix)
        {
            return name != null && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
    }
}
