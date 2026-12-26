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
    public class Milestone8SiegesPerksAndContractsTests
    {
        private const string FrontDoor = "med_hideout_04/Door1@96,608";
        private const string InnerDoor = "med_hideout_04/DoorSmall1@-352,224";
        private const string WestWindow = "med_hideout_04/Window_2x1@-544,416"; // the only one boarded up from the start
        private const string NorthWindow = "med_hideout_04/Window_2x1@-288,608";
        private const string EastWindow = "med_hideout_04/Window_2x1@608,224";

        private readonly ContentCatalog _catalog = Content.Load();

        // ---- powered defense ----

        [Theory]
        [InlineData(true, 50, 20, true)]
        [InlineData(true, 21, 20, true)]
        [InlineData(true, 20, 20, false)] // drained
        [InlineData(true, 5, 20, false)]
        [InlineData(false, 50, 0, false)]
        public void PoweredDefensePaysWhenTheTankOutlastsTheSiege(bool on, int fuel, int consumed, bool powered)
        {
            var profile = Siege();
            profile.ActiveSiege.GeneratorOnAtStart = profile.Hideout.GeneratorOn = on;
            profile.Hideout.GeneratorFuelUnits = fuel;
            profile.ActiveSiege.FuelConsumed = consumed;
            var after = Settle(profile, out var report);
            Assert.Equal((powered ? 300 : 240, powered ? "POWERED DEFENSE +60 CR" : ""), (report.CreditsDelta, report.BonusNotes));
            Assert.Equal(profile.Credits + report.CreditsDelta, after.Credits);
            Assert.Equal(fuel - report.FuelConsumed, after.Hideout.GeneratorFuelUnits);
        }

        // ---- perimeter ----

        [Fact]
        public void ThreeStandingBarricadesHoldThePerimeter()
        {
            var after = Settle(Siege(Boarded(FrontDoor), Boarded(NorthWindow), Boarded(EastWindow), Open(WestWindow)), out var report);
            Assert.Equal((320, 3, "PERIMETER HELD +80 CR +1 ESSENCE"), (report.CreditsDelta, report.RawEssenceEarned, report.BonusNotes));
            Assert.Equal(3, after.Hideout.RawEssence);

            // A fixture without a record is as it was built: the west window has boards.
            Settle(Siege(Boarded(NorthWindow), Boarded(EastWindow)), out report);
            Assert.Equal(320, report.CreditsDelta);
        }

        [Fact]
        public void ThePerimeterIsNotHeldWithTooFewBarricadesABrokenDoorOrNothingCaptured()
        {
            NoBonus(Siege(Boarded(NorthWindow), Boarded(EastWindow), Open(WestWindow)));
            NoBonus(Siege(Boarded(NorthWindow), Open(WestWindow), Boarded(InnerDoor), Boarded("another layout"))); // not perimeter
            NoBonus(Siege(Boarded(NorthWindow), Boarded(EastWindow), Boarded(WestWindow), DestroyedDoor(FrontDoor)));
            NoBonus(Siege()); // captured, but only one window has boards

            var uncaptured = Siege();
            uncaptured.ActiveSiege.CapturedFortifications = null;
            uncaptured.Hideout.Fortifications = new List<HideoutFortificationRecord> { Boarded(FrontDoor), Boarded(NorthWindow), Boarded(EastWindow) };
            NoBonus(uncaptured);

            var stale = Siege(Open(NorthWindow), Open(EastWindow), Open(WestWindow));
            stale.Hideout.Fortifications = new List<HideoutFortificationRecord> { Boarded(NorthWindow), Boarded(EastWindow), Boarded(WestWindow) };
            NoBonus(stale);

            void NoBonus(CampaignProfile profile)
            {
                Settle(profile, out var report);
                Assert.Equal((240, 2, ""), (report.CreditsDelta, report.RawEssenceEarned, report.BonusNotes));
            }
        }

        [Fact]
        public void ABrokenInnerDoorDoesNotMatter()
        {
            Settle(Siege(Boarded(NorthWindow), Boarded(EastWindow), DestroyedDoor(InnerDoor)), out var report);
            Assert.Equal(320, report.CreditsDelta);
        }

        // ---- kill salvage ----

        [Theory]
        [InlineData(1, 4, 0)]
        [InlineData(1, 5, 15)]
        [InlineData(1, 9, 75)]
        [InlineData(1, 10, 90)]
        [InlineData(1, 11, 90)]
        [InlineData(2, 14, 150)]
        [InlineData(2, 15, 150)]
        [InlineData(3, 18, 210)]
        [InlineData(3, int.MaxValue, 210)]
        public void KillSalvageStartsAtFiveKillsAndIsCappedByTier(int tier, int kills, int salvage)
        {
            var profile = Siege();
            profile.ActiveSiege.ThreatTier = tier;
            profile.ActiveSiege.EnemiesDefeated = kills;
            Settle(profile, out var report);
            Assert.Equal((240 * tier + salvage, salvage > 0 ? $"KILL SALVAGE +{salvage} CR" : ""), (report.CreditsDelta, report.BonusNotes));
        }

        [Theory]
        [InlineData(SiegeKind.ScavengerRaid, 7, "")]
        [InlineData(SiegeKind.ScavengerRaid, 8, "ammo_single_shotgun x2")]
        [InlineData(SiegeKind.NightfallSwarm, 7, "")]
        [InlineData(SiegeKind.NightfallSwarm, 8, "bandages_alcohol x1")]
        public void EightKillsAlsoLeaveASupply(SiegeKind kind, int kills, string supply)
        {
            var profile = Siege();
            profile.ActiveSiege.Kind = kind;
            profile.ActiveSiege.EnemiesDefeated = kills;
            profile.ActiveSiege.RewardManifest.Add(Make.Item("wood", 3));
            var after = Settle(profile, out var report);
            var expected = supply.Length == 0 ? "wood x3" : "wood x3, " + supply;
            Assert.Equal(expected, string.Join(", ", report.RewardItems.Select(i => $"{i.TypeId} x{i.Amount}")));
            Assert.Equal(expected, string.Join(", ", InventoryOperations.EnumerateItems(after.HomeInventory.Stash).Select(i => $"{i.TypeId} x{i.Amount}")));
            Assert.Single(profile.ActiveSiege.RewardManifest);
        }

        [Fact]
        public void ASupplyThatDoesNotFitWaitsInTheOverflow()
        {
            var profile = Siege();
            for (var i = 0; i < profile.HomeInventory.Stash.Capacity; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, i, Make.Item("toolbox"));
            profile.ActiveSiege.EnemiesDefeated = 8;
            var item = Assert.Single(Settle(profile, out _).OverflowItems);
            Assert.Equal(("ammo_single_shotgun", 2), (item.TypeId, item.Amount));
        }

        // ---- engineer III ----

        [Theory]
        [InlineData(3, 100, 200, 130)] // exactly 15%, although 0.15f is slightly more
        [InlineData(3, 90, 180, 117)]
        [InlineData(3, 100, 234, 136)] // 35.1, rounded up
        [InlineData(3, 190, 200, 200)]
        [InlineData(3, 200, 200, 200)]
        [InlineData(2, 100, 200, 100)]
        public void EngineerThreeMendsStandingBarricades(int rank, int health, int max, int expected)
        {
            var profile = Siege(Boarded(NorthWindow, health, max), Open(EastWindow), DestroyedDoor(FrontDoor));
            profile.Hideout.PerkRanks["engineer"] = rank;
            var forts = Settle(profile, out _).Hideout.Fortifications;
            Assert.Equal(expected, forts[0].BarricadeHealth);
            Assert.Equal((false, 0), (forts[1].Barricaded, forts[1].BarricadeHealth));
            Assert.Equal((true, 0, false, 0), (forts[2].DoorDestroyed, forts[2].DoorHealth, forts[2].Barricaded, forts[2].BarricadeHealth));
            Assert.Equal(health, profile.ActiveSiege.CapturedFortifications[0].BarricadeHealth);
        }

        [Fact]
        public void AFallbackSiegeWithSavedBarricadesEarnsNoPerimeterBonusOrRepair()
        {
            var profile = Siege();
            profile.Hideout.PerkRanks["engineer"] = 3;
            profile.ActiveSiege.CapturedFortifications = null;
            profile.Hideout.Fortifications = new List<HideoutFortificationRecord>
            {
                Boarded(FrontDoor, 90, 200),
                Boarded(NorthWindow, 90, 200),
                Boarded(EastWindow, 90, 200)
            };
            var after = Settle(profile, out var report);
            Assert.Equal((240, 2, ""), (report.CreditsDelta, report.RawEssenceEarned, report.BonusNotes));
            Assert.All(after.Hideout.Fortifications, f => Assert.Equal(90, f.BarricadeHealth));
        }

        [Fact]
        public void ADefeatEarnsNoBonusRepairOrContractProgress()
        {
            var profile = Powered(Boarded(FrontDoor, 90), Boarded(NorthWindow, 90), Boarded(EastWindow, 90));
            profile.Hideout.PerkRanks["engineer"] = 3;
            profile.ActiveSiege.EnemiesDefeated = 20;
            profile.ActiveSiege.CapturedOutcome = SiegeOutcomeKind.Defeat;
            AddContracts(profile, "survive_siege_1");
            var after = Settle(profile, out var report);
            Assert.Equal((-15, 0, ""), (report.CreditsDelta, report.RawEssenceEarned, report.BonusNotes));
            Assert.Empty(report.RewardItems);
            Assert.Empty(report.ContractUpdates);
            Assert.All(after.Hideout.Fortifications, f => Assert.Equal(90, f.BarricadeHealth));
            Assert.Equal(0, after.Contracts.ActiveContracts[0].Progress);
        }

        // ---- the record ----

        [Fact]
        public void AllBonusesAddUpAndSurviveInTheRecord()
        {
            const string notes = "POWERED DEFENSE +60 CR \u2022 PERIMETER HELD +80 CR +1 ESSENCE \u2022 KILL SALVAGE +60 CR";
            var profile = Powered(Boarded(FrontDoor), Boarded(NorthWindow), Boarded(EastWindow));
            profile.ActiveSiege.EnemiesDefeated = 8;
            AddContracts(profile, "survive_siege_1");
            var after = Settle(profile, out var report);
            Assert.Equal((440, 1, 3, notes), (report.CreditsDelta, report.StandingDelta, report.RawEssenceEarned, report.BonusNotes));

            var record = Assert.Single(after.CompletedSieges);
            Assert.Equal((notes, notes), (record.BonusNotes, record.Clone().BonusNotes));
            Assert.Equal(notes, SiegeSettlementCalculator.ReportFromRecord(JsonConvert.DeserializeObject<CompletedSiegeRecord>(JsonConvert.SerializeObject(record))).BonusNotes);
            Assert.Equal(string.Empty, SiegeSettlementCalculator.ReportFromRecord(new CompletedSiegeRecord { BonusNotes = null }).BonusNotes); // an older save

            var repeated = Settle(after, out var again);
            Assert.Equal(JsonConvert.SerializeObject(after), JsonConvert.SerializeObject(repeated));
            Assert.Equal((440, 1, 3, notes), (again.CreditsDelta, again.StandingDelta, again.RawEssenceEarned, again.BonusNotes));
        }

        // ---- perks ----

        [Theory]
        [InlineData(2, false, 0, 0f)]
        [InlineData(3, true, 5, 0.15f)]
        public void RankThreeAddsASecondEffectToEveryBranch(int rank, bool cures, int weight, float repair)
        {
            var profile = new CampaignProfile();
            foreach (var branch in new[] { "survivor", "scavenger", "engineer" })
                profile.Hideout.PerkRanks[branch] = rank;
            var m = new OvenPerkService().ResolveModifiers(profile);
            Assert.Equal((cures, weight, repair), (m.EmergencyCuresAndRestoresStamina, m.BonusHighValueContainerWeight, m.PostSiegeBarricadeRepairFraction));
        }

        // ---- contracts ----

        [Theory]
        [InlineData("shortcut", RunOutcomeKind.Extracted, 1)]
        [InlineData("ShortCut_Flare", RunOutcomeKind.Extracted, 1)]
        [InlineData("radio", RunOutcomeKind.Extracted, 0)]
        [InlineData(null, RunOutcomeKind.Extracted, 0)]
        [InlineData("shortcut", RunOutcomeKind.KilledInAction, 0)]
        [InlineData("shortcut", RunOutcomeKind.Refunded, 0)]
        public void AShortcutContractNeedsAShortcutExtraction(string kind, RunOutcomeKind outcome, int expected)
        {
            var facts = new CapturedRaidFacts { ExtractionKind = kind };
            Assert.Equal(expected, ContractProgressEvaluator.ComputeRaidProgressDelta(_catalog.FindContract("shortcut_extract_1"), facts, outcome));
            var lasting = new ContractDefinition { Kind = ContractObjectiveKind.ExtractShortcut, PersistProgressOnDeath = true };
            Assert.Equal(expected, ContractProgressEvaluator.ComputeRaidProgressDelta(lasting, facts, outcome));
        }

        [Fact]
        public void FieldCachesAddUpAcrossRaidsEvenAfterDeath()
        {
            var profile = Make.NewCampaign(0);
            AddContracts(profile, "field_cache_2");
            profile = Raid(profile, RunOutcomeKind.KilledInAction, 1);
            Assert.Equal((1, false), Entry());
            profile = Raid(profile, RunOutcomeKind.Refunded, 1);
            Assert.Equal((1, false), Entry());
            profile = Raid(profile, RunOutcomeKind.Extracted, 5);
            Assert.Equal((2, true), Entry());

            var definition = _catalog.FindContract("field_cache_2");
            Assert.Equal(0, ContractProgressEvaluator.ComputeRaidProgressDelta(definition, new CapturedRaidFacts { FieldCachesLooted = -1 }, RunOutcomeKind.Extracted));
            Assert.Equal(3, new CapturedRaidFacts { FieldCachesLooted = 3 }.Clone().FieldCachesLooted);

            (int, bool) Entry() => (profile.Contracts.ActiveContracts[0].Progress, profile.Contracts.ActiveContracts[0].Completed);
            CampaignProfile Raid(CampaignProfile before, RunOutcomeKind outcome, int caches)
            {
                var running = Make.WithRun(before, outcome, new LoadoutSnapshot());
                running.ActiveRun.SectorId = "dry_meadow";
                running.ActiveRun.CapturedFacts = new CapturedRaidFacts { SectorId = "dry_meadow", FieldCachesLooted = caches };
                return RaidSettlementCalculator.Settle(running, running.ActiveRun.RunId, _catalog, out _);
            }
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory, true, "HOLD THE HOUSE: 1/1 - COMPLETE|KEEP THE LIGHTS ON: 1/1 - COMPLETE")]
        [InlineData(SiegeOutcomeKind.Victory, false, "HOLD THE HOUSE: 1/1 - COMPLETE")]
        [InlineData(SiegeOutcomeKind.Defeat, true, "")]
        [InlineData(SiegeOutcomeKind.Refunded, true, "")]
        public void SiegeContractsNeedAVictory(SiegeOutcomeKind outcome, bool powered, string expected)
        {
            var profile = new CampaignProfile();
            AddContracts(profile, "survive_siege_1", "survive_siege_powered_1", "kill_any_3");
            Assert.Equal(expected, string.Join("|", ContractProgressEvaluator.EvaluateSiege(profile, outcome, powered, _catalog)));
            Assert.Equal(expected.Split('|').Count(u => u.Length > 0), profile.Contracts.ActiveContracts.Count(c => c.Completed));
            Assert.Empty(ContractProgressEvaluator.EvaluateSiege(profile, outcome, false, _catalog)); // finished ones stay as they are
        }

        [Theory]
        [InlineData(true, 2)]
        [InlineData(false, 1)]
        public void SettlingASiegeAdvancesItsContracts(bool powered, int completed)
        {
            var profile = powered ? Powered() : Siege();
            AddContracts(profile, "survive_siege_1", "survive_siege_powered_1");
            var after = Settle(profile, out var report);
            Assert.Equal(completed, report.ContractUpdates.Count);
            Assert.Equal(completed, after.Contracts.ActiveContracts.Count(c => c.Completed));
            Assert.All(profile.Contracts.ActiveContracts, c => Assert.Equal(0, c.Progress));
        }

        [Fact]
        public void EveryContractHasAKnownIssuer()
        {
            Assert.Equal(23, _catalog.Contracts.Contracts.Count);
            Assert.All(_catalog.Contracts.Contracts, c => Assert.NotNull(_catalog.FindMerchant(c.IssuerMerchantId)));
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));

            _catalog.FindContract("survive_siege_1").IssuerMerchantId = string.Empty; // optional
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            _catalog.FindContract("survive_siege_1").IssuerMerchantId = "nobody";
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog));
            Assert.Equal("MerchantId", issue.Rule);
            Assert.Contains("'nobody'", issue.Detail);
        }

        [Fact]
        public void ContractKindsKeepTheirNumbers()
        {
            Assert.Equal((8, 9, 10, 11, 12), ((int)ContractObjectiveKind.OpenVault, (int)ContractObjectiveKind.ExtractShortcut,
                (int)ContractObjectiveKind.LootFieldCache, (int)ContractObjectiveKind.SurviveSiege, (int)ContractObjectiveKind.SurviveSiegePowered));
        }

        [Fact]
        public void TheDefaultsMatchTheContentFiles()
        {
            Assert.Equal((400, 150), (new BalanceConfig().StarterCredits, new BalanceConfig().MinimumViableKitCost));
            Assert.Equal((150, 50), (new MerchantsCatalogConfig().RadioCallInCost, new ContractsCatalogConfig().RerollCost));
            Assert.Equal((400, 150), (_catalog.Balance.StarterCredits, _catalog.Balance.MinimumViableKitCost));
            Assert.Equal((150, 50), (_catalog.Merchants.RadioCallInCost, _catalog.Contracts.RerollCost));
        }

        // ---- helpers ----

        /// <summary>A won tier 1 raid without kills or power, so that it pays 240 credits and 2 essence.</summary>
        private static CampaignProfile Siege(params HideoutFortificationRecord[] captured)
        {
            var profile = Make.NewCampaign(100);
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege",
                Kind = SiegeKind.ScavengerRaid,
                Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = SiegeOutcomeKind.Victory,
                CapturedSurvivors = new LoadoutSnapshot(),
                CapturedFortifications = captured.ToList()
            };
            return profile;
        }

        private static CampaignProfile Powered(params HideoutFortificationRecord[] captured)
        {
            var profile = Siege(captured);
            profile.Hideout.GeneratorOn = profile.ActiveSiege.GeneratorOnAtStart = true;
            profile.Hideout.GeneratorFuelUnits = 50;
            profile.ActiveSiege.FuelConsumed = 20;
            return profile;
        }

        private CampaignProfile Settle(CampaignProfile profile, out SiegeSummaryReport report) =>
            SiegeSettlementCalculator.Settle(profile, "siege", _catalog, out report);

        private void AddContracts(CampaignProfile profile, params string[] ids) =>
            profile.Contracts.ActiveContracts.AddRange(ids.Select(id => new ContractProgressEntry { ContractId = id, InstanceId = id, Target = _catalog.FindContract(id).TargetCount }));

        private static HideoutFortificationRecord Boarded(string id, int health = 50, int max = 180)
        {
            var record = Open(id);
            record.Barricaded = true;
            record.BarricadeHealth = health;
            record.MaxBarricadeHealth = max;
            return record;
        }

        private static HideoutFortificationRecord Open(string id)
        {
            var door = id.Contains("Door");
            return new HideoutFortificationRecord { FixtureId = id, Kind = door ? "door" : "window", DoorHealth = door ? 60 : 0, MaxDoorHealth = door ? 60 : 0, MaxBarricadeHealth = 180 };
        }

        private static HideoutFortificationRecord DestroyedDoor(string id)
        {
            var record = Open(id);
            record.DoorHealth = 0;
            record.DoorDestroyed = true;
            return record;
        }
    }
}
