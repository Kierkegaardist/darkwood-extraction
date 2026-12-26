using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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
            Assert.Equal(400, profile.Credits);
            Assert.Equal(new[] { "plank_nails", "bandages", "torch" }, profile.HomeInventory.Hotbar.Slots.Select(s => s.Item.TypeId));
            Assert.Equal("rag", Assert.Single(profile.HomeInventory.PlayerInventory.Slots).Item.TypeId);
            Assert.Equal(_catalog.Balance.StarterStash.Count, profile.HomeInventory.Stash.Slots.Count);
            Assert.Equal(24, profile.HomeInventory.Stash.Capacity);
            Assert.Equal(12, profile.HomeInventory.PlayerInventory.Capacity);
            Assert.Equal(3, profile.HomeInventory.Hotbar.Capacity);
            Assert.Equal(4, profile.SchemaVersion);
            Assert.Equal(1, profile.SecurePouch.Capacity);
            Assert.Empty(profile.SecurePouch.Slots);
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
            Assert.Equal(405, reopened.Current.Credits);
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
            Assert.Equal(401, Open().Current.Credits);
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
            Assert.Equal(newRevisionExpected ? 402 : 401, recovered.Current.Credits);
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
            // Only an older version could leave this behind, so it has to be put into the file directly.
            ReplaceInMain("ActiveRun", JObject.FromObject(new ActiveRunLedger { RunId = runId, Status = RunLedgerStatus.Committed, CapturedOutcome = RunOutcomeKind.KilledInAction }));

            var profile = Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(1, profile.TotalDeaths);
            Assert.Equal(runId, report.RunId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{ \"SchemaVersion\": 1, \"CampaignRevision\": 9, \"Credits\": ")]
        [InlineData("{}")]
        public void Boundary6_ADamagedCampaignIsRestoredFromTheBackup(string damaged)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            File.WriteAllText(Main, damaged);

            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Equal(1, store.Current.CampaignRevision);
            Assert.Equal(400, store.Current.Credits);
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
        [InlineData("{ \"SchemaVersion\": 5, \"HomeInventory\": \"changed shape\" }")]
        [InlineData("{ \"SchemaVersion\": 99, \"HomeInventory\": \"changed shape\" }")]
        public void ANewerCampaignIsNeverReplacedByAnOlderBackup(string newer)
        {
            Open().ApplyProfileMutation(AddCredit, 1);
            var backup = File.ReadAllBytes(Previous);
            File.WriteAllText(Main, newer);

            for (var i = 0; i < 2; i++)
            {
                var error = Assert.Throws<InvalidDataException>(() => Open());
                Assert.Contains("newer version of the mod", error.Message);
                Assert.Equal(error.Message, _open.LastError);
                Assert.False(_open.RecoveredFromBackup);
            }
            Assert.Equal(newer, File.ReadAllText(Main));
            Assert.Equal(backup, File.ReadAllBytes(Previous));
            Assert.Equal(newer, File.ReadAllText(Assert.Single(Unsupported)));
        }

        [Fact]
        public void ANewerCampaignWithoutABackupIsKeptAndLoadingFails()
        {
            const string newer = "{ \"SchemaVersion\": 5, \"CampaignRevision\": 9 }";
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
            const string newer = "{ \"SchemaVersion\": 5 }";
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
            Assert.Contains($"holds run '{runId}' as OutcomeCaptured (Extracted)", recovered.BackupRecoveryDetail); // mirrored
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
                Assert.Equal(401, second.LoadOrCreate(_catalog).Credits);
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

        [Fact]
        public void AFailedDeploymentCanBeRefundedWithoutRestartingUntilTheRaidIsActive()
        {
            var store = Open();
            var original = Fingerprint(store.Current.HomeInventory);
            var runId = Prepare(store);
            Capture(store, runId, RunOutcomeKind.Refunded, null);
            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            Assert.Equal(RunOutcomeKind.Refunded, report.Outcome);
            Assert.Equal(original, Fingerprint(profile.HomeInventory));

            runId = StartRaid(store);
            Assert.Throws<InvalidRunTransitionException>(() => Capture(store, runId, RunOutcomeKind.Refunded, null));
            Assert.Equal(RunLedgerStatus.Active, Open().Current.ActiveRun.Status);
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

        // ---- schema 3 files ----

        [Theory]
        [InlineData("SecurePouch", null)]
        [InlineData("SecurePouch", "null")]
        [InlineData("SecurePouch", "[]")]
        [InlineData("ActiveRun.DeployedSecurePouch", null)]
        [InlineData("ActiveRun.DeployedSecurePouch", "null")]
        [InlineData("ActiveRun.SecurePouchFloor", null)]
        [InlineData("ActiveRun.SecurePouchFloor", "null")]
        [InlineData("SchemaVersion", null)]
        public void AFileThatLostItsPouchIsUnreadableRatherThanEmpty(string path, string replacement)
        {
            StartRaid(Open());
            var intact = File.ReadAllText(Previous);
            var json = JObject.Parse(File.ReadAllText(Main));
            var property = (JProperty)json.SelectToken(path).Parent;
            if (replacement == null)
                property.Remove();
            else
                property.Value = JToken.Parse(replacement);
            File.WriteAllText(Main, json.ToString());

            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Contains("could not be used", store.BackupRecoveryDetail);
            Assert.Equal(JsonConvert.DeserializeObject<CampaignProfile>(intact).CampaignRevision, store.Current.CampaignRevision);
        }

        public static IEnumerable<object[]> MalformedPouches()
        {
            const string item = "{\"Index\":0,\"Item\":{\"TypeId\":\"rag\",\"InstanceId\":\"x\",\"Amount\":1}}";
            var malformed = new[]
            {
                "{}", "{\"Capacity\":1}", "{\"Capacity\":1,\"Slots\":null}", "{\"Capacity\":1,\"Slots\":{}}",
                "{\"Slots\":[]}", "{\"Capacity\":0,\"Slots\":[]}", "{\"Capacity\":-1,\"Slots\":[]}", "{\"Capacity\":1.5,\"Slots\":[]}",
                "{\"Capacity\":\"1\",\"Slots\":[]}", "{\"Capacity\":null,\"Slots\":[]}", "{\"Capacity\":99999999999999999999,\"Slots\":[]}",
                "{\"Capacity\":1,\"Slots\":[null]}", "{\"Capacity\":1,\"Slots\":[3]}",
                Slot(item.Replace("\"Index\":0,", "")), Slot(item.Replace("\"Index\":0", "\"Index\":-1")), Slot(item.Replace("\"Index\":0", "\"Index\":\"0\"")),
                Slot("{\"Index\":0,\"Item\":{}}"), Slot("{\"Index\":0,\"Item\":[]}"), Slot("{\"Index\":0,\"Item\":\"rag\"}"),
                Slot("{\"Index\":0}"), Slot("{\"Index\":0,\"Item\":null}"),
                "{\"Capacity\":1,\"Slots\":[{\"Index\":1,\"Item\":{\"TypeId\":\"rag\",\"InstanceId\":\"x\",\"Amount\":1}}]}",
                "{\"Capacity\":2,\"Slots\":[{\"Index\":0,\"Item\":{\"TypeId\":\"rag\",\"InstanceId\":\"x\",\"Amount\":1}},{\"Index\":0,\"Item\":{\"TypeId\":\"tape\",\"InstanceId\":\"y\",\"Amount\":1}}]}",
                "{\"Capacity\":2,\"Slots\":[{\"Index\":0,\"Item\":{\"TypeId\":\"rag\",\"InstanceId\":\"dup\",\"Amount\":1}},{\"Index\":1,\"Item\":{\"TypeId\":\"tape\",\"InstanceId\":\"dup\",\"Amount\":1}}]}",
                Slot(item.Replace("\"TypeId\":\"rag\",", "")), Slot(item.Replace("\"rag\"", "\"\"")), Slot(item.Replace("\"rag\"", "null")),
                Slot(item.Replace("\"InstanceId\":\"x\",", "")), Slot(item.Replace("\"x\"", "\"\"")), Slot(item.Replace("\"x\"", "7")),
                Slot(item.Replace(",\"Amount\":1", "")), Slot(item.Replace("\"Amount\":1", "\"Amount\":0")), Slot(item.Replace("\"Amount\":1", "\"Amount\":-2")),
                Slot(item.Replace("\"Amount\":1", "\"Amount\":1.0"))
            };
            return from path in new[] { "SecurePouch", "ActiveRun.DeployedSecurePouch", "ActiveRun.SecurePouchFloor", "ActiveRun.CapturedSecurePouch" }
                   from json in malformed
                   select new object[] { path, json };

            string Slot(string slot) => "{\"Capacity\":1,\"Slots\":[" + slot + "]}";
        }

        [Theory]
        [MemberData(nameof(MalformedPouches))]
        public void AMalformedPouchIsRejectedAndNeverReplacesTheBackup(string path, string malformed)
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            if (path.EndsWith("CapturedSecurePouch"))
                CapturePouch(store, runId, RunOutcomeKind.KilledInAction, store.Current.ActiveRun.DeployedSecurePouch.Slots[0].Item);
            var expected = JsonConvert.SerializeObject(store.Current.ActiveRun);
            var healthy = File.ReadAllBytes(Previous);
            var damaged = ReplaceInMain(path, JToken.Parse(malformed));

            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Equal(healthy, File.ReadAllBytes(Previous));
            Assert.Equal(damaged, File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "campaign.corrupt-*.json"))));
            Assert.Equal(expected, JsonConvert.SerializeObject(store.Current.ActiveRun));
            Assert.Contains(key, expected);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AFloorSlotWhoseItemVanishedNeverOverwritesTheHealthyBackup(bool explicitNull)
        {
            var store = OpenWithPouch(out var key);
            StartRaid(store);
            var healthy = File.ReadAllBytes(Previous);
            var json = JObject.Parse(File.ReadAllText(Main));
            var slot = (JObject)json.SelectToken("ActiveRun.SecurePouchFloor.Slots[0]");
            if (explicitNull)
                slot["Item"] = JValue.CreateNull();
            else
                slot.Remove("Item");
            File.WriteAllText(Main, json.ToString());

            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Contains("secure pouch floor has an invalid item", store.BackupRecoveryDetail);
            Assert.Equal(healthy, File.ReadAllBytes(Previous));
            Assert.Equal(key, Assert.Single(store.Current.ActiveRun.SecurePouchFloor.Slots).Item.InstanceId);
        }

        [Fact]
        public void ACapturedOutcomeNeedsItsPouchPropertyButItMayBeNull()
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            Capture(store, runId, RunOutcomeKind.KilledInAction, null);
            Assert.False(Open().RecoveredFromBackup);
            Assert.Null(_open.Current.ActiveRun.CapturedSecurePouch);

            var healthy = File.ReadAllBytes(Previous);
            ReplaceInMain("ActiveRun.CapturedSecurePouch", null);
            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Contains("captured secure pouch is missing", store.BackupRecoveryDetail);
            Assert.Equal(healthy, File.ReadAllBytes(Previous));
            Assert.Equal(key, Assert.Single(store.RecoverInterruptedRun(_catalog, out _).SecurePouch.Slots).Item.InstanceId);
        }

        [Fact]
        public void ARunThatIsNotCapturedYetNeedsNoCapturedPouch()
        {
            StartRaid(Open());
            ReplaceInMain("ActiveRun.CapturedSecurePouch", null);
            Assert.False(Open().RecoveredFromBackup);
        }

        [Fact]
        public void AMalformedBackupIsReplacedByAHealthyCampaign()
        {
            var store = OpenWithPouch(out _);
            StartRaid(store);
            var json = JObject.Parse(File.ReadAllText(Previous));
            json["ActiveRun"]["SecurePouchFloor"] = new JObject();
            File.WriteAllText(Previous, json.ToString());
            store = Open();
            Assert.False(store.RecoveredFromBackup);
            AssertFilesMatch(store.Current.CampaignRevision);
        }

        // ---- secure pouch at home ----

        [Fact]
        public void ATransferMovesTheStackInOneWrite()
        {
            var store = Open();
            var writes = 0;
            store.FaultInjector = b => { if (b == WriteBoundary.BeforeTempWrite) writes++; return false; };
            var tape = store.Current.HomeInventory.Stash.Slots[0].Item;
            Deposit(store, tape.InstanceId);
            Assert.Equal((1, 2L), (writes, store.Current.CampaignRevision));
            var profile = Open().Current;
            Assert.Equal(JsonConvert.SerializeObject(tape), JsonConvert.SerializeObject(Assert.Single(profile.SecurePouch.Slots).Item));
            Assert.Null(InventoryOperations.FindByInstanceId(profile.HomeInventory, tape.InstanceId));
        }

        [Fact]
        public void EveryCrashDuringATransferLeavesTheItemInExactlyOnePlace()
        {
            foreach (var boundary in WriteBoundary.All)
            {
                var store = Open();
                var id = InventoryOperations.EnumerateItems(store.Current.HomeInventory.Stash).First().InstanceId;
                store.FaultInjector = b => b == boundary;
                Assert.Throws<SimulatedCrashException>(() => Deposit(store, id));
                var profile = Open().Current;
                Assert.Single(InventoryOperations.EnumerateOwned(profile), i => i.InstanceId == id);
                Assert.Equal(boundary == WriteBoundary.AfterCommit, profile.SecurePouch.Slots.Count == 1);
            }
        }

        [Fact]
        public void InvalidTransfersChangeNothing()
        {
            var store = Open();
            var home = store.Current.HomeInventory;
            var stash = home.Stash.Slots.Select(s => s.Item).ToList();
            Assert.Same(store.Current, store.TransferHomeAndSecurePouch(home, (h, p) => { h.Stash.Slots.Clear(); return false; }, 1));
            Rejected((h, p) => Put(p, 0, stash[0].Clone()));                                      // copied, not moved
            Rejected((h, p) => { h.Stash.Slots.Clear(); Put(p, 0, stash[0].Clone()); Put(p, 1, stash[1].Clone()); }); // two stacks, one slot
            Rejected((h, p) => { h.Stash.Slots.Clear(); var i = stash[1].Clone(); i.Amount++; Put(p, 0, i); });       // merged
            Rejected((h, p) => Put(p, 0, new SerializedItem { InstanceId = "", TypeId = "rag" }));
            Assert.Throws<RevisionConflictException>(() => store.TransferHomeAndSecurePouch(home, (h, p) => true, 9));
            Assert.Equal(1, Open().Current.CampaignRevision);

            store = Open();
            Prepare(store);
            Assert.Throws<InvalidRunTransitionException>(() => store.TransferHomeAndSecurePouch(home, (h, p) => true, 2));

            void Rejected(Action<HomeInventorySnapshot, SerializedInventory> change)
            {
                Assert.Throws<InvalidOperationException>(() => store.TransferHomeAndSecurePouch(home, (h, p) => { change(h, p); return true; }, 1));
            }
        }

        [Theory]
        [InlineData("deleted", "lose")]
        [InlineData("deleted from the pouch", "lose")]
        [InlineData("emptied", "lose")]
        [InlineData("conjured", "create")]
        [InlineData("new id", "lose")]
        [InlineData("amount", "change")]
        [InlineData("amount at home", "change")]
        [InlineData("type", "change")]
        [InlineData("origin", "change")]
        [InlineData("kit", "change")]
        [InlineData("merged", "lose")]
        [InlineData("copied", "two places")]
        [InlineData("copied from the overflow", "two places")]
        [InlineData("no id", "no instance id")]
        public void ATransferMustConserveEveryItem(string violation, string message)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Upgrades.SecureCaseLevel = 1;
                Put(p.SecurePouch, 0, new SerializedItem { InstanceId = "pouched", TypeId = "pills", Amount = 2 });
                Put(p.HomeInventory.Stash, 20, new SerializedItem { InstanceId = "moved", TypeId = "rag", Amount = 2 });
                Put(p.HomeInventory.Stash, 21, new SerializedItem { InstanceId = "other", TypeId = "rag", Amount = 2 });
                p.OverflowItems.Add(new SerializedItem { InstanceId = "waiting", TypeId = "rag" });
                return p;
            }, 1);

            var error = Assert.Throws<InvalidOperationException>(() => store.TransferHomeAndSecurePouch(store.Current.HomeInventory, (h, p) =>
            {
                var item = h.Stash.Slots.Single(s => s.Index == 20).Item;
                var other = h.Stash.Slots.Single(s => s.Index == 21).Item;
                Put(h.Stash, 20, null);
                Put(p, 1, item); // a valid transfer up to here
                switch (violation)
                {
                    case "deleted": Put(p, 1, null); break;
                    case "deleted from the pouch": Put(p, 0, null); break;
                    case "emptied": item.Amount = 0; break;
                    case "conjured": Put(h.Stash, 20, new SerializedItem { TypeId = "rag" }); break;
                    case "new id": item.InstanceId = "changed"; break;
                    case "amount": item.Amount++; break;
                    case "amount at home": other.Amount--; break;
                    case "type": item.TypeId = "pills"; break;
                    case "origin": item.Origin = ItemOrigin.FoundInRaid; break;
                    case "kit": item.IssuedKitId = "kit"; break;
                    case "merged": item.Amount += other.Amount; Put(h.Stash, 21, null); break;
                    case "copied": Put(h.Stash, 20, item.Clone()); break;
                    case "copied from the overflow": item.InstanceId = "waiting"; break;
                    case "no id": item.InstanceId = null; break;
                }
                return true;
            }, 2));
            // A stack merged into another one is reported by whichever of the two is found first.
            if (violation == "merged")
                Assert.Matches("lose|change", error.Message);
            else
                Assert.Contains(message, error.Message);
            Assert.Equal(2, Open().Current.CampaignRevision);
            Assert.Equal("pouched", Assert.Single(_open.Current.SecurePouch.Slots).Item.InstanceId);
        }

        [Theory]
        [InlineData("plank_nails", ItemOrigin.Standard, "")]
        [InlineData("torch", ItemOrigin.Standard, "")]
        [InlineData("weapon_pistol_02_semi", ItemOrigin.Standard, "")]
        [InlineData("no_such_item", ItemOrigin.Standard, "")]
        [InlineData("bandages", ItemOrigin.IssuedRecovery, "kit")]
        [InlineData("bandages", ItemOrigin.Standard, "kit")]
        public void IneligibleItemsCannotBeTransferredIntoThePouch(string typeId, ItemOrigin origin, string kit)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                Put(p.HomeInventory.Stash, 20, new SerializedItem { InstanceId = "bad", TypeId = typeId, Origin = origin, IssuedKitId = kit });
                return p;
            }, 1);
            var error = Assert.Throws<InvalidOperationException>(() => Deposit(store, "bad"));
            Assert.Contains("may not be in the secure pouch", error.Message);
            Assert.Empty(Open().Current.SecurePouch.Slots);
            Assert.NotNull(InventoryOperations.FindByInstanceId(_open.Current.HomeInventory, "bad"));
        }

        [Fact]
        public void SavingTheHomeNeverTouchesThePouchOrReusesItsIds()
        {
            var store = Open();
            var stale = store.Current.HomeInventory; // still holds the item under its old id
            var id = stale.Stash.Slots[0].Item.InstanceId;
            Deposit(store, id);
            store.SaveHomeInventory(stale, store.Current.CampaignRevision);
            Assert.Equal(id, Assert.Single(store.Current.SecurePouch.Slots).Item.InstanceId);
            var ids = InventoryOperations.EnumerateOwned(store.Current).Select(i => i.InstanceId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        // ---- secure pouch in a raid ----

        [Fact]
        public void DeploymentMovesThePouchIntoTheLedger()
        {
            var store = OpenWithPouch(out var key);
            Prepare(store);
            var profile = Open().Current;
            Assert.Empty(profile.SecurePouch.Slots);
            Assert.Equal(key, Assert.Single(profile.ActiveRun.DeployedSecurePouch.Slots).Item.InstanceId);
            Assert.Equal(key, Assert.Single(profile.ActiveRun.SecurePouchFloor.Slots).Item.InstanceId);
            Assert.Null(profile.ActiveRun.CapturedSecurePouch);
            Assert.Equal(key, Assert.Single(_open.RecoverInterruptedRun(_catalog, out _).SecurePouch.Slots).Item.InstanceId);
        }

        public static IEnumerable<object[]> MirrorSteps()
        {
            return from step in new[] { "activate", "burn", "capture" } from boundary in WriteBoundary.Mirror select new object[] { step, boundary };
        }

        [Theory]
        [InlineData("activate")]
        [InlineData("burn")]
        [InlineData("capture")]
        public void LosingTheMainFileRightAfterAnIrreversibleStepDoesNotUndoIt(string step)
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, step, key);
            Do(store, step, runId, key);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            Assert.Empty(TempFiles);
            var revision = store.Current.CampaignRevision;

            File.WriteAllText(Main, "damaged");
            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Equal(revision, store.Current.CampaignRevision);
            AssertDone(store, step);
        }

        [Theory]
        [MemberData(nameof(MirrorSteps))]
        public void AnIncompleteMirrorIsFinishedByARetryWithoutASecondRevision(string step, string boundary)
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, step, key);
            var before = store.Current.CampaignRevision;
            store.FaultInjector = b => b == boundary;
            if (step == "burn")
            {
                var failed = store.BurnSecurePouchFloor(runId, key, before);
                Assert.Equal((false, false, true, before + 1), (failed.Success, failed.MirrorSynced, failed.WasInFloor, failed.NewCampaignRevision));
                failed = store.BurnSecurePouchFloor(runId, key, before); // still failing
                Assert.Equal((false, false, false, before + 1), (failed.Success, failed.MirrorSynced, failed.WasInFloor, failed.NewCampaignRevision));
            }
            else
                Assert.Throws<SimulatedCrashException>(() => Do(store, step, runId, key));
            Assert.True(store.Current.ActiveRun.CheckpointMirrorPending);
            AssertDone(store, step);

            store.FaultInjector = null;
            Do(store, step, runId, key, before); // the retry carries the old revision
            Assert.Equal(before + 1, store.Current.CampaignRevision);
            Assert.False(store.Current.ActiveRun.CheckpointMirrorPending);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            Assert.Empty(TempFiles);
            File.WriteAllText(Main, "damaged");
            AssertDone(Open(), step);
        }

        [Theory]
        [MemberData(nameof(MirrorSteps))]
        public void AMirrorInterruptedByACrashIsFinishedByTheNextLoad(string step, string boundary)
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, step, key);
            var before = store.Current.CampaignRevision;
            store.FaultInjector = b => b == boundary;
            try { Do(store, step, runId, key); } catch (SimulatedCrashException) { }
            Open();
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            File.WriteAllText(Main, "damaged");
            store = Open();
            Assert.Equal(before + 1, store.Current.CampaignRevision);
            AssertDone(store, step);
        }

        [Theory]
        [InlineData("activate")]
        [InlineData("burn")]
        [InlineData("capture")]
        public void ABlockedBackupFileLeavesTheMirrorPendingUntilItIsRetried(string step)
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, step, key);
            var before = store.Current.CampaignRevision;
            FileStream block = null;
            // Opened after the rotation, so only the mirror is in its way.
            store.FaultInjector = b =>
            {
                if (b == WriteBoundary.BeforeBackupMirror && block == null)
                    block = new FileStream(Previous, FileMode.Open, FileAccess.Read, FileShare.Read);
                return false;
            };
            using (new Closer(() => block?.Dispose()))
            {
                if (step == "burn")
                    Assert.False(store.BurnSecurePouchFloor(runId, key, before).Success);
                else
                    Do(store, step, runId, key); // the step itself is safe on disk, so this is not an error
                Assert.True(store.Current.ActiveRun.CheckpointMirrorPending);
                Assert.NotEmpty(store.LastError);
                Assert.ThrowsAny<Exception>(() => store.RetryPendingCheckpointMirror());
                // Nothing may be used up while the backup is behind, not even something that was never in the floor.
                if (step == "activate")
                    Assert.False(store.BurnSecurePouchFloor(runId, "raid-find", 0).Success);
            }
            Assert.False(store.RetryPendingCheckpointMirror().ActiveRun.CheckpointMirrorPending);
            Assert.Equal(before + 1, store.Current.CampaignRevision);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            Assert.Same(store.Current, store.RetryPendingCheckpointMirror());
        }

        [Fact]
        public void TheMirrorComesFromMemoryAndNeverSpreadsADamagedMainFile()
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, "burn", key);
            store.FaultInjector = b => b == WriteBoundary.BeforeBackupMirror;
            Assert.False(store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision).Success);
            store.FaultInjector = null;
            File.WriteAllText(Main, "damaged");
            var revision = store.Current.CampaignRevision;
            Assert.True(store.BurnSecurePouchFloor(runId, key, 0).Success);
            AssertFilesMatch(revision);
            AssertDone(Open(), "burn");
            Assert.False(_open.RecoveredFromBackup);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public void AnyBurnRepairsWhicheverFileIsLostOrDamaged(bool main, bool deleted)
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            var revision = store.Current.CampaignRevision;
            foreach (var id in new[] { "raid-find", key, key }) // not in the floor, in it, and burned before
            {
                if (deleted)
                    File.Delete(main ? Main : Previous);
                else
                    File.WriteAllText(main ? Main : Previous, "damaged");
                var burn = store.BurnSecurePouchFloor(runId, id, store.Current.CampaignRevision);
                Assert.True(burn.Success && burn.MirrorSynced);
                AssertFilesMatch(burn.NewCampaignRevision);
            }
            Assert.Equal(revision + 1, store.Current.CampaignRevision);
            Assert.Empty(TempFiles);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ABurnNeverClaimsSuccessWhileAFileCannotBeRepaired(bool main)
        {
            var store = OpenWithPouch(out _);
            var runId = StartRaid(store);
            var revision = store.Current.CampaignRevision;
            File.WriteAllText(main ? Main : Previous, "damaged");
            using (new FileStream(main ? Main : Previous, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var refused = store.BurnSecurePouchFloor(runId, "raid-find", revision);
                Assert.Equal((false, false, revision), (refused.Success, refused.MirrorSynced, refused.NewCampaignRevision));
                Assert.True(store.Current.ActiveRun.CheckpointMirrorPending);
                Assert.Empty(TempFiles);
            }
            store.RetryPendingCheckpointMirror();
            Assert.False(store.Current.ActiveRun.CheckpointMirrorPending);
            AssertFilesMatch(revision);
        }

        [Fact]
        public void ABurnRestoresTheBackupThatAFailedWriteLeftMissing()
        {
            var store = OpenWithPouch(out _);
            var runId = StartRaid(store);
            var revision = store.Current.CampaignRevision;
            using (new FileStream(Main, FileMode.Open, FileAccess.Read, FileShare.Read)) // the backup is deleted, then the rotation fails
                Assert.ThrowsAny<IOException>(() => store.SetActiveRunFacts(runId, new CapturedRaidFacts { ScavKills = 1 }));
            Assert.False(File.Exists(Previous));
            Assert.True(store.Current.ActiveRun.CheckpointMirrorPending);

            var burn = store.BurnSecurePouchFloor(runId, "raid-find", revision);
            Assert.Equal((true, true, false, revision), (burn.Success, burn.MirrorSynced, burn.WasInFloor, burn.NewCampaignRevision));
            Assert.False(store.Current.ActiveRun.CheckpointMirrorPending);
            AssertFilesMatch(revision);
            File.WriteAllText(Main, "damaged");
            Assert.Equal(RunLedgerStatus.Active, Open().Current.ActiveRun.Status);
        }

        [Fact]
        public void AnActivationWhoseBackupIsLockedNeverFallsBackToPrepared()
        {
            var store = OpenWithPouch(out var key);
            var runId = Prepare(store);
            FileStream block = null;
            store.FaultInjector = b =>
            {
                if (b == WriteBoundary.BeforeBackupMirror && block == null)
                    block = new FileStream(Previous, FileMode.Open, FileAccess.Read, FileShare.Read);
                return false;
            };
            long revision;
            using (new Closer(() => block?.Dispose()))
            {
                var run = store.CommitRaidActive(runId, store.Current.CampaignRevision).ActiveRun;
                revision = store.Current.CampaignRevision;
                Assert.Equal((RunLedgerStatus.Active, true), (run.Status, run.CheckpointMirrorPending));
                Assert.ThrowsAny<Exception>(() => store.RetryPendingCheckpointMirror());
                foreach (var id in new[] { "raid-find", key })
                {
                    var refused = store.BurnSecurePouchFloor(runId, id, revision);
                    Assert.Equal((false, false, revision), (refused.Success, refused.MirrorSynced, refused.NewCampaignRevision));
                }
                Assert.Single(store.Current.ActiveRun.SecurePouchFloor.Slots);
                Assert.True(store.Current.ActiveRun.CheckpointMirrorPending);
                // Failing to replace the backup must not destroy it.
                Assert.Equal(RunLedgerStatus.Prepared, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Previous)).ActiveRun.Status);
            }
            Assert.False(store.RetryPendingCheckpointMirror().ActiveRun.CheckpointMirrorPending);
            AssertFilesMatch(revision);
            File.WriteAllText(Main, "damaged");
            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Equal((RunLedgerStatus.Active, revision), (store.Current.ActiveRun.Status, store.Current.CampaignRevision));
        }

        [Theory]
        [InlineData(WriteBoundary.BeforeTempWrite)]
        [InlineData(WriteBoundary.DuringTempWrite)]
        [InlineData(WriteBoundary.AfterTempWrite)]
        [InlineData(WriteBoundary.AfterBackupDeleted)]
        [InlineData(WriteBoundary.AfterRotate)]
        [InlineData(WriteBoundary.AfterCommit)]
        public void ACrashDuringABurnNeverReportsSuccess(string boundary)
        {
            var store = OpenWithPouch(out var key);
            var runId = Reach(store, "burn", key);
            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision));
            // Not reported as burned, so the key was not used: it returns unless the burn reached the disk.
            var profile = Open().RecoverInterruptedRun(_catalog, out _);
            Assert.Equal(boundary == WriteBoundary.AfterCommit ? 0 : 1, profile.SecurePouch.Slots.Count);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ClosingTheGameAfterUsingAPouchedKeyNeverReturnsIt(bool mainFileLost)
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            var burn = store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision);
            Assert.True(burn.Success && burn.MirrorSynced && burn.WasInFloor);
            if (mainFileLost)
                File.WriteAllText(Main, "damaged");
            var profile = Open().RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(RunOutcomeKind.Abandoned, report.Outcome);
            Assert.DoesNotContain(InventoryOperations.EnumerateOwned(profile), i => i.InstanceId == key);
        }

        [Fact]
        public void PuttingAWithdrawnItemBackNeverRestoresItToTheFloor()
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            var item = store.Current.ActiveRun.DeployedSecurePouch.Slots[0].Item;
            Assert.True(store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision).WasInFloor);
            Assert.False(store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision).WasInFloor); // deposited and taken out again
            CapturePouch(store, runId, RunOutcomeKind.Abandoned, item);
            Assert.Empty(store.Current.ActiveRun.SecurePouchFloor.Slots);
            Assert.Empty(store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _).SecurePouch.Slots);
        }

        [Fact]
        public void AKeyFoundStoredTakenOutAndUsedInTheRaidLeavesNoTrace()
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            Assert.True(store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision).Success);
            var revision = store.Current.CampaignRevision;
            var found = store.BurnSecurePouchFloor(runId, "found-key", revision);
            Assert.Equal((true, true, false, revision), (found.Success, found.MirrorSynced, found.WasInFloor, found.NewCampaignRevision));

            CapturePouch(store, runId, RunOutcomeKind.KilledInAction); // empty, although one was deployed
            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            Assert.Single(store.Current.CompletedRuns);
            Assert.Empty(profile.SecurePouch.Slots);
            Assert.Equal(0, report.SecuredItemCount);
        }

        [Fact]
        public void BurnsOutsideTheActiveRunAreRejected()
        {
            var store = OpenWithPouch(out var key);
            Assert.Throws<InvalidRunTransitionException>(() => store.BurnSecurePouchFloor("none", key, 2));
            var runId = Prepare(store);
            Assert.Throws<InvalidRunTransitionException>(() => store.BurnSecurePouchFloor(runId, key, store.Current.CampaignRevision));
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            Assert.Throws<InvalidRunTransitionException>(() => store.BurnSecurePouchFloor("other", key, store.Current.CampaignRevision));
            Assert.Throws<RevisionConflictException>(() => store.BurnSecurePouchFloor(runId, key, 1));
            Assert.False(store.BurnSecurePouchFloor(runId, null, store.Current.CampaignRevision).Success);
            Assert.Single(store.Current.ActiveRun.SecurePouchFloor.Slots);
        }

        [Fact]
        public void ACapturedPouchKeepsItsSlotsStacksAndIds()
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            var pouch = SerializedInventory.Empty(2);
            Put(pouch, 0, new SerializedItem { InstanceId = "a", TypeId = "rag", Amount = 2 });
            Put(pouch, 1, new SerializedItem { InstanceId = "b", TypeId = "rag", Amount = 2 });
            var survivors = new LoadoutSnapshot();
            Put(survivors.PlayerInventory, 0, new SerializedItem { InstanceId = "c", TypeId = "rag", Amount = 1 });
            var run = store.CaptureOutcome(new RunOutcomeCapture { RunId = runId, Outcome = RunOutcomeKind.Extracted, SecurePouch = pouch, SurvivingInventory = survivors },
                store.Current.CampaignRevision).ActiveRun;
            Assert.Equal(JsonConvert.SerializeObject(pouch), JsonConvert.SerializeObject(run.CapturedSecurePouch));
            Assert.Equal("c", Assert.Single(run.CapturedInventory.PlayerInventory.Slots).Item.InstanceId);
            Assert.Empty(run.SecurePouchFloor.Slots); // the key is no longer in the pouch
            Assert.Equal(key, Assert.Single(run.DeployedSecurePouch.Slots).Item.InstanceId);
        }

        [Theory]
        [InlineData("backpack")]
        [InlineData("hotbar")]
        [InlineData("pouch")]
        public void ACaptureWithTheSameItemInThePouchTwiceOrOutsideItIsRejected(string where)
        {
            var store = OpenWithPouch(out var key);
            var runId = StartRaid(store);
            var revision = store.Current.CampaignRevision;
            var before = File.ReadAllBytes(Main);
            var pouch = SerializedInventory.Empty(2);
            Put(pouch, 0, new SerializedItem { InstanceId = key, TypeId = "key_treeVillage_granny_01" });
            var survivors = new LoadoutSnapshot();
            Put(where == "pouch" ? pouch : where == "hotbar" ? survivors.Hotbar : survivors.PlayerInventory, 1,
                new SerializedItem { InstanceId = key, TypeId = "key_treeVillage_granny_01" });

            var capture = new RunOutcomeCapture { RunId = runId, Outcome = RunOutcomeKind.Extracted, SecurePouch = pouch, SurvivingInventory = survivors };
            Assert.Throws<InvalidOperationException>(() => store.CaptureOutcome(capture, revision));
            Assert.Equal((RunLedgerStatus.Active, revision), (store.Current.ActiveRun.Status, store.Current.CampaignRevision));
            Assert.Equal(before, File.ReadAllBytes(Main));

            capture.SecurePouch = SerializedInventory.Empty(2);
            Put(capture.SecurePouch, 0, new SerializedItem { InstanceId = key, TypeId = "key_treeVillage_granny_01" });
            capture.SurvivingInventory = new LoadoutSnapshot();
            Assert.Equal(RunLedgerStatus.OutcomeCaptured, store.CaptureOutcome(capture, revision).ActiveRun.Status);
        }

        [Fact]
        public void DuplicateIdsAmongTheSurvivorsAloneAreStillRepaired()
        {
            var store = Open();
            var runId = StartRaid(store);
            var survivors = new LoadoutSnapshot();
            Put(survivors.PlayerInventory, 0, new SerializedItem { InstanceId = "a", TypeId = "rag" });
            Put(survivors.PlayerInventory, 1, new SerializedItem { InstanceId = "a", TypeId = "rag" });
            Capture(store, runId, RunOutcomeKind.Extracted, survivors);
            Assert.Equal(2, store.Current.ActiveRun.CapturedInventory.PlayerInventory.Slots.Select(s => s.Item.InstanceId).Distinct().Count());
        }

        [Fact]
        public void TheFloorIsAlwaysPartOfTheDeployedAndOfTheCapturedPouch()
        {
            for (var seed = 0; seed < 25; seed++)
            {
                var random = new Random(seed);
                var store = Open();
                store.ApplyProfileMutation(p =>
                {
                    p.Upgrades.SecureCaseLevel = 1;
                    p.SecurePouch = SerializedInventory.Empty(2);
                    for (var i = random.Next(3) - 1; i >= 0; i--)
                        Put(p.SecurePouch, i, new SerializedItem { TypeId = "rag", Amount = 1 + random.Next(5) });
                    return p;
                }, store.Current.CampaignRevision);
                var runId = StartRaid(store);
                var deployed = Ids(store.Current.ActiveRun.DeployedSecurePouch);
                var pouch = store.Current.ActiveRun.DeployedSecurePouch.Clone();
                var carried = new List<SerializedItem>();
                var burned = new HashSet<string>();

                for (var step = 0; step < 12; step++)
                {
                    var free = InventoryOperations.FindFreeSlot(pouch);
                    if (random.Next(2) == 0 && free >= 0)
                    {
                        var item = carried.Count > 0 && random.Next(2) == 0 ? carried[0] : new SerializedItem { TypeId = "rag", Origin = ItemOrigin.FoundInRaid };
                        carried.Remove(item);
                        Put(pouch, free, item);
                    }
                    else if (pouch.Slots.Count > 0)
                    {
                        var item = pouch.Slots[random.Next(pouch.Slots.Count)].Item;
                        Assert.True(store.BurnSecurePouchFloor(runId, item.InstanceId, store.Current.CampaignRevision).Success);
                        burned.Add(item.InstanceId);
                        pouch.Slots.RemoveAll(s => s.Item == item);
                        if (random.Next(3) > 0)
                            carried.Add(item); // otherwise used up
                    }
                    if (step == 6)
                        store = Open();
                    var floor = Ids(store.Current.ActiveRun.SecurePouchFloor);
                    Assert.Subset(deployed, floor);
                    Assert.Subset(Ids(pouch), floor);
                    Assert.Empty(floor.Intersect(burned));
                }

                var outcome = random.Next(2) == 0 ? RunOutcomeKind.KilledInAction : RunOutcomeKind.Abandoned;
                var run = CapturePouch(store, runId, outcome, pouch.Slots.Select(s => s.Item).ToArray()).ActiveRun;
                Assert.Subset(deployed, Ids(run.SecurePouchFloor));
                Assert.Subset(Ids(run.CapturedSecurePouch), Ids(run.SecurePouchFloor));
                var expected = Ids(outcome == RunOutcomeKind.KilledInAction ? run.CapturedSecurePouch : run.SecurePouchFloor);
                Assert.Equal(expected, Ids(store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _).SecurePouch));
                store.ApplyProfileMutation(p => { p.SecurePouch.Slots.Clear(); return p; }, store.Current.CampaignRevision);
            }

            HashSet<string> Ids(SerializedInventory pouch) => new HashSet<string>(InventoryOperations.EnumerateItems(pouch).Select(i => i.InstanceId));
        }

        // ---- helpers ----

        private void AssertFilesMatch(long revision)
        {
            var main = File.ReadAllBytes(Main);
            Assert.Equal(main, File.ReadAllBytes(Previous));
            Assert.Equal(revision, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Main)).CampaignRevision);
        }

        /// <summary>Changes one property of campaign.json, or removes it if the value is null. Returns the new text.</summary>
        private string ReplaceInMain(string path, JToken value)
        {
            var json = JObject.Parse(File.ReadAllText(Main));
            var property = (JProperty)json.SelectToken(path).Parent;
            if (value == null)
                property.Remove();
            else
                property.Value = value;
            File.WriteAllText(Main, json.ToString());
            return File.ReadAllText(Main);
        }

        private sealed class Closer : IDisposable
        {
            private readonly Action _close;
            public Closer(Action close) { _close = close; }
            public void Dispose() => _close();
        }

        private static void Deposit(JsonCampaignStore store, string instanceId)
        {
            store.TransferHomeAndSecurePouch(store.Current.HomeInventory, (home, pouch) =>
            {
                var slot = home.Stash.Slots.Single(s => s.Item.InstanceId == instanceId);
                home.Stash.Slots.Remove(slot);
                Put(pouch, InventoryOperations.FindFreeSlot(pouch), slot.Item);
                return true;
            }, store.Current.CampaignRevision);
        }

        private JsonCampaignStore OpenWithPouch(out string key)
        {
            var store = Open();
            key = store.ApplyProfileMutation(p =>
            {
                Put(p.SecurePouch, 0, new SerializedItem { TypeId = "key_treeVillage_granny_01" });
                return p;
            }, store.Current.CampaignRevision).SecurePouch.Slots[0].Item.InstanceId;
            return store;
        }

        /// <summary>Plays up to just before the step.</summary>
        private static string Reach(JsonCampaignStore store, string step, string key)
        {
            var runId = step == "activate" ? Prepare(store) : StartRaid(store);
            // Facts are saved without a mirror, so the backup is one revision behind.
            if (step != "activate")
                store.SetActiveRunFacts(runId, new CapturedRaidFacts { PlayerAttributedKills = 1 });
            return runId;
        }

        private static void Do(JsonCampaignStore store, string step, string runId, string key, long? revision = null)
        {
            var expected = revision ?? store.Current.CampaignRevision;
            if (step == "activate")
                store.CommitRaidActive(runId, expected);
            else if (step == "burn")
                store.BurnSecurePouchFloor(runId, key, expected);
            else
                store.CaptureOutcome(new RunOutcomeCapture { RunId = runId, Outcome = RunOutcomeKind.KilledInAction, SecurePouch = SerializedInventory.Empty(1) }, expected);
        }

        private static void AssertDone(JsonCampaignStore store, string step)
        {
            var run = store.Current.ActiveRun;
            Assert.Equal(step == "capture" ? RunLedgerStatus.OutcomeCaptured : RunLedgerStatus.Active, run.Status);
            Assert.Equal(step == "activate" ? 1 : 0, run.SecurePouchFloor.Slots.Count);
        }

        private static CampaignProfile CapturePouch(JsonCampaignStore store, string runId, RunOutcomeKind outcome, params SerializedItem[] items)
        {
            var pouch = SerializedInventory.Empty(2);
            for (var i = 0; i < items.Length; i++)
                Put(pouch, i, items[i].Clone());
            return store.CaptureOutcome(new RunOutcomeCapture { RunId = runId, Outcome = outcome, SecurePouch = pouch }, store.Current.CampaignRevision);
        }

        private static void Put(SerializedInventory inventory, int index, SerializedItem item) => InventoryOperations.SetSlot(inventory, index, item);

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
