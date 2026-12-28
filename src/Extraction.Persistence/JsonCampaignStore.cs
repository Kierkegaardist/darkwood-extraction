using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DarkwoodExtraction.Persistence
{
    /// <summary>Thrown when the fault injector stops a write, to imitate the process dying at that point.</summary>
    public sealed class SimulatedCrashException : Exception
    {
        public SimulatedCrashException(string boundary) : base($"Simulated crash at '{boundary}'.") { }
    }

    /// <summary>Points at which a write can be interrupted, in order.</summary>
    public static class WriteBoundary
    {
        public const string BeforeTempWrite = "before-temp-write";
        public const string DuringTempWrite = "during-temp-write";
        public const string AfterTempWrite = "after-temp-write";
        public const string AfterBackupDeleted = "after-backup-deleted";
        public const string AfterRotate = "after-rotate";
        public const string AfterCommit = "after-commit";

        public static readonly string[] All =
        {
            BeforeTempWrite, DuringTempWrite, AfterTempWrite, AfterBackupDeleted, AfterRotate, AfterCommit
        };

        // After AfterCommit, and only for writes that must not be rolled back: the new revision is in campaign.json,
        // and is now being copied over campaign.previous.json as well.
        public const string BeforeBackupMirror = "before-backup-mirror";
        public const string AfterBackupMirror = "after-backup-mirror";

        /// <summary>The points of a checkpoint mirror. Kept apart from <see cref="All"/>, which every write passes.</summary>
        public static readonly string[] Mirror = { BeforeBackupMirror, AfterBackupMirror };
    }

    /// <summary>
    /// Stores the campaign as campaign.json plus the revision before it. At every instant at least one of the two
    /// is a complete revision, and in-memory state only advances once the new file is in place.
    /// Steps of a raid or siege that must never be undone (activation, using up a pouched item, the outcome) are written to
    /// both files, so that losing campaign.json cannot bring back the state before them.
    /// From the first load until <see cref="Dispose"/> the store holds campaign.lock, so that a second copy of the
    /// game cannot write to the same campaign. The operating system releases it if the process dies.
    /// </summary>
    public sealed class JsonCampaignStore : ICampaignStore, IDisposable
    {
        private const int LegacyStashSlots = 54;
        private const int MaxStashUpgradeLevel = 3;
        private const int MaxPerkRank = 3;
        private const int MaxHeat = 100;
        private const int MaxThreatTier = 3;
        private const int EngineerCapacityBonus = 30;
        private const string EngineerPerk = "engineer";

        private static readonly HashSet<string> PerkBranches =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "survivor", "scavenger", EngineerPerk };

        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        /// <summary>The upper limit of faction standing in saves from before milestone 440.</summary>
        private const int Milestone6MaxStanding = 100;

        private readonly object _gate = new object();
        private readonly string _main;
        private readonly string _previous;
        private readonly string _lockPath;
        private FileStream _lock;
        private bool _disposed;
        private CampaignProfile _current;
        private CampaignProfile _published;
        private ContentCatalog _catalog;
        private byte[] _committed; // the exact content of campaign.json at _current's revision
        private bool _mirrorPending;

        public JsonCampaignStore(string campaignDirectory)
        {
            if (string.IsNullOrWhiteSpace(campaignDirectory))
                throw new ArgumentException("Campaign directory must be specified.", nameof(campaignDirectory));
            CampaignDirectory = campaignDirectory;
            _main = Path.Combine(campaignDirectory, "campaign.json");
            _previous = Path.Combine(campaignDirectory, "campaign.previous.json");
            _lockPath = Path.Combine(campaignDirectory, "campaign.lock");
        }

        public string CampaignDirectory { get; }
        public bool RecoveredFromBackup { get; private set; }
        public string LastError { get; private set; } = string.Empty;

        /// <summary>What was restored and what was lost when <see cref="RecoveredFromBackup"/> is true, otherwise empty.</summary>
        public string BackupRecoveryDetail { get; private set; } = string.Empty;

        /// <summary>For tests: return true at a <see cref="WriteBoundary"/> to imitate a crash there.</summary>
        public Func<string, bool> FaultInjector { get; set; }

        /// <summary>A detached copy, shared until the next write. Changing it does not affect the store.</summary>
        public CampaignProfile Current
        {
            get { lock (_gate) return _published; }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _lock?.Dispose(); // the empty file stays; deleting it could race with another process opening it
                _lock = null;
            }
        }

        public CampaignProfile LoadOrCreate(ContentCatalog catalog)
        {
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            lock (_gate)
            {
                return Track(() =>
                {
                    RequireNotDisposed();
                    _catalog = catalog;
                    RecoveredFromBackup = false;
                    BackupRecoveryDetail = string.Empty;
                    Directory.CreateDirectory(CampaignDirectory);
                    AcquireLock();
                    // A leftover temp file belongs to a write that was never acknowledged.
                    foreach (var leftover in Directory.GetFiles(CampaignDirectory, "campaign.*.tmp"))
                        File.Delete(leftover);
                    var mainIsNewer = PreserveNewerSchema(_main, out var newerDetail);
                    PreserveNewerSchema(_previous, out _);
                    // Restoring an older backup over it would silently throw away what the newer version saved.
                    if (mainIsNewer)
                        throw new InvalidDataException(
                            $"The campaign in '{CampaignDirectory}' was saved by a newer version of the mod ({newerDetail}). " +
                            "It has been left untouched. Update the mod to continue it.");

                    var mainExists = File.Exists(_main);
                    if (!mainExists && !File.Exists(_previous))
                        return Write(CreateStarterProfile(catalog));

                    var mainError = "file is missing";
                    if (mainExists && TryRead(_main, out var profile, out mainError))
                    {
                        if (profile.SchemaVersion == CampaignProfile.CurrentSchemaVersion)
                            return PublishLoaded(profile);
                        return Write(UpgradeFile(_main, profile, catalog));
                    }

                    if (!TryRead(_previous, out var backup, out var backupError))
                        throw new InvalidDataException(
                            $"Campaign data in '{CampaignDirectory}' cannot be read, and has been left untouched. " +
                            $"campaign.json: {mainError}. campaign.previous.json: {backupError}.");

                    var detail = DescribeRecovery(backup, mainError);
                    if (backup.SchemaVersion < CampaignProfile.CurrentSchemaVersion)
                        backup = UpgradeFile(_previous, backup, catalog);
                    // Move the damaged file aside so that the next write cannot rotate it over the good backup.
                    if (mainExists)
                        File.Move(_main, Path.Combine(CampaignDirectory, $"campaign.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json"));
                    backup.MinimumReaderMilestone = CampaignProfile.CurrentReaderMilestone;
                    Write(backup);
                    RecoveredFromBackup = true;
                    BackupRecoveryDetail = detail;
                    Trace.TraceWarning("[Campaign] " + detail); // BepInEx copies trace output to its log
                    return _published;
                });
            }
        }

        public CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoLedger(profile);
                profile.HomeInventory = InventoryOperations.Sanitize(snapshot, null, StoredIds(profile));
                RecoveryKitPolicy.ClearConsumedKit(profile);
                return profile;
            });
        }

        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision)
        {
            return PrepareDeployment(currentHome, sectorId, worldSeed, null, expectedRevision);
        }

        /// <summary>
        /// As above. The key that the sector uses up on entry moves into the ledger in the same write, and so
        /// does the insurance if the options ask for it; if it cannot be sold at the quoted fee, nothing changes.
        /// </summary>
        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, DeploymentOptions options, long expectedRevision)
        {
            if (currentHome == null) throw new ArgumentNullException(nameof(currentHome));
            if (string.IsNullOrEmpty(sectorId)) throw new ArgumentException("Sector must be specified.", nameof(sectorId));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoLedger(profile);
                if (profile.Hideout?.PendingSiege != null)
                    throw new InvalidRunTransitionException("Hostiles approaching \u2014 defend your hideout first.");
                var home = InventoryOperations.Sanitize(currentHome, null, StoredIds(profile));
                var pouchSlots = CapacityPlanResolver.Resolve(profile, _catalog).SecurePouchSlots;
                var pouch = profile.SecurePouch;
                // Before the loadout is taken, so that a carried key is not deployed as well.
                var entryKey = RaidSettlementCalculator.TakeEntryKey(home, pouch, sectorId, _catalog);
                var insurance = RaidInsurancePolicy.Underwrite(profile, home, options, _catalog);
                // Settlement pays what was rolled here, even if the definitions change in between.
                var condition = RaidConditionService.RollForSector(profile, sectorId);
                pouch.Capacity = Math.Max(pouch.Capacity, pouchSlots);
                PeopleRoster.EnsureInitialized(profile);
                WarPolicy.EnsureInitialized(profile, _catalog);
                var now = DateTime.UtcNow;
                profile.ActiveRun = new ActiveRunLedger
                {
                    RunId = Guid.NewGuid().ToString("N"),
                    SectorId = sectorId,
                    WorldSeed = worldSeed,
                    Status = RunLedgerStatus.Prepared,
                    DeployedLoadout = home.ToLoadout(),
                    DeployedSecurePouch = pouch,
                    SecurePouchFloor = pouch.Clone(),
                    EmergencyTreatmentDeployed = profile.Hideout.PreparedEmergencyTreatment,
                    EntryKeyEscrow = entryKey,
                    Insurance = insurance,
                    ConditionId = condition.ConditionId,
                    ConditionEssenceBonus = condition.ExtractEssenceBonus,
                    ConditionHeatBonus = condition.HeatBonus,
                    ConditionCreditBonus = condition.ExtractCreditBonus,
                    StartedUtc = now,
                    UpdatedUtc = now
                };
                // The loadout and the treatment move into the ledger, so each is only ever recorded in one place.
                profile.Hideout.PreparedEmergencyTreatment = false;
                home.PlayerInventory = SerializedInventory.Empty(home.PlayerInventory.Capacity);
                home.Hotbar = SerializedInventory.Empty(home.Hotbar.Capacity);
                profile.HomeInventory = home;
                profile.SecurePouch = SerializedInventory.Empty(pouchSlots);
                return profile;
            });
        }

        /// <summary>
        /// Marks the raid as started, which rules out a refund. If only the copy to the backup fails, the raid is
        /// active all the same: this returns normally with <see cref="ActiveRunLedger.CheckpointMirrorPending"/> set
        /// (see <see cref="RetryPendingCheckpointMirror"/>), because an exception would suggest a refund to the caller.
        /// </summary>
        public CampaignProfile CommitRaidActive(string runId, long expectedRevision)
        {
            lock (_gate)
            {
                RequireLoaded();
                if (_current.ActiveRun?.RunId == runId && _current.ActiveRun?.Status == RunLedgerStatus.Active)
                    return MirrorIfPending();
                Mutate(expectedRevision, profile =>
                {
                    var run = RequireRun(profile, runId);
                    if (run.Status != RunLedgerStatus.Prepared)
                        throw new InvalidRunTransitionException($"Run '{runId}' is {run.Status} and cannot become active.");
                    run.Status = RunLedgerStatus.Active;
                    run.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
                _mirrorPending = true;
                return MirrorIfPending();
            }
        }

        /// <summary>
        /// Records what has happened in the raid so far. It must come before <see cref="CaptureOutcome"/>, which
        /// keeps these facts and makes them final. Unchanged facts are not written again; otherwise the campaign
        /// revision advances.
        /// </summary>
        public CampaignProfile SetActiveRunFacts(string runId, CapturedRaidFacts facts)
        {
            if (facts == null) throw new ArgumentNullException(nameof(facts));
            lock (_gate)
            {
                RequireLoaded();
                var run = RequireRun(_current, runId);
                if (JsonConvert.SerializeObject(run.CapturedFacts) == JsonConvert.SerializeObject(facts))
                    return _published;
                if (run.Status != RunLedgerStatus.Prepared && run.Status != RunLedgerStatus.Active)
                    throw new InvalidRunTransitionException($"Run '{runId}' is {run.Status}; its facts are final.");
                return Mutate(_current.CampaignRevision, profile =>
                {
                    profile.ActiveRun.CapturedFacts = facts.Clone();
                    profile.ActiveRun.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
            }
        }

        /// <summary>Without a pouch: settlement then returns what never left it (<see cref="ActiveRunLedger.SecurePouchFloor"/>).</summary>
        public CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision)
        {
            return CaptureOutcomeWithFacts(runId, outcome, survivingInventory, null, survivalSeconds, reachedNightfall, lootedLastTransmission, extractionPointName, failureReason, expectedRevision);
        }

        /// <summary>As <see cref="CaptureOutcome(RunOutcomeCapture, long)"/>, without a pouch.</summary>
        public CampaignProfile CaptureOutcomeWithFacts(
            string runId,
            RunOutcomeKind outcome,
            LoadoutSnapshot survivingInventory,
            CapturedRaidFacts facts,
            float survivalSeconds,
            bool reachedNightfall,
            bool lootedLastTransmission,
            string extractionPointName,
            string failureReason,
            long expectedRevision)
        {
            return CaptureOutcome(new RunOutcomeCapture
            {
                RunId = runId,
                Outcome = outcome,
                SurvivingInventory = survivingInventory,
                Facts = facts,
                SurvivalSeconds = survivalSeconds,
                ReachedNightfall = reachedNightfall,
                LootedLastTransmission = lootedLastTransmission,
                ExtractionPointName = extractionPointName,
                FailureReason = failureReason
            }, expectedRevision);
        }

        /// <summary>
        /// Records how the raid ended, with everything settlement needs, in one write that also reaches the backup.
        /// Without facts the ones recorded earlier are kept. Repeating the call for the outcome already captured
        /// changes nothing. If only the copy to the backup fails, this returns normally with
        /// <see cref="ActiveRunLedger.CheckpointMirrorPending"/> set. An item that is in the pouch twice, or both in the
        /// pouch and among the survivors, is rejected: giving one of them a new id would duplicate it for good.
        /// </summary>
        public CampaignProfile CaptureOutcome(RunOutcomeCapture capture, long expectedRevision)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            if (capture.Outcome == RunOutcomeKind.Extracted && capture.SurvivingInventory == null)
                throw new ArgumentNullException(nameof(capture), "An extraction needs the surviving inventory.");
            lock (_gate)
            {
                RequireLoaded();
                var existing = _current.ActiveRun;
                if (existing?.RunId == capture.RunId && existing?.Status == RunLedgerStatus.OutcomeCaptured && existing.CapturedOutcome == capture.Outcome)
                    return MirrorIfPending();
                RequireSeparateItems(capture.SecurePouch, capture.SurvivingInventory);
                Mutate(expectedRevision, profile =>
                {
                    var run = RequireRun(profile, capture.RunId);
                    if (!RaidStateMachine.CanCaptureOutcome(run.Status, capture.Outcome))
                        throw new InvalidRunTransitionException($"Run '{run.RunId}' is {run.Status} ({run.CapturedOutcome}) and cannot end as {capture.Outcome}.");
                    run.Status = RunLedgerStatus.OutcomeCaptured;
                    run.CapturedOutcome = capture.Outcome;
                    // The pouch comes first, so that its items are the ones to keep their instance ids.
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    run.CapturedSecurePouch = capture.SecurePouch == null ? null : SanitizePouch(capture.SecurePouch, ids);
                    run.CapturedInventory = capture.SurvivingInventory == null ? null : InventoryOperations.Sanitize(capture.SurvivingInventory, null, ids);
                    if (run.CapturedSecurePouch != null)
                        LimitFloor(run.SecurePouchFloor, run.CapturedSecurePouch);
                    run.SurvivalSeconds = capture.SurvivalSeconds;
                    run.ReachedNightfall = capture.ReachedNightfall;
                    run.LootedLastTransmission = capture.LootedLastTransmission;
                    run.ExtractionPointName = capture.ExtractionPointName ?? string.Empty;
                    run.FailureReason = capture.FailureReason ?? string.Empty;
                    if (capture.Facts != null)
                        run.CapturedFacts = capture.Facts.Clone();
                    if (string.IsNullOrEmpty(run.CapturedFacts.SectorId))
                        run.CapturedFacts.SectorId = run.SectorId ?? string.Empty;
                    run.CapturedFacts.NightfallReached |= capture.ReachedNightfall;
                    run.CapturedFacts.LastTransmissionIntercepted |= capture.LootedLastTransmission;
                    run.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
                _mirrorPending = true;
                return MirrorIfPending();
            }
        }

        public CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report)
        {
            lock (_gate)
            {
                RequireLoaded();
                RaidSummaryReport settled = null;
                CampaignProfile result;
                if (RaidSettlementCalculator.FindRecord(_current, runId) != null)
                {
                    // A retry legitimately carries a stale revision, so this comes before the revision check.
                    RaidSettlementCalculator.Settle(_current, runId, catalog, out settled);
                    result = _published;
                }
                else
                {
                    result = Mutate(expectedRevision, profile => RaidSettlementCalculator.Settle(profile, runId, catalog, out settled));
                }
                report = settled;
                return result;
            }
        }

        /// <summary>
        /// For changes at home only. While a run or a siege is in progress its ledger holds part of the campaign, so
        /// this is refused, and the mutator may not start one either: the dedicated steps are the only way to do that.
        /// </summary>
        public CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision)
        {
            if (mutator == null) throw new ArgumentNullException(nameof(mutator));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoLedger(profile);
                var updated = mutator(profile);
                if (updated != null)
                    RequireNoLedger(updated);
                return updated;
            });
        }

        /// <summary>
        /// Takes an item out of the floor for good, before it is used up or leaves the pouch. Only when the result
        /// has both <see cref="CheckpointBurnResult.Success"/> and <see cref="CheckpointBurnResult.MirrorSynced"/>
        /// may the caller go ahead; otherwise losing campaign.json could bring the item back. Calling again finishes
        /// an incomplete burn without a second revision. Putting an item back into the pouch never restores it here.
        /// Even an item that is not in the floor gets a go-ahead only once both files hold the current revision.
        /// </summary>
        public CheckpointBurnResult BurnSecurePouchFloor(string runId, string instanceId, long expectedRevision)
        {
            lock (_gate)
            {
                RequireLoaded();
                var run = RequireRun(_current, runId);
                if (run.Status != RunLedgerStatus.Active)
                    throw new InvalidRunTransitionException($"Run '{runId}' is {run.Status}; its secure pouch cannot change.");
                if (string.IsNullOrEmpty(instanceId))
                    return Result(false, false, "The item has no instance id.");

                var inFloor = run.SecurePouchFloor.Slots.Any(s => IsInstance(s, instanceId));
                if (inFloor)
                {
                    try
                    {
                        Mutate(expectedRevision, profile =>
                        {
                            profile.ActiveRun.SecurePouchFloor.Slots.RemoveAll(s => IsInstance(s, instanceId));
                            profile.ActiveRun.UpdatedUtc = DateTime.UtcNow;
                            return profile;
                        });
                    }
                    catch (Exception ex) when (IsFileError(ex))
                    {
                        return Result(false, true, "The campaign could not be saved: " + ex.Message);
                    }
                    _mirrorPending = true;
                }

                try
                {
                    if (IsMirrorPending() || !AreCheckpointFilesSynced())
                    {
                        RepairCheckpointFiles();
                        if (!AreCheckpointFilesSynced())
                        {
                            MarkMirrorPending();
                            return Result(false, inFloor, "The campaign files do not match what was written to them.");
                        }
                    }
                }
                catch (Exception ex) when (IsFileError(ex) || ex is SimulatedCrashException)
                {
                    return Result(false, inFloor, "The campaign files could not be brought up to date: " + ex.Message);
                }
                return Result(true, inFloor, string.Empty);
            }

            CheckpointBurnResult Result(bool success, bool wasInFloor, string message)
            {
                return new CheckpointBurnResult
                {
                    Success = success,
                    MirrorSynced = success,
                    WasInFloor = wasInFloor,
                    NewCampaignRevision = _current.CampaignRevision,
                    Message = message
                };
            }
        }

        /// <summary>
        /// Finishes copying the current revision to the backup, without a new revision, and restores campaign.json if
        /// it was lost or damaged meanwhile. Does nothing if no copy is pending; throws if it fails again.
        /// </summary>
        public CampaignProfile RetryPendingCheckpointMirror()
        {
            lock (_gate)
            {
                RequireLoaded();
                if (IsMirrorPending())
                    RepairCheckpointFiles();
                return _published;
            }
        }

        /// <summary>
        /// Moves items between the home and the secure pouch in one write, so that a crash can neither lose nor
        /// duplicate them. The mutator works on copies; if it returns false, nothing is written and the current
        /// profile is returned. Every item must still exist afterwards, unchanged and exactly once, and the pouch may
        /// only hold what <see cref="SecurePouchEligibilityPolicy"/> allows; otherwise this throws.
        /// </summary>
        public CampaignProfile TransferHomeAndSecurePouch(
            HomeInventorySnapshot currentHome,
            Func<HomeInventorySnapshot, SerializedInventory, bool> transferMutator,
            long expectedRevision)
        {
            if (currentHome == null) throw new ArgumentNullException(nameof(currentHome));
            if (transferMutator == null) throw new ArgumentNullException(nameof(transferMutator));
            lock (_gate)
            {
                RequireLoaded();
                RequireNoLedger(_current);
                if (expectedRevision != _current.CampaignRevision)
                    throw new RevisionConflictException(expectedRevision, _current.CampaignRevision);

                var slots = CapacityPlanResolver.Resolve(_current, _catalog).SecurePouchSlots;
                var home = InventoryOperations.Sanitize(currentHome, null, StoredIds(_current));
                var pouch = _current.SecurePouch.Clone();
                pouch.Capacity = slots;
                var before = IdentifyItems(home, pouch, _current.OverflowItems);
                if (!transferMutator(home, pouch))
                    return _published;

                var stored = InventoryOperations.EnumerateItems(pouch).ToList();
                if (stored.Count > slots)
                    throw new InvalidOperationException($"The secure pouch holds {slots} stacks, not {stored.Count}.");
                RequireConserved(before, IdentifyItems(home, pouch, _current.OverflowItems));
                foreach (var item in stored)
                {
                    if (!SecurePouchEligibilityPolicy.CanStore(item, _catalog, out var reason))
                        throw new InvalidOperationException($"'{item.TypeId}' may not be in the secure pouch: {reason}");
                }
                pouch.Capacity = slots;

                return Mutate(expectedRevision, profile =>
                {
                    profile.HomeInventory = InventoryOperations.Sanitize(home);
                    profile.SecurePouch = InventoryOperations.Sanitize(pouch, slots);
                    RecoveryKitPolicy.ClearConsumedKit(profile);
                    return profile;
                });
            }
        }

        /// <summary>
        /// Ends a run that the game did not finish. A siege has <see cref="RecoverInterruptedSiege"/>; with one in
        /// progress this throws and leaves the campaign as it is.
        /// </summary>
        public CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport)
        {
            lock (_gate)
            {
                RequireLoaded();
                recoveryReport = null;
                RequireNoSiege(_current);
                var run = _current.ActiveRun;
                if (run == null)
                    return _published;

                RaidSummaryReport settled = null;
                var result = Mutate(_current.CampaignRevision, profile =>
                {
                    var active = profile.ActiveRun;
                    switch (active.Status)
                    {
                        case RunLedgerStatus.Prepared:
                            active.CapturedOutcome = RunOutcomeKind.Refunded;
                            active.FailureReason = "The raid never started. Your loadout was returned.";
                            break;
                        case RunLedgerStatus.Active:
                            active.CapturedOutcome = RunOutcomeKind.Abandoned;
                            active.FailureReason = "The game closed during the raid. The deployed loadout was lost.";
                            break;
                        case RunLedgerStatus.Committed:
                            // Already applied; only the ledger entry is left over.
                            var record = RaidSettlementCalculator.FindRecord(profile, active.RunId);
                            settled = record == null ? null : RaidSettlementCalculator.ReportFromRecord(record, catalog);
                            profile.ActiveRun = null;
                            return profile;
                    }
                    var updated = RaidSettlementCalculator.Settle(profile, active.RunId, catalog, out settled);
                    updated.ActiveRun = null;
                    return updated;
                });
                recoveryReport = settled;
                return result;
            }
        }

        private void AcquireLock()
        {
            if (_lock != null)
                return;
            try
            {
                _lock = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                throw new IOException(
                    $"The campaign in '{CampaignDirectory}' is locked, most likely by another running copy of the game. Close it and try again. ({ex.Message})", ex);
            }
        }

        /// <summary>
        /// Copies a file written by a newer version of the mod aside before anything here can move or replace it, and
        /// returns whether it is one. Only the version numbers are read, because the rest may have changed shape.
        /// </summary>
        private bool PreserveNewerSchema(string path, out string detail)
        {
            if (!NeedsNewerReader(ParseLoosely(path), out detail))
                return false;
            KeepCopy(path, "campaign.unsupported");
            return true;
        }

        /// <summary>
        /// Whether the file belongs to a newer version of the mod: by its schema, or because it asks for a later
        /// milestone, which marks saves whose schema is the same but whose content this version does not understand.
        /// </summary>
        private static bool NeedsNewerReader(JObject raw, out string detail)
        {
            var schema = (raw?["SchemaVersion"] as JValue)?.Value as long?;
            var milestone = (raw?["MinimumReaderMilestone"] as JValue)?.Value as long?;
            detail = schema > CampaignProfile.CurrentSchemaVersion
                ? $"unsupported schema version {schema}; this version reads up to {CampaignProfile.CurrentSchemaVersion}"
                : milestone > CampaignProfile.CurrentReaderMilestone
                    ? $"it needs reader milestone {milestone}; this version is {CampaignProfile.CurrentReaderMilestone}"
                    : string.Empty;
            return detail.Length > 0;
        }

        /// <summary>
        /// Keeps the file's exact bytes as "prefix.timestamp.bak", which nothing here ever changes or replaces.
        /// A copy that an earlier attempt already made is reused.
        /// </summary>
        private void KeepCopy(string path, string prefix)
        {
            var content = File.ReadAllBytes(path);
            if (Directory.GetFiles(CampaignDirectory, prefix + ".*.bak").Any(f => File.ReadAllBytes(f).SequenceEqual(content)))
                return;

            // Written under a temporary name first, so that a .bak file is always complete.
            var temp = Path.Combine(CampaignDirectory, $"campaign.{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content, 0, content.Length);
                stream.Flush(true);
            }

            string target;
            var stamp = DateTime.UtcNow;
            do
            {
                target = Path.Combine(CampaignDirectory, $"{prefix}.{stamp:yyyyMMddHHmmssfff}.bak");
                stamp = stamp.AddMilliseconds(1);
            } while (File.Exists(target));
            File.Move(temp, target); // fails rather than overwrites
        }

        /// <summary>Keeps the original file, then converts its content. All steps together count as one revision.</summary>
        private CampaignProfile UpgradeFile(string path, CampaignProfile original, ContentCatalog catalog)
        {
            KeepCopy(path, $"campaign.v{original.SchemaVersion}.migrated");
            var upgraded = original;
            if (upgraded.SchemaVersion == 1)
                upgraded = MigrateV1ToV2(upgraded, catalog);
            if (upgraded.SchemaVersion == 2)
                upgraded = MigrateV2ToV3(upgraded, catalog);
            if (upgraded.SchemaVersion == 3)
                upgraded = MigrateV3ToV4(upgraded);
            upgraded.CampaignRevision = original.CampaignRevision + 1;
            Trace.TraceInformation($"[Campaign] Migrated revision {original.CampaignRevision} from schema {original.SchemaVersion} to {upgraded.SchemaVersion}; {upgraded.OverflowItems.Count} stacks are waiting in the overflow.");
            return upgraded;
        }

        /// <summary>
        /// Adds the hideout and the siege history to a version 3 campaign. No item moves or changes; in particular,
        /// the durability of gasoline is already stored in the game's own units and must not be converted. The
        /// argument is not modified and the revision stays the same.
        /// </summary>
        public static CampaignProfile MigrateV3ToV4(CampaignProfile v3)
        {
            if (v3 == null) throw new ArgumentNullException(nameof(v3));
            if (v3.SchemaVersion != 3)
                throw new ArgumentException($"Expected schema version 3, not {v3.SchemaVersion}.", nameof(v3));

            var v4 = v3.Clone();
            v4.MinimumReaderMilestone = CampaignProfile.CurrentReaderMilestone;
            v4.Hideout = new HideoutState();
            v4.ActiveSiege = null;
            v4.CompletedSieges = new List<CompletedSiegeRecord>();
            ResetMilestone5(v4);
            UpgradeMilestone6(v4);
            UpgradeMilestone7(v4, 0); // no version 3 campaign has standing per faction
            var before = v3.ActiveRun;
            var run = v4.ActiveRun;
            if (run != null)
                run.EmergencyTreatmentDeployed = false;

            RequireIdenticalItems("home", InventoryOperations.EnumerateItems(v3.HomeInventory), InventoryOperations.EnumerateItems(v4.HomeInventory));
            RequireIdenticalItems("overflow", v3.OverflowItems ?? new List<SerializedItem>(), v4.OverflowItems);
            RequireIdenticalItems("secure pouch", InventoryOperations.EnumerateItems(v3.SecurePouch), InventoryOperations.EnumerateItems(v4.SecurePouch));
            RequireIdenticalItems("deployed loadout", InventoryOperations.EnumerateItems(before?.DeployedLoadout), InventoryOperations.EnumerateItems(run?.DeployedLoadout));
            RequireIdenticalItems("captured loadout", InventoryOperations.EnumerateItems(before?.CapturedInventory), InventoryOperations.EnumerateItems(run?.CapturedInventory));
            RequireIdenticalItems("deployed secure pouch", InventoryOperations.EnumerateItems(before?.DeployedSecurePouch), InventoryOperations.EnumerateItems(run?.DeployedSecurePouch));
            RequireIdenticalItems("secure pouch floor", InventoryOperations.EnumerateItems(before?.SecurePouchFloor), InventoryOperations.EnumerateItems(run?.SecurePouchFloor));
            RequireIdenticalItems("captured secure pouch", InventoryOperations.EnumerateItems(before?.CapturedSecurePouch), InventoryOperations.EnumerateItems(run?.CapturedSecurePouch));

            UpgradeMilestone8(v4);
            v4.SchemaVersion = 4;
            v4.UpdatedUtc = DateTime.UtcNow;
            return v4;
        }

        /// <summary>
        /// Adds the secure pouch, empty, to a version 2 campaign. No item moves or changes. The argument is not
        /// modified and the revision stays the same.
        /// </summary>
        public static CampaignProfile MigrateV2ToV3(CampaignProfile v2, ContentCatalog catalog)
        {
            if (v2 == null) throw new ArgumentNullException(nameof(v2));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (v2.SchemaVersion != 2)
                throw new ArgumentException($"Expected schema version 2, not {v2.SchemaVersion}.", nameof(v2));

            var v3 = v2.Clone();
            v3.SecurePouch = SerializedInventory.Empty(Math.Max(1, catalog.Balance.SecurePouchCapacity));
            v3.UnlockedFlags = new List<string>();
            v3.Upgrades.SecureCaseLevel = 0;
            var run = v3.ActiveRun;
            if (run != null)
            {
                run.DeployedSecurePouch = SerializedInventory.Empty(1);
                run.SecurePouchFloor = SerializedInventory.Empty(1);
                run.CapturedSecurePouch = run.Status == RunLedgerStatus.OutcomeCaptured ? SerializedInventory.Empty(1) : null;
            }

            RequireIdenticalItems("home", InventoryOperations.EnumerateItems(v2.HomeInventory), InventoryOperations.EnumerateItems(v3.HomeInventory));
            RequireIdenticalItems("overflow", v2.OverflowItems ?? new List<SerializedItem>(), v3.OverflowItems);
            RequireIdenticalItems("deployed loadout", InventoryOperations.EnumerateItems(v2.ActiveRun?.DeployedLoadout), InventoryOperations.EnumerateItems(run?.DeployedLoadout));
            RequireIdenticalItems("captured loadout", InventoryOperations.EnumerateItems(v2.ActiveRun?.CapturedInventory), InventoryOperations.EnumerateItems(run?.CapturedInventory));

            v3.SchemaVersion = 3;
            v3.UpdatedUtc = DateTime.UtcNow;
            return v3;
        }

        /// <summary>
        /// Converts a version 1 campaign without losing slots or items. The argument is not modified.
        /// Throws if the items do not add up afterwards, in which case nothing may be written.
        /// </summary>
        public static CampaignProfile MigrateV1ToV2(CampaignProfile v1, ContentCatalog catalog)
        {
            if (v1 == null) throw new ArgumentNullException(nameof(v1));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));
            if (v1.SchemaVersion != 1)
                throw new ArgumentException($"Expected schema version 1, not {v1.SchemaVersion}.", nameof(v1));

            var v2 = v1.Clone();
            var home = v2.HomeInventory;
            var run = v2.ActiveRun;
            // During a run the carried inventories live in the ledger, so it counts towards the entitlement too.
            v2.LegacyEntitlements = new LegacyCapacityEntitlements
            {
                MinStashSlots = Math.Max(LegacyStashSlots, CapacityPlanResolver.RequiredSlots(home.Stash)),
                MinBackpackSlots = Math.Max(12, Math.Max(CapacityPlanResolver.RequiredSlots(home.PlayerInventory),
                    CapacityPlanResolver.RequiredSlots(run?.DeployedLoadout.PlayerInventory))),
                MinHotbarSlots = Math.Max(3, Math.Max(CapacityPlanResolver.RequiredSlots(home.Hotbar),
                    CapacityPlanResolver.RequiredSlots(run?.DeployedLoadout.Hotbar)))
            };
            v2.Upgrades.SmugglerStashLevel = MaxStashUpgradeLevel;
            v2.Upgrades.WorkbenchLevel = Math.Max(1, v2.Upgrades.WorkbenchLevel);
            v2.MerchantState = FirstVisit(catalog);
            v2.Contracts = new ContractBoardState();

            home.Stash.Capacity = v2.LegacyEntitlements.MinStashSlots;
            home.PlayerInventory.Capacity = v2.LegacyEntitlements.MinBackpackSlots;
            home.Hotbar.Capacity = v2.LegacyEntitlements.MinHotbarSlots;
            v2.HomeInventory = home = InventoryOperations.Sanitize(home, catalog.Balance);

            v2.OverflowItems = v2.OverflowItems.SelectMany(i => Split(i, catalog)).ToList();
            SplitStacks(home.Stash, catalog, v2.OverflowItems);
            SplitStacks(home.PlayerInventory, catalog, v2.OverflowItems);
            SplitStacks(home.Hotbar, catalog, v2.OverflowItems);
            if (run != null)
            {
                run.DeployedLoadout = MigrateLoadout(run.DeployedLoadout, catalog);
                if (run.CapturedInventory != null)
                    run.CapturedInventory = MigrateLoadout(run.CapturedInventory, catalog);
                run.CapturedFacts.SectorId = run.SectorId ?? string.Empty;
                run.CapturedFacts.NightfallReached |= run.ReachedNightfall;
                run.CapturedFacts.LastTransmissionIntercepted |= run.LootedLastTransmission;
            }

            RequireSameItems("home", OwnedItems(v1), OwnedItems(v2));
            RequireSameItems("deployed loadout", InventoryOperations.EnumerateItems(v1.ActiveRun?.DeployedLoadout), InventoryOperations.EnumerateItems(run?.DeployedLoadout));
            RequireSameItems("captured loadout", InventoryOperations.EnumerateItems(v1.ActiveRun?.CapturedInventory), InventoryOperations.EnumerateItems(run?.CapturedInventory));

            v2.SchemaVersion = 2;
            v2.CampaignRevision = v1.CampaignRevision + 1;
            v2.UpdatedUtc = DateTime.UtcNow;
            return v2;
        }

        private static LoadoutSnapshot MigrateLoadout(LoadoutSnapshot loadout, ContentCatalog catalog)
        {
            var result = InventoryOperations.Sanitize(loadout, catalog.Balance);
            SplitStacks(result.PlayerInventory, catalog, null);
            SplitStacks(result.Hotbar, catalog, null);
            return result;
        }

        /// <summary>
        /// Cuts stacks down to the catalog limit. The cut-off pieces go to free slots, then to
        /// <paramref name="overflow"/>. Without one the inventory grows: a run's items must stay in its ledger,
        /// so that they share its outcome, and settlement moves whatever is beyond the real capacity.
        /// </summary>
        private static void SplitStacks(SerializedInventory inventory, ContentCatalog catalog, List<SerializedItem> overflow)
        {
            foreach (var slot in inventory.Slots.ToList())
            {
                var pieces = Split(slot.Item, catalog);
                slot.Item = pieces[0];
                foreach (var piece in pieces.Skip(1))
                {
                    var index = InventoryOperations.FindFreeSlot(inventory);
                    if (index < 0 && overflow != null)
                    {
                        overflow.Add(piece);
                        continue;
                    }
                    if (index < 0)
                        index = inventory.Capacity++;
                    inventory.Slots.Add(new SerializedSlot { Index = index, Item = piece });
                }
            }
            inventory.Slots.Sort((x, y) => x.Index.CompareTo(y.Index));
        }

        /// <summary>The first piece keeps the identity. Items the catalog does not know have no known limit and stay whole.</summary>
        private static List<SerializedItem> Split(SerializedItem item, ContentCatalog catalog)
        {
            var entry = catalog.FindItem(item.TypeId);
            var limit = entry == null ? int.MaxValue : Math.Max(1, entry.MaxStack);
            var pieces = new List<SerializedItem> { item };
            var remaining = item.Amount - limit;
            item.Amount = Math.Min(item.Amount, limit);
            while (remaining > 0)
            {
                var piece = item.Clone();
                piece.InstanceId = Guid.NewGuid().ToString("N");
                piece.Amount = Math.Min(remaining, limit);
                piece.ShouldBeActive = false;
                pieces.Add(piece);
                remaining -= piece.Amount;
            }
            return pieces;
        }

        private static IEnumerable<SerializedItem> OwnedItems(CampaignProfile profile)
        {
            return InventoryOperations.EnumerateItems(profile.HomeInventory)
                .Concat((profile.OverflowItems ?? new List<SerializedItem>()).Where(i => !InventoryOperations.IsEmpty(i)));
        }

        private static void RequireSameItems(string place, IEnumerable<SerializedItem> before, IEnumerable<SerializedItem> after)
        {
            var difference = new Dictionary<string, long>(StringComparer.Ordinal);
            Tally(before, 1);
            Tally(after, -1);
            var wrong = difference.Where(d => d.Value != 0).Select(d => d.Key).ToList();
            if (wrong.Count > 0)
                throw new InvalidDataException($"Migrating the {place} would change the number of: {string.Join(", ", wrong)}. The campaign has been left untouched.");

            void Tally(IEnumerable<SerializedItem> items, int sign)
            {
                foreach (var item in items)
                {
                    var key = $"{item.TypeId} ({item.Origin})";
                    difference.TryGetValue(key, out var amount);
                    difference[key] = amount + sign * (long)item.Amount;
                }
            }
        }

        private static void RequireIdenticalItems(string place, IEnumerable<SerializedItem> before, IEnumerable<SerializedItem> after)
        {
            // Everything about an item, not only its type and amount.
            if (!Describe(before).SequenceEqual(Describe(after)))
                throw new InvalidDataException($"Migrating the {place} would change its items. The campaign has been left untouched.");

            IEnumerable<string> Describe(IEnumerable<SerializedItem> items) => items.Where(i => i != null).Select(i => JsonConvert.SerializeObject(i));
        }

        private static MerchantState FirstVisit(ContentCatalog catalog)
        {
            var first = catalog.Merchants?.RotationOrder?.FirstOrDefault();
            return new MerchantState { ActiveMerchantId = string.IsNullOrEmpty(first) ? "wolfman" : first };
        }

        private static JObject ParseLoosely(string path)
        {
            if (!File.Exists(path))
                return null;
            try
            {
                return JToken.Parse(File.ReadAllText(path)) as JObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private string DescribeRecovery(CampaignProfile backup, string mainError)
        {
            var detail = $"campaign.json could not be used ({mainError}). Restored revision {backup.CampaignRevision} from {backup.UpdatedUtc:u}; any later changes were rolled back.";

            // The damaged file may still say what was lost.
            var lost = ParseLoosely(_main);
            if (lost?["ActiveRun"] is JObject lostRun)
                detail += $" The unusable file held run '{lostRun["RunId"]}' as {StatusName(lostRun, n => ((RunLedgerStatus)n).ToString())}.";
            if (lost?["ActiveSiege"] is JObject lostSiege)
                detail += $" The unusable file held siege '{lostSiege["SiegeId"]}' as {StatusName(lostSiege, n => ((SiegeLedgerStatus)n).ToString())}.";

            var siege = backup.ActiveSiege;
            if (siege != null)
            {
                detail += $" The restored campaign holds siege '{siege.SiegeId}' as {siege.Status}";
                switch (siege.Status)
                {
                    case SiegeLedgerStatus.Prepared:
                        return detail + ": if the siege had already started, that was rolled back and the loadout is refunded.";
                    case SiegeLedgerStatus.Active:
                        return detail + ": if an outcome had already been captured, it was rolled back and the siege counts as lost.";
                    case SiegeLedgerStatus.OutcomeCaptured:
                        return detail + $" ({siege.CapturedOutcome}): if it had already been settled, that was rolled back and it is settled again.";
                    default:
                        return detail + ".";
                }
            }

            var run = backup.ActiveRun;
            if (run == null)
                return detail + " The restored campaign has no run in progress.";
            detail += $" The restored campaign holds run '{run.RunId}' as {run.Status}";
            switch (run.Status)
            {
                case RunLedgerStatus.Prepared:
                    return detail + ": if the raid had already started, that was rolled back and the loadout is refunded.";
                case RunLedgerStatus.Active:
                    return detail + ": if an outcome had already been captured, it was rolled back and the raid counts as abandoned.";
                case RunLedgerStatus.OutcomeCaptured:
                    return detail + $" ({run.CapturedOutcome}): if it had already been settled, that was rolled back and it is settled again.";
                default:
                    return detail + ".";
            }

            string StatusName(JObject ledger, Func<long, string> nameOf)
            {
                var status = (ledger["Status"] as JValue)?.Value;
                return status is long number ? nameOf(number) : status?.ToString() ?? "unknown";
            }
        }

        private CampaignProfile Mutate(long expectedRevision, Func<CampaignProfile, CampaignProfile> change)
        {
            lock (_gate)
            {
                RequireLoaded();
                if (expectedRevision != _current.CampaignRevision)
                    throw new RevisionConflictException(expectedRevision, _current.CampaignRevision);

                var changed = change(_current.Clone());
                if (changed == null)
                    throw new InvalidOperationException("A profile mutation returned no profile.");
                // Cloning the result detaches it from anything the mutator may still reference.
                var updated = changed.Clone();
                // The next load would reject such a file, and with it everything saved since the backup.
                var hideoutError = FindHideoutStateError(updated.Hideout);
                // Before cloning, which would quietly repair missing lists and entries.
                if (hideoutError.Length == 0)
                    hideoutError = FindSiegeStateError(changed);
                if (hideoutError.Length == 0)
                    hideoutError = FindInsuranceError(changed);
                if (hideoutError.Length == 0)
                    hideoutError = FindEntryKeyError(changed);
                if (hideoutError.Length == 0)
                    hideoutError = FindFactionStateError(changed);
                if (hideoutError.Length == 0)
                    hideoutError = FindMilestone8Error(changed);
                if (hideoutError.Length > 0)
                    throw new InvalidOperationException($"The change would make the campaign invalid: {hideoutError}.");
                updated.LoadoutPresets = CampaignProfile.NormalizeLoadoutPresets(updated.LoadoutPresets);
                updated.SchemaVersion = CampaignProfile.CurrentSchemaVersion;
                updated.MinimumReaderMilestone = CampaignProfile.CurrentReaderMilestone;
                updated.CampaignRevision = _current.CampaignRevision + 1;
                updated.UpdatedUtc = DateTime.UtcNow;
                // Describes the backup of one particular revision, so it is never part of the next one.
                SetMirrorPending(updated, false);
                return Track(() => Write(updated));
            }
        }

        private CampaignProfile Write(CampaignProfile profile)
        {
            WriteFiles(profile);
            // The rotation has just moved the revision that was waiting to be mirrored into the backup.
            _mirrorPending = false;
            return Publish(profile);
        }

        private CampaignProfile Publish(CampaignProfile profile)
        {
            _current = profile;
            _published = profile.Clone();
            SetMirrorPending(_published, _mirrorPending);
            return _published;
        }

        private static void SetMirrorPending(CampaignProfile profile, bool pending)
        {
            if (profile.ActiveRun != null)
                profile.ActiveRun.CheckpointMirrorPending = pending;
            if (profile.ActiveSiege != null)
                profile.ActiveSiege.CheckpointMirrorPending = pending;
        }

        private static bool SaysMirrorPending(CampaignProfile profile)
        {
            return profile.ActiveRun?.CheckpointMirrorPending == true || profile.ActiveSiege?.CheckpointMirrorPending == true;
        }

        /// <summary>Publishes what campaign.json holds, and finishes a mirror that a crash may have interrupted.</summary>
        private CampaignProfile PublishLoaded(CampaignProfile profile)
        {
            _committed = File.ReadAllBytes(_main);
            _mirrorPending = SaysMirrorPending(profile) || IsBackupBehind(profile.ActiveRun) || IsBackupBehind(profile.ActiveSiege);
            SetMirrorPending(profile, false);
            Publish(profile);
            return MirrorIfPending();
        }

        /// <summary>Whether falling back to campaign.previous.json would undo an irreversible step of this run.</summary>
        private bool IsBackupBehind(ActiveRunLedger run)
        {
            if (run == null || (run.Status != RunLedgerStatus.Active && run.Status != RunLedgerStatus.OutcomeCaptured))
                return false;
            if (!TryRead(_previous, out var backup, out _) || backup.ActiveRun == null)
                return true;
            var older = backup.ActiveRun;
            return older.RunId != run.RunId
                || older.Status != run.Status
                || older.CapturedOutcome != run.CapturedOutcome
                || JsonConvert.SerializeObject(older.SecurePouchFloor) != JsonConvert.SerializeObject(run.SecurePouchFloor);
        }

        /// <summary>As above, for a siege. Every checkpoint of one counts, as each records damage that is final.</summary>
        private bool IsBackupBehind(ActiveSiegeLedger siege)
        {
            if (siege == null || (siege.Status != SiegeLedgerStatus.Active && siege.Status != SiegeLedgerStatus.OutcomeCaptured))
                return false;
            if (!TryRead(_previous, out var backup, out _) || backup.ActiveSiege == null)
                return true;
            var older = backup.ActiveSiege;
            return older.SiegeId != siege.SiegeId
                || older.Status != siege.Status
                || older.CapturedOutcome != siege.CapturedOutcome
                || older.DamageRevision != siege.DamageRevision;
        }

        private bool IsMirrorPending()
        {
            return _mirrorPending || SaysMirrorPending(_current);
        }

        /// <summary>
        /// Tries to finish a pending mirror. The revision itself is already committed, so a file error only leaves
        /// the mirror pending: the published ledger says so, and the next write or retry completes it.
        /// </summary>
        private CampaignProfile MirrorIfPending()
        {
            if (!IsMirrorPending())
                return _published;
            try
            {
                SyncCheckpointMirror();
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                Trace.TraceWarning("[Campaign] The backup could not be brought up to date yet: " + ex.Message);
            }
            return _published;
        }

        /// <summary>
        /// Replaces campaign.previous.json with the exact bytes of the revision in campaign.json, which is complete
        /// throughout. The bytes come from memory, so damage to campaign.json cannot spread. No new revision.
        /// </summary>
        private void SyncCheckpointMirror()
        {
            _mirrorPending = true;
            var temp = Path.Combine(CampaignDirectory, $"campaign.{Guid.NewGuid():N}.tmp");
            try
            {
                Track(() =>
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(_committed, 0, _committed.Length);
                        stream.Flush(true);
                    }
                    Boundary(WriteBoundary.BeforeBackupMirror);
                    MoveInto(temp, _previous);
                    Boundary(WriteBoundary.AfterBackupMirror);
                    return true;
                });
                _mirrorPending = false;
                SetMirrorPending(_current, false);
            }
            finally
            {
                if (_mirrorPending)
                    TryDelete(temp);
                Publish(_current);
            }
        }

        /// <summary>Brings both files to the revision in memory. Throws, with the mirror left pending, if that fails.</summary>
        private void RepairCheckpointFiles()
        {
            try
            {
                Track(() =>
                {
                    EnsureMainFromCommitted();
                    return true;
                });
            }
            catch
            {
                MarkMirrorPending();
                throw;
            }
            SyncCheckpointMirror();
        }

        /// <summary>Whether both files hold exactly the committed revision. Reads them, so a locked file throws.</summary>
        private bool AreCheckpointFilesSynced()
        {
            return HoldsCommitted(_main) && HoldsCommitted(_previous);
        }

        private bool HoldsCommitted(string path)
        {
            return _committed != null && File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(_committed);
        }

        /// <summary>Rebuilds campaign.json from memory if it was lost or damaged after it was written.</summary>
        private void EnsureMainFromCommitted()
        {
            if (_committed == null || HoldsCommitted(_main))
                return;
            var temp = Path.Combine(CampaignDirectory, $"campaign.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(_committed, 0, _committed.Length);
                    stream.Flush(true);
                }
                MoveInto(temp, _main);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
            Trace.TraceWarning("[Campaign] campaign.json was missing or damaged and has been rebuilt from memory.");
        }

        /// <summary>Puts a finished file in place of the target in one step, so that the target never goes missing.</summary>
        private static void MoveInto(string temp, string target)
        {
            if (File.Exists(target))
                File.Replace(temp, target, null);
            else
                File.Move(temp, target);
        }

        private void MarkMirrorPending()
        {
            _mirrorPending = true;
            if (_current != null)
                Publish(_current);
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                // Leftover temp files are removed on the next load.
            }
        }

        private static bool IsFileError(Exception ex) => ex is IOException || ex is UnauthorizedAccessException;

        private void WriteFiles(CampaignProfile profile)
        {
            var bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(profile, Json));
            var temp = Path.Combine(CampaignDirectory, $"campaign.{Guid.NewGuid():N}.tmp");
            var backupDeleted = false;
            var rotated = false;
            try
            {
                Boundary(WriteBoundary.BeforeTempWrite);
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length / 2);
                    Boundary(WriteBoundary.DuringTempWrite);
                    stream.Write(bytes, bytes.Length / 2, bytes.Length - bytes.Length / 2);
                    stream.Flush(true);
                }
                Boundary(WriteBoundary.AfterTempWrite);

                if (File.Exists(_main))
                {
                    File.Delete(_previous);
                    backupDeleted = true;
                    Boundary(WriteBoundary.AfterBackupDeleted);
                    File.Move(_main, _previous);
                    rotated = true;
                    Boundary(WriteBoundary.AfterRotate);
                }
                File.Move(temp, _main);
            }
            catch (Exception ex) when (!(ex is SimulatedCrashException))
            {
                RollBack(temp, rotated);
                // The old backup is gone and nothing has taken its place.
                if (backupDeleted)
                    MarkMirrorPending();
                throw;
            }
            _committed = bytes;
            Boundary(WriteBoundary.AfterCommit);
        }

        private void RollBack(string temp, bool rotated)
        {
            try
            {
                if (rotated && !File.Exists(_main))
                    File.Move(_previous, _main);
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The original error is the one to report. LoadOrCreate copes with whatever is left on disk.
            }
        }

        private void Boundary(string name)
        {
            if (FaultInjector != null && FaultInjector(name))
                throw new SimulatedCrashException(name);
        }

        private T Track<T>(Func<T> action)
        {
            try
            {
                var result = action();
                LastError = string.Empty;
                return result;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                throw;
            }
        }

        /// <summary>Only bad content counts as unreadable. A locked or forbidden file is an error, not corruption.</summary>
        private static bool TryRead(string path, out CampaignProfile profile, out string error)
        {
            profile = null;
            if (!File.Exists(path))
            {
                error = "file is missing";
                return false;
            }
            JObject raw;
            try
            {
                var text = File.ReadAllText(path);
                profile = JsonConvert.DeserializeObject<CampaignProfile>(text, Json);
                raw = profile == null ? null : JObject.Parse(text);
            }
            catch (JsonException ex)
            {
                profile = null;
                error = ex.Message;
                return false;
            }

            error = profile == null ? "file is empty"
                : raw["SchemaVersion"]?.Type != JTokenType.Integer ? "schema version is missing"
                : NeedsNewerReader(raw, out var newerDetail) ? newerDetail
                : profile.SchemaVersion < 1 ? $"unsupported schema version {profile.SchemaVersion}"
                : profile.CampaignRevision < 1 ? $"invalid revision {profile.CampaignRevision}"
                : profile.HomeInventory?.Stash == null || profile.HomeInventory.PlayerInventory == null || profile.HomeInventory.Hotbar == null ? "home inventory is missing"
                : profile.SchemaVersion >= 3 ? FindPouchError(raw, profile.ActiveRun?.Status)
                : string.Empty;
            if (error.Length == 0 && profile.SchemaVersion >= 4)
            {
                error = FindVersion4Error(raw, profile);
                if (error.Length == 0)
                {
                    var originalMilestone = profile.MinimumReaderMilestone;
                    if (originalMilestone < CampaignProfile.TargetMilestone5ReaderMilestone)
                        ResetMilestone5(profile);
                    else
                        profile.LoadoutPresets = CampaignProfile.NormalizeLoadoutPresets(profile.LoadoutPresets);
                    if (originalMilestone < CampaignProfile.TargetMilestone6ReaderMilestone)
                        UpgradeMilestone6(profile);
                    if (originalMilestone < CampaignProfile.TargetMilestone7ReaderMilestone)
                        UpgradeMilestone7(profile, originalMilestone);
                    if (originalMilestone < CampaignProfile.TargetMilestone8ReaderMilestone)
                        UpgradeMilestone8(profile);
                }
            }
            return error.Length == 0;
        }

        /// <summary>For files from before milestone 420, which cannot say anything meaningful about these.</summary>
        private static void ResetMilestone5(CampaignProfile profile)
        {
            profile.LoadoutPresets = CampaignProfile.NormalizeLoadoutPresets(null);
            profile.Questlines = new List<MerchantQuestProgress>();
            profile.InsuranceDeliveries = new List<InsuranceDelivery>();
            profile.ConditionEpoch = 0;
        }

        /// <summary>Seeds per-faction standing for pre-430 saves from the legacy global standing value.</summary>
        private static void UpgradeMilestone6(CampaignProfile profile)
        {
            FactionStandingPolicy.EnsureInitialized(profile, Math.Max(0, profile.Standing));
        }

        /// <summary>
        /// Splits merchant trust off for pre-440 saves, so that no shop tier is lost, and then narrows faction
        /// standing to its new limits. Before milestone 430 there was only the global standing to go by.
        /// </summary>
        private static void UpgradeMilestone7(CampaignProfile profile, int originalMilestone)
        {
            var trust = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var missing = Math.Max(0, profile.Standing);
            if (originalMilestone >= CampaignProfile.TargetMilestone6ReaderMilestone)
            {
                missing = 0;
                // Not through GetStanding, which already applies the new upper limit.
                foreach (var kv in profile.FactionStanding)
                    trust[kv.Key] = Math.Max(0, kv.Value);
            }
            profile.MerchantTrust = trust;
            MerchantTrustPolicy.EnsureInitialized(profile, missing);
            FactionStandingPolicy.EnsureInitializedWithDefaults(profile);
        }

        /// <summary>
        /// Adds empty furniture lists for pre-450 saves. Instance ids shared by items at home, which older versions
        /// accepted, are replaced: the milestone 450 checks would refuse every later write.
        /// </summary>
        private static void UpgradeMilestone8(CampaignProfile profile)
        {
            profile.HomeInventory.FurnitureContainers = profile.HomeInventory.FurnitureContainers ?? new List<HideoutContainerSnapshot>();
            profile.Hideout.MovedFurniture = profile.Hideout.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in InventoryOperations.EnumerateItems(profile.HomeInventory))
            {
                if (string.IsNullOrEmpty(item.InstanceId) || ids.Add(item.InstanceId))
                    continue;
                item.InstanceId = Guid.NewGuid().ToString("N");
                ids.Add(item.InstanceId);
            }
        }

        /// <summary>
        /// Like <see cref="FindPouchError"/>, looks for what must be written in the file itself, then at the values.
        /// Returns an empty string if there is nothing wrong.
        /// </summary>
        private static string FindVersion4Error(JObject raw, CampaignProfile profile)
        {
            if (raw["MinimumReaderMilestone"]?.Type != JTokenType.Integer)
                return "minimum reader milestone is missing";
            if (!(raw["Hideout"] is JObject hideout))
                return "hideout is missing";
            if (!(raw["CompletedSieges"] is JArray))
                return "completed sieges are missing";
            if (!(hideout["PerkRanks"] is JObject ranks))
                return "hideout perk ranks are missing";
            if (!(hideout["Fortifications"] is JArray))
                return "hideout fortifications are missing";
            if (!(hideout["PlacedTraps"] is JArray))
                return "hideout traps are missing";
            if (hideout["GeneratorFuelUnits"]?.Type != JTokenType.Integer)
                return "hideout generator fuel is missing";
            if (hideout["GeneratorOn"]?.Type != JTokenType.Boolean)
                return "hideout generator state is missing";
            if (hideout["PreparedEmergencyTreatment"]?.Type != JTokenType.Boolean)
                return "hideout emergency treatment state is missing";
            if (hideout["RawEssence"]?.Type != JTokenType.Integer)
                return "hideout raw essence is missing";
            if (hideout["CookedEssence"]?.Type != JTokenType.Integer)
                return "hideout cooked essence is missing";
            if (hideout["Heat"]?.Type != JTokenType.Integer)
                return "hideout heat is missing";
            var unlockedToken = hideout["UnlockedSkills"];
            if (unlockedToken != null && unlockedToken.Type != JTokenType.Null)
            {
                if (!(unlockedToken is JArray unlockedArr))
                    return "hideout unlocked skills must be an array";
                var seenSkills = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in unlockedArr)
                {
                    if (item.Type != JTokenType.String)
                        return "hideout unlocked skill id must be a string";
                    var id = (string)item;
                    if (string.IsNullOrWhiteSpace(id))
                        return "hideout unlocked skill id is empty";
                    if (!seenSkills.Add(id))
                        return $"hideout skill '{id}' is listed twice";
                }
            }
            // The same branch in two spellings would leave it to chance which rank counts.
            var branches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rank in ranks.Properties())
            {
                if (rank.Value.Type != JTokenType.Integer)
                    return $"hideout perk '{rank.Name}' has no valid rank";
                if (!branches.Add(rank.Name))
                    return $"hideout perk '{rank.Name}' is listed twice";
            }
            if (raw["ActiveRun"] is JObject run && run["EmergencyTreatmentDeployed"]?.Type != JTokenType.Boolean)
                return "the active run does not say whether an emergency treatment was deployed";
            if (profile.ActiveRun != null && profile.ActiveSiege != null)
                return "a run and a siege are active at the same time";
            var error = FindHideoutStateError(profile.Hideout);
            if (error.Length == 0)
                error = FindSiegeStateError(hideout, raw["ActiveSiege"], profile);
            return error.Length > 0 || profile.MinimumReaderMilestone < CampaignProfile.TargetMilestone5ReaderMilestone
                ? error
                : FindMilestone5Error(raw, profile);
        }

        private static string FindMilestone5Error(JObject raw, CampaignProfile profile)
        {
            if (!(raw["LoadoutPresets"] is JArray))
                return "loadout presets are missing";
            if (!(raw["Questlines"] is JArray))
                return "questlines are missing";
            if (!(raw["InsuranceDeliveries"] is JArray))
                return "insurance deliveries are missing";
            if (raw["ConditionEpoch"]?.Type != JTokenType.Integer)
                return "condition epoch is missing";
            var error = FindEntryKeyError((raw["ActiveRun"] as JObject)?["EntryKeyEscrow"], profile);
            if (error.Length == 0)
                error = FindInsuranceError(raw["InsuranceDeliveries"], (raw["ActiveRun"] as JObject)?["Insurance"], profile);
            return error.Length > 0 || profile.MinimumReaderMilestone < CampaignProfile.TargetMilestone6ReaderMilestone
                ? error
                : FindMilestone6Error(raw, profile);
        }

        private static string FindMilestone6Error(JObject raw, CampaignProfile profile)
        {
            var isMilestone7 = profile.MinimumReaderMilestone >= CampaignProfile.TargetMilestone7ReaderMilestone;
            var error = FindFactionStandingError(raw["FactionStanding"], isMilestone7 ? FactionStandingPolicy.MaxStanding : Milestone6MaxStanding);
            if (error.Length == 0)
                error = FindAttackerFactionError((raw["Hideout"] as JObject)?["PendingSiege"], raw["ActiveSiege"], profile);
            return error.Length > 0 || !isMilestone7
                ? error
                : FindMilestone7Error(raw, profile);
        }

        private static string FindMilestone7Error(JObject raw, CampaignProfile profile)
        {
            var error = FindMerchantTrustError(raw["MerchantTrust"]);
            return error.Length > 0 || profile.MinimumReaderMilestone < CampaignProfile.TargetMilestone8ReaderMilestone
                ? error
                : FindMilestone8Error(raw, profile);
        }

        /// <summary>The same check for a profile about to be written.</summary>
        private static string FindMilestone8Error(CampaignProfile profile)
        {
            var raw = JObject.Parse(JsonConvert.SerializeObject(new
            {
                HomeInventory = new { profile.HomeInventory?.FurnitureContainers },
                Hideout = new { profile.Hideout?.MovedFurniture, profile.Hideout?.BuiltFurniture, profile.Hideout?.Plan, profile.Hideout?.Mess, profile.Hideout?.MerchantSpot }
            }, Json));
            return FindMilestone8Error(raw, profile);
        }

        private static string FindMilestone8Error(JObject raw, CampaignProfile profile)
        {
            var error = FindFurnitureContainerError((raw["HomeInventory"] as JObject)?["FurnitureContainers"]);
            if (error.Length > 0)
                return error;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in InventoryOperations.EnumerateItems(profile.HomeInventory))
            {
                if (!string.IsNullOrEmpty(item.InstanceId) && !ids.Add(item.InstanceId))
                    return $"home inventory has a duplicate item id '{item.InstanceId}'";
            }
            error = FindMovedFurnitureError((raw["Hideout"] as JObject)?["MovedFurniture"]);
            if (error.Length == 0)
                error = FindBuiltFurnitureError((raw["Hideout"] as JObject)?["BuiltFurniture"]);
            if (error.Length == 0)
                error = FindMessError((raw["Hideout"] as JObject)?["Mess"], "the hideout");
            if (error.Length == 0)
                error = FindMerchantSpotError((raw["Hideout"] as JObject)?["MerchantSpot"]);
            return error.Length > 0 ? error : FindPlanError((raw["Hideout"] as JObject)?["Plan"], profile);
        }

        private static string FindMerchantSpotError(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;
            if (!(token is JObject spot) || !IsFinite(spot["X"]) || !IsFinite(spot["Z"]) || !IsFinite(spot["Yaw"]))
                return "merchant spot has no valid position";
            return string.Empty;
        }

        /// <summary>Missing in campaigns from before cleaning.</summary>
        private static string FindMessError(JToken token, string name)
        {
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;
            if (!(token is JArray mess))
                return $"the dirt of {name} is not a list";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in mess)
            {
                if (!(entry is JObject record) || !IsText(record["Id"]) || !IsText(record["Kind"]) || string.IsNullOrWhiteSpace((string)record["Kind"]))
                    return $"the dirt of {name} has an entry without a kind";
                if (!ids.Add((string)record["Id"]))
                    return $"the dirt '{(string)record["Id"]}' of {name} is listed twice";
                if (!IsFinite(record["X"]) || !IsFinite(record["Z"]) || !IsFinite(record["Yaw"]) || !IsInteger(record["Look"], 0, out _))
                    return $"the dirt '{(string)record["Id"]}' of {name} has no valid position";
            }
            return string.Empty;
        }

        /// <summary>Missing in campaigns from before the floor plan, which show the house as it was found.</summary>
        private static string FindPlanError(JToken token, CampaignProfile profile)
        {
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;
            if (!(token is JObject plan))
                return "floor plan is not an object";
            foreach (var name in new[] { "Floor", "WallsX", "WallsZ" })
            {
                if (!(plan[name] is JArray runs) || runs.Any(run => !(run is JObject) || !IsInteger(run["Length"], 1, out _)))
                    return "floor plan has an invalid run";
            }
            return HideoutPlanGrid.FindError(profile.Hideout?.Plan);
        }

        private static string FindFurnitureContainerError(JToken token)
        {
            if (!(token is JArray containers))
                return "furniture containers are missing";
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in containers)
            {
                if (!(entry is JObject container) || !IsText(container["ContainerId"]) || string.IsNullOrWhiteSpace((string)container["ContainerId"]))
                    return "furniture containers have an entry without a container id";
                var id = (string)container["ContainerId"];
                if (!ids.Add(id))
                    return $"furniture container '{id}' is listed twice";
                var error = FindInventoryError(container["Inventory"], $"furniture container '{id}'", 0);
                if (error.Length > 0)
                    return error;
            }
            return string.Empty;
        }

        private static string FindMovedFurnitureError(JToken token)
        {
            if (!(token is JArray moved))
                return "moved furniture is missing";
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in moved)
            {
                if (!(entry is JObject record) || !IsText(record["FurnitureId"]) || string.IsNullOrWhiteSpace((string)record["FurnitureId"]))
                    return "moved furniture has an entry without a furniture id";
                var id = (string)record["FurnitureId"];
                if (!ids.Add(id))
                    return $"moved furniture '{id}' is listed twice";
                if (!IsFinite(record["WorldX"]) || !IsFinite(record["WorldZ"]) || !IsFinite(record["RotationY"]))
                    return $"moved furniture '{id}' has no valid position";
            }
            return string.Empty;
        }

        /// <summary>The list was added within milestone 450, so files without it are fine.</summary>
        private static string FindBuiltFurnitureError(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;
            if (!(token is JArray built))
                return "built furniture is not a list";
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in built)
            {
                if (!(entry is JObject record) || !IsText(record["FurnitureId"]) || !HideoutBuildPolicy.IsBuiltId((string)record["FurnitureId"]))
                    return "built furniture has an entry without a furniture id";
                var id = (string)record["FurnitureId"];
                if (!ids.Add(id))
                    return $"built furniture '{id}' is listed twice";
                if (!IsText(record["TypeId"]) || string.IsNullOrWhiteSpace((string)record["TypeId"]))
                    return $"built furniture '{id}' has no type";
                if (!IsFinite(record["WorldX"]) || !IsFinite(record["WorldZ"]) || !IsFinite(record["RotationY"]))
                    return $"built furniture '{id}' has no valid position";
                // Missing in campaigns from before barricades.
                if (record["Health"] != null && !IsInteger(record["Health"], 0, out _))
                    return $"built furniture '{id}' has no valid health";
            }
            return string.Empty;
        }

        private static string FindFactionStateError(CampaignProfile profile)
        {
            var standings = profile.FactionStanding == null
                ? null
                : JObject.Parse(JsonConvert.SerializeObject(profile.FactionStanding, Json));
            var error = FindFactionStandingError(standings, FactionStandingPolicy.MaxStanding);
            if (error.Length == 0)
                error = FindMerchantTrustError(profile.MerchantTrust == null
                    ? null
                    : JObject.Parse(JsonConvert.SerializeObject(profile.MerchantTrust, Json)));
            if (error.Length > 0)
                return error;
            var pending = profile.Hideout?.PendingSiege == null
                ? null
                : JObject.Parse(JsonConvert.SerializeObject(profile.Hideout.PendingSiege, Json));
            var active = profile.ActiveSiege == null
                ? null
                : JObject.Parse(JsonConvert.SerializeObject(profile.ActiveSiege, Json));
            return FindAttackerFactionError(pending, active, profile);
        }

        private static string FindFactionStandingError(JToken token, int maxAllowed)
        {
            if (!(token is JObject standings))
                return "faction standing is missing";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in standings.Properties())
            {
                if (!FactionStandingPolicy.IsKnownFaction(prop.Name))
                    return $"unknown faction '{prop.Name}'";
                if (!seen.Add(prop.Name))
                    return $"faction '{prop.Name}' is listed twice";
                if (!IsInteger(prop.Value, FactionStandingPolicy.MinStanding, out var value)
                    || value > maxAllowed)
                    return $"faction '{prop.Name}' has invalid standing";
            }
            return string.Empty;
        }

        private static string FindMerchantTrustError(JToken token)
        {
            if (!(token is JObject trust))
                return "merchant trust is missing";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in trust.Properties())
            {
                if (!MerchantTrustPolicy.IsKnownMerchant(prop.Name))
                    return $"unknown merchant '{prop.Name}'";
                if (!seen.Add(prop.Name))
                    return $"merchant '{prop.Name}' is listed twice";
                if (!IsInteger(prop.Value, MerchantTrustPolicy.MinTrust, out var value)
                    || value > MerchantTrustPolicy.MaxTrust)
                    return $"merchant '{prop.Name}' has invalid trust";
            }
            return string.Empty;
        }

        private static string FindAttackerFactionError(JToken pendingToken, JToken activeToken, CampaignProfile profile)
        {
            var pendingErr = CheckAttackerToken(pendingToken, "pending siege", profile.Hideout?.PendingSiege?.AttackerFactionId);
            if (pendingErr.Length > 0)
                return pendingErr;
            return CheckAttackerToken(activeToken, "active siege", profile.ActiveSiege?.AttackerFactionId);

            string CheckAttackerToken(JToken token, string label, string modelValue)
            {
                if (token is JObject obj && obj["AttackerFactionId"] != null && obj["AttackerFactionId"].Type != JTokenType.Null)
                {
                    if (obj["AttackerFactionId"].Type != JTokenType.String)
                        return $"{label} has an invalid attacker faction";
                    var rawId = (string)obj["AttackerFactionId"];
                    if (!string.IsNullOrEmpty(rawId) && !FactionStandingPolicy.IsKnownFaction(rawId))
                        return $"{label} references unknown attacker faction '{rawId}'";
                }
                if (!string.IsNullOrEmpty(modelValue) && !FactionStandingPolicy.IsKnownFaction(modelValue))
                    return $"{label} references unknown attacker faction '{modelValue}'";
                return string.Empty;
            }
        }

        /// <summary>The same check for a profile about to be written.</summary>
        private static string FindEntryKeyError(CampaignProfile profile)
        {
            var key = profile.ActiveRun?.EntryKeyEscrow;
            return FindEntryKeyError(key == null ? null : JObject.Parse(JsonConvert.SerializeObject(key, Json)), profile);
        }

        private static string FindEntryKeyError(JToken key, CampaignProfile profile)
        {
            // Read from the model as well, which also accepts a name in the wrong case.
            if (profile.ActiveRun?.EntryKeyEscrow == null)
                return string.Empty;
            return IsItem(key) && IsInteger(key["Amount"], 1, out var amount) && amount == 1
                ? string.Empty
                : "the active run has an invalid entry key";
        }

        /// <summary>The same check for a profile about to be written.</summary>
        private static string FindInsuranceError(CampaignProfile profile)
        {
            var insurance = profile.ActiveRun?.Insurance;
            return FindInsuranceError(
                profile.InsuranceDeliveries == null ? null : JArray.Parse(JsonConvert.SerializeObject(profile.InsuranceDeliveries, Json)),
                insurance == null ? null : JObject.Parse(JsonConvert.SerializeObject(insurance, Json)),
                profile);
        }

        /// <summary>
        /// An item on its way back that shares its id with one at home is fine here; claiming it gives it a new id.
        /// Refusing it would lock the campaign.
        /// </summary>
        private static string FindInsuranceError(JToken deliveries, JToken insurance, CampaignProfile profile)
        {
            if (!(deliveries is JArray list))
                return "insurance deliveries are missing";
            foreach (var delivery in list)
            {
                if (!(delivery is JObject) || !(delivery["Items"] is JArray items) || !items.All(IsItem))
                    return "an insurance delivery has no valid items";
            }

            // Read from the model as well, which also accepts a name in the wrong case.
            if (profile.ActiveRun?.Insurance == null)
                return string.Empty;
            if (!(insurance is JObject ledger))
                return "run insurance is missing";
            if (!IsInteger(ledger["FeePaid"], 0, out _))
                return "run insurance has no valid fee";
            if (!(ledger["InsuredInstanceIds"] is JArray ids))
                return "run insurance has no item ids";
            var deployed = new HashSet<string>(
                InventoryOperations.EnumerateItems(profile.ActiveRun.DeployedLoadout).Select(i => i.InstanceId ?? string.Empty), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in ids)
            {
                if (!IsText(token))
                    return "run insurance has an empty item id";
                var id = (string)token;
                if (!seen.Add(id))
                    return $"run insurance lists item '{id}' twice";
                if (!deployed.Contains(id))
                    return $"run insurance covers item '{id}', which was not deployed";
            }
            return string.Empty;
        }

        /// <summary>The same check for a profile about to be written: it looks at exactly what the file would say.</summary>
        private static string FindSiegeStateError(CampaignProfile profile)
        {
            if (profile.ActiveRun != null && profile.ActiveSiege != null)
                return "a run and a siege are active at the same time";
            if (profile.Hideout == null)
                return "hideout is missing";
            var hideout = JObject.Parse(JsonConvert.SerializeObject(profile.Hideout, Json));
            var siege = profile.ActiveSiege == null ? null : JObject.Parse(JsonConvert.SerializeObject(profile.ActiveSiege, Json));
            return FindSiegeStateError(hideout, siege, profile);
        }

        /// <summary>
        /// Fortifications, traps, and the pending and active siege, as they are in the file. Fixtures unknown to this
        /// version's layout are fine as long as their values make sense.
        /// </summary>
        private static string FindSiegeStateError(JObject hideout, JToken siege, CampaignProfile profile)
        {
            var barricadeMultiplier = new OvenPerkService().ResolveModifiers(profile).BarricadeHpMultiplier;
            var error = FindFortificationError(hideout["Fortifications"], "hideout fortifications", barricadeMultiplier);
            if (error.Length == 0)
                error = FindTrapError(hideout["PlacedTraps"], "hideout traps");
            // Read from the model as well, which also accepts a name in the wrong case.
            if (error.Length == 0 && profile.Hideout.PendingSiege != null)
                error = FindPendingSiegeError(hideout["PendingSiege"]);
            if (error.Length == 0 && profile.ActiveSiege != null)
                error = FindActiveSiegeError(siege, barricadeMultiplier);
            return error;
        }

        private static string FindFortificationError(JToken token, string name, float barricadeMultiplier)
        {
            if (!(token is JArray records))
                return name + " are missing";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                if (!(record is JObject) || !IsText(record["FixtureId"]))
                    return name + " have an entry without a fixture id";
                var id = (string)record["FixtureId"];
                var where = $"{name}: '{id}' ";
                if (!ids.Add(id))
                    return where + "is listed twice";
                var kind = IsText(record["Kind"]) ? (string)record["Kind"] : string.Empty;
                if (kind != HideoutFortificationCatalog.KindDoor && kind != HideoutFortificationCatalog.KindWindow)
                    return where + "is neither a door nor a window";
                if (!IsInteger(record["DoorHealth"], 0, out var door) || !IsInteger(record["MaxDoorHealth"], 0, out var maxDoor)
                    || !IsInteger(record["BarricadeHealth"], 0, out var barricade) || !IsInteger(record["MaxBarricadeHealth"], 0, out var maxBarricade))
                    return where + "has no valid health";
                if (!IsFlag(record["Barricaded"], out var barricaded) || !IsFlag(record["DoorDestroyed"], out var destroyed)
                    || !IsFlag(record["BarricadePlayerBuilt"], out _))
                    return where + "has no valid state";
                if (destroyed && barricaded)
                    return where + "is both destroyed and barricaded";
                if (kind == HideoutFortificationCatalog.KindWindow && (door != 0 || maxDoor != 0 || destroyed))
                    return where + "is a window with a door";
                if (door > maxDoor)
                    return where + $"has door health {door} of {maxDoor}";
                if (destroyed && door != 0)
                    return where + "is destroyed but has door health";
                if (maxBarricade > HideoutFortificationCatalog.ComputeMaxBarricadeHealth(kind, barricadeMultiplier))
                    return where + $"has a barricade limit of {maxBarricade}, which is too high";
                if (barricaded ? barricade == 0 || barricade > maxBarricade : barricade != 0)
                    return where + $"has barricade health {barricade} of {maxBarricade} but is {(barricaded ? string.Empty : "not ")}barricaded";
            }
            return string.Empty;
        }

        private static string FindTrapError(JToken token, string name)
        {
            if (!(token is JArray traps))
                return name + " are missing";
            if (traps.Count > HideoutFortificationCatalog.MaxPlacedTraps)
                return $"{name}: {traps.Count} are more than {HideoutFortificationCatalog.MaxPlacedTraps}";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trap in traps)
            {
                if (!(trap is JObject) || !IsText(trap["TrapId"]))
                    return name + " have an entry without a trap id";
                var id = (string)trap["TrapId"];
                var where = $"{name}: '{id}' ";
                if (!ids.Add(id))
                    return where + "is listed twice";
                if (!IsText(trap["TypeId"]) || !HideoutFortificationCatalog.IsSupportedTrapType((string)trap["TypeId"]))
                    return where + "has an unknown type";
                if (!IsFinite(trap["WorldX"]) || !IsFinite(trap["WorldY"]) || !IsFinite(trap["WorldZ"]) || !IsFinite(trap["RotationY"]))
                    return where + "has no valid position";
                if (!IsFlag(trap["Armed"], out var armed) || !IsFlag(trap["Triggered"], out var triggered) || !IsFlag(trap["PlayerBuilt"], out _))
                    return where + "has no valid state";
                if (armed && triggered)
                    return where + "is both armed and triggered";
            }
            return string.Empty;
        }

        private static string FindPendingSiegeError(JToken token)
        {
            if (!(token is JObject pending))
                return "pending siege is missing";
            if (!IsSiegeKind(pending["Kind"]))
                return "pending siege has no valid kind";
            if (!IsThreatTier(pending["ThreatTier"]))
                return "pending siege has no valid threat tier";
            return IsInteger(pending["Seed"], int.MinValue, out _) ? string.Empty : "pending siege has no valid seed";
        }

        private static string FindActiveSiegeError(JToken token, float barricadeMultiplier)
        {
            if (!(token is JObject siege))
                return "active siege is missing";
            if (!IsText(siege["SiegeId"]))
                return "active siege has no id";
            if (!IsSiegeKind(siege["Kind"]))
                return "active siege has no valid kind";
            if (!IsThreatTier(siege["ThreatTier"]))
                return "active siege has no valid threat tier";
            if (!IsInteger(siege["Status"], 0, out var status) || !IsInteger(siege["CapturedOutcome"], 0, out var outcome)
                || !IsValidOutcome((SiegeLedgerStatus)status, (SiegeOutcomeKind)outcome))
                return "active siege has a status and an outcome that do not belong together";
            if (!IsInteger(siege["FuelReserved"], 0, out _) || !IsInteger(siege["FuelConsumed"], 0, out _))
                return "active siege has no valid fuel";

            var error = FindLoadoutError(siege["DeployedLoadout"], "siege deployed loadout");
            // For the rest an explicit null means "not captured", so the name itself must be there.
            var survivors = siege["CapturedSurvivors"];
            if (error.Length == 0 && (survivors?.Type != JTokenType.Null || (SiegeOutcomeKind)outcome == SiegeOutcomeKind.Victory))
                error = FindLoadoutError(survivors, "siege surviving loadout");
            if (error.Length == 0 && siege["CapturedFortifications"]?.Type != JTokenType.Null)
                error = FindFortificationError(siege["CapturedFortifications"], "captured fortifications", barricadeMultiplier);
            if (error.Length == 0 && siege["CapturedTraps"]?.Type != JTokenType.Null)
                error = FindTrapError(siege["CapturedTraps"], "captured traps");
            // Missing in a siege from before barricades.
            var barricades = siege["CapturedBarricades"];
            if (error.Length == 0 && barricades != null && barricades.Type != JTokenType.Null
                && !(barricades is JObject healths && healths.Properties().All(p => HideoutBuildPolicy.IsBuiltId(p.Name) && IsInteger(p.Value, 0, out _))))
                error = "active siege has no valid captured barricades";
            if (error.Length == 0)
                error = FindMessError(siege["CapturedMess"], "the active siege");
            if (error.Length > 0)
                return error;
            return siege["RewardManifest"] is JArray rewards && rewards.All(IsItem) ? string.Empty : "active siege has no valid rewards";
        }

        private static bool IsValidOutcome(SiegeLedgerStatus status, SiegeOutcomeKind outcome)
        {
            switch (status)
            {
                case SiegeLedgerStatus.Prepared:
                    return outcome == SiegeOutcomeKind.None || outcome == SiegeOutcomeKind.Refunded;
                case SiegeLedgerStatus.Active:
                    return outcome == SiegeOutcomeKind.None;
                case SiegeLedgerStatus.OutcomeCaptured:
                    return outcome == SiegeOutcomeKind.Victory || outcome == SiegeOutcomeKind.Defeat || outcome == SiegeOutcomeKind.Refunded;
                default:
                    return false; // settlement removes the ledger, so a committed one is never stored
            }
        }

        private static string FindLoadoutError(JToken token, string name)
        {
            if (!(token is JObject loadout))
                return name + " is missing";
            var error = FindInventoryError(loadout["PlayerInventory"], name + " (backpack)");
            return error.Length > 0 ? error : FindInventoryError(loadout["Hotbar"], name + " (hotbar)");
        }

        private static bool IsSiegeKind(JToken token)
        {
            return IsInteger(token, 0, out var kind) && (kind == (long)SiegeKind.ScavengerRaid || kind == (long)SiegeKind.NightfallSwarm);
        }

        private static bool IsThreatTier(JToken token) => IsInteger(token, 1, out var tier) && tier <= MaxThreatTier;

        private static string FindHideoutStateError(HideoutState hideout)
        {
            foreach (var perk in hideout.PerkRanks)
            {
                if (!PerkBranches.Contains(perk.Key))
                    return $"unknown hideout perk '{perk.Key}'";
                if (perk.Value < 0 || perk.Value > MaxPerkRank)
                    return $"hideout perk '{perk.Key}' has invalid rank {perk.Value}";
            }

            if (hideout.UnlockedSkills != null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var skillId in hideout.UnlockedSkills)
                {
                    if (string.IsNullOrWhiteSpace(skillId))
                        return "hideout unlocked skill id is empty";
                    if (!seen.Add(skillId))
                        return $"hideout skill '{skillId}' is listed twice";
                    if (!OvenPerkService.IsKnownSkillId(skillId))
                        return $"unknown hideout skill '{skillId}'";
                }
            }

            var capacity = HideoutState.BaseGeneratorCapacity + OvenPerkService.GetBonusGeneratorCapacity(hideout);
            if (hideout.GeneratorFuelUnits < 0 || hideout.GeneratorFuelUnits > capacity)
                return $"generator fuel {hideout.GeneratorFuelUnits} is outside 0 to {capacity}";
            if (hideout.GeneratorOn && hideout.GeneratorFuelUnits == 0)
                return "the generator is on without fuel";
            if (hideout.RawEssence < 0 || hideout.CookedEssence < 0)
                return "essence is negative";
            if (hideout.Heat < 0 || hideout.Heat > MaxHeat)
                return $"heat {hideout.Heat} is outside 0 to {MaxHeat}";
            return hideout.Heat >= MaxHeat && hideout.PendingSiege == null ? "heat is at its limit but no siege is pending" : string.Empty;
        }

        /// <summary>
        /// Looks at the file itself, because the model fills in defaults for whatever is missing, and an item lost
        /// that way would go unnoticed. Returns an empty string if every pouch is intact.
        /// </summary>
        private static string FindPouchError(JObject raw, RunLedgerStatus? status)
        {
            var error = FindInventoryError(raw["SecurePouch"], "secure pouch");
            if (error.Length > 0 || !(raw["ActiveRun"] is JObject run))
                return error;
            error = FindInventoryError(run["DeployedSecurePouch"], "deployed secure pouch");
            if (error.Length == 0)
                error = FindInventoryError(run["SecurePouchFloor"], "secure pouch floor");
            if (error.Length > 0 || status != RunLedgerStatus.OutcomeCaptured)
                return error;
            // An explicit null means that no pouch was captured, and settlement then uses the floor.
            var captured = run["CapturedSecurePouch"];
            return captured?.Type == JTokenType.Null ? string.Empty : FindInventoryError(captured, "captured secure pouch");
        }

        private static string FindInventoryError(JToken token, string name, long minimumCapacity = 1)
        {
            if (!(token is JObject inventory))
                return name + " is missing";
            if (!IsInteger(inventory["Capacity"], minimumCapacity, out var capacity))
                return name + " has no valid capacity";
            if (!(inventory["Slots"] is JArray slots))
                return name + " has no slots";
            var seenIndices = new HashSet<long>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in slots)
            {
                if (!(entry is JObject slot) || !IsInteger(slot["Index"], 0, out var index))
                    return name + " has an invalid slot";
                if (index >= capacity || !seenIndices.Add(index))
                    return name + " has an invalid slot index";
                var item = slot["Item"];
                if (!IsItem(item))
                    return name + " has an invalid item";
                if (!seenIds.Add((string)item["InstanceId"]))
                    return name + " has a duplicate item id";
            }
            return string.Empty;
        }

        private static bool IsItem(JToken item)
        {
            return item is JObject && IsText(item["TypeId"]) && IsText(item["InstanceId"]) && IsInteger(item["Amount"], 1, out _);
        }

        private static bool IsFlag(JToken token, out bool value)
        {
            value = token?.Type == JTokenType.Boolean && (bool)token;
            return token?.Type == JTokenType.Boolean;
        }

        /// <summary>A number that fits a float. NaN and infinity are stored as text, or overflow when read.</summary>
        private static bool IsFinite(JToken token)
        {
            if (token?.Type != JTokenType.Float && token?.Type != JTokenType.Integer)
                return false;
            var value = (double)token;
            return !double.IsNaN(value) && Math.Abs(value) <= float.MaxValue;
        }

        private static bool IsInteger(JToken token, long minimum, out long value)
        {
            if (token?.Type == JTokenType.Integer && ((JValue)token).Value is long number && number >= minimum)
            {
                value = number;
                return true;
            }
            value = 0;
            return false;
        }

        private static bool IsText(JToken token)
        {
            return token?.Type == JTokenType.String && !string.IsNullOrEmpty((string)token);
        }

        private static CampaignProfile CreateStarterProfile(ContentCatalog catalog)
        {
            var balance = catalog.Balance;
            // No profile yet: a new one would bring the larger default inventories, which the plan never shrinks.
            var plan = CapacityPlanResolver.Resolve(null, catalog);
            var home = new HomeInventorySnapshot
            {
                Stash = SerializedInventory.Empty(plan.StashSlots),
                PlayerInventory = SerializedInventory.Empty(plan.BackpackSlots),
                Hotbar = SerializedInventory.Empty(plan.HotbarSlots)
            };
            foreach (var spec in balance.StarterLoadout)
                Place(spec.PutInHotbar ? home.Hotbar : home.PlayerInventory, spec);
            foreach (var spec in balance.StarterStash)
                Place(home.Stash, spec);

            var now = DateTime.UtcNow;
            var starter = new CampaignProfile
            {
                CampaignRevision = 1,
                Credits = balance.StarterCredits,
                HomeInventory = home,
                SecurePouch = SerializedInventory.Empty(plan.SecurePouchSlots),
                MerchantState = FirstVisit(catalog),
                CreatedUtc = now,
                UpdatedUtc = now
            };
            MerchantTrustPolicy.EnsureInitialized(starter, 0);
            FactionStandingPolicy.EnsureInitializedWithDefaults(starter);
            return starter;

            void Place(SerializedInventory target, Domain.Economy.StarterItemSpec spec)
            {
                var item = InventoryOperations.CreateFromSpec(spec, catalog, ItemOrigin.Starter);
                if (InventoryOperations.AddItem(target, item, catalog, spec.PreferredSlot) > 0)
                    throw new InvalidDataException($"balance.json starter item '{spec.TypeId}' does not fit.");
            }
        }

        /// <summary>Ids of the items kept outside the home inventory, an entry key in the ledger included, which no item at home may share.</summary>
        private static HashSet<string> StoredIds(CampaignProfile profile)
        {
            return new HashSet<string>(
                InventoryOperations.EnumerateItems(profile.SecurePouch)
                    .Concat(profile.OverflowItems.Where(i => !InventoryOperations.IsEmpty(i)))
                    .Concat(InventoryOperations.EnumerateReserved(profile))
                    .Concat(new[] { profile.ActiveRun?.EntryKeyEscrow }.Where(i => i != null))
                    .Select(i => i.InstanceId ?? string.Empty),
                StringComparer.Ordinal);
        }

        /// <summary>What must stay the same about each item while it moves, by instance id. Every item needs its own id.</summary>
        private static Dictionary<string, (string TypeId, int Amount, ItemOrigin Origin, string KitId)> IdentifyItems(
            HomeInventorySnapshot home, SerializedInventory pouch, IEnumerable<SerializedItem> overflow)
        {
            var items = new Dictionary<string, (string, int, ItemOrigin, string)>(StringComparer.Ordinal);
            foreach (var item in InventoryOperations.EnumerateItems(home).Concat(InventoryOperations.EnumerateItems(pouch))
                .Concat(overflow.Where(i => !InventoryOperations.IsEmpty(i))))
            {
                if (string.IsNullOrEmpty(item.InstanceId))
                    throw new InvalidOperationException($"'{item.TypeId}' has no instance id.");
                if (items.ContainsKey(item.InstanceId))
                    throw new InvalidOperationException($"The same '{item.TypeId}' is in two places.");
                items.Add(item.InstanceId, (item.TypeId, item.Amount, item.Origin, item.IssuedKitId ?? string.Empty));
            }
            return items;
        }

        private static void RequireConserved(
            Dictionary<string, (string TypeId, int Amount, ItemOrigin Origin, string KitId)> before,
            Dictionary<string, (string TypeId, int Amount, ItemOrigin Origin, string KitId)> after)
        {
            foreach (var item in before)
            {
                if (!after.TryGetValue(item.Key, out var now))
                    throw new InvalidOperationException($"The transfer would lose '{item.Value.TypeId}'.");
                if (!now.Equals(item.Value))
                    throw new InvalidOperationException($"The transfer would change '{item.Value.TypeId}'. Stacks must move whole and unmerged.");
            }
            var added = after.Keys.FirstOrDefault(id => !before.ContainsKey(id));
            if (added != null)
                throw new InvalidOperationException($"The transfer would create '{after[added].TypeId}'.");
        }

        /// <summary>
        /// Duplicate ids among the survivors alone are left to be repaired as before: those are separate stacks, and
        /// refusing them would make the raid impossible to settle.
        /// </summary>
        private static void RequireSeparateItems(SerializedInventory pouch, LoadoutSnapshot survivors)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in InventoryOperations.EnumerateItems(pouch))
            {
                if (!string.IsNullOrEmpty(item.InstanceId) && !ids.Add(item.InstanceId))
                    throw new InvalidOperationException($"The same '{item.TypeId}' is in the secure pouch twice.");
            }
            foreach (var item in InventoryOperations.EnumerateItems(survivors))
            {
                if (ids.Contains(item.InstanceId ?? string.Empty))
                    throw new InvalidOperationException($"The same '{item.TypeId}' is both in the secure pouch and among the surviving items.");
            }
        }

        private static bool IsInstance(SerializedSlot slot, string instanceId)
        {
            return string.Equals(slot?.Item?.InstanceId, instanceId, StringComparison.Ordinal);
        }

        /// <summary>A cleaned copy with whole stacks in their own slots, however small the stated capacity.</summary>
        private static SerializedInventory SanitizePouch(SerializedInventory pouch, ISet<string> usedIds)
        {
            var copy = pouch.Clone();
            copy.Capacity = Math.Max(1, CapacityPlanResolver.RequiredSlots(copy));
            return InventoryOperations.Sanitize(copy, 1, usedIds);
        }

        /// <summary>
        /// The floor may only name items that are still in the captured pouch. Anything else has left it, and
        /// returning it as well could duplicate it.
        /// </summary>
        private static void LimitFloor(SerializedInventory floor, SerializedInventory captured)
        {
            var amounts = InventoryOperations.EnumerateItems(captured).ToDictionary(i => i.InstanceId, i => i.Amount, StringComparer.Ordinal);
            floor.Slots.RemoveAll(s => s?.Item == null || !amounts.ContainsKey(s.Item.InstanceId ?? string.Empty));
            foreach (var slot in floor.Slots)
                slot.Item.Amount = Math.Min(slot.Item.Amount, amounts[slot.Item.InstanceId]);
        }

        private void RequireNotDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(JsonCampaignStore));
        }

        private void RequireLoaded()
        {
            RequireNotDisposed();
            if (_current == null)
                throw new InvalidOperationException("LoadOrCreate must be called before using the campaign store.");
        }

        private static void RequireNoLedger(CampaignProfile profile)
        {
            if (profile.ActiveRun != null)
                throw new InvalidRunTransitionException($"Run '{profile.ActiveRun.RunId}' is still {profile.ActiveRun.Status}.");
            RequireNoSiege(profile);
        }

        private static void RequireNoSiege(CampaignProfile profile)
        {
            if (profile.ActiveSiege != null)
                throw new InvalidRunTransitionException($"Siege '{profile.ActiveSiege.SiegeId}' is still {profile.ActiveSiege.Status}. The campaign has been left untouched.");
        }

        private static ActiveRunLedger RequireRun(CampaignProfile profile, string runId)
        {
            if (profile.ActiveRun == null || !string.Equals(profile.ActiveRun.RunId, runId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Run '{runId}' is not the active run.");
            return profile.ActiveRun;
        }

        private static ActiveSiegeLedger RequireSiege(CampaignProfile profile, string siegeId)
        {
            if (profile.ActiveSiege == null || !string.Equals(profile.ActiveSiege.SiegeId, siegeId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Siege '{siegeId}' is not the active siege.");
            return profile.ActiveSiege;
        }

        // ---- siege ----

        /// <summary>
        /// Moves what the player carries into a siege ledger and fixes the reward. The stash, the secure pouch, the
        /// fuel and the emergency treatment stay where they are. The pending siege also stays until settlement:
        /// without it a campaign at the heat limit would be invalid, and a refund could not bring it back.
        /// </summary>
        public CampaignProfile PrepareSiege(HomeInventorySnapshot currentHome, long expectedRevision)
        {
            if (currentHome == null) throw new ArgumentNullException(nameof(currentHome));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoLedger(profile);
                var pending = profile.Hideout.PendingSiege;
                if (pending == null)
                    throw new InvalidRunTransitionException("No siege is pending.");
                var home = InventoryOperations.Sanitize(currentHome, null, StoredIds(profile));
                var now = DateTime.UtcNow;
                profile.ActiveSiege = new ActiveSiegeLedger
                {
                    SiegeId = Guid.NewGuid().ToString("N"),
                    Kind = pending.Kind,
                    Seed = pending.Seed,
                    AttackerFactionId = pending.AttackerFactionId ?? string.Empty,
                    ThreatTier = pending.ThreatTier,
                    Status = SiegeLedgerStatus.Prepared,
                    DeployedLoadout = home.ToLoadout(),
                    StartedCredits = profile.Credits,
                    GeneratorOnAtStart = profile.Hideout.GeneratorOn,
                    FuelReserved = SiegeSettlementCalculator.ComputeFuelReserved(profile, pending, _catalog?.Furniture),
                    RewardManifest = SiegeSettlementCalculator.BuildRewardManifest(pending, _catalog),
                    StartedUtc = now,
                    UpdatedUtc = now
                };
                home.PlayerInventory = SerializedInventory.Empty(home.PlayerInventory.Capacity);
                home.Hotbar = SerializedInventory.Empty(home.Hotbar.Capacity);
                profile.HomeInventory = home;
                return profile;
            });
        }

        /// <summary>Marks the siege as started, which rules out a refund. A failed mirror is handled as in <see cref="CommitRaidActive"/>.</summary>
        public CampaignProfile CommitSiegeActive(string siegeId, long expectedRevision)
        {
            lock (_gate)
            {
                RequireLoaded();
                if (_current.ActiveSiege?.SiegeId == siegeId && _current.ActiveSiege?.Status == SiegeLedgerStatus.Active)
                    return MirrorIfPending();
                Mutate(expectedRevision, profile =>
                {
                    var siege = RequireSiege(profile, siegeId);
                    if (siege.Status != SiegeLedgerStatus.Prepared)
                        throw new InvalidRunTransitionException($"Siege '{siegeId}' is {siege.Status} and cannot become active.");
                    siege.Status = SiegeLedgerStatus.Active;
                    siege.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
                _mirrorPending = true;
                return MirrorIfPending();
            }
        }

        /// <summary>
        /// Records the damage so far, in both files, so that quitting cannot repair it. A null list means that it was
        /// not captured, which keeps the one from the previous checkpoint; an empty list means that none are left.
        /// </summary>
        public CampaignProfile CheckpointSiege(string siegeId, List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, long expectedRevision, Dictionary<string, int> barricades = null, List<PersonFate> people = null, List<HideoutMessRecord> mess = null)
        {
            lock (_gate)
            {
                Mutate(expectedRevision, profile =>
                {
                    var siege = RequireSiege(profile, siegeId);
                    if (siege.Status != SiegeLedgerStatus.Active)
                        throw new InvalidRunTransitionException($"Siege '{siegeId}' is {siege.Status}; its progress cannot change.");
                    siege.DamageRevision++;
                    RecordProgress(siege, fortifications, traps, barricades, people, mess, fuelConsumed, survivalSeconds, enemiesDefeated);
                    return profile;
                });
                _mirrorPending = true;
                return MirrorIfPending();
            }
        }

        /// <summary>
        /// Records how the siege ended, with everything settlement needs, in one write that also reaches the backup.
        /// Repeating the call for the outcome already captured changes nothing. A survivor that is also stored at
        /// home is rejected: keeping both would duplicate it for good.
        /// </summary>
        public CampaignProfile CaptureSiegeOutcome(SiegeOutcomeCapture capture, long expectedRevision)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            if (capture.Outcome == SiegeOutcomeKind.Victory && capture.SurvivingLoadout == null)
                throw new ArgumentNullException(nameof(capture), "A victory needs the surviving loadout.");
            lock (_gate)
            {
                RequireLoaded();
                var existing = _current.ActiveSiege;
                if (existing?.SiegeId == capture.SiegeId && existing?.Status == SiegeLedgerStatus.OutcomeCaptured && existing.CapturedOutcome == capture.Outcome)
                    return MirrorIfPending();
                Mutate(expectedRevision, profile =>
                {
                    var siege = RequireSiege(profile, capture.SiegeId);
                    if (!RaidStateMachine.CanCaptureSiegeOutcome(siege.Status, capture.Outcome))
                        throw new InvalidRunTransitionException($"Siege '{siege.SiegeId}' is {siege.Status} ({siege.CapturedOutcome}) and cannot end as {capture.Outcome}.");
                    if (capture.SurvivingLoadout != null)
                    {
                        var stored = new HashSet<string>(InventoryOperations.EnumerateOwned(profile)
                            .Concat(InventoryOperations.EnumerateReserved(profile)).Select(i => i.InstanceId ?? string.Empty), StringComparer.Ordinal);
                        var twice = InventoryOperations.EnumerateItems(capture.SurvivingLoadout)
                            .FirstOrDefault(i => !string.IsNullOrEmpty(i.InstanceId) && stored.Contains(i.InstanceId));
                        if (twice != null)
                            throw new InvalidRunTransitionException($"The same '{twice.TypeId}' is both stored at home and among the surviving items.");
                        siege.CapturedSurvivors = InventoryOperations.Sanitize(capture.SurvivingLoadout, null, stored);
                    }
                    siege.Status = SiegeLedgerStatus.OutcomeCaptured;
                    siege.CapturedOutcome = capture.Outcome;
                    siege.CapturedHealth = capture.Health;
                    RecordProgress(siege, capture.Fortifications, capture.Traps, capture.Barricades, capture.People, capture.Mess, capture.FuelConsumed, capture.SurvivalSeconds, capture.EnemiesDefeated);
                    siege.FailureReason = capture.FailureReason ?? string.Empty;
                    return profile;
                });
                _mirrorPending = true;
                return MirrorIfPending();
            }
        }

        public CampaignProfile CommitSiegeSettlement(string siegeId, ContentCatalog catalog, long expectedRevision, out SiegeSummaryReport report)
        {
            lock (_gate)
            {
                RequireLoaded();
                SiegeSummaryReport settled = null;
                CampaignProfile result;
                if (SiegeSettlementCalculator.FindRecord(_current, siegeId) != null)
                {
                    // A retry legitimately carries a stale revision, so this comes before the revision check.
                    SiegeSettlementCalculator.Settle(_current, siegeId, catalog, out settled);
                    result = _published;
                }
                else
                {
                    result = Mutate(expectedRevision, profile => SiegeSettlementCalculator.Settle(profile, siegeId, catalog, out settled));
                }
                report = settled;
                return result;
            }
        }

        /// <summary>
        /// Ends a siege that the game did not finish, in one write. One that never started is refunded. One that did
        /// is lost, with the damage of the last checkpoint and all of the reserved fuel, so that quitting never pays.
        /// </summary>
        public CampaignProfile RecoverInterruptedSiege(ContentCatalog catalog, out SiegeSummaryReport recoveryReport)
        {
            lock (_gate)
            {
                RequireLoaded();
                recoveryReport = null;
                if (_current.ActiveSiege == null)
                    return _published;

                SiegeSummaryReport settled = null;
                var result = Mutate(_current.CampaignRevision, profile =>
                {
                    var siege = profile.ActiveSiege;
                    switch (siege.Status)
                    {
                        case SiegeLedgerStatus.Prepared:
                            siege.CapturedOutcome = SiegeOutcomeKind.Refunded;
                            siege.FailureReason = "The siege never started. Your loadout was returned.";
                            break;
                        case SiegeLedgerStatus.Active:
                            siege.CapturedOutcome = SiegeOutcomeKind.Defeat;
                            siege.FuelConsumed = siege.FuelReserved;
                            siege.FailureReason = "The game closed during the siege. The hideout was overrun.";
                            break;
                    }
                    var updated = SiegeSettlementCalculator.Settle(profile, siege.SiegeId, catalog, out settled);
                    updated.ActiveSiege = null; // also when it had been settled before
                    return updated;
                });
                recoveryReport = settled;
                return result;
            }
        }

        private static void RecordProgress(ActiveSiegeLedger siege, List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps,
            Dictionary<string, int> barricades, List<PersonFate> people, List<HideoutMessRecord> mess, int fuelConsumed, float survivalSeconds, int enemiesDefeated)
        {
            // Null entries are kept for the validation to reject.
            if (fortifications != null)
                siege.CapturedFortifications = fortifications.Select(f => f?.Clone()).ToList();
            if (traps != null)
                siege.CapturedTraps = traps.Select(t => t?.Clone()).ToList();
            if (barricades != null)
                siege.CapturedBarricades = new Dictionary<string, int>(barricades);
            if (people != null)
                siege.CapturedPeople = people.Where(p => p != null).Select(p => p.Clone()).ToList();
            if (mess != null)
                siege.CapturedMess = mess.Where(m => m != null).Select(m => m.Clone()).ToList();
            siege.FuelConsumed = Math.Max(0, Math.Min(siege.FuelReserved, fuelConsumed));
            siege.SurvivalSeconds = survivalSeconds;
            siege.EnemiesDefeated = enemiesDefeated;
            siege.UpdatedUtc = DateTime.UtcNow;
        }
    }
}
