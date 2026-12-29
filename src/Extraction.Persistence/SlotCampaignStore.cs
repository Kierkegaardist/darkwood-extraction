using System;
using System.IO;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using Newtonsoft.Json.Linq;

namespace DarkwoodExtraction.Persistence
{
    public sealed class CampaignSlotSummary
    {
        public int SlotId { get; set; }
        public bool Exists { get; set; }
        public bool IsCorrupt { get; set; }
        public int Credits { get; set; }
        public int Standing { get; set; }
        public int TotalExtractions { get; set; }
        public int TotalDeaths { get; set; }
        public bool HasActiveRun { get; set; }
        public bool HasActiveSiege { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
    }

    /// <summary>
    /// Manages five isolated Extraction campaign slots under the extraction save root.
    /// Slot 1 maps to "Campaign" for compatibility with existing single-slot saves.
    /// </summary>
    public sealed class SlotCampaignStore : ICampaignStore, IDisposable
    {
        public const int SlotCount = 5;

        private readonly string _extractionRoot;
        private readonly object _gate = new object();
        private JsonCampaignStore _inner;
        private bool _disposed;

        public SlotCampaignStore(string extractionRoot)
        {
            if (string.IsNullOrWhiteSpace(extractionRoot))
                throw new ArgumentException("Extraction root must be specified.", nameof(extractionRoot));
            _extractionRoot = Path.GetFullPath(extractionRoot);
            ActiveSlotId = 1;
            _inner = new JsonCampaignStore(GetSlotDirectory(ActiveSlotId));
        }

        public int ActiveSlotId { get; private set; }
        public string ExtractionRoot => _extractionRoot;

        public string CampaignDirectory { get { lock (_gate) return _inner.CampaignDirectory; } }
        public bool RecoveredFromBackup { get { lock (_gate) return _inner.RecoveredFromBackup; } }
        public string LastError { get { lock (_gate) return _inner.LastError; } }
        public string BackupRecoveryDetail { get { lock (_gate) return _inner.BackupRecoveryDetail; } }
        public CampaignProfile Current { get { lock (_gate) return _inner?.Current; } }

        public string GetSlotDirectory(int slotId)
        {
            ValidateSlotId(slotId);
            return slotId == 1
                ? Path.Combine(_extractionRoot, "Campaign")
                : Path.Combine(_extractionRoot, "Campaign_Slot" + slotId);
        }

        public void SelectSlot(int slotId)
        {
            ValidateSlotId(slotId);
            lock (_gate)
            {
                RequireNotDisposed();
                _inner?.Dispose();
                ActiveSlotId = slotId;
                _inner = new JsonCampaignStore(GetSlotDirectory(slotId));
            }
        }

        public void UnloadActiveSlot()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _inner?.Dispose();
                _inner = new JsonCampaignStore(GetSlotDirectory(ActiveSlotId));
            }
        }

        public CampaignSlotSummary GetSlotSummary(int slotId, ContentCatalog catalog = null)
        {
            ValidateSlotId(slotId);
            var summary = new CampaignSlotSummary { SlotId = slotId };
            var dir = GetSlotDirectory(slotId);
            if (!Directory.Exists(dir))
                return summary;

            var mainPath = Path.Combine(dir, "campaign.json");
            var prevPath = Path.Combine(dir, "campaign.previous.json");
            var mainExists = File.Exists(mainPath);
            var prevExists = File.Exists(prevPath);
            if (!mainExists && !prevExists)
                return summary;

            summary.Exists = true;
            var mainError = string.Empty;
            var prevError = string.Empty;
            if (mainExists && TryReadSummary(mainPath, summary, out mainError))
                return summary;
            if (prevExists && TryReadSummary(prevPath, summary, out prevError))
                return summary;

            summary.IsCorrupt = true;
            summary.ErrorMessage = mainExists ? mainError : prevError;
            return summary;
        }

        public CampaignSlotSummary[] ListSlots(ContentCatalog catalog = null)
        {
            var result = new CampaignSlotSummary[SlotCount];
            for (var i = 0; i < SlotCount; i++)
                result[i] = GetSlotSummary(i + 1, catalog);
            return result;
        }

        public int FindMostRecentActiveSlot()
        {
            var bestSlot = 0;
            var bestTime = DateTime.MinValue;
            for (var slotId = 1; slotId <= SlotCount; slotId++)
            {
                var s = GetSlotSummary(slotId);
                if (!s.Exists || s.IsCorrupt)
                    continue;
                if (bestSlot == 0 || s.UpdatedUtc > bestTime)
                {
                    bestSlot = slotId;
                    bestTime = s.UpdatedUtc;
                }
            }
            return bestSlot;
        }

        public bool DeleteSlot(int slotId, out string error)
        {
            error = string.Empty;
            try
            {
                ValidateSlotId(slotId);
                lock (_gate)
                {
                    if (slotId == ActiveSlotId)
                        UnloadActiveSlot();

                    var dir = Path.GetFullPath(GetSlotDirectory(slotId));
                    if (!IsStrictlyInsideRoot(dir))
                    {
                        error = "Slot path escaped extraction root.";
                        return false;
                    }
                    if (!Directory.Exists(dir))
                        return true;

                    foreach (var file in Directory.GetFiles(dir))
                    {
                        var name = Path.GetFileName(file);
                        if (IsCampaignFile(name))
                            File.Delete(file);
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _inner?.Dispose();
                _inner = null;
            }
        }

        // ---- ICampaignStore delegation ----

        public CampaignProfile LoadOrCreate(ContentCatalog catalog) { lock (_gate) return Inner().LoadOrCreate(catalog); }
        public CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision) { lock (_gate) return Inner().SaveHomeInventory(snapshot, expectedRevision); }
        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision) { lock (_gate) return Inner().PrepareDeployment(currentHome, sectorId, worldSeed, expectedRevision); }
        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, DeploymentOptions options, long expectedRevision) { lock (_gate) return Inner().PrepareDeployment(currentHome, sectorId, worldSeed, options, expectedRevision); }
        public CampaignProfile CommitRaidActive(string runId, long expectedRevision) { lock (_gate) return Inner().CommitRaidActive(runId, expectedRevision); }
        public CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision) { lock (_gate) return Inner().CaptureOutcome(runId, outcome, survivingInventory, survivalSeconds, reachedNightfall, lootedLastTransmission, extractionPointName, failureReason, expectedRevision); }
        public CampaignProfile CaptureOutcome(RunOutcomeCapture capture, long expectedRevision) { lock (_gate) return Inner().CaptureOutcome(capture, expectedRevision); }
        public CheckpointBurnResult BurnSecurePouchFloor(string runId, string instanceId, long expectedRevision) { lock (_gate) return Inner().BurnSecurePouchFloor(runId, instanceId, expectedRevision); }
        public CampaignProfile RetryPendingCheckpointMirror() { lock (_gate) return Inner().RetryPendingCheckpointMirror(); }
        public CampaignProfile TransferHomeAndSecurePouch(HomeInventorySnapshot currentHome, Func<HomeInventorySnapshot, SerializedInventory, bool> transferMutator, long expectedRevision) { lock (_gate) return Inner().TransferHomeAndSecurePouch(currentHome, transferMutator, expectedRevision); }
        public CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report) { lock (_gate) return Inner().CommitSettlement(runId, catalog, expectedRevision, out report); }
        public CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision) { lock (_gate) return Inner().ApplyProfileMutation(mutator, expectedRevision); }
        public CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport) { lock (_gate) return Inner().RecoverInterruptedRun(catalog, out recoveryReport); }
        public CampaignProfile PrepareSiege(HomeInventorySnapshot currentHome, long expectedRevision) { lock (_gate) return Inner().PrepareSiege(currentHome, expectedRevision); }
        public CampaignProfile CommitSiegeActive(string siegeId, long expectedRevision) { lock (_gate) return Inner().CommitSiegeActive(siegeId, expectedRevision); }
        public CampaignProfile CheckpointSiege(string siegeId, System.Collections.Generic.List<HideoutFortificationRecord> fortifications, System.Collections.Generic.List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, long expectedRevision, System.Collections.Generic.Dictionary<string, int> barricades = null, System.Collections.Generic.List<PersonFate> people = null, System.Collections.Generic.List<HideoutMessRecord> mess = null) { lock (_gate) return Inner().CheckpointSiege(siegeId, fortifications, traps, fuelConsumed, survivalSeconds, enemiesDefeated, expectedRevision, barricades, people, mess); }
        public CampaignProfile CaptureSiegeOutcome(SiegeOutcomeCapture capture, long expectedRevision) { lock (_gate) return Inner().CaptureSiegeOutcome(capture, expectedRevision); }
        public CampaignProfile CommitSiegeSettlement(string siegeId, ContentCatalog catalog, long expectedRevision, out SiegeSummaryReport report) { lock (_gate) return Inner().CommitSiegeSettlement(siegeId, catalog, expectedRevision, out report); }
        public CampaignProfile RecoverInterruptedSiege(ContentCatalog catalog, out SiegeSummaryReport recoveryReport) { lock (_gate) return Inner().RecoverInterruptedSiege(catalog, out recoveryReport); }

        private JsonCampaignStore Inner()
        {
            RequireNotDisposed();
            return _inner;
        }

        private void RequireNotDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(SlotCampaignStore));
        }

        private static void ValidateSlotId(int slotId)
        {
            if (slotId < 1 || slotId > SlotCount)
                throw new ArgumentOutOfRangeException(nameof(slotId), slotId, $"Slot id must be between 1 and {SlotCount}.");
        }

        private bool IsStrictlyInsideRoot(string fullPath)
        {
            var root = _extractionRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var candidate = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return candidate.Length > root.Length && candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsCampaignFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;
            return string.Equals(fileName, "campaign.json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "campaign.previous.json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fileName, "campaign.lock", StringComparison.OrdinalIgnoreCase)
                || (fileName.StartsWith("campaign.", StringComparison.OrdinalIgnoreCase)
                    && (fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                        || fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                        || fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
        }

        private static bool TryReadSummary(string path, CampaignSlotSummary summary, out string error)
        {
            error = string.Empty;
            try
            {
                var raw = JObject.Parse(File.ReadAllText(path));
                var schema = raw["SchemaVersion"];
                if (schema == null || schema.Type != JTokenType.Integer || (int)schema < 1)
                {
                    error = "Invalid schema version";
                    return false;
                }

                summary.Credits = raw["Credits"]?.Type == JTokenType.Integer ? (int)raw["Credits"] : 0;
                summary.Standing = raw["Standing"]?.Type == JTokenType.Integer ? (int)raw["Standing"] : 0;
                summary.TotalExtractions = raw["TotalExtractions"]?.Type == JTokenType.Integer ? (int)raw["TotalExtractions"] : 0;
                summary.TotalDeaths = raw["TotalDeaths"]?.Type == JTokenType.Integer ? (int)raw["TotalDeaths"] : 0;
                summary.HasActiveRun = raw["ActiveRun"] != null && raw["ActiveRun"].Type == JTokenType.Object;
                summary.HasActiveSiege = raw["ActiveSiege"] != null && raw["ActiveSiege"].Type == JTokenType.Object;
                var updated = raw["UpdatedUtc"];
                if (updated != null && DateTime.TryParse(updated.ToString(), out var parsed))
                    summary.UpdatedUtc = parsed.ToUniversalTime();
                else
                    summary.UpdatedUtc = File.GetLastWriteTimeUtc(path);
                summary.IsCorrupt = false;
                summary.ErrorMessage = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
