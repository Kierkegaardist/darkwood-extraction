using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone12RaidConditionsPersistenceTests : IDisposable
    {
        private const string Sector = "silent_forest";
        private const int Credits = 1000;

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-condition-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        public static IEnumerable<object[]> Conditions() => RaidConditionService.AllConditions.Select(c => new object[] { c.ConditionId });

        public static IEnumerable<object[]> Boundaries() => WriteBoundary.All.Select(b => new object[] { b });

        public static IEnumerable<object[]> OutcomesAndBoundaries() =>
            from o in new[] { RunOutcomeKind.Extracted, RunOutcomeKind.KilledInAction, RunOutcomeKind.Abandoned, RunOutcomeKind.Refunded }
            from b in WriteBoundary.All
            select new object[] { o, b };

        public static IEnumerable<object[]> SiegesAndBoundaries() =>
            from o in new[] { SiegeOutcomeKind.Victory, SiegeOutcomeKind.Defeat, SiegeOutcomeKind.Refunded }
            from b in WriteBoundary.All
            select new object[] { o, b };

        // ---- deployment ----

        [Theory]
        [MemberData(nameof(Conditions))]
        public void DeployingFreezesTheConditionInTheFile(string id)
        {
            var epoch = OpenWith(id).Current.ConditionEpoch;
            // The briefing after a restart must show what the deployment will use.
            Assert.Equal(id, RaidConditionService.RollForSector(Open().Current, Sector).ConditionId);
            Prepare();
            var loaded = Open().Current;
            var condition = RaidConditionService.Find(id);
            Assert.Equal((id, condition.ExtractEssenceBonus, condition.HeatBonus, condition.ExtractCreditBonus),
                (loaded.ActiveRun.ConditionId, loaded.ActiveRun.ConditionEssenceBonus, loaded.ActiveRun.ConditionHeatBonus, loaded.ActiveRun.ConditionCreditBonus));
            Assert.Equal(epoch, loaded.ConditionEpoch);
        }

        [Fact]
        public void BothOverloadsFreezeTheCondition()
        {
            var store = OpenWith(RaidConditionService.StormId);
            store.PrepareDeployment(store.Current.HomeInventory, Sector, 1, new DeploymentOptions(), store.Current.CampaignRevision);
            Assert.Equal(RaidConditionService.StormId, Open().Current.ActiveRun.ConditionId);
        }

        [Fact]
        public void TheFirstRaidOfANewCampaignIsClear()
        {
            var store = Open();
            var run = store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1, store.Current.CampaignRevision).ActiveRun;
            Assert.Equal((RaidConditionService.ClearId, 0, 0, 0), (run.ConditionId, run.ConditionEssenceBonus, run.ConditionHeatBonus, run.ConditionCreditBonus));
        }

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileDeployingDoesNotChangeTheCondition(string boundary)
        {
            var store = OpenWith(RaidConditionService.ArmedConvoyId);
            var epoch = store.Current.ConditionEpoch;
            Crash(boundary, () => Prepare());
            Open().RecoverInterruptedRun(_catalog, out _); // never started, so it is refunded if it exists at all
            Assert.Equal((epoch, Credits), (_open.Current.ConditionEpoch, _open.Current.Credits));
            Prepare();
            Assert.Equal(RaidConditionService.ArmedConvoyId, Open().Current.ActiveRun.ConditionId);
        }

        // ---- settlement ----

        [Theory]
        [MemberData(nameof(OutcomesAndBoundaries))]
        public void ACrashWhileSettlingPaysAndAdvancesOnce(RunOutcomeKind outcome, string boundary)
        {
            var id = Captured(outcome, out var epoch);
            Crash(boundary, () => Settle(id, out _));
            Open();
            Settle(id, out var report);
            AssertSettled(outcome, epoch, report);
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void LosingTheSettledFileSettlesTheSameAgain(RunOutcomeKind outcome)
        {
            var id = Captured(outcome, out var epoch);
            Settle(id, out var report);
            AssertSettled(outcome, epoch, report);

            var bytes = File.ReadAllBytes(Main);
            Settle(id, out report); // from the history
            Assert.Equal(bytes, File.ReadAllBytes(Main));
            AssertSettled(outcome, epoch, report);

            Damage();
            Assert.Equal((id, epoch), (_open.Current.ActiveRun.RunId, _open.Current.ConditionEpoch)); // back to the captured outcome
            Settle(id, out report);
            AssertSettled(outcome, epoch, report);
        }

        [Fact]
        public void QuittingAnActiveRaidKeepsTheConditions()
        {
            var store = OpenWith(RaidConditionService.EarlyDuskId);
            var epoch = store.Current.ConditionEpoch;
            store.CommitRaidActive(Prepare(), store.Current.CampaignRevision);
            Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal((RunOutcomeKind.Abandoned, RaidConditionService.EarlyDuskId, 0), (report.Outcome, report.ConditionId, report.CreditsDelta));
            Assert.Equal(RaidConditionService.EarlyDuskId, RaidConditionService.RollForSector(Open().Current, Sector).ConditionId);
            Assert.Equal(epoch, _open.Current.ConditionEpoch);
        }

        [Theory]
        [MemberData(nameof(SiegesAndBoundaries))]
        public void ACrashWhileSettlingASiegeAdvancesOnce(SiegeOutcomeKind outcome, string boundary)
        {
            var store = OpenWith(RaidConditionService.ClearId, p => p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.ScavengerRaid });
            var epoch = store.Current.ConditionEpoch;
            var id = store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision).ActiveSiege.SiegeId;
            if (outcome != SiegeOutcomeKind.Refunded)
                store.CommitSiegeActive(id, store.Current.CampaignRevision);
            store.CaptureSiegeOutcome(new SiegeOutcomeCapture
            {
                SiegeId = id, Outcome = outcome, SurvivingLoadout = outcome == SiegeOutcomeKind.Victory ? store.Current.ActiveSiege.DeployedLoadout : null
            }, store.Current.CampaignRevision);
            var expected = epoch + (outcome == SiegeOutcomeKind.Refunded ? 0 : 1);

            Crash(boundary, () => SettleSiege());
            Open();
            SettleSiege();
            Assert.Equal(expected, Open().Current.ConditionEpoch);
            SettleSiege();
            Assert.Equal(expected, Open().Current.ConditionEpoch);

            Damage();
            SettleSiege();
            Assert.Equal(expected, Open().Current.ConditionEpoch);

            void SettleSiege() => _open.CommitSiegeSettlement(id, _catalog, _open.Current.CampaignRevision, out _);
        }

        // ---- helpers ----

        /// <summary>Leaves a night raid at early dusk with a captured outcome open.</summary>
        private string Captured(RunOutcomeKind outcome, out long epoch)
        {
            var store = OpenWith(RaidConditionService.EarlyDuskId);
            epoch = store.Current.ConditionEpoch;
            var id = Prepare();
            if (outcome != RunOutcomeKind.Refunded)
                store.CommitRaidActive(id, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = id,
                Outcome = outcome,
                SurvivingInventory = outcome == RunOutcomeKind.Extracted ? store.Current.ActiveRun.DeployedLoadout : null,
                ReachedNightfall = true,
                Facts = new CapturedRaidFacts { SectorId = Sector, NightfallReached = true }
            }, store.Current.CampaignRevision);
            return id;
        }

        private void AssertSettled(RunOutcomeKind outcome, long epoch, RaidSummaryReport report)
        {
            var extracted = outcome == RunOutcomeKind.Extracted;
            var (credits, essence) = extracted ? (150, 3) : (0, 0); // one for the extraction, one for the night, one for the dusk
            var after = Open().Current;
            Assert.Null(after.ActiveRun);
            Assert.Equal(epoch + (extracted || outcome == RunOutcomeKind.KilledInAction ? 1 : 0), after.ConditionEpoch);
            Assert.Equal((Credits + credits, essence), (after.Credits, after.Hideout.RawEssence));
            var record = Assert.Single(after.CompletedRuns);
            Assert.Equal((RaidConditionService.EarlyDuskId, credits, essence), (record.ConditionId, record.CreditsDelta, record.RawEssenceEarned));
            Assert.Equal((RaidConditionService.EarlyDuskId, "EARLY DUSK", credits, essence),
                (report.ConditionId, report.ConditionDisplayName, report.CreditsDelta, report.RawEssenceEarned));
        }

        private string Prepare()
        {
            return _open.PrepareDeployment(_open.Current.HomeInventory, Sector, 1, _open.Current.CampaignRevision).ActiveRun.RunId;
        }

        private void Settle(string id, out RaidSummaryReport report) => _open.CommitSettlement(id, _catalog, _open.Current.CampaignRevision, out report);

        private void Crash(string boundary, Action action)
        {
            _open.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(action);
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        /// <summary>Makes campaign.json unreadable and falls back to the backup.</summary>
        private void Damage()
        {
            _open.Dispose();
            File.WriteAllText(Main, "damaged");
            Assert.True(Open().RecoveredFromBackup);
        }

        /// <summary>A campaign at the first epoch that gives the sector the condition.</summary>
        private JsonCampaignStore OpenWith(string conditionId, Action<CampaignProfile> change = null)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Credits = Credits;
                while (RaidConditionService.RollForSector(p, Sector).ConditionId != conditionId)
                    p.ConditionEpoch++;
                change?.Invoke(p);
                return p;
            }, store.Current.CampaignRevision);
            return store;
        }

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found.");
        }
    }
}
