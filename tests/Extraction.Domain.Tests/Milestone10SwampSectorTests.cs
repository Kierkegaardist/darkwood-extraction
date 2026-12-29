using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class Milestone10SwampContentTests
    {
        private const string Pass = "key_radioTower_01";
        private const string VaultKey = "key_doctorHideout";
        private const string Flag = "chapter2_swamp_key";

        private readonly ContentCatalog _catalog = Content.Load();
        private RaidDefinition Swamp => _catalog.FindRaid("swamp");

        [Fact]
        public void RealContentHasNoIssues()
        {
            var issues = EconomyCalculator.ValidateNoArbitrage(_catalog);
            Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues.Select(i => i.Rule + ": " + i.Detail)));
        }

        [Theory]
        [InlineData(Pass, "Swamp Pass", 950, 220)]
        [InlineData(VaultKey, "Drowned Vault Key", 3600, 850)]
        public void TheSwampKeysAreInTheCatalog(string typeId, string name, int buy, int sell)
        {
            var item = _catalog.FindItem(typeId);
            Assert.Equal((name, "key", buy, sell), (item.DisplayName, item.Category, item.BaseBuyPrice, item.BaseSellPrice));
            Assert.Equal((true, 1, true), (item.IgnoreDurabilityInValue, item.MaxStack, item.Sellable));
            Assert.Null(_catalog.FindItem("key_snail_01")); // the game itself puts that one in a swamp scene
        }

        [Fact]
        public void TheSwampIsTheLastSectorAndNeedsAPass()
        {
            Assert.Equal("swamp", _catalog.Raids.Raids.Last().SectorId);
            Assert.Equal(("THE SWAMP", "swamp", 4, Pass), (Swamp.DisplayName, Swamp.BiomeTypeName, Swamp.ThreatTier, Swamp.EntryKeyTypeId));
            Assert.All(_catalog.Raids.Raids.Where(r => r.SectorId != "swamp"), r => Assert.Empty(r.EntryKeyTypeId));

            var profile = Make.NewCampaign(0);
            (profile.Standing, profile.TotalExtractions) = (5, 4);
            Assert.False(SectorUnlockPolicy.IsUnlocked(profile, Swamp));
            profile.UnlockedFlags.Add(Flag);
            Assert.True(SectorUnlockPolicy.IsUnlocked(profile, Swamp));
            profile.TotalExtractions = 3;
            Assert.False(SectorUnlockPolicy.IsUnlocked(profile, Swamp));
            (profile.Standing, profile.TotalExtractions) = (4, 4);
            Assert.False(SectorUnlockPolicy.IsUnlocked(profile, Swamp));
        }

        [Fact]
        public void TheOldWoodsLeadToTheSwamp()
        {
            var woods = _catalog.FindRaid("old_woods").KeyDrops;
            Assert.Equal((Pass, 0.25f), (woods.NextSectorKeyTypeId, woods.HvtNextKeyChance));
            Assert.True(woods.HvtOwnKeyChance + woods.HvtNextKeyChance <= 1f);
            Assert.Equal((VaultKey, ""), (Swamp.KeyDrops.OwnSectorKeyTypeId, Swamp.KeyDrops.NextSectorKeyTypeId));
            Assert.Equal(VaultKey, Swamp.Vault.KeyTypeId);
        }

        [Fact]
        public void BordersAreSealedAndSafe()
        {
            var safe = new[]
            {
                "border_main_01", "border_main_02", "border_main_03", "border_mi17_01", "border_burnedCottage_01", "border_main_dziura_01", "border_doctor_01"
            };
            Assert.Equal(3, Swamp.MapLayout.BorderVariants.Count);
            foreach (var variant in Swamp.MapLayout.BorderVariants)
                Assert.All(variant.South.Concat(variant.West).Concat(variant.North).Concat(variant.East), piece => Assert.Contains(piece, safe));
        }

        [Fact]
        public void NoUnsafePlaceIsUsed()
        {
            var layout = Swamp.MapLayout;
            var places = layout.MajorLocationPool.Concat(layout.GridObjects.Select(g => g.PresetName)).Concat(Swamp.HotZoneLandmarks)
                .Concat(Swamp.HvtBoss.PreferredLandmarks).Concat(Swamp.Vault.PreferredLandmarks).Concat(Swamp.PoiDefenders.Select(d => d.LandmarkId)).ToList();
            foreach (var bad in new[]
            {
                "med_larva_01", "gridObj_swamp_2_01", "gridObj_swamp_3_01", "gridObj_swamp_4_01", "gridObj_junk_2_01", "gridObj_longGrass_4_01",
                "gridObj_shortcutVillage_01", "gridObj_spiders_3_02"
            })
                Assert.DoesNotContain(bad, places);
            Assert.Equal(27, layout.GridObjects.Select(g => g.PresetName).Distinct().Count());
            Assert.Equal(27, layout.GridObjects.Count);

            // Whatever is meant to be near a landmark needs one that can be placed.
            Assert.All(Swamp.HotZoneLandmarks.Concat(Swamp.HvtBoss.PreferredLandmarks).Concat(Swamp.Vault.PreferredLandmarks)
                .Concat(Swamp.PoiDefenders.Select(d => d.LandmarkId)), id => Assert.Contains(id, layout.MajorLocationPool));
            Assert.DoesNotContain("big_swamp_lake_02", Swamp.HvtBoss.PreferredLandmarks); // the boss would stand in water
        }

        [Fact]
        public void EnemiesStayWithinTheRules()
        {
            // Listed with zero, because leaving it out would keep the game's own spawner.
            Assert.Equal(0, Assert.Single(Swamp.MapLayout.AmbientCharacters, c => c.PrefabName == "Swamper1").TotalAcrossSector);

            var patrols = Swamp.DaytimePatrols.SelectMany(p => p.Prefabs).ToList();
            Assert.DoesNotContain("Kamikaze", patrols);
            Assert.DoesNotContain("HumanSpider", patrols);

            var armed = Swamp.DaytimePatrols.Where(p => p.RangedArmed).Select(p => (p.Prefabs, p.RangedArchetype))
                .Concat(Swamp.PoiDefenders.Where(p => p.RangedArmed).Select(p => (p.Prefabs, p.RangedArchetype)))
                .Append((Swamp.FieldCaches.GuardPrefabs, Swamp.FieldCaches.GuardsRangedArchetype)).ToList();
            Assert.Equal(3, armed.Count);
            Assert.All(armed, g => Assert.Equal(("Villager,Villager3_plank", "shotgun"), (string.Join(",", g.Item1), g.Item2)));
            Assert.Equal(("THE DROWNED", "Swamper1", false), (Swamp.HvtBoss.BossName, Swamp.HvtBoss.BossPrefab, Swamp.HvtBoss.RangedArmed));
        }

        [Fact]
        public void SwampLootHoldsTheTreasuresButNoKeys()
        {
            var tiers = new[] { "swamp_standard", "swamp_high_value", "field_stash_swamp", "vault_swamp", "swamp_hvt_jackpot" }
                .Select(id => Assert.Single(_catalog.Loot.Tiers, t => t.TierId == id)).ToList();
            var found = tiers.SelectMany(t => t.Entries).Select(e => e.TypeId).ToHashSet();
            foreach (var id in new[]
            {
                "scalpel", "ring_wedding", "stone_weird_01", "toy_rocket", "old_medical_bag", "ring_wedding_babahunter", "pigHead", "chitin",
                "weapon_submachine_01_full", "weapon_assault_01_burst", "weapon_shotgun_02_pumpAction", "weapon_rifle_02_boltAction",
                "ammo_clip_smallCal", "ammo_clip_mediumCal", "armor_light", "soup_01", "antidote_poison", "gasBomb", "pitchfork", "sickle"
            })
                Assert.Contains(id, found);
            Assert.DoesNotContain(found, id => _catalog.FindItem(id).Category == "key");
        }

        // ---- the flagged offer ----

        [Fact]
        public void TheTraderSellsThePassOnlyOnceTheFlagIsUnlocked()
        {
            var profile = Make.NewCampaign(2000);
            profile.MerchantState.ActiveMerchantId = "trader";
            profile.Standing = 5;
            profile.MerchantTrust["trader"] = 5;
            var store = new MemoryStore(profile);
            var trade = new TradeServiceCore(store, _catalog);
            Assert.DoesNotContain(trade.GetVisibleOffers(), o => o.TypeId == Pass);
            Assert.False(trade.BuyOffer(Pass, 1).Success);
            Assert.Equal((2000, 1L), (store.Current.Credits, store.Current.CampaignRevision));

            store.Current.UnlockedFlags.Add(Flag);
            Assert.Contains(trade.GetVisibleOffers(), o => o.TypeId == Pass);
            var bought = trade.BuyOffer(Pass, 1);
            Assert.True(bought.Success, bought.Message);
            Assert.InRange(store.Current.Credits, 2000 - (int)Math.Ceiling(855 * 1.12), 1145);
            Assert.Equal(Pass, Assert.Single(InventoryOperations.EnumerateItems(store.Current.HomeInventory)).TypeId);

            store.Current.Standing = 4;
            store.Current.MerchantTrust["trader"] = 4;
            Assert.DoesNotContain(trade.GetVisibleOffers(), o => o.TypeId == Pass);
        }

        // ---- validation ----

        [Fact]
        public void BadEntryKeysAreReported()
        {
            Swamp.EntryKeyTypeId = "missing_key";
            AssertOnly("EntryKey", "not a known item");
            Swamp.EntryKeyTypeId = Pass;
            _catalog.FindItem(Pass).MaxStack = 2;
            AssertOnly("EntryKey", "must not stack");
            _catalog.FindItem(Pass).MaxStack = 1;
            Swamp.EntryKeyTypeId = "key_bunker_01_maskFamily";
            AssertOnly("EntryKey", "vault of 'dry_meadow'");
        }

        [Fact]
        public void AnEntryKeyMustBeObtainableOutsideItsSector()
        {
            var drops = _catalog.FindRaid("old_woods").KeyDrops;
            var offers = _catalog.FindMerchant("trader").Offers;
            var offer = offers.Single(o => o.TypeId == Pass);

            drops.HvtNextKeyChance = 0f; // still sold
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            offers.Remove(offer);
            AssertOnly("EntryKey", "cannot be obtained");
            Swamp.KeyDrops.NextSectorKeyTypeId = Pass; // only from the inside
            Swamp.KeyDrops.HvtNextKeyChance = 0.1f;
            AssertOnly("EntryKey", "cannot be obtained");
            drops.HvtNextKeyChance = 0.25f; // dropped, not sold
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));

            // An offer that waits for something done in the sector itself does not count.
            drops.HvtNextKeyChance = 0f;
            _catalog.Contracts.Contracts.Add(new ContractDefinition
            {
                ContractId = "inside", Kind = ContractObjectiveKind.ExtractSector, SectorId = "swamp", TargetCount = 1, OneTime = true, GrantsFlag = "been_there"
            });
            offer.RequiredFlag = "been_there";
            offers.Add(offer);
            AssertOnly("EntryKey", "cannot be obtained");
        }

        [Fact]
        public void AnOfferNeedsAFlagThatSomethingGrants()
        {
            _catalog.FindMerchant("trader").Offers.Single(o => o.TypeId == Pass).RequiredFlag = "nothing_grants_this";
            AssertOnly("FlagGraph", "nothing_grants_this");
        }

        [Fact]
        public void AMerchantOffersEachItemOnce()
        {
            _catalog.FindMerchant("trader").Offers.Add(new TraderOfferEntry { TypeId = Pass });
            AssertOnly("DuplicateOffer", Pass);
        }

        private void AssertOnly(string rule, string detail)
        {
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog));
            Assert.Equal(rule, issue.Rule);
            Assert.Contains(detail, issue.Detail);
        }
    }

    public class Milestone10EntryKeyTests
    {
        private const string Pass = "key_radioTower_01";

        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void TheSwampRaisesHeatByFifty()
        {
            var profile = Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.Extracted, new LoadoutSnapshot());
            profile.ActiveRun.SectorId = "swamp";
            Assert.Equal(50, Settle(profile, out var report).Hideout.Heat);
            Assert.Equal((50, "", false), (report.HeatDelta, report.EntryKeyConsumedName, report.EntryKeyRefunded));
        }

        [Fact]
        public void ACarriedKeyGoesBeforeOneInTheStash()
        {
            var profile = Make.NewCampaign(0);
            var stash = Put(profile.HomeInventory.Stash, 0);
            var hotbar = Put(profile.HomeInventory.Hotbar, 0);
            var backpack = Put(profile.HomeInventory.PlayerInventory, 4);
            Assert.Equal(backpack.InstanceId, Deploy(profile).ActiveRun.EntryKeyEscrow.InstanceId);
            profile.HomeInventory.PlayerInventory.Slots.Clear();
            Assert.Equal(hotbar.InstanceId, Deploy(profile).ActiveRun.EntryKeyEscrow.InstanceId);
            profile.HomeInventory.Hotbar.Slots.Clear();
            var after = Deploy(profile);
            Assert.Equal(stash.InstanceId, after.ActiveRun.EntryKeyEscrow.InstanceId);
            Assert.Empty(after.HomeInventory.Stash.Slots);
        }

        [Fact]
        public void WithTwoKeysTheSpareStaysInTheStash()
        {
            var profile = Make.NewCampaign(0);
            var carried = Put(profile.HomeInventory.PlayerInventory, 0);
            var spare = Put(profile.HomeInventory.Stash, 3);
            var after = Deploy(profile);
            Assert.Equal(carried.InstanceId, after.ActiveRun.EntryKeyEscrow.InstanceId);
            Assert.Empty(InventoryOperations.EnumerateItems(after.ActiveRun.DeployedLoadout));
            Assert.Equal(spare.InstanceId, Assert.Single(InventoryOperations.EnumerateOwned(after)).InstanceId);
        }

        [Fact]
        public void AStackLosesOneUnitThatGetsItsOwnId()
        {
            var profile = Make.NewCampaign(0);
            var stack = Put(profile.HomeInventory.Stash, 0);
            stack.Amount = 3;
            var after = Deploy(profile);
            var left = Assert.Single(after.HomeInventory.Stash.Slots).Item;
            Assert.Equal((stack.InstanceId, 2), (left.InstanceId, left.Amount));
            Assert.Equal(1, after.ActiveRun.EntryKeyEscrow.Amount);
            Assert.NotEqual(stack.InstanceId, after.ActiveRun.EntryKeyEscrow.InstanceId);
        }

        [Fact]
        public void WithoutAUsableKeyNothingIsDeployed()
        {
            var profile = Make.NewCampaign(0);
            Refused(profile, "Missing required entry key: Swamp Pass.");
            Put(profile.HomeInventory.Stash, 0).Origin = ItemOrigin.IssuedRecovery;
            Refused(profile, "Missing required entry key: Swamp Pass.");
            profile.SecurePouch = Make.Pouch(Make.Item(Pass));
            Refused(profile, "Entry key is in your Secure Case. Move it to backpack or stash first.");

            // One in the case does not get in the way of another one, and stays there.
            Put(profile.HomeInventory.Stash, 1);
            Assert.Equal(Pass, Assert.Single(Deploy(profile).ActiveRun.DeployedSecurePouch.Slots).Item.TypeId);
        }

        [Fact]
        public void OtherSectorsTakeNoKey()
        {
            var profile = Make.NewCampaign(0);
            Put(profile.HomeInventory.Stash, 0);
            var after = Deploy(profile, "old_woods");
            Assert.Null(after.ActiveRun.EntryKeyEscrow);
            Assert.Single(after.HomeInventory.Stash.Slots);
        }

        [Fact]
        public void ARefundReturnsTheVeryKey()
        {
            var profile = Make.NewCampaign(0);
            var key = Put(profile.HomeInventory.PlayerInventory, 0);
            var after = Settle(End(Deploy(profile), RunOutcomeKind.Refunded), out var report);
            Assert.Equal(key.InstanceId, Assert.Single(after.HomeInventory.Stash.Slots).Item.InstanceId);
            Assert.Equal((true, "Swamp Pass"), (report.EntryKeyRefunded, report.EntryKeyConsumedName));
            AssertSameFromHistory(after, report);
        }

        [Fact]
        public void ARefundedKeyWhoseIdIsTakenGetsANewOne()
        {
            var profile = Make.NewCampaign(0);
            Put(profile.HomeInventory.Stash, 0);
            var run = End(Deploy(profile), RunOutcomeKind.Refunded);
            var twin = Make.Item("rag");
            twin.InstanceId = run.ActiveRun.EntryKeyEscrow.InstanceId;
            run.InsuranceDeliveries.Add(new InsuranceDelivery { DeliveryId = "d", Items = { twin } });
            var key = Assert.Single(InventoryOperations.EnumerateOwned(Settle(run, out _)));
            Assert.Equal(Pass, key.TypeId);
            Assert.NotEqual(twin.InstanceId, key.InstanceId);
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void EveryOtherOutcomeUsesTheKeyUp(RunOutcomeKind outcome)
        {
            var profile = Make.NewCampaign(0);
            Put(profile.HomeInventory.PlayerInventory, 0);
            var after = Settle(End(Deploy(profile), outcome), out var report);
            Assert.Empty(InventoryOperations.EnumerateOwned(after));
            Assert.Equal((false, "Swamp Pass"), (report.EntryKeyRefunded, report.EntryKeyConsumedName));
            Assert.Equal(Pass, Assert.Single(after.CompletedRuns).EntryKeyConsumedTypeId);
            Assert.Empty(report.LostItems);
            AssertSameFromHistory(after, report);
        }

        [Fact]
        public void ARefundWithoutAKeySaysNothingAboutOne()
        {
            var after = Settle(Make.WithRun(Make.NewCampaign(0), RunOutcomeKind.Refunded), out var report);
            Assert.Equal((false, ""), (report.EntryKeyRefunded, report.EntryKeyConsumedName));
            AssertSameFromHistory(after, report);
        }

        private void AssertSameFromHistory(CampaignProfile profile, RaidSummaryReport report)
        {
            var again = RaidSettlementCalculator.ReportFromRecord(Assert.Single(profile.CompletedRuns), _catalog);
            Assert.Equal((report.EntryKeyRefunded, report.EntryKeyConsumedName), (again.EntryKeyRefunded, again.EntryKeyConsumedName));
        }

        private static SerializedItem Put(SerializedInventory inventory, int slot)
        {
            var key = Make.Item(Pass);
            InventoryOperations.SetSlot(inventory, slot, key);
            return key;
        }

        private static CampaignProfile Deploy(CampaignProfile profile, string sector = "swamp")
        {
            var store = new MemoryStore(profile.Clone());
            return store.PrepareDeployment(store.Current.HomeInventory, sector, 1, 1);
        }

        private static void Refused(CampaignProfile profile, string message)
        {
            var store = new MemoryStore(profile.Clone());
            Assert.Equal(message, Assert.Throws<InvalidOperationException>(() => store.PrepareDeployment(store.Current.HomeInventory, "swamp", 1, 1)).Message);
            Assert.Equal(1, store.Current.CampaignRevision);
            Assert.Null(store.Current.ActiveRun);
        }

        private static CampaignProfile End(CampaignProfile profile, RunOutcomeKind outcome)
        {
            var ended = profile.Clone();
            ended.ActiveRun.Status = RunLedgerStatus.OutcomeCaptured;
            ended.ActiveRun.CapturedOutcome = outcome;
            ended.ActiveRun.CapturedInventory = outcome == RunOutcomeKind.Extracted ? ended.ActiveRun.DeployedLoadout.Clone() : null;
            return ended;
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
        {
            return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);
        }
    }
}
