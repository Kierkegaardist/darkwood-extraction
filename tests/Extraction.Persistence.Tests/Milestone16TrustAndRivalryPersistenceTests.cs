using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class Milestone16TrustAndRivalryPersistenceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-trust-" + Guid.NewGuid().ToString("N"));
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
        public void ANewCampaignStartsWithoutTrustAndWithTheDefaultStances()
        {
            var profile = Open().Current;
            Assert.Equal((4, 450), (profile.SchemaVersion, profile.MinimumReaderMilestone));
            AssertValues(profile.MerchantTrust, 0, 0, 0, 0);
            AssertValues(profile.FactionStanding, 0, 0, -1, -1);
            AssertValues(Open().Current.FactionStanding, 0, 0, -1, -1);
        }

        [Theory]
        [InlineData(4, 4)]
        [InlineData(18, 10)]
        public void AMilestone420CampaignTurnsItsStandingIntoTrust(int standing, int factionStanding)
        {
            Open().ApplyProfileMutation(p => { p.Standing = standing; return p; }, 1);
            Edit(json =>
            {
                json["MinimumReaderMilestone"] = 420;
                json.Remove("FactionStanding");
                json.Remove("MerchantTrust");
            });
            var bytes = File.ReadAllBytes(Main);

            var migrated = Open().Current;
            Assert.False(_open.RecoveredFromBackup);
            Assert.Equal(bytes, File.ReadAllBytes(Main)); // loading alone changes nothing
            AssertValues(migrated.MerchantTrust, standing, standing, standing, standing);
            AssertValues(migrated.FactionStanding, factionStanding, factionStanding, factionStanding, factionStanding);
            AssertStampedByTheNextWrite(migrated);
        }

        [Fact]
        public void AVersion3CampaignTurnsItsStandingIntoTrustToo()
        {
            var v4 = JsonCampaignStore.MigrateV3ToV4(new CampaignProfile { SchemaVersion = 3, MinimumReaderMilestone = 300, Standing = 6 });
            Assert.Equal((4, 450), (v4.SchemaVersion, v4.MinimumReaderMilestone));
            AssertValues(v4.MerchantTrust, 6, 6, 6, 6);
            AssertValues(v4.FactionStanding, 6, 6, 6, 6);
        }

        [Fact]
        public void AMilestone430CampaignKeepsItsShopTiersWhileStandingIsNarrowed()
        {
            Open().ApplyProfileMutation(p => { p.Standing = 7; return p; }, 1);
            Edit(json =>
            {
                json["MinimumReaderMilestone"] = 430;
                json["FactionStanding"] = new JObject { ["trader"] = 18, ["piotrek"] = 100, ["wolfman"] = -3, ["the_three"] = 2 };
                json.Remove("MerchantTrust");
            });

            var migrated = Open().Current;
            Assert.False(_open.RecoveredFromBackup);
            AssertValues(migrated.MerchantTrust, 18, 100, 0, 2);
            AssertValues(migrated.FactionStanding, 10, 10, -3, 2);
            AssertStampedByTheNextWrite(migrated);
        }

        [Theory]
        [InlineData(101)]
        [InlineData(-11)]
        public void AMilestone430CampaignIsStillHeldToItsOwnLimits(int standing)
        {
            Open().ApplyProfileMutation(p => p, 1);
            Edit(json => { json["MinimumReaderMilestone"] = 430; json["FactionStanding"]["trader"] = standing; });
            Assert.True(Open().RecoveredFromBackup);
        }

        [Theory]
        [InlineData("null")]
        [InlineData("unknown")]
        [InlineData("duplicate")]
        [InlineData("negative")]
        [InlineData("too much")]
        [InlineData("standing")]
        public void InvalidTrustAndStandingAreNeverWritten(string damage)
        {
            var store = Open();
            var before = File.ReadAllBytes(Main);
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p =>
            {
                switch (damage)
                {
                    case "null": p.MerchantTrust = null; break;
                    case "unknown": p.MerchantTrust["bandits"] = 1; break;
                    case "duplicate": p.MerchantTrust = new Dictionary<string, int>(StringComparer.Ordinal) { ["trader"] = 1, ["TRADER"] = 2 }; break;
                    case "negative": p.MerchantTrust["trader"] = -1; break;
                    case "too much": p.MerchantTrust["trader"] = 101; break;
                    default: p.FactionStanding["trader"] = 11; break;
                }
                return p;
            }, 1));
            Assert.Equal(before, File.ReadAllBytes(Main));
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("null")]
        [InlineData("unknown")]
        [InlineData("duplicate")]
        [InlineData("negative")]
        [InlineData("too much")]
        [InlineData("fraction")]
        [InlineData("standing")]
        public void InvalidTrustAndStandingAreRejectedOnRead(string damage)
        {
            Open().ApplyProfileMutation(p => p, 1);
            Edit(json =>
            {
                switch (damage)
                {
                    case "missing": json.Remove("MerchantTrust"); break;
                    case "null": json["MerchantTrust"] = JValue.CreateNull(); break;
                    case "unknown": json["MerchantTrust"]["bandits"] = 1; break;
                    case "duplicate": json["MerchantTrust"]["TRADER"] = 1; break;
                    case "negative": json["MerchantTrust"]["trader"] = -1; break;
                    case "too much": json["MerchantTrust"]["trader"] = 101; break;
                    case "fraction": json["MerchantTrust"]["trader"] = 1.5; break;
                    default: json["FactionStanding"]["trader"] = 11; break;
                }
            });
            Assert.True(Open().RecoveredFromBackup);
            Assert.Equal(1, _open.Current.CampaignRevision);
        }

        [Fact]
        public void TheBountyIsSettledOnceAndSurvivesAReload()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.FactionStanding["trader"] = 3;
                while (RaidConditionService.RollForSector(p, "dry_meadow").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, 1);
            store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 42, store.Current.CampaignRevision);
            var runId = store.Current.ActiveRun.RunId;
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = runId,
                Outcome = RunOutcomeKind.Extracted,
                SurvivingInventory = new LoadoutSnapshot(),
                Facts = new CapturedRaidFacts { SectorId = "dry_meadow", FactionKills = new Dictionary<string, int> { ["wolfman"] = 2 } }
            }, store.Current.CampaignRevision);
            var credits = store.Current.Credits;
            store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            Assert.Equal((120, 120, credits + 120), (report.FactionBountyCredits, report.CreditsDelta, store.Current.Credits));

            var reloaded = Open().Current;
            var record = Assert.Single(reloaded.CompletedRuns);
            Assert.Equal((120, credits + 120), (record.FactionBountyCredits, reloaded.Credits));
            AssertValues(reloaded.FactionStanding, 5, 0, -3, -1);
            Assert.Equal((120, 120), (RaidSettlementCalculator.ReportFromRecord(record, _catalog).FactionBountyCredits, RaidSettlementCalculator.ReportFromRecord(record, _catalog).CreditsDelta));
        }

        private void AssertStampedByTheNextWrite(CampaignProfile migrated)
        {
            _open.ApplyProfileMutation(p => p, migrated.CampaignRevision);
            Assert.Equal(450, (int)JObject.Parse(File.ReadAllText(Main))["MinimumReaderMilestone"]);
            var reloaded = Open().Current;
            Assert.False(_open.RecoveredFromBackup);
            Assert.Equal(Sorted(migrated.MerchantTrust), Sorted(reloaded.MerchantTrust));
            Assert.Equal(Sorted(migrated.FactionStanding), Sorted(reloaded.FactionStanding));
        }

        private static void AssertValues(Dictionary<string, int> values, int trader, int piotrek, int wolfman, int theThree)
        {
            Assert.Equal(new[] { ("piotrek", piotrek), ("the_three", theThree), ("trader", trader), ("wolfman", wolfman) }, Sorted(values));
        }

        private static (string, int)[] Sorted(Dictionary<string, int> values)
        {
            return values.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).ToArray();
        }

        private void Edit(Action<JObject> change)
        {
            _open?.Dispose();
            _open = null;
            var json = JObject.Parse(File.ReadAllText(Main));
            change(json);
            File.WriteAllText(Main, json.ToString());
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
