using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace DarkwoodExtraction.Persistence.Tests
{
    public sealed class MigrationAndSettlementTests : IDisposable
    {
        private const string Kit = "kit-1";
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-migration-" + Guid.NewGuid().ToString("N"));
        private readonly ContentCatalog _catalog = LoadCatalog();
        private JsonCampaignStore _open;

        private string Main => Path.Combine(_dir, "campaign.json");
        private string Previous => Path.Combine(_dir, "campaign.previous.json");
        private string[] Backups => Directory.GetFiles(_dir, "campaign.v1.migrated.*.bak");

        public void Dispose()
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        // ---- migration of the home ----

        [Fact]
        public void AFullV1StashMigratesWithoutLosingAnything()
        {
            var v1 = FullV1();
            var bytes = WriteV1(v1);
            var before = Tally(Owned(v1));

            var profile = Open().Current;

            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Backups)));
            Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
            Assert.Empty(Directory.GetFiles(_dir, "campaign.unsupported.*"));
            AssertMigrated(profile);
            Assert.Equal(8, profile.CampaignRevision);
            Assert.Equal(before, Tally(Owned(profile)));
            Assert.NotEmpty(profile.OverflowItems);
            AssertStacksFit(Owned(profile));
            var ids = Owned(profile).Select(i => i.InstanceId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());

            Assert.Equal(3, profile.Upgrades.SmugglerStashLevel);
            Assert.Equal(1, profile.Upgrades.WorkbenchLevel);
            Assert.Equal(54, profile.LegacyEntitlements.MinStashSlots);
            Assert.Equal(12, profile.LegacyEntitlements.MinBackpackSlots);
            Assert.Equal(6, profile.LegacyEntitlements.MinHotbarSlots);
            Assert.Equal(54, profile.HomeInventory.Stash.Capacity);
            Assert.Equal(54, profile.HomeInventory.Stash.Slots.Count);
            Assert.Equal("wolfman", profile.MerchantState.ActiveMerchantId);
            Assert.Equal(0, profile.MerchantState.RotationIndex);
            Assert.Equal(1, profile.MerchantState.VisitSequence);
            Assert.Empty(profile.Contracts.ActiveContracts);

            // Every original stack keeps its slot and identity.
            foreach (var slot in v1.HomeInventory.Stash.Slots)
                Assert.Equal(slot.Item.InstanceId, profile.HomeInventory.Stash.Slots.Single(s => s.Index == slot.Index).Item.InstanceId);

            var gun = Owned(profile).Single(i => i.TypeId == "weapon_pistol_02_semi");
            Assert.Equal(7, gun.Ammo);
            Assert.Equal(63.5f, gun.Durability);
            Assert.Equal(1.25f, Assert.Single(gun.Modifiers).Strength);
            Assert.Equal("scope", Assert.Single(gun.UpgradeIds));
            Assert.Equal(12.5f, Owned(profile).Single(i => i.TypeId == "axe").Durability);

            var issued = Owned(profile).Where(InventoryOperations.IsIssued).ToList();
            Assert.Equal(new[] { 2, 3 }, issued.Select(i => i.Amount).OrderBy(a => a));
            Assert.All(issued, i => Assert.Equal(Kit, i.IssuedKitId));
            Assert.All(issued, i => Assert.Equal(40f, i.Durability));
            Assert.Equal(Kit, profile.ActiveRecoveryKitId);
        }

        [Fact]
        public void LoadingAgainDoesNotMigrateAgain()
        {
            WriteV1(FullV1());
            Open();
            var migrated = File.ReadAllBytes(Main);
            for (var i = 0; i < 3; i++)
                Assert.Equal(8, Open().Current.CampaignRevision);
            Assert.Equal(migrated, File.ReadAllBytes(Main));
            Assert.Single(Backups);

            // The backup survives ordinary saves, which rotate the v1 file out of campaign.previous.json.
            var backup = File.ReadAllBytes(Backups[0]);
            for (var i = 0; i < 3; i++)
                _open.ApplyProfileMutation(p => p, _open.Current.CampaignRevision);
            Assert.Equal(backup, File.ReadAllBytes(Assert.Single(Backups)));
        }

        [Fact]
        public void RemaindersUseFreeSlotsOfTheSameInventoryFirst()
        {
            var v1 = V1();
            Put(v1.HomeInventory.Hotbar, 0, Item("bandages", 5));
            Put(v1.HomeInventory.PlayerInventory, 11, Item("fabric", 10));
            Put(v1.HomeInventory.Stash, 53, Item("mystery_item", 99)); // not in the catalog: no known limit
            WriteV1(v1);

            var profile = Open().Current;
            Assert.Empty(profile.OverflowItems);
            Assert.Equal(new[] { 3, 2 }, profile.HomeInventory.Hotbar.Slots.Select(s => s.Item.Amount));
            Assert.Equal(10, profile.HomeInventory.PlayerInventory.Slots.Count);
            Assert.Equal(99, Assert.Single(profile.HomeInventory.Stash.Slots).Item.Amount);
        }

        [Fact]
        public void ItemsBeyondTheV1CapacityKeepTheirSlots()
        {
            var v1 = V1();
            Put(v1.HomeInventory.Stash, 59, Item("axe"));
            Put(v1.HomeInventory.PlayerInventory, 14, Item("knife"));
            Put(v1.HomeInventory.Hotbar, 7, Item("stick"));
            WriteV1(v1);

            var profile = Open().Current;
            Assert.Equal(60, profile.LegacyEntitlements.MinStashSlots);
            Assert.Equal(15, profile.LegacyEntitlements.MinBackpackSlots);
            Assert.Equal(8, profile.LegacyEntitlements.MinHotbarSlots);
            Assert.Equal(59, Assert.Single(profile.HomeInventory.Stash.Slots).Index);
            Assert.Equal(14, Assert.Single(profile.HomeInventory.PlayerInventory.Slots).Index);
            Assert.Equal(7, Assert.Single(profile.HomeInventory.Hotbar.Slots).Index);
        }

        [Theory]
        [InlineData(WriteBoundary.BeforeTempWrite)]
        [InlineData(WriteBoundary.DuringTempWrite)]
        [InlineData(WriteBoundary.AfterTempWrite)]
        [InlineData(WriteBoundary.AfterBackupDeleted)]
        [InlineData(WriteBoundary.AfterRotate)]
        [InlineData(WriteBoundary.AfterCommit)]
        public void ACrashDuringMigrationIsHarmless(string boundary)
        {
            var v1 = FullV1();
            WriteV1(v1);
            File.Copy(Main, Previous);
            using (var crashing = new JsonCampaignStore(_dir) { FaultInjector = b => b == boundary })
                Assert.Throws<SimulatedCrashException>(() => crashing.LoadOrCreate(_catalog));

            var profile = Open().Current;
            Assert.Equal(8, profile.CampaignRevision);
            Assert.Equal(Tally(Owned(v1)), Tally(Owned(profile)));
            Assert.Single(Backups);
        }

        [Fact]
        public void ADamagedCampaignFallsBackToAV1BackupAndMigratesIt()
        {
            var v1 = FullV1();
            var bytes = WriteV1(v1);
            File.Move(Main, Previous);
            File.WriteAllText(Main, "damaged");

            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            AssertMigrated(store.Current);
            Assert.Equal(Tally(Owned(v1)), Tally(Owned(store.Current)));
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Backups)));
            Assert.Equal("damaged", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "campaign.corrupt-*.json"))));
        }

        [Fact]
        public void KitPiecesInTheOverflowKeepTheKitActive()
        {
            WriteV1(FullV1());
            var store = Open();
            Assert.Contains(store.Current.OverflowItems, InventoryOperations.IsIssued);
            store.SaveHomeInventory(new HomeInventorySnapshot(), store.Current.CampaignRevision);
            Assert.Equal(Kit, store.Current.ActiveRecoveryKitId);
        }

        // ---- migration from version 2 ----

        private static readonly RunLedgerStatus[] Statuses = { RunLedgerStatus.Prepared, RunLedgerStatus.Active, RunLedgerStatus.OutcomeCaptured, RunLedgerStatus.Committed };

        public static IEnumerable<object[]> V2Crashes()
        {
            return from status in Statuses from boundary in new[] { "" }.Concat(WriteBoundary.All) select new object[] { status, boundary };
        }

        [Theory]
        [MemberData(nameof(V2Crashes))]
        public void AV2CampaignGainsAnEmptyPouchAndKeepsEveryItemWhereverItCrashes(RunLedgerStatus status, string boundary)
        {
            var v2 = V2(status);
            var bytes = WriteV2(v2);
            File.Copy(Main, Previous);
            if (boundary.Length > 0)
            {
                using (var crashing = new JsonCampaignStore(_dir) { FaultInjector = b => b == boundary })
                    Assert.Throws<SimulatedCrashException>(() => crashing.LoadOrCreate(_catalog));
            }

            var profile = Open().Current;
            AssertMigrated(profile);
            Assert.Equal(8, profile.CampaignRevision);
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_dir, "campaign.v2.migrated.*.bak"))));
            Assert.Empty(Backups);
            Assert.Equal(Json(v2.HomeInventory), Json(profile.HomeInventory));
            Assert.Equal(Json(v2.OverflowItems), Json(profile.OverflowItems));
            Assert.Equal(Json(v2.ActiveRun.DeployedLoadout), Json(profile.ActiveRun.DeployedLoadout));
            Assert.Equal(Json(v2.ActiveRun.CapturedInventory), Json(profile.ActiveRun.CapturedInventory));
            Assert.Equal(Json(v2.LegacyEntitlements), Json(profile.LegacyEntitlements));
            Assert.Equal(Json(v2.MerchantState), Json(profile.MerchantState));
            Assert.Equal(status == RunLedgerStatus.OutcomeCaptured, profile.ActiveRun.CapturedSecurePouch != null);
            Assert.Empty(profile.ActiveRun.DeployedSecurePouch.Slots);

            Assert.Equal(8, Open().Current.CampaignRevision); // only once
            Assert.Null(_open.RecoverInterruptedRun(_catalog, out var report).ActiveRun);
            Assert.NotNull(report);
        }

        [Fact]
        public void ADamagedCampaignFallsBackToAV2Backup()
        {
            var bytes = WriteV2(V2(RunLedgerStatus.Active));
            File.Move(Main, Previous);
            File.WriteAllText(Main, "damaged");
            var store = Open();
            Assert.True(store.RecoveredFromBackup);
            AssertMigrated(store.Current);
            Assert.Equal(8, store.Current.CampaignRevision);
            Assert.Equal(bytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(_dir, "campaign.v2.migrated.*.bak"))));
        }

        [Fact]
        public void EachMigrationStepAcceptsOnlyItsOwnVersion()
        {
            var v2 = JsonCampaignStore.MigrateV1ToV2(FullV1(), _catalog);
            Assert.Equal(2, v2.SchemaVersion);
            var before = Json(v2);
            Assert.Equal(3, JsonCampaignStore.MigrateV2ToV3(v2, _catalog).SchemaVersion);
            Assert.Equal(before, Json(v2)); // the argument is not modified
            Assert.Throws<ArgumentException>(() => JsonCampaignStore.MigrateV1ToV2(v2, _catalog));
            Assert.Throws<ArgumentException>(() => JsonCampaignStore.MigrateV2ToV3(FullV1(), _catalog));

            var v3 = JsonCampaignStore.MigrateV2ToV3(v2, _catalog);
            before = Json(v3);
            Assert.Equal(4, JsonCampaignStore.MigrateV3ToV4(v3).SchemaVersion);
            Assert.Equal(before, Json(v3));
            Assert.Throws<ArgumentException>(() => JsonCampaignStore.MigrateV2ToV3(v3, _catalog));
            Assert.Throws<ArgumentException>(() => JsonCampaignStore.MigrateV3ToV4(v2));
        }

        // ---- migration of a run ----

        [Theory]
        [InlineData(RunLedgerStatus.Prepared, RunOutcomeKind.None, RunOutcomeKind.Refunded)]
        [InlineData(RunLedgerStatus.Active, RunOutcomeKind.None, RunOutcomeKind.Abandoned)]
        [InlineData(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.Extracted, RunOutcomeKind.Extracted)]
        [InlineData(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.KilledInAction, RunOutcomeKind.KilledInAction)]
        [InlineData(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.Abandoned, RunOutcomeKind.Abandoned)]
        [InlineData(RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.Refunded, RunOutcomeKind.Refunded)]
        [InlineData(RunLedgerStatus.Committed, RunOutcomeKind.Extracted, RunOutcomeKind.Extracted)]
        public void AnInterruptedV1RunEndsCorrectly(RunLedgerStatus status, RunOutcomeKind captured, RunOutcomeKind expected)
        {
            var v1 = V1WithRun(status, captured);
            WriteV1(v1);
            var store = Open();
            var migrated = store.Current;
            Assert.Equal(Tally(InventoryOperations.EnumerateItems(v1.ActiveRun.DeployedLoadout)), Tally(InventoryOperations.EnumerateItems(migrated.ActiveRun.DeployedLoadout)));
            AssertStacksFit(InventoryOperations.EnumerateItems(migrated.ActiveRun.DeployedLoadout));
            if (v1.ActiveRun.CapturedInventory != null)
            {
                Assert.Equal(Tally(InventoryOperations.EnumerateItems(v1.ActiveRun.CapturedInventory)), Tally(InventoryOperations.EnumerateItems(migrated.ActiveRun.CapturedInventory)));
                AssertStacksFit(InventoryOperations.EnumerateItems(migrated.ActiveRun.CapturedInventory));
            }
            Assert.Equal(12, migrated.LegacyEntitlements.MinBackpackSlots); // pieces waiting in the run do not count

            var profile = store.RecoverInterruptedRun(_catalog, out var report);
            Assert.Equal(expected, report.Outcome);
            Assert.Null(profile.ActiveRun);
            Assert.Equal(status == RunLedgerStatus.Committed ? 54 : 80, profile.HomeInventory.Stash.Capacity);
            Assert.Equal(12, profile.HomeInventory.PlayerInventory.Capacity);
            Assert.Equal(6, profile.HomeInventory.Hotbar.Capacity);
            AssertStacksFit(Owned(profile));

            var owned = OwnedAmounts(v1);
            if (status != RunLedgerStatus.Committed && expected == RunOutcomeKind.Refunded)
                owned = Amounts(Owned(v1).Concat(InventoryOperations.EnumerateItems(v1.ActiveRun.DeployedLoadout)));
            else if (status != RunLedgerStatus.Committed && expected == RunOutcomeKind.Extracted)
                owned = Amounts(Owned(v1).Concat(InventoryOperations.EnumerateItems(v1.ActiveRun.CapturedInventory)));
            Assert.Equal(owned, OwnedAmounts(profile));

            store.RecoverInterruptedRun(_catalog, out var again);
            Assert.Null(again);
            Assert.Equal(owned, OwnedAmounts(Open().Current));
        }

        // ---- settlement ----

        [Fact]
        public void ARefundLeavesMerchantAndContractsAlone()
        {
            var store = Open();
            AddAllContracts(store);
            store.ApplyProfileMutation(p => { p.MerchantState.CalledMerchantId = "piotrek"; return p; }, store.Current.CampaignRevision);
            var merchant = JsonConvert.SerializeObject(store.Current.MerchantState);
            var contracts = JsonConvert.SerializeObject(store.Current.Contracts);

            var profile = Raid(store, RunOutcomeKind.Refunded, BusyRaid(), out var report);
            Assert.Equal(merchant, JsonConvert.SerializeObject(profile.MerchantState));
            Assert.Equal(contracts, JsonConvert.SerializeObject(profile.Contracts));
            Assert.Empty(report.ContractUpdates);
            Assert.Equal(0, report.StandingDelta);
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        public void EveryFinishedRunAdvancesTheMerchantOnce(RunOutcomeKind outcome)
        {
            var store = Open();
            store.ApplyProfileMutation(p => { p.MerchantState.CalledMerchantId = "piotrek"; return p; }, store.Current.CampaignRevision);
            var order = _catalog.Merchants.RotationOrder;
            for (var i = 1; i <= order.Count + 1; i++)
            {
                store.ApplyProfileMutation(p => { p.Hideout.Heat = 0; p.Hideout.PendingSiege = null; return p; }, store.Current.CampaignRevision);
                var state = Raid(store, outcome, new CapturedRaidFacts(), out var report).MerchantState;
                Assert.Equal(i % order.Count, state.RotationIndex);
                Assert.Equal(order[i % order.Count], state.ActiveMerchantId);
                Assert.Equal(string.Empty, state.CalledMerchantId);
                Assert.Equal(1 + i, state.VisitSequence);
                Assert.Equal(_catalog.FindMerchant(state.ActiveMerchantId).DisplayName, report.NextMerchantName);

                // Settling the same run again must not send the merchant away.
                var again = store.CommitSettlement(report.RunId, _catalog, 0, out var repeated);
                Assert.Equal(1 + i, again.MerchantState.VisitSequence);
                Assert.Equal(report.NextMerchantName, repeated.NextMerchantName);
            }
        }

        [Fact]
        public void AbandoningKeepsTheMerchant()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.MerchantState.ActiveMerchantId = p.MerchantState.CalledMerchantId = "piotrek";
                return p;
            }, store.Current.CampaignRevision);
            var merchant = JsonConvert.SerializeObject(store.Current.MerchantState);
            var profile = Raid(store, RunOutcomeKind.Abandoned, BusyRaid(), out var report);
            Assert.Equal(merchant, JsonConvert.SerializeObject(profile.MerchantState));
            Assert.Equal("PIOTREK", report.NextMerchantName);

            // The same goes for a run that was interrupted by the game closing.
            Start(store);
            profile = Open().RecoverInterruptedRun(_catalog, out report);
            Assert.Equal(RunOutcomeKind.Abandoned, report.Outcome);
            Assert.Equal(merchant, JsonConvert.SerializeObject(profile.MerchantState));
        }

        // ---- outcome and facts in one write ----

        [Fact]
        public void AnOutcomeIsCapturedTogetherWithItsFactsInOneWrite()
        {
            var store = Open();
            var runId = Start(store);
            var revision = store.Current.CampaignRevision;
            var writes = 0;
            store.FaultInjector = b => { if (b == WriteBoundary.BeforeTempWrite) writes++; return false; };
            var facts = new CapturedRaidFacts { PlayerAttributedKills = 2 };

            var profile = store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.KilledInAction, null, facts, 60f, true, true, "", "Killed", revision);
            Assert.Equal((1, revision + 1), (writes, profile.CampaignRevision));
            var run = profile.ActiveRun;
            Assert.Equal((RunLedgerStatus.OutcomeCaptured, RunOutcomeKind.KilledInAction, 60f, "Killed"), (run.Status, run.CapturedOutcome, run.SurvivalSeconds, run.FailureReason));
            Assert.Equal((2, "silent_forest"), (run.CapturedFacts.PlayerAttributedKills, run.CapturedFacts.SectorId));
            Assert.True(run.CapturedFacts.NightfallReached && run.CapturedFacts.LastTransmissionIntercepted);
            Assert.Equal((string.Empty, false), (facts.SectorId, facts.NightfallReached)); // the argument is not modified

            // A retry carries a stale revision and must neither fail nor write.
            Assert.Same(store.Current, store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.KilledInAction, null, new CapturedRaidFacts(), 1f, false, false, "", "", revision));
            Assert.Equal(1, writes);
            Assert.Throws<InvalidRunTransitionException>(() => store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.Extracted, new LoadoutSnapshot(), facts, 1f, false, false, "", "", revision + 1));
        }

        [Fact]
        public void InvalidCapturesAreRejectedAndMissingFactsKeepTheRecordedOnes()
        {
            var store = Open();
            var runId = Start(store);
            store.SetActiveRunFacts(runId, BusyRaid());
            var revision = store.Current.CampaignRevision;
            Assert.Throws<ArgumentNullException>(() => store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.Extracted, null, BusyRaid(), 1f, false, false, "", "", revision));
            Assert.Throws<InvalidRunTransitionException>(() => store.CaptureOutcomeWithFacts("other", RunOutcomeKind.Abandoned, null, null, 1f, false, false, "", "", revision));
            Assert.Throws<RevisionConflictException>(() => store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.Abandoned, null, null, 1f, false, false, "", "", revision - 1));
            Assert.Equal(revision, store.Current.CampaignRevision);

            store.CaptureOutcomeWithFacts(runId, RunOutcomeKind.Abandoned, null, null, 1f, false, false, null, null, revision);
            Assert.Equal(JsonConvert.SerializeObject(BusyRaid()), JsonConvert.SerializeObject(store.Current.ActiveRun.CapturedFacts));
        }

        public static IEnumerable<object[]> CrashPoints()
        {
            return from outcome in new[] { RunOutcomeKind.Extracted, RunOutcomeKind.KilledInAction, RunOutcomeKind.Abandoned, RunOutcomeKind.Refunded }
                   from boundary in WriteBoundary.All
                   select new object[] { outcome, boundary };
        }

        [Theory]
        [MemberData(nameof(CrashPoints))]
        public void CrashesWhileCapturingAndSettlingRewardExactlyOnce(RunOutcomeKind outcome, string boundary)
        {
            var store = Open();
            AddAllContracts(store);
            // One item stays in the pouch throughout, one is taken out and used, and one is found in the raid.
            store.ApplyProfileMutation(p =>
            {
                p.Upgrades.SecureCaseLevel = 1;
                p.SecurePouch = SerializedInventory.Empty(2);
                Put(p.SecurePouch, 0, Item("pills", 2));
                Put(p.SecurePouch, 1, Item("key_treeVillage_granny_01"));
                while (RaidConditionService.RollForSector(p, "silent_forest").ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, store.Current.CampaignRevision);
            var before = store.Current;
            // Only a raid that has not started can be refunded.
            var runId = outcome == RunOutcomeKind.Refunded ? Prepare(store) : Start(store);
            var initial = store.Current.ActiveRun.Status;
            var deployedPouch = store.Current.ActiveRun.DeployedSecurePouch;
            var pouch = deployedPouch.Clone();
            if (outcome != RunOutcomeKind.Refunded)
            {
                Assert.True(store.BurnSecurePouchFloor(runId, pouch.Slots[1].Item.InstanceId, store.Current.CampaignRevision).Success);
                Put(pouch, 1, Item("battery9v", 3, ItemOrigin.FoundInRaid));
            }
            var expectedPouch = Amounts(InventoryOperations.EnumerateItems(outcome == RunOutcomeKind.Refunded ? deployedPouch
                : outcome == RunOutcomeKind.Abandoned ? store.Current.ActiveRun.SecurePouchFloor : pouch));
            var survivors = store.Current.ActiveRun.DeployedLoadout.Clone();
            Assert.Equal(0, InventoryOperations.AddItem(survivors.PlayerInventory, Item("toolbox", 1, ItemOrigin.FoundInRaid), _catalog));
            var facts = JsonConvert.SerializeObject(BusyRaid());
            var expectedItems = Amounts(outcome == RunOutcomeKind.Refunded ? Owned(before)
                : outcome == RunOutcomeKind.Extracted ? InventoryOperations.EnumerateItems(before.HomeInventory.Stash).Concat(InventoryOperations.EnumerateItems(survivors))
                : InventoryOperations.EnumerateItems(before.HomeInventory.Stash));

            void Capture() => store.CaptureOutcome(new RunOutcomeCapture
            {
                RunId = runId, Outcome = outcome, SurvivingInventory = outcome == RunOutcomeKind.Extracted ? survivors : null, SecurePouch = pouch,
                Facts = BusyRaid(), SurvivalSeconds = 60f, ReachedNightfall = true, LootedLastTransmission = true, ExtractionPointName = "North radio"
            }, store.Current.CampaignRevision);

            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(Capture);
            store = Open();
            // Either the whole capture is on disk or none of it.
            var written = boundary == WriteBoundary.AfterCommit;
            Assert.Equal(written ? RunLedgerStatus.OutcomeCaptured : initial, store.Current.ActiveRun.Status);
            Assert.Equal(written ? outcome : RunOutcomeKind.None, store.Current.ActiveRun.CapturedOutcome);
            Assert.Equal(written, store.Current.ActiveRun.CapturedSecurePouch != null);
            Assert.Equal(written ? 2 : 0, store.Current.ActiveRun.CapturedFacts.PlayerAttributedKills);
            Capture();
            Assert.Equal(facts, JsonConvert.SerializeObject(store.Current.ActiveRun.CapturedFacts));

            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _));
            store = Open();
            Assert.Equal(written, store.Current.ActiveRun == null);
            if (!written)
                Assert.Equal(facts, JsonConvert.SerializeObject(store.Current.ActiveRun.CapturedFacts));
            for (var i = 0; i < 2; i++)
                store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _);
            store.RecoverInterruptedRun(_catalog, out var recovered);
            Assert.Null(recovered);

            var after = Open().Current;
            var extracted = outcome == RunOutcomeKind.Extracted;
            var refunded = outcome == RunOutcomeKind.Refunded;
            Assert.Null(after.ActiveRun);
            Assert.Equal(expectedItems, OwnedAmounts(after));
            Assert.Equal(expectedPouch, Amounts(InventoryOperations.EnumerateItems(after.SecurePouch)));
            Assert.All(InventoryOperations.EnumerateItems(after.SecurePouch), i => Assert.Equal(ItemOrigin.Standard, i.Origin));
            Assert.Equal((before.Credits, before.Standing + (extracted ? 4 : 0)), (after.Credits, after.Standing));
            Assert.Equal((extracted ? 1 : 0, outcome == RunOutcomeKind.KilledInAction ? 1 : 0, outcome == RunOutcomeKind.Abandoned ? 1 : 0),
                (after.TotalExtractions, after.TotalDeaths, after.TotalAbandons));
            Assert.Equal((refunded ? 0 : 2, refunded ? 0 : 1, extracted ? 1 : 0),
                (Progress(after, "kill_any_3").Progress, Progress(after, "kill_scavs_2").Progress, Progress(after, "extract_forest_1").Progress));
            var record = Assert.Single(after.CompletedRuns);
            Assert.Equal(refunded ? 0 : expectedPouch.Values.Sum(), record.SecuredItemCount);
            Assert.Equal((runId, outcome, 2, "THE BUTCHER", "StandardRadio"), (record.RunId, record.Outcome, record.PlayerKills, record.HvtName, record.ExtractionKind));

            var advanced = extracted || outcome == RunOutcomeKind.KilledInAction ? 1 : 0;
            Assert.Equal((advanced, _catalog.Merchants.RotationOrder[advanced], 1L + advanced),
                (after.MerchantState.RotationIndex, after.MerchantState.ActiveMerchantId, after.MerchantState.VisitSequence));
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void APouchedItemTakenOutAndLostIsPartOfTheReport(RunOutcomeKind outcome)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Upgrades.SecureCaseLevel = 1;
                p.HomeInventory.PlayerInventory.Slots.Clear();
                p.HomeInventory.Hotbar.Slots.Clear();
                p.SecurePouch = SerializedInventory.Empty(2);
                Put(p.SecurePouch, 0, Item("pills", 2));
                Put(p.SecurePouch, 1, Item("rag", 3));
                return p;
            }, store.Current.CampaignRevision);
            var runId = Start(store);
            var pouch = store.Current.ActiveRun.DeployedSecurePouch.Clone();
            Assert.True(store.BurnSecurePouchFloor(runId, pouch.Slots[1].Item.InstanceId, store.Current.CampaignRevision).Success);
            Put(pouch, 1, null);
            store.CaptureOutcome(new RunOutcomeCapture { RunId = runId, Outcome = outcome, SecurePouch = pouch }, store.Current.CampaignRevision);

            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out var report);
            var lost = Assert.Single(report.LostItems);
            Assert.Equal(("rag", 3, 27, 27), (lost.TypeId, lost.Amount, lost.EstimatedValue, report.LostKitValue));
            Assert.Equal((27, 3, 2), (profile.CompletedRuns[0].LostKitValue, profile.CompletedRuns[0].LostItemCount, profile.CompletedRuns[0].SecuredItemCount));
            Assert.Equal("pills", Assert.Single(profile.SecurePouch.Slots).Item.TypeId);
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        public void AFailedRaidKeepsKillsButNotExtractions(RunOutcomeKind outcome)
        {
            var store = Open();
            AddAllContracts(store);
            var profile = Raid(store, outcome, BusyRaid(), out var report);
            Assert.Equal(2, Progress(profile, "kill_any_3").Progress);
            Assert.False(Progress(profile, "kill_any_3").Completed);
            Assert.Equal(1, Progress(profile, "kill_scavs_2").Progress);
            Assert.Equal(1, Progress(profile, "kill_mutants_3").Progress);
            Assert.True(Progress(profile, "kill_hvt_1").Completed);
            Assert.True(Progress(profile, "transmission_1").Completed);
            Assert.Equal(0, Progress(profile, "extract_forest_1").Progress);
            Assert.Equal(0, Progress(profile, "night_extract_1").Progress);
            Assert.Equal(5, report.ContractUpdates.Count);
            Assert.Equal(0, report.StandingDelta);
        }

        [Fact]
        public void AContractThatDoesNotPersistGainsNothingFromAFailedRaid()
        {
            var store = Open();
            AddAllContracts(store);
            _catalog.FindContract("kill_any_3").PersistProgressOnDeath = false;
            Assert.Equal(0, Progress(Raid(store, RunOutcomeKind.KilledInAction, BusyRaid(), out _), "kill_any_3").Progress);
            Assert.Equal(2, Progress(Raid(store, RunOutcomeKind.Extracted, BusyRaid(), out _), "kill_any_3").Progress);
        }

        [Fact]
        public void AnExtractionAdvancesEverythingAndRecordsTheFacts()
        {
            var store = Open();
            AddAllContracts(store);
            var profile = Raid(store, RunOutcomeKind.Extracted, BusyRaid(), out var report);
            Assert.True(Progress(profile, "extract_forest_1").Completed);
            Assert.Equal(0, Progress(profile, "extract_meadow_1").Progress);
            Assert.True(Progress(profile, "night_extract_1").Completed);
            Assert.Equal(0, Progress(profile, "deliver_rags_4").Progress);
            Assert.Equal(4, report.StandingDelta); // extraction, transmission, night, HVT
            Assert.Contains("FOREST COURIER: 1/1 - COMPLETE", report.ContractUpdates);

            var record = Assert.Single(profile.CompletedRuns);
            Assert.Equal(2, record.PlayerKills);
            Assert.Equal(1, record.ScavKills);
            Assert.Equal(1, record.MutantKills);
            Assert.True(record.HvtDefeated);
            Assert.Equal("THE BUTCHER", record.HvtName);
            Assert.Equal("StandardRadio", record.ExtractionKind);
            Assert.Equal("THE BUTCHER", report.HvtName);

            // Progress accumulates, stops at the target, and a finished contract is left alone.
            profile = Raid(store, RunOutcomeKind.Extracted, BusyRaid(), out report);
            Assert.Equal(3, Progress(profile, "kill_any_3").Progress);
            Assert.True(Progress(profile, "kill_any_3").Completed);
            Assert.DoesNotContain(report.ContractUpdates, u => u.StartsWith("FOREST COURIER"));
        }

        [Fact]
        public void FactsSurviveACrashAndAreFinalOnceCaptured()
        {
            var store = Open();
            AddAllContracts(store);
            var runId = Start(store);
            store.SetActiveRunFacts(runId, BusyRaid());
            var revision = store.Current.CampaignRevision;
            store.SetActiveRunFacts(runId, BusyRaid());
            Assert.Equal(revision, store.Current.CampaignRevision);

            store = Open();
            store.CaptureOutcome(runId, RunOutcomeKind.KilledInAction, null, 1f, false, false, null, null, revision);
            Assert.Equal(2, store.Current.ActiveRun.CapturedFacts.PlayerAttributedKills);
            Assert.True(store.Current.ActiveRun.CapturedFacts.NightfallReached);
            Assert.Throws<InvalidRunTransitionException>(() => store.SetActiveRunFacts(runId, new CapturedRaidFacts()));

            var profile = Open().RecoverInterruptedRun(_catalog, out _);
            Assert.Equal(2, Progress(profile, "kill_any_3").Progress);
        }

        [Fact]
        public void ExtractingIntoAFullHideoutUsesTheOverflowInsteadOfGrowing()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                for (var i = 0; i < p.HomeInventory.Stash.Capacity; i++)
                    Put(p.HomeInventory.Stash, i, Item("axe"));
                return p;
            }, store.Current.CampaignRevision);
            var runId = Start(store);
            var survivors = store.Current.ActiveRun.DeployedLoadout.Clone();
            for (var i = 0; i < 12; i++)
                Put(survivors.PlayerInventory, i, Item("knife"));
            survivors.PlayerInventory.Capacity = 13; // the item that was on the cursor
            Put(survivors.PlayerInventory, 12, Item("toolbox", 1, ItemOrigin.FoundInRaid));
            store.CaptureOutcome(runId, RunOutcomeKind.Extracted, survivors, 1f, false, false, "", "", store.Current.CampaignRevision);

            var profile = store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out _);
            Assert.Equal(44, profile.HomeInventory.Stash.Capacity);
            Assert.Equal(12, profile.HomeInventory.PlayerInventory.Capacity);
            var waiting = Assert.Single(profile.OverflowItems);
            Assert.Equal("toolbox", waiting.TypeId);
            Assert.Equal(ItemOrigin.Standard, waiting.Origin);
        }

        // ---- capacity plan ----

        [Fact]
        public void CapacityFollowsUpgradesEntitlementsAndContents()
        {
            var bare = CapacityPlanResolver.Resolve(null, _catalog);
            Assert.Equal(new[] { 12, 3, 44, 1 }, new[] { bare.BackpackSlots, bare.HotbarSlots, bare.StashSlots, bare.WorkbenchLevel });
            Assert.False(bare.MerchantCallInUnlocked);

            var profile = Open().Current.Clone();
            profile.Upgrades = new HideoutUpgradeState { PackRigLevel = 2, FieldRadioLevel = 2, MedStationLevel = 1, WorkbenchLevel = 3, SmugglerStashLevel = 1 };
            var plan = CapacityPlanResolver.Resolve(profile, _catalog);
            Assert.Equal(new[] { 16, 5, 56, 3 }, new[] { plan.BackpackSlots, plan.HotbarSlots, plan.StashSlots, plan.WorkbenchLevel });
            Assert.Equal(new[] { 25f, 15f, 0.3f, 120f }, new[] { plan.BonusMaxHealth, plan.BonusMaxStamina, plan.RepairDiscountFraction, plan.LastTransmissionLeadSeconds });
            Assert.True(plan.MerchantCallInUnlocked && plan.AutoHealInHideout);

            profile.LegacyEntitlements = new LegacyCapacityEntitlements { MinHotbarSlots = 6, MinStashSlots = 60 };
            Put(profile.HomeInventory.PlayerInventory, 19, Item("axe"));
            plan = CapacityPlanResolver.Resolve(profile, _catalog);
            Assert.Equal(new[] { 20, 6, 60 }, new[] { plan.BackpackSlots, plan.HotbarSlots, plan.StashSlots });
        }

        // ---- helpers ----

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            var store = _open = new JsonCampaignStore(_dir);
            store.LoadOrCreate(_catalog);
            return store;
        }

        /// <summary>Writes the profile the way version 1 did, without any field that version 2 added.</summary>
        private byte[] WriteV1(CampaignProfile profile)
        {
            var json = JObject.FromObject(profile);
            json["SchemaVersion"] = 1;
            RemoveVersion4(json);
            RemoveVersion3(json);
            foreach (var added in new[] { "MerchantState", "Upgrades", "Contracts", "LegacyEntitlements", "OverflowItems" })
                json.Remove(added);
            (json["ActiveRun"] as JObject)?.Remove("CapturedFacts");
            foreach (var record in json["CompletedRuns"].Cast<JObject>())
            {
                foreach (var added in new[] { "ExtractionKind", "PlayerKills", "ScavKills", "MutantKills", "HvtDefeated", "HvtName" })
                    record.Remove(added);
            }
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Main, json.ToString());
            return File.ReadAllBytes(Main);
        }

        private byte[] WriteV2(CampaignProfile profile)
        {
            var json = JObject.FromObject(profile);
            json["SchemaVersion"] = 2;
            RemoveVersion4(json);
            RemoveVersion3(json);
            Directory.CreateDirectory(_dir);
            File.WriteAllText(Main, json.ToString());
            return File.ReadAllBytes(Main);
        }

        private static void RemoveVersion4(JObject json)
        {
            foreach (var added in new[] { "MinimumReaderMilestone", "Hideout", "ActiveSiege", "CompletedSieges", "LoadoutPresets", "Questlines", "InsuranceDeliveries", "ConditionEpoch" })
                json.Remove(added);
            (json["ActiveRun"] as JObject)?.Remove("EmergencyTreatmentDeployed");
            foreach (var record in json["CompletedRuns"].Cast<JObject>())
                record.Remove("RawEssenceEarned");
        }

        private static void RemoveVersion3(JObject json)
        {
            json.Remove("SecurePouch");
            json.Remove("UnlockedFlags");
            (json["Upgrades"] as JObject)?.Remove("SecureCaseLevel");
            var run = json["ActiveRun"] as JObject;
            foreach (var added in new[] { "DeployedSecurePouch", "SecurePouchFloor", "CapturedSecurePouch", "CheckpointMirrorPending" })
                run?.Remove(added);
            foreach (var holder in json["CompletedRuns"].Cast<JObject>().Concat(new[] { run?["CapturedFacts"] as JObject }))
            {
                foreach (var added in new[] { "VaultsUnlocked", "VaultIdsUnlocked", "SecuredItemCount" })
                    holder?.Remove(added);
            }
        }

        /// <summary>The full version 1 campaign as version 2 stored it, with items in the overflow and a run.</summary>
        private CampaignProfile V2(RunLedgerStatus status)
        {
            var v2 = JsonCampaignStore.MigrateV1ToV2(FullV1(), _catalog);
            v2.CampaignRevision = 7;
            var captured = status >= RunLedgerStatus.OutcomeCaptured;
            var loadout = v2.HomeInventory.ToLoadout();
            foreach (var slot in loadout.PlayerInventory.Slots.Concat(loadout.Hotbar.Slots))
                slot.Item.InstanceId = Guid.NewGuid().ToString("N");
            v2.ActiveRun = new ActiveRunLedger
            {
                RunId = "run-2", Status = status, DeployedLoadout = loadout,
                CapturedOutcome = captured ? RunOutcomeKind.Extracted : RunOutcomeKind.None,
                CapturedInventory = captured ? loadout.Clone() : null
            };
            if (status == RunLedgerStatus.Committed)
                v2.CompletedRuns.Add(new CompletedRunRecord { RunId = "run-2", Outcome = RunOutcomeKind.Extracted });
            Assert.NotEmpty(v2.OverflowItems);
            return v2;
        }

        private static void AssertMigrated(CampaignProfile profile)
        {
            Assert.Equal((4, 1, 0), (profile.SchemaVersion, profile.SecurePouch.Capacity, profile.Upgrades.SecureCaseLevel));
            Assert.Empty(profile.SecurePouch.Slots);
            Assert.Empty(profile.UnlockedFlags);
        }

        private static string Json(object value) => JsonConvert.SerializeObject(value);

        private static CampaignProfile V1()
        {
            return new CampaignProfile { SchemaVersion = 1, CampaignRevision = 7, Credits = 10, HomeInventory = { Stash = SerializedInventory.Empty(54) } }; // 54, 12 and 6 slots
        }

        private static CampaignProfile FullV1()
        {
            var v1 = V1();
            v1.ActiveRecoveryKitId = Kit;
            var gun = Item("weapon_pistol_02_semi");
            gun.Ammo = 7;
            gun.Durability = 63.5f;
            gun.Modifiers.Add(new SerializedModifier { Type = 2, Strength = 1.25f, IsAttachment = true });
            gun.UpgradeIds.Add("scope");
            var axe = Item("axe");
            axe.Durability = 12.5f;
            var issued = Item("bandages", 5, ItemOrigin.IssuedRecovery);
            issued.IssuedKitId = Kit;
            issued.Durability = 40f;

            var stash = new List<SerializedItem>
            {
                gun, axe, issued, Item("bandages", 5), Item("rag", 10), Item("gasoline", 3), Item("fabric", 10), Item("tape", 5),
                Item("rag", 10, ItemOrigin.Starter), Item("nail", 20)
            };
            while (stash.Count < 54)
                stash.Add(Item("knife"));
            for (var i = 0; i < stash.Count; i++)
                Put(v1.HomeInventory.Stash, i, stash[i]);
            Put(v1.HomeInventory.PlayerInventory, 0, Item("tape", 5));
            Put(v1.HomeInventory.Hotbar, 0, Item("bandages", 5));
            return v1;
        }

        /// <summary>A full loadout with oversized stacks, so that the pieces do not fit into it.</summary>
        private static CampaignProfile V1WithRun(RunLedgerStatus status, RunOutcomeKind captured)
        {
            var v1 = V1();
            Put(v1.HomeInventory.Stash, 0, Item("rag", 10));
            var deployed = new LoadoutSnapshot();
            for (var i = 0; i < 12; i++)
                Put(deployed.PlayerInventory, i, i < 2 ? Item("fabric", 10) : Item("knife"));
            for (var i = 0; i < 6; i++)
                Put(deployed.Hotbar, i, Item("bandages", 5));
            v1.ActiveRun = new ActiveRunLedger { RunId = "run-1", Status = status, CapturedOutcome = captured, DeployedLoadout = deployed };
            if (captured == RunOutcomeKind.Extracted)
            {
                v1.ActiveRun.CapturedInventory = deployed.Clone();
                Put(v1.ActiveRun.CapturedInventory.PlayerInventory, 5, Item("gasoline", 3, ItemOrigin.FoundInRaid));
            }
            if (status == RunLedgerStatus.Committed)
                v1.CompletedRuns.Add(new CompletedRunRecord { RunId = "run-1", SectorId = "silent_forest", Outcome = captured });
            return v1;
        }

        private static CapturedRaidFacts BusyRaid()
        {
            return new CapturedRaidFacts
            {
                SectorId = "silent_forest", ExtractionKind = "StandardRadio", PlayerAttributedKills = 2, ScavKills = 1, MutantKills = 1,
                HvtDefeated = true, HvtName = "THE BUTCHER", LastTransmissionIntercepted = true, NightfallReached = true
            };
        }

        private void AddAllContracts(JsonCampaignStore store)
        {
            store.ApplyProfileMutation(p =>
            {
                p.Contracts.ActiveContracts = _catalog.Contracts.Contracts
                    .Select(c => new ContractProgressEntry { ContractId = c.ContractId, Target = c.TargetCount }).ToList();
                return p;
            }, store.Current.CampaignRevision);
        }

        private static ContractProgressEntry Progress(CampaignProfile profile, string contractId)
        {
            return profile.Contracts.ActiveContracts.Single(c => c.ContractId == contractId);
        }

        private static string Prepare(JsonCampaignStore store)
        {
            return store.PrepareDeployment(store.Current.HomeInventory, "silent_forest", 1, store.Current.CampaignRevision).ActiveRun.RunId;
        }

        private static string Start(JsonCampaignStore store)
        {
            var runId = Prepare(store);
            store.CommitRaidActive(runId, store.Current.CampaignRevision);
            return runId;
        }

        private CampaignProfile Raid(JsonCampaignStore store, RunOutcomeKind outcome, CapturedRaidFacts facts, out RaidSummaryReport report)
        {
            var runId = outcome == RunOutcomeKind.Refunded ? Prepare(store) : Start(store);
            store.SetActiveRunFacts(runId, facts);
            var survivors = outcome == RunOutcomeKind.Extracted ? store.Current.ActiveRun.DeployedLoadout : null;
            store.CaptureOutcome(runId, outcome, survivors, 60f, false, false, "North radio", "", store.Current.CampaignRevision);
            return store.CommitSettlement(runId, _catalog, store.Current.CampaignRevision, out report);
        }

        private static SerializedItem Item(string typeId, int amount = 1, ItemOrigin origin = ItemOrigin.Standard)
        {
            return new SerializedItem { TypeId = typeId, Amount = amount, Origin = origin };
        }

        private static void Put(SerializedInventory inventory, int index, SerializedItem item)
        {
            InventoryOperations.SetSlot(inventory, index, item);
        }

        private static IEnumerable<SerializedItem> Owned(CampaignProfile profile)
        {
            return InventoryOperations.EnumerateItems(profile.HomeInventory).Concat(profile.OverflowItems);
        }

        private static SortedDictionary<string, int> Tally(IEnumerable<SerializedItem> items)
        {
            return Sum(items, i => i.TypeId + "|" + i.Origin);
        }

        /// <summary>Per type only, because settlement turns raid loot into ordinary property.</summary>
        private static SortedDictionary<string, int> Amounts(IEnumerable<SerializedItem> items) => Sum(items, i => i.TypeId);

        private static SortedDictionary<string, int> OwnedAmounts(CampaignProfile profile) => Amounts(Owned(profile));

        private static SortedDictionary<string, int> Sum(IEnumerable<SerializedItem> items, Func<SerializedItem, string> key)
        {
            return new SortedDictionary<string, int>(items.GroupBy(key).ToDictionary(g => g.Key, g => g.Sum(i => i.Amount)), StringComparer.Ordinal);
        }

        private void AssertStacksFit(IEnumerable<SerializedItem> items)
        {
            Assert.All(items, i => Assert.InRange(i.Amount, 1, _catalog.FindItem(i.TypeId).MaxStack));
        }

        private static ContentCatalog LoadCatalog()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                dir = dir.Parent;
            var content = Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), "content");
            var catalog = ContentCatalogLoader.LoadFromDirectory(content);
            // Read directly, so that these tests do not depend on what the loader covers.
            catalog.Merchants = Read<MerchantsCatalogConfig>("merchants.json");
            catalog.Upgrades = Read<UpgradesCatalogConfig>("upgrades.json");
            catalog.Contracts = Read<ContractsCatalogConfig>("contracts.json");
            catalog.RebuildIndexes();
            return catalog;

            T Read<T>(string file) => JsonConvert.DeserializeObject<T>(File.ReadAllText(Path.Combine(content, file)));
        }
    }
}
