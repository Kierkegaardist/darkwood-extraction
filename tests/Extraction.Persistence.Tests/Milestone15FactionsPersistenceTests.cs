using System;
using System.Collections.Generic;
using System.IO;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone15FactionsPersistenceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-factions-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Fact]
        public void NewCampaignInitializesAllFourFactionsAtTheirDefaultsAndMilestone440()
        {
            var store = Open();
            var profile = store.Current;
            Assert.Equal((4, 450), (profile.SchemaVersion, profile.MinimumReaderMilestone));
            foreach (var f in FactionStandingPolicy.All)
                Assert.Equal(f.DefaultStanding, FactionStandingPolicy.GetStanding(profile, f.FactionId));
        }

        [Fact]
        public void Milestone420SaveMigratesAndSeedsFactionStandingFromLegacyStanding()
        {
            Open().ApplyProfileMutation(p => { p.Standing = 4; return p; }, 1);
            _open.Dispose();
            _open = null;

            var json = JObject.Parse(File.ReadAllText(Main));
            json["MinimumReaderMilestone"] = 420;
            json.Remove("FactionStanding");
            File.WriteAllText(Main, json.ToString());

            var migrated = Open().Current;
            foreach (var f in FactionStandingPolicy.All)
                Assert.Equal(4, FactionStandingPolicy.GetStanding(migrated, f.FactionId));

            _open.ApplyProfileMutation(p => p, migrated.CampaignRevision);
            var written = JObject.Parse(File.ReadAllText(Main));
            Assert.Equal(450, (int)written["MinimumReaderMilestone"]);
            Assert.Equal(4, (int)written["FactionStanding"]["trader"]);
            Assert.Equal(4, (int)written["FactionStanding"]["the_three"]);
        }

        [Fact]
        public void FactionStandingKillsDeltasAndAttackerFactionPersistAcrossReload()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.FactionStanding["trader"] = 5;
                p.FactionStanding["wolfman"] = -3;
                p.Hideout.Heat = 95;
                // Mutants never come twice in a row while a faction is after the player.
                p.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "swarm", Kind = SiegeKind.NightfallSwarm });
                while (RaidConditionService.RollForSector(p, "dry_meadow").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, store.Current.CampaignRevision);

            store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 42, store.Current.CampaignRevision);
            var runId = store.Current.ActiveRun.RunId;
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = runId,
                Outcome = RunOutcomeKind.Extracted,
                SurvivingInventory = new LoadoutSnapshot(),
                Facts = new CapturedRaidFacts
                {
                    SectorId = "dry_meadow",
                    FactionKills = new Dictionary<string, int> { ["piotrek"] = 2 }
                }
            }, store.Current.CampaignRevision);
            store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);

            Assert.Equal(-2, report.FactionStandingDeltas["piotrek"]);
            // Both are after the player by now; which of them comes depends on the run id.
            var attacker = store.Current.Hideout.PendingSiege.AttackerFactionId;
            Assert.Contains(attacker, new[] { "wolfman", "piotrek" });

            // Reload and start the siege, verifying AttackerFactionId propagates into ActiveSiegeLedger.
            var reloaded = Open();
            Assert.Equal(5, FactionStandingPolicy.GetStanding(reloaded.Current, "trader"));
            Assert.Equal(-2, FactionStandingPolicy.GetStanding(reloaded.Current, "piotrek"));
            Assert.Equal(-3, FactionStandingPolicy.GetStanding(reloaded.Current, "wolfman"));
            Assert.Equal(-2, Assert.Single(reloaded.Current.CompletedRuns).FactionStandingDeltas["piotrek"]);

            reloaded.PrepareSiege(reloaded.Current.HomeInventory, reloaded.Current.CampaignRevision);
            Assert.Equal(attacker, reloaded.Current.ActiveSiege.AttackerFactionId);
            Assert.Equal(attacker, Open().Current.ActiveSiege.AttackerFactionId);
        }

        [Fact]
        public void InvalidFactionStandingAndAttackerFactionAreRejectedOnWrite()
        {
            var store = Open();
            Assert.Throws<InvalidOperationException>(() =>
                store.ApplyProfileMutation(p => { p.FactionStanding = null; return p; }, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() =>
                store.ApplyProfileMutation(p => { p.FactionStanding["bandits"] = 1; return p; }, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() =>
                store.ApplyProfileMutation(p => { p.FactionStanding["trader"] = -11; return p; }, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() =>
                store.ApplyProfileMutation(p => { p.FactionStanding["trader"] = 11; return p; }, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() =>
                store.ApplyProfileMutation(p =>
                {
                    p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.ScavengerRaid, ThreatTier = 1, Seed = 1, AttackerFactionId = "bad_id" };
                    return p;
                }, store.Current.CampaignRevision));
        }

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        private static string FindContent()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found above " + AppContext.BaseDirectory);
        }
    }
}
