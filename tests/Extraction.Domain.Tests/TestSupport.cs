using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;

namespace DarkwoodExtraction.Domain.Tests
{
    internal static class Content
    {
        public static string Directory { get; } = Find();

        public static ContentCatalog Load()
        {
            return ContentCatalogLoader.LoadFromDirectory(Directory);
        }

        private static string Find()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DarkwoodExtraction.sln")))
                    return Path.Combine(dir.FullName, "content");
            }
            throw new DirectoryNotFoundException("Repository root not found above " + AppContext.BaseDirectory);
        }
    }

    internal static class Make
    {
        public static SerializedItem Item(string typeId, int amount = 1, ItemOrigin origin = ItemOrigin.Standard, float durability = -1f, int ammo = 0)
        {
            return new SerializedItem { TypeId = typeId, Amount = amount, Origin = origin, Durability = durability, Ammo = ammo };
        }

        public static CampaignProfile Profile(int credits, string merchantId = "wolfman")
        {
            return new CampaignProfile { CampaignRevision = 1, Credits = credits, MerchantState = { ActiveMerchantId = merchantId } };
        }

        /// <summary>A profile with the capacities of a new campaign: 44 stash, 12 backpack and 3 hotbar slots.</summary>
        public static CampaignProfile NewCampaign(int credits)
        {
            var profile = Profile(credits);
            profile.HomeInventory.Stash = SerializedInventory.Empty(44);
            profile.HomeInventory.PlayerInventory = SerializedInventory.Empty(12);
            profile.HomeInventory.Hotbar = SerializedInventory.Empty(3);
            return profile;
        }

        public static SerializedInventory Pouch(params SerializedItem[] items)
        {
            var pouch = SerializedInventory.Empty(Math.Max(1, items.Length));
            for (var i = 0; i < items.Length; i++)
                InventoryOperations.SetSlot(pouch, i, items[i]);
            return pouch;
        }

        public static CampaignProfile WithRun(CampaignProfile profile, RunOutcomeKind outcome, LoadoutSnapshot survivors = null)
        {
            var updated = profile.Clone();
            updated.ActiveRun = new ActiveRunLedger
            {
                RunId = Guid.NewGuid().ToString("N"),
                Status = RunLedgerStatus.OutcomeCaptured,
                CapturedOutcome = outcome,
                DeployedLoadout = updated.HomeInventory.ToLoadout(),
                CapturedInventory = survivors
            };
            updated.HomeInventory.PlayerInventory = SerializedInventory.Empty(12);
            updated.HomeInventory.Hotbar = SerializedInventory.Empty(6);
            return updated;
        }
    }

    /// <summary>In-memory store: trading, and the secure pouch steps without their file handling.</summary>
    internal sealed class MemoryStore : ICampaignStore
    {
        public MemoryStore(CampaignProfile profile) { Current = profile; }

        public string CampaignDirectory => string.Empty;
        public bool RecoveredFromBackup => false;
        public string LastError => string.Empty;
        public CampaignProfile Current { get; private set; }

        public CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision)
        {
            return Mutate(p =>
            {
                RequireNoLedger(p);
                var updated = mutator(p);
                RequireNoLedger(updated);
                return updated;
            }, expectedRevision);
        }

        private CampaignProfile Mutate(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision)
        {
            if (expectedRevision != Current.CampaignRevision)
                throw new RevisionConflictException(expectedRevision, Current.CampaignRevision);
            var updated = mutator(Current.Clone()).Clone();
            updated.CampaignRevision = expectedRevision + 1;
            return Current = updated;
        }

        public CampaignProfile LoadOrCreate(ContentCatalog catalog) => throw new NotSupportedException();
        public CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision)
        {
            return PrepareDeployment(currentHome, sectorId, worldSeed, null, expectedRevision);
        }

        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, DeploymentOptions options, long expectedRevision)
        {
            return Mutate(p =>
            {
                RequireNoLedger(p);
                if (p.Hideout.PendingSiege != null)
                    throw new InvalidRunTransitionException("Hostiles approaching \u2014 defend your hideout first.");
                var catalog = Content.Load();
                var home = currentHome.Clone();
                var entryKey = RaidSettlementCalculator.TakeEntryKey(home, p.SecurePouch, sectorId, catalog);
                var insurance = RaidInsurancePolicy.Underwrite(p, home, options, catalog);
                var condition = RaidConditionService.RollForSector(p, sectorId);
                p.ActiveRun = new ActiveRunLedger
                {
                    RunId = Guid.NewGuid().ToString("N"),
                    SectorId = sectorId,
                    WorldSeed = worldSeed,
                    DeployedLoadout = home.ToLoadout(),
                    DeployedSecurePouch = p.SecurePouch.Clone(),
                    SecurePouchFloor = p.SecurePouch.Clone(),
                    EmergencyTreatmentDeployed = p.Hideout.PreparedEmergencyTreatment,
                    EntryKeyEscrow = entryKey,
                    Insurance = insurance,
                    ConditionId = condition.ConditionId,
                    ConditionEssenceBonus = condition.ExtractEssenceBonus,
                    ConditionHeatBonus = condition.HeatBonus,
                    ConditionCreditBonus = condition.ExtractCreditBonus
                };
                p.Hideout.PreparedEmergencyTreatment = false;
                home.PlayerInventory = SerializedInventory.Empty(home.PlayerInventory.Capacity);
                home.Hotbar = SerializedInventory.Empty(home.Hotbar.Capacity);
                p.HomeInventory = home;
                p.SecurePouch = SerializedInventory.Empty(p.SecurePouch.Capacity);
                return p;
            }, expectedRevision);
        }

        public CampaignProfile CommitRaidActive(string runId, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report) => throw new NotSupportedException();
        public CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport) => throw new NotSupportedException();
        public CampaignProfile PrepareSiege(HomeInventorySnapshot currentHome, long expectedRevision)
        {
            return Mutate(p =>
            {
                RequireNoLedger(p);
                var pending = p.Hideout.PendingSiege ?? throw new InvalidRunTransitionException("No siege is pending.");
                var home = currentHome.Clone();
                p.ActiveSiege = new ActiveSiegeLedger
                {
                    SiegeId = Guid.NewGuid().ToString("N"),
                    Kind = pending.Kind,
                    Seed = pending.Seed,
                    ThreatTier = pending.ThreatTier,
                    DeployedLoadout = home.ToLoadout(),
                    StartedCredits = p.Credits,
                    GeneratorOnAtStart = p.Hideout.GeneratorOn,
                    FuelReserved = SiegeSettlementCalculator.ComputeFuelReserved(p, pending),
                    RewardManifest = SiegeSettlementCalculator.BuildRewardManifest(pending, Content.Load())
                };
                home.PlayerInventory = SerializedInventory.Empty(home.PlayerInventory.Capacity);
                home.Hotbar = SerializedInventory.Empty(home.Hotbar.Capacity);
                p.HomeInventory = home;
                return p;
            }, expectedRevision);
        }

        public CampaignProfile CommitSiegeActive(string siegeId, long expectedRevision)
        {
            return Mutate(p =>
            {
                var siege = Siege(p, siegeId);
                if (siege.Status != SiegeLedgerStatus.Prepared)
                    throw new InvalidRunTransitionException($"The siege is {siege.Status}.");
                siege.Status = SiegeLedgerStatus.Active;
                return p;
            }, expectedRevision);
        }

        public CampaignProfile CheckpointSiege(string siegeId, List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, long expectedRevision, Dictionary<string, int> barricades = null, List<PersonFate> people = null, List<HideoutMessRecord> mess = null)
        {
            return Mutate(p =>
            {
                var siege = Siege(p, siegeId);
                if (siege.Status != SiegeLedgerStatus.Active)
                    throw new InvalidRunTransitionException($"The siege is {siege.Status}.");
                siege.DamageRevision++;
                Record(siege, fortifications, traps, fuelConsumed, survivalSeconds, enemiesDefeated);
                siege.CapturedBarricades = barricades ?? siege.CapturedBarricades;
                siege.CapturedMess = mess ?? siege.CapturedMess;
                return p;
            }, expectedRevision);
        }

        public CampaignProfile CaptureSiegeOutcome(SiegeOutcomeCapture capture, long expectedRevision)
        {
            return Mutate(p =>
            {
                var siege = Siege(p, capture.SiegeId);
                if (!RaidStateMachine.CanCaptureSiegeOutcome(siege.Status, capture.Outcome))
                    throw new InvalidRunTransitionException($"{siege.Status} cannot end as {capture.Outcome}.");
                siege.Status = SiegeLedgerStatus.OutcomeCaptured;
                siege.CapturedOutcome = capture.Outcome;
                siege.CapturedSurvivors = capture.SurvivingLoadout;
                siege.FailureReason = capture.FailureReason;
                Record(siege, capture.Fortifications, capture.Traps, capture.FuelConsumed, capture.SurvivalSeconds, capture.EnemiesDefeated);
                siege.CapturedBarricades = capture.Barricades ?? siege.CapturedBarricades;
                siege.CapturedMess = capture.Mess ?? siege.CapturedMess;
                return p;
            }, expectedRevision);
        }

        public CampaignProfile CommitSiegeSettlement(string siegeId, ContentCatalog catalog, long expectedRevision, out SiegeSummaryReport report)
        {
            SiegeSummaryReport settled = null;
            if (SiegeSettlementCalculator.FindRecord(Current, siegeId) != null)
                SiegeSettlementCalculator.Settle(Current, siegeId, catalog, out settled);
            else
                Mutate(p => SiegeSettlementCalculator.Settle(p, siegeId, catalog, out settled), expectedRevision);
            report = settled;
            return Current;
        }

        public CampaignProfile RecoverInterruptedSiege(ContentCatalog catalog, out SiegeSummaryReport recoveryReport) => throw new NotSupportedException();

        private static void Record(ActiveSiegeLedger siege, List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated)
        {
            siege.CapturedFortifications = fortifications ?? siege.CapturedFortifications;
            siege.CapturedTraps = traps ?? siege.CapturedTraps;
            siege.FuelConsumed = Math.Max(0, Math.Min(siege.FuelReserved, fuelConsumed));
            siege.SurvivalSeconds = survivalSeconds;
            siege.EnemiesDefeated = enemiesDefeated;
        }

        private static ActiveSiegeLedger Siege(CampaignProfile profile, string siegeId)
        {
            return profile.ActiveSiege?.SiegeId == siegeId ? profile.ActiveSiege : throw new InvalidRunTransitionException("Not the active siege.");
        }

        public CampaignProfile CaptureOutcome(RunOutcomeCapture capture, long expectedRevision)
        {
            if (Current.ActiveRun?.RunId == capture.RunId && Current.ActiveRun.Status == RunLedgerStatus.OutcomeCaptured && Current.ActiveRun.CapturedOutcome == capture.Outcome)
                return Current;
            return Mutate(p =>
            {
                var run = Run(p, capture.RunId);
                if (!RaidStateMachine.CanCaptureOutcome(run.Status, capture.Outcome))
                    throw new InvalidRunTransitionException($"{run.Status} cannot end as {capture.Outcome}.");
                run.Status = RunLedgerStatus.OutcomeCaptured;
                run.CapturedOutcome = capture.Outcome;
                run.CapturedInventory = capture.SurvivingInventory;
                run.CapturedSecurePouch = capture.SecurePouch;
                run.CapturedFacts = capture.Facts ?? run.CapturedFacts;
                run.SurvivalSeconds = capture.SurvivalSeconds;
                run.ReachedNightfall = capture.ReachedNightfall;
                run.LootedLastTransmission = capture.LootedLastTransmission;
                run.ExtractionPointName = capture.ExtractionPointName;
                run.FailureReason = capture.FailureReason;
                return p;
            }, expectedRevision);
        }

        public CheckpointBurnResult BurnSecurePouchFloor(string runId, string instanceId, long expectedRevision)
        {
            var run = Run(Current, runId);
            if (run.Status != RunLedgerStatus.Active)
                throw new InvalidRunTransitionException($"The run is {run.Status}.");
            var inFloor = run.SecurePouchFloor.Slots.Any(s => s.Item?.InstanceId == instanceId);
            if (inFloor)
            {
                Mutate(p =>
                {
                    p.ActiveRun.SecurePouchFloor.Slots.RemoveAll(s => s.Item?.InstanceId == instanceId);
                    return p;
                }, expectedRevision);
            }
            return new CheckpointBurnResult { Success = true, MirrorSynced = true, WasInFloor = inFloor, NewCampaignRevision = Current.CampaignRevision };
        }

        public CampaignProfile RetryPendingCheckpointMirror() => Current;

        public CampaignProfile TransferHomeAndSecurePouch(HomeInventorySnapshot currentHome, Func<HomeInventorySnapshot, SerializedInventory, bool> transferMutator, long expectedRevision)
        {
            RequireNoLedger(Current);
            var home = currentHome.Clone();
            var pouch = Current.SecurePouch.Clone();
            if (!transferMutator(home, pouch))
                return Current;
            var ids = new HashSet<string>();
            if (InventoryOperations.EnumerateItems(pouch).Count() > pouch.Capacity
                || !InventoryOperations.EnumerateItems(home).Concat(InventoryOperations.EnumerateItems(pouch)).All(i => ids.Add(i.InstanceId)))
                throw new InvalidOperationException("The transfer is not valid.");
            return ApplyProfileMutation(p =>
            {
                p.HomeInventory = home;
                p.SecurePouch = pouch;
                return p;
            }, expectedRevision);
        }

        private static void RequireNoLedger(CampaignProfile profile)
        {
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                throw new InvalidRunTransitionException("A run or a siege is in progress.");
        }

        private static ActiveRunLedger Run(CampaignProfile profile, string runId)
        {
            return profile.ActiveRun?.RunId == runId ? profile.ActiveRun : throw new InvalidRunTransitionException("Not the active run.");
        }
    }
}
