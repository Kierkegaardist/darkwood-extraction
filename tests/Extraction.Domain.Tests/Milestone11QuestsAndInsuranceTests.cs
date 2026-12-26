using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class Milestone11QuestTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        // ---- content ----

        [Fact]
        public void FourMerchantsHaveFourStepsEach()
        {
            Assert.Equal(_catalog.Merchants.RotationOrder, _catalog.Questlines.Questlines.Select(q => q.MerchantId));
            Assert.All(_catalog.Questlines.Questlines, q =>
            {
                Assert.Equal(4, q.Steps.Count);
                Assert.All(q.Steps, s => Assert.Equal(q.MerchantId, s.Contract.IssuerMerchantId));
            });
            Assert.False(Step("trader", 3).Contract.PersistProgressOnDeath);
            Assert.All(_catalog.Questlines.Questlines.SelectMany(q => q.Steps).Where(s => s.Contract.Kind == ContractObjectiveKind.DeliverItems),
                s => Assert.DoesNotContain(_catalog.Merchants.Merchants.SelectMany(m => m.Offers), o => o.TypeId == s.Contract.TargetItemTypeId));
        }

        [Fact]
        public void ContentWithoutQuestlinesStillLoads()
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwx-content-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                foreach (var file in Directory.GetFiles(Content.Directory, "*.json").Where(f => !f.EndsWith("questlines.json")))
                    File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
                Assert.Empty(ContentCatalogLoader.LoadFromDirectory(dir).Questlines.Questlines);
                File.WriteAllText(Path.Combine(dir, "questlines.json"), "{}");
                Assert.Contains("questlines.json", Assert.Throws<InvalidDataException>(() => ContentCatalogLoader.LoadFromDirectory(dir)).Message);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Theory]
        [InlineData("wolfman", "weapon_pistol_03_oneShot", "quest_wolfman_s2")]
        [InlineData("wolfman", "weapon_rifle_01_pellet", "quest_wolfman_s4")]
        [InlineData("trader", "lantern", "quest_trader_s2")]
        [InlineData("piotrek", "firecraft_handgunFrame", "quest_piotrek_s2")]
        [InlineData("piotrek", "firecraft_boltHandle", "quest_piotrek_s4")]
        [InlineData("piotrek", "firecraft_tubularMagazine", "quest_piotrek_s4")]
        public void QuestOffersNeedTheirFlag(string merchant, string typeId, string flag)
        {
            var profile = Make.Profile(5000, merchant);
            profile.Standing = 99;
            var store = new MemoryStore(profile);
            var trade = new TradeServiceCore(store, _catalog);
            Assert.DoesNotContain(trade.GetVisibleOffers(), o => o.TypeId == typeId);
            Assert.False(trade.BuyOffer(typeId, 1).Success);
            profile.UnlockedFlags.Add(flag);
            Assert.True(trade.BuyOffer(typeId, 1).Success);
        }

        // ---- validation ----

        [Fact]
        public void QuestDeliveryResaleRule()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            var step = Step("piotrek", 1).Contract; // one shovel blade
            var offer = new TraderOfferEntry { TypeId = "shovel_edge", BuyPriceOverride = 500 };
            _catalog.FindMerchant("piotrek").Offers.Add(offer);
            step.RewardCredits = 499;
            AssertNoRule("QuestDeliveryResale");
            step.RewardCredits = 500;
            AssertRule("QuestDeliveryResale", "quest_piotrek_2");
            step.RewardCredits = 499;
            step.BonusItemTypeId = "bandages";
            step.BonusItemAmount = 1;
            AssertRule("QuestDeliveryResale", "quest_piotrek_2");

            // Crafted from bought goods counts as well.
            _catalog.FindMerchant("piotrek").Offers.Remove(offer);
            AssertNoRule("QuestDeliveryResale");
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry { OutputTypeId = "shovel_edge", Ingredients = { new RecipeIngredientSpec { TypeId = "toolbox" } } });
            AssertRule("QuestDeliveryResale", "quest_piotrek_2");
        }

        [Fact]
        public void QuestStepsArePartOfTheFlagGraph()
        {
            Step("wolfman", 1).Contract.GrantsFlag = string.Empty;
            AssertRule("FlagGraph", "weapon_pistol_03_oneShot");
            Step("wolfman", 1).Contract.GrantsFlag = "quest_wolfman_s2";

            // The first step waits for the flag of the last.
            Step("wolfman", 0).Contract.RequiredFlags.Add("quest_wolfman_s4");
            AssertRule("FlagGraph", "quest_wolfman_1, quest_wolfman_2, quest_wolfman_3, quest_wolfman_4");
            Step("wolfman", 0).Contract.RequiredFlags[0] = "quest_trader_s2"; // another chain is fine
            AssertNoRule("FlagGraph");
            Step("wolfman", 0).Contract.RequiredFlags[0] = "nobody_grants_this";
            AssertRule("FlagGraph", "nobody_grants_this");
        }

        [Fact]
        public void UnknownAndRepeatedIdsInQuestlinesAreReported()
        {
            Step("piotrek", 1).Contract.TargetItemTypeId = "bad_target";
            Step("trader", 2).Contract.BonusItemTypeId = "bad_bonus";
            Step("trader", 0).Contract.SectorId = "bad_sector";
            Step("the_three", 1).Contract.ContractId = "quest_the_three_1";
            _catalog.Questlines.Questlines[0].MerchantId = "bad_merchant";
            AssertRule("ItemId", "bad_target");
            AssertRule("ItemId", "bad_bonus");
            AssertRule("SectorId", "bad_sector");
            AssertRule("QuestlineId", "quest_the_three_1");
            AssertRule("MerchantId", "bad_merchant");
        }

        // ---- progress ----

        [Fact]
        public void TheActiveStepIsDerivedWithoutChangingTheProfile()
        {
            var profile = Make.NewCampaign(0);
            var before = JsonConvert.SerializeObject(profile);
            var service = Service(profile, out _);
            Assert.Equal("quest_wolfman_1", service.GetActiveStep(profile, "WOLFMAN", out var progress).Contract.ContractId);
            Assert.Equal(("wolfman", "quest_wolfman_1", 0, false), (progress.MerchantId, progress.ActiveStepId, progress.Progress, progress.Completed));
            Assert.Null(service.GetActiveStep(profile, "nobody", out progress));
            Assert.False(progress.Completed);
            Assert.False(service.CanClaim(profile, profile.HomeInventory, "wolfman", out var reason));
            Assert.Equal("Objective not met yet: 0 of 8.", reason);
            Assert.Equal(before, JsonConvert.SerializeObject(profile));

            // Progress saved for a step that is not the active one does not count.
            profile.Questlines.Add(new MerchantQuestProgress { MerchantId = "wolfman", ActiveStepId = "removed_step", Progress = 8 });
            service.GetActiveStep(profile, "wolfman", out progress);
            Assert.Equal(0, progress.Progress);
        }

        [Fact]
        public void ARaidAdvancesEveryChainAndSurplusIsLost()
        {
            var profile = Raid(RunOutcomeKind.KilledInAction, new CapturedRaidFacts { PlayerAttributedKills = 5, FieldCachesLooted = 9 }, "dry_meadow");
            var after = Settle(profile, out var report);
            Assert.Equal(new[] { "FIRST BLOOD: 5/8", "BURIED GOODS: 3/3 - COMPLETE" }, report.QuestUpdates);
            Assert.Equal(new[] { ("wolfman", 5), ("piotrek", 3) }, after.Questlines.Select(q => (q.MerchantId, q.Progress)));
            Assert.Equal(JsonConvert.SerializeObject(after), JsonConvert.SerializeObject(RaidSettlementCalculator.Settle(after, profile.ActiveRun.RunId, _catalog, out _)));

            after = Settle(Raid(RunOutcomeKind.Extracted, new CapturedRaidFacts { PlayerAttributedKills = 50, HvtDefeated = true, FieldCachesLooted = 1 }, "dry_meadow", after), out report);
            Assert.Equal(new[] { "FIRST BLOOD: 8/8 - COMPLETE", "SUPPLY ROUTE: 1/2" }, report.QuestUpdates);

            var service = Service(after, out var store);
            var result = service.ClaimStep("wolfman", "quest_wolfman_1", after.HomeInventory);
            Assert.True(result.Success, result.Message);
            Assert.Equal((200, 1, 0), (result.CreditsEarned, result.StandingEarned, result.RawEssenceEarned));
            service.GetActiveStep(store.Current, "wolfman", out var progress);
            Assert.Equal(("quest_wolfman_2", 0), (progress.ActiveStepId, progress.Progress));
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted, true)]
        [InlineData(RunOutcomeKind.KilledInAction, false)]
        [InlineData(RunOutcomeKind.Abandoned, false)]
        [InlineData(RunOutcomeKind.Refunded, false)]
        public void TheVaultStepNeedsAnExtraction(RunOutcomeKind outcome, bool done)
        {
            var profile = At("trader", 3);
            var after = Settle(Raid(outcome, new CapturedRaidFacts { VaultsUnlocked = 1 }, "old_woods", profile), out var report);
            Assert.Equal(done, report.QuestUpdates.Contains("THE WAY SOUTH: 1/1 - COMPLETE"));
            Assert.Equal(done, Service(after, out _).CanClaim(after, null, "trader", out _));
        }

        [Fact]
        public void ARefundedRunChangesNoQuest()
        {
            var after = Settle(Raid(RunOutcomeKind.Refunded, new CapturedRaidFacts { PlayerAttributedKills = 9 }, "dry_meadow"), out var report);
            Assert.Empty(report.QuestUpdates);
            Assert.Empty(after.Questlines);
        }

        [Fact]
        public void OnlyWonSiegesCountAndThePoweredStepNeedsPower()
        {
            var profile = At("the_three", 2);
            var after = SettleSiege(profile, SiegeOutcomeKind.Defeat, false, out var report);
            Assert.Empty(report.QuestUpdates);
            after = SettleSiege(after, SiegeOutcomeKind.Refunded, false, out report);
            Assert.Empty(report.QuestUpdates);
            after = SettleSiege(after, SiegeOutcomeKind.Victory, false, out report);
            Assert.Equal(new[] { "THEY KNOW THE HOUSE: 1/1 - COMPLETE" }, report.QuestUpdates);
            var service = Service(after, out var store);
            Assert.True(service.ClaimStep("the_three", "quest_the_three_3", null).Success);

            after = SettleSiege(store.Current, SiegeOutcomeKind.Victory, false, out report);
            Assert.Empty(report.QuestUpdates);
            after = SettleSiege(after, SiegeOutcomeKind.Victory, true, out report);
            after = SettleSiege(after, SiegeOutcomeKind.Victory, true, out report);
            Assert.Equal(new[] { "LIGHT IN THE WINDOW: 2/2 - COMPLETE" }, report.QuestUpdates);
            service = Service(after, out store);
            var essence = after.Hideout.RawEssence;
            var result = service.ClaimStep("the_three", "quest_the_three_4", null);
            Assert.Equal((600, 4, "Jar of Meat"), (result.CreditsEarned, result.RawEssenceEarned, result.BonusItemName));
            Assert.Equal(essence + 4, store.Current.Hideout.RawEssence);
            Assert.Null(service.GetActiveStep(store.Current, "the_three", out var progress));
            Assert.True(progress.Completed);
            Assert.True(store.Current.Questlines.Single().Completed);
            Assert.False(service.CanClaim(store.Current, null, "the_three", out var reason));
            Assert.Equal("This questline is complete.", reason);
        }

        [Fact]
        public void StepsFinishedDuringARaidAreAnnouncedOnce()
        {
            var profile = Raid(RunOutcomeKind.None, null, "silent_forest");
            profile.Questlines.Add(new MerchantQuestProgress { MerchantId = "wolfman", ActiveStepId = "quest_wolfman_1", Progress = 6 });
            var before = JsonConvert.SerializeObject(profile);
            var service = Service(profile, out _);
            Assert.Empty(service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts { PlayerAttributedKills = 1 }));
            Assert.Equal(new[] { "FIRST BLOOD" }, service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts { PlayerAttributedKills = 2 }));
            Assert.Equal(before, JsonConvert.SerializeObject(profile));

            // An extraction step is not met by merely being in the sector, and neither is one of another sector.
            profile = Raid(RunOutcomeKind.None, null, "dry_meadow");
            profile.Questlines.Add(new MerchantQuestProgress { MerchantId = "trader", ActiveStepId = "quest_trader_1", Progress = 1 });
            Assert.Empty(service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts()));
            Assert.Equal(new[] { "SUPPLY ROUTE" }, service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts { ExtractionKind = "radio" }));
            Assert.Empty(service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts { ExtractionKind = "radio", SectorId = "old_woods" }));
            profile.Questlines[0].Progress = 2; // met before this raid
            Assert.Empty(service.CheckNewlyCompletedSteps(profile, new CapturedRaidFacts { ExtractionKind = "radio" }));
            Assert.Empty(service.CheckNewlyCompletedSteps(profile, null));
        }

        // ---- claiming ----

        [Fact]
        public void ADeliveryTakesOwnedGoodsFromTheStashOnly()
        {
            var profile = At("piotrek", 3);
            var service = Service(profile, out var store);
            var home = profile.HomeInventory.Clone();
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("firecraft_longBarrel"));
            InventoryOperations.SetSlot(home.Stash, 1, Make.Item("firecraft_longBarrel", origin: ItemOrigin.IssuedRecovery));
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("firecraft_longBarrel"));
            Assert.False(service.CanClaim(profile, home, "piotrek", out var reason));
            Assert.StartsWith("1 of 2 Weapon Barrel", reason);
            Assert.False(service.ClaimStep("piotrek", "quest_piotrek_4", home).Success);
            Assert.Equal(1, store.Current.CampaignRevision);

            InventoryOperations.SetSlot(home.Stash, 2, Make.Item("firecraft_longBarrel"));
            var result = service.ClaimStep("piotrek", "quest_piotrek_4", home);
            Assert.True(result.Success, result.Message);
            Assert.Equal("quest_piotrek_s4", result.UnlockedFlag);
            Assert.Contains("quest_piotrek_s4", store.Current.UnlockedFlags);
            Assert.Equal(2, store.Current.CampaignRevision);
            Assert.Equal(ItemOrigin.IssuedRecovery, Assert.Single(InventoryOperations.EnumerateItems(store.Current.HomeInventory.Stash)).Origin);
            Assert.Single(InventoryOperations.EnumerateItems(store.Current.HomeInventory.PlayerInventory));
            Assert.Equal(3, InventoryOperations.EnumerateItems(home.Stash).Count()); // the caller's copy is not touched
        }

        [Fact]
        public void AStepIsPaidOnceAndASecondClickDoesNotClaimTheNext()
        {
            var profile = At("wolfman", 0, 8);
            var service = Service(profile, out var store);
            Assert.True(service.ClaimStep("wolfman", "quest_wolfman_1", null).Success);
            store.Current.Questlines[0].Progress = 6;
            Assert.Equal("That quest step is no longer active.", service.ClaimStep("wolfman", "quest_wolfman_1", null).Message);
            Assert.Equal((200, 1, 2L), (store.Current.Credits, store.Current.Standing, store.Current.CampaignRevision));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void NothingIsClaimedDuringARaidOrSiege(bool raid)
        {
            var profile = At("wolfman", 0, 8);
            if (raid)
                profile.ActiveRun = new ActiveRunLedger();
            else
                profile.ActiveSiege = new ActiveSiegeLedger();
            var service = Service(profile, out var store);
            Assert.False(service.CanClaim(profile, null, "wolfman", out _));
            Assert.False(service.ClaimStep("wolfman", "quest_wolfman_1", null).Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Fact]
        public void ABonusItemThatDoesNotFitGoesToTheOverflow()
        {
            var profile = At("wolfman", 3, 1);
            FillStash(profile);
            var service = Service(profile, out var store);
            Assert.Equal("Pump-Action Shotgun", service.ClaimStep("wolfman", "quest_wolfman_4", null).BonusItemName);
            Assert.Equal("weapon_shotgun_02_pumpAction", Assert.Single(store.Current.OverflowItems).TypeId);
        }

        [Fact]
        public void ClaimingTheQuestFirstKeepsTheFinishedGateContract()
        {
            // One extraction from the vault finishes both, and both grant the same flag.
            var profile = At("trader", 3, 1);
            profile.Contracts.ActiveContracts.Add(new ContractProgressEntry { ContractId = "gate_woods_vault", InstanceId = "gate", Progress = 1, Completed = true });
            Assert.True(Service(profile, out var store).ClaimStep("trader", "quest_trader_4", null).Success);
            Assert.Contains("chapter2_swamp_key", store.Current.UnlockedFlags);

            var board = new ContractService(store, _catalog);
            Assert.True(board.TurnInContract("gate").Success);
            Assert.Equal(1900, store.Current.Credits);
            Assert.DoesNotContain(store.Current.Contracts.ActiveContracts, c => c.ContractId == "gate_woods_vault");
        }

        [Fact]
        public void QuestsDoNotChangeWhichContractsAreDrawn()
        {
            for (var seed = 0; seed < 50; seed++)
            {
                var plain = Make.NewCampaign(0);
                plain.Contracts.RerollSeed = seed;
                var questing = At("wolfman", 2, 1);
                questing.Contracts.RerollSeed = seed;
                questing.UnlockedFlags.Add("quest_wolfman_s2");
                foreach (var profile in new[] { plain, questing })
                    new ContractService(new MemoryStore(profile), _catalog).EnsureContractsPopulated(profile);
                Assert.Equal(plain.Contracts.ActiveContracts.Select(c => c.InstanceId), questing.Contracts.ActiveContracts.Select(c => c.InstanceId));
            }
        }

        // ---- helpers ----

        private QuestlineStepDefinition Step(string merchantId, int index) => _catalog.Questlines.Questlines.Single(q => q.MerchantId == merchantId).Steps[index];

        /// <summary>A campaign in which the merchant's step with this index is active.</summary>
        private CampaignProfile At(string merchantId, int index, int progress = 0)
        {
            var profile = Make.NewCampaign(0);
            var steps = _catalog.Questlines.Questlines.Single(q => q.MerchantId == merchantId).Steps.Select(s => s.Contract.ContractId).ToList();
            profile.Questlines.Add(new MerchantQuestProgress
            {
                MerchantId = merchantId, CompletedStepIds = steps.Take(index).ToList(), ActiveStepId = steps[index], Progress = progress
            });
            return profile;
        }

        private static CampaignProfile Raid(RunOutcomeKind outcome, CapturedRaidFacts facts, string sector, CampaignProfile profile = null)
        {
            var raid = Make.WithRun(profile ?? Make.NewCampaign(0), outcome, new LoadoutSnapshot());
            raid.ActiveRun.SectorId = sector;
            raid.ActiveRun.CapturedFacts = facts;
            return raid;
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
            => RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);

        private CampaignProfile SettleSiege(CampaignProfile profile, SiegeOutcomeKind outcome, bool powered, out SiegeSummaryReport report)
            => SiegeSettlementCalculator.Settle(Sieges.Active(profile, outcome, powered), "siege", _catalog, out report);

        private QuestlineService Service(CampaignProfile profile, out MemoryStore store)
        {
            store = new MemoryStore(profile);
            return new QuestlineService(store, _catalog);
        }

        internal static void FillStash(CampaignProfile profile)
        {
            for (var i = 0; i < profile.HomeInventory.Stash.Capacity; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, i, Make.Item("toolbox"));
        }

        private void AssertRule(string rule, string detail)
            => Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule && i.Detail.Contains(detail));

        private void AssertNoRule(string rule) => Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule);
    }

    internal static class Sieges
    {
        public static CampaignProfile Active(CampaignProfile profile, SiegeOutcomeKind outcome, bool powered = false)
        {
            var updated = profile.Clone();
            updated.CompletedSieges.Clear();
            updated.Hideout.GeneratorFuelUnits = 50;
            updated.Hideout.GeneratorOn = powered;
            updated.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege", Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = outcome, GeneratorOnAtStart = powered, CapturedSurvivors = new LoadoutSnapshot()
            };
            return updated;
        }
    }

    public class Milestone11InsuranceTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        // ---- quote ----

        [Theory]
        [InlineData("axe", true)]
        [InlineData("weapon_shotgun_02_pumpAction", true)]
        [InlineData("torch", true)]
        [InlineData("flashlight", true)]
        [InlineData("flashlight_02", true)]
        [InlineData("lantern", true)]
        [InlineData("beartrap", true)]
        [InlineData("chainTrap", true)]
        [InlineData("armor_light", true)]
        [InlineData("key_radioTower_01", false)]
        [InlineData("ammo_clip_mediumCal", false)]
        [InlineData("soup_01", false)]
        [InlineData("fabric", false)]
        [InlineData("gasoline", false)]
        [InlineData("brokenGlass", false)]
        [InlineData("scalpel", false)]
        [InlineData("flare", false)]
        [InlineData("unknown", false)]
        public void OnlyLastingGearIsEligible(string typeId, bool eligible)
        {
            Assert.Equal(eligible, RaidInsurancePolicy.IsEligible(Make.Item(typeId), _catalog));
            Assert.False(RaidInsurancePolicy.IsEligible(Make.Item(typeId, 2), _catalog));
            Assert.False(RaidInsurancePolicy.IsEligible(Make.Item(typeId, origin: ItemOrigin.IssuedRecovery), _catalog));
            var recipe = Make.Item(typeId);
            recipe.RecipeFor = "axe";
            Assert.False(RaidInsurancePolicy.IsEligible(recipe, _catalog));
            Assert.False(RaidInsurancePolicy.IsEligible(null, _catalog));
        }

        [Fact]
        public void TheFeeFollowsWearButNotAmmo()
        {
            Assert.Equal(278, Fee(Make.Item("weapon_shotgun_02_pumpAction")));                 // 277.5
            Assert.Equal(278, Fee(Make.Item("weapon_shotgun_02_pumpAction", ammo: 8)));
            Assert.Equal(139, Fee(Make.Item("weapon_shotgun_02_pumpAction", durability: 50f))); // 138.75
            Assert.Equal(278, Fee(Make.Item("weapon_shotgun_02_pumpAction", durability: 500f)));
            Assert.Equal(40, Fee(Make.Item("weapon_shotgun_02_pumpAction", durability: 0f)));
            Assert.Equal(40, Fee(Make.Item("torch")));
            Assert.Equal(84, Fee(Make.Item("axe")));                                           // exactly 15% of 560

            int Fee(SerializedItem item) => RaidInsurancePolicy.Quote(Home(item), _catalog).Fee;
        }

        [Fact]
        public void TheQuoteCoversHotbarAndBackpackOnly()
        {
            var home = Home(Make.Item("axe"));
            InventoryOperations.SetSlot(home.Hotbar, 0, Make.Item("knife"));
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("shovel"));
            var quote = RaidInsurancePolicy.Quote(home, _catalog);
            Assert.Equal((true, 2, 110, 65, 1, ""), (quote.Enabled, quote.EligibleCount, quote.Fee, quote.RecoveryPercent, quote.MaturesAfterOperations, quote.RefusalReason)); // 109.5
            Assert.Equal(new[] { home.PlayerInventory.Slots[0].Item.InstanceId, home.Hotbar.Slots[0].Item.InstanceId }.OrderBy(i => i), quote.EligibleInstanceIds.OrderBy(i => i));

            quote = RaidInsurancePolicy.Quote(Home(Make.Item("rag", 5)), _catalog);
            Assert.Equal((true, 0, 0), (quote.Enabled, quote.EligibleCount, quote.Fee));
            Assert.NotEmpty(quote.RefusalReason);
            _catalog.Balance.Insurance.Enabled = false;
            quote = RaidInsurancePolicy.Quote(home, _catalog);
            Assert.False(quote.Enabled);
            Assert.NotEmpty(quote.RefusalReason);
        }

        // ---- underwriting ----

        [Fact]
        public void DeployingInsuredChargesTheFeeAndRecordsTheTerms()
        {
            var store = Deployed(200, new DeploymentOptions { Insure = true, QuotedInsuranceFee = 84 });
            var insurance = store.Current.ActiveRun.Insurance;
            Assert.Equal((116, 84, 65, 1), (store.Current.Credits, insurance.FeePaid, insurance.RecoveryPercent, insurance.MaturesAfterOperations));
            Assert.Equal(new[] { "axe-1" }, insurance.InsuredInstanceIds);
            Assert.Null(Deployed(200, new DeploymentOptions()).Current.ActiveRun.Insurance);
            Assert.Null(Deployed(200, null).Current.ActiveRun.Insurance);
            Assert.Equal(116, Deployed(200, new DeploymentOptions { Insure = true, QuotedInsuranceFee = 100 }).Current.Credits); // a lower fee is fine
        }

        [Theory]
        [InlineData(83, 84)]  // cannot pay
        [InlineData(500, 83)] // the fee went up since the quote
        public void ARefusedInsuranceStopsTheDeployment(int credits, int quoted)
        {
            var store = Insurable(credits);
            Assert.Throws<InvalidOperationException>(() => Deploy(store, new DeploymentOptions { Insure = true, QuotedInsuranceFee = quoted }));
            Assert.Equal((credits, 1L), (store.Current.Credits, store.Current.CampaignRevision));
            Assert.Null(store.Current.ActiveRun);
        }

        // ---- settlement ----

        [Theory]
        [InlineData(RunOutcomeKind.Extracted, 100, "Expired")]
        [InlineData(RunOutcomeKind.Abandoned, 100, "Forfeited")]
        [InlineData(RunOutcomeKind.Refunded, 184, "Refunded")]
        public void WithoutADeathNothingIsDelivered(RunOutcomeKind outcome, int credits, string status)
        {
            var after = Settle(Insured(outcome, 100, Make.Item("axe")), out var report);
            Assert.Equal(credits, after.Credits);
            Assert.Empty(after.InsuranceDeliveries);
            Assert.Equal((84, 0, 1, status), Terms(report));
            Assert.Equal(Terms(report), Terms(RaidSettlementCalculator.ReportFromRecord(after.CompletedRuns.Single(), _catalog)));
        }

        [Fact]
        public void ADeathReturnsUnloadedCopiesWithTheirWearAndUpgrades()
        {
            _catalog.Balance.Insurance.RecoveryPercent = 100;
            var gun = Make.Item("weapon_pistol_02_semi", origin: ItemOrigin.Starter, durability: 37.5f, ammo: 8);
            gun.ShouldBeActive = true;
            gun.UpgradeIds.Add("scope");
            gun.Modifiers.Add(new SerializedModifier { Type = 3, Strength = 0.5f });
            var profile = Insured(RunOutcomeKind.KilledInAction, 100, gun, Make.Item("rag", 5));
            var after = Settle(profile, out var report);
            Assert.Equal((84, 1, 1, "Recovered"), Terms(report));
            var delivery = Assert.Single(after.InsuranceDeliveries);
            Assert.Equal((profile.ActiveRun.RunId, 1), (delivery.DeliveryId, delivery.RemainingOperations)); // its own death does not count
            var item = Assert.Single(delivery.Items);
            Assert.NotEqual(gun.InstanceId, item.InstanceId);
            var expected = gun.Clone();
            expected.InstanceId = item.InstanceId;
            expected.Ammo = 0;
            expected.Origin = ItemOrigin.Standard;
            expected.ShouldBeActive = false;
            Assert.Equal(JsonConvert.SerializeObject(expected), JsonConvert.SerializeObject(item));
            Assert.Equal(2, report.LostItems.Count); // still lost for now
        }

        [Fact]
        public void SettlingTheSameLedgerAgainGivesTheSameDelivery()
        {
            var profile = Insured(RunOutcomeKind.KilledInAction, 100, Gear(9));
            var first = Settle(profile, out _);
            var second = Settle(profile, out _);
            Assert.Equal(JsonConvert.SerializeObject(first.InsuranceDeliveries), JsonConvert.SerializeObject(second.InsuranceDeliveries));
            var again = RaidSettlementCalculator.Settle(first, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal(JsonConvert.SerializeObject(first), JsonConvert.SerializeObject(again));
            Assert.Equal(first.InsuranceDeliveries[0].Items.Count, report.InsuranceRecoveredCount);
        }

        [Fact]
        public void TheShareIsExactUpToOneRolledItem()
        {
            var single = 0;
            var picked = new int[4];
            for (var run = 0; run < 2000; run++)
            {
                single += Recovered("run-" + run, 1).Count;
                var ten = Recovered("run-" + run, 10);
                Assert.InRange(ten.Count, 6, 7);
                Assert.Equal(ten.Count, ten.Distinct().Count());
                Assert.Equal(13, Recovered("run-" + run, 20).Count);
                foreach (var id in Recovered("run-" + run, 4, 25))
                    picked[int.Parse(id)]++;
            }
            Assert.InRange(single, 1200, 1400); // 65%
            Assert.Equal(2000, picked.Sum());
            Assert.All(picked, n => Assert.InRange(n, 400, 600)); // no slot is favoured
            Assert.Empty(Recovered("run", 5, 0));
            Assert.Equal(5, Recovered("run", 5, 100).Count);

            // The original index is kept as an upgrade id, because the instance id changes.
            List<string> Recovered(string runId, int count, int percent = 65)
            {
                var gear = Gear(count);
                for (var i = 0; i < count; i++)
                {
                    gear[i].InstanceId = "item-" + i;
                    gear[i].UpgradeIds.Add(i.ToString());
                }
                var profile = Insured(RunOutcomeKind.KilledInAction, 0, gear);
                profile.ActiveRun.RunId = runId;
                profile.ActiveRun.Insurance.RecoveryPercent = percent;
                return InventoryOperations.EnumerateReserved(Settle(profile, out _)).Select(i => i.UpgradeIds[0]).ToList();
            }
        }

        [Fact]
        public void FillerNeitherCostsNorCrowdsOutTheGear()
        {
            var axe = Make.Item("axe");
            var filler = Enumerable.Range(0, 8).Select(_ => Make.Item("brokenGlass")).ToArray();
            Assert.Equal(84, RaidInsurancePolicy.Quote(Home(filler.Concat(new[] { axe }).ToArray()), _catalog).Fee);
            for (var run = 0; run < 100; run++)
            {
                var alone = Insured(RunOutcomeKind.KilledInAction, 0, axe);
                var padded = Insured(RunOutcomeKind.KilledInAction, 0, filler.Concat(new[] { axe }).ToArray());
                alone.ActiveRun.RunId = padded.ActiveRun.RunId = "run-" + run;
                Assert.Equal(JsonConvert.SerializeObject(Settle(alone, out _).InsuranceDeliveries), JsonConvert.SerializeObject(Settle(padded, out _).InsuranceDeliveries));
            }
        }

        [Fact]
        public void WhatCameBackInThePouchIsNotReturnedTwice()
        {
            _catalog.Balance.Insurance.RecoveryPercent = 100;
            var lamp = Make.Item("flashlight");
            var profile = Insured(RunOutcomeKind.KilledInAction, 0, lamp, Make.Item("axe"));
            profile.ActiveRun.CapturedSecurePouch = Make.Pouch(lamp.Clone()); // put there during the raid
            var after = Settle(profile, out var report);
            Assert.Equal((1, 2), (report.InsuranceRecoveredCount, report.InsuranceEligibleCount));
            Assert.Equal("axe", Assert.Single(after.InsuranceDeliveries.Single().Items).TypeId);

            // Gear deployed in the pouch and taken out was never insured.
            profile = Insured(RunOutcomeKind.KilledInAction, 0, Make.Item("axe"));
            profile.ActiveRun.DeployedSecurePouch = Make.Pouch(lamp.Clone());
            after = Settle(profile, out _);
            Assert.Equal("axe", Assert.Single(after.InsuranceDeliveries.Single().Items).TypeId);
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted, 1)]
        [InlineData(RunOutcomeKind.KilledInAction, 1)]
        [InlineData(RunOutcomeKind.Abandoned, 2)]
        [InlineData(RunOutcomeKind.Refunded, 2)]
        public void OnlyFinishedRaidsBringDeliveriesCloser(RunOutcomeKind outcome, int remaining)
        {
            var profile = Insured(outcome, 0, Make.Item("rag"));
            profile.InsuranceDeliveries.Add(Delivery(2, Make.Item("axe")));
            profile.InsuranceDeliveries.Add(Delivery(0, Make.Item("axe")));
            Assert.Equal(new[] { remaining, 0 }, Settle(profile, out _).InsuranceDeliveries.Select(d => d.RemainingOperations));
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory, 0)]
        [InlineData(SiegeOutcomeKind.Defeat, 0)]
        [InlineData(SiegeOutcomeKind.Refunded, 1)]
        public void SiegesCountAsOperationsToo(SiegeOutcomeKind outcome, int remaining)
        {
            var profile = Make.NewCampaign(0);
            profile.InsuranceDeliveries.Add(Delivery(1, Make.Item("axe")));
            var after = SiegeSettlementCalculator.Settle(Sieges.Active(profile, outcome), "siege", _catalog, out _);
            Assert.Equal(remaining, after.InsuranceDeliveries.Single().RemainingOperations);
        }

        // ---- claiming ----

        [Fact]
        public void OnlyArrivedGearIsHandedOutAndOnlyOnce()
        {
            var profile = Make.NewCampaign(0);
            Assert.False(RaidInsurancePolicy.HasMaturedDeliveries(profile));
            profile.InsuranceDeliveries.Add(Delivery(0, Make.Item("axe"), Make.Item("knife")));
            profile.InsuranceDeliveries.Add(Delivery(1, Make.Item("shovel")));
            Assert.Equal((true, 2), (RaidInsurancePolicy.HasMaturedDeliveries(profile), RaidInsurancePolicy.CountMaturedItems(profile)));
            var store = new MemoryStore(profile);
            var service = new RaidInsuranceService(store, _catalog);
            var live = profile.HomeInventory.Clone();
            InventoryOperations.SetSlot(live.Stash, 0, Make.Item("rag"));
            var result = service.ClaimMatured(live);
            Assert.Equal((true, 2, 0), (result.Success, result.PlacedInStash, result.SentToOverflow));
            Assert.Equal(new[] { "rag", "axe", "knife" }, InventoryOperations.EnumerateItems(store.Current.HomeInventory.Stash).Select(i => i.TypeId));
            Assert.Equal("shovel", Assert.Single(InventoryOperations.EnumerateReserved(store.Current)).TypeId);

            result = service.ClaimMatured(store.Current.HomeInventory);
            Assert.False(result.Success);
            Assert.Equal(2, store.Current.CampaignRevision);
        }

        [Fact]
        public void AFullStashSendsTheRestToTheOverflow()
        {
            var profile = Make.NewCampaign(0);
            Milestone11QuestTests.FillStash(profile);
            profile.HomeInventory.Stash.Slots.RemoveAt(5);
            profile.InsuranceDeliveries.Add(Delivery(0, Make.Item("axe"), Make.Item("knife")));
            var store = new MemoryStore(profile);
            var result = new RaidInsuranceService(store, _catalog).ClaimMatured(null);
            Assert.Equal((1, 1), (result.PlacedInStash, result.SentToOverflow));
            Assert.Equal("knife", Assert.Single(store.Current.OverflowItems).TypeId);
            Assert.Equal(24, store.Current.HomeInventory.Stash.Capacity);
        }

        [Fact]
        public void CollidingIdsAreReplacedOnTheArrivingItem()
        {
            var profile = Make.NewCampaign(0);
            var items = Enumerable.Range(0, 4).Select(_ => Make.Item("axe")).ToArray();
            foreach (var item in items)
                item.InstanceId = "same";
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, items[0]);
            profile.InsuranceDeliveries.Add(Delivery(0, items[1], items[2]));
            profile.InsuranceDeliveries.Add(Delivery(1, items[3]));
            var store = new MemoryStore(profile);
            Assert.True(new RaidInsuranceService(store, _catalog).ClaimMatured(null).Success);
            var ids = InventoryOperations.EnumerateItems(store.Current.HomeInventory.Stash).Select(i => i.InstanceId).ToList();
            Assert.Equal((3, 3, "same"), (ids.Count, ids.Distinct().Count(), ids[0]));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void NothingIsHandedOutDuringARaidOrSiege(bool raid)
        {
            var profile = Make.NewCampaign(0);
            profile.InsuranceDeliveries.Add(Delivery(0, Make.Item("axe")));
            if (raid)
                profile.ActiveRun = new ActiveRunLedger();
            else
                profile.ActiveSiege = new ActiveSiegeLedger();
            var store = new MemoryStore(profile);
            Assert.False(new RaidInsuranceService(store, _catalog).ClaimMatured(profile.HomeInventory).Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Fact]
        public void ArrivedGearCountsAgainstARecoveryKit()
        {
            var profile = Make.NewCampaign(0);
            profile.InsuranceDeliveries.Add(Delivery(1, Make.Item("axe")));
            Assert.True(RecoveryKitPolicy.Evaluate(profile, _catalog).Eligible);
            profile.InsuranceDeliveries[0].RemainingOperations = 0;
            var result = RecoveryKitPolicy.Evaluate(profile, _catalog);
            Assert.Equal((false, 280), (result.Eligible, result.LiquidatableValue));
        }

        // ---- helpers ----

        private static HomeInventorySnapshot Home(params SerializedItem[] carried)
        {
            var home = Make.NewCampaign(0).HomeInventory;
            for (var i = 0; i < carried.Length; i++)
                InventoryOperations.SetSlot(home.PlayerInventory, i, carried[i]);
            return home;
        }

        private static SerializedItem[] Gear(int count) => Enumerable.Range(0, count).Select(_ => Make.Item("axe")).ToArray();

        private static InsuranceDelivery Delivery(int remaining, params SerializedItem[] items)
            => new InsuranceDelivery { DeliveryId = Guid.NewGuid().ToString("N"), RemainingOperations = remaining, Items = items.ToList() };

        private static MemoryStore Insurable(int credits)
        {
            var axe = Make.Item("axe");
            axe.InstanceId = "axe-1";
            var profile = Make.NewCampaign(credits);
            profile.HomeInventory = Home(axe, Make.Item("rag", 3));
            return new MemoryStore(profile);
        }

        private static void Deploy(MemoryStore store, DeploymentOptions options)
            => store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1, options, 1);

        private static MemoryStore Deployed(int credits, DeploymentOptions options)
        {
            var store = Insurable(credits);
            Deploy(store, options);
            return store;
        }

        /// <summary>A finished raid that was insured for 84 credits, already paid.</summary>
        private CampaignProfile Insured(RunOutcomeKind outcome, int credits, params SerializedItem[] carried)
        {
            var profile = Make.NewCampaign(credits);
            profile.HomeInventory = Home(carried);
            var quote = RaidInsurancePolicy.Quote(profile.HomeInventory, _catalog);
            profile = Make.WithRun(profile, outcome, outcome == RunOutcomeKind.Extracted ? profile.HomeInventory.ToLoadout() : null);
            profile.ActiveRun.Insurance = new RaidInsuranceLedger
            {
                FeePaid = 84, InsuredInstanceIds = quote.EligibleInstanceIds.ToList(), RecoveryPercent = quote.RecoveryPercent, MaturesAfterOperations = 1
            };
            return profile;
        }

        private CampaignProfile Settle(CampaignProfile profile, out RaidSummaryReport report)
            => RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out report);

        private static (int, int, int, string) Terms(RaidSummaryReport r)
            => (r.InsuranceFeePaid, r.InsuranceRecoveredCount, r.InsuranceEligibleCount, r.InsuranceStatus);
    }
}
