using System;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class JsonCampaignStoreTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-campaign-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());

        private string Main => Path.Combine(_dir, "campaign.json");
        private string Previous => Path.Combine(_dir, "campaign.previous.json");
        private string[] TempFiles => Directory.GetFiles(_dir, "*.tmp");
        private string[] Unsupported => Directory.GetFiles(_dir, "campaign.unsupported.*.bak");
        private JsonCampaignStore _open;

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        // ---- creation and plain writes ----

        [Fact]
        public void FirstLoadCreatesTheStarterCampaign()
        {
            var profile = Open().Current;
            Assert.Equal(1, profile.CampaignRevision);
            Assert.Equal(250, profile.Credits);
            Assert.Equal(new[] { "plank_nails", "bandages", "torch" }, profile.HomeInventory.Hotbar.Slots.Select(s => s.Item.TypeId));
            Assert.Equal("rag", Assert.Single(profile.HomeInventory.PlayerInventory.Slots).Item.TypeId);
            Assert.Equal(_catalog.Balance.StarterStash.Count, profile.HomeInventory.Stash.Slots.Count);
            Assert.Equal(24, profile.HomeInventory.Stash.Capacity);
            Assert.Equal(12, profile.HomeInventory.PlayerInventory.Capacity);
            Assert.Equal(3, profile.HomeInventory.Hotbar.Capacity);
            Assert.Equal(2, profile.SchemaVersion);
            Assert.Equal("wolfman", profile.MerchantState.ActiveMerchantId);
            Assert.Equal(1, profile.Upgrades.WorkbenchLevel);
            Assert.Equal(0, profile.Upgrades.SmugglerStashLevel);
            Assert.All(InventoryOperations.EnumerateItems(profile.HomeInventory), i => Assert.Equal(ItemOrigin.Starter, i.Origin));
            Assert.True(File.Exists(Main));
        }

        [Fact]
        public void EveryWriteBumpsTheRevisionSurvivesReloadAndLeavesNoTempFile()
        {
            var store = Open();
            for (var i = 0; i < 5; i++)
            {
                var revision = store.Current.CampaignRevision;
                Assert.Equal(revision + 1, store.ApplyProfileMutation(AddCredit, revision).CampaignRevision);
                Assert.Empty(TempFiles);
            }
            var reopened = Open();
            Assert.Equal(6, reopened.Current.CampaignRevision);
            Assert.Equal(255, reopened.Current.Credits);
            Assert.False(reopened.RecoveredFromBackup);
            Assert.Equal(5, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Previous)).CampaignRevision);
        }

        [Fact]
        public void ReturnedProfilesAreDetachedFromTheStore()
        {
            var store = Open();
            store.Current.Credits = 999999;
            CampaignProfile leaked = null;
            store.ApplyProfileMutation(p => leaked = p, 1);
            leaked.Credits = 999999;
            store.ApplyProfileMutation(AddCredit, 2);
            Assert.Equal(251, Open().Current.Credits);
        }

        [Fact]
        public void StaleRevisionsAreRejectedAndLeaveTheDiskUntouched()
        {
            var store = Open();
            store.ApplyProfileMutation(AddCredit, 1);
            var before = File.ReadAllBytes(Main);
            var home = store.Current.HomeInventory;

            var conflict = Assert.Throws<RevisionConflictException>(() => store.ApplyProfileMutation(AddCredit, 1));
            Assert.Equal(1, conflict.ExpectedRevision);
            Assert.Equal(2, conflict.ActualRevision);
            Assert.Throws<RevisionConflictException>(() => store.SaveHomeInventory(home, 3));
            Assert.Throws<RevisionConflictException>(() => store.PrepareDeployment(home, "silent_forest", 1, 1));

            Assert.Equal(before, File.ReadAllBytes(Main));
            Assert.Equal(2, store.Current.CampaignRevision);
        }

        [Fact]
        public void AThrowingMutatorChangesNothing()
        {
            var store = Open();
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(_ => null, 1));
            Assert.Throws<FormatException>(() => store.ApplyProfileMutation(_ => throw new FormatException(), 1));
            Assert.Equal(1, Open().Current.CampaignRevision);
        }

        // ---- interrupted writes ----

        [Theory]
        [InlineData(WriteBoundary.BeforeTempWrite, false)]
        [InlineData(WriteBoundary.DuringTempWrite, false)]
        [InlineData(WriteBoundary.AfterTempWrite, false)]
        [InlineData(WriteBoundary.AfterBackupDeleted, false)]
        [InlineData(WriteBoundary.AfterRotate, false)]
        [InlineData(WriteBoundary.AfterCommit, true)]
        public void ACrashAtAnyPointOfAWriteLeavesTheOldOrTheNewRevision(string boundary, bool newRevisionExpected)
        {
            var store = Open();
            store.ApplyProfileMutation(AddCredit, 1);
            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => store.ApplyProfileMutation(AddCredit, 2));

            var recovered = Open();
            Assert.Equal(newRevisionExpected ? 3 : 2, recovered.Current.CampaignRevision);
            Assert.Equal(newRevisionExpected ? 252 : 251, recovered.Current.Credits);
            Assert.Equal(boundary == WriteBoundary.AfterRotate, recovered.RecoveredFromBackup);
            Assert.Empty(TempFiles);

            recovered.ApplyProfileMutation(AddCredit, recovered.Current.CampaignRevision);
            Assert.False(Open().RecoveredFromBackup);
        }

        [Fact]
        public void AFailedWriteIsRolledBackAndCanBeRetried()
        {
            var store = Open();
            store.ApplyProfileMutation(AddCredit, 1);
            using (new FileStream(Main, FileMode.Open, FileAccess.Read, FileShare.Read)) // blocks the rotation
                Assert.ThrowsAny<IOException>(() => store.ApplyProfileMutation(AddCredit, 2));

            Assert.NotEqual(string.Empty, store.LastError);
            Assert.Equal(2, store.Current.CampaignRevision);
            Assert.Empty(TempFiles);
            Assert.Equal(3, store.ApplyProfileMutation(AddCredit, 2).CampaignRevision);
            Assert.Equal(string.Empty, store.LastError);
        }

        // ---- raid life cycle: the six required fault boundaries ----

        [Fact]
        public void Boundary1_CrashAfterPreparedRefundsTheLoadout()
        {
            var original = Fingerprint(Open().Current.HomeInventory);
            var store = Open();
            Prepare(store);
            Assert.Empty(InventoryOperations.EnumerateItems(store.Current.HomeInventory.Hotbar));

            AssertRefunded(original);
        }

        [Fact]
        public void Boundary2_CrashWhileCommittingRaidActiveRefundsTheLoadout()
        {
            var original = Fingerprint(Open().Current.HomeInventory);
            var store = Open();
            var runId = Prepare(store);
            store.FaultInjector = b => b == WriteBoundary.AfterTempWrite; // the world is ready, the commit never lands
            Assert.Throws<SimulatedCrashException>(() => store.CommitRaidActive(runId, store.Current.CampaignRevision));

            AssertRefunded(original);
        }

        [Fact]
        public void Boundary3_CrashDuringTheRaidLosesTheLoadoutAndKeepsTheStash()
        {
            var store = Open();
            var stash = JsonConvert.SerializeObject(store.Current.HomeInventory.Stash);
            StartRaid(store);

            var recovered = Open();
            var profile = recovered.RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(RunOutcomeKind.Abandoned, report.Outcome);
            Assert.Equal(1, profile.TotalAbandons);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(stash, JsonConvert.SerializeObject(profile.HomeInventory.Stash));
            Assert.Empty(InventoryOperations.EnumerateItems(profile.HomeInventory.ToLoadout()));
            AssertNothingLeftToRecover();
        }

        [Fact]
        public void Boundary4_CrashAfterCaptureCompletesTheExtractionOnce()
        {
            var store = Open();
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.Extracted, Haul(store));

            var profile = Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(RunOutcomeKind.Extracted, report.Outcome);
            Assert.Equal(1, profile.TotalExtractions);
            Assert.Equal(1, profile.Standing);
            Assert.Equal(1, Count(profile, "toolbox"));
            Assert.Equal(1, Count(profile, "plank_nails"));
            AssertNothingLeftToRecover();
            Assert.Equal(1, Count(Open().Current, "toolbox"));
        }

        [Fact]
        public void Boundary5_CrashAfterSettlementNeverSettlesTwice()
        {
            var store = Open();
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.Extracted, Haul(store));
            store.FaultInjector = b => b == WriteBoundary.AfterCommit;
            Assert.Throws<SimulatedCrashException>(() => store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _));

            var recovered = Open();
            recovered.RecoverInterruptedRun(_catalog, out var report);
            Assert.Null(report);
            var profile = recovered.CommitSettlement(runId, _catalog, 1, out var retried);
            Assert.Equal(RunOutcomeKind.Extracted, retried.Outcome);
            Assert.Equal(1, profile.TotalExtractions);
            Assert.Equal(1, profile.Standing);
            Assert.Equal(1, Count(profile, "toolbox"));
        }

        [Fact]
        public void Boundary5b_ALeftoverCommittedLedgerIsClearedWithoutSettlingAgain()
        {
            var store = Open();
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.KilledInAction, null);
            store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _);
            store.ApplyProfileMutation(p =>
            {
                p.ActiveRun = new ActiveRunLedger { RunId = runId, Status = RunLedgerStatus.Committed, CapturedOutcome = RunOutcomeKind.KilledInAction };
                return p;
            }, store.Current.CampaignRevision);

            var profile = Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(1, profile.TotalDeaths);
            Assert.Equal(runId, report.RunId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{ \"SchemaVersion\": 1, \"CampaignRevision\": 9, \"Credits\": ")]
        [InlineData("{ \"SchemaVersion\": 99, \"CampaignRevision\": 9 }")]
        [InlineData("{}")]
        public void Boundary6_ADamagedCampaignIsRestoredFromTheBackup(string damaged)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Main, damaged);

            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Equal(1, store.Current.CampaignRevision);
            Assert.Equal(250, store.Current.Credits);
            Assert.Equal(damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "campaign.corrupt-*.json"))));

            // The next write must not replace the good backup with the damaged file.
            store.ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Main, "damaged again");
            Assert.Equal(1, Open().Current.CampaignRevision);
        }

        [Fact]
        public void WhenBothFilesAreDamagedLoadingFailsAndTouchesNeither()
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Main, "bad main");
            File.WriteAllText(Previous, "bad previous");
            _open.Dispose();
            var store = _open = new JsonCampaignStore(_dir);
            Assert.Throws<InvalidDataException>(() => store.LoadOrCreate(_catalog));
            Assert.NotEqual(string.Empty, store.LastError);
            Assert.Equal("bad main", File.ReadAllText(Main));
            Assert.Equal("bad previous", File.ReadAllText(Previous));
        }

        // ---- newer schema and backup detail ----

        [Theory]
        [InlineData("{ \"SchemaVersion\": 99, \"CampaignRevision\": 9 }")]
        [InlineData("{ \"SchemaVersion\": 99, \"HomeInventory\": \"changed shape\" }")]
        public void ANewerCampaignIsKeptWhenTheBackupIsRestored(string newer)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Main, newer);

            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            for (var i = 0; i < 3; i++)
                store.ApplyProfileMutation(AddCredit, store.Current.CampaignRevision);
            Assert.Equal(newer, File.ReadAllText(Assert.Single(Unsupported)));
        }

        [Fact]
        public void ANewerCampaignWithoutABackupIsKeptAndLoadingFails()
        {
            const string newer = "{ \"SchemaVersion\": 3, \"CampaignRevision\": 9 }";
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Main, newer);

            Assert.Throws<InvalidDataException>(() => Open());
            Assert.Throws<InvalidDataException>(() => Open()); // trying again does not pile up copies
            Assert.Equal(newer, File.ReadAllText(Main));
            Assert.Equal(newer, File.ReadAllText(Assert.Single(Unsupported)));
        }

        [Fact]
        public void ANewerBackupIsKeptBeforeItIsRotatedAway()
        {
            const string newer = "{ \"SchemaVersion\": 3 }";
            Open().ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Previous, newer);
            var store = Open();
            Assert.False(store.RecoveredFromBackup);
            store.ApplyProfileMutation(AddCredit, 2);
            Assert.Equal(newer, File.ReadAllText(Assert.Single(Unsupported)));
        }

        [Fact]
        public void BackupRecoveryDetailNamesTheRunThatWasRolledBack()
        {
            var store = Open();
            Assert.Equal(string.Empty, store.BackupRecoveryDetail);
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.Extracted, Haul(store));
            var text = File.ReadAllText(Main);
            File.WriteAllText(Main, text.Replace("\"CampaignRevision\": 4", "\"CampaignRevision\": 0"));

            var recovered = Open();
            Assert.True(recovered.RecoveredFromBackup);
            Assert.Contains("could not be used (invalid revision 0)", recovered.BackupRecoveryDetail);
            Assert.Contains($"held run '{runId}' as OutcomeCaptured", recovered.BackupRecoveryDetail);
            Assert.Contains($"holds run '{runId}' as Active", recovered.BackupRecoveryDetail);
            Assert.Equal(string.Empty, Open().BackupRecoveryDetail);
        }

        // ---- lock ----

        [Fact]
        public void ASecondStoreIsRejectedUntilTheFirstIsDisposed()
        {
            var first = Open();
            using (var second = new JsonCampaignStore(_dir))
            {
                var error = Assert.Throws<IOException>(() => second.LoadOrCreate(_catalog));
                Assert.Contains("locked", error.Message);
                Assert.Null(second.Current);

                first.ApplyProfileMutation(AddCredit, 1); // the owner is not disturbed
                first.LoadOrCreate(_catalog);             // and may load again
                first.Dispose();
                Assert.Equal(251, second.LoadOrCreate(_catalog).Credits);
            }
            Assert.Throws<ObjectDisposedException>(() => first.ApplyProfileMutation(AddCredit, 2));
            Assert.Throws<ObjectDisposedException>(() => first.LoadOrCreate(_catalog));
            Assert.Equal(2, Open().Current.CampaignRevision);
        }

        // ---- settlement rules ----

        [Fact]
        public void SavingAHomeWithoutKitItemsForgetsTheKit()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Credits = 0;
                p.HomeInventory = new HomeInventorySnapshot();
                return RecoveryKitPolicy.IssueKit(p, _catalog);
            }, 1);
            Assert.NotEqual(string.Empty, store.SaveHomeInventory(store.Current.HomeInventory, 2).ActiveRecoveryKitId);
            Assert.Equal(string.Empty, store.SaveHomeInventory(new HomeInventorySnapshot(), 3).ActiveRecoveryKitId);
        }

        [Fact]
        public void SettlingTwiceDuplicatesNeitherLootNorStanding()
        {
            var store = Open();
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.Extracted, Haul(store));
            var revision = store.Current.CampaignRevision;
            store.CommitSettlement(runId, _catalog, revision, out var first);
            var again = store.CommitSettlement(runId, _catalog, revision, out var second);

            Assert.Equal(revision + 1, again.CampaignRevision);
            Assert.Equal(1, again.Standing);
            Assert.Equal(1, Count(again, "toolbox"));
            Assert.Single(again.CompletedRuns);
            Assert.Equal(first.EstimatedHaulValue, second.EstimatedHaulValue);
        }

        [Fact]
        public void ACapturedOutcomeIsFinal()
        {
            var store = Open();
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.KilledInAction, null);
            var revision = store.Current.CampaignRevision;
            Assert.Throws<InvalidRunTransitionException>(() => Capture(store, runId, RunOutcomeKind.Extracted, new LoadoutSnapshot()));
            Capture(store, runId, RunOutcomeKind.KilledInAction, null);
            Assert.Equal(revision, store.Current.CampaignRevision);
        }

        [Fact]
        public void RunStepsOutOfOrderAreRejected()
        {
            var store = Open();
            var home = store.Current.HomeInventory;
            Assert.Throws<InvalidRunTransitionException>(() => store.CommitRaidActive("nope", 1));
            var runId = Prepare(store);
            var revision = store.Current.CampaignRevision;
            Assert.Throws<InvalidRunTransitionException>(() => Capture(store, runId, RunOutcomeKind.Extracted, new LoadoutSnapshot()));
            Assert.Throws<InvalidRunTransitionException>(() => store.CommitSettlement(runId, _catalog, revision, out _));
            Assert.Throws<InvalidRunTransitionException>(() => store.PrepareDeployment(home, "silent_forest", 1, revision));
            // Saving the pre-raid inventory again would duplicate the deployed gear.
            Assert.Throws<InvalidRunTransitionException>(() => store.SaveHomeInventory(home, revision));
            Assert.Equal(revision, Open().Current.CampaignRevision);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // the loadout could not be applied after the raid was already marked active
        public void AFailedDeploymentCanBeRefundedWithoutRestarting(bool alreadyActive)
        {
            var store = Open();
            var original = Fingerprint(store.Current.HomeInventory);
            var runId = alreadyActive ? StartRaid(store) : Prepare(store);
            Capture(store, runId, RunOutcomeKind.Refunded, null);
            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            Assert.Equal(RunOutcomeKind.Refunded, report.Outcome);
            Assert.Equal(original, Fingerprint(profile.HomeInventory));
        }

        [Fact]
        public void IssuedKitsAreReclaimedThroughTheWholeRaidLoop()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Credits = 0;
                p.HomeInventory = new HomeInventorySnapshot();
                return RecoveryKitPolicy.IssueKit(p, _catalog);
            }, 1);
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.Extracted, Haul(store));
            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            Assert.Equal(3, report.ReclaimedIssuedCount);
            Assert.Equal("toolbox", Assert.Single(InventoryOperations.EnumerateItems(profile.HomeInventory)).TypeId);
            Assert.Equal(string.Empty, profile.ActiveRecoveryKitId);
        }

        // ---- helpers ----

        /// <summary>Restarts the game: the previous store loses its lock, as it would when its process ends.</summary>
        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            var store = _open = new JsonCampaignStore(_dir);
            store.LoadOrCreate(_catalog);
            return store;
        }

        private static string Prepare(JsonCampaignStore store)
        {
            return store.PrepareDeployment(store.Current.HomeInventory, "silent_forest", 42, store.Current.CampaignRevision).ActiveRun.RunId;
        }

        private static string StartRaid(JsonCampaignStore store)
        {
            var runId = Prepare(store);
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            return runId;
        }

        private static void Capture(JsonCampaignStore store, string runId, RunOutcomeKind outcome, LoadoutSnapshot survivors)
        {
            store.CaptureOutcome(runId, outcome, survivors, 100f, false, false, "North radio", string.Empty, store.Current.CampaignRevision);
        }

        /// <summary>Everything that was deployed, plus a toolbox found on the way.</summary>
        private LoadoutSnapshot Haul(JsonCampaignStore store)
        {
            var loadout = store.Current.ActiveRun.DeployedLoadout.Clone();
            InventoryOperations.AddItem(loadout.PlayerInventory, new SerializedItem { TypeId = "toolbox", Origin = ItemOrigin.FoundInRaid }, _catalog);
            return loadout;
        }

        private void AssertRefunded(string original)
        {
            var profile = Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(RunOutcomeKind.Refunded, report.Outcome);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(original, Fingerprint(profile.HomeInventory));
            Assert.Equal(0, profile.TotalAbandons + profile.TotalDeaths);
            AssertNothingLeftToRecover();
        }

        private void AssertNothingLeftToRecover()
        {
            var store = Open();
            var revision = store.Current.CampaignRevision;
            store.RecoverInterruptedRun(_catalog, out var report);
            Assert.Null(report);
            Assert.Equal(revision, store.Current.CampaignRevision);
        }

        private static string Fingerprint(HomeInventorySnapshot home) => JsonConvert.SerializeObject(home);

        private static int Count(CampaignProfile profile, string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(profile.HomeInventory), typeId);
        }

        private static CampaignProfile AddCredit(CampaignProfile profile)
        {
            profile.Credits++;
            return profile;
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
