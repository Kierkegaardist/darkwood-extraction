using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Darkwood.World;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DarkwoodExtraction.Plugin.Runtime
{
    /// <summary>
    /// Session state machine. A run settles exactly once: the first outcome to take the settlement lock wins,
    /// and a death already in progress always beats an extraction that has not been captured yet.
    /// </summary>
    public sealed class RaidCoordinator : IRaidCoordinator
    {
        private const float HudIntervalSeconds = 1f / 15f;
        private const float HideoutAutosaveSeconds = 10f;
        private const float MenuPollSeconds = 0.5f;
        private const float WarningBannerSeconds = 6f;
        private const float TickErrorLogSeconds = 5f;
        private const float PlayerMessageSeconds = 4f;

        /// <summary>
        /// One run's outcome. Kept in memory, survivors included, until both ledger writes have succeeded, so a
        /// retry never has to read the live inventory again.
        /// </summary>
        private sealed class PendingSettlement
        {
            public string RunId;
            public RunOutcomeKind Outcome;
            public LoadoutSnapshot Survivors;
            public float SurvivalSeconds;
            public bool ReachedNightfall;
            public bool LootedLastTransmission;
            public string ExtractionPointName = string.Empty;
            public string FailureReason = string.Empty;
            public bool CapturedDurably;
        }

        private sealed class PendingExtraction
        {
            public long GenerationId;
            public string PointName;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Dictionary<string, float> _lastTickError = new Dictionary<string, float>();

        private PendingSettlement _settlement;
        private PendingExtraction _pendingExtraction;
        private IDisposable _deploymentLease;
        private bool _homeInventoryLive;
        private string _committedHome;
        private long _committedHomeRevision;
        private bool _menuOverlayShown;
        private bool _lootedLastTransmission;
        private int _worldSeed;
        private float _dyingSince;
        private float _nextHudAt;
        private float _nextAutosaveAt;
        private float _nextMenuPollAt;
        private float _previousDaylight;
        private string _bannerText = string.Empty;
        private float _bannerUntil;

        public RaidCoordinator(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public long SessionGenerationId { get; private set; }
        public SessionPhase Phase { get; private set; } = SessionPhase.MainMenu;
        public LightPhase LightPhase { get; private set; }
        public ExtractionPhase ExtractionPhase { get; private set; }
        public PlayerPhase PlayerPhase { get; private set; }
        public RaidDefinition ActiveRaid { get; private set; }
        public RaidSummaryReport PendingSummary { get; private set; }
        public string LastError { get; private set; } = string.Empty;
        public bool SettlementRetryPending { get; private set; }

        public bool SaveIsolationVerified
        {
            get { return SaveIsolationState.IsHealthy; }
        }

        internal bool IsMenuOverlayShown
        {
            get { return _menuOverlayShown; }
        }

        public CampaignProfile CurrentProfile
        {
            get { return PluginServices.CampaignStore?.Current; }
        }

        public event Action<SessionPhase> OnPhaseChanged;

        public bool IsSessionCurrent(long sessionGenerationId)
        {
            return sessionGenerationId == SessionGenerationId;
        }

        // ---------------------------------------------------------------- entry, hideout

        public void EnterExtractionMode()
        {
            if (Phase != SessionPhase.MainMenu)
                return;
            if (SettlementRetryPending)
            {
                ShowRetryDebrief();
                return;
            }
            if (!SaveIsolationVerified)
            {
                SetError("Extraction is disabled: save isolation is not verified. " + SaveIsolationState.FailureReason);
                RefreshMenuOverlay();
                return;
            }

            if (!string.IsNullOrEmpty(PluginServices.StartupFailure))
            {
                SetError("Extraction is disabled: " + PluginServices.StartupFailure);
                RefreshMenuOverlay();
                return;
            }

            RaidSummaryReport recovery;
            try
            {
                PluginServices.CampaignStore.LoadOrCreate(PluginServices.Catalog);
                PluginServices.CampaignStore.RecoverInterruptedRun(PluginServices.Catalog, out recovery);
                if (PluginServices.CampaignStore.RecoveredFromBackup)
                {
                    var jsonStore = PluginServices.CampaignStore as DarkwoodExtraction.Persistence.JsonCampaignStore;
                    string detail = jsonStore != null && !string.IsNullOrEmpty(jsonStore.BackupRecoveryDetail)
                        ? " " + jsonStore.BackupRecoveryDetail
                        : string.Empty;
                    _diagnostics.LogWarning("[Coordinator] Campaign was restored from its backup file." + detail);
                }
            }
            catch (Exception ex)
            {
                SetError("Campaign could not be loaded: " + ex.Message);
                RefreshMenuOverlay();
                return;
            }

            LastError = string.Empty;
            HideMenuOverlay();
            if (recovery != null)
            {
                PendingSummary = recovery;
                SetPhase(SessionPhase.RaidSummary);
                Present(p => p.ShowDebrief(recovery, false, string.Empty));
                return;
            }

            BeginHideoutLoad();
        }

        public void ReturnToHideoutFromSummary()
        {
            if (Phase != SessionPhase.RaidSummary)
                return;
            if (SettlementRetryPending)
            {
                ShowRetryDebrief();
                return;
            }

            PendingSummary = null;
            Present(p => p.HideDebrief());
            BeginHideoutLoad();
        }

        private void BeginHideoutLoad()
        {
            _homeInventoryLive = false;
            CleanupHideout();
            ResetRunState();
            NextGeneration();
            Present(p => p.HideAllSessionOverlays());

            PluginServices.IsInExtractionRun = false;
            PluginServices.IsInExtractionHideout = true;
            PluginServices.SuppressNativeDeathConsequences = true;
            SetPhase(SessionPhase.LoadingHideout);

            var gen = SessionGenerationId;
            PluginServices.WorldSession.LoadHideout(gen,
                () => NotifyWorldSessionReady(gen),
                reason => NotifyWorldSessionFailed(gen, reason));
        }

        private void FinishHideoutLoad(long gen)
        {
            if (!SaveIsolationPatches.RevalidateLive())
            {
                NotifyWorldSessionFailed(gen, IsolationFailureText());
                return;
            }

            try
            {
                var player = Player.Instance;
                WakePlayer(player);
                player.invulnerable = true;

                // Binds the stash and applies the saved home inventory; it stays not-ready if either fails.
                PluginServices.Hideout.InitializeHideout(gen);
                if (!PluginServices.Hideout.IsHideoutReady)
                    throw new InvalidOperationException("the stash or home inventory could not be restored");
            }
            catch (Exception ex)
            {
                // Without a faithful live copy, the next capture could overwrite the campaign with an empty stash.
                HandleHideoutSetupFailure(gen, "Hideout setup failed: " + ex.Message);
                return;
            }

            _homeInventoryLive = true;
            _nextAutosaveAt = Time.realtimeSinceStartup + HideoutAutosaveSeconds;
            ReleaseInput();
            SetPhase(SessionPhase.Hideout);
        }

        /// <summary>Retries once in the chapter1 home before giving up; the campaign on disk is untouched either way.</summary>
        private void HandleHideoutSetupFailure(long gen, string reason)
        {
            var world = PluginServices.WorldSession as DarkwoodWorldSession;
            if (world == null || world.UsingFallbackHideout || !SaveIsolationState.IsHealthy)
            {
                NotifyWorldSessionFailed(gen, reason);
                return;
            }

            _diagnostics.LogWarning("[Coordinator] " + reason + ". Retrying in the fallback hideout.");
            CleanupHideout();
            NextGeneration();
            var retry = SessionGenerationId;
            world.LoadFallbackHideout(retry,
                () => NotifyWorldSessionReady(retry),
                error => NotifyWorldSessionFailed(retry, error));
        }

        public void CommitHideoutInventoryIfStable()
        {
            string ignored;
            TryCommitHideoutInventory(out ignored);
        }

        /// <summary>
        /// Saves the live hideout inventory. Returns true when nothing is left unsaved, which includes having
        /// nothing to save; false means the campaign on disk may be older than what the player sees.
        /// </summary>
        internal bool TryCommitHideoutInventory(out string failureReason)
        {
            failureReason = string.Empty;
            if (Phase != SessionPhase.Hideout || !_homeInventoryLive || SettlementRetryPending)
                return true;
            var player = Player.Instance;
            // Dying at home reloads the last commit by design, so there is nothing to keep.
            if (player == null || !player.alive || player.dying)
                return true;

            try
            {
                string unstable;
                if (!PluginServices.InventoryBridge.IsInventoryStateStable(out unstable))
                {
                    if (IsHideoutInventoryClean())
                        return true;
                    failureReason = unstable;
                    return false;
                }

                var snapshot = PluginServices.InventoryBridge.CaptureHomeInventory();
                var profile = CurrentProfile;
                if (snapshot == null || profile == null)
                {
                    failureReason = "the inventory could not be read";
                    return false;
                }
                // The revision check matters: a trade can change the campaign without changing this snapshot.
                var serialized = JsonConvert.SerializeObject(snapshot);
                if (serialized == _committedHome && profile.CampaignRevision == _committedHomeRevision)
                    return true;
                PluginServices.CampaignStore.SaveHomeInventory(snapshot, profile.CampaignRevision);
                _committedHome = serialized;
                _committedHomeRevision = CurrentProfile.CampaignRevision;
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                SetError("Hideout inventory was not saved: " + ex.Message);
                return false;
            }
        }

        /// <summary>True if the live inventory still equals the last commit, whatever is making it unstable.</summary>
        private bool IsHideoutInventoryClean()
        {
            var profile = CurrentProfile;
            return _committedHome != null && profile != null
                   && profile.CampaignRevision == _committedHomeRevision
                   && JsonConvert.SerializeObject(PluginServices.InventoryBridge.CaptureHomeInventory()) == _committedHome;
        }

        /// <summary>Commits before a panel reads the campaign, so the kit and stash it lists are current.</summary>
        private void CommitBeforePanel()
        {
            Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            string reason;
            if (TryCommitHideoutInventory(out reason))
                return;
            _diagnostics.LogWarning("[Coordinator] Opening a panel with unsaved hideout changes: " + reason);
            TellPlayer("Latest stash changes are not saved yet: " + reason);
        }

        public void RequestClaimRecoveryKit()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
                return;
            try
            {
                var result = PluginServices.TradeService.ClaimRecoveryKit();
                if (result == null || !result.Success)
                    SetError(result != null ? result.Message : "Recovery kit is unavailable.");
                else
                    LastError = string.Empty;
            }
            catch (Exception ex)
            {
                SetError("Recovery kit claim failed: " + ex.Message);
            }
            ShowDeployBriefing();
        }

        // ---------------------------------------------------------------- deployment

        public void RequestDeploy(string sectorId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
                return;

            var raid = PluginServices.Catalog.FindRaid(sectorId);
            if (raid == null)
            {
                SetError("Unknown sector '" + sectorId + "'.");
                return;
            }

            SetPhase(SessionPhase.PreparingDeployment);
            try
            {
                var bridge = PluginServices.InventoryBridge;
                // Resolved before the stability check because an item on the cursor is itself unstable state.
                if (!bridge.ResolveCursorHeldItem())
                    throw new InvalidOperationException("Put down the item you are holding first.");
                string reason;
                if (!bridge.IsInventoryStateStable(out reason))
                    throw new InvalidOperationException("Inventory is busy: " + reason);

                var home = bridge.CaptureHomeInventory();
                _worldSeed = Guid.NewGuid().GetHashCode() & int.MaxValue;
                var profile = PluginServices.CampaignStore.PrepareDeployment(
                    home, raid.SectorId, _worldSeed, CurrentProfile.CampaignRevision);
                if (profile == null || profile.ActiveRun == null)
                    throw new InvalidOperationException("The campaign store returned no active run.");
            }
            catch (Exception ex)
            {
                SetError("Deployment refused: " + ex.Message);
                if (CurrentProfile?.ActiveRun != null)
                {
                    RefundDeployment(ex.Message);
                    return;
                }
                SetPhase(SessionPhase.Hideout);
                ShowDeployBriefing();
                return;
            }

            // From here the live hideout inventory is stale; the ledger owns the loadout.
            _homeInventoryLive = false;
            LastError = string.Empty;
            ResetRunState();
            ActiveRaid = raid;
            CleanupHideout();
            Present(p => p.HideAllSessionOverlays());
            NextGeneration();
            PluginServices.IsInExtractionHideout = false;
            PluginServices.IsInExtractionRun = true;
            PluginServices.SuppressNativeDeathConsequences = true;
            SetPhase(SessionPhase.GeneratingRaid);

            var gen = SessionGenerationId;
            PluginServices.WorldSession.LoadRaid(gen, raid, _worldSeed,
                () => NotifyWorldSessionReady(gen),
                reason => NotifyWorldSessionFailed(gen, reason));
        }

        private void FinishDeployment(long gen)
        {
            try
            {
                RequireSaveIsolation();
                HoldPlayerForDeployment();
                var raid = ActiveRaid;
                var player = Player.Instance;
                if (player == null)
                    throw new InvalidOperationException("The player was not loaded.");
                var sector = PluginServices.SectorContainment;
                string error;

                if (!sector.InitializeForSession(gen, raid, out error))
                    throw new InvalidOperationException("Sector setup failed: " + error);

                float x, y, z;
                if (!sector.TryPickSpawnPoint(_worldSeed, out x, out y, out z))
                    throw new InvalidOperationException("No safe spawn point was found.");

                WakePlayer(player);
                var spawn = new Vector3(x, y, z);
                player.teleportTo(spawn, player.transform.rotation);
                Singleton<WorldGrid>.Instance.refreshPosition(spawn, true, true);

                PluginServices.LootService.InitializeForSession(gen, _worldSeed);
                if (!PluginServices.Extracts.SetupExtractsForSession(gen, raid, _worldSeed, sector, out error))
                    throw new InvalidOperationException("Extraction points could not be placed: " + error);
                PluginServices.RaidClock.StartRaidClock(gen, raid);
                PluginServices.Threats.InitializeForSession(gen, raid, sector);
                PluginServices.LastTransmission.InitializeForSession(
                    gen, raid, _worldSeed, sector, PluginServices.Extracts, PluginServices.LootService);

                var run = CurrentProfile.ActiveRun;
                PluginServices.InventoryBridge.ApplyRaidLoadout(run.DeployedLoadout);
                PluginServices.InventoryBridge.EnsureLiveInventoryTracking();
                RequireSaveIsolation();
                RequireDeployablePlayer();
                // Last fallible step: the store can refund a Prepared run but not an Active one.
                PluginServices.CampaignStore.CommitRaidActive(run.RunId, CurrentProfile.CampaignRevision);
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Deployment failed: " + ex);
                RefundDeployment(ex.Message);
                return;
            }

            _previousDaylight = PluginServices.RaidClock.RemainingDaylightSeconds;
            LightPhase = PluginServices.RaidClock.CurrentLightPhase;
            ReleaseInput();
            SetPhase(SessionPhase.InRaid);
            ReleaseDeploymentHold(true);
        }

        /// <summary>
        /// Locks input and prevents damage from the moment the native game hands over control until the raid is
        /// active. Safe to call repeatedly.
        /// </summary>
        internal void HoldPlayerForDeployment()
        {
            if (Phase != SessionPhase.GeneratingRaid)
                return;
            var player = Player.Instance;
            if (player != null)
                player.invulnerable = true;
            if (_deploymentLease != null)
                return;

            // The gate restores the value it finds here once the lease ends, so it must find inputs allowed.
            Core.cantChangeForbidInputs = false;
            Core.forbidInputs = false;
            _deploymentLease = PluginServices.InputGate.AcquireModalLease("Deployment");
        }

        /// <summary>A failed deployment leaves the player invulnerable: that scene is about to be discarded.</summary>
        private void ReleaseDeploymentHold(bool playable)
        {
            var lease = _deploymentLease;
            _deploymentLease = null;
            if (lease != null)
                Guarded("deployment.lease", lease.Dispose);
            var player = Player.Instance;
            if (playable && player != null)
                player.invulnerable = false;
        }

        private static void RequireSaveIsolation()
        {
            if (!SaveIsolationPatches.RevalidateLive())
                throw new InvalidOperationException(IsolationFailureText());
        }

        private static string IsolationFailureText()
        {
            return "Save isolation failed: " + (string.IsNullOrEmpty(SaveIsolationState.FailureReason)
                ? "the native save paths could not be verified"
                : SaveIsolationState.FailureReason);
        }

        private static void RequireDeployablePlayer()
        {
            var player = Player.Instance;
            if (player == null || !player.alive || player.dying || player.Health <= 0f)
                throw new InvalidOperationException("The player did not survive deployment.");
            var scene = SceneManager.GetActiveScene().name;
            if (scene != DarkwoodWorldSession.ChapterScene)
                throw new InvalidOperationException("The raid scene was replaced by '" + scene + "'.");
        }

        /// <summary>Returns the deployed kit after a failure that was not the player's doing, and reports it.</summary>
        private void RefundDeployment(string reason)
        {
            if (_settlement != null)
                return;

            var run = CurrentProfile?.ActiveRun;
            SetPhase(SessionPhase.SettlingRaid);
            CancelWorldLoad();
            CleanupRaidServices();
            _homeInventoryLive = false;
            SetError("Deployment cancelled, kit refunded: " + reason);
            _settlement = new PendingSettlement
            {
                RunId = run != null ? run.RunId : string.Empty,
                Outcome = RunOutcomeKind.Refunded,
                FailureReason = reason ?? string.Empty
            };

            try
            {
                Core.cantChangeForbidInputs = false;
                Core.forbidInputs = true;
                Guarded("menu.close", CloseNativePauseMenu);
                var settled = TryCompleteSettlement();
                Time.timeScale = 0f;
                if (!settled)
                    return;
                if (SaveIsolationState.IsHealthy)
                    ShowSettledDebrief();
                else
                    LeaveToMainMenu();
            }
            finally
            {
                // After the debrief has its own lease, so native input never opens up in between.
                ReleaseDeploymentHold(false);
            }
        }

        private void LeaveToMainMenu()
        {
            ResetToMainMenu();
            PluginServices.WorldSession.ReturnToMainMenu(RefreshMenuOverlay);
        }

        public void RequestAbandonActiveRaid(string reason)
        {
            if (Phase == SessionPhase.GeneratingRaid)
            {
                CancelWorldLoad();
                RefundDeployment(reason);
                return;
            }
            if (Phase != SessionPhase.InRaid)
                return;
            if (IsPlayerDyingOrDead())
            {
                NotifyPlayerDying(SessionGenerationId);
                return;
            }
            if (_pendingExtraction != null)
            {
                // Already out; leaving in the same frame must not cost the haul.
                ResolvePendingExtraction();
                return;
            }
            BeginSettlement(RunOutcomeKind.Abandoned, string.Empty, reason);
        }

        // ---------------------------------------------------------------- notifications

        public void NotifyWorldSessionReady(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId))
                return;
            if (Phase == SessionPhase.LoadingHideout)
                FinishHideoutLoad(sessionGenerationId);
            else if (Phase == SessionPhase.GeneratingRaid)
                FinishDeployment(sessionGenerationId);
        }

        public void NotifyWorldSessionFailed(long sessionGenerationId, string reason)
        {
            if (!IsSessionCurrent(sessionGenerationId))
                return;
            if (Phase == SessionPhase.GeneratingRaid)
            {
                RefundDeployment(reason);
            }
            else if (Phase == SessionPhase.LoadingHideout)
            {
                SetError(reason);
                LeaveToMainMenu();
            }
        }

        /// <summary>Only records the extraction. LateTick settles it once this frame's damage has landed.</summary>
        public void NotifyExtractionCompleted(long sessionGenerationId, string extractPointName)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid || _settlement != null
                || _pendingExtraction != null)
                return;
            if (IsPlayerDyingOrDead())
            {
                NotifyPlayerDying(sessionGenerationId);
                return;
            }
            ExtractionPhase = ExtractionPhase.Completed;
            _pendingExtraction = new PendingExtraction
            {
                GenerationId = sessionGenerationId,
                PointName = extractPointName ?? string.Empty
            };
        }

        internal void LateTick()
        {
            if (_pendingExtraction != null)
                ResolvePendingExtraction();
        }

        private void ResolvePendingExtraction()
        {
            var pending = _pendingExtraction;
            _pendingExtraction = null;
            if (pending == null || !IsSessionCurrent(pending.GenerationId)
                || Phase != SessionPhase.InRaid || _settlement != null)
                return;
            if (Player.Instance == null || IsPlayerDyingOrDead())
            {
                _diagnostics.LogInfo("[Coordinator] Extraction discarded: the player died in the same frame.");
                NotifyPlayerDying(pending.GenerationId);
                return;
            }
            BeginSettlement(RunOutcomeKind.Extracted, pending.PointName, string.Empty);
        }

        public void NotifyPlayerDying(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid
                || _settlement != null || PlayerPhase != PlayerPhase.Alive)
                return;

            PlayerPhase = PlayerPhase.Dying;
            _pendingExtraction = null;
            _dyingSince = Time.realtimeSinceStartup;
            Guarded("extraction.cancel", () => PluginServices.Extracts.CancelExtraction("Killed in action"));
            ExtractionPhase = ExtractionPhase.Idle;
            _diagnostics.LogInfo("[Coordinator] Player is dying.");
        }

        public void NotifyPlayerDeathReadyToSettle(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId))
                return;
            if (Phase == SessionPhase.Hideout)
            {
                // Dying at home costs nothing: reload from the last committed inventory.
                BeginHideoutLoad();
                return;
            }
            if (Phase != SessionPhase.InRaid || _settlement != null)
                return;
            PlayerPhase = PlayerPhase.Dead;
            BeginSettlement(RunOutcomeKind.KilledInAction, string.Empty, string.Empty);
        }

        public void NotifyLightPhaseChanged(long sessionGenerationId, LightPhase phase)
        {
            if (IsSessionCurrent(sessionGenerationId))
                SetLightPhase(phase);
        }

        public void NotifyLastTransmissionLooted(long sessionGenerationId)
        {
            if (IsSessionCurrent(sessionGenerationId) && Phase == SessionPhase.InRaid)
                _lootedLastTransmission = true;
        }

        public void HandleInteraction(InteractionKind kind, string targetId, long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId))
                return;

            Guarded("interaction." + kind, () =>
            {
                if (Phase == SessionPhase.Hideout)
                {
                    if (kind == InteractionKind.DeployMap || kind == InteractionKind.QuartermasterHatch)
                        CommitBeforePanel();
                    if (kind == InteractionKind.DeployMap)
                        ShowDeployBriefing();
                    else if (kind == InteractionKind.StashTrunk)
                        PluginServices.InventoryBridge.OpenHideoutStash();
                    else if (kind == InteractionKind.QuartermasterHatch)
                        PluginServices.Presentation.ShowQuartermaster();
                }
                else if (Phase == SessionPhase.InRaid && PlayerPhase == PlayerPhase.Alive)
                {
                    if (kind == InteractionKind.ExtractionRadio)
                        PluginServices.Extracts.TryStartExtraction(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.LastTransmissionCache)
                        PluginServices.LastTransmission.OnCacheInteracted(sessionGenerationId, targetId);
                }
            });
        }

        // ---------------------------------------------------------------- settlement

        private void BeginSettlement(RunOutcomeKind outcome, string extractPointName, string reason)
        {
            if (_settlement != null)
                return;

            var run = CurrentProfile?.ActiveRun;
            _settlement = new PendingSettlement
            {
                RunId = run != null ? run.RunId : string.Empty,
                Outcome = outcome,
                SurvivalSeconds = PluginServices.RaidClock.ElapsedSeconds,
                ReachedNightfall = LightPhase == LightPhase.Night,
                LootedLastTransmission = _lootedLastTransmission || LastTransmissionLooted(),
                ExtractionPointName = extractPointName ?? string.Empty,
                FailureReason = reason ?? string.Empty
            };

            SetPhase(SessionPhase.SettlingRaid);
            _diagnostics.LogInfo("[Coordinator] Settling run " + _settlement.RunId + " as " + outcome + ".");

            // Forbidden inputs also make Player.getHit() ignore damage.
            Core.cantChangeForbidInputs = false;
            Core.forbidInputs = true;
            Guarded("menu.close", CloseNativePauseMenu);

            var settled = TryCompleteSettlement();
            CleanupRaidServices();
            Time.timeScale = 0f;
            if (settled)
                ShowSettledDebrief();
        }

        public void RetryPendingSettlement()
        {
            if (!SettlementRetryPending || _settlement == null)
                return;
            if (TryCompleteSettlement())
                ShowSettledDebrief();
        }

        /// <summary>
        /// Idempotent: continues from whichever ledger step last reached disk. On failure the outcome stays
        /// in memory and the debrief asks for a retry.
        /// </summary>
        private bool TryCompleteSettlement()
        {
            var pending = _settlement;
            try
            {
                var store = PluginServices.CampaignStore;
                if (pending.Outcome == RunOutcomeKind.Extracted && pending.Survivors == null)
                {
                    // The capture itself has to account for an item that could not be put back.
                    if (!PluginServices.InventoryBridge.ResolveCursorHeldItem())
                        _diagnostics.LogWarning("[Coordinator] The held item has no free slot; capturing it from the cursor.");
                    pending.Survivors = PluginServices.InventoryBridge.CaptureRaidLoadout();
                    if (pending.Survivors == null)
                        throw new InvalidOperationException("The surviving loadout could not be captured.");
                }

                var run = store.Current.ActiveRun;
                if (run != null && run.RunId == pending.RunId && run.Status < RunLedgerStatus.OutcomeCaptured)
                {
                    store.CaptureOutcome(pending.RunId, pending.Outcome, pending.Survivors,
                        pending.SurvivalSeconds, pending.ReachedNightfall, pending.LootedLastTransmission,
                        pending.ExtractionPointName, pending.FailureReason, store.Current.CampaignRevision);
                }
                pending.CapturedDurably = true;
                // Returns the original report if this run was already settled, and throws if it is unknown.
                RaidSummaryReport report;
                store.CommitSettlement(
                    pending.RunId, PluginServices.Catalog, store.Current.CampaignRevision, out report);

                PendingSummary = report ?? BuildProvisionalReport(pending);
                SettlementRetryPending = false;
                if (pending.Outcome != RunOutcomeKind.Refunded)
                    LastError = string.Empty;
                SetPhase(SessionPhase.RaidSummary);
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Settlement failed: " + ex);
                SetError((pending.CapturedDurably
                    ? "OUTCOME CAPTURED \u2014 RETRY FINAL SETTLEMENT"
                    : "OUTCOME NOT YET SAVED TO DISK \u2014 DO NOT CLOSE GAME, CLICK RETRY") + " (" + ex.Message + ")");
                SettlementRetryPending = true;
                PendingSummary = BuildProvisionalReport(pending);
                SetPhase(SessionPhase.RaidSummary);
                ShowRetryDebrief();
                return false;
            }
        }

        private void ShowRetryDebrief()
        {
            Present(p => p.ShowDebrief(PendingSummary, true, LastError));
        }

        private void ShowSettledDebrief()
        {
            var note = _settlement != null && _settlement.Outcome == RunOutcomeKind.Refunded
                ? "Deployment cancelled, kit refunded: " + _settlement.FailureReason
                : string.Empty;
            Present(p => p.ShowDebrief(PendingSummary, false, note));
        }

        private RaidSummaryReport BuildProvisionalReport(PendingSettlement pending)
        {
            return new RaidSummaryReport
            {
                RunId = pending.RunId,
                SectorDisplayName = ActiveRaid != null ? ActiveRaid.DisplayName : string.Empty,
                Outcome = pending.Outcome,
                SurvivalSeconds = pending.SurvivalSeconds,
                ReachedNightfall = pending.ReachedNightfall,
                LootedLastTransmission = pending.LootedLastTransmission,
                ExtractionPointName = pending.ExtractionPointName,
                Notes = pending.FailureReason
            };
        }

        // ---------------------------------------------------------------- per-frame

        internal void Tick()
        {
            if (Phase == SessionPhase.MainMenu)
            {
                TickMainMenu();
                return;
            }
            if (Phase != SessionPhase.Hideout && Phase != SessionPhase.InRaid)
                return;

            if (SceneManager.GetActiveScene().name == DarkwoodWorldSession.MainMenuScene)
            {
                // Something native left without us. An active ledger is recovered on the next entry.
                _diagnostics.LogWarning("[Coordinator] Main menu loaded during " + Phase + "; ending the session.");
                ResetToMainMenu();
                return;
            }

            if (Phase == SessionPhase.Hideout)
            {
                if (Time.realtimeSinceStartup >= _nextAutosaveAt)
                {
                    _nextAutosaveAt = Time.realtimeSinceStartup + HideoutAutosaveSeconds;
                    CommitHideoutInventoryIfStable();
                }
                return;
            }

            TickRaid();
        }

        private void TickRaid()
        {
            var gen = SessionGenerationId;
            var delta = Time.deltaTime;

            // Checked before extraction so a fatal hit in the same frame wins.
            if (PlayerPhase == PlayerPhase.Alive && IsPlayerDyingOrDead())
                NotifyPlayerDying(gen);

            if (PlayerPhase == PlayerPhase.Alive)
            {
                Guarded("clock", () => PluginServices.RaidClock.Tick(gen, delta));
                Guarded("light", () => SetLightPhase(PluginServices.RaidClock.CurrentLightPhase));
                TickWhileInRaid(gen, "sector", () => PluginServices.SectorContainment.Tick(gen, delta));

                // Boundary damage applied just above can kill, so check again.
                if (Phase == SessionPhase.InRaid && IsPlayerDyingOrDead())
                    NotifyPlayerDying(gen);
                if (PlayerPhase == PlayerPhase.Alive)
                {
                    TickWhileInRaid(gen, "extracts", () => PluginServices.Extracts.Tick(gen, delta));
                    if (Phase == SessionPhase.InRaid && IsSessionCurrent(gen))
                    {
                        ExtractionPhase = PluginServices.Extracts.Phase;
                        if (ExtractionPhase == ExtractionPhase.Completed)
                            NotifyExtractionCompleted(gen, PluginServices.Extracts.ActivePointName);
                    }
                }
            }
            else if (Time.realtimeSinceStartup - _dyingSince >= DeathDelaySeconds)
            {
                NotifyPlayerDeathReadyToSettle(gen);
                return;
            }

            TickWhileInRaid(gen, "threats", () => PluginServices.Threats.Tick(
                gen, LightPhase, PluginServices.RaidClock.ElapsedNightSeconds, delta));
            TickWhileInRaid(gen, "transmission", () => PluginServices.LastTransmission.Tick(
                gen, PluginServices.RaidClock.ElapsedSeconds, delta));

            if (Phase == SessionPhase.InRaid && IsSessionCurrent(gen) && Time.realtimeSinceStartup >= _nextHudAt)
            {
                _nextHudAt = Time.realtimeSinceStartup + HudIntervalSeconds;
                Guarded("hud", () => PluginServices.Presentation.UpdateRaidHud(BuildHudSnapshot()));
            }
        }

        private void TickWhileInRaid(long gen, string name, Action action)
        {
            if (Phase == SessionPhase.InRaid && IsSessionCurrent(gen))
                Guarded(name, action);
        }

        private RaidHudSnapshot BuildHudSnapshot()
        {
            var clock = PluginServices.RaidClock;
            var extracts = PluginServices.Extracts;
            var points = extracts.Points != null
                ? extracts.Points.Where(p => p != null).ToList()
                : new List<ExtractionPointInfo>();
            UpdateDaylightBanner(clock.RemainingDaylightSeconds);

            var transmission = PluginServices.LastTransmission.State ?? new TransmissionState();
            var bannerLeft = Mathf.Max(0f, _bannerUntil - Time.realtimeSinceStartup);
            var banner = bannerLeft > 0f ? _bannerText : string.Empty;
            if (bannerLeft <= 0f && transmission.BannerRemainingSeconds > 0f)
            {
                banner = transmission.Message;
                bannerLeft = transmission.BannerRemainingSeconds;
            }

            return new RaidHudSnapshot
            {
                SectorDisplayName = ActiveRaid.DisplayName,
                RemainingDaylightSeconds = clock.RemainingDaylightSeconds,
                ElapsedNightSeconds = clock.ElapsedNightSeconds,
                TotalElapsedSeconds = clock.ElapsedSeconds,
                LightPhase = LightPhase,
                ExtractionPhase = ExtractionPhase,
                PlayerPhase = PlayerPhase,
                SectorOccupancy = PluginServices.SectorContainment.Occupancy,
                BoundaryGraceRemainingSeconds = PluginServices.SectorContainment.GraceRemainingSeconds,
                ExtractionProgress01 = extracts.Progress01,
                ExtractionRemainingSeconds = extracts.RemainingSeconds,
                ActiveExtractionName = extracts.ActivePointName ?? string.Empty,
                PlayerInActiveExtractZone = points.Any(p => p.IsActiveSignal && p.PlayerInsideZone),
                WarningBannerText = banner ?? string.Empty,
                WarningBannerRemainingSeconds = bannerLeft,
                Extracts = points,
                LastTransmission = transmission
            };
        }

        private void UpdateDaylightBanner(float remaining)
        {
            var before = _previousDaylight;
            _previousDaylight = remaining;
            if (Crossed(before, remaining, 0f))
                ShowBanner("NIGHTFALL. GET OUT.");
            else if (Crossed(before, remaining, ActiveRaid.FinalWarningSeconds))
                ShowBanner("LAST LIGHT");
            else if (Crossed(before, remaining, ActiveRaid.AmberWarningSeconds))
                ShowBanner("DARKNESS IS CLOSE");
            else if (Crossed(before, remaining, ActiveRaid.TwilightWarningSeconds))
                ShowBanner("THE LIGHT IS FADING");
        }

        private static bool Crossed(float before, float now, float threshold)
        {
            return before > threshold && now <= threshold;
        }

        private void ShowBanner(string text)
        {
            _bannerText = text;
            _bannerUntil = Time.realtimeSinceStartup + WarningBannerSeconds;
        }

        // ---------------------------------------------------------------- main menu, quitting

        /// <summary>Decides whether the native return to the main menu may go ahead.</summary>
        internal bool HandleNativeReturnToMainMenu()
        {
            if (SettlementRetryPending)
            {
                _diagnostics.LogWarning("[Coordinator] Main menu blocked: the raid result is not saved yet.");
                Guarded("menu.close", CloseNativePauseMenu);
                Time.timeScale = 0f;
                ShowRetryDebrief();
                return false;
            }

            switch (Phase)
            {
                case SessionPhase.MainMenu:
                    return true;
                case SessionPhase.InRaid:
                case SessionPhase.GeneratingRaid:
                    RequestAbandonActiveRaid("Returned to main menu");
                    return false;
                case SessionPhase.PreparingDeployment:
                case SessionPhase.SettlingRaid:
                    return false;
                default:
                    if (!CommitBeforeLeavingHideout())
                        return false;
                    ResetToMainMenu();
                    return true;
            }
        }

        private bool CommitBeforeLeavingHideout()
        {
            if (Phase == SessionPhase.Hideout)
                Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            string reason;
            if (TryCommitHideoutInventory(out reason))
                return true;

            _diagnostics.LogError("[Coordinator] Main menu blocked, hideout changes are not saved: " + reason);
            Guarded("menu.close", CloseNativePauseMenu);
            TellPlayer("Can't leave yet, the stash is not saved: " + reason);
            return false;
        }

        /// <summary>Last chance to get an outcome or the hideout inventory onto disk.</summary>
        internal void HandleApplicationQuit()
        {
            ResolvePendingExtraction();
            if (Phase == SessionPhase.Hideout)
                Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            CommitHideoutInventoryIfStable();
            if (_settlement != null && (SettlementRetryPending || Phase == SessionPhase.SettlingRaid))
                TryCompleteSettlement();
        }

        private void ResetToMainMenu()
        {
            _homeInventoryLive = false;
            CancelWorldLoad();
            CleanupHideout();
            CleanupRaidServices();
            ResetRunState();
            PendingSummary = null;
            NextGeneration();
            Present(p => p.HideAllSessionOverlays());
            PluginServices.InputGate?.ResetForSceneChange();
            PluginServices.ResetPerSceneReferences();
            _menuOverlayShown = false;
            SetPhase(SessionPhase.MainMenu);
        }

        private void TickMainMenu()
        {
            if (Time.realtimeSinceStartup < _nextMenuPollAt)
                return;
            _nextMenuPollAt = Time.realtimeSinceStartup + MenuPollSeconds;

            var menu = Singleton<MainMenu>.Instance;
            var visible = SceneManager.GetActiveScene().name == DarkwoodWorldSession.MainMenuScene
                          && menu != null && menu.gameObject.activeInHierarchy;
            if (visible && !_menuOverlayShown)
                RefreshMenuOverlay();
            else if (!visible && _menuOverlayShown)
                HideMenuOverlay();
        }

        private void RefreshMenuOverlay()
        {
            _menuOverlayShown = true;
            var note = LastError;
            if (string.IsNullOrEmpty(note))
                note = SaveIsolationState.FailureReason;
            if (string.IsNullOrEmpty(note))
                note = PluginServices.StartupFailure;
            Present(p => p.ShowMainMenuOverlay(SaveIsolationVerified, note));
        }

        private void HideMenuOverlay()
        {
            _menuOverlayShown = false;
            Present(p => p.HideMainMenuOverlay());
        }

        // ---------------------------------------------------------------- helpers

        private static float DeathDelaySeconds
        {
            get { return Mathf.Max(0f, PluginServices.Catalog.Balance.DeathSettlementDelaySeconds); }
        }

        private bool IsPlayerDyingOrDead()
        {
            if (PlayerPhase != PlayerPhase.Alive)
                return true;
            var player = Player.Instance;
            return player != null && (player.dying || !player.alive || player.Health <= 0f);
        }

        private static bool LastTransmissionLooted()
        {
            var state = PluginServices.LastTransmission?.State;
            return state != null && state.Looted;
        }

        /// <summary>Ends the vanilla wake-up animation, which holds the player lowered and unable to act.</summary>
        private static void WakePlayer(Player player)
        {
            if (player != null && player.endingSleep)
                player.onEndSleep();
        }

        private static void ReleaseInput()
        {
            Core.cantChangeForbidInputs = false;
            Core.forbidInputs = false;
            Core.showGameCursor();
        }

        private void TellPlayer(string text)
        {
            Guarded("message", () =>
            {
                var player = Player.Instance;
                if (player != null)
                    Core.displayMessage(text, player.transform, PlayerMessageSeconds);
            });
        }

        private static void CloseNativePauseMenu()
        {
            var menu = Singleton<MainMenu>.Instance;
            if (menu != null && menu.gameObject.activeInHierarchy)
                menu.close();
            Core.Paused = false;
        }

        private void ShowDeployBriefing()
        {
            Present(p => p.ShowDeployBriefing(CurrentProfile, PluginServices.Catalog.FindRaid("silent_forest"),
                PluginServices.TradeService.CheckRecoveryEligibility()));
        }

        private void NextGeneration()
        {
            var world = PluginServices.WorldSession;
            SessionGenerationId = Math.Max(SessionGenerationId, world != null ? world.CurrentGenerationId : 0L) + 1;
        }

        private static void CancelWorldLoad()
        {
            (PluginServices.WorldSession as DarkwoodWorldSession)?.CancelPendingLoad();
        }

        private void ResetRunState()
        {
            ReleaseDeploymentHold(false);
            _settlement = null;
            _pendingExtraction = null;
            _lootedLastTransmission = false;
            _bannerText = string.Empty;
            _bannerUntil = 0f;
            _previousDaylight = 0f;
            ActiveRaid = null;
            LightPhase = LightPhase.Day;
            ExtractionPhase = ExtractionPhase.Idle;
            PlayerPhase = PlayerPhase.Alive;
        }

        private void CleanupHideout()
        {
            Guarded("cleanup.hideout", () => PluginServices.Hideout?.Cleanup());
        }

        private void CleanupRaidServices()
        {
            Guarded("cleanup.clock", () => PluginServices.RaidClock?.Stop());
            Guarded("cleanup.extracts", () => PluginServices.Extracts?.Cleanup());
            Guarded("cleanup.transmission", () => PluginServices.LastTransmission?.Cleanup());
            Guarded("cleanup.threats", () => PluginServices.Threats?.Cleanup());
            Guarded("cleanup.loot", () => PluginServices.LootService?.Cleanup());
            Guarded("cleanup.sector", () => PluginServices.SectorContainment?.Cleanup());
            Present(p =>
            {
                p.HideRaidHud();
                p.SetInteractionPrompt(string.Empty);
            });
        }

        private void SetLightPhase(LightPhase phase)
        {
            if (Phase != SessionPhase.InRaid || LightPhase == phase)
                return;
            LightPhase = phase;
            _diagnostics.LogInfo("[Coordinator] Light phase: " + phase);
        }

        private void SetPhase(SessionPhase phase)
        {
            if (Phase == phase)
                return;
            // Reported, not refused: rejecting a refund or an exit here would strand the player.
            if (!RaidStateMachine.CanTransition(Phase, phase))
                _diagnostics.LogWarning("[Coordinator] Unexpected transition " + Phase + " -> " + phase + ".");
            _diagnostics.LogInfo("[Coordinator] " + Phase + " -> " + phase + " (gen " + SessionGenerationId + ")");
            Phase = phase;
            var handlers = OnPhaseChanged;
            if (handlers == null)
                return;
            foreach (Action<SessionPhase> handler in handlers.GetInvocationList())
                Guarded("phase-listener", () => handler(phase));
        }

        private void SetError(string message)
        {
            LastError = message ?? string.Empty;
            _diagnostics.LogError("[Coordinator] " + LastError);
        }

        private void Present(Action<IRaidPresentation> action)
        {
            var presentation = PluginServices.Presentation;
            if (presentation != null)
                Guarded("presentation", () => action(presentation));
        }

        /// <summary>Stops one failing service from breaking the state machine; repeated errors are throttled.</summary>
        private void Guarded(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                float last;
                var now = Time.realtimeSinceStartup;
                if (_lastTickError.TryGetValue(name, out last) && now - last < TickErrorLogSeconds)
                    return;
                _lastTickError[name] = now;
                _diagnostics.LogError("[Coordinator] " + name + " failed: " + ex);
            }
        }
    }
}
