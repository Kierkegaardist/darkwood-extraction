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
    public class Milestone15FactionsTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(-10, FactionStance.Hostile)]
        [InlineData(-2, FactionStance.Hostile)]
        [InlineData(-1, FactionStance.Hostile)]
        [InlineData(0, FactionStance.Neutral)]
        [InlineData(2, FactionStance.Neutral)]
        [InlineData(3, FactionStance.Friendly)]
        [InlineData(100, FactionStance.Friendly)]
        public void StanceTiersMatchConfirmedThresholds(int standing, FactionStance expected)
        {
            Assert.Equal(expected, FactionStandingPolicy.GetStance(standing));
        }

        [Fact]
        public void AdjustClampsToMinAndMaxStanding()
        {
            var profile = Make.NewCampaign(500);
            Assert.Equal(-10, FactionStandingPolicy.Adjust(profile, "trader", -99));
            Assert.Equal(FactionStandingPolicy.MinStanding, FactionStandingPolicy.GetStanding(profile, "trader"));
            Assert.Equal(20, FactionStandingPolicy.Adjust(profile, "trader", 500));
            Assert.Equal(FactionStandingPolicy.MaxStanding, FactionStandingPolicy.GetStanding(profile, "trader"));
            Assert.Equal(0, FactionStandingPolicy.Adjust(profile, "unknown", 5));
        }

        [Fact]
        public void RaidsContentAssignsEachFactionToItsHomeMapWithValidRivals()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog, assumeFriendlyDiscount: true));
            Assert.Equal("trader", _catalog.FindRaid("dry_meadow").HomeFactionId);
            Assert.Equal("piotrek", _catalog.FindRaid("silent_forest").HomeFactionId);
            Assert.Equal("wolfman", _catalog.FindRaid("old_woods").HomeFactionId);
            Assert.Equal("the_three", _catalog.FindRaid("swamp").HomeFactionId);

            foreach (var raid in _catalog.Raids.Raids)
            {
                Assert.True(FactionStandingPolicy.IsKnownFaction(raid.HomeFactionId));
                Assert.NotEmpty(raid.RivalFactionIds);
                Assert.DoesNotContain(raid.HomeFactionId, raid.RivalFactionIds, StringComparer.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void FriendlyDiscountArbitrageCheckCatchesDiscountOnlyExploit()
        {
            var catalog = Content.Load();
            catalog.FindMerchant("the_three").Offers.Single(o => o.TypeId == "knife").BuyPriceOverride = 95;
            Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(catalog, false), i => i.Rule == "DirectResale");
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(catalog, true), i => i.Rule == "DirectResale" && i.Detail.Contains("knife"));
        }

        [Fact]
        public void InvalidFactionReferencesInRaidsAreReportedByValidator()
        {
            var catalog = Content.Load();
            catalog.FindRaid("dry_meadow").HomeFactionId = "nobody";
            catalog.FindRaid("silent_forest").RivalFactionIds.Add("piotrek");
            catalog.FindRaid("old_woods").RivalFactionIds.Add("ghost");

            var issues = EconomyCalculator.ValidateNoArbitrage(catalog);
            Assert.Contains(issues, i => i.Rule == "FactionId" && i.Detail.Contains("nobody"));
            Assert.Contains(issues, i => i.Rule == "FactionId" && i.Detail.Contains("silent_forest"));
            Assert.Contains(issues, i => i.Rule == "FactionId" && i.Detail.Contains("ghost"));
        }

        [Fact]
        public void ShopUnlocksAndTrustedDiscountArePerMerchantAndNegativeRepDoesNotSoftlockBasics()
        {
            var profile = Make.NewCampaign(2000);
            profile.MerchantState.ActiveMerchantId = "wolfman";
            profile.FactionStanding["wolfman"] = -3;
            profile.MerchantTrust["trader"] = 4;
            var store = new MemoryStore(profile);
            var trade = new TradeServiceCore(store, _catalog);

            var wolfOffers = trade.GetVisibleOffers();
            Assert.Contains(wolfOffers, o => o.TypeId == "knife" && o.MinStanding == 0);
            Assert.DoesNotContain(wolfOffers, o => o.TypeId == "shovel");
            var knife = wolfOffers.Single(o => o.TypeId == "knife");
            Assert.InRange(trade.GetBuyPrice(knife), 170, 191);

            // Switch to Trader (trust 4): gets 10% buy discount.
            store.ApplyProfileMutation(p => { p.MerchantState.ActiveMerchantId = "trader"; return p; }, store.Current.CampaignRevision);
            var traderOffers = trade.GetVisibleOffers();
            var bandage = traderOffers.Single(o => o.TypeId == "bandages");
            Assert.InRange(trade.GetBuyPrice(bandage), 43, 48); // floor(48 * 0.90) = 43, up to 12% more
            var price = trade.GetBuyPrice(bandage);
            var beforeCredits = store.Current.Credits;
            var buy = trade.BuyOffer("bandages", 2);
            Assert.True(buy.Success, buy.Message);
            Assert.Equal(beforeCredits - 2 * price, store.Current.Credits);
            // Wolfman stays hostile and unaffected.
            Assert.Equal(-3, FactionStandingPolicy.GetStanding(store.Current, "wolfman"));
        }

        [Fact]
        public void ContractsAndQuestlinesRaiseOnlyTheirIssuingMerchantTrust()
        {
            var profile = Make.NewCampaign(500);
            FactionStandingPolicy.EnsureInitialized(profile, 0);
            var contract = _catalog.FindContract("kill_scavs_2"); // issuer: wolfman, +1 standing
            var entry = new ContractProgressEntry
            {
                ContractId = contract.ContractId,
                InstanceId = "c-wolf",
                Progress = contract.TargetCount,
                Target = contract.TargetCount,
                Completed = true
            };
            profile.Contracts.ActiveContracts.Add(entry);
            var store = new MemoryStore(profile);
            var contracts = new ContractService(store, _catalog);
            Assert.True(contracts.TurnInContract("c-wolf").Success);
            Assert.Equal(1, MerchantTrustPolicy.GetTrust(store.Current, "wolfman"));
            Assert.Equal(0, MerchantTrustPolicy.GetTrust(store.Current, "trader"));
            Assert.Equal(0, MerchantTrustPolicy.GetTrust(store.Current, "piotrek"));
            Assert.Equal(0, MerchantTrustPolicy.GetTrust(store.Current, "the_three"));

            // Questline step for trader (+1 standing).
            var quest = new QuestlineService(store, _catalog);
            store.ApplyProfileMutation(p =>
            {
                p.Questlines.Add(new MerchantQuestProgress { MerchantId = "trader", ActiveStepId = "quest_trader_1", Progress = 2 });
                return p;
            }, store.Current.CampaignRevision);
            Assert.True(quest.ClaimStep("trader", "quest_trader_1", null).Success);
            Assert.Equal(1, MerchantTrustPolicy.GetTrust(store.Current, "trader"));
            Assert.Equal(1, MerchantTrustPolicy.GetTrust(store.Current, "wolfman"));
            Assert.Equal(0, MerchantTrustPolicy.GetTrust(store.Current, "piotrek"));
            Assert.All(FactionStandingPolicy.All, f => Assert.Equal(0, FactionStandingPolicy.GetStanding(store.Current, f.FactionId)));
        }

        [Fact]
        public void ExtractionAloneNeverRaisesTheHomeFactionAndKillsAlwaysPenalize()
        {
            // Clean Silent Forest extraction -> nobody's stance moves.
            var clean = Make.WithRun(Make.NewCampaign(400), RunOutcomeKind.Extracted, new LoadoutSnapshot());
            clean.ActiveRun.SectorId = "silent_forest";
            clean.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "silent_forest" };
            var afterClean = RaidSettlementCalculator.Settle(clean, clean.ActiveRun.RunId, _catalog, out var cleanReport);
            Assert.Equal(0, FactionStandingPolicy.GetStanding(afterClean, "piotrek"));
            Assert.Equal(0, FactionStandingPolicy.GetStanding(afterClean, "trader"));
            Assert.Empty(cleanReport.FactionStandingDeltas);

            // Killing 1 Piotrek member and 2 Wolfman members penalizes both and pleases the rival of each.
            var betrayed = Make.WithRun(Make.NewCampaign(400), RunOutcomeKind.Extracted, new LoadoutSnapshot());
            betrayed.ActiveRun.SectorId = "silent_forest";
            betrayed.ActiveRun.CapturedFacts = new CapturedRaidFacts
            {
                SectorId = "silent_forest",
                FactionKills = new Dictionary<string, int> { ["piotrek"] = 1, ["wolfman"] = 2 }
            };
            var afterBetrayed = RaidSettlementCalculator.Settle(betrayed, betrayed.ActiveRun.RunId, _catalog, out var betrayedReport);
            Assert.Equal(-1, FactionStandingPolicy.GetStanding(afterBetrayed, "piotrek"));
            Assert.Equal(-3, FactionStandingPolicy.GetStanding(afterBetrayed, "wolfman")); // started at -1
            Assert.Equal(2, FactionStandingPolicy.GetStanding(afterBetrayed, "trader"));
            Assert.Equal(0, FactionStandingPolicy.GetStanding(afterBetrayed, "the_three")); // started at -1
            Assert.Equal(-1, betrayedReport.FactionStandingDeltas["piotrek"]);
            Assert.Equal(-2, betrayedReport.FactionStandingDeltas["wolfman"]);

            // KIA still applies faction kill penalties.
            var kia = Make.WithRun(Make.NewCampaign(400), RunOutcomeKind.KilledInAction);
            kia.ActiveRun.SectorId = "dry_meadow";
            kia.ActiveRun.CapturedFacts = new CapturedRaidFacts
            {
                SectorId = "dry_meadow",
                FactionKills = new Dictionary<string, int> { ["trader"] = 2 }
            };
            var afterKia = RaidSettlementCalculator.Settle(kia, kia.ActiveRun.RunId, _catalog, out var kiaReport);
            Assert.Equal(-2, FactionStandingPolicy.GetStanding(afterKia, "trader"));
            Assert.Equal(-2, kiaReport.FactionStandingDeltas["trader"]);
        }

        [Fact]
        public void HighHostilityForcesScavengerSiegeAndSiegeVictoryRaisesOnlyTrust()
        {
            // Heat hits 100 with wolfman at -2, and the last attack was by mutants -> MUST be ScavengerRaid led by wolfman.
            var profile = Make.WithRun(Make.NewCampaign(400), RunOutcomeKind.Extracted, new LoadoutSnapshot());
            profile.Hideout.Heat = 90;
            profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "swarm", Kind = SiegeKind.NightfallSwarm });
            profile.FactionStanding["wolfman"] = -2;
            profile.FactionStanding["trader"] = -1;
            profile.ActiveRun.SectorId = "dry_meadow";
            profile.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "dry_meadow" };
            var pendingAfter = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var raidReport);
            Assert.True(raidReport.SiegeTriggered);
            Assert.Equal(SiegeKind.ScavengerRaid, pendingAfter.Hideout.PendingSiege.Kind);
            Assert.Equal("wolfman", pendingAfter.Hideout.PendingSiege.AttackerFactionId);

            // Victory while active merchant IS the attacker -> its faction stays hostile, but the merchant is grateful.
            pendingAfter.MerchantState.ActiveMerchantId = "wolfman";
            pendingAfter.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "s-1",
                Kind = SiegeKind.ScavengerRaid,
                AttackerFactionId = "wolfman",
                ThreatTier = 1,
                Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = SiegeOutcomeKind.Victory,
                CapturedSurvivors = new LoadoutSnapshot(),
                DeployedLoadout = new LoadoutSnapshot()
            };
            var afterAttackerWin = SiegeSettlementCalculator.Settle(pendingAfter, "s-1", _catalog, out var siegeReport);
            Assert.Equal("wolfman", siegeReport.AttackerFactionId);
            Assert.Equal(-2, FactionStandingPolicy.GetStanding(afterAttackerWin, "wolfman"));
            Assert.Equal(1, MerchantTrustPolicy.GetTrust(afterAttackerWin, "wolfman"));

            // Victory while active merchant is someone else (piotrek) -> piotrek trusts the player more.
            var otherMerchant = pendingAfter.Clone();
            otherMerchant.MerchantState.ActiveMerchantId = "piotrek";
            var afterOtherWin = SiegeSettlementCalculator.Settle(otherMerchant, "s-1", _catalog, out _);
            Assert.Equal(1, MerchantTrustPolicy.GetTrust(afterOtherWin, "piotrek"));
            Assert.Equal(0, FactionStandingPolicy.GetStanding(afterOtherWin, "piotrek"));
            Assert.Equal(-2, FactionStandingPolicy.GetStanding(afterOtherWin, "wolfman"));
        }

        [Fact]
        public void NegativeOneHostilityTagsScavengerSiegesWithoutForcingThem()
        {
            var sawScav = false;
            var sawSwarm = false;
            for (var i = 0; i < 40 && (!sawScav || !sawSwarm); i++)
            {
                var profile = Make.NewCampaign(400);
                profile.Hideout.Heat = 90;
                profile.FactionStanding["the_three"] = -1;
                profile.FactionStanding["wolfman"] = 0; // starts out hostile too
                profile.ActiveRun = new ActiveRunLedger
                {
                    RunId = "run-hostile-" + i,
                    SectorId = "dry_meadow",
                    Status = RunLedgerStatus.OutcomeCaptured,
                    CapturedOutcome = RunOutcomeKind.Extracted,
                    DeployedLoadout = new LoadoutSnapshot(),
                    CapturedInventory = new LoadoutSnapshot(),
                    CapturedFacts = new CapturedRaidFacts { SectorId = "dry_meadow" }
                };
                var settled = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out _);
                var pending = settled.Hideout.PendingSiege;
                Assert.NotNull(pending);
                if (pending.Kind == SiegeKind.ScavengerRaid)
                {
                    sawScav = true;
                    Assert.Equal("the_three", pending.AttackerFactionId);
                }
                else
                {
                    sawSwarm = true;
                    Assert.Equal(string.Empty, pending.AttackerFactionId);
                }
            }
            Assert.True(sawScav && sawSwarm);
        }
    }
}
