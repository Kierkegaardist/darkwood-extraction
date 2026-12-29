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
    public class Milestone16TrustAndRivalryTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        // ---- definitions ----

        [Theory]
        [InlineData("trader", "wolfman", 0)]
        [InlineData("piotrek", "the_three", 0)]
        [InlineData("wolfman", "trader", -1)]
        [InlineData("the_three", "piotrek", -1)]
        public void RivalPairsAreMutualAndStartAsymmetrically(string factionId, string rivalId, int start)
        {
            Assert.Equal(rivalId, FactionStandingPolicy.RivalOf(factionId.ToUpperInvariant()));
            Assert.Equal(factionId, FactionStandingPolicy.RivalOf(rivalId));
            Assert.Equal(start, FactionStandingPolicy.DefaultStandingFor(factionId));
            Assert.Equal(-1, start + FactionStandingPolicy.DefaultStandingFor(rivalId));
            var profile = new CampaignProfile();
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            Assert.Equal(start, profile.FactionStanding[factionId]);
            // Every map's first rival is the sworn rival of its home faction.
            Assert.Equal(rivalId, _catalog.Raids.Raids.Single(r => r.HomeFactionId == factionId).RivalFactionIds[0]);
        }

        [Fact]
        public void UnknownFactionsHaveNoRivalAndDefaultsKeepExistingValues()
        {
            Assert.Equal(string.Empty, FactionStandingPolicy.RivalOf("bandits"));
            Assert.Equal(string.Empty, FactionStandingPolicy.RivalOf(null));
            Assert.Equal(0, FactionStandingPolicy.DefaultStandingFor("bandits"));

            var profile = new CampaignProfile { FactionStanding = new Dictionary<string, int> { ["WOLFMAN"] = 50, ["trader"] = -50, ["bandits"] = 1 } };
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            Assert.Equal(new[] { ("piotrek", 0), ("the_three", -1), ("trader", -10), ("wolfman", 10) },
                profile.FactionStanding.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)));
        }

        [Theory]
        [InlineData(-3, 35)]
        [InlineData(1, 35)]
        [InlineData(2, 50)]
        [InlineData(3, 65)]
        [InlineData(4, 65)]
        public void BaseBountyFollowsTheThreatTier(int tier, int expected)
        {
            Assert.Equal(expected, FactionStandingPolicy.BaseBountyForTier(tier));
        }

        [Fact]
        public void TrustIsCaseInsensitiveClampedAndIgnoresStrangers()
        {
            var profile = new CampaignProfile { MerchantTrust = new Dictionary<string, int> { ["TRADER"] = 500, ["piotrek"] = -5, ["bandits"] = 9 } };
            Assert.Equal((100, 0, 0), (MerchantTrustPolicy.GetTrust(profile, "trader"), MerchantTrustPolicy.GetTrust(profile, "piotrek"), MerchantTrustPolicy.GetTrust(profile, "bandits")));
            Assert.Equal(("wolfman", string.Empty, string.Empty),
                (MerchantTrustPolicy.CanonicalId("WolfMan"), MerchantTrustPolicy.CanonicalId("bandits"), MerchantTrustPolicy.CanonicalId(null)));

            MerchantTrustPolicy.EnsureInitialized(profile, 7);
            Assert.Equal(new[] { ("piotrek", 0), ("the_three", 7), ("trader", 100), ("wolfman", 7) },
                profile.MerchantTrust.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)));

            Assert.Equal(-7, MerchantTrustPolicy.Adjust(profile, "Wolfman", -99));
            Assert.Equal(0, MerchantTrustPolicy.Adjust(profile, "trader", int.MaxValue));
            Assert.Equal(0, MerchantTrustPolicy.Adjust(profile, "bandits", 3));
            Assert.False(MerchantTrustPolicy.IsTrusted(new CampaignProfile { MerchantTrust = null }, "trader"));

            Assert.Equal(3, MerchantTrustPolicy.Adjust(profile, "wolfman", 3));
            Assert.False(MerchantTrustPolicy.IsTrusted(profile, "wolfman"));
            Assert.Equal(1, MerchantTrustPolicy.Adjust(profile, "wolfman", 1));
            Assert.True(MerchantTrustPolicy.IsTrusted(profile, "wolfman"));
        }

        [Fact]
        public void CloningCopiesTrustAndTheBounty()
        {
            var profile = Make.NewCampaign(0);
            profile.MerchantTrust["trader"] = 5;
            profile.CompletedRuns.Add(new CompletedRunRecord { RunId = "r", FactionBountyCredits = 70 });
            var copy = profile.Clone();
            copy.MerchantTrust["trader"] = 6;
            Assert.Equal(5, profile.MerchantTrust["trader"]);
            Assert.Equal(6, copy.MerchantTrust["TRADER"]);
            Assert.Equal(70, copy.CompletedRuns[0].FactionBountyCredits);
        }

        // ---- settlement ----

        [Fact]
        public void PassiveExtractionRaisesOnlyTheGlobalStanding()
        {
            foreach (var raid in _catalog.Raids.Raids)
            {
                var after = Settle(Make.NewCampaign(400), raid.SectorId, RunOutcomeKind.Extracted, out var report);
                Assert.True(report.StandingDelta > 0);
                Assert.Equal(report.StandingDelta, after.Standing);
                Assert.Empty(report.FactionStandingDeltas);
                Assert.Equal((0, 0, 400), (report.FactionBountyCredits, report.CreditsDelta, after.Credits));
                Assert.All(FactionStandingPolicy.All, f => Assert.Equal(f.DefaultStanding, after.FactionStanding[f.FactionId]));
                Assert.All(FactionStandingPolicy.All, f => Assert.Equal(0, after.MerchantTrust[f.FactionId]));
            }
        }

        [Theory]
        [InlineData("dry_meadow", 2, 2, 70)]
        [InlineData("silent_forest", 3, 3, 150)]
        [InlineData("old_woods", 5, 3, 325)] // standing is capped per raid, the bounty is not
        [InlineData("swamp", 1, 1, 65)]
        public void KillingAFactionPleasesItsRivalAndPaysABounty(string sector, int kills, int gain, int bounty)
        {
            var after = Settle(Make.NewCampaign(400), sector, RunOutcomeKind.Extracted, out var report, ("wolfman", kills));
            Assert.Equal((-1 - kills, gain), (after.FactionStanding["wolfman"], after.FactionStanding["trader"]));
            Assert.Equal((0, -1), (after.FactionStanding["piotrek"], after.FactionStanding["the_three"]));
            Assert.Equal((-kills, gain, 2), (report.FactionStandingDeltas["wolfman"], report.FactionStandingDeltas["trader"], report.FactionStandingDeltas.Count));
            Assert.Equal((bounty, bounty, 400 + bounty), (report.FactionBountyCredits, report.CreditsDelta, after.Credits));

            // Settling again only repeats the report.
            var again = RaidSettlementCalculator.Settle(after, report.RunId, _catalog, out var repeated);
            Assert.Equal((bounty, bounty, 400 + bounty), (repeated.FactionBountyCredits, repeated.CreditsDelta, again.Credits));
        }

        [Theory]
        [InlineData(2, 70)]  // becomes Friendly through this very raid: no bonus yet
        [InlineData(3, 120)] // (35 + 25) * 2
        public void TheFriendlyBonusDependsOnTheStanceBeforeTheRaid(int standing, int bounty)
        {
            var profile = Make.NewCampaign(0);
            profile.FactionStanding["trader"] = standing;
            var after = Settle(profile, "dry_meadow", RunOutcomeKind.Extracted, out var report, ("wolfman", 2));
            Assert.Equal((bounty, standing + 2), (report.FactionBountyCredits, after.FactionStanding["trader"]));
        }

        [Fact]
        public void TheBountyAddsToTheConditionBonusAndNeverOverflows()
        {
            var profile = Run(Make.NewCampaign(100), "dry_meadow", RunOutcomeKind.Extracted, ("WOLFMAN", 1), ("bandits", 9), ("piotrek", -4));
            profile.ActiveRun.ConditionCreditBonus = 40;
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((35, 75, 175), (report.FactionBountyCredits, report.CreditsDelta, after.Credits));

            after = Settle(Make.NewCampaign(100), "dry_meadow", RunOutcomeKind.Extracted, out report, ("wolfman", int.MaxValue));
            Assert.Equal((int.MaxValue, int.MaxValue, int.MaxValue), (report.FactionBountyCredits, report.CreditsDelta, after.Credits));
            Assert.Equal((-10, 3), (after.FactionStanding["wolfman"], after.FactionStanding["trader"]));
        }

        [Fact]
        public void KillingBothSidesOfAPairEarnsNothingFromEither()
        {
            var after = Settle(Make.NewCampaign(400), "old_woods", RunOutcomeKind.Extracted, out var report, ("trader", 1), ("wolfman", 4));
            Assert.Equal((-1, -5), (after.FactionStanding["trader"], after.FactionStanding["wolfman"]));
            Assert.Equal((0, 400), (report.FactionBountyCredits, after.Credits));

            // The other pair is judged on its own.
            after = Settle(Make.NewCampaign(400), "old_woods", RunOutcomeKind.Extracted, out report, ("trader", 1), ("wolfman", 1), ("piotrek", 2));
            Assert.Equal((-1, -2, -2, 1), (after.FactionStanding["trader"], after.FactionStanding["wolfman"], after.FactionStanding["piotrek"], after.FactionStanding["the_three"]));
            Assert.Equal(130, report.FactionBountyCredits);
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction, -3)]
        [InlineData(RunOutcomeKind.Abandoned, -3)]
        [InlineData(RunOutcomeKind.Refunded, 0)]
        public void OnlyAnExtractionEarnsRivalRewards(RunOutcomeKind outcome, int delta)
        {
            var after = Settle(Make.NewCampaign(400), "dry_meadow", outcome, out var report, ("wolfman", 3));
            Assert.Equal((-1 + delta, 0), (after.FactionStanding["wolfman"], after.FactionStanding["trader"]));
            Assert.Equal((0, 0, 400), (report.FactionBountyCredits, report.CreditsDelta, after.Credits));
            Assert.Equal(delta == 0 ? 0 : 1, report.FactionStandingDeltas.Count);
        }

        [Fact]
        public void NoSequenceOfRaidsPutsBothSidesOfAPairOnGoodTerms()
        {
            var random = new Random(16);
            var ids = FactionStandingPolicy.All.Select(f => f.FactionId).ToArray();
            for (var campaign = 0; campaign < 8; campaign++)
            {
                var profile = Make.NewCampaign(0);
                for (var raid = 0; raid < 60; raid++)
                {
                    (string, int)[] kills;
                    if (campaign == 0) // one side to the top, then the other
                        kills = new[] { (raid < 30 ? "wolfman" : "trader", 3), (raid < 30 ? "piotrek" : "the_three", 3) };
                    else if (campaign == 1) // both sides in turn
                        kills = new[] { (raid % 2 == 0 ? "wolfman" : "trader", 1 + raid % 5) };
                    else
                        kills = ids.Where(_ => random.Next(3) == 0).Select(id => (id, random.Next(1, 7))).ToArray();
                    var outcome = campaign > 1 && random.Next(4) == 0 ? RunOutcomeKind.KilledInAction : RunOutcomeKind.Extracted;
                    profile = Settle(profile, "dry_meadow", outcome, out _, kills);

                    foreach (var faction in FactionStandingPolicy.All)
                        Assert.True(profile.FactionStanding[faction.FactionId] + profile.FactionStanding[faction.RivalFactionId] <= 0,
                            $"campaign {campaign}, raid {raid}: {faction.FactionId}");
                    if (campaign == 0 && raid == 29)
                        Assert.Equal((10, -10), (profile.FactionStanding["trader"], profile.FactionStanding["wolfman"]));
                }
                if (campaign == 0)
                    Assert.Equal((-10, 10), (profile.FactionStanding["trader"], profile.FactionStanding["wolfman"]));
            }
        }

        // ---- shops ----

        [Fact]
        public void OnlyTrustOpensShopTiersAndLowersPrices()
        {
            var profile = Make.NewCampaign(2000);
            var trade = new TradeServiceCore(new MemoryStore(profile), _catalog);
            var knife = trade.GetVisibleOffers().Single(o => o.TypeId == "knife");

            foreach (var standing in new[] { -10, 0, 10 })
            {
                profile.FactionStanding["wolfman"] = standing;
                profile.MerchantTrust["wolfman"] = 0;
                Assert.DoesNotContain(trade.GetVisibleOffers(), o => o.MinStanding > 0);
                var plain = trade.GetBuyPrice(knife);
                Assert.InRange(plain, 170, 191);

                profile.MerchantTrust["wolfman"] = 3;
                Assert.Contains(trade.GetVisibleOffers(), o => o.TypeId == "axe");
                Assert.Equal(plain, trade.GetBuyPrice(knife));

                profile.MerchantTrust["wolfman"] = 4;
                Assert.InRange(trade.GetBuyPrice(knife), (int)(plain * 0.89), (int)(plain * 0.91));
            }
            Assert.Equal((170, 153), (EconomyCalculator.GetBuyPriceForStanding(knife, 3, _catalog), EconomyCalculator.GetBuyPriceForStanding(knife, 4, _catalog)));

            // Trust in one merchant means nothing to the next.
            profile.MerchantState.ActiveMerchantId = "trader";
            Assert.DoesNotContain(trade.GetVisibleOffers(), o => o.MinStanding > 0);
        }

        [Fact]
        public void NoArbitrageWithOrWithoutTheDiscount()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog, assumeFriendlyDiscount: true));
        }

        [Fact]
        public void NativeRecipeCheckAppliesTrustedDiscount()
        {
            var catalog = Content.Load();
            catalog.Recipes.Recipes.Clear();
            foreach (var offer in catalog.Trader.Offers.Concat(catalog.Merchants.Merchants.SelectMany(m => m.Offers)).Where(o => o.TypeId == "rag"))
                offer.BuyPriceOverride = 100;
            var output = catalog.FindItem("tape");
            output.Category = "misc";
            output.BaseSellPrice = 95;
            output.IgnoreDurabilityInValue = true;
            var recipe = new RecipeWhitelistEntry
            {
                OutputTypeId = "tape",
                OutputAmount = 1,
                Ingredients = new List<RecipeIngredientSpec> { new RecipeIngredientSpec { TypeId = "rag", Amount = 1 } }
            };
            // Loses money at 1.0x buy price (95 - 100 = -5), but profits at 0.90x Trusted buy price (95 - 90 = +5).
            Assert.Equal(95, EconomyCalculator.GetBestSellPrice(Make.Item("tape"), catalog));
            Assert.True(EconomyCalculator.GetRecipeProfit(recipe, catalog) < 0);
            Assert.False(EconomyCalculator.ValidateNativeRecipeMarket("tape", 1, 0, recipe.Ingredients, null, catalog));
        }

        // ---- sources of trust ----

        [Fact]
        public void ContractsRaiseTrustAndNotFactionStanding()
        {
            var profile = Seeded();
            var definition = _catalog.FindContract("kill_scavs_2");
            profile.Contracts.ActiveContracts.Add(new ContractProgressEntry
            {
                ContractId = definition.ContractId, InstanceId = "c", Progress = definition.TargetCount, Target = definition.TargetCount, Completed = true
            });
            var store = new MemoryStore(profile);
            Assert.True(new ContractService(store, _catalog).TurnInContract("c").Success);
            AssertOnlyTrust(store.Current, "wolfman", definition.RewardStanding);
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(0, 0)] // a step without standing still earns one point of trust
        public void QuestsRaiseTrustAndNotFactionStanding(int reward, int standing)
        {
            var step = _catalog.Questlines.Questlines.Single(q => q.MerchantId == "trader").Steps[0].Contract;
            step.RewardStanding = reward;
            var profile = Seeded();
            profile.Questlines.Add(new MerchantQuestProgress { MerchantId = "trader", ActiveStepId = step.ContractId, Progress = step.TargetCount });
            var store = new MemoryStore(profile);
            var result = new QuestlineService(store, _catalog).ClaimStep("trader", step.ContractId, null);
            Assert.True(result.Success, result.Message);
            Assert.Equal((standing, 1), (result.StandingEarned, result.MerchantTrustEarned));
            AssertOnlyTrust(store.Current, "trader", 1, standing);
        }

        [Fact]
        public void SiegeVictoryRaisesTrustAndNotFactionStanding()
        {
            var profile = Seeded();
            profile.MerchantState.ActiveMerchantId = "piotrek";
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "s",
                Kind = SiegeKind.ScavengerRaid,
                AttackerFactionId = "wolfman",
                Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = SiegeOutcomeKind.Victory,
                CapturedSurvivors = new LoadoutSnapshot(),
                DeployedLoadout = new LoadoutSnapshot()
            };
            AssertOnlyTrust(SiegeSettlementCalculator.Settle(profile, "s", _catalog, out _), "piotrek", 1);

            profile.ActiveSiege.CapturedOutcome = SiegeOutcomeKind.Defeat;
            AssertOnlyTrust(SiegeSettlementCalculator.Settle(profile, "s", _catalog, out _), "piotrek", 0);
        }

        private static CampaignProfile Seeded()
        {
            var profile = Make.NewCampaign(500);
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
            MerchantTrustPolicy.EnsureInitialized(profile);
            return profile;
        }

        private static void AssertOnlyTrust(CampaignProfile profile, string merchantId, int trust, int? standing = null)
        {
            Assert.Equal(standing ?? trust, profile.Standing);
            foreach (var faction in FactionStandingPolicy.All)
            {
                Assert.Equal(faction.FactionId == merchantId ? trust : 0, MerchantTrustPolicy.GetTrust(profile, faction.FactionId));
                Assert.Equal(faction.DefaultStanding, profile.FactionStanding[faction.FactionId]);
            }
        }

        private static CampaignProfile Run(CampaignProfile profile, string sector, RunOutcomeKind outcome, params (string Faction, int Kills)[] kills)
        {
            var updated = Make.WithRun(profile, outcome, new LoadoutSnapshot());
            updated.ActiveRun.SectorId = sector;
            updated.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = sector, FactionKills = kills.ToDictionary(k => k.Faction, k => k.Kills) };
            return updated;
        }

        private CampaignProfile Settle(CampaignProfile profile, string sector, RunOutcomeKind outcome, out RaidSummaryReport report, params (string Faction, int Kills)[] kills)
        {
            var updated = Run(profile, sector, outcome, kills);
            return RaidSettlementCalculator.Settle(updated, updated.ActiveRun.RunId, _catalog, out report);
        }
    }
}
