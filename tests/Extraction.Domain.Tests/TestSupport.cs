using System;
using System.IO;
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

        /// <summary>A profile with the capacities of a new campaign: 24 stash, 12 backpack and 3 hotbar slots.</summary>
        public static CampaignProfile NewCampaign(int credits)
        {
            var profile = Profile(credits);
            profile.HomeInventory.Stash = SerializedInventory.Empty(24);
            profile.HomeInventory.PlayerInventory = SerializedInventory.Empty(12);
            profile.HomeInventory.Hotbar = SerializedInventory.Empty(3);
            return profile;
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

    /// <summary>In-memory store that supports only what trading uses.</summary>
    internal sealed class MemoryStore : ICampaignStore
    {
        public MemoryStore(CampaignProfile profile) { Current = profile; }

        public string CampaignDirectory => string.Empty;
        public bool RecoveredFromBackup => false;
        public string LastError => string.Empty;
        public CampaignProfile Current { get; private set; }

        public CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision)
        {
            if (expectedRevision != Current.CampaignRevision)
                throw new RevisionConflictException(expectedRevision, Current.CampaignRevision);
            var updated = mutator(Current.Clone()).Clone();
            updated.CampaignRevision = expectedRevision + 1;
            return Current = updated;
        }

        public CampaignProfile LoadOrCreate(ContentCatalog catalog) => throw new NotSupportedException();
        public CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CommitRaidActive(string runId, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CaptureOutcome(RunOutcomeCapture capture, long expectedRevision) => throw new NotSupportedException();
        public CheckpointBurnResult BurnSecurePouchFloor(string runId, string instanceId, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile RetryPendingCheckpointMirror() => throw new NotSupportedException();
        public CampaignProfile TransferHomeAndSecurePouch(HomeInventorySnapshot currentHome, Func<HomeInventorySnapshot, SerializedInventory, bool> transferMutator, long expectedRevision) => throw new NotSupportedException();
        public CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report) => throw new NotSupportedException();
        public CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport) => throw new NotSupportedException();
    }
}
