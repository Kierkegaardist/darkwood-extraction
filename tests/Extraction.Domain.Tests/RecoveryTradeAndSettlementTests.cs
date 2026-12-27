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
        [InlineData(149, 11, false)] // 149 + 99 sellable
        [InlineData(40, 0, true)]
        [InlineData(149, 0, true)]
        [InlineData(150, 0, false)]
        [InlineData(141, 1, false)]  // exactly 150
        [InlineData(140, 1, true)]   // 149
        public void EligibilityComparesCreditsPlusSellableGearWithTheThreshold(int credits, int rags, bool expected)
        {
            var result = RecoveryKitPolicy.Evaluate(ProfileWithRags(credits, rags), _catalog);
            Assert.Equal(expected, result.Eligible);
            Assert.Equal(credits + rags * 9, result.CombinedLiquidity);
            Assert.Equal(150, result.Threshold);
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
        [InlineData(149, true)]
        [InlineData(150, false)]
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
            var profile = Make.Profile(100);
            profile.OverflowItems.Add(Make.Item("rag", 6)); // 6 * 9 = 54
            var result = RecoveryKitPolicy.Evaluate(profile, _catalog);
            Assert.Equal(54, result.LiquidatableValue);
            Assert.Equal(154, result.CombinedLiquidity);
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
            var profile = Make.Profile(400);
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
            Assert.Equal(245, report.EstimatedHaulValue);
            Assert.Equal("toolbox", Assert.Single(InventoryOperations.EnumerateItems(after.HomeInventory)).TypeId);
            Assert.Equal(string.Empty, after.ActiveRecoveryKitId);
            Assert.Equal(1, after.Standing);
            Assert.True(after.Credits + EconomyCalculator.ComputeLiquidatableValue(after.HomeInventory, _catalog) >= 150);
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
            Assert.Equal(80, report.LostKitValue);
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
            Assert.Equal(80, report.LostKitValue);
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

    public class SecurePouchRuleTests
    {
        private const string Key = "key_treeVillage_granny_01";
        private readonly ContentCatalog _catalog = Content.Load();

        // ---- eligibility and capacity ----

        [Theory]
        [InlineData("torch", false)]
        [InlineData("weapon_pistol_02_semi", false)]
        [InlineData("weapon_shotgun_02_pumpAction", false)]
        [InlineData("knife", false)]
        [InlineData("axe", false)]
        [InlineData("not_in_the_catalog", false)]
        [InlineData(Key, true)]
        [InlineData("ammo_single_shotgun", true)]
        [InlineData("bandages", true)]
        [InlineData("toolbox", true)]
        [InlineData("flashlight", true)]
        [InlineData("gasoline", true)]
        [InlineData("molotov", true)]
        public void ThePouchHoldsNoWeaponsAndNothingUnknown(string typeId, bool allowed)
        {
            Assert.Equal(allowed, SecurePouchEligibilityPolicy.CanStore(Make.Item(typeId), _catalog, out var reason));
            Assert.Equal(allowed, reason.Length == 0);
            Assert.False(SecurePouchEligibilityPolicy.CanStore(Make.Item(typeId, origin: ItemOrigin.IssuedRecovery), _catalog, out _));
        }

        [Fact]
        public void OnlyTheSecureCaseWidensThePouch()
        {
            var profile = Make.NewCampaign(0);
            profile.SecurePouch = Make.Pouch(Make.Item("rag"), Make.Item("rag"), Make.Item("rag"));
            profile.LegacyEntitlements = new LegacyCapacityEntitlements { MinBackpackSlots = 30, MinHotbarSlots = 30, MinStashSlots = 99 };
            Assert.Equal(1, Slots());
            profile.Upgrades.SecureCaseLevel = 1;
            Assert.Equal(2, Slots());
            _catalog.Balance.SecurePouchCapacity = 9;
            Assert.Equal(2, Slots());
            _catalog.Balance.SecurePouchCapacity = 0;
            profile.Upgrades.SecureCaseLevel = 0;
            Assert.Equal(1, Slots());

            int Slots() => CapacityPlanResolver.Resolve(profile, _catalog).SecurePouchSlots;
        }

        [Fact]
        public void BuyingTheSecureCaseGrowsThePouchAndKeepsItsContent()
        {
            var definition = _catalog.FindUpgrade("secure_case");
            var profile = Make.NewCampaign(definition.Levels[0].Credits);
            foreach (var material in definition.Levels[0].Materials)
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(material.TypeId, material.Amount), _catalog));
            var key = Make.Item(Key);
            profile.SecurePouch = Make.Pouch(key);

            var store = new MemoryStore(profile);
            var service = new HideoutUpgradeService(store, _catalog);
            Assert.Equal(0, service.GetCurrentLevel(profile, "secure_case"));
            var result = service.PurchaseUpgrade("secure_case");
            Assert.True(result.Success, result.Message);
            Assert.Equal(1, store.Current.Upgrades.SecureCaseLevel);
            Assert.Equal(2, store.Current.SecurePouch.Capacity);
            Assert.Equal(key.InstanceId, Assert.Single(store.Current.SecurePouch.Slots).Item.InstanceId);
        }

        // ---- recovery kit ----

        [Fact]
        public void ThePouchCountsForTheRecoveryKit()
        {
            var profile = Make.Profile(50);
            profile.SecurePouch = Make.Pouch(Make.Item("toolbox")); // sells for 245
            var result = RecoveryKitPolicy.Evaluate(profile, _catalog);
            Assert.Equal((245, false), (result.LiquidatableValue, result.Eligible));

            var issued = RecoveryKitPolicy.IssueKit(Make.Profile(0), _catalog);
            issued.SecurePouch = Make.Pouch(issued.HomeInventory.Hotbar.Slots[2].Item);
            issued.HomeInventory = new HomeInventorySnapshot();
            Assert.True(RecoveryKitPolicy.Evaluate(issued, _catalog).HasActiveRecoveryKit);
            RecoveryKitPolicy.ClearConsumedKit(issued);
            Assert.NotEmpty(issued.ActiveRecoveryKitId);
            Assert.Throws<InvalidOperationException>(() => RecoveryKitPolicy.IssueKit(issued, _catalog));
        }

        // ---- settlement ----

        /// <summary>Every outcome with different items deployed (D), never moved (F) and captured (C).</summary>
        [Theory]
        [InlineData(RunOutcomeKind.Extracted, true, "C")]
        [InlineData(RunOutcomeKind.Extracted, false, "F")]
        [InlineData(RunOutcomeKind.KilledInAction, true, "C")]
        [InlineData(RunOutcomeKind.KilledInAction, false, "F")]
        [InlineData(RunOutcomeKind.Abandoned, true, "F")]
        [InlineData(RunOutcomeKind.Abandoned, false, "F")]
        [InlineData(RunOutcomeKind.Refunded, true, "D")]
        [InlineData(RunOutcomeKind.Refunded, false, "D")]
        public void EachOutcomeReturnsItsOwnVersionOfThePouch(RunOutcomeKind outcome, bool captured, string expected)
        {
            var profile = Raid(outcome, captured ? Make.Pouch(Named("C")) : null, Make.Pouch(Named("F")), Make.Pouch(Named("D")));
            var after = Settle(profile, out var report);
            var item = Assert.Single(after.SecurePouch.Slots).Item;
            Assert.Equal(expected, item.InstanceId);
            Assert.Equal(outcome == RunOutcomeKind.Refunded ? ItemOrigin.FoundInRaid : ItemOrigin.Standard, item.Origin);
            Assert.Equal(1, after.SecurePouch.Capacity);
            if (outcome != RunOutcomeKind.Refunded)
            {
                Assert.Equal(2, report.SecuredItemCount);
                Assert.Equal(2, Assert.Single(report.SecuredItems).Amount);
            }

            SerializedItem Named(string id) => new SerializedItem { InstanceId = id, TypeId = "rag", Amount = 2, Origin = ItemOrigin.FoundInRaid };
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Extracted)]
        public void AnEmptyCapturedPouchBringsNothingBack(RunOutcomeKind outcome)
        {
            var after = Settle(Raid(outcome, Make.Pouch(), Make.Pouch(), Make.Pouch(Make.Item(Key))), out var report);
            Assert.Empty(InventoryOperations.EnumerateOwned(after));
            Assert.Equal(0, report.SecuredItemCount);
        }

        [Fact]
        public void AnExtractionRoutesWhatThePouchMayNotHoldToTheStashThenTheOverflow()
        {
            var issued = Make.Item("bandages", origin: ItemOrigin.IssuedRecovery);
            var captured = Make.Pouch(Make.Item("axe", origin: ItemOrigin.FoundInRaid), issued, Make.Item("pills"), Make.Item("tape", 2), Make.Item("nail", 3));
            var profile = Raid(RunOutcomeKind.Extracted, captured, Make.Pouch(), Make.Pouch());
            profile.HomeInventory.Stash = SerializedInventory.Empty(44);
            for (var i = 0; i < 42; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, i, Make.Item("knife"));

            var after = Settle(profile, out var report);
            Assert.Equal("pills", Assert.Single(after.SecurePouch.Slots).Item.TypeId);
            Assert.Equal(new[] { "axe", "tape" }, after.HomeInventory.Stash.Slots.Skip(42).Select(s => s.Item.TypeId));
            Assert.Equal(ItemOrigin.Standard, after.HomeInventory.Stash.Slots[42].Item.Origin);
            Assert.Equal(44, after.HomeInventory.Stash.Capacity);
            Assert.Equal("nail", Assert.Single(after.OverflowItems).TypeId);
            Assert.Equal((1, 1), (report.ReclaimedIssuedCount, report.SecuredItemCount));
            Assert.Equal(new[] { "axe", "tape", "nail" }, report.RecoveredItems.Select(l => l.TypeId));
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void AFailedRaidDropsWhatThePouchMayNotHoldWithoutBlockingSettlement(RunOutcomeKind outcome)
        {
            var pouch = Make.Pouch(Make.Item("axe"), Make.Item("no_such_item"), Make.Item("torch", origin: ItemOrigin.IssuedRecovery), Make.Item("pills"));
            var after = Settle(Raid(outcome, pouch, pouch.Clone(), pouch.Clone()), out var report);
            Assert.Equal("pills", Assert.Single(InventoryOperations.EnumerateOwned(after)).TypeId);
            Assert.Equal((1, 1), (report.ReclaimedIssuedCount, report.SecuredItemCount));
        }

        [Fact]
        public void GearMovedIntoThePouchIsNotReportedLost()
        {
            var pills = Make.Item("pills", 3);
            var rags = Make.Item("rag", 5);
            var profile = Make.NewCampaign(0);
            profile.Upgrades.SecureCaseLevel = 1;
            InventoryOperations.SetSlot(profile.HomeInventory.Hotbar, 0, pills);
            InventoryOperations.SetSlot(profile.HomeInventory.Hotbar, 1, rags);
            InventoryOperations.SetSlot(profile.HomeInventory.Hotbar, 2, Make.Item("knife"));
            profile = Make.WithRun(profile, RunOutcomeKind.KilledInAction);
            var fewer = rags.Clone();
            fewer.Amount = 2;
            profile.ActiveRun.CapturedSecurePouch = Make.Pouch(pills.Clone(), fewer);

            var after = Settle(profile, out var report);
            Assert.Equal(new[] { ("rag", 3), ("knife", 1) }, report.LostItems.Select(l => (l.TypeId, l.Amount)));
            Assert.Equal(new[] { pills.InstanceId, rags.InstanceId }, after.SecurePouch.Slots.Select(s => s.Item.InstanceId));
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void WhatWasTakenOutOfTheDeployedPouchIsReportedLost(RunOutcomeKind outcome)
        {
            var kept = Make.Item("pills", 2);
            var used = Make.Item("rag", 3);
            var issued = Make.Item("bandages", origin: ItemOrigin.IssuedRecovery);
            var profile = Raid(outcome, Make.Pouch(kept.Clone()), Make.Pouch(kept.Clone()), Make.Pouch(kept, used, issued));
            InventoryOperations.SetSlot(profile.ActiveRun.DeployedLoadout.Hotbar, 0, Make.Item("knife"));

            var after = Settle(profile, out var report);
            Assert.Equal(new[] { ("knife", 1), ("rag", 3) }, report.LostItems.Select(l => (l.TypeId, l.Amount)));
            Assert.Equal(80 + 3 * 9, report.LostKitValue);
            Assert.Equal((107, 4), (after.CompletedRuns[0].LostKitValue, after.CompletedRuns[0].LostItemCount));
            Assert.Equal(kept.InstanceId, Assert.Single(after.SecurePouch.Slots).Item.InstanceId);
            Assert.Equal(0, report.ReclaimedIssuedCount); // it was not in the pouch that came back
        }

        /// <summary>Taken out and put back: it survives death, but abandoning only returns what never left.</summary>
        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction, 0)]
        [InlineData(RunOutcomeKind.Abandoned, 3)]
        public void ARedepositedItemIsLostOnlyByAbandoning(RunOutcomeKind outcome, int lost)
        {
            var rags = Make.Item("rag", 3);
            Settle(Raid(outcome, Make.Pouch(rags.Clone()), Make.Pouch(), Make.Pouch(rags)), out var report);
            Assert.Equal((lost, lost * 9, 3 - lost), (report.LostItems.Sum(l => l.Amount), report.LostKitValue, report.SecuredItemCount));
        }

        [Fact]
        public void AnItemTakenOutOfAnUncapturedPouchComesBackOnce()
        {
            var key = Make.Item(Key);
            var profile = Raid(RunOutcomeKind.Extracted, null, Make.Pouch(key), Make.Pouch(key.Clone()));
            InventoryOperations.SetSlot(profile.ActiveRun.CapturedInventory.PlayerInventory, 0, key.Clone());
            Assert.Single(InventoryOperations.EnumerateOwned(Settle(profile, out _)));
        }

        [Fact]
        public void AReturnedPouchNeverSharesAnIdWithTheHome()
        {
            var profile = Raid(RunOutcomeKind.KilledInAction, Make.Pouch(new SerializedItem { InstanceId = "same", TypeId = "rag" }), Make.Pouch(), Make.Pouch());
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, new SerializedItem { InstanceId = "same", TypeId = "nail" });
            var owned = InventoryOperations.EnumerateOwned(Settle(profile, out _)).ToList();
            Assert.Equal(2, owned.Select(i => i.InstanceId).Distinct().Count());
        }

        [Fact]
        public void VaultsAreReportedRecordedAndAdvanceTheirContracts()
        {
            var profile = Raid(RunOutcomeKind.Extracted, Make.Pouch(Make.Item("rag", 2)), Make.Pouch(), Make.Pouch());
            profile.ActiveRun.SectorId = "silent_forest";
            profile.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "silent_forest", VaultsUnlocked = 1, VaultIdsUnlocked = { "vault_silent_forest" }, HvtDefeated = true };
            foreach (var id in new[] { "vault_any_1", "vault_forest_1", "gate_woods_vault", "gate_woods_hvt" })
                profile.Contracts.ActiveContracts.Add(new ContractProgressEntry { ContractId = id });

            var runId = profile.ActiveRun.RunId;
            var after = Settle(profile, out var first);
            Assert.Equal(new[] { true, true, false, false }, after.Contracts.ActiveContracts.Select(c => c.Completed)); // the last two are for another sector
            RaidSettlementCalculator.Settle(after, runId, _catalog, out var repeated);
            foreach (var report in new[] { first, repeated })
            {
                Assert.Equal((1, 2), (report.VaultsUnlocked, report.SecuredItemCount));
                Assert.Equal("vault_silent_forest", Assert.Single(report.VaultIdsUnlocked));
            }
        }

        private CampaignProfile Raid(RunOutcomeKind outcome, SerializedInventory captured, SerializedInventory floor, SerializedInventory deployed)
        {
            var profile = Make.WithRun(Make.NewCampaign(0), outcome, outcome == RunOutcomeKind.Extracted ? new LoadoutSnapshot() : null);
            profile.ActiveRun.CapturedSecurePouch = captured;
            profile.ActiveRun.SecurePouchFloor = floor;
            profile.ActiveRun.DeployedSecurePouch = deployed;
            return profile;
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
        {
            return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);
        }
    }

    public class TradeTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void OffersUnlockWithMerchantTrust()
        {
            var profile = Make.Profile(1000);
            Assert.DoesNotContain(Core(profile).GetVisibleOffers(), o => o.TypeId == "axe");
            Assert.False(Core(profile).BuyOffer("axe", 1).Success);
            profile.Standing = 3;
            profile.FactionStanding["wolfman"] = 3;
            Assert.DoesNotContain(Core(profile).GetVisibleOffers(), o => o.TypeId == "axe");
            profile.MerchantTrust["wolfman"] = 3;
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
            var store = new MemoryStore(Make.Profile(200)); // one knife costs 170
            var result = new TradeServiceCore(store, _catalog).BuyOffer(typeId, quantity);
            Assert.False(result.Success);
            Assert.Equal(200, result.NewCredits);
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
            Assert.Equal(92, Core(profile).GetSellPrice(knife));
            Assert.Equal(92, Core(profile).SellItemInstance(knife.InstanceId, 1).CreditsDelta);

            profile.MerchantState.ActiveMerchantId = "piotrek";
            Assert.True(Core(profile).BuyOffer("wire", 1).Success);
            Assert.Equal(80, Core(profile).SellItemInstance(knife.InstanceId, 1).CreditsDelta);
        }

        [Fact]
        public void WithoutMerchantsTheLegacyTraderKeepsTrading()
        {
            _catalog.Merchants = new MerchantsCatalogConfig();
            _catalog.RebuildIndexes();
            var core = Core(Make.Profile(200));
            Assert.Equal("THE WOLFMAN", core.GetActiveMerchant().DisplayName);
            Assert.Contains(core.GetVisibleOffers(), o => o.TypeId == "wire");
            Assert.True(core.BuyOffer("knife", 1).Success);
            Assert.Equal(80, core.GetSellPrice(Make.Item("knife")));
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
