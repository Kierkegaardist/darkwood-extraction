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
    public sealed class Milestone4BSiegePersistenceTests : IDisposable
    {
        private const string Door = "med_hideout_04/Door1@96,608";
        private const string Window = "med_hideout_04/Window_2x1@-544,416";
        private const string DeployBlocked = "Hostiles approaching \u2014 defend your hideout first.";

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwx-siege-" + Guid.NewGuid().ToString("N"));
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

        // ---- heat ----

        [Theory]
        [InlineData("dry_meadow", false, 0, "radio", 20)]
        [InlineData("silent_forest", false, 0, "radio", 30)]
        [InlineData("old_woods", false, 0, "radio", 40)]
        [InlineData("somewhere_else", false, 0, "", 25)]
        [InlineData("dry_meadow", true, 0, null, 30)]
        [InlineData("dry_meadow", false, 3, "radio", 30)]
        [InlineData("dry_meadow", false, 0, "ShortCut", 30)]
        [InlineData("old_woods", true, 1, "shortcut", 70)]
        public void AnExtractionRaisesHeat(string sector, bool hvt, int vaults, string kind, int expected)
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                while (RaidConditionService.RollForSector(p, sector).ConditionId != RaidConditionService.ClearId)
                    p.ConditionEpoch++;
                return p;
            }, store.Current.CampaignRevision);
            var id = Extract(store, sector, new CapturedRaidFacts { HvtDefeated = hvt, VaultsUnlocked = vaults, ExtractionKind = kind }, out var report);
            store.CommitSettlement(id, _catalog, 0, out var again);
            var record = Assert.Single(Open().Current.CompletedRuns);
            Assert.Equal((expected, expected, false), (report.HeatDelta, report.HeatAfter, report.SiegeTriggered));
            Assert.Equal((expected, expected, false), (again.HeatDelta, again.HeatAfter, again.SiegeTriggered));
            Assert.Equal((expected, expected, false), (record.HeatDelta, record.HeatAfter, record.SiegeTriggered));
            Assert.Equal(expected, _open.Current.Hideout.Heat);
            Assert.Null(_open.Current.Hideout.PendingSiege);
        }

        [Theory]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void OtherOutcomesLeaveHeatAlone(RunOutcomeKind outcome)
        {
            var profile = RunProfile("run", outcome, 90);
            var settled = RaidSettlementCalculator.Settle(profile, "run", _catalog, out var report);
            Assert.Equal((90, 0, 90, false), (settled.Hideout.Heat, report.HeatDelta, report.HeatAfter, report.SiegeTriggered));
            Assert.Null(settled.Hideout.PendingSiege);
        }

        [Theory]
        [InlineData("dry_meadow", 1)]
        [InlineData("silent_forest", 2)]
        [InlineData("old_woods", 3)]
        [InlineData("somewhere_else", 1)]
        public void AtTheLimitTheRunIdDecidesTheSiege(string sector, int tier)
        {
            var kinds = new HashSet<SiegeKind>();
            for (var i = 0; i < 20; i++)
            {
                var profile = RunProfile("run-" + i, RunOutcomeKind.Extracted, 85, sector);
                for (var held = 1; held < tier; held++)
                    profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "held-" + held, Outcome = SiegeOutcomeKind.Victory });
                var settled = RaidSettlementCalculator.Settle(profile, "run-" + i, _catalog, out var report);
                var pending = settled.Hideout.PendingSiege;
                var hash = HideoutFortificationCatalog.ComputeFnv1a("run-" + i);
                Assert.Equal((hash % 2 == 0 ? SiegeKind.ScavengerRaid : SiegeKind.NightfallSwarm, hash, tier), (pending.Kind, pending.Seed, pending.ThreatTier));
                Assert.Equal((100, 100, true), (settled.Hideout.Heat, report.HeatAfter, report.SiegeTriggered));
                Assert.True(RaidSettlementCalculator.ReportFromRecord(settled.CompletedRuns[0], _catalog).SiegeTriggered);
                kinds.Add(pending.Kind);
            }
            Assert.Equal(2, kinds.Count);
            // FNV-1a of "a", published test vector 0xE40C292C, without the sign bit.
            Assert.Equal(0x640C292C, HideoutFortificationCatalog.ComputeFnv1a("a"));
        }

        [Fact]
        public void APendingSiegeIsNeverReplaced()
        {
            var profile = RunProfile("run", RunOutcomeKind.Extracted, 100);
            profile.Hideout.PendingSiege = new PendingSiegeRecord { Kind = SiegeKind.NightfallSwarm, ThreatTier = 3, Seed = 9 };
            var settled = RaidSettlementCalculator.Settle(profile, "run", _catalog, out var report);
            Assert.Equal((9, 3, false), (settled.Hideout.PendingSiege.Seed, settled.Hideout.PendingSiege.ThreatTier, report.SiegeTriggered));
        }

        [Fact]
        public void AnAnnouncedSiegeBlocksTheNextDeploymentButNotTheHideout()
        {
            var store = Open();
            store.ApplyProfileMutation(p => { p.Hideout.Heat = 80; return p; }, 1);
            Extract(store, "silent_forest", new CapturedRaidFacts(), out var report);
            Assert.True(report.SiegeTriggered);
            store = Open();
            var revision = store.Current.CampaignRevision;
            var error = Assert.Throws<InvalidRunTransitionException>(() => store.PrepareDeployment(store.Current.HomeInventory, "dry_meadow", 1, revision));
            Assert.Equal(DeployBlocked, error.Message);
            store.SaveHomeInventory(store.Current.HomeInventory, revision);
            Assert.NotNull(store.PrepareSiege(store.Current.HomeInventory, revision + 1).ActiveSiege);
        }

        // ---- preparing ----

        [Fact]
        public void PreparingEscrowsOnlyWhatIsCarriedAndKeepsTheSiegePending()
        {
            var store = OpenPending(tier: 3);
            var before = store.Current;
            var after = Reopen(store.PrepareSiege(before.HomeInventory, before.CampaignRevision));
            var siege = after.ActiveSiege;
            Assert.Equal((SiegeLedgerStatus.Prepared, SiegeOutcomeKind.None, 3, SiegeKind.ScavengerRaid, 6), (siege.Status, siege.CapturedOutcome, siege.ThreatTier, siege.Kind, siege.Seed));
            Assert.Equal(Text(before.HomeInventory.ToLoadout()), Text(siege.DeployedLoadout));
            Assert.Equal(Text(before.HomeInventory.Stash), Text(after.HomeInventory.Stash));
            Assert.Equal(Text(before.SecurePouch), Text(after.SecurePouch));
            Assert.Empty(after.HomeInventory.PlayerInventory.Slots);
            Assert.Empty(after.HomeInventory.Hotbar.Slots);
            Assert.Equal((100, 50, true, true), (after.Hideout.Heat, after.Hideout.GeneratorFuelUnits, after.Hideout.GeneratorOn, after.Hideout.PreparedEmergencyTreatment));
            Assert.NotNull(after.Hideout.PendingSiege);
            Assert.Equal((20, 0, true, before.Credits), (siege.FuelReserved, siege.FuelConsumed, siege.GeneratorOnAtStart, siege.StartedCredits));
            Assert.Null(siege.CapturedFortifications);
            Assert.Null(siege.CapturedTraps);
        }

        [Fact]
        public void PreparingNeedsAPendingSiegeAndNoLedger()
        {
            var store = Open();
            var home = store.Current.HomeInventory;
            Assert.Throws<InvalidRunTransitionException>(() => store.PrepareSiege(home, 1));
            store.PrepareDeployment(home, "dry_meadow", 1, 1);
            Assert.Throws<InvalidRunTransitionException>(() => store.PrepareSiege(home, 2));
            Assert.Throws<RevisionConflictException>(() => store.PrepareSiege(home, 1));

            store = OpenPending();
            store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            Assert.Throws<InvalidRunTransitionException>(() => store.PrepareSiege(home, store.Current.CampaignRevision));
        }

        [Theory]
        [InlineData(SiegeKind.ScavengerRaid, 0, true, 200, 20)]
        [InlineData(SiegeKind.NightfallSwarm, 0, true, 200, 22)]
        [InlineData(SiegeKind.ScavengerRaid, 2, true, 200, 20)]
        [InlineData(SiegeKind.ScavengerRaid, 3, true, 200, 16)] // 0.8f must not round this up to 17
        [InlineData(SiegeKind.NightfallSwarm, 3, true, 200, 18)]
        [InlineData(SiegeKind.ScavengerRaid, 0, true, 7, 7)]
        [InlineData(SiegeKind.ScavengerRaid, 0, false, 200, 0)]
        [InlineData(SiegeKind.ScavengerRaid, 0, false, 0, 0)]
        public void FuelIsReservedForTheWholeSiege(SiegeKind kind, int engineer, bool on, int fuel, int expected)
        {
            var store = OpenPending(kind: kind, change: p =>
            {
                p.Hideout.PerkRanks["engineer"] = engineer;
                p.Hideout.GeneratorOn = on;
                p.Hideout.GeneratorFuelUnits = fuel;
            });
            var after = store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            Assert.Equal((expected, fuel, on), (after.ActiveSiege.FuelReserved, after.Hideout.GeneratorFuelUnits, after.Hideout.GeneratorOn));
        }

        [Fact]
        public void TheRewardFollowsTheSeedAndTheCatalog()
        {
            Assert.Equal("wood x3, nail x8, bandages x1", Contents(1, 0));
            Assert.Equal("wood x3, nail x8, bandages x1, junk x2, ammo_single_shotgun x2", Contents(2, 0));
            Assert.Equal("wood x3, nail x8, bandages x1, junk x2, beartrap x1", Contents(2, 2));
            Assert.Equal("wood x3, nail x8, bandages x1, junk x2, ammo_single_shotgun x2, gasoline x1, bandages_alcohol x1", Contents(3, 1));
            var manifest = Manifest(3, 1);
            Assert.All(manifest, i => Assert.Equal((ItemOrigin.Standard, -1f), (i.Origin, i.Durability)));
            Assert.Equal(manifest.Count, manifest.Concat(Manifest(3, 1)).Select(i => i.InstanceId).Distinct().Count() / 2);
            Assert.Empty(SiegeSettlementCalculator.BuildRewardManifest(new PendingSiegeRecord { ThreatTier = 3 }, new ContentCatalog()));

            List<SerializedItem> Manifest(int tier, int seed) => SiegeSettlementCalculator.BuildRewardManifest(new PendingSiegeRecord { ThreatTier = tier, Seed = seed }, _catalog);
            string Contents(int tier, int seed) => string.Join(", ", Manifest(tier, seed).Select(i => $"{i.TypeId} x{i.Amount}"));
        }

        // ---- mirror ----

        [Theory]
        [InlineData("activate")]
        [InlineData("checkpoint")]
        [InlineData("capture")]
        public void EveryIrreversibleStepReachesTheBackup(string step)
        {
            var store = Reach(step, out var id);
            Do(store, step, id);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
            Assert.False(store.Current.ActiveSiege.CheckpointMirrorPending);
            var expected = Text(store.Current.ActiveSiege);

            File.Delete(Main);
            store = Open();
            Assert.True(store.RecoveredFromBackup);
            Assert.Contains($"holds siege '{id}' as", store.BackupRecoveryDetail);
            Assert.Equal(expected, Text(store.Current.ActiveSiege));
            store.RecoverInterruptedSiege(_catalog, out var report);
            Assert.Equal(step == "capture" ? SiegeOutcomeKind.Victory : SiegeOutcomeKind.Defeat, report.Outcome); // never Refunded
        }

        [Theory]
        [InlineData("activate", false)]
        [InlineData("checkpoint", false)]
        [InlineData("capture", false)]
        [InlineData("activate", true)]
        [InlineData("checkpoint", true)]
        [InlineData("capture", true)]
        public void ABlockedBackupLeavesTheSiegeMirrorPending(string step, bool restart)
        {
            var store = Reach(step, out var id);
            var before = store.Current.CampaignRevision;
            FileStream block = null;
            store.FaultInjector = b =>
            {
                if (b == WriteBoundary.BeforeBackupMirror && block == null)
                    block = new FileStream(Previous, FileMode.Open, FileAccess.Read, FileShare.Read);
                return false;
            };
            try
            {
                Assert.True(Do(store, step, id).ActiveSiege.CheckpointMirrorPending);
                Assert.True(store.Current.ActiveSiege.CheckpointMirrorPending);
                Assert.ThrowsAny<Exception>(() => store.RetryPendingCheckpointMirror());
            }
            finally
            {
                block?.Dispose();
            }

            if (restart)
                store = Open(); // finds the backup behind, and finishes the copy
            else
                Assert.False(store.RetryPendingCheckpointMirror().ActiveSiege.CheckpointMirrorPending);
            Assert.False(store.Current.ActiveSiege.CheckpointMirrorPending);
            Assert.Equal(before + 1, store.Current.CampaignRevision);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
        }

        [Fact]
        public void AMirrorFlagInTheFileIsHonouredAndCleared()
        {
            var store = Reach("checkpoint", out _);
            Edit(json => json["ActiveSiege"]["CheckpointMirrorPending"] = true);
            store = Open();
            Assert.False(store.Current.ActiveSiege.CheckpointMirrorPending);
            Assert.Equal(File.ReadAllBytes(Main), File.ReadAllBytes(Previous));
        }

        [Fact]
        public void TheRecoveryDetailNamesALostSiege()
        {
            var store = Reach("capture", out var id);
            Do(store, "capture", id);
            Edit(json => json["CampaignRevision"] = 0);
            Assert.Contains($"held siege '{id}' as OutcomeCaptured", Open().BackupRecoveryDetail);
            Assert.Contains("OutcomeCaptured (Victory)", _open.BackupRecoveryDetail);
        }

        // ---- steps ----

        [Fact]
        public void StepsOnlyWorkInOrder()
        {
            var store = OpenPending();
            store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            var id = store.Current.ActiveSiege.SiegeId;
            Refused(() => store.CheckpointSiege(id, null, null, 0, 0f, 0, Revision()));
            Refused(() => Capture(store, id, SiegeOutcomeKind.Victory));
            Refused(() => Capture(store, id, SiegeOutcomeKind.Defeat));
            Refused(() => store.CommitSiegeSettlement(id, _catalog, Revision(), out _));
            Refused(() => store.CommitSiegeActive("other", Revision()));

            store.CommitSiegeActive(id, Revision());
            var active = Revision();
            Assert.Equal(active, store.CommitSiegeActive(id, 0).CampaignRevision); // a repeat
            Refused(() => Capture(store, id, SiegeOutcomeKind.Refunded));
            Refused(() => store.CheckpointSiege("other", null, null, 0, 0f, 0, Revision()));
            Assert.Throws<RevisionConflictException>(() => store.CheckpointSiege(id, null, null, 0, 0f, 0, active - 1));
            Assert.Throws<ArgumentNullException>(() => store.CaptureSiegeOutcome(new SiegeOutcomeCapture { SiegeId = id, Outcome = SiegeOutcomeKind.Victory }, active));

            Capture(store, id, SiegeOutcomeKind.Defeat);
            var captured = Revision();
            Assert.Equal(captured, Capture(store, id, SiegeOutcomeKind.Defeat).CampaignRevision); // a repeat
            Refused(() => Capture(store, id, SiegeOutcomeKind.Victory));
            Refused(() => store.CommitSiegeActive(id, captured));
            Refused(() => store.CheckpointSiege(id, null, null, 0, 0f, 0, captured));

            long Revision() => store.Current.CampaignRevision;
            void Refused(Action step)
            {
                var before = Revision();
                Assert.Throws<InvalidRunTransitionException>(step);
                Assert.Equal(before, Revision());
            }
        }

        [Fact]
        public void CheckpointsKeepBarricadesUntilTheNextOnes()
        {
            var store = OpenActive(out var id);
            Assert.Null(store.Current.ActiveSiege.CapturedBarricades);
            store.CheckpointSiege(id, null, null, 0, 1f, 0, store.Current.CampaignRevision, new Dictionary<string, int> { ["built/barricade_logs/1"] = 44 });
            store.CheckpointSiege(id, null, null, 0, 2f, 0, store.Current.CampaignRevision);
            Assert.Equal(44, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Main)).ActiveSiege.CapturedBarricades["built/barricade_logs/1"]);
            foreach (var bad in new[] { new Dictionary<string, int> { ["built/barricade_logs/1"] = -1 }, new Dictionary<string, int> { ["shelf"] = 1 } })
                Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, null, null, 0, 3f, 0, store.Current.CampaignRevision, bad));
        }

        [Fact]
        public void DirtIsKeptAndCheckedLikeTheRest()
        {
            var store = OpenActive(out var id);
            Assert.Null(store.Current.Hideout.Mess);
            HideoutMessRecord Dirt(string mess, float x) => new HideoutMessRecord { Id = mess, Kind = "blood", X = x, Z = 5f };
            store.CheckpointSiege(id, null, null, 0, 1f, 0, store.Current.CampaignRevision, null, null, new List<HideoutMessRecord> { Dirt("trace/1", 7f) });
            store.CheckpointSiege(id, null, null, 0, 2f, 0, store.Current.CampaignRevision);
            Assert.Equal(7f, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Main)).ActiveSiege.CapturedMess.Single().X);
            foreach (var bad in new[] { new[] { Dirt("a", float.NaN) }, new[] { Dirt("a", 1f), Dirt("a", 2f) }, new[] { new HideoutMessRecord { Id = "a" } } })
            {
                Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, null, null, 0, 3f, 0, store.Current.CampaignRevision, null, null, bad.ToList()));
            }
            store = OpenPending();
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.Mess = new List<HideoutMessRecord> { Dirt("a", 1f), Dirt("a", 2f) }; return p; }, store.Current.CampaignRevision));
            store.ApplyProfileMutation(p => { p.Hideout.Mess = new List<HideoutMessRecord> { Dirt("hall/1", 9f) }; return p; }, store.Current.CampaignRevision);
            Assert.Equal(9f, JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Main)).Hideout.Mess.Single().X);
        }

        [Fact]
        public void CheckpointsTellNothingCapturedFromNothingLeft()
        {
            var store = OpenActive(out var id);
            Check(-5, null, null);
            Assert.Null(Siege().CapturedFortifications);
            Assert.Null(Siege().CapturedTraps);
            Assert.Equal((1L, 0), (Siege().DamageRevision, Siege().FuelConsumed));

            Check(999, Forts(), Traps());
            Assert.Equal((2L, 20), (Siege().DamageRevision, Siege().FuelConsumed)); // not more than was reserved
            Check(3, null, new List<HideoutTrapRecord>());
            Assert.Equal(Text(Forts()), Text(Siege().CapturedFortifications)); // kept
            Assert.Empty(Siege().CapturedTraps);
            Assert.Equal((3L, 3, 12f, 4), (Siege().DamageRevision, Siege().FuelConsumed, Siege().SurvivalSeconds, Siege().EnemiesDefeated));

            Capture(store, id, SiegeOutcomeKind.Defeat);
            Assert.Equal(Text(Forts()), Text(Siege().CapturedFortifications));
            Assert.Empty(Siege().CapturedTraps);

            void Check(int fuel, List<HideoutFortificationRecord> forts, List<HideoutTrapRecord> traps) =>
                store.CheckpointSiege(id, forts, traps, fuel, 12f, 4, store.Current.CampaignRevision);
            ActiveSiegeLedger Siege() => JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(Main)).ActiveSiege;
        }

        [Theory]
        [InlineData("stash")]
        [InlineData("pouch")]
        [InlineData("overflow")]
        public void ASurvivorThatIsAlsoStoredIsRejected(string place)
        {
            var store = OpenActive(out var id);
            var survivors = store.Current.ActiveSiege.DeployedLoadout.Clone();
            InventoryOperations.SetSlot(survivors.PlayerInventory, 11, new SerializedItem { InstanceId = place + "-item", TypeId = "rag" });
            var before = File.ReadAllBytes(Main);
            foreach (var outcome in new[] { SiegeOutcomeKind.Victory, SiegeOutcomeKind.Defeat })
                Assert.Throws<InvalidRunTransitionException>(() => Capture(store, id, outcome, survivors));
            Assert.Equal(before, File.ReadAllBytes(Main));
        }

        // ---- settlement ----

        [Fact]
        public void AVictoryBringsTheSurvivorsAndTheRewardHome()
        {
            var store = OpenActive(out var id, tier: 3);
            var before = store.Current;
            var survivors = before.ActiveSiege.DeployedLoadout.Clone();
            InventoryOperations.RemoveByInstanceId(survivors.PlayerInventory, "carried-rag", 1); // one was used
            InventoryOperations.SetSlot(survivors.PlayerInventory, 5, new SerializedItem { InstanceId = "found", TypeId = "pills", Origin = ItemOrigin.FoundInRaid });
            Capture(store, id, SiegeOutcomeKind.Victory, survivors, Forts(), new List<HideoutTrapRecord>(), 20);
            store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out var report);
            var revision = store.Current.CampaignRevision;
            store.CommitSiegeSettlement(id, _catalog, 0, out var again);
            Assert.Equal(revision, store.Current.CampaignRevision);

            var after = Open().Current;
            Assert.Null(after.ActiveSiege);
            Assert.Null(after.Hideout.PendingSiege);
            Assert.Equal((0, 30, true, true), (after.Hideout.Heat, after.Hideout.GeneratorFuelUnits, after.Hideout.GeneratorOn, after.Hideout.PreparedEmergencyTreatment));
            Assert.Equal((before.Credits + 780, before.Standing + 1, before.Hideout.RawEssence + 2), (after.Credits, after.Standing, after.Hideout.RawEssence));
            Assert.Equal(Text(Forts()), Text(after.Hideout.Fortifications));
            Assert.Empty(after.Hideout.PlacedTraps);
            Assert.Equal(1, InventoryOperations.FindByInstanceId(after.HomeInventory, "carried-rag").Amount);
            Assert.Equal(ItemOrigin.Standard, InventoryOperations.FindByInstanceId(after.HomeInventory, "found").Origin);
            Assert.Null(InventoryOperations.FindByInstanceId(after.HomeInventory, "issued-axe"));
            Assert.Equal(string.Empty, after.ActiveRecoveryKitId);
            Assert.Equal(Text(before.SecurePouch), Text(after.SecurePouch));
            foreach (var item in before.ActiveSiege.RewardManifest)
                Assert.Equal(item.Amount, Count(after, item.TypeId) - Count(before, item.TypeId));
            Assert.Equal((1, 7, 3), (report.ReclaimedIssuedCount, report.RewardItems.Count, report.RecoveredItems.Count));
            Assert.Equal((780, 1, 2, 0, 20, 3, 4), (report.CreditsDelta, report.StandingDelta, report.RawEssenceEarned, report.HeatAfter, report.FuelConsumed, report.ThreatTier, report.EnemiesDefeated));
            Assert.Equal((780, 1, 2, 0, 20, 3, 4), (again.CreditsDelta, again.StandingDelta, again.RawEssenceEarned, again.HeatAfter, again.FuelConsumed, again.ThreatTier, again.EnemiesDefeated));
            Assert.Equal(("POWERED DEFENSE +60 CR", "POWERED DEFENSE +60 CR"), (report.BonusNotes, again.BonusNotes)); // 50 fuel, 20 burnt
            Assert.Equal(SiegeOutcomeKind.Victory, Assert.Single(after.CompletedSieges).Outcome);
            AssertUniqueIds(after);
        }

        [Fact]
        public void ARewardThatDoesNotFitWaitsInTheOverflow()
        {
            var store = OpenPending(tier: 3, change: p =>
            {
                for (var i = 0; i < p.HomeInventory.Stash.Capacity; i++)
                {
                    if (p.HomeInventory.Stash.Slots.All(s => s.Index != i))
                        InventoryOperations.SetSlot(p.HomeInventory.Stash, i, new SerializedItem { TypeId = "toolbox" });
                }
            });
            store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            var before = store.Current;
            var id = before.ActiveSiege.SiegeId;
            store.CommitSiegeActive(id, before.CampaignRevision);
            Capture(store, id, SiegeOutcomeKind.Victory, before.ActiveSiege.DeployedLoadout);
            var after = store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out _);
            Assert.Equal(before.HomeInventory.Stash.Capacity, after.HomeInventory.Stash.Capacity);
            Assert.Contains(after.OverflowItems, i => i.TypeId == "gasoline");
            foreach (var item in before.ActiveSiege.RewardManifest)
                Assert.Equal(item.Amount, Count(after, item.TypeId) - Count(before, item.TypeId));
            AssertUniqueIds(after);
        }

        [Fact]
        public void ADefeatCostsATaxButNeitherCarriedNorStoredItems()
        {
            var store = OpenActive(out var id);
            var before = store.Current;
            // What was used up in the siege stays used up.
            var left = before.ActiveSiege.DeployedLoadout.Clone();
            left.Hotbar.Slots.Clear();
            Capture(store, id, SiegeOutcomeKind.Defeat, left, Forts(), Traps(), 5);
            var after = Reopen(store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out var report));
            Assert.Equal(333, before.Credits);
            Assert.Equal((284, -49, before.Standing, before.Hideout.RawEssence), (after.Credits, report.CreditsDelta, after.Standing, after.Hideout.RawEssence)); // 49.95, rounded down
            Assert.Equal((25, 45, true), (after.Hideout.Heat, after.Hideout.GeneratorFuelUnits, after.Hideout.GeneratorOn));
            Assert.Null(after.Hideout.PendingSiege);
            Assert.Equal(Text(before.HomeInventory.Stash), Text(after.HomeInventory.Stash));
            Assert.Equal(Text(before.SecurePouch), Text(after.SecurePouch));
            Assert.Equal(Text(before.OverflowItems), Text(after.OverflowItems));
            Assert.Equal("carried-rag", Assert.Single(InventoryOperations.EnumerateItems(after.HomeInventory.ToLoadout())).InstanceId);
            Assert.Equal((1, 0), (Places(after, "carried-rag"), Places(after, "carried-toolbox")));
            Assert.Equal(Text(Forts()), Text(after.Hideout.Fortifications));
            Assert.Equal(Text(Traps()), Text(after.Hideout.PlacedTraps));
            Assert.Equal((string.Empty, 1), (after.ActiveRecoveryKitId, report.ReclaimedIssuedCount));
            Assert.Empty(report.LostItems);
            Assert.Single(report.RecoveredItems);
            Assert.Equal(0, report.LostKitValue);
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.Defeat)]
        public void AnEmptyTankSwitchesTheGeneratorOff(SiegeOutcomeKind outcome)
        {
            var store = OpenActive(out var id, change: p => p.Hideout.GeneratorFuelUnits = 9);
            Capture(store, id, outcome, store.Current.ActiveSiege.DeployedLoadout, fuel: 50);
            var after = Reopen(store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out var report));
            Assert.Equal((0, false, 9), (after.Hideout.GeneratorFuelUnits, after.Hideout.GeneratorOn, report.FuelConsumed));
        }

        [Fact]
        public void AKitWithPiecesLeftInTheStashStaysIssued()
        {
            var store = OpenActive(out var id, change: p => InventoryOperations.SetSlot(p.HomeInventory.Stash, 20,
                new SerializedItem { InstanceId = "issued-rest", TypeId = "rag", Origin = ItemOrigin.IssuedRecovery, IssuedKitId = "kit" }));
            Capture(store, id, SiegeOutcomeKind.Defeat);
            Assert.Equal("kit", store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out _).ActiveRecoveryKitId);
        }

        [Fact]
        public void HistoryIsTrimmedButTheLatestSiegeStays()
        {
            var profile = new CampaignProfile { ActiveSiege = new ActiveSiegeLedger { SiegeId = "new", CapturedOutcome = SiegeOutcomeKind.Defeat } };
            for (var i = 0; i < _catalog.Balance.MaxCompletedRunHistory + 5; i++)
                profile.CompletedSieges.Add(new CompletedSiegeRecord { SiegeId = "old-" + i });
            var settled = SiegeSettlementCalculator.Settle(profile, "new", _catalog, out _);
            Assert.Equal(Math.Max(1, _catalog.Balance.MaxCompletedRunHistory), settled.CompletedSieges.Count);
            Assert.Equal("new", settled.CompletedSieges.Last().SiegeId);
            Assert.NotNull(profile.ActiveSiege); // the argument is not modified
        }

        // ---- recovery ----

        [Fact]
        public void WithoutASiegeRecoveryChangesNothing()
        {
            var store = Open();
            Assert.Same(store.Current, store.RecoverInterruptedSiege(_catalog, out var report));
            Assert.Null(report);
        }

        [Fact]
        public void APreparedSiegeIsRefundedAndStaysPending()
        {
            var store = OpenPending();
            var before = store.Current;
            store.PrepareSiege(before.HomeInventory, before.CampaignRevision);
            var after = Open().RecoverInterruptedSiege(_catalog, out var report);
            Assert.Same(_open.Current, after);
            Assert.Equal((SiegeOutcomeKind.Refunded, 0, 0, 100), (report.Outcome, report.FuelConsumed, report.CreditsDelta, report.HeatAfter));
            Assert.Equal(Text(before.HomeInventory), Text(after.HomeInventory));
            Assert.Equal(Text(before.Hideout), Text(after.Hideout));
            Assert.Equal((before.Credits, before.Standing, "kit"), (after.Credits, after.Standing, after.ActiveRecoveryKitId));
            Assert.Null(after.ActiveSiege);
            Assert.Equal(SiegeOutcomeKind.Refunded, Assert.Single(after.CompletedSieges).Outcome);
            // And it can be fought after all.
            Assert.NotNull(_open.PrepareSiege(after.HomeInventory, after.CampaignRevision).ActiveSiege);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnActiveSiegeIsLostWithTheDamageOfTheLastCheckpoint(bool checkpoint)
        {
            var store = OpenActive(out var id, change: p => p.Hideout.PlacedTraps.Add(Trap("standing")));
            var before = store.Current;
            if (checkpoint)
                store.CheckpointSiege(id, Forts(), new List<HideoutTrapRecord>(), 2, 30f, 5, store.Current.CampaignRevision);
            var after = Open().RecoverInterruptedSiege(_catalog, out var report);
            Assert.Equal((SiegeOutcomeKind.Defeat, 20, 30), (report.Outcome, report.FuelConsumed, after.Hideout.GeneratorFuelUnits)); // all that was reserved
            Assert.Equal(checkpoint ? Text(Forts()) : Text(before.Hideout.Fortifications), Text(after.Hideout.Fortifications));
            Assert.Equal(checkpoint ? 0 : 1, after.Hideout.PlacedTraps.Count);
            Assert.Equal((25, 284, checkpoint ? 5 : 0), (after.Hideout.Heat, after.Credits, report.EnemiesDefeated));
            Assert.Equal(Text(before.HomeInventory.Stash), Text(after.HomeInventory.Stash));
        }

        [Fact]
        public void ACapturedOutcomeIsSettledAsItIs()
        {
            var store = OpenActive(out var id);
            Capture(store, id, SiegeOutcomeKind.Victory, store.Current.ActiveSiege.DeployedLoadout, fuel: 1);
            var after = Open().RecoverInterruptedSiege(_catalog, out var report);
            Assert.Equal((SiegeOutcomeKind.Victory, 1, 0), (report.Outcome, report.FuelConsumed, after.Hideout.Heat));
        }

        // ---- validation ----

        public static IEnumerable<object[]> BadFortifications()
        {
            var cases = new[]
            {
                "FixtureId=\"\"", "FixtureId=null", "Kind=\"wall\"", "Kind=\"Door\"", "Kind=1", "DoorHealth=61", "DoorHealth=-1", "DoorHealth=1.5",
                "MaxDoorHealth=-1", "MaxDoorHealth=\"60\"", "Barricaded=1", "BarricadeHealth=0", "BarricadeHealth=181", "BarricadeHealth=-1", "MaxBarricadeHealth=181",
                "MaxBarricadeHealth=-1", "Barricaded=false", "DoorDestroyed=true", "DoorDestroyed=true;Barricaded=false;BarricadeHealth=0",
                "Kind=\"window\"", "Kind=\"window\";DoorHealth=0", "Kind=\"window\";DoorHealth=0;MaxDoorHealth=0;DoorDestroyed=true;Barricaded=false;BarricadeHealth=0",
                "BarricadePlayerBuilt=null"
            };
            return cases.Select(c => new object[] { c });
        }

        [Theory]
        [MemberData(nameof(BadFortifications))]
        public void ABadFortificationIsRejectedEverywhere(string change)
        {
            var good = JObject.FromObject(Forts()[0]);
            RejectList("Fortifications", new JArray(Changed(good, change)));
        }

        [Theory]
        [InlineData("TrapId=\"\"")]
        [InlineData("TypeId=\"mine\"")]
        [InlineData("TypeId=\"BearTrap\"")]
        [InlineData("WorldX=\"NaN\"")]
        [InlineData("WorldY=\"Infinity\"")]
        [InlineData("WorldZ=\"-Infinity\"")]
        [InlineData("RotationY=null")]
        [InlineData("RotationY=1e39")]
        [InlineData("Triggered=true")]
        [InlineData("Armed=\"yes\"")]
        public void ABadTrapIsRejectedEverywhere(string change)
        {
            RejectList("PlacedTraps", new JArray(Changed(JObject.FromObject(Trap("t")), change)));
        }

        [Fact]
        public void ListsAreCheckedAsAWhole()
        {
            var fort = JObject.FromObject(Forts()[0]);
            var trap = JObject.FromObject(Trap("t"));
            RejectList("Fortifications", new JArray(fort, fort));
            RejectList("Fortifications", new JArray(fort, JValue.CreateNull()));
            RejectList("PlacedTraps", new JArray(trap, trap));
            RejectList("PlacedTraps", new JArray(JValue.CreateNull()));
            RejectList("PlacedTraps", new JArray(Enumerable.Range(0, 13).Select(i => JObject.FromObject(Trap("t" + i)))));
        }

        [Fact]
        public void MutationsMayNotRemoveAList()
        {
            var store = OpenActive(out var id);
            Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, new List<HideoutFortificationRecord> { null }, null, 0, 0f, 0, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, null, new List<HideoutTrapRecord> { null }, 0, 0f, 0, store.Current.CampaignRevision));
            store.RecoverInterruptedSiege(_catalog, out _);
            var revision = store.Current.CampaignRevision;
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.Fortifications = null; return p; }, revision));
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.PlacedTraps = null; return p; }, revision));
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout = null; return p; }, revision));
            Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout.PlacedTraps.Add(Trap("t", float.NaN)); return p; }, revision));
            Assert.Equal(revision, store.Current.CampaignRevision);
        }

        [Fact]
        public void ValidHideoutsSurviveARoundTrip()
        {
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Hideout.PerkRanks["engineer"] = 2;
                p.Hideout.Fortifications = Forts();
                p.Hideout.Fortifications.Add(new HideoutFortificationRecord { FixtureId = "a later layout", Kind = "window", MaxBarricadeHealth = 260, BarricadeHealth = 260, Barricaded = true });
                p.Hideout.Fortifications.Add(new HideoutFortificationRecord { FixtureId = "gone", Kind = "door", MaxDoorHealth = 60, DoorDestroyed = true, MaxBarricadeHealth = 234 });
                p.Hideout.PlacedTraps = Enumerable.Range(0, 12).Select(i => Trap("t" + i)).ToList();
                return p;
            }, 1);
            var expected = Text(store.Current.Hideout);
            Assert.False(Open().RecoveredFromBackup);
            Assert.Equal(expected, Text(_open.Current.Hideout));
            // Without the perk the same barricades are stronger than allowed.
            Assert.Throws<InvalidOperationException>(() => _open.ApplyProfileMutation(p => { p.Hideout.PerkRanks["engineer"] = 1; return p; }, 2));
        }

        [Theory]
        [InlineData("Kind=0")]
        [InlineData("Kind=3")]
        [InlineData("Kind=null")]
        [InlineData("ThreatTier=0")]
        [InlineData("ThreatTier=4")]
        public void ABadPendingSiegeIsRejectedEverywhere(string change)
        {
            var good = JObject.FromObject(new PendingSiegeRecord { Kind = SiegeKind.ScavengerRaid });
            RejectHideout("PendingSiege", Changed(good, change));
        }

        [Theory]
        [InlineData("SiegeId=\"\"")]
        [InlineData("Kind=0")]
        [InlineData("Kind=9")]
        [InlineData("ThreatTier=0")]
        [InlineData("ThreatTier=4")]
        [InlineData("Status=0;CapturedOutcome=1")]
        [InlineData("Status=0;CapturedOutcome=2")]
        [InlineData("Status=1;CapturedOutcome=2")]
        [InlineData("Status=1;CapturedOutcome=3")]
        [InlineData("Status=2;CapturedOutcome=0")]
        [InlineData("Status=2;CapturedOutcome=1")] // a victory without survivors
        [InlineData("Status=3;CapturedOutcome=2")]
        [InlineData("Status=7")]
        [InlineData("FuelReserved=-1")]
        [InlineData("FuelConsumed=-1")]
        [InlineData("DeployedLoadout=null")]
        [InlineData("DeployedLoadout={}")]
        [InlineData("CapturedSurvivors={}")]
        [InlineData("CapturedFortifications=[null]")]
        [InlineData("CapturedFortifications=[{}]")]
        [InlineData("CapturedTraps=[{}]")]
        [InlineData("RewardManifest=null")]
        [InlineData("RewardManifest=[{}]")]
        public void ABadActiveSiegeIsRejectedInTheFile(string change)
        {
            var store = OpenActive(out _);
            var revision = store.Current.CampaignRevision;
            Edit(json => json["ActiveSiege"] = Changed((JObject)json["ActiveSiege"], change));
            Assert.True(Open().RecoveredFromBackup);
            Assert.Equal((revision, SiegeLedgerStatus.Active), (_open.Current.CampaignRevision, _open.Current.ActiveSiege.Status));
        }

        [Theory]
        [InlineData("Status")]
        [InlineData("DeployedLoadout")]
        [InlineData("CapturedSurvivors")]
        [InlineData("CapturedFortifications")]
        [InlineData("CapturedTraps")]
        [InlineData("RewardManifest")]
        [InlineData("FuelReserved")]
        public void AnActiveSiegeMustBeComplete(string property)
        {
            OpenActive(out _);
            Edit(json => ((JObject)json["ActiveSiege"]).Remove(property));
            Assert.True(Open().RecoveredFromBackup);
        }

        [Fact]
        public void ABadCheckpointOrCaptureIsNotWritten()
        {
            var store = OpenActive(out var id);
            var before = File.ReadAllBytes(Main);
            var forts = Forts();
            forts[0].BarricadeHealth = 999;
            var traps = Traps();
            traps[0].WorldX = float.PositiveInfinity;
            Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, forts, null, 0, 0f, 0, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() => store.CheckpointSiege(id, null, traps, 0, 0f, 0, store.Current.CampaignRevision));
            Assert.Throws<InvalidOperationException>(() => Capture(store, id, SiegeOutcomeKind.Defeat, null, forts));
            Assert.Throws<InvalidOperationException>(() => Capture(store, id, SiegeOutcomeKind.Defeat, null, null, traps));
            Assert.Equal(before, File.ReadAllBytes(Main));
        }

        // ---- crashes ----

        public static IEnumerable<object[]> Crashes()
        {
            return from outcome in new[] { SiegeOutcomeKind.Victory, SiegeOutcomeKind.Defeat }
                   from boundary in WriteBoundary.All.Concat(WriteBoundary.Mirror)
                   from loseMain in new[] { false, true }
                   select new object[] { outcome, boundary, loseMain };
        }

        /// <summary>
        /// Crashes in every step of a siege at the given point and carries on afterwards. With loseMain, campaign.json
        /// also disappears once each step has been acknowledged. Either way the siege must end exactly once.
        /// </summary>
        [Theory]
        [MemberData(nameof(Crashes))]
        public void ACrashInEveryStepSettlesTheSiegeExactlyOnce(SiegeOutcomeKind outcome, string boundary, bool loseMain)
        {
            var store = OpenPending();
            var start = store.Current;
            var mirrored = WriteBoundary.Mirror.Contains(boundary);
            var won = outcome == SiegeOutcomeKind.Victory;

            if (!mirrored)
                Crash(() => store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision));
            // What was carried is in exactly one place, whichever revision survived.
            Assert.Equal(1, Places(store.Current, "carried-rag"));
            Assert.NotNull(store.Current.Hideout.PendingSiege);
            if (store.Current.ActiveSiege == null)
                store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            var id = store.Current.ActiveSiege.SiegeId;
            var reward = Text(store.Current.ActiveSiege.RewardManifest);

            Crash(() => store.CommitSiegeActive(id, store.Current.CampaignRevision));
            store.CommitSiegeActive(id, store.Current.CampaignRevision);
            Lose();
            Assert.Equal(SiegeLedgerStatus.Active, store.Current.ActiveSiege.Status);

            Crash(() => Checkpoint(store, id));
            Assert.Equal(SiegeLedgerStatus.Active, store.Current.ActiveSiege.Status);
            Checkpoint(store, id);
            Lose();
            Assert.Equal(Text(Forts()), Text(store.Current.ActiveSiege.CapturedFortifications));

            Crash(() => Finish());
            Finish();
            Lose();
            Assert.Equal((SiegeLedgerStatus.OutcomeCaptured, outcome), (store.Current.ActiveSiege.Status, store.Current.ActiveSiege.CapturedOutcome));
            Assert.Equal(reward, Text(store.Current.ActiveSiege.RewardManifest)); // never rolled again

            if (!mirrored)
                Crash(() => store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out _));
            store.CommitSiegeSettlement(id, _catalog, store.Current.CampaignRevision, out _);
            Lose(); // settlement is not mirrored, but the backup holds everything needed to repeat it
            store.RecoverInterruptedSiege(_catalog, out _);
            store.CommitSiegeSettlement(id, _catalog, 0, out var report);

            var end = Open().Current;
            Assert.Equal(outcome, report.Outcome);
            Assert.Equal(id, Assert.Single(end.CompletedSieges).SiegeId);
            Assert.Null(end.ActiveSiege);
            Assert.Null(end.Hideout.PendingSiege);
            Assert.Equal((won ? 633 : 284, won ? 0 : 25, 43), (end.Credits, end.Hideout.Heat, end.Hideout.GeneratorFuelUnits));
            Assert.Equal(1, Places(end, "carried-rag"));
            Assert.Equal(won ? 3 : 0, Count(end, "wood") - Count(start, "wood"));
            Assert.Equal(Text(start.SecurePouch), Text(end.SecurePouch));
            AssertUniqueIds(end);

            void Finish() => Capture(store, id, outcome, won ? store.Current.ActiveSiege.DeployedLoadout : null, Forts(), Traps(), 7);

            void Crash(Action step)
            {
                store.FaultInjector = b => b == boundary;
                Assert.Throws<SimulatedCrashException>(step);
                store = Open();
            }

            void Lose()
            {
                if (!loseMain)
                    return;
                File.Delete(Main);
                store = Open();
            }
        }

        public static IEnumerable<object[]> RecoveryCrashes()
        {
            return from status in new[] { SiegeLedgerStatus.Prepared, SiegeLedgerStatus.Active, SiegeLedgerStatus.OutcomeCaptured }
                   from boundary in WriteBoundary.All
                   select new object[] { status, boundary };
        }

        [Theory]
        [MemberData(nameof(RecoveryCrashes))]
        public void ACrashDuringRecoveryChangesNothingAboutItsResult(SiegeLedgerStatus status, string boundary)
        {
            var store = OpenPending();
            store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision);
            var id = store.Current.ActiveSiege.SiegeId;
            if (status != SiegeLedgerStatus.Prepared)
                store.CommitSiegeActive(id, store.Current.CampaignRevision);
            if (status == SiegeLedgerStatus.OutcomeCaptured)
                Capture(store, id, SiegeOutcomeKind.Victory, store.Current.ActiveSiege.DeployedLoadout);

            store.FaultInjector = b => b == boundary;
            Assert.Throws<SimulatedCrashException>(() => store.RecoverInterruptedSiege(_catalog, out _));
            Open().RecoverInterruptedSiege(_catalog, out _);
            var end = Open().Current;
            var expected = status == SiegeLedgerStatus.Prepared ? (SiegeOutcomeKind.Refunded, 333, 100)
                : status == SiegeLedgerStatus.Active ? (SiegeOutcomeKind.Defeat, 284, 25)
                : (SiegeOutcomeKind.Victory, 633, 0);
            Assert.Equal(expected, (Assert.Single(end.CompletedSieges).Outcome, end.Credits, end.Hideout.Heat));
            Assert.Equal(1, Places(end, "carried-rag"));
            Assert.Null(end.ActiveSiege);
        }

        // ---- helpers ----

        private JsonCampaignStore Open()
        {
            _open?.Dispose();
            var store = _open = new JsonCampaignStore(_dir);
            store.LoadOrCreate(_catalog);
            return store;
        }

        private CampaignProfile Reopen(CampaignProfile written)
        {
            var expected = Text(written);
            Assert.Equal(expected, Text(Open().Current));
            Assert.False(_open.RecoveredFromBackup);
            return _open.Current;
        }

        /// <summary>A fresh campaign at the heat limit, with something in every place an item can be.</summary>
        private JsonCampaignStore OpenPending(int tier = 1, SiegeKind kind = SiegeKind.ScavengerRaid, Action<CampaignProfile> change = null)
        {
            _open?.Dispose();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
            var store = Open();
            store.ApplyProfileMutation(p =>
            {
                p.Credits = 333;
                p.Standing = 4;
                p.ActiveRecoveryKitId = "kit";
                p.Hideout.Heat = 100;
                p.Hideout.PendingSiege = new PendingSiegeRecord { Kind = kind, ThreatTier = tier, Seed = 4 | 2 };
                p.Hideout.GeneratorOn = true;
                p.Hideout.PreparedEmergencyTreatment = true;
                p.HomeInventory.PlayerInventory.Slots.Clear();
                p.HomeInventory.Hotbar.Slots.Clear();
                InventoryOperations.SetSlot(p.HomeInventory.PlayerInventory, 0, new SerializedItem { InstanceId = "carried-rag", TypeId = "rag", Amount = 2 });
                InventoryOperations.SetSlot(p.HomeInventory.PlayerInventory, 1, new SerializedItem { InstanceId = "issued-axe", TypeId = "axe", Origin = ItemOrigin.IssuedRecovery, IssuedKitId = "kit" });
                InventoryOperations.SetSlot(p.HomeInventory.Hotbar, 0, new SerializedItem { InstanceId = "carried-toolbox", TypeId = "toolbox" });
                InventoryOperations.SetSlot(p.HomeInventory.Stash, 23, new SerializedItem { InstanceId = "stash-item", TypeId = "rag" });
                InventoryOperations.SetSlot(p.SecurePouch, 0, new SerializedItem { InstanceId = "pouch-item", TypeId = "pills" });
                p.OverflowItems.Add(new SerializedItem { InstanceId = "overflow-item", TypeId = "rag" });
                change?.Invoke(p);
                return p;
            }, 1);
            return store;
        }

        private JsonCampaignStore OpenActive(out string id, int tier = 1, Action<CampaignProfile> change = null)
        {
            var store = OpenPending(tier, change: change);
            id = store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision).ActiveSiege.SiegeId;
            store.CommitSiegeActive(id, store.Current.CampaignRevision);
            return store;
        }

        private JsonCampaignStore Reach(string step, out string id)
        {
            if (step != "activate")
                return OpenActive(out id);
            var store = OpenPending();
            id = store.PrepareSiege(store.Current.HomeInventory, store.Current.CampaignRevision).ActiveSiege.SiegeId;
            return store;
        }

        private static CampaignProfile Do(JsonCampaignStore store, string step, string id)
        {
            return step == "activate" ? store.CommitSiegeActive(id, store.Current.CampaignRevision)
                : step == "checkpoint" ? Checkpoint(store, id)
                : Capture(store, id, SiegeOutcomeKind.Victory, store.Current.ActiveSiege.DeployedLoadout);
        }

        private static CampaignProfile Checkpoint(JsonCampaignStore store, string id)
        {
            return store.CheckpointSiege(id, Forts(), Traps(), 2, 30f, 1, store.Current.CampaignRevision);
        }

        private static CampaignProfile Capture(JsonCampaignStore store, string id, SiegeOutcomeKind outcome, LoadoutSnapshot survivors = null,
            List<HideoutFortificationRecord> forts = null, List<HideoutTrapRecord> traps = null, int fuel = 0)
        {
            return store.CaptureSiegeOutcome(new SiegeOutcomeCapture
            {
                SiegeId = id, Outcome = outcome, Fortifications = forts, Traps = traps, FuelConsumed = fuel, SurvivalSeconds = 60f, EnemiesDefeated = 4,
                SurvivingLoadout = survivors ?? (outcome == SiegeOutcomeKind.Victory ? new LoadoutSnapshot() : null)
            }, store.Current.CampaignRevision);
        }

        private string Extract(JsonCampaignStore store, string sector, CapturedRaidFacts facts, out RaidSummaryReport report)
        {
            var id = store.PrepareDeployment(store.Current.HomeInventory, sector, 1, store.Current.CampaignRevision).ActiveRun.RunId;
            store.CommitRaidActive(id, store.Current.CampaignRevision);
            store.CaptureOutcome(new RunOutcomeCapture { RunId = id, Outcome = RunOutcomeKind.Extracted, Facts = facts, SurvivingInventory = store.Current.ActiveRun.DeployedLoadout }, store.Current.CampaignRevision);
            store.CommitSettlement(id, _catalog, store.Current.CampaignRevision, out report);
            return id;
        }

        private static CampaignProfile RunProfile(string runId, RunOutcomeKind outcome, int heat, string sector = "silent_forest")
        {
            var profile = new CampaignProfile
            {
                ActiveRun = new ActiveRunLedger { RunId = runId, SectorId = sector, Status = RunLedgerStatus.OutcomeCaptured, CapturedOutcome = outcome, CapturedInventory = new LoadoutSnapshot() }
            };
            profile.Hideout.Heat = heat;
            return profile;
        }

        /// <summary>Valid damage: a barricaded door that was hit, and a window that lost its boards.</summary>
        private static List<HideoutFortificationRecord> Forts() => new List<HideoutFortificationRecord>
        {
            new HideoutFortificationRecord { FixtureId = Door, Kind = "door", DoorHealth = 60, MaxDoorHealth = 60, Barricaded = true, BarricadeHealth = 90, MaxBarricadeHealth = 180, BarricadePlayerBuilt = true },
            new HideoutFortificationRecord { FixtureId = Window, Kind = "window", MaxBarricadeHealth = 200 }
        };

        private static List<HideoutTrapRecord> Traps() => new List<HideoutTrapRecord> { new HideoutTrapRecord { TrapId = "sprung", TypeId = "beartrap", Armed = false, Triggered = true } };

        private static HideoutTrapRecord Trap(string id, float x = 1.5f) => new HideoutTrapRecord { TrapId = id, TypeId = "chainTrap", WorldX = x };

        private static JObject Changed(JObject source, string change)
        {
            var copy = (JObject)source.DeepClone();
            foreach (var part in change.Split(';'))
            {
                var at = part.IndexOf('=');
                Assert.True(copy.ContainsKey(part.Substring(0, at)));
                copy[part.Substring(0, at)] = JToken.Parse(part.Substring(at + 1));
            }
            return copy;
        }

        /// <summary>The list must be refused at home, and in a siege's captured state.</summary>
        private void RejectList(string name, JArray list)
        {
            RejectHideout(name, list);
            OpenActive(out _);
            Edit(json => json["ActiveSiege"][name == "Fortifications" ? "CapturedFortifications" : "CapturedTraps"] = list);
            Assert.True(Open().RecoveredFromBackup);
        }

        /// <summary>Must be refused in the file, and, if a model can hold it at all, by a mutation.</summary>
        private void RejectHideout(string name, JToken value)
        {
            var store = OpenPending();
            HideoutState bad = null;
            try
            {
                var json = JObject.FromObject(store.Current.Hideout);
                json[name] = value;
                bad = json.ToObject<HideoutState>(JsonSerializer.Create(new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace }));
                // Some mistakes, such as a number stored as text, only exist in the file.
                if (!JToken.DeepEquals(JObject.Parse(Text(bad))[name], value))
                    bad = null;
            }
            catch (JsonException)
            {
            }
            if (bad != null)
                Assert.Throws<InvalidOperationException>(() => store.ApplyProfileMutation(p => { p.Hideout = bad; return p; }, 2));

            Edit(json => json["Hideout"][name] = value);
            Assert.True(Open().RecoveredFromBackup);
            Assert.Equal(1, _open.Current.CampaignRevision);
        }

        private void Edit(Action<JObject> change)
        {
            var json = JObject.Parse(File.ReadAllText(Main));
            change(json);
            File.WriteAllText(Main, json.ToString());
        }

        private static int Places(CampaignProfile profile, string instanceId)
        {
            return InventoryOperations.EnumerateOwned(profile).Concat(InventoryOperations.EnumerateItems(profile.ActiveSiege?.DeployedLoadout)).Count(i => i.InstanceId == instanceId);
        }

        private static int Count(CampaignProfile profile, string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(profile), typeId);

        private static void AssertUniqueIds(CampaignProfile profile)
        {
            var ids = InventoryOperations.EnumerateOwned(profile).Select(i => i.InstanceId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        private static string Text(object value) => JsonConvert.SerializeObject(value);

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
