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
    public sealed class Milestone10SwampPersistenceTests : IDisposable
    {
        private const string Pass = "key_radioTower_01";
        private const string KeyId = "the-pass";

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-swamp-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = ContentCatalogLoader.LoadFromDirectory(FindContent());
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");
        private string Previous => Path.Combine(_dir, "campaign.previous.json");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        public static IEnumerable<object[]> Boundaries() => WriteBoundary.All.Select(b => new object[] { b });
        public static IEnumerable<object[]> CheckpointBoundaries() => WriteBoundary.All.Concat(WriteBoundary.Mirror).Select(b => new object[] { b });

        // ---- crashes ----

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void ACrashWhileDeployingNeverLosesOrDoublesTheKey(string boundary)
        {
            var store = OpenWithKey();
            Crash(store, boundary, () => Prepare(store));
            var loaded = Open().Current;
            Assert.Equal(1, Keys(loaded));
            Assert.Equal(boundary == WriteBoundary.AfterCommit, loaded.ActiveRun != null);

            _open.RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(loaded.ActiveRun != null, report?.EntryKeyRefunded == true);
            AssertKeyIsHome(Open().Current);
        }

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void APreparedRunRefundsTheKeyWhereverTheRecoveryCrashes(string boundary)
        {
            var store = OpenWithKey();
            Prepare(store);
            Crash(store, boundary, () => store.RecoverInterruptedRun(_catalog, out _));
            Open().RecoverInterruptedRun(_catalog, out _);
            var after = Open().Current;
            AssertKeyIsHome(after);
            Assert.Equal(RunOutcomeKind.Refunded, Assert.Single(after.CompletedRuns).Outcome);
        }

        [Theory]
        [MemberData(nameof(CheckpointBoundaries))]
        public void ACrashWhileStartingEitherRefundsOrUsesUpTheKey(string boundary)
        {
            var store = OpenWithKey();
            var id = Prepare(store);
            Crash(store, boundary, () => store.CommitRaidActive(id, store.Current.CampaignRevision));
            var loaded = Open().Current;
            Assert.Equal(KeyId, loaded.ActiveRun.EntryKeyEscrow.InstanceId);
            var started = loaded.ActiveRun.Status == RunLedgerStatus.Active;
            Assert.Equal(boundary == WriteBoundary.AfterCommit || WriteBoundary.Mirror.Contains(boundary), started);

            _open.RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal((started ? RunOutcomeKind.Abandoned : RunOutcomeKind.Refunded, !started, "Swamp Pass"),
                (report.Outcome, report.EntryKeyRefunded, report.EntryKeyConsumedName));
            Assert.Equal(started ? 0 : 1, Keys(Open().Current));
        }

        [Theory]
        [MemberData(nameof(Boundaries))]
        public void AnActiveRunUsesUpTheKeyWhereverTheRecoveryCrashes(string boundary)
        {
            var store = OpenWithKey();
            Start(store);
            Crash(store, boundary, () => store.RecoverInterruptedRun(_catalog, out _));
            Open().RecoverInterruptedRun(_catalog, out _);
            var after = Open().Current;
            Assert.Equal(0, Keys(after));
            var record = Assert.Single(after.CompletedRuns);
            Assert.Equal((RunOutcomeKind.Abandoned, Pass), (record.Outcome, record.EntryKeyConsumedTypeId));
        }

        // ---- the ledger ----

        [Fact]
        public void TheKeyMovesIntoTheLedgerInOneWriteAndTheMirrorKeepsIt()
        {
            var store = OpenWithKey();
            var before = store.Current;
            var key = InventoryOperations.EnumerateItems(before.HomeInventory).Single(i => i.TypeId == Pass);
            var id = Prepare(store);
            Assert.Equal(before.CampaignRevision + 1, store.Current.CampaignRevision);
            Assert.Equal(JsonConvert.SerializeObject(key), JsonConvert.SerializeObject(store.Current.ActiveRun.EntryKeyEscrow));
            Assert.DoesNotContain(InventoryOperations.EnumerateItems(store.Current.ActiveRun.DeployedLoadout), i => i.TypeId == Pass);

            store.CommitRaidActive(id, store.Current.CampaignRevision);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            _open.Dispose();
            File.WriteAllText(Main, "damaged");
            Assert.True(Open().RecoveredFromBackup);
            Assert.Equal(KeyId, _open.Current.ActiveRun.EntryKeyEscrow.InstanceId);
        }

        [Fact]
        public void BothOverloadsTakeTheKey()
        {
            var store = OpenWithKey();
            store.PrepareDeployment(store.Current.HomeInventory, "swamp", 1, new DeploymentOptions(), store.Current.CampaignRevision);
            Assert.Equal(KeyId, store.Current.ActiveRun.EntryKeyEscrow.InstanceId);
        }

        [Fact]
        public void WithoutAUsableKeyNothingIsWritten()
        {
            var store = OpenWithKey(p =>
            {
                p.HomeInventory.PlayerInventory.Slots.Clear();
                InventoryOperations.SetSlot(p.SecurePouch, 0, new SerializedItem { InstanceId = KeyId, TypeId = Pass });
            });
            var bytes = File.ReadAllBytes(Main);
            Assert.Equal("Entry key is in your Secure Case. Move it to backpack or stash first.", Assert.Throws<InvalidOperationException>(() => Prepare(store)).Message);
            Assert.Equal(bytes, File.ReadAllBytes(Main));

            store.ApplyProfileMutation(p => { p.SecurePouch.Slots.Clear(); return p; }, store.Current.CampaignRevision);
            Assert.Equal("Missing required entry key: Swamp Pass.", Assert.Throws<InvalidOperationException>(() => Prepare(store)).Message);
            Assert.Null(store.Current.ActiveRun);
        }

        [Fact]
        public void AFullStashSendsTheRefundedKeyToTheOverflow()
        {
            var store = OpenWithKey(p =>
            {
                for (var i = 0; i < p.HomeInventory.Stash.Capacity; i++)
                    InventoryOperations.SetSlot(p.HomeInventory.Stash, i, new SerializedItem { InstanceId = "full-" + i, TypeId = "axe" });
            });
            var capacity = store.Current.HomeInventory.Stash.Capacity;
            Prepare(store);
            Open().RecoverInterruptedRun(_catalog, out var report);
            var after = Open().Current;
            Assert.True(report.EntryKeyRefunded);
            Assert.Equal(KeyId, Assert.Single(after.OverflowItems).InstanceId);
            Assert.Equal((capacity, capacity), (after.HomeInventory.Stash.Capacity, after.HomeInventory.Stash.Slots.Count));
            Assert.Equal(1, Keys(after));
        }

        [Theory]
        [InlineData(RunOutcomeKind.Refunded, 1)]
        [InlineData(RunOutcomeKind.Extracted, 0)]
        [InlineData(RunOutcomeKind.KilledInAction, 0)]
        public void SettlingTwiceChangesNothing(RunOutcomeKind outcome, int keys)
        {
            var store = OpenWithKey();
            var id = Prepare(store);
            if (outcome != RunOutcomeKind.Refunded)
                store.CommitRaidActive(id, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = id, Outcome = outcome, SurvivingInventory = outcome == RunOutcomeKind.Extracted ? store.Current.ActiveRun.DeployedLoadout : null
            }, store.Current.CampaignRevision);
            Assert.Equal(KeyId, Open().Current.ActiveRun.EntryKeyEscrow.InstanceId);

            var revision = _open.Current.CampaignRevision;
            _open.CommitSettlement(id, _catalog, revision, out var first);
            var bytes = File.ReadAllBytes(Main);
            _open.CommitSettlement(id, _catalog, revision, out var second);
            Open().CommitSettlement(id, _catalog, 0, out var third);
            Assert.Equal(bytes, File.ReadAllBytes(Main));
            Assert.Equal(keys, Keys(_open.Current));
            foreach (var report in new[] { first, second, third })
                Assert.Equal((outcome == RunOutcomeKind.Refunded, "Swamp Pass"), (report.EntryKeyRefunded, report.EntryKeyConsumedName));
        }

        [Theory]
        [InlineData("TypeId", "\"\"")]
        [InlineData("InstanceId", "\"\"")]
        [InlineData("InstanceId", null)]
        [InlineData("Amount", "0")]
        [InlineData("Amount", "2")]
        public void AnInvalidKeyInTheLedgerIsRefused(string name, string value)
        {
            var store = OpenWithKey();
            Prepare(store);
            store.Dispose();
            var json = JObject.Parse(File.ReadAllText(Main));
            var key = (JObject)json["ActiveRun"]["EntryKeyEscrow"];
            if (value == null)
                key.Remove(name);
            else
                key[name] = JToken.Parse(value);
            File.WriteAllText(Main, json.ToString());

            Assert.True(Open().RecoveredFromBackup);
            Assert.Null(_open.Current.ActiveRun); // the revision before the deployment
            AssertKeyIsHome(_open.Current);
        }

        // ---- helpers ----

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            _open = new JsonCampaignStore(_dir);
            _open.LoadOrCreate(_catalog);
            return _open;
        }

        /// <summary>A new campaign with nothing but the pass in the backpack.</summary>
        private JsonCampaignStore OpenWithKey(Action<CampaignProfile> change = null)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.HomeInventory.PlayerInventory.Slots.Clear();
                p.HomeInventory.Hotbar.Slots.Clear();
                InventoryOperations.SetSlot(p.HomeInventory.PlayerInventory, 2, new SerializedItem { InstanceId = KeyId, TypeId = Pass });
                change?.Invoke(p);
                return p;
            }, 1);
            return store;
        }

        private static string Prepare(JsonCampaignStore store)
        {
            return store.PrepareDeployment(store.Current.HomeInventory, "swamp", 1, store.Current.CampaignRevision).ActiveRun.RunId;
        }

        private static void Start(JsonCampaignStore store)
        {
            var id = Prepare(store);
            store.CommitRaidActive(id, store.Current.CampaignRevision);
        }

        private static void Crash(JsonCampaignStore store, string boundary, Action action)
        {
            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(action);
        }

        private static void AssertKeyIsHome(CampaignProfile profile)
        {
            Assert.Null(profile.ActiveRun);
            Assert.Equal(KeyId, Assert.Single(InventoryOperations.EnumerateOwned(profile), i => i.TypeId == Pass).InstanceId);
        }

        /// <summary>Every pass in the campaign, wherever it is kept.</summary>
        private static int Keys(CampaignProfile profile)
        {
            var run = profile.ActiveRun;
            return InventoryOperations.EnumerateOwned(profile).Concat(InventoryOperations.EnumerateItems(run?.DeployedLoadout))
                .Concat(new[] { run?.EntryKeyEscrow }.Where(i => i != null)).Count(i => i.TypeId == Pass);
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
