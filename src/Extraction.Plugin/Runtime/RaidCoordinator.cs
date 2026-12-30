using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Darkwood.World;
using DarkwoodExtraction.Plugin.Nightfall;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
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
            public CapturedRaidFacts Facts;
            public SerializedInventory FrozenPouch;
        }

        private sealed class PendingExtraction
        {
            public long GenerationId;
            public string PointName;
        }

        private sealed class PendingSiegeSettlement
        {
            public string SiegeId = string.Empty;
            public SiegeKind Kind;
            public int ThreatTier = 1;
            public SiegeOutcomeKind Outcome;
            public Dictionary<string, int> Barricades;
            public List<PersonFate> People;
            public List<HideoutMessRecord> Mess;
            public float? Health;
            public LoadoutSnapshot Survivors;
            public List<HideoutFortificationRecord> Fortifications;
            public List<HideoutTrapRecord> Traps;
            public int FuelConsumed;
            public float SurvivalSeconds;
            public int EnemiesDefeated;
            public string FailureReason = string.Empty;
            public bool CapturedDurably;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Dictionary<string, float> _lastTickError = new Dictionary<string, float>();

        private PendingSettlement _settlement;
        private PendingExtraction _pendingExtraction;
        private IDisposable _deploymentLease;
        private bool _homeInventoryLive;
        private string _committedHome;
        private long _committedHomeRevision;
        private long _notedRevision;
        private bool _menuOverlayShown;
        private int _worldSeed;
        private float _dyingSince;
        private float _nextHudAt;
        private float _nextAutosaveAt;
        private float _nextMenuPollAt;
        private float _previousDaylight;
        private string _bannerText = string.Empty;
        private float _bannerUntil;
        private string _selectedSectorId = string.Empty;
        private string _contractToastText = string.Empty;
        private float _contractToastUntil;
        private readonly HashSet<string> _toastedContracts = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _toastedQuestSteps = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>The frame of the last completion toast, so that several completed at once share one.</summary>
        private int _completionToastFrame = -1;
        private readonly List<string> _unlockedVaultIds = new List<string>();
        private readonly HashSet<string> _lootedFieldCaches = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _lootedTransmissions = new HashSet<string>(StringComparer.Ordinal);
        private readonly RaidAtmosphereController _atmosphere;
        private SerializedInventory _frozenPouch;
        private float _nextMirrorRetryAt;
        private bool _activationMirrorPending;
        private bool _emergencyTreatmentArmed;
        private bool _emergencyTreatmentTriggered;
        private bool _pendingEmergencyCureFollowup;
        private PendingSiegeSettlement _siegeSettlement;
        private long? _pendingSiegeVictoryGen;
        private bool _siegeActivationMirrorPending;

        public RaidCoordinator(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _atmosphere = new RaidAtmosphereController(_diagnostics);
        }

        public long SessionGenerationId { get; private set; }
        public SessionPhase Phase { get; private set; } = SessionPhase.MainMenu;
        public LightPhase LightPhase { get; private set; }
        public ExtractionPhase ExtractionPhase { get; private set; }
        public PlayerPhase PlayerPhase { get; private set; }

        /// <summary>The raid as it plays under <see cref="ActiveCondition"/>: a copy, never the catalog's own entry.</summary>
        public RaidDefinition ActiveRaid { get; private set; }

        /// <summary>Never null; the clear condition outside a raid.</summary>
        internal RaidConditionDefinition ActiveCondition { get; private set; } = RaidConditionService.Find(RaidConditionService.ClearId);

        public RaidSummaryReport PendingSummary { get; private set; }
        public SiegeSummaryReport PendingSiegeSummary { get; private set; }
        public string LastError { get; private set; } = string.Empty;
        public bool SettlementRetryPending { get; private set; }

        public string SelectedSectorId
        {
            get
            {
                var raids = PluginServices.Catalog?.Raids?.Raids;
                if (raids == null || raids.Count == 0)
                    return string.Empty;
                var profile = CurrentProfile;
                if (!string.IsNullOrEmpty(_selectedSectorId))
                {
                    var chosen = raids.FirstOrDefault(r =>
                        r != null && string.Equals(r.SectorId, _selectedSectorId, StringComparison.OrdinalIgnoreCase))
                        ?? PluginServices.Catalog.FindBase(_selectedSectorId);
                    if (chosen != null && SectorUnlockPolicy.IsUnlocked(profile, chosen))
                        return chosen.SectorId;
                }
                var dryMeadow = raids.FirstOrDefault(r =>
                    r != null && string.Equals(r.SectorId, "dry_meadow", StringComparison.OrdinalIgnoreCase)
                    && SectorUnlockPolicy.IsUnlocked(profile, r));
                if (dryMeadow != null)
                    return dryMeadow.SectorId;
                var firstUnlocked = raids.FirstOrDefault(r => r != null && SectorUnlockPolicy.IsUnlocked(profile, r));
                if (firstUnlocked != null)
                    return firstUnlocked.SectorId;
                return raids[0]?.SectorId ?? string.Empty;
            }
        }

        public bool SaveIsolationVerified
        {
            get { return SaveIsolationState.IsHealthy; }
        }

        internal bool IsMenuOverlayShown
        {
            get { return _menuOverlayShown; }
        }

        internal bool ActivationMirrorPending
        {
            get { return _activationMirrorPending; }
        }

        internal bool SiegeActivationMirrorPending
        {
            get { return _siegeActivationMirrorPending; }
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
            int recent = PluginServices.SlotStore != null ? PluginServices.SlotStore.FindMostRecentActiveSlot() : 0;
            EnterExtractionMode(recent > 0 ? recent : 1);
        }

        public void EnterExtractionMode(int slotId)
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
            SiegeSummaryReport siegeRecovery;
            try
            {
                if (PluginServices.SlotStore != null)
                {
                    int clamped = Math.Max(1, Math.Min(DarkwoodExtraction.Persistence.SlotCampaignStore.SlotCount, slotId));
                    PluginServices.SlotStore.SelectSlot(clamped);
                }
                PluginServices.CampaignStore.LoadOrCreate(PluginServices.Catalog);
                // Must run before RecoverInterruptedRun, which refuses while a siege ledger exists.
                PluginServices.CampaignStore.RecoverInterruptedSiege(PluginServices.Catalog, out siegeRecovery);
                recovery = null;
                if (siegeRecovery == null)
                    PluginServices.CampaignStore.RecoverInterruptedRun(PluginServices.Catalog, out recovery);
                if (PluginServices.CampaignStore.RecoveredFromBackup)
                {
                    string detailText = string.Empty;
                    if (PluginServices.CampaignStore is DarkwoodExtraction.Persistence.SlotCampaignStore slotStore)
                        detailText = slotStore.BackupRecoveryDetail;
                    else if (PluginServices.CampaignStore is DarkwoodExtraction.Persistence.JsonCampaignStore jsonStore)
                        detailText = jsonStore.BackupRecoveryDetail;
                    string detail = !string.IsNullOrEmpty(detailText) ? " " + detailText : string.Empty;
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
            EnsureContractsPersisted();
            HideMenuOverlay();
            if (siegeRecovery != null)
            {
                PendingSiegeSummary = siegeRecovery;
                SetPhase(SessionPhase.SiegeSummary);
                Present(p => p.ShowSiegeDebrief(siegeRecovery, false, string.Empty));
                return;
            }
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
            if (Phase == SessionPhase.SiegeSummary)
            {
                if (SettlementRetryPending)
                {
                    ShowSiegeRetryDebrief();
                    return;
                }
                PendingSiegeSummary = null;
                _siegeSettlement = null;
                EnsureContractsPersisted();
                Present(p => p.HideSiegeDebrief());
                BeginHideoutLoad();
                return;
            }
            if (Phase != SessionPhase.RaidSummary)
                return;
            if (SettlementRetryPending)
            {
                ShowRetryDebrief();
                return;
            }

            PendingSummary = null;
            EnsureContractsPersisted();
            Present(p => p.HideDebrief());
            BeginHideoutLoad();
        }

        private void BeginHideoutLoad()
        {
            _homeInventoryLive = false;
            PluginServices.IsInSiege = false;
            Guarded("cleanup.siege", () => PluginServices.SiegeDirector?.StopAndCleanup());
            CleanupHideout();
            Guarded("cleanup.pouch", () => PluginServices.SecurePouch?.Cleanup());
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
                Guarded("texts.apply", Darkwood.Inventory.ItemTextOverrides.Apply);
                Guarded("mushrooms.apply", Darkwood.Inventory.EdibleMushrooms.Apply);

                Guarded("furniture.starters", () => PluginServices.Building?.PlaceStarters());
                Guarded("furniture.upgrades", () => PluginServices.Building?.PlaceOldUpgrades());
                Guarded("furniture.walls", () => PluginServices.Building?.FreeFromWalls());
                Guarded("mess.first", () => PluginServices.Mess?.EnsureSeeded());

                // Register pouch instance IDs before applying home inventory so tracking sees them as reserved.
                PluginServices.SecurePouch?.InitializeForHideout(CurrentProfile);
                // Binds the stash and applies the saved home inventory; it stays not-ready if either fails.
                PluginServices.Hideout.InitializeHideout(gen);
                if (!PluginServices.Hideout.IsHideoutReady)
                    throw new InvalidOperationException("the stash or home inventory could not be restored");
                Guarded("team.home", () => PluginServices.Team?.BeginHome(gen, CurrentProfile));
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
            // The hideout only loads from a campaign that is on disk: an unsaved result stays in its debrief.
            Guarded("save.notice", () =>
            {
                NoteCampaignSaved();
                NativeSaveNotice.ShowIndicator();
            });
        }

        /// <summary>The store publishes a revision only after it is in campaign.json, so a new one means a finished save.</summary>
        private void NoteCampaignSaved()
        {
            var profile = CurrentProfile;
            if (profile == null)
                return;
            NativeSaveNotice.MarkSaved();
            _notedRevision = profile.CampaignRevision;
        }

        /// <summary>For when the live inventory was just found equal to the saved one: nothing would be lost by leaving.</summary>
        private void NoteHomeUnchanged()
        {
            if (PluginServices.Furniture == null || !PluginServices.Furniture.IsDirty)
                Guarded("save.notice", NoteCampaignSaved);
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
                    {
                        NoteHomeUnchanged();
                        return true;
                    }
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
                {
                    NoteHomeUnchanged();
                    return true;
                }
                PluginServices.CampaignStore.SaveHomeInventory(snapshot, profile.CampaignRevision);
                _committedHome = serialized;
                _committedHomeRevision = CurrentProfile.CampaignRevision;
                CommitHideoutHealth();
                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                SetError("Hideout inventory was not saved: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Saves where the furniture stands after a drag. A failure keeps the pieces where they are and is retried, but
        /// never stands in the way of anything else.
        /// </summary>
        internal void CommitHideoutFurnitureIfDirty()
        {
            var furniture = PluginServices.Furniture;
            var profile = CurrentProfile;
            if (furniture == null || !furniture.IsDirty || Phase != SessionPhase.Hideout || PluginServices.IsInSiege || SettlementRetryPending
                || profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return;
            Guarded("furniture.commit", () =>
            {
                var placements = furniture.BuildPlacements(profile.Hideout.MovedFurniture);
                var lampsOff = furniture.Lamps.SwitchedOff();
                var placementsChanged = !HideoutFurniturePolicy.SamePlacements(profile.Hideout.MovedFurniture, placements);
                if (placementsChanged
                    || !lampsOff.SequenceEqual(profile.Hideout.LampsOff ?? new List<string>()))
                {
                    var revision = profile.CampaignRevision;
                    PluginServices.CampaignStore.ApplyProfileMutation(p =>
                    {
                        p.Hideout.MovedFurniture = placements;
                        p.Hideout.LampsOff = lampsOff;
                        return p;
                    }, revision);
                    // The inventory did not change with it.
                    if (_committedHomeRevision == revision)
                        _committedHomeRevision = CurrentProfile.CampaignRevision;
                    if (placementsChanged)
                        Guarded("stats projection", () => PluginServices.Hideout?.ApplyHideoutStatsProjection());
                }
                furniture.MarkSaved(lampsOff);
            });
        }

        /// <summary>For the moments after which the hideout is left or sealed.</summary>
        private void FinishFurnitureMoves()
        {
            Guarded("furniture.drag", () => PluginServices.Furniture?.EndDrag());
            CommitHideoutFurnitureIfDirty();
            CommitHideoutHealth();
        }

        /// <summary>Saves what bandages and time have healed at home. Small changes are not worth a write.</summary>
        private void CommitHideoutHealth()
        {
            var profile = CurrentProfile;
            if (Phase != SessionPhase.Hideout || PluginServices.IsInSiege || SettlementRetryPending
                || profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return;
            Guarded("health.commit", () =>
            {
                var share = (PluginServices.Hideout as Hideout.HideoutController)?.LiveHealthShare();
                if (!share.HasValue || Math.Abs(share.Value - profile.Hideout.HealthShare) < 0.01f)
                    return;
                var revision = profile.CampaignRevision;
                PluginServices.CampaignStore.ApplyProfileMutation(p =>
                {
                    p.Hideout.HealthShare = share.Value;
                    return p;
                }, revision);
                // The inventory did not change with it.
                if (_committedHomeRevision == revision)
                    _committedHomeRevision = CurrentProfile.CampaignRevision;
            });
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
            {
                ExplainHideoutRefusal();
                return;
            }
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

        public void SelectSector(string sectorId)
        {
            var raid = FindExactRaid(sectorId);
            if (raid == null)
            {
                SetError("Unknown sector '" + sectorId + "'.");
                return;
            }
            if (!SectorUnlockPolicy.IsUnlocked(CurrentProfile, raid))
            {
                SetError(raid.DisplayName + " NEEDS " + SectorUnlockPolicy.FormatRequirement(CurrentProfile, raid, PluginServices.Catalog));
                return;
            }
            _selectedSectorId = raid.SectorId;
            LastError = string.Empty;
        }

        public void RequestCallMerchant(string merchantId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            try
            {
                var result = PluginServices.HideoutActions != null
                    ? PluginServices.HideoutActions.CallMerchant(merchantId)
                    : null;
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Could not reach merchant.");
                }
                else
                {
                    LastError = string.Empty;
                    Guarded("merchant.swap", () => PluginServices.Hideout?.RefreshActiveMerchant());
                    Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Radio call-in failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public bool RequestRadio(RadioAction action, string subject, string sectorId, string landmarkId, out string message)
        {
            message = string.Empty;
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.Diplomacy == null)
            {
                ExplainHideoutRefusal();
                return false;
            }
            if (!SyncHideoutBeforeMutation("radio"))
            {
                RefreshOpenPanels();
                return false;
            }
            var done = false;
            try
            {
                var result = PluginServices.Diplomacy.Send(action, subject, sectorId, landmarkId);
                done = result.Success;
                if (done)
                {
                    message = result.Message;
                    LastError = string.Empty;
                    if (action == RadioAction.DeliverCall)
                        ReapplyHomeAfterMutation(false);
                }
                else
                {
                    SetError(result.Message);
                }
            }
            catch (Exception ex)
            {
                SetError("Radio failed: " + ex.Message);
            }
            RefreshOpenPanels();
            return done;
        }

        /// <summary>Just bought. Build mode opens with it once the panel is done with the purchase.</summary>
        private string _stationToPlace;

        public void RequestPurchaseUpgrade(string upgradeId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("upgrade"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var result = PluginServices.Upgrades.PurchaseUpgrade(upgradeId);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Upgrade refused.");
                }
                else
                {
                    LastError = string.Empty;
                    Guarded("pouch.sync", () => PluginServices.SecurePouch?.InitializeForHideout(CurrentProfile));
                    if (ReapplyHomeAfterMutation(true))
                        TellPlayer(result.Message);
                    Guarded("projection.refresh", () => PluginServices.HideoutProjection?.RefreshAll(CurrentProfile));
                    Guarded("furniture.built", () => PluginServices.Furniture?.SyncBuilt(CurrentProfile));
                    if (PluginServices.Furniture != null && PluginServices.Furniture.CanBuild)
                        _stationToPlace = HideoutBuildPolicy.Unplaced(PluginServices.Catalog?.Furniture, CurrentProfile).Find(d => string.Equals(d.UpgradeId, upgradeId, StringComparison.OrdinalIgnoreCase))?.TypeId;
                }
            }
            catch (Exception ex)
            {
                SetError("Upgrade failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        internal void RequestBuildFurniture(string typeId, float x, float z, float yaw)
        {
            RunBuildAction("build", () => PluginServices.Building.Build(typeId, x, z, yaw));
        }

        internal void RequestMoveFurniture(string furnitureId, float x, float z, float yaw)
        {
            RunBuildAction("move furniture", () => PluginServices.Building.Move(furnitureId, x, z, yaw));
        }

        /// <param name="position">Of the object itself, which is not always in the middle of its body.</param>
        internal void RequestMoveNativeFurniture(string furnitureId, FurnitureDefinition body, UnityEngine.Vector2 position, float yaw, UnityEngine.Vector2 middle)
        {
            RunBuildAction("move furniture", () => PluginServices.Building.MoveNative(furnitureId, body, position.x, position.y, yaw, middle.x, middle.y));
        }

        /// <summary>Several pieces in one step, which also is one to undo.</summary>
        internal void RequestPlaceGroup(List<GroupSpot> spots, bool isCopy)
        {
            if (isCopy)
                RunBuildAction("build", () => PluginServices.Building.CopyGroup(spots));
            else
                RunBuildAction("move furniture", () => PluginServices.Building.MoveGroup(spots));
        }

        internal void RequestScrapGroup(List<string> furnitureIds)
        {
            RunBuildAction("scrap furniture", () => PluginServices.Building.ScrapGroup(furnitureIds));
        }

        internal void RequestScrapFurniture(string furnitureId)
        {
            RunBuildAction("scrap furniture", () => PluginServices.Building.Scrap(furnitureId));
        }

        /// <param name="furnitureId">Null for every damaged barricade.</param>
        internal void RequestRepairBarricade(string furnitureId)
        {
            RunBuildAction("repair", () => PluginServices.Building.Repair(furnitureId));
        }

        internal void RequestEditStructure(HideoutPlanEdit edit)
        {
            RunBuildAction("build", () => PluginServices.Structure.Apply(edit, Hideout.HideoutBuildMode.Scenery()), ShowStructure);
        }

        internal void RequestBuildRoom(RoomBlueprint room, int x, int z, int quarters, bool furnished)
        {
            RunBuildAction("build", () => PluginServices.Rooms.Build(room, x, z, quarters, furnished, Hideout.HideoutBuildMode.Scenery()), ShowStructure);
        }

        internal void RequestAutoFixOpenings()
        {
            RunBuildAction("auto-open", () => PluginServices.Structure.AutoFixOpenings(Hideout.HideoutBuildMode.Scenery()), ShowStructure);
        }

        internal HideoutOpeningReport CurrentOpeningAudit()
        {
            return HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, CurrentProfile);
        }

        internal void RequestUndoBuilding()
        {
            var structure = PluginServices.Undo.IsStructureNext(CurrentProfile);
            RunBuildAction("undo", () => PluginServices.Undo.Undo(Hideout.HideoutBuildMode.Scenery()), structure ? ShowStructure : (Action)ShowDefense, false);
        }

        /// <summary>Boards and traps, from the builder.</summary>
        internal void RequestDefense(string actionName, Func<HideoutDefenseService, Domain.Economy.TradeResult> execute)
        {
            RunBuildAction(actionName, () => execute(PluginServices.Defense), ShowDefense);
        }

        private void ShowDefense()
        {
            Guarded("defense.fixtures", () => PluginServices.Fortifications?.ApplyState(CurrentProfile));
            Guarded("defense.traps", () => (PluginServices.Traps as Hideout.HideoutTrapService)?.ShowTraps(CurrentProfile));
        }

        /// <summary>
        /// Takes a spot off the floor. For the player with whatever turns up in it, for his men without: they must not stand
        /// in the way of anything he has open.
        /// </summary>
        internal bool RequestCleanMess(string messId, bool byPlayer)
        {
            var clean = false;
            if (byPlayer)
            {
                RunBuildAction("clean", () =>
                {
                    var result = PluginServices.Mess.Clean(messId, true);
                    clean = result != null && result.Success;
                    if (clean)
                        result.Message += (result.Message.Length > 0 ? "\n" : string.Empty) + CleanText();
                    return result;
                }, ShowMess);
                return clean;
            }
            var profile = CurrentProfile;
            if (Phase != SessionPhase.Hideout || PluginServices.IsInSiege || SettlementRetryPending || profile?.Hideout == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return false;
            Guarded("mess.clean", () =>
            {
                var revision = profile.CampaignRevision;
                clean = PluginServices.Mess.Clean(messId, false)?.Success == true;
                // The inventory did not change with it.
                if (clean && _committedHomeRevision == revision)
                    _committedHomeRevision = CurrentProfile.CampaignRevision;
                ShowMess();
            });
            return clean;
        }

        private static string CleanText()
        {
            return "HOUSE " + HideoutMessPolicy.PercentClean(PluginServices.Catalog.Mess, PluginServices.CampaignStore.Current) + "% CLEAN";
        }

        private void ShowMess()
        {
            Guarded("mess.show", () => PluginServices.MessView?.Show(CurrentProfile));
        }

        private void ShowStructure()
        {
            Guarded("structure.show", () => PluginServices.StructureView.Show(CurrentProfile));
            Guarded("structure.grounds", () => (PluginServices.Hideout as Hideout.HideoutController)?.RefreshGrounds());
            Guarded("structure.fixtures", () => PluginServices.Fortifications?.InitializeForHideout(SessionGenerationId, true, CurrentProfile));
        }

        private void UseFarm(string furnitureId)
        {
            FinishFurnitureMoves();
            var result = RequestTeamChange("use the mushroom bed", s => s.UseFarm(furnitureId));
            TellPlayer(result != null ? result.Message : LastError);
            Guarded("furniture.built", () => PluginServices.Furniture?.SyncBuilt(CurrentProfile));
        }

        private void UseBarricade(string furnitureId)
        {
            var record = CurrentProfile?.Hideout?.BuiltFurniture?.Find(b => b != null && b.FurnitureId == furnitureId);
            if (record == null)
                return;
            var config = PluginServices.Catalog.Furniture;
            var max = HideoutBuildPolicy.MaxHealth(config.Find(record.TypeId), CurrentProfile);
            if (record.Health < max)
                RequestRepairBarricade(furnitureId);
            else
                TellPlayer(HideoutBuildPolicy.LabelOf(config, record) + " " + record.Health + "/" + max + " HP");
        }

        /// <summary>Saves the live hideout, changes the campaign, then the scene, and last shows the inventories again.</summary>
        private void RunBuildAction(string actionName, Func<Domain.Economy.TradeResult> execute, Action show = null, bool canUndo = true)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
                TellPlayer(LastError);
                return;
            }
            // A drag that is not saved yet would be lost with the next rebuild of the scene.
            FinishFurnitureMoves();
            if (PluginServices.Building == null || PluginServices.Furniture == null || !PluginServices.Furniture.CanBuild)
            {
                SetError("Building is not available in this hideout.");
                TellPlayer(LastError);
                return;
            }
            if (!SyncHideoutBeforeMutation(actionName))
            {
                TellPlayer(LastError);
                RefreshOpenPanels();
                return;
            }
            try
            {
                var before = CurrentProfile;
                var result = execute();
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Cannot " + actionName + ".");
                    TellPlayer(LastError);
                }
                else
                {
                    LastError = string.Empty;
                    if (canUndo)
                        PluginServices.Undo?.Note(before, CurrentProfile);
                    show?.Invoke();
                    Guarded("furniture.built", () => PluginServices.Furniture.SyncBuilt(CurrentProfile));
                    Guarded("furniture.moved", () => PluginServices.Furniture.ShowMoved(CurrentProfile));
                    Guarded("team.home", () => PluginServices.Team?.ShowHome(CurrentProfile));
                    if (ReapplyHomeAfterMutation(true))
                        TellPlayer(result.Message);
                }
            }
            catch (Exception ex)
            {
                SetError("Cannot " + actionName + ": " + ex.Message);
                TellPlayer(LastError);
            }
            RefreshOpenPanels();
        }

        public void RequestOpenTeam(string personId = null)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Guarded("presentation", () => (PluginServices.Presentation as RaidPresentationController)?.ShowTeam(personId));
        }

        /// <summary>Changes one of the player's men or his gear. The result carries the message for the panel.</summary>
        public Domain.Economy.TradeResult RequestTeamChange(string actionName, Func<TeamService, Domain.Economy.TradeResult> execute)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
                return null;
            }
            if (!SyncHideoutBeforeMutation(actionName))
                return null;
            Domain.Economy.TradeResult result = null;
            try
            {
                result = execute(PluginServices.TeamGear);
                if (result == null || !result.Success)
                    SetError(result != null ? result.Message : "Cannot " + actionName + ".");
                else
                {
                    LastError = string.Empty;
                    ReapplyHomeAfterMutation(true);
                    Guarded("team.home", () => PluginServices.Team?.ShowHome(CurrentProfile));
                    Guarded("merchant.pos", () => (PluginServices.Hideout as Hideout.HideoutController)?.RefreshMerchantPosition());
                }
            }
            catch (Exception ex)
            {
                SetError("Cannot " + actionName + ": " + ex.Message);
            }
            return result;
        }

        public void RequestTurnInContract(string contractInstanceId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("contract turn-in"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var result = PluginServices.Contracts.TurnInContract(contractInstanceId);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Contract turn-in refused.");
                }
                else
                {
                    LastError = string.Empty;
                    if (ReapplyHomeAfterMutation(false))
                        TellPlayer(result.Message);
                }
            }
            catch (Exception ex)
            {
                SetError("Contract turn-in failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestRerollContract(string contractInstanceId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.Contracts.RerollContract(contractInstanceId);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Contract reroll refused.");
                }
                else
                {
                    LastError = string.Empty;
                    TellPlayer(result.Message);
                }
            }
            catch (Exception ex)
            {
                SetError("Contract reroll failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestClaimOverflow()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("overflow claim"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var result = PluginServices.Upgrades.ClaimOverflowItems();
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "No overflow items moved.");
                }
                else
                {
                    LastError = string.Empty;
                    if (ReapplyHomeAfterMutation(false))
                        TellPlayer(result.Message);
                }
            }
            catch (Exception ex)
            {
                SetError("Overflow claim failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public QuestClaimResult RequestClaimQuestStep(string merchantId, string stepId)
        {
            QuestClaimResult result = null;
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
            }
            else if (SyncHideoutBeforeMutation("claim quest reward"))
            {
                try
                {
                    result = PluginServices.Questlines.ClaimStep(merchantId, stepId, PluginServices.InventoryBridge.CaptureHomeInventory());
                    if (result == null || !result.Success)
                    {
                        SetError(string.IsNullOrEmpty(result?.Message) ? "Quest claim refused." : result.Message);
                    }
                    else
                    {
                        LastError = string.Empty;
                        if (ReapplyHomeAfterMutation(false))
                            TellPlayer(result.Message);
                    }
                }
                catch (Exception ex)
                {
                    SetError("Quest claim failed: " + ex.Message);
                    result = null;
                }
            }
            RefreshOpenPanels();
            return result ?? new QuestClaimResult { Success = false, Message = LastError };
        }

        public InsuranceClaimResult RequestClaimInsurance()
        {
            InsuranceClaimResult result = null;
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
            }
            else if (SyncHideoutBeforeMutation("claim insurance"))
            {
                try
                {
                    result = PluginServices.Insurance.ClaimMatured(PluginServices.InventoryBridge.CaptureHomeInventory());
                    if (result == null || !result.Success)
                    {
                        SetError(string.IsNullOrEmpty(result?.Message) ? "No insured items moved." : result.Message);
                    }
                    else
                    {
                        LastError = string.Empty;
                        if (ReapplyHomeAfterMutation(false))
                            TellPlayer(result.Message);
                    }
                }
                catch (Exception ex)
                {
                    SetError("Insurance claim failed: " + ex.Message);
                    result = null;
                }
            }
            RefreshOpenPanels();
            return result ?? new InsuranceClaimResult { Success = false, Message = LastError };
        }

        // ---------------------------------------------------------------- deployment

        public void RequestDeploy(string sectorId)
        {
            RequestDeploy(sectorId, null);
        }

        public void RequestDeploy(string sectorId, DeploymentOptions options)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }

            var raid = FindExactRaid(sectorId);
            if (raid == null)
            {
                SetError("Unknown sector '" + sectorId + "'.");
                return;
            }
            if (!SectorUnlockPolicy.IsUnlocked(CurrentProfile, raid))
            {
                SetError(raid.DisplayName + " NEEDS " + SectorUnlockPolicy.FormatRequirement(CurrentProfile, raid, PluginServices.Catalog));
                ShowDeployBriefing();
                return;
            }
            var openingAudit = CurrentOpeningAudit();
            if (openingAudit != null && !openingAudit.IsCompliant)
            {
                SetError("BASE INVALID: " + openingAudit.Summary + " " + Presentation.ModKeys.Tag(Presentation.ModKey.Build));
                ShowDeployBriefing();
                return;
            }
            _selectedSectorId = raid.SectorId;

            FinishFurnitureMoves();
            RaidConditionDefinition condition;
            RaidDefinition derivedRaid;
            SetPhase(SessionPhase.PreparingDeployment);
            try
            {
                EnsureContractsPersisted();
                var bridge = PluginServices.InventoryBridge;
                RetryFailedHomeApply();
                // Resolved before the stability check because an item on the cursor is itself unstable state.
                if (!bridge.ResolveCursorHeldItem())
                    throw new InvalidOperationException("Put down the item you are holding first.");
                string reason;
                if (!bridge.IsInventoryStateStable(out reason))
                    throw new InvalidOperationException("Inventory is busy: " + reason);

                var home = bridge.CaptureHomeInventory();
                _worldSeed = Guid.NewGuid().GetHashCode() & int.MaxValue;
                var profile = PluginServices.CampaignStore.PrepareDeployment(
                    home, raid.SectorId, _worldSeed, options, CurrentProfile.CampaignRevision);
                if (profile == null || profile.ActiveRun == null)
                    throw new InvalidOperationException("The campaign store returned no active run.");
                // The ledger's own condition, not a new roll: settlement pays by it.
                condition = RaidConditionService.Find(profile.ActiveRun.ConditionId);
                derivedRaid = RaidConditionService.ApplyToRaid(raid, condition);
                HvtRosterPolicy.Roll(derivedRaid, _worldSeed);
                WarPolicy.ApplyToRaid(derivedRaid, profile.War, _worldSeed);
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
            ActiveCondition = condition;
            ActiveRaid = derivedRaid;
            CleanupHideout();
            Present(p => p.HideAllSessionOverlays());
            NextGeneration();
            PluginServices.IsInExtractionHideout = false;
            PluginServices.IsInExtractionRun = true;
            PluginServices.SuppressNativeDeathConsequences = true;
            SetPhase(SessionPhase.GeneratingRaid);

            var gen = SessionGenerationId;
            PluginServices.WorldSession.LoadRaid(gen, derivedRaid, _worldSeed,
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

                if (PluginServices.SceneSanitizer != null)
                    PluginServices.SceneSanitizer.UnsealApprovedLocations(raid);
                if (!sector.InitializeForSession(gen, raid, out error))
                    throw new InvalidOperationException("Sector setup failed: " + error);
                PluginServices.SceneSanitizer?.SanitizeRaidWorld(gen, raid, sector, _worldSeed);
                if (raid.IsBase)
                    FactionCompound.Build(raid, sector as BiomeRaidSector, _diagnostics);

                float x, y, z;
                if (!sector.TryPickSpawnPoint(_worldSeed, out x, out y, out z))
                    throw new InvalidOperationException("No safe spawn point was found.");

                WakePlayer(player);
                var spawn = new Vector3(x, y, z);
                player.teleportTo(spawn, player.transform.rotation);
                Singleton<WorldGrid>.Instance.refreshPosition(spawn, true, true);

                PluginServices.Reservations?.Clear();
                PluginServices.LootService.ConfigureForSector(raid);
                PluginServices.LootService.InitializeForSession(gen, _worldSeed);
                if (!PluginServices.Extracts.SetupExtractsForSession(gen, raid, _worldSeed, sector, out error))
                    throw new InvalidOperationException("Extraction points could not be placed: " + error);
                PluginServices.Encounters?.InitializeForSession(gen, raid, _worldSeed, sector, PluginServices.Reservations);
                RequireMandatoryPlacements(raid);

                var run = CurrentProfile.ActiveRun;
                var capacityPlan = CapacityPlanResolver.Resolve(CurrentProfile, PluginServices.Catalog);
                PluginServices.SecurePouch?.InitializeForRaid(gen, run.DeployedSecurePouch, capacityPlan.SecurePouchSlots);
                PluginServices.InventoryBridge.ApplyRaidLoadout(run.DeployedLoadout);
                PluginServices.InventoryBridge.EnsureLiveInventoryTracking();
                PluginServices.Vaults?.InitializeForSession(gen, raid, _worldSeed, sector, PluginServices.Reservations, PluginServices.LootService);
                PluginServices.FieldCaches?.InitializeForSession(gen, raid, _worldSeed, sector, PluginServices.Reservations, PluginServices.LootService);
                Guarded("base", () => (PluginServices.Encounters as EncounterDirector)?.SpawnBase(gen, spawn, _worldSeed));
                Guarded("haulers", () => (PluginServices.Encounters as EncounterDirector)?.SpawnHaulers(
                    gen, spawn, _worldSeed, PluginServices.FieldCaches as FieldCacheService));
                if (!raid.IsBase)
                    Guarded("camp", () => (PluginServices.Encounters as EncounterDirector)?.SpawnCamp(
                    gen, spawn, _worldSeed, PluginServices.FieldCaches as FieldCacheService));
                if (!raid.IsBase)
                    Guarded("outsiders", () => (PluginServices.Encounters as EncounterDirector)?.SpawnOutsiders(
                    gen, spawn, _worldSeed, PluginServices.FieldCaches as FieldCacheService));
                if (!raid.IsBase)
                    Guarded("landmarks", () => (PluginServices.Encounters as EncounterDirector)?.SpawnLandmarks(gen, spawn));
                if (!raid.IsBase)
                    Guarded("battlefields", () => (PluginServices.Encounters as EncounterDirector)?.SpawnBattlefields(gen, spawn, _worldSeed));
                Guarded("scouted", () => (PluginServices.Encounters as EncounterDirector)?.ShowScouted(PluginServices.FieldCaches as FieldCacheService));
                Guarded("team.raid", () => PluginServices.Team?.BeginRaid(gen, spawn));
                Guarded("escort", () => (PluginServices.Encounters as EncounterDirector)?.SpawnEscort(gen, spawn));
                Guarded("unmarked humans", () => (PluginServices.Encounters as EncounterDirector)?.CheckForStrangers(gen));
                Guarded("occupied sites", () => (PluginServices.Encounters as EncounterDirector)?.LogOccupiedSites(gen));
                Guarded("atmosphere.ambient", () => _atmosphere.ApplyAmbientCondition(ActiveCondition.ConditionId));
                Guarded("map", WarMap.Prepare);
                Guarded("settlement.rehearse", RehearseSettlement);
                PluginServices.RaidClock.StartRaidClock(gen, raid);
                PluginServices.Threats.InitializeForSession(gen, raid, sector);
                PluginServices.LastTransmission.InitializeForSession(
                    gen, raid, _worldSeed, sector, PluginServices.Extracts, PluginServices.LootService);
                PluginServices.Hideout?.ApplyHideoutStatsProjection();
                PluginServices.ActiveSkills?.ResetForOperation(CurrentProfile);
                player.setHealth(player.maxHealth * HealthPolicy.Of(CurrentProfile));
                player.stamina = player.maxStamina;
                RequireSaveIsolation();
                RequireDeployablePlayer();
                // Last fallible step: the store can refund a Prepared run but not an Active one.
                PluginServices.CampaignStore.CommitRaidActive(run.RunId, CurrentProfile.CampaignRevision);
                for (int attempt = 0; attempt < 2 && CurrentProfile?.ActiveRun?.CheckpointMirrorPending == true; attempt++)
                {
                    try
                    {
                        PluginServices.CampaignStore.RetryPendingCheckpointMirror();
                    }
                    catch (Exception retryEx)
                    {
                        _diagnostics.LogWarning("[Coordinator] Immediate activation mirror retry " + (attempt + 1) + " failed: " + retryEx.Message);
                    }
                }
                if (CurrentProfile?.ActiveRun?.CheckpointMirrorPending == true)
                {
                    _activationMirrorPending = true;
                    SettlementRetryPending = true;
                    Time.timeScale = 0f;
                    PendingSummary = BuildActivationMirrorReport(run);
                    SetError("RAID ACTIVATED ON DISK \u2014 BACKUP CHECKPOINT FAILED. CLICK RETRY BEFORE ENTERING RAID, OR ABANDON.");
                    ShowRetryDebrief();
                    return;
                }
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Deployment failed: " + ex);
                if (CurrentProfile?.ActiveRun?.Status >= RunLedgerStatus.Active)
                {
                    BeginSettlement(RunOutcomeKind.Abandoned, string.Empty, "Deployment aborted after activation: " + ex.Message);
                    ReleaseDeploymentHold(false);
                    return;
                }
                RefundDeployment(ex.Message);
                return;
            }

            CompleteEntryIntoRaidAfterActivation();
        }

        private void CompleteEntryIntoRaidAfterActivation()
        {
            _emergencyTreatmentArmed = CurrentProfile?.ActiveRun?.EmergencyTreatmentDeployed ?? false;
            _emergencyTreatmentTriggered = false;
            _pendingEmergencyCureFollowup = false;
            _previousDaylight = PluginServices.RaidClock.RemainingDaylightSeconds;
            LightPhase = PluginServices.RaidClock.CurrentLightPhase;
            ReleaseInput();
            SetPhase(SessionPhase.InRaid);
            Guarded("map.unseen", WarMap.OpenUnseen);
            ReleaseDeploymentHold(true);
            if (Phase == SessionPhase.InRaid)
                Guarded("atmosphere.start", () => _atmosphere.StartAtmosphere(
                    ActiveCondition.ConditionId, ActiveRaid, PluginServices.SectorContainment, _worldSeed));
        }

        private RaidSummaryReport BuildActivationMirrorReport(ActiveRunLedger run)
        {
            return new RaidSummaryReport
            {
                RunId = run != null ? run.RunId : string.Empty,
                SectorDisplayName = ActiveRaid != null ? ActiveRaid.DisplayName : string.Empty,
                Outcome = RunOutcomeKind.None,
                Notes = "Backup checkpoint could not be synced after raid activation. Retry once the file lock clears, or abandon this raid."
            };
        }

        internal void AbandonActivationMirrorWait()
        {
            if (!_activationMirrorPending)
                return;
            _activationMirrorPending = false;
            SettlementRetryPending = false;
            PendingSummary = null;
            Present(p => p.HideDebrief());
            try
            {
                BeginSettlement(RunOutcomeKind.Abandoned, string.Empty, "Abandoned after backup checkpoint failure.");
            }
            finally
            {
                ReleaseDeploymentHold(false);
            }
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

        /// <summary>The briefing promises these, so a raid without them is refunded instead of started.</summary>
        private static void RequireMandatoryPlacements(RaidDefinition raid)
        {
            if (raid.ShortcutExtract != null && raid.ShortcutExtract.Enabled
                && PluginServices.Extracts is DarkwoodExtraction.Plugin.Extraction.ExtractionService extSvc
                && !extSvc.MandatoryShortcutPlaced)
                throw new InvalidOperationException("Mandatory shortcut extract could not be placed in " + raid.DisplayName + ".");
            if (raid.HvtBoss != null && raid.HvtBoss.Enabled
                && PluginServices.Encounters is DarkwoodExtraction.Plugin.Raid.EncounterDirector encDir
                && !encDir.HvtPlaced)
                throw new InvalidOperationException("Mandatory sector HVT could not be placed in " + raid.DisplayName + ".");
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
                if (_activationMirrorPending)
                {
                    AbandonActivationMirrorWait();
                    return;
                }
                if (CurrentProfile?.ActiveRun?.Status >= RunLedgerStatus.Active)
                {
                    BeginSettlement(RunOutcomeKind.Abandoned, string.Empty, reason);
                    ReleaseDeploymentHold(false);
                    return;
                }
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
            if (Phase == SessionPhase.InRaid && PlayerPhase == PlayerPhase.Alive && IsPlayerDyingOrDead())
                NotifyPlayerDying(SessionGenerationId);
            if (Phase == SessionPhase.InSiege && PlayerPhase == PlayerPhase.Alive && IsPlayerDyingOrDead())
                NotifyPlayerDying(SessionGenerationId);

            if (Phase == SessionPhase.InRaid && PlayerPhase == PlayerPhase.Alive && _settlement == null)
            {
                Guarded("vault.resolve", () =>
                    (PluginServices.Vaults as DarkwoodExtraction.Plugin.Raid.VaultService)?.ResolvePendingCompletion(SessionGenerationId));
            }

            if (_pendingExtraction != null)
                ResolvePendingExtraction();
            if (_pendingSiegeVictoryGen.HasValue)
                ResolvePendingSiegeVictory();
        }

        private void ResolvePendingSiegeVictory()
        {
            var pendingGen = _pendingSiegeVictoryGen.Value;
            _pendingSiegeVictoryGen = null;
            if (!IsSessionCurrent(pendingGen) || Phase != SessionPhase.InSiege || _siegeSettlement != null)
                return;
            if (Player.Instance == null || IsPlayerDyingOrDead())
            {
                _diagnostics.LogInfo("[Coordinator] Siege victory discarded: the player died in the same frame.");
                NotifyPlayerDying(pendingGen);
                return;
            }
            BeginSiegeSettlement(SiegeOutcomeKind.Victory, string.Empty);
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
            if (!IsSessionCurrent(sessionGenerationId) || PlayerPhase != PlayerPhase.Alive)
                return;
            if (Phase == SessionPhase.InSiege)
            {
                if (_siegeSettlement != null)
                    return;
                PlayerPhase = PlayerPhase.Dying;
                _pendingSiegeVictoryGen = null;
                _dyingSince = Time.realtimeSinceStartup;
                _diagnostics.LogInfo("[Coordinator] Player is dying during siege.");
                return;
            }
            if (Phase != SessionPhase.InRaid || _settlement != null)
                return;

            PlayerPhase = PlayerPhase.Dying;
            _pendingExtraction = null;
            _dyingSince = Time.realtimeSinceStartup;
            Guarded("extraction.cancel", () => PluginServices.Extracts.CancelExtraction("Killed in action"));
            Guarded("vault.cancel", () => PluginServices.Vaults?.CancelUnlockChannel("Killed in action"));
            Guarded("pouch.freeze", () =>
            {
                if (_frozenPouch == null && PluginServices.SecurePouch != null)
                    _frozenPouch = PluginServices.SecurePouch.FreezeForSettlement(sessionGenerationId);
            });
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
            if (Phase == SessionPhase.InSiege)
            {
                if (_siegeSettlement != null)
                    return;
                PlayerPhase = PlayerPhase.Dead;
                BeginSiegeSettlement(SiegeOutcomeKind.Defeat, "Killed during hideout siege.");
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

        public void NotifyLastTransmissionLooted(long sessionGenerationId, string cacheId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid
                || string.IsNullOrEmpty(cacheId) || !_lootedTransmissions.Add(cacheId))
                return;
            ToastCompletedContracts(ContractObjectiveKind.LootLastTransmission, _lootedTransmissions.Count);
        }

        public void NotifyEnemyKilled(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid)
                return;
            var facts = PluginServices.Encounters?.CapturedFacts;
            if (facts == null)
                return;
            ToastCompletedContracts(ContractObjectiveKind.EliminateAny, facts.PlayerAttributedKills);
            ToastCompletedContracts(ContractObjectiveKind.EliminateScavs, facts.ScavKills);
            ToastCompletedContracts(ContractObjectiveKind.EliminateMutants, facts.MutantKills);
            if (facts.HvtDefeated)
                ToastCompletedContracts(ContractObjectiveKind.EliminateHvt, 1);
        }

        public void NotifyContractToast(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            _contractToastText = text;
            _contractToastUntil = Time.realtimeSinceStartup + 5f;
        }

        public void NotifyVaultUnlocked(long sessionGenerationId, string vaultId, string vaultName)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid)
                return;
            if (!string.IsNullOrEmpty(vaultId) && !_unlockedVaultIds.Contains(vaultId, StringComparer.Ordinal))
                _unlockedVaultIds.Add(vaultId);
            ToastCompletedContracts(ContractObjectiveKind.OpenVault, _unlockedVaultIds.Count);
        }

        public void NotifyFieldCacheLooted(long sessionGenerationId, string cacheId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid
                || string.IsNullOrEmpty(cacheId) || !_lootedFieldCaches.Add(cacheId))
                return;
            // Only mirrored here: BeginSettlement takes the count from the set, whatever the live facts say.
            var facts = PluginServices.Encounters?.CapturedFacts;
            if (facts != null)
                facts.FieldCachesLooted = _lootedFieldCaches.Count;
            ToastCompletedContracts(ContractObjectiveKind.LootFieldCache, _lootedFieldCaches.Count, true);
        }

        public void NotifyPlayerDamaged(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InRaid
                || PlayerPhase != PlayerPhase.Alive || _settlement != null)
                return;
            TryTriggerEmergencyTreatment();
        }

        private void TryTriggerEmergencyTreatment()
        {
            if (!_emergencyTreatmentArmed || _emergencyTreatmentTriggered
                || Phase != SessionPhase.InRaid || PlayerPhase != PlayerPhase.Alive || _settlement != null)
                return;
            var player = Player.Instance;
            if (player == null || IsPlayerDyingOrDead() || player.Health <= 0f || player.maxHealth <= 0f)
                return;
            var mods = PluginServices.OvenPerks?.ResolveModifiers(CurrentProfile) ?? HideoutPerkModifiers.Default;
            if (player.Health / player.maxHealth > mods.EmergencyTriggerHealthFraction)
                return;

            // Latch before applying healing so re-entrant health callbacks cannot fire twice.
            _emergencyTreatmentTriggered = true;
            _emergencyTreatmentArmed = false;
            var restored = Mathf.Min(player.maxHealth, player.Health + player.maxHealth * mods.EmergencyHealFraction);
            player.setHealth(restored);
            if (mods.EmergencyCuresAndRestoresStamina)
            {
                // Guarded one by one, so that a native failure costs neither the other cures nor the banner.
                Guarded("treatment.stamina", () => player.stamina = player.maxStamina);
                ApplyEmergencyCure(player);
                // MeleeSensor.OnTriggerEnter applies weapon effects after getHit returns, so clear again next tick.
                _pendingEmergencyCureFollowup = true;
            }
            ShowBanner("EMERGENCY TREATMENT TRIGGERED");
            _diagnostics.LogInfo("[Coordinator] Emergency treatment triggered: healed to "
                + restored.ToString("0.#") + "/" + player.maxHealth.ToString("0.#") + ".");
        }

        private void ApplyEmergencyCure(Player player)
        {
            if (player == null)
                return;
            Guarded("treatment.bleeding", player.stopBleeding);
            Guarded("treatment.poison", player.stopPoison);
            Guarded("treatment.effects", () =>
            {
                if (player.effects == null)
                    return;
                player.effects.deleteThisTypeOfEffect(CharacterEffectType.poison);
                player.effects.deleteThisTypeOfEffect(CharacterEffectType.bleeding);
            });
        }

        public void RequestOpenGenerator()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Present(p => p.ShowGenerator());
        }

        public void RequestOpenOven()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Present(p => p.ShowOven());
        }

        public void RequestOpenSaw()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Present(p => p.ShowSaw(CurrentProfile));
        }

        private void RequestOpenWeaponBench()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Present(p => (p as RaidPresentationController)?.ShowWeaponBench());
        }

        private void RequestOpenKitchen(string stoveId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            Present(p => (p as RaidPresentationController)?.ShowKitchen(stoveId));
        }

        public void RequestOpenMedStation()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            CommitBeforePanel();
            LastError = string.Empty;
            if (PluginServices.Presentation is RaidPresentationController controller)
                Guarded("presentation", () => controller.ShowQuartermaster(QuartermasterPanel.Tab.Upgrades, "med_station"));
            else
                Present(p => p.ShowQuartermaster());
        }

        public void RequestSetGeneratorPower(bool turnOn)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.HideoutActions?.SetGeneratorPower(turnOn);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Generator control unavailable.");
                }
                else
                {
                    LastError = string.Empty;
                    Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                    Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Generator toggle failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestRefuelGenerator(NativeItemReference source)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("refuel generator"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var home = PluginServices.InventoryBridge.CaptureHomeInventory();
                var result = PluginServices.HideoutActions?.RefuelGenerator(home, source);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Refueling refused.");
                }
                else
                {
                    LastError = string.Empty;
                    var applied = !result.RequiresInventoryRefresh || ReapplyHomeAfterMutation(false);
                    Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                    Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
                    if (applied)
                        TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Refueling failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestPrepareEmergencyTreatment()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.HideoutActions?.PrepareEmergencyTreatment();
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Emergency treatment preparation refused.");
                }
                else
                {
                    LastError = string.Empty;
                    Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                    Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Emergency treatment failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestCookEssenceBatch()
        {
            var result = RunHomeAction(HideoutActionKind.CookEssenceBatch, "cook essence",
                (actions, home) => actions.CookEssenceBatch(home));
            if (result.Success)
            {
                Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
            }
        }

        public void RequestCookAllEssence()
        {
            var result = RunHomeAction(HideoutActionKind.CookAllEssence, "cook all essence",
                (actions, home) => actions.CookAllEssence(home));
            if (result.Success)
            {
                Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
            }
        }

        public void RequestUnlockPerk(string branchId, int rank)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.HideoutActions?.UnlockPerk(branchId, rank);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Perk unlock refused.");
                }
                else
                {
                    LastError = string.Empty;
                    ApplySkillSideEffects();
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Perk unlock failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestUnlockSkill(string skillId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.HideoutActions?.UnlockSkill(skillId);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Skill unlock refused.");
                }
                else
                {
                    LastError = string.Empty;
                    ApplySkillSideEffects();
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Skill unlock failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestPurgeSkills()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            try
            {
                var result = PluginServices.HideoutActions?.PurgeSkills();
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Purge refused.");
                }
                else
                {
                    LastError = string.Empty;
                    ApplySkillSideEffects();
                    TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Purge failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        private void ApplySkillSideEffects()
        {
            Guarded("stats.projection", () => PluginServices.Hideout?.ApplyHideoutStatsProjection());
            Guarded("fortifications.apply", () => PluginServices.Fortifications?.ApplyState(CurrentProfile));
            Guarded("projection.all", () => PluginServices.HideoutProjection?.RefreshAll(CurrentProfile));
            Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
        }

        public void RequestOpenSecurePouch()
        {
            if (SettlementRetryPending)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (Phase == SessionPhase.Hideout)
            {
                if (!_homeInventoryLive)
                {
                    ExplainHideoutRefusal();
                    return;
                }
                if (!CanOpenSecurePouchNow())
                    return;
                CommitBeforePanel();
                Guarded("pouch.sync", () => PluginServices.SecurePouch?.InitializeForHideout(CurrentProfile));
                LastError = string.Empty;
                Present(p => p.ShowSecurePouch());
                return;
            }
            if (Phase == SessionPhase.InRaid && PlayerPhase == PlayerPhase.Alive && _settlement == null)
            {
                if (PluginServices.Vaults != null && PluginServices.Vaults.IsUnlockChannelActive)
                {
                    SetError("Finish or cancel unlocking the vault first.");
                    return;
                }
                if (!CanOpenSecurePouchNow())
                    return;
                LastError = string.Empty;
                Present(p => p.ShowSecurePouch());
                return;
            }
            SetError("The secure case is not available right now.");
        }

        private bool CanOpenSecurePouchNow()
        {
            var player = Player.Instance;
            if (player == null || !player.alive || player.dying
                || (player.Inventory != null && player.Inventory.open)
                || player.openedItemInventory != null
                || player.crafting || player.repairingItem || player.upgradingItem)
            {
                SetError("Close your inventory first.");
                return false;
            }
            if (Phase == SessionPhase.InRaid && PluginServices.InventoryBridge != null
                && !PluginServices.InventoryBridge.IsInventoryStateStable(out var unstable))
            {
                SetError("The inventory is busy: " + unstable + ".");
                return false;
            }
            return true;
        }

        public void RequestHideoutPouchDeposit(NativeItemReference source)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("secure pouch deposit"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var result = PluginServices.SecurePouch?.HideoutDeposit(source);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Secure case deposit refused.");
                }
                else
                {
                    LastError = string.Empty;
                    ReapplyHomeAfterMutation(false);
                }
            }
            catch (Exception ex)
            {
                SetError("Secure case deposit failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestHideoutPouchWithdraw(int pouchSlotIndex)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive)
            {
                ExplainHideoutRefusal();
                return;
            }
            if (!SyncHideoutBeforeMutation("secure pouch withdrawal"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var result = PluginServices.SecurePouch?.HideoutWithdraw(pouchSlotIndex);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Message : "Secure case withdrawal refused.");
                }
                else
                {
                    LastError = string.Empty;
                    ReapplyHomeAfterMutation(false);
                }
            }
            catch (Exception ex)
            {
                SetError("Secure case withdrawal failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public void RequestStartSiege()
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
                RefreshOpenPanels();
                return;
            }
            var pending = CurrentProfile?.Hideout?.PendingSiege;
            if (pending == null)
            {
                SetError("No hostile force is approaching.");
                RefreshOpenPanels();
                return;
            }
            var openingAudit = CurrentOpeningAudit();
            if (openingAudit != null && !openingAudit.IsCompliant)
            {
                SetError("BASE INVALID: " + openingAudit.Summary + " " + Presentation.ModKeys.Tag(Presentation.ModKey.Build));
                TellPlayer(LastError);
                RefreshOpenPanels();
                return;
            }

            try
            {
                RequireSaveIsolation();
                var player = Player.Instance;
                if (player == null || !player.alive || player.dying)
                    throw new InvalidOperationException("The player is not ready.");
                if (PluginServices.SiegeDirector == null)
                    throw new InvalidOperationException("The siege director is not available.");

                Present(p => p.HideAllSessionOverlays());
                Guarded("close.stash", () =>
                {
                    if (player.openedItemInventory != null)
                        player.closeOpenedItemInventory();
                });
                Guarded("close.inv", () => player.closeInventory());
                Guarded("close.popups", () => player.closePopups());
                Guarded("close.construct", () => ConstructionMenu.Instance?.close());
                FinishFurnitureMoves();

                var bridge = PluginServices.InventoryBridge;
                if (!bridge.ResolveCursorHeldItem())
                    throw new InvalidOperationException("Put down the item you are holding first.");
                if (!bridge.IsInventoryStateStable(out var unstable))
                    throw new InvalidOperationException("Inventory is busy: " + unstable);

                var home = bridge.CaptureHomeInventory();
                SetPhase(SessionPhase.PreparingSiege);
                PluginServices.IsInSiege = true;
                PlayerPhase = PlayerPhase.Alive;
                _siegeSettlement = null;
                _pendingSiegeVictoryGen = null;
                _siegeActivationMirrorPending = false;
                LastError = string.Empty;

                PluginServices.CampaignStore.PrepareSiege(home, CurrentProfile.CampaignRevision);
                var activeSiege = CurrentProfile.ActiveSiege;
                if (activeSiege == null)
                    throw new InvalidOperationException("The campaign store returned no active siege.");

                // The siege ledger owns the carry loadout; the stash stays sealed.
                _homeInventoryLive = false;
                Guarded("fortifications.apply", () => PluginServices.Fortifications?.ApplyState(CurrentProfile));
                Guarded("traps.arm", () => PluginServices.Traps?.SetSiegeArmed(true));
                if (!PluginServices.SiegeDirector.StartSiege(SessionGenerationId, activeSiege, CurrentProfile, out var startErr))
                    throw new InvalidOperationException(string.IsNullOrEmpty(startErr) ? "Siege director refused to start." : startErr);

                Guarded("team.siege", () => PluginServices.Team?.BeginSiege());
                Guarded("activeSkills.siege", () => PluginServices.ActiveSkills?.ResetForOperation(CurrentProfile));

                PluginServices.CampaignStore.CommitSiegeActive(activeSiege.SiegeId, CurrentProfile.CampaignRevision);
                for (int attempt = 0; attempt < 2 && CurrentProfile?.ActiveSiege?.CheckpointMirrorPending == true; attempt++)
                {
                    try
                    {
                        PluginServices.CampaignStore.RetryPendingCheckpointMirror();
                    }
                    catch (Exception retryEx)
                    {
                        _diagnostics.LogWarning("[Coordinator] Immediate siege mirror retry " + (attempt + 1) + " failed: " + retryEx.Message);
                    }
                }
                if (CurrentProfile?.ActiveSiege?.CheckpointMirrorPending == true)
                {
                    _siegeActivationMirrorPending = true;
                    SettlementRetryPending = true;
                    Time.timeScale = 0f;
                    PendingSiegeSummary = BuildSiegeActivationMirrorReport(activeSiege);
                    SetError("SIEGE ACTIVATED ON DISK \u2014 BACKUP CHECKPOINT FAILED. CLICK RETRY.");
                    ShowSiegeRetryDebrief();
                    return;
                }
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Could not start siege: " + ex);
                if (CurrentProfile?.ActiveSiege?.Status >= SiegeLedgerStatus.Active)
                {
                    BeginSiegeSettlement(SiegeOutcomeKind.Defeat, "Siege aborted after activation: " + ex.Message);
                    return;
                }
                if (CurrentProfile?.ActiveSiege != null)
                {
                    BeginSiegeSettlement(SiegeOutcomeKind.Refunded, ex.Message);
                    return;
                }
                PluginServices.IsInSiege = false;
                Guarded("traps.disarm", () => PluginServices.Traps?.SetSiegeArmed(false));
                Guarded("cleanup.siege", () => PluginServices.SiegeDirector?.StopAndCleanup());
                if (Phase != SessionPhase.Hideout)
                    SetPhase(SessionPhase.Hideout);
                SetError("Could not start siege: " + ex.Message);
                RefreshOpenPanels();
                return;
            }

            CompleteEntryIntoSiegeAfterActivation();
        }

        private void CompleteEntryIntoSiegeAfterActivation()
        {
            var player = Player.Instance;
            if (player != null)
                player.invulnerable = false;
            Time.timeScale = 1f;
            ReleaseInput();
            SetPhase(SessionPhase.InSiege);
            ShowBanner("DEFEND THE HIDEOUT");
        }

        private static SiegeSummaryReport BuildSiegeActivationMirrorReport(ActiveSiegeLedger siege)
        {
            return new SiegeSummaryReport
            {
                SiegeId = siege != null ? siege.SiegeId : string.Empty,
                Kind = siege != null ? siege.Kind : SiegeKind.None,
                Outcome = SiegeOutcomeKind.None,
                ThreatTier = siege != null ? siege.ThreatTier : 1,
                Notes = "Backup checkpoint could not be synced after siege activation. Click Retry once the file lock clears."
            };
        }

        public void RequestAbandonActiveSiege(string reason)
        {
            if (Phase == SessionPhase.PreparingSiege)
            {
                if (_siegeActivationMirrorPending)
                {
                    _siegeActivationMirrorPending = false;
                    SettlementRetryPending = false;
                    PendingSiegeSummary = null;
                    Present(p => p.HideSiegeDebrief());
                    BeginSiegeSettlement(SiegeOutcomeKind.Defeat, reason);
                    return;
                }
                if (CurrentProfile?.ActiveSiege?.Status >= SiegeLedgerStatus.Active)
                {
                    BeginSiegeSettlement(SiegeOutcomeKind.Defeat, reason);
                    return;
                }
                BeginSiegeSettlement(SiegeOutcomeKind.Refunded, reason);
                return;
            }
            if (Phase != SessionPhase.InSiege)
                return;
            if (IsPlayerDyingOrDead())
            {
                NotifyPlayerDying(SessionGenerationId);
                return;
            }
            if (_pendingSiegeVictoryGen.HasValue)
            {
                ResolvePendingSiegeVictory();
                return;
            }
            BeginSiegeSettlement(SiegeOutcomeKind.Defeat, reason);
        }

        public void NotifySiegeVictory(long sessionGenerationId)
        {
            if (!IsSessionCurrent(sessionGenerationId) || Phase != SessionPhase.InSiege
                || _siegeSettlement != null || _pendingSiegeVictoryGen.HasValue)
                return;
            if (IsPlayerDyingOrDead())
            {
                NotifyPlayerDying(sessionGenerationId);
                return;
            }
            _pendingSiegeVictoryGen = sessionGenerationId;
        }

        public void RequestCheckpointSiege(List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, Dictionary<string, int> barricades = null, List<PersonFate> people = null, List<HideoutMessRecord> mess = null)
        {
            if (Phase != SessionPhase.InSiege || _siegeSettlement != null)
                return;
            var siege = CurrentProfile?.ActiveSiege;
            if (siege == null || siege.Status != SiegeLedgerStatus.Active)
                return;
            Guarded("siege.checkpoint", () =>
                PluginServices.CampaignStore.CheckpointSiege(
                    siege.SiegeId, fortifications, traps, fuelConsumed, survivalSeconds, enemiesDefeated,
                    CurrentProfile.CampaignRevision, barricades, people, mess));
        }

        public void RequestRepairFixture(string fixtureId)
        {
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
                RefreshOpenPanels();
                return;
            }
            if (!SyncHideoutBeforeMutation("repair fixture"))
            {
                RefreshOpenPanels();
                return;
            }
            try
            {
                var home = PluginServices.InventoryBridge.CaptureHomeInventory();
                var result = PluginServices.HideoutActions?.RepairFixture(home, fixtureId);
                if (result == null || !result.Success)
                {
                    SetError(result != null ? result.Feedback : "Fixture repair refused.");
                }
                else
                {
                    LastError = string.Empty;
                    var applied = !result.RequiresInventoryRefresh || ReapplyHomeAfterMutation(false);
                    Guarded("fortifications.apply", () => PluginServices.Fortifications?.ApplyState(CurrentProfile));
                    if (applied)
                        TellPlayer(result.Feedback);
                }
            }
            catch (Exception ex)
            {
                SetError("Fixture repair failed: " + ex.Message);
            }
            RefreshOpenPanels();
        }

        public HideoutActionResult RequestSawLogs(int logCount)
        {
            var result = RunHomeAction(HideoutActionKind.SawLogs, "saw logs", (actions, home) => actions.SawLogs(home, logCount));
            if (result.Success)
            {
                Guarded("saw.sound", () => AudioController.Play("saw_wood_01"));
                Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
                Guarded("bench.refresh", () => PluginServices.InventoryBridge?.RefreshCraftingAndRepairUi());
            }
            return result;
        }

        internal HideoutActionResult RequestFitWeaponPart(NativeItemReference weapon, string partId)
        {
            return RunHomeAction(HideoutActionKind.FitWeaponPart, "fit part", (actions, home) => actions.FitWeaponPart(home, weapon, partId));
        }

        internal HideoutActionResult RequestRemoveWeaponPart(NativeItemReference weapon, string slot)
        {
            return RunHomeAction(HideoutActionKind.RemoveWeaponPart, "remove part", (actions, home) => actions.RemoveWeaponPart(home, weapon, slot));
        }

        internal HideoutActionResult RequestCleanWeapon(NativeItemReference weapon)
        {
            return RunHomeAction(HideoutActionKind.CleanWeapon, "clean weapon", (actions, home) => actions.CleanWeapon(home, weapon));
        }

        internal HideoutActionResult RequestMakeWeaponPart(string partId)
        {
            var result = RunHomeAction(HideoutActionKind.MakeWeaponPart, "make part", (actions, home) => actions.MakeWeaponPart(home, partId));
            if (result.Success)
                Guarded("projection.gen", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(CurrentProfile));
            return result;
        }

        internal HideoutActionResult RequestStripWeapon(NativeItemReference weapon)
        {
            return RunHomeAction(HideoutActionKind.StripWeapon, "strip weapon", (actions, home) => actions.StripWeapon(home, weapon, UnityEngine.Random.value));
        }

        public HideoutActionResult RequestSortStash()
        {
            return RunHomeAction(HideoutActionKind.SortStash, "sort stash", (actions, home) => actions.SortStash(home));
        }

        public HideoutActionResult RequestSaveLoadoutPreset(int slot, string name)
        {
            return RunHomeAction(HideoutActionKind.SaveLoadoutPreset, "save loadout preset",
                (actions, home) => actions.SaveLoadoutPreset(home, slot, name));
        }

        public HideoutActionResult RequestEquipLoadoutPreset(int slot, bool allowPartial)
        {
            return RunHomeAction(HideoutActionKind.EquipLoadoutPreset, "equip loadout preset",
                (actions, home) => actions.EquipLoadoutPreset(home, slot, allowPartial));
        }

        public LoadoutEquipQuote QuoteEquipLoadoutPreset(int slot)
        {
            var profile = CurrentProfile;
            var actions = PluginServices.HideoutActions;
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege
                || profile == null || actions == null)
                return new LoadoutEquipQuote { RefusalReason = "Loadout presets are not available right now." };
            try
            {
                return actions.QuoteEquipPreset(profile, CaptureHomeOrLastSaved(profile), slot)
                       ?? new LoadoutEquipQuote { RefusalReason = "Kit unavailable." };
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Quoting loadout preset " + slot + " failed: " + ex);
                return new LoadoutEquipQuote { RefusalReason = "Kit check failed: " + ex.Message };
            }
        }

        /// <summary>The live inventory, or the last saved one while the live one is busy or unavailable.</summary>
        private static HomeInventorySnapshot CaptureHomeOrLastSaved(CampaignProfile profile)
        {
            try
            {
                string unstable;
                var bridge = PluginServices.InventoryBridge;
                if (bridge != null && bridge.IsInventoryStateStable(out unstable))
                    return bridge.CaptureHomeInventory() ?? profile.HomeInventory;
            }
            catch (Exception)
            {
                // The bridge refuses captures until a failed refresh is made up for.
            }
            return profile.HomeInventory;
        }

        /// <summary>Saves the live inventory, runs an action on it and shows the result. Never returns null.</summary>
        private HideoutActionResult RunHomeAction(
            HideoutActionKind kind, string actionName, Func<IHideoutActionService, HomeInventorySnapshot, HideoutActionResult> execute)
        {
            HideoutActionResult result = null;
            if (Phase != SessionPhase.Hideout || SettlementRetryPending || !_homeInventoryLive || PluginServices.IsInSiege)
            {
                ExplainHideoutRefusal();
            }
            else if (PluginServices.HideoutActions == null)
            {
                SetError("Cannot " + actionName + ": hideout actions are unavailable.");
            }
            else if (SyncHideoutBeforeMutation(actionName))
            {
                try
                {
                    result = execute(PluginServices.HideoutActions, PluginServices.InventoryBridge.CaptureHomeInventory());
                    if (result == null || !result.Success)
                    {
                        SetError(string.IsNullOrEmpty(result?.Feedback) ? "Cannot " + actionName + "." : result.Feedback);
                    }
                    else
                    {
                        LastError = string.Empty;
                        if (ReapplyHomeAfterMutation(false))
                            TellPlayer(result.Feedback);
                    }
                }
                catch (Exception ex)
                {
                    SetError("Cannot " + actionName + ": " + ex.Message);
                    result = null;
                }
            }
            RefreshOpenPanels();
            return result ?? HideoutActionResult.Fail(kind, LastError, CurrentProfile?.CampaignRevision ?? 0);
        }

        private void BeginSiegeSettlement(SiegeOutcomeKind outcome, string reason)
        {
            if (_siegeSettlement != null)
                return;

            var player = Player.Instance;
            if (player != null)
                player.invulnerable = true;
            Guarded("traps.disarm", () => PluginServices.Traps?.SetSiegeArmed(false));

            var director = PluginServices.SiegeDirector;
            int fuelConsumed = director != null ? director.FuelConsumed : 0;
            float survivalSeconds = director != null ? director.ElapsedSeconds : 0f;
            int enemiesDefeated = director != null ? director.EnemiesDefeated : 0;
            List<HideoutMessRecord> mess = (director as Hideout.HideoutSiegeDirector)?.SnapshotTraces();
            if (outcome == SiegeOutcomeKind.Victory)
                Guarded("siege.victory", () => director?.StopForVictory());
            else
                Guarded("siege.stop", () => director?.StopAndCleanup());

            List<HideoutFortificationRecord> fortifications = null;
            List<HideoutTrapRecord> traps = null;
            Guarded("fortifications.snapshot", () =>
            {
                var forts = PluginServices.Fortifications;
                fortifications = forts != null && forts.BoundFixtureCount > 0 ? forts.SnapshotCurrentState(CurrentProfile) : null;
            });
            Guarded("traps.snapshot", () => traps = PluginServices.Traps?.SnapshotCurrentState());
            Dictionary<string, int> barricades = null;
            Guarded("barricades.snapshot", () => barricades = PluginServices.Furniture?.SnapshotBarricades());
            List<PersonFate> people = null;
            Guarded("team.snapshot", () => people = PluginServices.Team?.SnapshotFates());
            Guarded("attackers.snapshot", () => people = (PluginServices.SiegeDirector as Hideout.HideoutSiegeDirector)?.WithCrew(people) ?? people);
            var activeSiege = CurrentProfile?.ActiveSiege;

            _siegeSettlement = new PendingSiegeSettlement
            {
                SiegeId = activeSiege != null ? activeSiege.SiegeId : string.Empty,
                Kind = activeSiege != null ? activeSiege.Kind : SiegeKind.None,
                ThreatTier = activeSiege != null ? activeSiege.ThreatTier : 1,
                Outcome = outcome,
                Fortifications = fortifications,
                Traps = traps,
                Barricades = barricades,
                People = people,
                Mess = mess,
                Health = RaidWorldUtil.HealthShareOf(player),
                FuelConsumed = fuelConsumed,
                SurvivalSeconds = survivalSeconds,
                EnemiesDefeated = enemiesDefeated,
                FailureReason = reason ?? string.Empty
            };

            SetPhase(SessionPhase.SettlingSiege);
            _diagnostics.LogInfo("[Coordinator] Settling siege " + _siegeSettlement.SiegeId + " as " + outcome + ".");

            Core.cantChangeForbidInputs = false;
            Core.forbidInputs = true;
            Guarded("menu.close", CloseNativePauseMenu);

            var settled = TryCompleteSiegeSettlement();
            Guarded("cleanup.activeSkills", () => PluginServices.ActiveSkills?.Cleanup());
            Guarded("cleanup.siege", () => director?.StopAndCleanup());
            PluginServices.IsInSiege = false;
            Present(p => p.HideSiegeHud());
            Time.timeScale = 0f;
            if (settled)
                ShowSettledSiegeDebrief();
        }

        private bool TryCompleteSiegeSettlement()
        {
            var pending = _siegeSettlement;
            try
            {
                var store = PluginServices.CampaignStore;
                if (pending.Outcome == SiegeOutcomeKind.Victory && pending.Survivors == null)
                {
                    if (!PluginServices.InventoryBridge.ResolveCursorHeldItem())
                        _diagnostics.LogWarning("[Coordinator] The held item has no free slot; capturing it from the cursor.");
                    pending.Survivors = PluginServices.InventoryBridge.CaptureRaidLoadout();
                    if (pending.Survivors == null)
                        throw new InvalidOperationException("The surviving loadout could not be captured.");
                }

                // A lost siege costs no gear either. If this fails, settlement falls back to the gear at the start.
                if (pending.Outcome == SiegeOutcomeKind.Defeat && pending.Survivors == null)
                {
                    Guarded("siege.defeat.loadout", () =>
                    {
                        PluginServices.InventoryBridge.ResolveCursorHeldItem();
                        pending.Survivors = PluginServices.InventoryBridge.CaptureRaidLoadout();
                    });
                }

                var siege = store.Current.ActiveSiege;
                if (siege != null && siege.SiegeId == pending.SiegeId && siege.Status < SiegeLedgerStatus.OutcomeCaptured)
                {
                    store.CaptureSiegeOutcome(new SiegeOutcomeCapture
                    {
                        SiegeId = pending.SiegeId,
                        Outcome = pending.Outcome,
                        SurvivingLoadout = pending.Survivors,
                        Fortifications = pending.Fortifications,
                        Traps = pending.Traps,
                        Barricades = pending.Barricades,
                        People = pending.People,
                        Mess = pending.Mess,
                        Health = pending.Health,
                        FuelConsumed = pending.FuelConsumed,
                        SurvivalSeconds = pending.SurvivalSeconds,
                        EnemiesDefeated = pending.EnemiesDefeated,
                        FailureReason = pending.FailureReason
                    }, store.Current.CampaignRevision);
                    if (store.Current?.ActiveSiege?.CheckpointMirrorPending == true)
                        Guarded("mirror.retry", () => store.RetryPendingCheckpointMirror());
                }
                pending.CapturedDurably = true;

                SiegeSummaryReport report;
                store.CommitSiegeSettlement(
                    pending.SiegeId, PluginServices.Catalog, store.Current.CampaignRevision, out report);
                Guarded("save.notice", NoteCampaignSaved);

                PendingSiegeSummary = report ?? BuildProvisionalSiegeReport(pending);
                SettlementRetryPending = false;
                if (pending.Outcome != SiegeOutcomeKind.Refunded)
                    LastError = string.Empty;
                SetPhase(SessionPhase.SiegeSummary);
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Siege settlement failed: " + ex);
                SetError((pending.CapturedDurably
                    ? "SIEGE OUTCOME CAPTURED \u2014 RETRY FINAL SETTLEMENT"
                    : "SIEGE OUTCOME NOT YET SAVED \u2014 DO NOT CLOSE GAME, CLICK RETRY") + " (" + ex.Message + ")");
                SettlementRetryPending = true;
                PendingSiegeSummary = BuildProvisionalSiegeReport(pending);
                SetPhase(SessionPhase.SiegeSummary);
                ShowSiegeRetryDebrief();
                return false;
            }
        }

        private void ShowSiegeRetryDebrief()
        {
            Present(p => p.ShowSiegeDebrief(PendingSiegeSummary, true, LastError));
        }

        private void ShowSettledSiegeDebrief()
        {
            var note = _siegeSettlement != null && _siegeSettlement.Outcome == SiegeOutcomeKind.Refunded
                ? "Siege cancelled and refunded: " + _siegeSettlement.FailureReason
                : string.Empty;
            Present(p => p.ShowSiegeDebrief(PendingSiegeSummary, false, note));
        }

        private static SiegeSummaryReport BuildProvisionalSiegeReport(PendingSiegeSettlement pending)
        {
            return new SiegeSummaryReport
            {
                SiegeId = pending.SiegeId,
                Kind = pending.Kind,
                Outcome = pending.Outcome,
                ThreatTier = pending.ThreatTier,
                SurvivalSeconds = pending.SurvivalSeconds,
                FuelConsumed = pending.FuelConsumed,
                EnemiesDefeated = pending.EnemiesDefeated,
                Notes = pending.FailureReason
            };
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
                    else if (kind == InteractionKind.HideoutStash)
                    {
                        if (!PluginServices.InventoryBridge.OpenHideoutStash())
                            TellPlayer("Stash could not open \u2014 inventory is busy or unsynced.");
                    }
                    else if (kind == InteractionKind.Trophy)
                    {
                        var trophy = PluginServices.Catalog?.Furniture?.Find(targetId);
                        TellPlayer(HideoutTrophyPolicy.BossName(PluginServices.Catalog, trophy) + " x" + HideoutTrophyPolicy.KillsFor(CurrentProfile, trophy));
                    }
                    else if (kind == InteractionKind.Barricade)
                        UseBarricade(targetId);
                    else if (kind == InteractionKind.QuartermasterHatch)
                        PluginServices.Presentation.ShowQuartermaster();
                    else if (kind == InteractionKind.HideoutGenerator)
                        RequestOpenGenerator();
                    else if (kind == InteractionKind.HideoutOven)
                        RequestOpenOven();
                    else if (kind == InteractionKind.HideoutSaw)
                        RequestOpenSaw();
                    else if (kind == InteractionKind.Stove)
                        RequestOpenKitchen(targetId);
                    else if (kind == InteractionKind.HideoutFieldRadio)
                    {
                        CommitBeforePanel();
                        Present(p => (p as RaidPresentationController)?.ShowRadio());
                    }
                    else if (kind == InteractionKind.HideoutWeaponBench)
                        RequestOpenWeaponBench();
                    else if (kind == InteractionKind.HideoutMedStation)
                        RequestOpenMedStation();
                    else if (kind == InteractionKind.HideoutSecureBox)
                        RequestOpenSecurePouch();
                    else if (kind == InteractionKind.Teammate)
                        RequestOpenTeam(targetId);
                    else if (kind == InteractionKind.Farm)
                        UseFarm(targetId);
                    else if (kind == InteractionKind.Bed)
                    {
                        if (HideoutBuildPolicy.IsPlayerBed(PluginServices.Catalog?.Furniture, CurrentProfile, targetId))
                            (PluginServices.Hideout as Hideout.HideoutController)?.TryRestOnBed(targetId);
                        else
                            RequestOpenTeam(Raid.TeamDirector.SleeperOf(CurrentProfile, targetId));
                    }
                    else if (kind == InteractionKind.Seat)
                        (PluginServices.Hideout as Hideout.HideoutController)?.TrySitOnSeat(targetId);
                }
                else if (Phase == SessionPhase.InRaid && PlayerPhase == PlayerPhase.Alive)
                {
                    if (kind == InteractionKind.ExtractionRadio || kind == InteractionKind.ShortcutExtract)
                        PluginServices.Extracts.TryStartExtraction(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.LastTransmissionCache)
                        PluginServices.LastTransmission.OnCacheInteracted(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.FieldStashCache)
                        PluginServices.FieldCaches?.OnCacheInteracted(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.WoundedOutsider)
                        (PluginServices.Encounters as EncounterDirector)?.OnOutsiderInteracted(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.Talk)
                        RequestTalk(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.BaseArmory)
                        (PluginServices.Encounters as EncounterDirector)?.OnArmoryInteracted(sessionGenerationId);
                    else if (kind == InteractionKind.BasePrisoner)
                        (PluginServices.Encounters as EncounterDirector)?.OnPrisonerInteracted(sessionGenerationId);
                    else if (kind == InteractionKind.Outpost)
                        (PluginServices.Encounters as EncounterDirector)?.OnOutpostInteracted(sessionGenerationId, targetId);
                    else if (kind == InteractionKind.BaseMerchant)
                        RequestBaseTrade();
                    else if (kind == InteractionKind.LockedVault)
                        PluginServices.Vaults?.OnVaultInteracted(sessionGenerationId, targetId);
                }
            });
        }

        private void RequestTalk(long sessionGenerationId, string targetId)
        {
            global::Character who = (PluginServices.Encounters as EncounterDirector)?.FindTalker(sessionGenerationId, targetId);
            if (who != null && _settlement == null)
                Present(p => (p as RaidPresentationController)?.ShowTalk(who));
        }

        /// <summary>With the merchant of the base the player stands in.</summary>
        private void RequestBaseTrade()
        {
            string refusal = (PluginServices.Encounters as EncounterDirector)?.BaseTradeRefusal();
            if (refusal != null || _settlement != null)
            {
                TellPlayer(refusal ?? "NO SIGNAL");
                return;
            }

            Present(p => (p as RaidPresentationController)?.ShowBaseTrade());
        }

        // ---------------------------------------------------------------- settlement

        private enum SettlementStep
        {
            None = 0,
            Commit = 1,
            Cleanup = 2,
            Debrief = 3
        }

        private SettlementStep _settlementStep;
        private bool _settlementRehearsed;

        private void BeginSettlement(RunOutcomeKind outcome, string extractPointName, string reason)
        {
            if (_settlement != null)
                return;

            Guarded("vault.cancel", () => PluginServices.Vaults?.CancelUnlockChannel("Raid ended"));
            var frozenPouch = _frozenPouch;
            Guarded("pouch.freeze", () =>
            {
                if (frozenPouch == null && PluginServices.SecurePouch != null)
                    frozenPouch = PluginServices.SecurePouch.FreezeForSettlement(SessionGenerationId);
            });
            _frozenPouch = frozenPouch;

            var run = CurrentProfile?.ActiveRun;
            var reachedNightfall = LightPhase == LightPhase.Night;
            var facts = CollectRaidFacts(reachedNightfall);
            facts.Health = RaidWorldUtil.HealthShareOf(Player.Instance);
            facts.ExtractionKind = outcome == RunOutcomeKind.Extracted
                ? (PluginServices.Extracts != null && PluginServices.Extracts.ActivePointKind == ExtractionPointKind.ConditionalShortcut
                    ? "shortcut"
                    : "radio")
                : string.Empty;

            _settlement = new PendingSettlement
            {
                RunId = run != null ? run.RunId : string.Empty,
                Outcome = outcome,
                SurvivalSeconds = PluginServices.RaidClock.ElapsedSeconds,
                ReachedNightfall = reachedNightfall,
                LootedLastTransmission = _lootedTransmissions.Count > 0,
                ExtractionPointName = extractPointName ?? string.Empty,
                FailureReason = reason ?? string.Empty,
                Facts = facts,
                FrozenPouch = frozenPouch
            };

            SetPhase(SessionPhase.SettlingRaid);
            _diagnostics.LogInfo("[Coordinator] Settling run " + _settlement.RunId + " as " + outcome + ".");

            // Forbidden inputs also make Player.getHit() ignore damage.
            Core.cantChangeForbidInputs = false;
            Core.forbidInputs = true;
            Guarded("menu.close", CloseNativePauseMenu);

            if (outcome == RunOutcomeKind.Extracted || outcome == RunOutcomeKind.KilledInAction)
            {
                // All of it at once would hold up the picture. What the raid brought is safe on disk first; the rest
                // follows in the next frames, and after a crash in between it is made up for on the next start.
                Time.timeScale = 0f;
                try
                {
                    CaptureSettlement(_settlement, PluginServices.CampaignStore);
                }
                catch (Exception ex)
                {
                    _diagnostics.LogWarning("[Coordinator] The outcome is not saved yet, trying again: " + ex.Message);
                }

                _settlementStep = SettlementStep.Commit;
                return;
            }

            var settled = TryCompleteSettlement();
            CleanupRaidServices();
            Time.timeScale = 0f;
            if (settled)
                ShowSettledDebrief();
        }

        /// <summary>One step per frame.</summary>
        private void ContinueSettlement()
        {
            var step = _settlementStep;
            _settlementStep = SettlementStep.None;
            if (_settlement == null)
                return;
            Time.timeScale = 0f;
            if (step == SettlementStep.Commit)
            {
                if (TryCompleteSettlement())
                    _settlementStep = SettlementStep.Cleanup;
                else
                    CleanupRaidServices();
                return;
            }

            if (step == SettlementStep.Cleanup)
            {
                CleanupRaidServices();
                _settlementStep = SettlementStep.Debrief;
                return;
            }

            ShowSettledDebrief();
        }

        /// <summary>
        /// The first settlement of a session takes long, most of it for code and pictures used for the first time.
        /// So one is worked out on a copy while the raid is loading, and thrown away.
        /// </summary>
        private void RehearseSettlement()
        {
            if (_settlementRehearsed)
                return;
            _settlementRehearsed = true;
            CampaignProfile copy = CurrentProfile.Clone();
            ActiveRunLedger run = copy.ActiveRun;
            run.CapturedOutcome = RunOutcomeKind.Extracted;
            run.CapturedInventory = run.DeployedLoadout;
            run.CapturedFacts = new CapturedRaidFacts { SectorId = run.SectorId };
            RaidSummaryReport report;
            RaidSettlementCalculator.Settle(copy, run.RunId, PluginServices.Catalog, out report);
            (PluginServices.Presentation as RaidPresentationController)?.RehearseDebrief(report);
            WarMap.Compile(typeof(RaidCoordinator));
            WarMap.Compile(typeof(EncounterDirector));
            WarMap.Compile(typeof(DarkwoodExtraction.Persistence.JsonCampaignStore));
            WarMap.Compile(PluginServices.InventoryBridge.GetType());
            WarMap.Compile(PluginServices.InputGate.GetType());
        }

        /// <summary>The live facts, completed with what only the coordinator tracks. The way out is not known yet.</summary>
        private CapturedRaidFacts CollectRaidFacts(bool reachedNightfall)
        {
            Guarded("team.report", () => PluginServices.Team?.ReportRaid());
            var facts = PluginServices.Encounters?.CapturedFacts?.Clone() ?? new CapturedRaidFacts();
            facts.SectorId = ActiveRaid != null ? ActiveRaid.SectorId : CurrentProfile?.ActiveRun?.SectorId ?? string.Empty;
            facts.NightfallReached |= reachedNightfall;
            facts.LastTransmissionIntercepted |= _lootedTransmissions.Count > 0;
            facts.TransmissionsLooted = _lootedTransmissions.Count;
            facts.VaultIdsUnlocked = new List<string>(_unlockedVaultIds);
            facts.VaultsUnlocked = _unlockedVaultIds.Count;
            facts.FieldCachesLooted = _lootedFieldCaches.Count;
            return facts;
        }

        public void RetryPendingSettlement()
        {
            if (_siegeActivationMirrorPending)
            {
                try
                {
                    PluginServices.CampaignStore.RetryPendingCheckpointMirror();
                    if (CurrentProfile?.ActiveSiege?.CheckpointMirrorPending == true)
                        throw new InvalidOperationException("The siege backup checkpoint is still pending.");
                    _siegeActivationMirrorPending = false;
                    SettlementRetryPending = false;
                    PendingSiegeSummary = null;
                    LastError = string.Empty;
                    Present(p => p.HideSiegeDebrief());
                    Time.timeScale = 1f;
                    RequireSaveIsolation();
                    CompleteEntryIntoSiegeAfterActivation();
                }
                catch (Exception ex)
                {
                    if (CurrentProfile?.ActiveSiege?.CheckpointMirrorPending != true)
                    {
                        _siegeActivationMirrorPending = false;
                        SettlementRetryPending = false;
                        PendingSiegeSummary = null;
                        Present(p => p.HideSiegeDebrief());
                        BeginSiegeSettlement(SiegeOutcomeKind.Defeat, "Could not enter siege after activation: " + ex.Message);
                        return;
                    }
                    SetError("SIEGE ACTIVATED ON DISK \u2014 BACKUP CHECKPOINT STILL FAILED (" + ex.Message + ").");
                    ShowSiegeRetryDebrief();
                }
                return;
            }
            if (_siegeSettlement != null)
            {
                if (!SettlementRetryPending)
                    return;
                if (TryCompleteSiegeSettlement())
                    ShowSettledSiegeDebrief();
                return;
            }
            if (_activationMirrorPending)
            {
                try
                {
                    PluginServices.CampaignStore.RetryPendingCheckpointMirror();
                    if (CurrentProfile?.ActiveRun?.CheckpointMirrorPending == true)
                        throw new InvalidOperationException("The backup checkpoint is still pending.");
                    _activationMirrorPending = false;
                    SettlementRetryPending = false;
                    PendingSummary = null;
                    LastError = string.Empty;
                    Present(p => p.HideDebrief());
                    Time.timeScale = 1f;
                    RequireSaveIsolation();
                    RequireDeployablePlayer();
                    CompleteEntryIntoRaidAfterActivation();
                }
                catch (Exception ex)
                {
                    if (CurrentProfile?.ActiveRun?.CheckpointMirrorPending != true)
                    {
                        // Mirror succeeded, but save isolation or player state failed afterward: abandon, never refund.
                        _activationMirrorPending = false;
                        SettlementRetryPending = false;
                        PendingSummary = null;
                        Present(p => p.HideDebrief());
                        BeginSettlement(RunOutcomeKind.Abandoned, string.Empty, "Could not enter raid after activation: " + ex.Message);
                        ReleaseDeploymentHold(false);
                        return;
                    }
                    SetError("RAID ACTIVATED ON DISK \u2014 BACKUP CHECKPOINT STILL FAILED (" + ex.Message + "). RETRY OR ABANDON.");
                    ShowRetryDebrief();
                }
                return;
            }
            if (!SettlementRetryPending || _settlement == null)
                return;
            if (TryCompleteSettlement())
                ShowSettledDebrief();
        }

        /// <summary>Puts on disk how the raid ended and what was brought out. Does nothing if that has happened already.</summary>
        private void CaptureSettlement(PendingSettlement pending, ICampaignStore store)
        {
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
                store.CaptureOutcome(new RunOutcomeCapture
                {
                    RunId = pending.RunId,
                    Outcome = pending.Outcome,
                    SurvivingInventory = pending.Survivors,
                    SecurePouch = pending.Outcome == RunOutcomeKind.Refunded ? null : pending.FrozenPouch,
                    Facts = pending.Facts,
                    SurvivalSeconds = pending.SurvivalSeconds,
                    ReachedNightfall = pending.ReachedNightfall,
                    LootedLastTransmission = pending.LootedLastTransmission,
                    ExtractionPointName = pending.ExtractionPointName,
                    FailureReason = pending.FailureReason
                }, store.Current.CampaignRevision);
                if (store.Current?.ActiveRun?.CheckpointMirrorPending == true)
                    Guarded("mirror.retry", () => store.RetryPendingCheckpointMirror());
            }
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
                CaptureSettlement(pending, store);
                pending.CapturedDurably = true;
                // Returns the original report if this run was already settled, and throws if it is unknown.
                RaidSummaryReport report;
                store.CommitSettlement(
                    pending.RunId, PluginServices.Catalog, store.Current.CampaignRevision, out report);
                // The player may leave right from the debrief.
                Guarded("save.notice", NoteCampaignSaved);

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
                ConditionId = ActiveCondition.ConditionId,
                ConditionDisplayName = ActiveCondition.DisplayName,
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
            if (_settlementStep != SettlementStep.None)
            {
                ContinueSettlement();
                return;
            }
            if (Phase != SessionPhase.Hideout && Phase != SessionPhase.InRaid && Phase != SessionPhase.InSiege)
                return;
            if (_stationToPlace != null)
            {
                var station = _stationToPlace;
                _stationToPlace = null;
                Present(p => (p as Presentation.RaidPresentationController)?.ShowBuild(station));
            }

            if (SceneManager.GetActiveScene().name == DarkwoodWorldSession.MainMenuScene)
            {
                // Something native left without us. An active ledger is recovered on the next entry.
                _diagnostics.LogWarning("[Coordinator] Main menu loaded during " + Phase + "; ending the session.");
                LastError = string.Empty;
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
                if (CurrentProfile != null && CurrentProfile.CampaignRevision != _notedRevision)
                    Guarded("save.notice", NoteCampaignSaved);
                Guarded("team.tick", () => PluginServices.Team?.Tick(Time.deltaTime));
                return;
            }

            if (Phase == SessionPhase.InSiege)
            {
                TickSiege();
                return;
            }

            if (_pendingEmergencyCureFollowup)
            {
                _pendingEmergencyCureFollowup = false;
                if (PlayerPhase == PlayerPhase.Alive && Player.Instance != null)
                    ApplyEmergencyCure(Player.Instance);
            }

            TickRaid();
        }

        private void TickSiege()
        {
            var gen = SessionGenerationId;
            var delta = Time.deltaTime;

            if (PlayerPhase == PlayerPhase.Alive && IsPlayerDyingOrDead())
                NotifyPlayerDying(gen);

            if (Phase == SessionPhase.InSiege && IsSessionCurrent(gen))
                Guarded("siege.tick", () => PluginServices.SiegeDirector?.Tick(gen, delta));
            if (Phase == SessionPhase.InSiege && IsSessionCurrent(gen))
                Guarded("team.tick", () => PluginServices.Team?.Tick(delta));
            if (Phase == SessionPhase.InSiege && IsSessionCurrent(gen))
            {
                var powered = PluginServices.SiegeDirector?.HudSnapshot?.GeneratorOn == true;
                Guarded("activeSkills.tick", () => PluginServices.ActiveSkills?.Tick(delta, CurrentProfile, false, true, powered));
            }

            if (PlayerPhase != PlayerPhase.Alive && Time.realtimeSinceStartup - _dyingSince >= DeathDelaySeconds)
            {
                NotifyPlayerDeathReadyToSettle(gen);
                return;
            }

            if (Phase == SessionPhase.InSiege && CurrentProfile?.ActiveSiege?.CheckpointMirrorPending == true
                && Time.realtimeSinceStartup >= _nextMirrorRetryAt)
            {
                _nextMirrorRetryAt = Time.realtimeSinceStartup + 5f;
                Guarded("mirror.retry", () => PluginServices.CampaignStore.RetryPendingCheckpointMirror());
            }

            if (Phase == SessionPhase.InSiege && IsSessionCurrent(gen) && Time.realtimeSinceStartup >= _nextHudAt)
            {
                _nextHudAt = Time.realtimeSinceStartup + HudIntervalSeconds;
                Guarded("siege.hud", () =>
                {
                    var snap = PluginServices.SiegeDirector?.HudSnapshot;
                    if (snap != null)
                        PluginServices.Presentation.UpdateSiegeHud(snap);
                });
            }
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
                    Guarded("treatment.poll", TryTriggerEmergencyTreatment);
                if (PlayerPhase == PlayerPhase.Alive)
                {
                    TickWhileInRaid(gen, "vault", () => PluginServices.Vaults?.Tick(gen, delta));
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

            if (Phase == SessionPhase.InRaid && CurrentProfile?.ActiveRun?.CheckpointMirrorPending == true
                && Time.realtimeSinceStartup >= _nextMirrorRetryAt)
            {
                _nextMirrorRetryAt = Time.realtimeSinceStartup + 5f;
                Guarded("mirror.retry", () => PluginServices.CampaignStore.RetryPendingCheckpointMirror());
            }

            TickWhileInRaid(gen, "encounters", () => PluginServices.Encounters?.Tick(gen, LightPhase, delta));
            TickWhileInRaid(gen, "team", () => PluginServices.Team?.Tick(delta));
            TickWhileInRaid(gen, "activeSkills", () => PluginServices.ActiveSkills?.Tick(delta, CurrentProfile, true, false, false));
            TickWhileInRaid(gen, "fieldCaches", () => PluginServices.FieldCaches?.Tick(gen, delta));
            TickWhileInRaid(gen, "threats", () => PluginServices.Threats.Tick(
                gen, LightPhase, PluginServices.RaidClock.ElapsedNightSeconds, delta));
            TickWhileInRaid(gen, "transmission", () => PluginServices.LastTransmission.Tick(
                gen, PluginServices.RaidClock.ElapsedSeconds, delta));
            TickWhileInRaid(gen, "atmosphere", () => _atmosphere.Tick(LightPhase, delta));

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
            var transmissions = PluginServices.LastTransmission.GetAllStates();
            var bannerLeft = Mathf.Max(0f, _bannerUntil - Time.realtimeSinceStartup);
            var banner = bannerLeft > 0f ? _bannerText : string.Empty;
            var announced = bannerLeft <= 0f ? transmissions.FirstOrDefault(t => t.BannerRemainingSeconds > 0f) : null;
            if (announced != null)
            {
                banner = announced.Message;
                bannerLeft = announced.BannerRemainingSeconds;
            }

            var toastLeft = Mathf.Max(0f, _contractToastUntil - Time.realtimeSinceStartup);
            var encounters = PluginServices.Encounters;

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
                ContractToastText = toastLeft > 0f ? _contractToastText : string.Empty,
                ContractToastRemainingSeconds = toastLeft,
                SessionKills = encounters?.CapturedFacts != null ? encounters.CapturedFacts.PlayerAttributedKills : 0,
                ShortcutAvailable = points.Any(p => p.Kind == ExtractionPointKind.ConditionalShortcut),
                HvtIntel = encounters?.HvtIntel ?? new HvtIntelState(),
                Vault = PluginServices.Vaults?.HudState ?? new VaultHudState(),
                EmergencyTreatmentReady = _emergencyTreatmentArmed,
                EmergencyTreatmentTriggered = _emergencyTreatmentTriggered,
                BoundaryDamageActive = (PluginServices.SectorContainment as DarkwoodExtraction.Plugin.Raid.BiomeRaidSector)?.IsBoundaryDamageActive ?? false,
                Extracts = points,
                LastTransmission = transmission,
                Transmissions = transmissions.ToList(),
                ActiveConditionName = ActiveCondition.ConditionId == RaidConditionService.ClearId ? string.Empty : ActiveCondition.DisplayName
            };
        }

        private void UpdateDaylightBanner(float remaining)
        {
            var before = _previousDaylight;
            _previousDaylight = remaining;
            if (Crossed(before, remaining, 0f))
                ShowBanner(NightfallBanner);
            else if (Crossed(before, remaining, ActiveRaid.FinalWarningSeconds))
                ShowBanner("ALMOST DARK");
            else if (Crossed(before, remaining, ActiveRaid.AmberWarningSeconds))
                ShowBanner("DUSK APPROACHING");
            else if (Crossed(before, remaining, ActiveRaid.TwilightWarningSeconds))
                ShowBanner("GETTING DARK");
        }

        private static bool Crossed(float before, float now, float threshold)
        {
            return before > threshold && now <= threshold;
        }

        internal const string NightfallBanner = "NIGHT BONUS ACTIVE, GET TO A RADIO";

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
                _diagnostics.LogWarning("[Coordinator] Main menu blocked: the result is not saved yet.");
                Guarded("menu.close", CloseNativePauseMenu);
                Time.timeScale = 0f;
                if (_siegeSettlement != null || _siegeActivationMirrorPending || Phase == SessionPhase.SiegeSummary)
                    ShowSiegeRetryDebrief();
                else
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
                case SessionPhase.InSiege:
                case SessionPhase.PreparingSiege:
                    RequestAbandonActiveSiege("Returned to main menu");
                    return false;
                case SessionPhase.PreparingDeployment:
                case SessionPhase.SettlingRaid:
                case SessionPhase.SettlingSiege:
                    return false;
                default:
                    if (!CommitBeforeLeavingHideout())
                        return false;
                    LastError = string.Empty; // the menu shows it as what went wrong
                    ResetToMainMenu();
                    return true;
            }
        }

        private bool CommitBeforeLeavingHideout()
        {
            if (Phase == SessionPhase.Hideout)
            {
                FinishFurnitureMoves();
                Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            }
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
            if (_pendingSiegeVictoryGen.HasValue)
                ResolvePendingSiegeVictory();
            if (Phase == SessionPhase.Hideout)
            {
                FinishFurnitureMoves();
                Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            }
            CommitHideoutInventoryIfStable();
            if (_activationMirrorPending || _siegeActivationMirrorPending)
                Guarded("mirror.retry", () => PluginServices.CampaignStore.RetryPendingCheckpointMirror());
            else if (_siegeSettlement != null && (SettlementRetryPending || Phase == SessionPhase.SettlingSiege))
                TryCompleteSiegeSettlement();
            else if (_settlement != null && (SettlementRetryPending || Phase == SessionPhase.SettlingRaid))
                TryCompleteSettlement();
        }

        private void ResetToMainMenu()
        {
            _homeInventoryLive = false;
            PluginServices.IsInSiege = false;
            Guarded("cleanup.siege", () => PluginServices.SiegeDirector?.StopAndCleanup());
            CancelWorldLoad();
            CleanupHideout();
            CleanupRaidServices();
            ResetRunState();
            PendingSummary = null;
            PendingSiegeSummary = null;
            NextGeneration();
            Present(p => p.HideAllSessionOverlays());
            PluginServices.SlotStore?.UnloadActiveSlot();
            PluginServices.InputGate?.ResetForSceneChange();
            PluginServices.ResetPerSceneReferences();
            Guarded("texts.restore", Darkwood.Inventory.ItemTextOverrides.Restore);
            Guarded("mushrooms.restore", Darkwood.Inventory.EdibleMushrooms.Restore);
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

        internal void TellPlayer(string text)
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
            Present(p => p.ShowDeployBriefing(CurrentProfile, ResolveSelectedRaid(),
                PluginServices.TradeService.CheckRecoveryEligibility()));
        }

        private RaidDefinition ResolveSelectedRaid()
        {
            var id = SelectedSectorId;
            return string.IsNullOrEmpty(id) ? null : PluginServices.Catalog?.FindRaid(id);
        }

        private static RaidDefinition FindExactRaid(string sectorId)
        {
            if (string.IsNullOrEmpty(sectorId))
                return null;
            var raids = PluginServices.Catalog?.Raids?.Raids;
            return raids?.FirstOrDefault(r =>
                r != null && string.Equals(r.SectorId, sectorId, StringComparison.OrdinalIgnoreCase)) ?? PluginServices.Catalog?.FindBase(sectorId);
        }

        private void EnsureContractsPersisted()
        {
            var profile = CurrentProfile;
            if (profile == null || profile.ActiveRun != null || PluginServices.Contracts == null)
                return;
            Guarded("contracts.populate", () =>
            {
                var probe = profile.Clone();
                PluginServices.Contracts.EnsureContractsPopulated(probe);
                var before = JsonConvert.SerializeObject(profile.Contracts?.ActiveContracts);
                var after = JsonConvert.SerializeObject(probe.Contracts?.ActiveContracts);
                if (before == after)
                    return;
                PluginServices.CampaignStore.ApplyProfileMutation(p =>
                {
                    PluginServices.Contracts.EnsureContractsPopulated(p);
                    return p;
                }, profile.CampaignRevision);
            });
        }

        /// <summary>Replaces whatever an earlier action left in LastError, because the panels show it.</summary>
        private void ExplainHideoutRefusal()
        {
            if (SettlementRetryPending)
                LastError = "Wait until the pending raid settles.";
            else if (Phase != SessionPhase.Hideout)
                LastError = "This is only available in the hideout.";
            else
                LastError = "Hideout inventory is not synced yet \u2014 open stash to refresh.";
        }

        /// <summary>Until an earlier failed refresh is made up for, the bridge refuses every capture.</summary>
        private static void RetryFailedHomeApply()
        {
            (PluginServices.InventoryBridge as DarkwoodExtraction.Plugin.Darkwood.Inventory.DarkwoodInventoryBridge)?.RetryFailedHomeApply();
        }

        private bool SyncHideoutBeforeMutation(string actionName)
        {
            Guarded("home.retry", RetryFailedHomeApply);
            Guarded("cursor", () => PluginServices.InventoryBridge.ResolveCursorHeldItem());
            string reason;
            if (TryCommitHideoutInventory(out reason))
                return true;
            SetError("Cannot " + actionName + ": " + reason);
            return false;
        }

        /// <summary>
        /// Shows the saved campaign in the live inventory. The save has already succeeded, so a failure here is
        /// reported as a refresh problem and never thrown; the bridge refuses captures until a later retry works.
        /// </summary>
        private bool ReapplyHomeAfterMutation(bool applyStats)
        {
            if (!TryShowCommittedHome("first attempt") && !TryShowCommittedHome("retry"))
            {
                SetError("Saved, but live inventory could not refresh \u2014 open stash to sync.");
                TellPlayer(LastError);
                return false;
            }
            if (applyStats)
                Guarded("stats projection", () => PluginServices.Hideout?.ApplyHideoutStatsProjection());
            return true;
        }

        private bool TryShowCommittedHome(string attempt)
        {
            try
            {
                var bridge = PluginServices.InventoryBridge;
                var profile = CurrentProfile;
                bridge.ApplyHomeInventory(profile.HomeInventory);
                _committedHome = JsonConvert.SerializeObject(bridge.CaptureHomeInventory());
                _committedHomeRevision = profile.CampaignRevision;
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Coordinator] Saved, but the hideout inventory could not be refreshed (" + attempt + "): " + ex);
                return false;
            }
        }

        private void RefreshOpenPanels()
        {
            Guarded("presentation.refresh", () =>
                (PluginServices.Presentation as RaidPresentationController)?.RefreshOpenPanels());
        }

        /// <summary>Toasts the contracts and quest steps that the raid so far completes, each once per raid.</summary>
        /// <param name="showProgress">Also reports a contract that moved but is not met yet, unless something was just met.</param>
        private void ToastCompletedContracts(ContractObjectiveKind kind, int delta, bool showProgress = false)
        {
            if (delta <= 0)
                return;
            Guarded("quests.toast", ToastCompletedQuestSteps);
            var contracts = CurrentProfile?.Contracts?.ActiveContracts;
            var catalog = PluginServices.Catalog;
            if (contracts == null || catalog == null)
                return;
            string progress = null;
            foreach (var entry in contracts)
            {
                if (entry == null || entry.Claimed || entry.Completed)
                    continue;
                var def = catalog.FindContract(entry.ContractId);
                if (def == null || def.Kind != kind)
                    continue;
                if (!string.IsNullOrEmpty(def.SectorId)
                    && (ActiveRaid == null || !string.Equals(def.SectorId, ActiveRaid.SectorId, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var target = Math.Max(1, entry.Target);
                if (entry.Progress + delta < target)
                {
                    progress = "CONTRACT: " + def.Title + " " + (entry.Progress + delta) + "/" + target;
                }
                else if (_toastedContracts.Add(entry.InstanceId))
                {
                    ToastCompletion("CONTRACT OBJECTIVE MET: " + def.Title);
                }
            }
            if (showProgress && _completionToastFrame != Time.frameCount)
                NotifyContractToast(progress);
        }

        private void ToastCompletedQuestSteps()
        {
            var profile = CurrentProfile;
            if (profile == null || PluginServices.Questlines == null)
                return;
            var facts = CollectRaidFacts(LightPhase == LightPhase.Night);
            var completed = PluginServices.Questlines.CheckNewlyCompletedSteps(profile, facts);
            if (completed == null)
                return;
            foreach (var step in completed)
            {
                if (!string.IsNullOrEmpty(step) && _toastedQuestSteps.Add(step))
                    ToastCompletion("QUEST OBJECTIVE MET: " + step);
            }
        }

        /// <summary>One event can complete several objectives; the later ones must not replace the first.</summary>
        private void ToastCompletion(string text)
        {
            bool sameFrame = _completionToastFrame == Time.frameCount && _contractToastText.Length > 0;
            _completionToastFrame = Time.frameCount;
            NotifyContractToast(sameFrame ? _contractToastText + "\n" + text : text);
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
            _settlementStep = SettlementStep.None;
            _pendingExtraction = null;
            _lootedTransmissions.Clear();
            _bannerText = string.Empty;
            _bannerUntil = 0f;
            _contractToastText = string.Empty;
            _contractToastUntil = 0f;
            _toastedContracts.Clear();
            _toastedQuestSteps.Clear();
            _completionToastFrame = -1;
            _unlockedVaultIds.Clear();
            _lootedFieldCaches.Clear();
            _frozenPouch = null;
            _nextMirrorRetryAt = 0f;
            _activationMirrorPending = false;
            _emergencyTreatmentArmed = false;
            _emergencyTreatmentTriggered = false;
            _pendingEmergencyCureFollowup = false;
            _siegeSettlement = null;
            _pendingSiegeVictoryGen = null;
            _siegeActivationMirrorPending = false;
            _previousDaylight = 0f;
            ActiveCondition = RaidConditionService.Find(RaidConditionService.ClearId);
            ActiveRaid = null;
            LightPhase = LightPhase.Day;
            ExtractionPhase = ExtractionPhase.Idle;
            PlayerPhase = PlayerPhase.Alive;
        }

        private void CleanupHideout()
        {
            Guarded("cleanup.team", () => PluginServices.Team?.Cleanup());
            Guarded("cleanup.hideout", () => PluginServices.Hideout?.Cleanup());
        }

        private void CleanupRaidServices()
        {
            Guarded("cleanup.activeSkills", () => PluginServices.ActiveSkills?.Cleanup());
            Guarded("cleanup.atmosphere", _atmosphere.Cleanup);
            Guarded("cleanup.clock", () => PluginServices.RaidClock?.Stop());
            Guarded("cleanup.extracts", () => PluginServices.Extracts?.Cleanup());
            Guarded("cleanup.transmission", () => PluginServices.LastTransmission?.Cleanup());
            Guarded("cleanup.fieldCaches", () => PluginServices.FieldCaches?.Cleanup());
            Guarded("cleanup.team", () => PluginServices.Team?.Cleanup());
            Guarded("cleanup.encounters", () => PluginServices.Encounters?.Cleanup());
            Guarded("cleanup.drops", () => PluginServices.Drops?.Cleanup());
            Guarded("cleanup.threats", () => PluginServices.Threats?.Cleanup());
            Guarded("cleanup.loot", () => PluginServices.LootService?.Cleanup());
            Guarded("cleanup.vault", () => PluginServices.Vaults?.Cleanup());
            Guarded("cleanup.pouch", () => PluginServices.SecurePouch?.Cleanup());
            Guarded("cleanup.reservations", () => PluginServices.Reservations?.Clear());
            Guarded("cleanup.compound", FactionCompound.Forget);
            Guarded("cleanup.sanitizer", () => PluginServices.SceneSanitizer?.Cleanup());
            Guarded("cleanup.sector", () => PluginServices.SectorContainment?.Cleanup());
            Guarded("cleanup.worldLayout", () => PluginServices.WorldLayout?.Cleanup());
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
