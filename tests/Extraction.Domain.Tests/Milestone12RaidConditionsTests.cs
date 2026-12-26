using System;
using System.Collections.Generic;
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
    public class Milestone12RaidConditionsTests
    {
        private static readonly string[] Ids =
        {
            RaidConditionService.ClearId, RaidConditionService.DenseFogId, RaidConditionService.StormId,
            RaidConditionService.EarlyDuskId, RaidConditionService.ArmedConvoyId, RaidConditionService.DoubleTransmissionId
        };

        private static readonly DateTime Created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        private readonly ContentCatalog _catalog = Content.Load();

        public static IEnumerable<object[]> AllIds() => Ids.Select(id => new object[] { id });

        // ---- definitions ----

        [Fact]
        public void ThereAreSixConditionsWithShortTexts()
        {
            Assert.Equal(Ids, RaidConditionService.AllConditions.Select(c => c.ConditionId));
            Assert.Equal(new[] { "CLEAR SKIES", "DENSE FOG", "HEAVY STORM", "EARLY DUSK", "ARMED CONVOY", "SIGNAL SURGE" },
                RaidConditionService.AllConditions.Select(c => c.DisplayName));
            Assert.Equal(new[] { "CLEAR", "FOG", "STORM", "DUSK", "CONVOY", "2x RADIO" }, RaidConditionService.AllConditions.Select(c => c.ShortTag));
            Assert.All(RaidConditionService.AllConditions, c =>
            {
                Assert.InRange(c.Summary.Length, 1, 70);
                Assert.DoesNotContain("\n", c.Summary);
            });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("hail")]
        public void AnUnknownIdIsClear(string id) => Assert.Equal(RaidConditionService.ClearId, RaidConditionService.Find(id).ConditionId);

        [Theory]
        [MemberData(nameof(AllIds))]
        public void EveryIdIsFound(string id) => Assert.Equal(id, RaidConditionService.Find(id).ConditionId);

        // ---- the roll ----

        [Fact]
        public void TheRollFollowsFromCampaignEpochAndSectorAlone()
        {
            for (var epoch = 0; epoch < 50; epoch++)
            {
                var other = At(epoch);
                other.Credits = 12345;
                other.CampaignRevision = 99;
                Assert.Equal(Roll(At(epoch), "silent_forest"), Roll(other, "SILENT_FOREST"));
            }
            var epochs = Enumerable.Range(1, 40).ToList();
            var forest = epochs.Select(e => Roll(At(e), "silent_forest")).ToList();
            Assert.NotEqual(forest, epochs.Select(e => Roll(At(e), "old_woods")));
            Assert.NotEqual(forest, epochs.Select(e =>
            {
                var later = At(e);
                later.CreatedUtc = Created.AddTicks(1);
                return Roll(later, "silent_forest");
            }));
        }

        /// <summary>Pinned: another hash would change the conditions of campaigns that are already being played.</summary>
        [Fact]
        public void TheRollMatchesTheSpecifiedHash()
        {
            for (var epoch = 1; epoch < 200; epoch++)
            {
                uint hash;
                unchecked
                {
                    hash = 2166136261u;
                    foreach (var c in Created.Ticks + "|" + epoch + "|swamp")
                        hash = (hash ^ c) * 16777619u;
                    hash &= 0x7FFFFFFFu;
                    hash = (hash ^ (hash >> 16)) * 0x85ebca6bu;
                    hash = (hash ^ (hash >> 13)) * 0xc2b2ae35u;
                    hash ^= hash >> 16;
                }
                var roll = hash % 100;
                var expected = roll < 30 ? 0 : roll < 44 ? 1 : roll < 58 ? 2 : roll < 72 ? 3 : roll < 86 ? 4 : 5;
                Assert.Equal(Ids[expected], Roll(At(epoch), "swamp"));
            }
        }

        [Fact]
        public void EveryConditionAppearsAboutAsOftenAsIntended()
        {
            const int count = 5000;
            foreach (var sector in _catalog.Raids.Raids.Select(r => r.SectorId))
            {
                var rolls = Enumerable.Range(1, count).Select(e => Roll(At(e), sector)).ToList();
                foreach (var id in Ids)
                    Assert.InRange(rolls.Count(r => r == id) * 100.0 / count, id == RaidConditionService.ClearId ? 27 : 12, id == RaidConditionService.ClearId ? 33 : 16);
            }
        }

        [Fact]
        public void TheFirstRaidIsAlwaysClear()
        {
            Assert.Equal(RaidConditionService.ClearId, RaidConditionService.RollForSector(null, "swamp").ConditionId);
            var campaigns = Enumerable.Range(0, 100).Select(i => new CampaignProfile { CreatedUtc = Created.AddDays(i) }).ToList();
            Assert.All(campaigns, p => Assert.Equal(RaidConditionService.ClearId, Roll(p, "Dry_Meadow")));
            Assert.Contains(campaigns, p => Roll(p, "silent_forest") != RaidConditionService.ClearId);
            Assert.Contains(campaigns, p => Roll(p, null) != RaidConditionService.ClearId);
            campaigns.ForEach(p => p.ConditionEpoch = 1);
            Assert.Contains(campaigns, p => Roll(p, "dry_meadow") != RaidConditionService.ClearId);
        }

        [Fact]
        public void DeployingFreezesTheCondition()
        {
            foreach (var id in Ids)
            {
                var profile = Make.NewCampaign(100);
                profile.CreatedUtc = Created;
                while (Roll(profile, "silent_forest") != id)
                    profile.ConditionEpoch++;
                var epoch = profile.ConditionEpoch;
                var updated = new MemoryStore(profile).PrepareDeployment(profile.HomeInventory, "silent_forest", 1, 1);
                var condition = RaidConditionService.Find(id);
                Assert.Equal((id, condition.ExtractEssenceBonus, condition.HeatBonus, condition.ExtractCreditBonus),
                    (updated.ActiveRun.ConditionId, updated.ActiveRun.ConditionEssenceBonus, updated.ActiveRun.ConditionHeatBonus, updated.ActiveRun.ConditionCreditBonus));
                Assert.Equal(epoch, updated.ConditionEpoch);
            }
        }

        // ---- the raid ----

        [Theory]
        [MemberData(nameof(AllIds))]
        public void ApplyingNeverChangesTheCatalog(string id)
        {
            foreach (var raid in _catalog.Raids.Raids)
            {
                var before = JsonConvert.SerializeObject(raid);
                var derived = RaidConditionService.ApplyToRaid(raid, RaidConditionService.Find(id));
                Assert.NotSame(raid, derived);
                Assert.NotSame(raid.KeyDrops, derived.KeyDrops);
                Assert.NotSame(raid.FieldCaches, derived.FieldCaches);
                // The surge is played out by the director and leaves the definition as it is.
                Assert.Equal(id == RaidConditionService.ClearId || id == RaidConditionService.DoubleTransmissionId, JsonConvert.SerializeObject(derived) == before);
                derived.LastTransmissionGuards.Add("x");
                Assert.Equal(before, JsonConvert.SerializeObject(raid));
            }
        }

        [Fact]
        public void ApplyingToleratesNulls()
        {
            var raid = _catalog.FindRaid("swamp");
            Assert.Null(RaidConditionService.ApplyToRaid(null, RaidConditionService.Find(RaidConditionService.StormId)));
            var copy = RaidConditionService.ApplyToRaid(raid, null);
            Assert.NotSame(raid, copy);
            Assert.Equal(JsonConvert.SerializeObject(raid), JsonConvert.SerializeObject(copy));
            var bare = RaidConditionService.ApplyToRaid(new RaidDefinition { KeyDrops = null, FieldCaches = null }, Everything());
            Assert.Null(bare.KeyDrops);
            Assert.Null(bare.FieldCaches);
        }

        [Fact]
        public void EarlyDuskShortensTheDayAndItsWarnings()
        {
            foreach (var raid in _catalog.Raids.Raids)
            {
                var dusk = RaidConditionService.ApplyToRaid(raid, RaidConditionService.Find(RaidConditionService.EarlyDuskId));
                Assert.Equal(raid.DaylightDurationSeconds * 0.65, dusk.DaylightDurationSeconds, 2);
                Assert.Equal(raid.TwilightWarningSeconds * 0.65, dusk.TwilightWarningSeconds, 2);
                Assert.Equal(raid.AmberWarningSeconds * 0.65, dusk.AmberWarningSeconds, 2);
                Assert.Equal(raid.FinalWarningSeconds * 0.65, dusk.FinalWarningSeconds, 2);
                Assert.True(dusk.DaylightDurationSeconds > dusk.TwilightWarningSeconds && dusk.TwilightWarningSeconds > dusk.AmberWarningSeconds
                    && dusk.AmberWarningSeconds > dusk.FinalWarningSeconds && dusk.FinalWarningSeconds > 0);
                // Otherwise the transmission would only come after dark.
                Assert.True(dusk.LastTransmissionTriggerElapsedSeconds < dusk.DaylightDurationSeconds);
                Assert.Equal((850, raid.NativeNightMinute), (dusk.NativeDayStartMinute, dusk.NativeNightMinute));
            }
        }

        [Fact]
        public void WarningsNeverOutlastTheDayOrEachOther()
        {
            var raid = new RaidDefinition { DaylightDurationSeconds = 100f, TwilightWarningSeconds = 300f, AmberWarningSeconds = 400f, FinalWarningSeconds = 500f };
            var dusk = RaidConditionService.ApplyToRaid(raid, RaidConditionService.Find(RaidConditionService.EarlyDuskId));
            Assert.InRange(dusk.TwilightWarningSeconds, 0f, dusk.DaylightDurationSeconds);
            Assert.InRange(dusk.AmberWarningSeconds, 0f, dusk.TwilightWarningSeconds);
            Assert.InRange(dusk.FinalWarningSeconds, 0f, dusk.AmberWarningSeconds);
        }

        [Theory]
        [InlineData(RaidConditionService.DenseFogId, 12)]
        [InlineData(RaidConditionService.StormId, 10)]
        public void HighValueWeightsGrowUpToTheLimit(string id, int bonus)
        {
            var derived = RaidConditionService.ApplyToRaid(new RaidDefinition { HotZoneHighValueWeight = 90, OutskirtsHighValueWeight = 20 }, RaidConditionService.Find(id));
            Assert.Equal((95, 20 + bonus), (derived.HotZoneHighValueWeight, derived.OutskirtsHighValueWeight));
        }

        [Theory]
        [InlineData(0.35f, 0.10f, 0.525f, 0.15f)]
        [InlineData(0.50f, 0.40f, 0.75f, 0.25f)] // 0.75 + 0.60 would exceed 1
        [InlineData(0.90f, 0.10f, 1f, 0f)]
        public void KeyChancesGrowButStayChances(float own, float next, float expectedOwn, float expectedNext)
        {
            var raid = new RaidDefinition
            {
                KeyDrops = new KeyDropConfig { HvtOwnKeyChance = own, HvtNextKeyChance = next, LastTransmissionOwnKeyChance = 0.8f, HighValueContainerOwnKeyChance = 0.01f }
            };
            var keys = RaidConditionService.ApplyToRaid(raid, RaidConditionService.Find(RaidConditionService.DenseFogId)).KeyDrops;
            Assert.Equal(expectedOwn, keys.HvtOwnKeyChance, 4);
            Assert.Equal(expectedNext, keys.HvtNextKeyChance, 4);
            Assert.True(keys.HvtOwnKeyChance + keys.HvtNextKeyChance <= 1f);
            Assert.Equal(1f, keys.LastTransmissionOwnKeyChance);
            Assert.Equal(0.015f, keys.HighValueContainerOwnKeyChance, 4);
        }

        [Fact]
        public void AConvoyAddsACacheOnlyWhereThereAreCaches()
        {
            var convoy = RaidConditionService.Find(RaidConditionService.ArmedConvoyId);
            Assert.Equal(3, RaidConditionService.ApplyToRaid(new RaidDefinition { FieldCaches = { Enabled = true, Count = 2 } }, convoy).FieldCaches.Count);
            Assert.Equal(2, RaidConditionService.ApplyToRaid(new RaidDefinition { FieldCaches = { Enabled = false, Count = 2 } }, convoy).FieldCaches.Count);
        }

        // ---- the epoch ----

        [Theory]
        [InlineData(RunOutcomeKind.Extracted, 1)]
        [InlineData(RunOutcomeKind.KilledInAction, 1)]
        [InlineData(RunOutcomeKind.Abandoned, 0)]
        [InlineData(RunOutcomeKind.Refunded, 0)]
        public void OnlyAFinishedRaidAdvancesTheEpochAndOnlyOnce(RunOutcomeKind outcome, int advance)
        {
            var profile = Run(RaidConditionService.StormId, outcome);
            profile.ConditionEpoch = 7;
            var id = profile.ActiveRun.RunId;
            var after = RaidSettlementCalculator.Settle(profile, id, _catalog, out _);
            Assert.Equal((7L, 7L + advance), (profile.ConditionEpoch, after.ConditionEpoch));
            Assert.Equal(7L + advance, RaidSettlementCalculator.Settle(after, id, _catalog, out _).ConditionEpoch);
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory, 1)]
        [InlineData(SiegeOutcomeKind.Defeat, 1)]
        [InlineData(SiegeOutcomeKind.Refunded, 0)]
        public void OnlyAFoughtSiegeAdvancesTheEpochAndOnlyOnce(SiegeOutcomeKind outcome, int advance)
        {
            var profile = Make.NewCampaign(100);
            profile.ConditionEpoch = 7;
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "s", Status = SiegeLedgerStatus.OutcomeCaptured, CapturedOutcome = outcome, ThreatTier = 1, CapturedSurvivors = new LoadoutSnapshot()
            };
            var after = SiegeSettlementCalculator.Settle(profile, "s", _catalog, out _);
            Assert.Equal(7L + advance, after.ConditionEpoch);
            Assert.Equal(7L + advance, SiegeSettlementCalculator.Settle(after, "s", _catalog, out _).ConditionEpoch);
        }

        // ---- the bonuses ----

        [Theory]
        [InlineData(RaidConditionService.ClearId, false, 0, 0, 0)]
        [InlineData(RaidConditionService.DenseFogId, false, 100, 0, 0)]
        [InlineData(RaidConditionService.StormId, false, 0, 1, 10)]
        [InlineData(RaidConditionService.EarlyDuskId, false, 0, 0, 0)]
        [InlineData(RaidConditionService.EarlyDuskId, true, 150, 1, 0)]
        [InlineData(RaidConditionService.ArmedConvoyId, false, 150, 0, 10)]
        [InlineData(RaidConditionService.DoubleTransmissionId, false, 100, 0, 0)]
        public void AnExtractionPaysTheBonusOfItsCondition(string id, bool night, int credits, int essence, int heat)
        {
            var profile = Run(id, RunOutcomeKind.Extracted, new CapturedRaidFacts { NightfallReached = night });
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            var earned = 1 + (night ? 1 : 0) + essence;
            Assert.Equal((profile.Credits + credits, earned, 30 + heat), (after.Credits, after.Hideout.RawEssence, after.Hideout.Heat));
            Assert.Equal((credits, earned, 30 + heat, 30 + heat), (report.CreditsDelta, report.RawEssenceEarned, report.HeatDelta, report.HeatAfter));
        }

        [Fact]
        public void NightfallRecordedOnlyInTheLedgerCountsToo()
        {
            var profile = Run(RaidConditionService.EarlyDuskId, RunOutcomeKind.Extracted);
            profile.ActiveRun.ReachedNightfall = true;
            RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((150, 3), (report.CreditsDelta, report.RawEssenceEarned));
        }

        [Theory]
        [InlineData(RaidConditionService.StormId)]
        [InlineData(RaidConditionService.EarlyDuskId)]
        public void TheEssenceBonusComesOnTopOfTheLimit(string id)
        {
            var profile = Run(id, RunOutcomeKind.Extracted, new CapturedRaidFacts
            {
                HvtDefeated = true, LastTransmissionIntercepted = true, VaultsUnlocked = 1, NightfallReached = true
            });
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((5, 5, 5), (report.RawEssenceEarned, after.Hideout.RawEssence, after.CompletedRuns.Single().RawEssenceEarned));
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void OnlyAnExtractionPaysOrRaisesHeat(RunOutcomeKind outcome)
        {
            var profile = Run(RaidConditionService.ArmedConvoyId, outcome, new CapturedRaidFacts { NightfallReached = true });
            profile.ActiveRun.ConditionEssenceBonus = 1;
            profile.Hideout.Heat = 40;
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((profile.Credits, 0, 40), (after.Credits, after.Hideout.RawEssence, after.Hideout.Heat));
            Assert.Equal((0, 0, 0, RaidConditionService.ArmedConvoyId), (report.CreditsDelta, report.RawEssenceEarned, report.HeatDelta, report.ConditionId));
        }

        [Fact]
        public void TheHeatBonusStopsAtTheLimitAndCanBringTheSiege()
        {
            var profile = Run(RaidConditionService.StormId, RunOutcomeKind.Extracted);
            profile.Hideout.Heat = 65; // 95 without the storm
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((100, 40, true), (after.Hideout.Heat, report.HeatDelta, report.SiegeTriggered));
            Assert.NotNull(after.Hideout.PendingSiege);
        }

        [Fact]
        public void TheLedgerDecidesWhatIsPaid()
        {
            var profile = Run(RaidConditionService.DenseFogId, RunOutcomeKind.Extracted);
            profile.ActiveRun.ConditionCreditBonus = 77;
            profile.ActiveRun.ConditionEssenceBonus = -5;
            profile.ActiveRun.ConditionHeatBonus = -5;
            RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            Assert.Equal((77, 1, 30), (report.CreditsDelta, report.RawEssenceEarned, report.HeatDelta));

            profile.Credits = int.MaxValue - 10;
            Assert.Equal(int.MaxValue, RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out _).Credits);
        }

        [Theory]
        [InlineData(RaidConditionService.EarlyDuskId, RaidConditionService.EarlyDuskId, "EARLY DUSK", 150)]
        [InlineData("", RaidConditionService.ClearId, "CLEAR SKIES", 0)] // deployed before there were conditions
        public void TheHistoryRemembersTheCondition(string id, string expectedId, string name, int credits)
        {
            var profile = Run(id, RunOutcomeKind.Extracted, new CapturedRaidFacts { NightfallReached = true });
            var after = RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out var report);
            var record = after.CompletedRuns.Single();
            Assert.Equal((expectedId, credits), (record.ConditionId, record.CreditsDelta));
            foreach (var r in new[] { report, RaidSettlementCalculator.ReportFromRecord(record, _catalog) })
                Assert.Equal((expectedId, name, credits, report.RawEssenceEarned, report.HeatDelta), (r.ConditionId, r.ConditionDisplayName, r.CreditsDelta, r.RawEssenceEarned, r.HeatDelta));
        }

        // ---- two transmissions ----

        [Theory]
        [InlineData(false, 0, 0)]
        [InlineData(true, 0, 1)] // facts from before the count
        [InlineData(true, 1, 1)]
        [InlineData(true, 2, 2)]
        [InlineData(false, -3, 0)]
        public void ContractsCountEveryTransmission(bool intercepted, int looted, int expected)
        {
            var contract = new ContractDefinition { Kind = ContractObjectiveKind.LootLastTransmission, TargetCount = 3 };
            var facts = new CapturedRaidFacts { LastTransmissionIntercepted = intercepted, TransmissionsLooted = looted };
            Assert.Equal(expected, ContractProgressEvaluator.ComputeRaidProgressDelta(contract, facts, RunOutcomeKind.Extracted));
        }

        [Fact]
        public void TwoTransmissionsPayStandingAndEssenceOnce()
        {
            var contract = _catalog.Contracts.Contracts.First(c => c.Kind == ContractObjectiveKind.LootLastTransmission);
            var settled = new[] { 1, 2 }.Select(count =>
            {
                var profile = Run(RaidConditionService.DoubleTransmissionId, RunOutcomeKind.Extracted,
                    new CapturedRaidFacts { LastTransmissionIntercepted = true, TransmissionsLooted = count });
                profile.Contracts.ActiveContracts.Add(new ContractProgressEntry { ContractId = contract.ContractId, Target = 3 });
                return RaidSettlementCalculator.Settle(profile, profile.ActiveRun.RunId, _catalog, out _);
            }).ToList();
            Assert.Equal(new[] { 1, 2 }, settled.Select(p => p.Contracts.ActiveContracts.Single().Progress));
            Assert.All(settled, p => Assert.Equal((2, 2), (p.Standing, p.Hideout.RawEssence)));
        }

        // ---- helpers ----

        private static CampaignProfile At(long epoch) => new CampaignProfile { CreatedUtc = Created, ConditionEpoch = epoch };

        private static string Roll(CampaignProfile profile, string sector) => RaidConditionService.RollForSector(profile, sector).ConditionId;

        /// <summary>A silent forest run (30 heat) that ended under the condition, with the bonuses frozen as at deployment.</summary>
        private static CampaignProfile Run(string conditionId, RunOutcomeKind outcome, CapturedRaidFacts facts = null)
        {
            var profile = Make.WithRun(Make.NewCampaign(100), outcome, new LoadoutSnapshot());
            var condition = RaidConditionService.Find(conditionId);
            var run = profile.ActiveRun;
            run.SectorId = "silent_forest";
            run.CapturedFacts = facts;
            run.ConditionId = conditionId;
            run.ConditionCreditBonus = condition.ExtractCreditBonus;
            run.ConditionEssenceBonus = condition.ExtractEssenceBonus;
            run.ConditionHeatBonus = condition.HeatBonus;
            return profile;
        }

        private static RaidConditionDefinition Everything() => new RaidConditionDefinition
        {
            ConditionId = "everything", DaylightMultiplier = 0.5f, OverrideDayStartMinute = 0, HighValueWeightBonus = 200, KeyChanceMultiplier = 9f, ExtraFieldCaches = 2
        };
    }
}
