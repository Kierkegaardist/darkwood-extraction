using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class RaidLootPolicyTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static RaidContainerFacts Container(Action<RaidContainerFacts> change = null)
        {
            var facts = new RaidContainerFacts { Name = "wardrobe_small_destroy_01", IsStandardInventory = true, HasItemComponent = true };
            change?.Invoke(facts);
            return facts;
        }

        private static void AssertAction(RaidContainerAction expected, Action<RaidContainerFacts> change)
        {
            Assert.Equal(expected, RaidLootPolicy.ClassifyContainer(Container(change)));
        }

        [Theory]
        [InlineData("note_pigshed_flyer")]
        [InlineData("photo_roadToHome")]
        [InlineData("doctor_photo")]
        [InlineData("rocket_blueprint_01")]
        [InlineData("piotrek_parts_1")]
        [InlineData("compressor_parts_01")]
        [InlineData("oxygenTank_empty")]
        [InlineData("violin")]
        [InlineData("watch")]
        [InlineData("lifePotion")]
        [InlineData("ring_wedding_babahunterCopy")]
        [InlineData("key_wolfmanHideout_01")]
        [InlineData("key_big_farm_02_shed")]
        [InlineData("key_21_clone")]
        [InlineData("map")]
        [InlineData("")]
        [InlineData(null)]
        public void LoreQuestPartsAndNativeKeysAreNotAllowed(string typeId)
        {
            Assert.False(RaidLootPolicy.IsAllowedRaidItem(typeId, Catalog));
        }

        [Fact]
        public void WithoutACatalogNothingIsAllowed()
        {
            Assert.False(RaidLootPolicy.IsAllowedRaidItem("nail", null));
        }

        [Fact]
        public void EverythingARaidPaysOrAsksForIsAllowed()
        {
            var ids = Catalog.Loot.Tiers.SelectMany(t => t.Entries).Select(e => e.TypeId)
                .Concat(Catalog.Items.Items.Where(i => i.Category == "key").Select(i => i.TypeId))
                .Concat(Catalog.Raids.Raids.Where(r => r.KeyDrops != null).SelectMany(r => new[] { r.KeyDrops.OwnSectorKeyTypeId, r.KeyDrops.NextSectorKeyTypeId }))
                .Concat(Catalog.Raids.Raids.Where(r => r.Vault?.GuaranteedItems != null).SelectMany(r => r.Vault.GuaranteedItems).Select(g => g.TypeId))
                .Concat(ObjectiveItems())
                .Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
            Assert.NotEmpty(ids);
            Assert.All(ids, id => Assert.True(RaidLootPolicy.IsAllowedRaidItem(id, Catalog), id));
        }

        /// <summary>Fixed native copies are gone, so a drop table, a key drop or a shop has to supply every key and objective.</summary>
        [Fact]
        public void EveryKeyAndObjectiveItemHasASourceBesidesFixedSpawns()
        {
            var sources = new HashSet<string>(Catalog.Loot.Tiers.SelectMany(t => t.Entries).Where(e => e.Weight > 0).Select(e => e.TypeId));
            foreach (var keys in Catalog.Raids.Raids.Select(r => r.KeyDrops).Where(k => k != null))
            {
                if (keys.HvtOwnKeyChance > 0f)
                    sources.Add(keys.OwnSectorKeyTypeId);
                if (keys.HvtNextKeyChance > 0f)
                    sources.Add(keys.NextSectorKeyTypeId);
            }

            Assert.All(Catalog.Items.Items.Where(i => i.Category == "key"), i => Assert.Contains(i.TypeId, sources));
            Assert.All(ObjectiveItems().Where(id => !string.IsNullOrEmpty(id)), id => Assert.Contains(id, sources));
        }

        [Fact]
        public void FixedContainersAreRerolled()
        {
            AssertAction(RaidContainerAction.Reroll, f => { });
        }

        [Fact]
        public void OnlyTheFirstSectorFillsEmptyContainersWithBuildingMaterialAndNotAllOfThem()
        {
            Assert.InRange(RaidLootPolicy.SalvageChance(Catalog.Loot, "DRY_MEADOW"), 0.2f, 0.7f);
            Assert.All(new[] { "silent_forest", "old_woods", "swamp", "no_such_sector" }, id => Assert.Equal(0f, RaidLootPolicy.SalvageChance(Catalog.Loot, id)));
            var tier = Catalog.Loot.Tiers.Single(t => t.TierId == Catalog.Loot.SalvageTierId);
            Assert.All(new[] { "wood", "nail", "rag" }, id => Assert.Contains(tier.Entries, e => e.TypeId == id));
        }

        [Fact]
        public void PilesOfLogsMostlyHoldWoodAndNails()
        {
            var kind = RaidLootPolicy.KindOf(Catalog.Loot, "WOODLOGS");
            Assert.InRange(kind.EmptyChance, 0.05f, 0.2f);
            var tier = Catalog.Loot.Tiers.Single(t => t.TierId == kind.TierId);
            Assert.Equal(new[] { "nail", "wood", "woodLog" }, tier.Entries.Select(e => e.TypeId).OrderBy(i => i, StringComparer.Ordinal));
            Assert.Null(RaidLootPolicy.KindOf(Catalog.Loot, "wardrobe"));
            Assert.Null(RaidLootPolicy.KindOf(Catalog.Loot, null));
        }

        [Fact]
        public void HazardsBaitStationsAndProtectedObjectsAreIgnored()
        {
            AssertAction(RaidContainerAction.Ignore, f => f.HasTrigger = true);
            AssertAction(RaidContainerAction.Ignore, f => f.HasLure = true);
            AssertAction(RaidContainerAction.Ignore, f => f.IsStation = true);
            AssertAction(RaidContainerAction.Ignore, f => f.HasItemComponent = false);
            AssertAction(RaidContainerAction.Ignore, f => f.IsStandardInventory = false);
            AssertAction(RaidContainerAction.Ignore, f => f.IsInPlayerBase = true);
            AssertAction(RaidContainerAction.Ignore, f => f.IsPopulated = true);
            AssertAction(RaidContainerAction.Ignore, f => f.IsUnderEvents = true);
            Assert.Equal(RaidContainerAction.Ignore, RaidLootPolicy.ClassifyContainer(null));
        }

        [Fact]
        public void CharactersOnlyLoseWhatIsNotInTheCatalog()
        {
            AssertAction(RaidContainerAction.PurgeOnly, f => f.IsCharacter = true);
            AssertAction(RaidContainerAction.PurgeOnly, f => { f.IsCharacter = true; f.HasItemComponent = false; });
            AssertAction(RaidContainerAction.Ignore, f => { f.IsCharacter = true; f.IsTeammate = true; });
            AssertAction(RaidContainerAction.Ignore, f => { f.IsCharacter = true; f.IsUnderEvents = true; });
        }

        [Fact]
        public void LarvaEggsOnlyLoseWhatIsNotInTheCatalog()
        {
            AssertAction(RaidContainerAction.PurgeOnly, f => f.Name = "larva_egg_big");
            AssertAction(RaidContainerAction.Ignore, f => { f.Name = "larva_egg_big"; f.IsUnderEvents = true; });
        }

        [Theory]
        [InlineData("dry_meadow", 0.75f)]
        [InlineData("silent_forest", 0.7f)]
        [InlineData("OLD_WOODS", 0.7f)]
        [InlineData("swamp", 0.65f)]
        [InlineData("other", 0.7f)]
        [InlineData(null, 0.7f)]
        public void ASectorCanOverrideTheEmptyChance(string sectorId, float expected)
        {
            Assert.Equal(expected, RaidLootPolicy.ContainerEmptyChance(Catalog.Loot, sectorId));
        }

        [Theory]
        [InlineData(0.2f)]
        [InlineData(0.7f)]
        public void EveryRaidAndPlaceHasItsOwnEmptyChanceAroundTheSameAverage(float chance)
        {
            var rng = new Random(5);
            var table = Catalog.Loot;
            var raids = Enumerable.Range(0, 20000).Select(_ => RaidLootPolicy.Vary(chance, table.ContainerEmptyRaidSpread, rng)).ToList();
            var places = raids.Select(r => RaidLootPolicy.Vary(r, table.ContainerEmptyPlaceSpread, rng)).ToList();
            Assert.All(raids.Concat(places), c => Assert.InRange(c, 0f, 1f));
            Assert.InRange(places.Average(), chance - 0.01f, chance + 0.01f);
            Assert.InRange(raids.Max() - raids.Min(), 0.25f, 0.31f);
            Assert.InRange(places.Max() - places.Min(), 0.45f, 0.71f);
        }

        /// <summary>Ten containers in the hot zone of the first sector, against a backpack of twelve slots.</summary>
        [Fact]
        public void OnePlaceRarelyFillsTheBackpackButNowAndThenItIsRich()
        {
            var table = Catalog.Loot;
            var tier = table.Tiers.Single(t => t.TierId == "meadow_standard");
            var stacks = Enumerable.Range(0, 20000).Select(seed =>
            {
                var rng = new Random(seed);
                var raid = RaidLootPolicy.Vary(RaidLootPolicy.ContainerEmptyChance(table, "dry_meadow"), table.ContainerEmptyRaidSpread, rng);
                var empty = RaidLootPolicy.PlaceEmptyChance(table, raid, rng);
                return Enumerable.Range(0, 10).Sum(_ => rng.NextDouble() < empty ? 0 : RaidLootPolicy.RollCount(tier, rng));
            }).ToList();
            Assert.InRange(stacks.Average(), 3.0, 4.2);
            Assert.InRange(stacks.Count(s => s >= 10) / 20000.0, 0.01, 0.06);
            Assert.InRange(stacks.Count(s => s <= 1) / 20000.0, 0.1, 0.4);
        }

        [Fact]
        public void MostContainersHoldOneStackAndSomeHoldMore()
        {
            var rng = new Random(3);
            var tier = Catalog.Loot.Tiers.Single(t => t.TierId == "meadow_standard");
            var counts = Enumerable.Range(0, 20000).Select(_ => RaidLootPolicy.RollCount(tier, rng)).ToList();
            Assert.InRange(counts.Count(c => c == 1) / 20000.0, 0.73, 0.77);
            Assert.Equal((1, 4), (counts.Min(), counts.Max()));
            var even = new LootTierConfig { MinRolls = 2, MaxRolls = 4 };
            Assert.Equal(new[] { 2, 3, 4 }, Enumerable.Range(0, 200).Select(_ => RaidLootPolicy.RollCount(even, rng)).Distinct().OrderBy(c => c));
        }

        [Fact]
        public void SectorOverridesAreValidated()
        {
            var catalog = Content.Load();
            catalog.Loot.ContainerEmptyChanceBySector["swamp"] = 1.5f;
            catalog.Loot.ContainerEmptyChanceBySector["nowhere"] = 0.5f;
            var issues = EconomyCalculator.ValidateNoArbitrage(catalog);
            Assert.Contains("'swamp'", Assert.Single(issues, i => i.Rule == "LootChance").Detail);
            Assert.Contains("'nowhere'", Assert.Single(issues, i => i.Rule == "SectorId").Detail);
        }

        [Fact]
        public void RandomContainersAreLeftToTheLootPatches()
        {
            AssertAction(RaidContainerAction.PurgeOnly, f => f.HasEnabledRandomizer = true);
            AssertAction(RaidContainerAction.Ignore, f => { f.HasEnabledRandomizer = true; f.IsPopulated = true; });
        }

        [Fact]
        public void LooseItemsAreReplacedEvenWhenRolledButBaitAndTrapsStay()
        {
            AssertAction(RaidContainerAction.LooseItem, f => f.IsDroppedItem = true);
            AssertAction(RaidContainerAction.LooseItem, f => { f.IsDroppedItem = true; f.IsPopulated = true; });
            AssertAction(RaidContainerAction.Ignore, f => { f.IsDroppedItem = true; f.HasLure = true; });
            AssertAction(RaidContainerAction.Ignore, f => { f.IsDroppedItem = true; f.HasTrigger = true; });
        }

        [Theory]
        [InlineData("expObj_mushroom_interior_01", true)]
        [InlineData("expObj_mushroom_interiorCorner_01 (2)", true)]
        [InlineData("expObj_mushroom_medium_01", false)]
        [InlineData("expObj_mushroom_deadbody_01", false)]
        [InlineData("trap_mushrooms_small_01", false)]
        [InlineData(null, false)]
        public void OnlyIndoorMushroomsAreThinned(string name, bool indoor)
        {
            Assert.Equal(indoor, RaidLootPolicy.IsIndoorMushroom(name));
        }

        [Theory]
        [InlineData(0, 12)]
        [InlineData(12, 12)]
        [InlineData(13, 16)]
        [InlineData(17, 20)]
        public void ABodyOpensInWholeRows(int stacks, int slots)
        {
            Assert.Equal(slots, RaidLootPolicy.SlotsOfBody(stacks));
        }

        [Theory]
        [InlineData("deadbody_male_1", true)]
        [InlineData("deadBody_dogseating_2_01", true)]
        [InlineData("dead_body_border", true)]
        [InlineData("med_musician_house_01_musician_corpse", true)]
        [InlineData("deadbody_dog_1", false)]
        [InlineData("deadbody_cow_3", false)]
        [InlineData("deadbody_animal_difficulty1", false)]
        [InlineData("animal_corpse", false)]
        [InlineData("expObj_mushroom_deadbody_01", false)]
        [InlineData("wardrobe_01", false)]
        [InlineData(null, false)]
        public void OnlyDeadPeopleOpenLikeABackpack(string name, bool human)
        {
            Assert.Equal(human, RaidLootPolicy.IsHumanBody(name));
        }

        [Fact]
        public void ClearedContainerChanceIsValidated()
        {
            var catalog = Content.Load();
            Assert.InRange(catalog.Loot.ClearedContainerLootChance, 0.01f, 0.99f);
            catalog.Loot.ClearedContainerLootChance = 1.5f;
            Assert.Equal(1, EconomyCalculator.ValidateNoArbitrage(catalog).Count(i => i.Rule == "LootChance"));
        }

        [Fact]
        public void SweepChancesAreValidated()
        {
            var catalog = Content.Load();
            Assert.Equal(0.7f, catalog.Loot.ContainerEmptyChance);
            Assert.Equal(0.2f, catalog.Loot.LooseItemKeepChance);
            Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(catalog), i => i.Rule == "LootChance");

            catalog.Loot.ContainerEmptyChance = 1.01f;
            catalog.Loot.LooseItemKeepChance = -0.01f;
            Assert.Equal(2, EconomyCalculator.ValidateNoArbitrage(catalog).Count(i => i.Rule == "LootChance"));
            catalog.Loot.ContainerEmptyChance = float.NaN;
            Assert.Equal(2, EconomyCalculator.ValidateNoArbitrage(catalog).Count(i => i.Rule == "LootChance"));
        }

        [Theory]
        [InlineData("mutant_drop", true, 0.12, 0.18)]
        [InlineData("scav_drop", false, 0.26, 0.34)]
        [InlineData("hvt_jackpot", false, 1.0, 1.0)]
        [InlineData("swamp_hvt_jackpot", false, 1.0, 1.0)]
        [InlineData("sow_drop", false, 1.0, 1.0)]
        public void OnlyBossesAlwaysLeaveLoot(string tierId, bool inBody, double least, double most)
        {
            var tier = Catalog.Loot.Tiers.Single(t => t.TierId == tierId);
            Assert.Equal(inBody, tier.InBody);
            var raids = new Random(5);
            var enemies = new Random(7);
            var share = Enumerable.Range(0, 20000).Count(_ => RaidLootPolicy.EnemyDrops(tier, Catalog.Loot.EnemyDropRaidSpread, raids, enemies)) / 20000.0;
            Assert.InRange(share, least, most);
        }

        [Fact]
        public void EnemyDropChancesAreValidated()
        {
            var catalog = Content.Load();
            catalog.Loot.EnemyDropRaidSpread = -1f;
            catalog.Loot.NightBonusChance = 2f;
            catalog.Loot.Tiers.Single(t => t.TierId == "scav_drop").DropChance = 1.5f;
            Assert.Equal(3, EconomyCalculator.ValidateNoArbitrage(catalog).Count(i => i.Rule == "LootChance"));
        }

        private static IEnumerable<string> ObjectiveItems()
        {
            return Catalog.Contracts.Contracts.Select(c => c.TargetItemTypeId)
                .Concat(Catalog.Questlines.Questlines.SelectMany(q => q.Steps).Select(s => s.Contract.TargetItemTypeId));
        }
    }
}
