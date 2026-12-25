using System;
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
    }

    /// <summary>
    /// Stores the campaign as campaign.json plus the revision before it. At every instant at least one of the two
    /// is a complete revision, and in-memory state only advances once the new file is in place.
    /// From the first load until <see cref="Dispose"/> the store holds campaign.lock, so that a second copy of the
    /// game cannot write to the same campaign. The operating system releases it if the process dies.
    /// </summary>
    public sealed class JsonCampaignStore : ICampaignStore, IDisposable
    {
        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            Formatting = Formatting.Indented,
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private readonly object _gate = new object();
        private readonly string _main;
        private readonly string _previous;
        private readonly string _lockPath;
        private FileStream _lock;
        private bool _disposed;
        private CampaignProfile _current;
        private CampaignProfile _published;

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
                    RecoveredFromBackup = false;
                    BackupRecoveryDetail = string.Empty;
                    Directory.CreateDirectory(CampaignDirectory);
                    AcquireLock();
                    // A leftover temp file belongs to a write that was never acknowledged.
                    foreach (var leftover in Directory.GetFiles(CampaignDirectory, "campaign.*.tmp"))
                        File.Delete(leftover);
                    PreserveNewerSchema(_main);
                    PreserveNewerSchema(_previous);

                    var mainExists = File.Exists(_main);
                    if (!mainExists && !File.Exists(_previous))
                        return Write(CreateStarterProfile(catalog));

                    var mainError = "file is missing";
                    if (mainExists && TryRead(_main, out var profile, out mainError))
                        return Publish(profile);

                    if (!TryRead(_previous, out var backup, out var backupError))
                        throw new InvalidDataException(
                            $"Campaign data in '{CampaignDirectory}' cannot be read, and has been left untouched. " +
                            $"campaign.json: {mainError}. campaign.previous.json: {backupError}.");

                    var detail = DescribeRecovery(backup, mainError);
                    // Move the damaged file aside so that the next write cannot rotate it over the good backup.
                    if (mainExists)
                        File.Move(_main, Path.Combine(CampaignDirectory, $"campaign.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json"));
                    WriteFiles(backup);
                    RecoveredFromBackup = true;
                    BackupRecoveryDetail = detail;
                    Trace.TraceWarning("[Campaign] " + detail); // BepInEx copies trace output to its log
                    return Publish(backup);
                });
            }
        }

        public CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoRun(profile);
                profile.HomeInventory = InventoryOperations.Sanitize(snapshot);
                RecoveryKitPolicy.ClearConsumedKit(profile);
                return profile;
            });
        }

        public CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision)
        {
            if (currentHome == null) throw new ArgumentNullException(nameof(currentHome));
            if (string.IsNullOrEmpty(sectorId)) throw new ArgumentException("Sector must be specified.", nameof(sectorId));
            return Mutate(expectedRevision, profile =>
            {
                RequireNoRun(profile);
                var home = InventoryOperations.Sanitize(currentHome);
                var now = DateTime.UtcNow;
                profile.ActiveRun = new ActiveRunLedger
                {
                    RunId = Guid.NewGuid().ToString("N"),
                    SectorId = sectorId,
                    WorldSeed = worldSeed,
                    Status = RunLedgerStatus.Prepared,
                    DeployedLoadout = home.ToLoadout(),
                    StartedUtc = now,
                    UpdatedUtc = now
                };
                // The loadout moves into the ledger, so the gear is only ever recorded in one place.
                home.PlayerInventory = SerializedInventory.Empty(home.PlayerInventory.Capacity);
                home.Hotbar = SerializedInventory.Empty(home.Hotbar.Capacity);
                profile.HomeInventory = home;
                return profile;
            });
        }

        public CampaignProfile CommitRaidActive(string runId, long expectedRevision)
        {
            lock (_gate)
            {
                RequireLoaded();
                if (_current.ActiveRun?.RunId == runId && _current.ActiveRun?.Status == RunLedgerStatus.Active)
                    return _published;
                return Mutate(expectedRevision, profile =>
                {
                    var run = RequireRun(profile, runId);
                    if (run.Status != RunLedgerStatus.Prepared)
                        throw new InvalidRunTransitionException($"Run '{runId}' is {run.Status} and cannot become active.");
                    run.Status = RunLedgerStatus.Active;
                    run.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
            }
        }

        public CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision)
        {
            if (outcome == RunOutcomeKind.Extracted && survivingInventory == null)
                throw new ArgumentNullException(nameof(survivingInventory), "An extraction needs the surviving inventory.");
            lock (_gate)
            {
                RequireLoaded();
                var existing = _current.ActiveRun;
                if (existing?.RunId == runId && existing?.Status == RunLedgerStatus.OutcomeCaptured && existing.CapturedOutcome == outcome)
                    return _published;
                return Mutate(expectedRevision, profile =>
                {
                    var run = RequireRun(profile, runId);
                    if (!RaidStateMachine.CanCaptureOutcome(run.Status, outcome))
                        throw new InvalidRunTransitionException($"Run '{runId}' is {run.Status} ({run.CapturedOutcome}) and cannot end as {outcome}.");
                    run.Status = RunLedgerStatus.OutcomeCaptured;
                    run.CapturedOutcome = outcome;
                    run.CapturedInventory = survivingInventory == null ? null : InventoryOperations.Sanitize(survivingInventory);
                    run.SurvivalSeconds = survivalSeconds;
                    run.ReachedNightfall = reachedNightfall;
                    run.LootedLastTransmission = lootedLastTransmission;
                    run.ExtractionPointName = extractionPointName ?? string.Empty;
                    run.FailureReason = failureReason ?? string.Empty;
                    run.UpdatedUtc = DateTime.UtcNow;
                    return profile;
                });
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

        public CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision)
        {
            if (mutator == null) throw new ArgumentNullException(nameof(mutator));
            return Mutate(expectedRevision, mutator);
        }

        public CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport)
        {
            lock (_gate)
            {
                RequireLoaded();
                recoveryReport = null;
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
        /// Copies a file written by a newer version of the mod aside before anything here can move or replace it.
        /// Only the version number is read, because the rest may have changed shape.
        /// </summary>
        private void PreserveNewerSchema(string path)
        {
            var version = (ParseLoosely(path)?["SchemaVersion"] as JValue)?.Value as long?;
            if (version == null || version <= CampaignProfile.CurrentSchemaVersion)
                return;
            var content = File.ReadAllBytes(path);
            if (Directory.GetFiles(CampaignDirectory, "campaign.unsupported.*.bak").Any(f => File.ReadAllBytes(f).SequenceEqual(content)))
                return; // kept by an earlier attempt to load it

            string target;
            var stamp = DateTime.UtcNow;
            do
            {
                target = Path.Combine(CampaignDirectory, $"campaign.unsupported.{stamp:yyyyMMddHHmmssfff}.bak");
                stamp = stamp.AddMilliseconds(1);
            } while (File.Exists(target));
            File.Copy(path, target);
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
            var detail = $"campaign.json could not be used ({mainError}). Restored revision {backup.CampaignRevision} from {backup.UpdatedUtc:u}; later changes were rolled back.";

            // The damaged file may still say what was lost.
            var lostRun = ParseLoosely(_main)?["ActiveRun"] as JObject;
            if (lostRun != null)
            {
                var status = (lostRun["Status"] as JValue)?.Value;
                var name = status is long number ? ((RunLedgerStatus)number).ToString() : status?.ToString() ?? "unknown";
                detail += $" The unusable file held run '{lostRun["RunId"]}' as {name}.";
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
        }

        private CampaignProfile Mutate(long expectedRevision, Func<CampaignProfile, CampaignProfile> change)
        {
            lock (_gate)
            {
                RequireLoaded();
                if (expectedRevision != _current.CampaignRevision)
                    throw new RevisionConflictException(expectedRevision, _current.CampaignRevision);

                // Cloning the result detaches it from anything the mutator may still reference.
                var updated = change(_current.Clone())?.Clone();
                if (updated == null)
                    throw new InvalidOperationException("A profile mutation returned no profile.");
                updated.SchemaVersion = CampaignProfile.CurrentSchemaVersion;
                updated.CampaignRevision = _current.CampaignRevision + 1;
                updated.UpdatedUtc = DateTime.UtcNow;
                return Track(() => Write(updated));
            }
        }

        private CampaignProfile Write(CampaignProfile profile)
        {
            WriteFiles(profile);
            return Publish(profile);
        }

        private CampaignProfile Publish(CampaignProfile profile)
        {
            _current = profile;
            _published = profile.Clone();
            return _published;
        }

        private void WriteFiles(CampaignProfile profile)
        {
            var bytes = new UTF8Encoding(false).GetBytes(JsonConvert.SerializeObject(profile, Json));
            var temp = Path.Combine(CampaignDirectory, $"campaign.{Guid.NewGuid():N}.tmp");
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
                throw;
            }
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
            try
            {
                profile = JsonConvert.DeserializeObject<CampaignProfile>(File.ReadAllText(path), Json);
            }
            catch (JsonException ex)
            {
                error = ex.Message;
                return false;
            }

            error = profile == null ? "file is empty"
                : profile.SchemaVersion != CampaignProfile.CurrentSchemaVersion ? $"unsupported schema version {profile.SchemaVersion}"
                : profile.CampaignRevision < 1 ? $"invalid revision {profile.CampaignRevision}"
                : profile.HomeInventory?.Stash == null || profile.HomeInventory.PlayerInventory == null || profile.HomeInventory.Hotbar == null ? "home inventory is missing"
                : string.Empty;
            return error.Length == 0;
        }

        private static CampaignProfile CreateStarterProfile(ContentCatalog catalog)
        {
            var balance = catalog.Balance;
            var home = new HomeInventorySnapshot
            {
                Stash = SerializedInventory.Empty(balance.StashCapacity),
                PlayerInventory = SerializedInventory.Empty(balance.PlayerInventoryCapacity),
                Hotbar = SerializedInventory.Empty(balance.HotbarCapacity)
            };
            foreach (var spec in balance.StarterLoadout)
                Place(spec.PutInHotbar ? home.Hotbar : home.PlayerInventory, spec);
            foreach (var spec in balance.StarterStash)
                Place(home.Stash, spec);

            var now = DateTime.UtcNow;
            return new CampaignProfile
            {
                CampaignRevision = 1,
                Credits = balance.StarterCredits,
                HomeInventory = home,
                CreatedUtc = now,
                UpdatedUtc = now
            };

            void Place(SerializedInventory target, Domain.Economy.StarterItemSpec spec)
            {
                var item = InventoryOperations.CreateFromSpec(spec, catalog, ItemOrigin.Starter);
                if (InventoryOperations.AddItem(target, item, catalog, spec.PreferredSlot) > 0)
                    throw new InvalidDataException($"balance.json starter item '{spec.TypeId}' does not fit.");
            }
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

        private static void RequireNoRun(CampaignProfile profile)
        {
            if (profile.ActiveRun != null)
                throw new InvalidRunTransitionException($"Run '{profile.ActiveRun.RunId}' is still {profile.ActiveRun.Status}.");
        }

        private static ActiveRunLedger RequireRun(CampaignProfile profile, string runId)
        {
            if (profile.ActiveRun == null || !string.Equals(profile.ActiveRun.RunId, runId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Run '{runId}' is not the active run.");
            return profile.ActiveRun;
        }
    }
}
