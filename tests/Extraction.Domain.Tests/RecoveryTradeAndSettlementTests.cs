using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class RecoveryKitTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(99, 11, false)] // 99 + 99 sellable
        [InlineData(40, 0, true)]
        [InlineData(99, 0, true)]
        [InlineData(100, 0, false)]
        [InlineData(91, 1, false)]  // exactly 100
        [InlineData(90, 1, true)]   // 99
        public void EligibilityComparesCreditsPlusSellableGearWithTheThreshold(int credits, int rags, bool expected)
        {
            var result = RecoveryKitPolicy.Evaluate(ProfileWithRags(credits, rags), _catalog);
            Assert.Equal(expected, result.Eligible);
            Assert.Equal(credits + rags * 9, result.CombinedLiquidity);
            Assert.Equal(100, result.Threshold);
        }

        [Fact]
        public void FortyCreditsPlusFiftySellableIsEligible()
        {
            var profile = Make.Profile(40);
            InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item("nail", 8), _catalog);   // 32
            InventoryOperations.AddItem(profile.HomeInventory.Hotbar, Make.Item("rag", 2), _catalog);   // 18
            var result = RecoveryKitPolicy.Evaluate(profile, _catalog);
            Assert.Equal(50, result.LiquidatableValue);
            Assert.True(result.Eligible);
        }

        [Fact]
        public void IssuedKitIsTaggedAndTheOriginalProfileIsUntouched()
        {
            var profile = Make.Profile(0);
            var issued = RecoveryKitPolicy.IssueKit(profile, _catalog);
            var items = InventoryOperations.EnumerateItems(issued.HomeInventory.Hotbar).ToList();

            Assert.Equal(new[] { "stick", "torch", "bandages" }, items.Select(i => i.TypeId));
            Assert.All(items, i => Assert.Equal(ItemOrigin.IssuedRecovery, i.Origin));
            Assert.All(items, i => Assert.Equal(issued.ActiveRecoveryKitId, i.IssuedKitId));
            Assert.All(items, i => Assert.Equal(0, EconomyCalculator.GetUnitSellValue(i, _catalog)));
            Assert.Equal(50f, items[0].Durability);
            Assert.Empty(InventoryOperations.EnumerateItems(profile.HomeInventory));
            Assert.Equal(string.Empty, profile.ActiveRecoveryKitId);
        }

        [Fact]
        public void ShufflingOrForgettingTheKitCannotUnlockASecondOne()
        {
            var issued = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);

            var moved = issued.Clone();
            moved.HomeInventory.Stash.Slots.AddRange(moved.HomeInventory.Hotbar.Slots);
            moved.HomeInventory.Hotbar.Slots.Clear();
            Assert.False(RecoveryKitPolicy.Evaluate(moved, _catalog).Eligible);

            moved.ActiveRecoveryKitId = string.Empty; // items alone are enough to block
            Assert.False(RecoveryKitPolicy.Evaluate(moved, _catalog).Eligible);

            var onePieceLeft = issued.Clone();
            onePieceLeft.HomeInventory.Hotbar.Slots.RemoveRange(1, 2);
            Assert.False(RecoveryKitPolicy.Evaluate(onePieceLeft, _catalog).Eligible);
            Assert.Throws<InvalidOperationException>(() => RecoveryKitPolicy.IssueKit(onePieceLeft, _catalog));
        }

        [Theory]
        [InlineData(99, true)]
        [InlineData(100, false)]
        public void AConsumedKitNoLongerBlocksANewOne(int credits, bool eligible)
        {
            var consumed = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);
            var oldKit = consumed.ActiveRecoveryKitId;
            consumed.Credits = credits;
            consumed.HomeInventory = new HomeInventorySnapshot();

            var result = RecoveryKitPolicy.Evaluate(consumed, _catalog);
            Assert.False(result.HasActiveRecoveryKit);
            Assert.Equal(eligible, result.Eligible);
            if (!eligible)
                return;
            var renewed = RecoveryKitPolicy.IssueKit(consumed, _catalog);
            Assert.NotEqual(oldKit, renewed.ActiveRecoveryKitId);
            Assert.All(InventoryOperations.EnumerateItems(renewed.HomeInventory), i => Assert.Equal(renewed.ActiveRecoveryKitId, i.IssuedKitId));
        }

        [Fact]
        public void AKitOutOnARaidStillCountsAsActive()
        {
            var raiding = Make.WithRun(RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog), RunOutcomeKind.None);
            var result = RecoveryKitPolicy.Evaluate(raiding, _catalog);
            Assert.True(result.HasActiveRecoveryKit);
            Assert.False(result.Eligible);
        }

        [Fact]
        public void IssuedGearInOverflowStillBlocksASecondKit()
        {
            var issued = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);
            var piece = issued.HomeInventory.Hotbar.Slots[0].Item;
            issued.HomeInventory = new HomeInventorySnapshot();
            issued.OverflowItems.Add(piece);

            var result = RecoveryKitPolicy.Evaluate(issued, _catalog);
            Assert.True(result.HasActiveRecoveryKit);
            Assert.False(result.Eligible);
            Assert.Throws<InvalidOperationException>(() => RecoveryKitPolicy.IssueKit(issued, _catalog));
        }

        [Fact]
        public void SellableItemsInOverflowCountTowardLiquidatableValue()
        {
            var profile = Make.Profile(50);
            profile.OverflowItems.Add(Make.Item("rag", 6)); // 6 * 9 = 54
            var result = RecoveryKitPolicy.Evaluate(profile, _catalog);
            Assert.Equal(54, result.LiquidatableValue);
            Assert.Equal(104, result.CombinedLiquidity);
            Assert.False(result.Eligible);
        }

        [Fact]
        public void KitFallsBackToTheStashAndNeverMergesWithOwnItems()
        {
            var profile = Make.Profile(0);
            for (var i = 0; i < 6; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Hotbar, i, Make.Item("bandages", origin: ItemOrigin.Starter));
            for (var i = 0; i < 12; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.PlayerInventory, i, Make.Item("junk"));
            _catalog.Balance.MinimumViableKitCost = 1000;

            var issued = RecoveryKitPolicy.IssueKit(profile, _catalog);
            Assert.Equal(3, InventoryOperations.EnumerateItems(issued.HomeInventory.Stash).Count(InventoryOperations.IsIssued));
            Assert.All(InventoryOperations.EnumerateItems(issued.HomeInventory.Hotbar), i => Assert.Equal(1, i.Amount));
        }

        [Fact]
        public void ReclaimRemovesOnlyIssuedItems()
        {
            var loadout = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog).HomeInventory.ToLoadout();
            InventoryOperations.AddItem(loadout.PlayerInventory, Make.Item("axe", origin: ItemOrigin.FoundInRaid), _catalog);
            var kept = RecoveryKitPolicy.ReclaimIssuedItems(loadout, out var count);
            Assert.Equal(3, count);
            Assert.Equal("axe", Assert.Single(InventoryOperations.EnumerateItems(kept)).TypeId);
            Assert.Equal(4, InventoryOperations.EnumerateItems(loadout).Count());
        }

        [Fact]
        public void FiveFailedRaidsThenARecoveryKitStillLeadToASuccessfulExtraction()
        {
            var profile = Make.Profile(250);
            foreach (var spec in _catalog.Balance.StarterLoadout)
                InventoryOperations.AddItem(profile.HomeInventory.Hotbar, InventoryOperations.CreateFromSpec(spec, _catalog, ItemOrigin.Starter), _catalog);

            for (var raid = 0; raid < 5; raid++)
            {
                // Re-equip as well as the budget allows, and fall back to a kit when it no longer does.
                var store = new MemoryStore(profile);
                var trade = new TradeServiceCore(store, _catalog);
                while (trade.BuyOffer("plank_nails", 1).Success) { }
                if (trade.CheckRecoveryEligibility().Eligible)
                    Assert.True(trade.ClaimRecoveryKit().Success);
                var home = store.Current.Clone();
                foreach (var slot in home.HomeInventory.Stash.Slots)
                    InventoryOperations.AddItem(home.HomeInventory.PlayerInventory, slot.Item, _catalog);
                home.HomeInventory.Stash.Slots.Clear();
                profile = Settle(Make.WithRun(home, raid % 2 == 0 ? RunOutcomeKind.KilledInAction : RunOutcomeKind.Abandoned), out _);
                Assert.Empty(InventoryOperations.EnumerateItems(profile.HomeInventory));
            }

            var broke = new MemoryStore(profile);
            var core = new TradeServiceCore(broke, _catalog);
            Assert.True(core.CheckRecoveryEligibility().Eligible);
            Assert.True(core.ClaimRecoveryKit().Success);
            Assert.False(core.ClaimRecoveryKit().Success);

            var survivors = broke.Current.HomeInventory.ToLoadout();
            InventoryOperations.AddItem(survivors.PlayerInventory, Make.Item("toolbox", origin: ItemOrigin.FoundInRaid), _catalog);
            var after = Settle(Make.WithRun(broke.Current, RunOutcomeKind.Extracted, survivors), out var report);

            Assert.Equal(3, report.ReclaimedIssuedCount);
            Assert.Equal(108, report.EstimatedHaulValue);
            Assert.Equal("toolbox", Assert.Single(InventoryOperations.EnumerateItems(after.HomeInventory)).TypeId);
            Assert.Equal(string.Empty, after.ActiveRecoveryKitId);
            Assert.Equal(1, after.Standing);
            Assert.True(after.Credits + EconomyCalculator.ComputeLiquidatableValue(after.HomeInventory, _catalog) >= 100);
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
        {
            return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);
        }

        private CampaignProfile ProfileWithRags(int credits, int rags)
        {
            var profile = Make.Profile(credits);
            for (var i = 0; i < rags; i++)
                InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item("rag"), _catalog);
            return profile;
        }
    }

    public class SettlementTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void FailureLosesTheLoadoutAndKeepsTheStash(RunOutcomeKind outcome)
        {
            var profile = Equipped();
            var stashItem = InventoryOperations.EnumerateItems(profile.HomeInventory.Stash).Single();
            var after = Settle(Make.WithRun(profile, outcome), out var report);
            Assert.Equal(stashItem.InstanceId, Assert.Single(InventoryOperations.EnumerateItems(after.HomeInventory)).InstanceId);
            Assert.Equal(42, report.LostKitValue);
            Assert.Equal(0, report.StandingDelta);
            Assert.Equal(outcome == RunOutcomeKind.KilledInAction ? 1 : 0, after.TotalDeaths);
            Assert.Equal(outcome == RunOutcomeKind.Abandoned ? 1 : 0, after.TotalAbandons);
        }

        [Fact]
        public void ExtractionPaysStandingBonusesAndTurnsLootIntoOwnedItems()
        {
            var survivors = new LoadoutSnapshot();
            InventoryOperations.AddItem(survivors.PlayerInventory, Make.Item("rag", 3, ItemOrigin.FoundInRaid), _catalog);
            var profile = Make.WithRun(Equipped(), RunOutcomeKind.Extracted, survivors);
            profile.ActiveRun.LootedLastTransmission = true;
            profile.ActiveRun.ReachedNightfall = true;

            var after = Settle(profile, out var report);
            Assert.Equal(3, report.StandingDelta);
            Assert.Equal(3, after.Standing);
            Assert.Equal(ItemOrigin.FoundInRaid, Assert.Single(report.RecoveredItems).Origin);
            Assert.Equal(ItemOrigin.Standard, Assert.Single(InventoryOperations.EnumerateItems(after.HomeInventory.PlayerInventory)).Origin);
        }

        [Theory]
        [InlineData(54)]
        [InlineData(0)] // the stash is full as well
        public void AnItemHeldWithAFullBackpackSettlesIntoTheStash(int stashCapacity)
        {
            var survivors = new LoadoutSnapshot();
            for (var i = 0; i < 12; i++)
                InventoryOperations.SetSlot(survivors.PlayerInventory, i, Make.Item("junk"));
            var held = Make.Item("toolbox", origin: ItemOrigin.FoundInRaid);
            survivors.PlayerInventory.Slots.Add(new SerializedSlot { Index = survivors.PlayerInventory.Capacity++, Item = held });
            var profile = Make.Profile(0);
            profile.HomeInventory.Stash = SerializedInventory.Empty(stashCapacity);

            var after = Settle(Make.WithRun(profile, RunOutcomeKind.Extracted, survivors), out _).HomeInventory;
            Assert.Equal(12, after.PlayerInventory.Capacity);
            Assert.Equal(12, after.PlayerInventory.Slots.Count);
            Assert.Equal(held.InstanceId, Assert.Single(after.Stash.Slots).Item.InstanceId);
        }

        [Fact]
        public void RefundReturnsTheLoadoutAndKeepsTheKitActive()
        {
            var profile = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);
            var after = Settle(Make.WithRun(profile, RunOutcomeKind.Refunded), out _);
            Assert.Equal(3, InventoryOperations.EnumerateItems(after.HomeInventory.Hotbar).Count());
            Assert.Equal(profile.ActiveRecoveryKitId, after.ActiveRecoveryKitId);
        }

        [Fact]
        public void SettlingTwiceChangesNothing()
        {
            var profile = Make.WithRun(Equipped(), RunOutcomeKind.KilledInAction);
            var runId = profile.ActiveRun.RunId;
            var once = RaidSettlementCalculator.Settle(profile, runId, _catalog, out _);
            var twice = RaidSettlementCalculator.Settle(once, runId, _catalog, out var report);
            Assert.Equal(1, twice.TotalDeaths);
            Assert.Single(twice.CompletedRuns);
            Assert.Equal(42, report.LostKitValue);
        }

        [Fact]
        public void HistoryIsCappedAndStandingNeverGoesNegative()
        {
            _catalog.Balance.MaxCompletedRunHistory = 3;
            _catalog.Balance.AbandonStandingPenalty = 2;
            var profile = Make.Profile(0);
            profile.Standing = 1;
            for (var i = 0; i < 5; i++)
                profile = Settle(Make.WithRun(profile, RunOutcomeKind.Abandoned), out _);
            Assert.Equal(3, profile.CompletedRuns.Count);
            Assert.Equal(5, profile.TotalAbandons);
            Assert.Equal(0, profile.Standing);
        }

        [Fact]
        public void KitPiecesLeftInTheStashStayThereAndStayActive()
        {
            var profile = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);
            var kit = profile.ActiveRecoveryKitId;
            var torch = profile.HomeInventory.Hotbar.Slots[1].Item;
            InventoryOperations.SetSlot(profile.HomeInventory.Hotbar, 1, null);
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, torch);
            var after = Settle(Make.WithRun(profile, RunOutcomeKind.KilledInAction), out var report);
            Assert.Equal(2, report.ReclaimedIssuedCount);
            Assert.Equal(kit, after.ActiveRecoveryKitId);
            Assert.False(RecoveryKitPolicy.Evaluate(after, _catalog).Eligible);
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
        {
            return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);
        }

        private CampaignProfile Equipped()
        {
            var profile = Make.Profile(10);
            InventoryOperations.AddItem(profile.HomeInventory.Hotbar, Make.Item("knife"), _catalog);
            InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item("tape", 2), _catalog);
            return profile;
        }
    }

    public class TradeTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void OffersUnlockWithStanding()
        {
            var profile = Make.Profile(1000);
            Assert.DoesNotContain(Core(profile).GetVisibleOffers(), o => o.TypeId == "axe");
            Assert.False(Core(profile).BuyOffer("axe", 1).Success);
            profile.Standing = 3;
            Assert.Contains(Core(profile).GetVisibleOffers(), o => o.TypeId == "axe");
            Assert.True(Core(profile).BuyOffer("axe", 1).Success);
        }

        [Fact]
        public void BuyingChargesPerBundleAndStacksInTheStash()
        {
            var store = new MemoryStore(Make.Profile(100, "piotrek"));
            var core = new TradeServiceCore(store, _catalog);
            var result = core.BuyOffer("nail", 3);
            Assert.True(result.Success);
            Assert.Equal(-60, result.CreditsDelta);
            Assert.Equal(2, result.NewCampaignRevision);
            Assert.True(core.BuyOffer("nail", 1).Success);
            Assert.Equal(8, Assert.Single(InventoryOperations.EnumerateItems(store.Current.HomeInventory)).Amount);
            Assert.Equal(20, store.Current.Credits);
        }

        [Theory]
        [InlineData("knife", 0)]
        [InlineData("knife", -5)]
        [InlineData("knife", 2)]            // too expensive
        [InlineData("knife", int.MaxValue)]
        [InlineData("nothing", 1)]
        public void RejectedPurchasesChangeNothing(string typeId, int quantity)
        {
            var store = new MemoryStore(Make.Profile(100));
            var result = new TradeServiceCore(store, _catalog).BuyOffer(typeId, quantity);
            Assert.False(result.Success);
            Assert.Equal(100, result.NewCredits);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Fact]
        public void APurchaseThatDoesNotFitIsRejectedWhole()
        {
            var profile = Make.Profile(10000);
            profile.HomeInventory.Stash = SerializedInventory.Empty(1);
            profile.HomeInventory.PlayerInventory = SerializedInventory.Empty(1);
            var store = new MemoryStore(profile);
            Assert.False(new TradeServiceCore(store, _catalog).BuyOffer("knife", 3).Success);
            Assert.Equal(10000, store.Current.Credits);
            Assert.Empty(InventoryOperations.EnumerateItems(store.Current.HomeInventory));
        }

        [Fact]
        public void SellingPartOfAStackPaysPerUnit()
        {
            var profile = Make.Profile(0);
            var rags = Make.Item("rag", 5);
            InventoryOperations.SetSlot(profile.HomeInventory.PlayerInventory, 3, rags);
            var store = new MemoryStore(profile);
            var core = new TradeServiceCore(store, _catalog);
            Assert.Equal(18, core.SellItemInstance(rags.InstanceId, 2).NewCredits);
            Assert.False(core.SellItemInstance(rags.InstanceId, 4).Success);
            Assert.True(core.SellItemInstance(rags.InstanceId, 3).Success);
            Assert.False(core.SellItemInstance(rags.InstanceId, 1).Success);
            Assert.Equal(45, store.Current.Credits);
        }

        [Fact]
        public void IssuedItemsCannotBeSoldAndRaidsCloseTheShop()
        {
            var store = new MemoryStore(RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog));
            var core = new TradeServiceCore(store, _catalog);
            var stick = InventoryOperations.EnumerateItems(store.Current.HomeInventory).First();
            Assert.False(core.SellItemInstance(stick.InstanceId, 1).Success);

            var raiding = Core(Make.WithRun(Make.Profile(500), RunOutcomeKind.None));
            Assert.False(raiding.BuyOffer("knife", 1).Success);
            Assert.False(raiding.ClaimRecoveryKit().Success);
        }

        [Fact]
        public void EachMerchantSellsTheirOwnGoodsAndPaysMoreForTheirSpecialty()
        {
            var profile = Make.Profile(1000);
            var knife = Make.Item("knife");
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, knife);
            Assert.Equal("wolfman", Core(profile).GetActiveMerchant().MerchantId);
            Assert.False(Core(profile).BuyOffer("wire", 1).Success);
            Assert.Equal(48, Core(profile).GetSellPrice(knife));
            Assert.Equal(48, Core(profile).SellItemInstance(knife.InstanceId, 1).CreditsDelta);

            profile.MerchantState.ActiveMerchantId = "piotrek";
            Assert.True(Core(profile).BuyOffer("wire", 1).Success);
            Assert.Equal(42, Core(profile).SellItemInstance(knife.InstanceId, 1).CreditsDelta);
        }

        [Fact]
        public void WithoutMerchantsTheLegacyTraderKeepsTrading()
        {
            _catalog.Merchants = new MerchantsCatalogConfig();
            _catalog.RebuildIndexes();
            var core = Core(Make.Profile(100));
            Assert.Equal("THE WOLFMAN", core.GetActiveMerchant().DisplayName);
            Assert.Contains(core.GetVisibleOffers(), o => o.TypeId == "wire");
            Assert.True(core.BuyOffer("knife", 1).Success);
            Assert.Equal(42, core.GetSellPrice(Make.Item("knife")));
        }

        [Fact]
        public void APurchaseSplitOverTwoInventoriesGetsDistinctIds()
        {
            var profile = Make.Profile(1000);
            profile.HomeInventory.Stash = SerializedInventory.Empty(1);
            var store = new MemoryStore(profile);
            Assert.True(new TradeServiceCore(store, _catalog).BuyOffer("bandages", 5).Success); // stacks of 3
            var items = InventoryOperations.EnumerateItems(store.Current.HomeInventory).ToList();
            Assert.Equal(new[] { 3, 2 }, items.Select(i => i.Amount));
            Assert.NotEqual(items[0].InstanceId, items[1].InstanceId);
        }

        private TradeServiceCore Core(CampaignProfile profile) => new TradeServiceCore(new MemoryStore(profile), _catalog);
    }
}
