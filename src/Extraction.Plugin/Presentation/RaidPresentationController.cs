using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UButton = UnityEngine.UI.Button;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Owns the persistent overlay canvases and the single modal lease they share.</summary>
    public sealed class RaidPresentationController : IRaidPresentation
    {
        /// <summary>
        /// LB + D-pad Up chord, intercepted before InputScript.getDpadControls so it never scrolls the hotbar.
        /// Plain D-pad Up/Down continues to scroll the hotbar, and LB + D-pad inside native menus stays native.
        /// </summary>
        private const string SecureCasePadAction = "Dpad Vertical";
        internal const string SecureCasePadLabel = "LB+UP";
        internal static RaidPresentationController Current { get; private set; }

        private readonly IRaidCoordinator _coordinator;
        private readonly IInputGate _inputGate;
        private readonly IDiagnosticsService _diagnostics;

        private GameObject _root;
        private GameObject _backdrop;
        private Transform _modalCanvas;
        private GameObject _hideoutChrome;
        private UButton _deployButton;
        private UButton _buildButton;
        private UButton _teamButton;
        private bool _buildButtonPad;
        private int _keysVersion;
        private string _deployButtonLabel;
        private bool _deployButtonSiege;
        private RaidHudOverlay _hud;
        private ExtractionMainMenuOverlay _mainMenu;
        private DeployBriefingPanel _deploy;
        private QuartermasterPanel _quartermaster;
        private SecurePouchPanel _pouch;
        private SessionPhase _pouchPhase;
        private int _pouchClosedFrame = -1;
        private bool _dpadUpWasHeld;
        private GeneratorPanel _generator;
        private OvenPerkPanel _oven;
        private SawPanel _saw;
        private RadioPanel _radio;
        private BaseTradePanel _trade;
        private TalkPanel _talk;
        private KitchenPanel _kitchen;
        private TeamPanel _team;
        private SquadHud _squad;
        private SquadKeys _squadKeys;
        private CleanHud _clean;
        private SquadMarks _marks;
        private readonly HideoutBuilder _builder = new HideoutBuilder(new HideoutBuildMode());
        private BuilderBar _builderBar;
        private RaidDebriefPanel _debrief;
        private EmergencyDebrief _emergencyDebrief;
        private bool _emergencyIsSiege;
        private IDisposable _lease;
        private SessionPhase _lastPhase;
        private bool _quitting;

        /// <remarks>
        /// The trade, inventory and catalog services are required up front so a broken composition
        /// fails at startup; the panels read them from <see cref="PluginServices"/> on each click.
        /// </remarks>
        public RaidPresentationController(
            IRaidCoordinator coordinator,
            ITradeService tradeService,
            IInventoryBridge inventoryBridge,
            IInputGate inputGate,
            ContentCatalog catalog,
            IDiagnosticsService diagnostics)
        {
            if (tradeService == null)
                throw new ArgumentNullException(nameof(tradeService));
            if (inventoryBridge == null)
                throw new ArgumentNullException(nameof(inventoryBridge));
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));
            _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
            _inputGate = inputGate ?? throw new ArgumentNullException(nameof(inputGate));
            _diagnostics = diagnostics;
            Current = this;
        }

        private bool AnyModalVisible
        {
            get { return HideoutModalVisible || _debrief.IsVisible; }
        }

        private bool HideoutModalVisible
        {
            get
            {
                return _deploy.IsVisible || _quartermaster.IsVisible || _pouch.IsVisible
                    || _generator.IsVisible || _oven.IsVisible || _saw.IsVisible || _kitchen.IsVisible || _team.IsVisible || _radio.IsVisible || _trade.IsVisible || _talk.IsVisible;
            }
        }

        /// <summary>The only surface that leaves the raid running around the player.</summary>
        private bool PouchOpenInRaid
        {
            get { return _pouch.IsVisible && _pouchPhase == SessionPhase.InRaid; }
        }

        public void ShowMainMenuOverlay(bool saveIsolationOk, string statusNote)
        {
            if (Build())
                _mainMenu.Show(saveIsolationOk, statusNote);
        }

        public void HideMainMenuOverlay()
        {
            if (_root != null)
                _mainMenu.Hide();
        }

        public void ShowDeployBriefing(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            if (IsSiegeLocked() || !Build())
                return;
            _quartermaster.Hide();
            _pouch.Hide();
            _generator.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
            ShowModal("DeployBriefing", () =>
            {
                _deploy.Show(profile, raid, recovery);
                SelectForPad(_deploy.FirstSelected);
            }, _deploy.Hide);
        }

        public void HideDeployBriefing()
        {
            if (_root == null)
                return;
            _deploy.Hide();
            SyncModal();
        }

        public void ShowQuartermaster()
        {
            ShowQuartermaster(QuartermasterPanel.Tab.Buy);
        }

        internal void ShowQuartermaster(QuartermasterPanel.Tab initialTab)
        {
            if (IsSiegeLocked() || !Build())
                return;
            _deploy.Hide();
            _pouch.Hide();
            _generator.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
            ShowModal("Quartermaster", () =>
            {
                _quartermaster.Show(initialTab);
                SelectForPad(_quartermaster.FirstSelected);
            }, _quartermaster.Hide);
        }

        public void HideQuartermaster()
        {
            if (_root == null)
                return;
            _quartermaster.Hide();
            SyncModal();
        }

        public void ShowSecurePouch()
        {
            var phase = _coordinator.Phase;
            if (IsSiegeLocked() || (phase != SessionPhase.Hideout && phase != SessionPhase.InRaid) || !Build() || _debrief.IsVisible)
                return;
            if (_pouch.IsVisible && _pouchPhase == phase)
            {
                _pouch.RefreshIfOpen();
                return;
            }
            _deploy.Hide();
            _quartermaster.Hide();
            _generator.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
            _pouchPhase = phase;
            bool inRaid = phase == SessionPhase.InRaid;
            ShowModal("SecurePouch", () =>
            {
                _pouch.Show(inRaid);
                SelectForPad(_pouch.FirstSelected);
            }, _pouch.Hide, inRaid ? ModalInputPolicy.CombatVulnerable : ModalInputPolicy.Exclusive);
        }

        public void HideSecurePouch()
        {
            if (_root == null)
                return;
            if (_pouch.IsVisible)
                _pouchClosedFrame = Time.frameCount;
            _pouch.Hide();
            SyncModal();
        }

        public void ShowGenerator()
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            _deploy.Hide();
            _quartermaster.Hide();
            _pouch.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
            ShowModal("Generator", () =>
            {
                _generator.Show();
                SelectForPad(_generator.FirstSelected);
            }, _generator.Hide);
        }

        public void HideGenerator()
        {
            if (_root == null)
                return;
            _generator.Hide();
            SyncModal();
        }

        public void ShowOven()
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            _deploy.Hide();
            _quartermaster.Hide();
            _pouch.Hide();
            _generator.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
            ShowModal("Oven", () =>
            {
                _oven.Show();
                SelectForPad(_oven.FirstSelected);
            }, _oven.Hide);
        }

        public void HideOven()
        {
            if (_root == null)
                return;
            _oven.Hide();
            SyncModal();
        }

        public void ShowSaw(CampaignProfile profile)
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            _deploy.Hide();
            _quartermaster.Hide();
            _pouch.Hide();
            _generator.Hide();
            _oven.Hide();
            _kitchen.Hide();
            CloseBuilder();
            ShowModal("Saw", () =>
            {
                _saw.Show(profile);
                SelectForPad(_saw.FirstSelected);
            }, _saw.Hide);
        }

        public void HideSaw()
        {
            if (_root == null)
                return;
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            SyncModal();
        }

        internal void ShowRadio()
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            _deploy.Hide();
            _quartermaster.Hide();
            _pouch.Hide();
            _generator.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            CloseBuilder();
            ShowModal("Radio", () =>
            {
                _radio.Show();
                SelectForPad(_radio.FirstSelected);
            }, _radio.Hide);
        }

        internal void ShowBaseTrade()
        {
            if (_coordinator.Phase != SessionPhase.InRaid || _coordinator.PlayerPhase != PlayerPhase.Alive || !Build() || _debrief.IsVisible)
                return;
            _pouch.Hide();
            ShowModal("BaseTrade", () =>
            {
                _trade.Show();
                SelectForPad(_trade.FirstSelected);
            }, _trade.Hide);
        }

        internal void ShowTalk(global::Character who)
        {
            if (_coordinator.Phase != SessionPhase.InRaid || _coordinator.PlayerPhase != PlayerPhase.Alive || !Build() || _debrief.IsVisible)
                return;
            _pouch.Hide();
            ShowModal("Talk", () =>
            {
                _talk.Show(who);
                SelectForPad(_talk.FirstSelected);
            }, _talk.Hide);
        }

        internal void HideTalk()
        {
            if (_root == null)
                return;
            _talk.Hide();
            SyncModal();
        }

        internal void HideBaseTrade()
        {
            if (_root == null)
                return;
            _trade.Hide();
            SyncModal();
        }

        internal void HideRadio()
        {
            if (_root == null)
                return;
            _radio.Hide();
            SyncModal();
        }

        internal void ShowKitchen(string stoveId)
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            HideHideoutModals();
            CloseBuilder();
            ShowModal("Kitchen", () =>
            {
                _kitchen.Show(stoveId);
                SelectForPad(_kitchen.FirstSelected);
            }, _kitchen.Hide);
        }

        private void HideKitchen()
        {
            if (_root == null)
                return;
            _kitchen.Hide();
            SyncModal();
        }

        internal void ShowTeam(string personId)
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            HideHideoutModals();
            CloseBuilder();
            ShowModal("Team", () =>
            {
                _team.Show(personId);
                SelectForPad(_team.FirstSelected);
            }, _team.Hide);
        }

        private void OpenTeamFromHud()
        {
            (_coordinator as RaidCoordinator)?.RequestOpenTeam();
        }

        private void HideTeam()
        {
            _team.Hide();
            _radio.Hide();
            SyncModal();
        }

        /// <param name="first">The furniture to place at once, or null.</param>
        public void ShowBuild(string first = null)
        {
            if (IsSiegeLocked() || _coordinator.Phase != SessionPhase.Hideout || !Build() || _debrief.IsVisible)
                return;
            HideHideoutModals();
            SyncModal();
            if (PluginServices.Furniture == null || !PluginServices.Furniture.CanBuild || PluginServices.StructureView == null || !PluginServices.StructureView.IsActive)
            {
                _diagnostics?.LogWarning("[Presentation] Building is not available in this hideout");
                return;
            }
            try
            {
                SovietUiStyle.EnsureEventSystem();
                _builder.Enter(first);
                _builderBar.Show(_builder.IsActive);
            }
            catch (Exception ex)
            {
                CloseBuilder();
                _diagnostics?.LogError("[Presentation] Opening the builder failed: " + ex);
            }
        }

        public void HideBuild()
        {
            CloseBuilder();
        }

        private void CloseBuilder()
        {
            try
            {
                _builder.Exit();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Closing the builder failed: " + ex);
            }
            _builderBar?.Show(false);
        }

        private void TickBuilder(SessionPhase phase)
        {
            if (!_builder.IsActive)
                return;
            try
            {
                if (phase != SessionPhase.Hideout || IsSiegeLocked() || AnyModalVisible || Core.mainMenu || Core.loadingGame || !CanUseHideoutDeploy())
                    CloseBuilder();
                else
                    _builder.Tick(BuilderInput.OverUi);
                if (_builder.IsActive)
                    _builderBar.Tick();
                else
                    _builderBar.Show(false);
            }
            catch (Exception ex)
            {
                CloseBuilder();
                _diagnostics?.LogError("[Presentation] The builder failed: " + ex);
            }
        }

        /// <summary>
        /// Redraws whichever hideout panel is open after the campaign changed (upgrade, call-in, contract,
        /// overflow). Does nothing when none is open, never touches the modal lease and never throws.
        /// </summary>
        public void RefreshOpenPanels()
        {
            if (_root == null)
                return;
            try
            {
                _quartermaster.RefreshIfOpen();
                _deploy.RefreshIfOpen();
                _pouch.RefreshIfOpen();
                _generator.RefreshIfOpen();
                _oven.RefreshIfOpen();
                _saw.RefreshIfOpen();
                _radio.RefreshIfOpen();
                _kitchen.RefreshIfOpen();
                _team.RefreshIfOpen();
                _builderBar.Refresh();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Refreshing the open panel failed: " + ex);
            }
        }

        public void UpdateRaidHud(RaidHudSnapshot snapshot)
        {
            WarMap.Snapshot = snapshot;
            if (Build())
                _hud.Update(snapshot);
        }

        public void HideRaidHud()
        {
            if (_root != null)
                _hud.Hide();
        }

        public void ShowDebrief(RaidSummaryReport summary, bool retryRequired, string errorMessage)
        {
            if (TryShowDebrief("Debrief", () => _debrief.Show(summary, retryRequired, errorMessage)))
                return;
            _emergencyIsSiege = false;
            _emergencyDebrief = EmergencyDebrief.Show(_inputGate, _diagnostics, summary, retryRequired, errorMessage);
        }

        /// <summary>
        /// False when the debrief could not be shown. Nothing else leads out of a summary phase, so the caller then
        /// has to put up the emergency debrief: the player always gets some button.
        /// </summary>
        private bool TryShowDebrief(string owner, Action show)
        {
            CloseEmergencyDebrief();
            bool shown = false;
            try
            {
                if (Build())
                {
                    HideHideoutModals();
                    _hud.Hide();
                    _hud.HideSiege();
                    shown = ShowModal(owner, () =>
                    {
                        show();
                        SelectForPad(_debrief.FirstSelected);
                    }, _debrief.Hide);
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] " + owner + " failed: " + ex);
            }
            if (shown || _quitting)
                return true;
            _diagnostics?.LogWarning("[Presentation] Using the emergency debrief.");
            return false;
        }

        public void HideDebrief()
        {
            CloseEmergencyDebrief();
            if (_root == null)
                return;
            _debrief.Hide();
            SyncModal();
        }

        public void UpdateSiegeHud(SiegeHudSnapshot snapshot)
        {
            // An update that arrives after the siege ended must not bring the readout back.
            if (_coordinator.Phase != SessionPhase.InSiege)
                HideSiegeHud();
            else if (Build())
                _hud.UpdateSiege(snapshot);
        }

        public void HideSiegeHud()
        {
            if (_root != null)
                _hud.HideSiege();
        }

        public void ShowSiegeDebrief(SiegeSummaryReport summary, bool retryRequired, string errorMessage)
        {
            if (TryShowDebrief("SiegeDebrief", () => _debrief.ShowSiege(summary, retryRequired, errorMessage)))
                return;
            _emergencyIsSiege = true;
            _emergencyDebrief = EmergencyDebrief.Show(_inputGate, _diagnostics, DescribeSiege(summary), retryRequired, errorMessage);
        }

        public void HideSiegeDebrief()
        {
            if (_emergencyIsSiege)
                CloseEmergencyDebrief();
            if (_root == null)
                return;
            _debrief.HideSiege();
            SyncModal();
        }

        /// <summary>The emergency debrief prints only the outcome and the place, so the siege is worded into those.</summary>
        private static RaidSummaryReport DescribeSiege(SiegeSummaryReport summary)
        {
            var outcome = summary != null ? summary.Outcome : SiegeOutcomeKind.None;
            return new RaidSummaryReport
            {
                Outcome = outcome == SiegeOutcomeKind.Victory ? RunOutcomeKind.Extracted
                    : outcome == SiegeOutcomeKind.Defeat ? RunOutcomeKind.KilledInAction
                    : outcome == SiegeOutcomeKind.Refunded ? RunOutcomeKind.Refunded
                    : RunOutcomeKind.None,
                SectorDisplayName = "HIDEOUT (" + SiegeText.Outcome(outcome) + ")"
            };
        }

        /// <summary>
        /// The stash and the stations stay shut from the start of a siege until its summary is answered: anything
        /// moved in between would be missing from the siege ledger or be paid out twice.
        /// </summary>
        private bool IsSiegeLocked()
        {
            var phase = _coordinator.Phase;
            return PluginServices.IsInSiege || (phase >= SessionPhase.PreparingSiege && phase <= SessionPhase.SiegeSummary);
        }

        private void HideHideoutModals()
        {
            if (_pouch.IsVisible)
                _pouchClosedFrame = Time.frameCount;
            _deploy.Hide();
            _quartermaster.Hide();
            _pouch.Hide();
            _generator.Hide();
            _oven.Hide();
            _saw.Hide();
            _kitchen.Hide();
            _team.Hide();
            _radio.Hide();
            CloseBuilder();
        }

        public void SetInteractionPrompt(string text)
        {
            if (string.IsNullOrEmpty(text) && _root == null)
                return;
            if (Build())
                _hud.SetPrompt(text);
        }

        public void HideAllSessionOverlays()
        {
            CloseEmergencyDebrief();
            if (_root == null)
                return;
            HideHideoutModals();
            _debrief.Hide();
            _hud.Hide();
            _hud.HideSiege();
            _hud.SetPrompt(null);
            SetHideoutChromeVisible(false);
            SyncModal();
        }

        // ---- plumbing --------------------------------------------------------------------

        private bool Build()
        {
            if (_root != null)
                return true;
            if (_quitting)
                return false;

            GameObject root = null;
            try
            {
                root = new GameObject("DWX_Presentation");
                UObject.DontDestroyOnLoad(root);

                var hudCanvas = SovietUiStyle.CreateCanvas("Hud", root.transform, 4800, false);
                _hud = new RaidHudOverlay(hudCanvas.transform);
                _marks = new SquadMarks(hudCanvas.transform);
                _squad = new SquadHud(hudCanvas.transform);
                _squadKeys = new SquadKeys(new CommandWheel(hudCanvas.transform));
                _clean = new CleanHud(hudCanvas.transform);
                var chromeCanvas = SovietUiStyle.CreateCanvas("HideoutChrome", root.transform, 4850, true);
                _hideoutChrome = chromeCanvas.gameObject;
                _deployButton = SovietUiStyle.CreateButton("HideoutDeploy", chromeCanvas.transform, "DEPLOY  " + ModKeys.Tag(ModKey.Deploy), 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OpenDeployBriefingFromHud);
                SovietUiStyle.Anchor((RectTransform)_deployButton.transform, new Vector2(1f, 1f), new Vector2(-20f, -18f), new Vector2(210f, 42f));
                _deployButton.gameObject.AddComponent<HideoutChromeHover>();
                _buildButton = SovietUiStyle.CreateButton("HideoutBuild", chromeCanvas.transform, "BUILD  " + ModKeys.Tag(ModKey.Build), 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OpenBuildFromHud);
                SovietUiStyle.Anchor((RectTransform)_buildButton.transform, new Vector2(1f, 1f), new Vector2(-20f, -66f), new Vector2(210f, 36f));
                _buildButton.gameObject.AddComponent<HideoutChromeHover>();
                var teamButton = _teamButton = SovietUiStyle.CreateButton("HideoutTeam", chromeCanvas.transform, "TEAM  " + ModKeys.Tag(ModKey.Team), 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OpenTeamFromHud);
                SovietUiStyle.Anchor((RectTransform)teamButton.transform, new Vector2(1f, 1f), new Vector2(-20f, -108f), new Vector2(210f, 36f));
                teamButton.gameObject.AddComponent<HideoutChromeHover>();
                _deployButtonLabel = "DEPLOY  " + ModKeys.Tag(ModKey.Deploy);
                _deployButtonSiege = false;
                _hideoutChrome.SetActive(false);
                var menuCanvas = SovietUiStyle.CreateCanvas("MainMenu", root.transform, 4950, true);
                _mainMenu = new ExtractionMainMenuOverlay(menuCanvas.transform);

                _modalCanvas = SovietUiStyle.CreateCanvas("Modal", root.transform, 5000, true).transform;
                var backdrop = SovietUiStyle.CreatePanel("Backdrop", _modalCanvas, new Color(0f, 0f, 0f, 0.78f), true);
                SovietUiStyle.Stretch(backdrop.rectTransform, 0f, 0f, 0f, 0f);
                _backdrop = backdrop.gameObject;
                _backdrop.SetActive(false);
                _deploy = new DeployBriefingPanel(_modalCanvas, HideDeployBriefing);
                _quartermaster = new QuartermasterPanel(_modalCanvas, HideQuartermaster);
                _pouch = new SecurePouchPanel(_modalCanvas, HideSecurePouch);
                _generator = new GeneratorPanel(_modalCanvas, HideGenerator);
                _oven = new OvenPerkPanel(_modalCanvas, HideOven);
                _saw = new SawPanel(_modalCanvas, HideSaw);
                _kitchen = new KitchenPanel(_modalCanvas, HideKitchen);
                _team = new TeamPanel(_modalCanvas, HideTeam);
                _radio = new RadioPanel(_modalCanvas, HideRadio);
                _trade = new BaseTradePanel(_modalCanvas, HideBaseTrade);
                _talk = new TalkPanel(_modalCanvas, HideTalk);
                _builderBar = new BuilderBar(SovietUiStyle.CreateCanvas("Builder", root.transform, 4840, true).transform, _builder, HideBuild);
                _debrief = new RaidDebriefPanel(_modalCanvas);

                root.AddComponent<PresentationDriver>().Owner = this;
                _root = root;
                return true;
            }
            catch (Exception ex)
            {
                if (root != null)
                    UObject.Destroy(root);
                _diagnostics?.LogError("[Presentation] Building the overlay failed: " + ex);
                return false;
            }
        }

        private void CloseEmergencyDebrief()
        {
            if (_emergencyDebrief != null)
                _emergencyDebrief.Close();
            _emergencyDebrief = null;
            _emergencyIsSiege = false;
        }

        /// <summary>
        /// Opens a surface together with its input lease, or neither: a failure hides the surface
        /// and gives input back to the game.
        /// </summary>
        private bool ShowModal(string owner, Action show, Action hide, ModalInputPolicy policy = ModalInputPolicy.Exclusive)
        {
            try
            {
                // Lease first: it returns any item held on the cursor before the kit is on screen.
                OpenModal(owner, policy);
                show();
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Showing " + owner + " failed: " + ex);
                try
                {
                    hide();
                }
                catch (Exception hideError)
                {
                    _diagnostics?.LogError("[Presentation] Hiding " + owner + " failed: " + hideError.Message);
                }
                var lease = _lease;
                _lease = null;
                lease?.Dispose();
                return false;
            }
            finally
            {
                SyncModal();
            }
        }

        private void OpenModal(string owner, ModalInputPolicy policy)
        {
            SovietUiStyle.EnsureEventSystem();
            // Each surface names itself as owner; overlap keeps the native lock continuous.
            var previous = _lease;
            _lease = _inputGate.AcquireModalLease(owner, policy);
            previous?.Dispose();
        }

        private void SyncModal()
        {
            bool visible = AnyModalVisible;
            bool dimmed = visible && !PouchOpenInRaid;
            if (_backdrop.activeSelf != dimmed)
                _backdrop.SetActive(dimmed);
            if (visible)
                return;
            _lease?.Dispose();
            _lease = null;
        }

        private static void SelectForPad(GameObject target)
        {
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(UiInput.ControllerMode ? target : null);
        }

        internal void Tick()
        {
            var phase = _coordinator.Phase;
            if (phase != _lastPhase)
            {
                _lastPhase = phase;
                OnPhaseChanged(phase);
            }

            // The siege flag may be raised before the phase changes.
            if (HideoutModalVisible && IsSiegeLocked())
            {
                HideHideoutModals();
                SyncModal();
            }
            if (_trade.IsVisible && (phase != SessionPhase.InRaid || _coordinator.PlayerPhase != PlayerPhase.Alive))
                HideBaseTrade();
            if (_talk.IsVisible && (phase != SessionPhase.InRaid || _coordinator.PlayerPhase != PlayerPhase.Alive))
                HideTalk();
            _talk.Tick();
            if (_pouch.IsVisible && (phase != _pouchPhase || (PouchOpenInRaid && _coordinator.PlayerPhase != PlayerPhase.Alive)))
                HideSecurePouch();
            var placing = _builder.IsActive;
            PadChords.Tick();
            TickBuilder(phase);
            if (phase == SessionPhase.Hideout && (ModKeys.Down(ModKey.Build) || !placing && PadChords.Right))
            {
                if (placing)
                    CloseBuilder();
                else if (!AnyModalVisible && !IsSiegeLocked() && !_inputGate.IsModalActive && !Core.mainMenu && !Core.loadingGame && !Core.ForbidInputs && CanUseHideoutDeploy())
                    OpenBuildFromHud();
            }
            if (!placing && ModKeys.Down(ModKey.Case))
                ToggleSecurePouch(phase);
            if (!placing && phase == SessionPhase.Hideout && (ModKeys.Down(ModKey.Deploy) || PadChords.Down))
            {
                if (_deploy.IsVisible)
                    HideDeployBriefing();
                else if (!AnyModalVisible && !IsSiegeLocked() && !_inputGate.IsModalActive && !Core.mainMenu && !Core.loadingGame && !Core.ForbidInputs && CanUseHideoutDeploy())
                    OpenDeployBriefingFromHud();
            }

            if (!placing && phase == SessionPhase.Hideout && (ModKeys.Down(ModKey.Team) || PadChords.Left))
            {
                if (_team.IsVisible)
                    HideTeam();
                else if (!AnyModalVisible && !IsSiegeLocked() && !_inputGate.IsModalActive && !Core.mainMenu && !Core.loadingGame && !Core.ForbidInputs && CanUseHideoutDeploy())
                    OpenTeamFromHud();
            }

            if (AnyModalVisible)
            {
                // A scene change voids every lease; a surface that outlived it needs a new one.
                if (!_inputGate.IsModalActive)
                    OpenModal(_pouch.IsVisible ? "SecurePouch" : "Restored", PouchOpenInRaid ? ModalInputPolicy.CombatVulnerable : ModalInputPolicy.Exclusive);
                if (Input.GetKeyDown(KeyCode.Escape) || UiInput.PadDown("B"))
                {
                    // The debrief has to be answered, so it does not close this way.
                    if (_pouch.IsVisible)
                        HideSecurePouch();
                    else if (_quartermaster.IsVisible)
                        HideQuartermaster();
                    else if (_deploy.IsVisible)
                        HideDeployBriefing();
                    else if (_generator.IsVisible)
                        HideGenerator();
                    else if (_oven.IsVisible)
                        HideOven();
                    else if (_saw.IsVisible)
                        HideSaw();
                    else if (_kitchen.IsVisible)
                        HideKitchen();
                    else if (_team.IsVisible)
                        HideTeam();
                    else if (_radio.IsVisible)
                        HideRadio();
                    else if (_trade.IsVisible)
                        HideBaseTrade();
                    else if (_talk.IsVisible)
                        HideTalk();
                }
            }

            _pouch.Tick();
            _generator.Tick();
            _oven.Tick();
            _saw.Tick();
            _debrief.Tick();
            _mainMenu.Tick(AnyModalVisible);
            // The clock and warnings keep counting while the case is open in a raid.
            _hud.Tick(Core.mainMenu || WarMap.IsOpen || (AnyModalVisible && !PouchOpenInRaid));
            TickSquad(phase);
            var hands = Player.Instance;
            PluginServices.MessView?.Tick(phase == SessionPhase.Hideout && !placing && !AnyModalVisible && !IsSiegeLocked() && !_inputGate.IsModalActive && !Core.mainMenu
                && !Core.loadingGame && !Core.ForbidInputs && hands != null && hands.alive && !hands.inMenu() && (hands.Inventory == null || !hands.Inventory.open));
            _clean.Tick();
            UpdateHideoutChrome(phase);
            InputGate.Current?.Tick();
        }

        private void TickSquad(SessionPhase phase)
        {
            bool fights = (phase == SessionPhase.InRaid || phase == SessionPhase.InSiege) && _coordinator.PlayerPhase == PlayerPhase.Alive && !Core.mainMenu;
            var player = Player.Instance;
            // Its names would lie on top of the open backpack.
            var bagOpen = player != null && ((player.Inventory != null && player.Inventory.open) || player.openedItemInventory != null);
            _squad.Tick(fights && !bagOpen && !WarMap.IsOpen && (!AnyModalVisible || PouchOpenInRaid));
            _marks.Tick(fights && ModKeys.IsOn(ModKeys.ShowMarks) && !AnyModalVisible && !WarMap.IsOpen);
            var refused = !fights || AnyModalVisible || _inputGate.IsModalActive || Core.loadingGame || Core.ForbidInputs || PluginServices.Team == null
                || player == null || !player.alive || player.dying || player.inMenu() || (player.Inventory != null && player.Inventory.open);
            PluginServices.Team?.TickAid(!refused, !refused && CleanInput.Held);
            if (refused)
            {
                _squadKeys.Cancel();
                return;
            }
            _squadKeys.Tick(PluginServices.Team);
        }

        private void ToggleSecurePouch(SessionPhase phase)
        {
            if (_pouch.IsVisible)
            {
                HideSecurePouch();
                return;
            }
            // The pouch service may have closed it on this same key press.
            if (_pouchClosedFrame == Time.frameCount || IsSiegeLocked())
                return;
            bool playable = phase == SessionPhase.Hideout || (phase == SessionPhase.InRaid && _coordinator.PlayerPhase == PlayerPhase.Alive);
            if (!playable || AnyModalVisible || _inputGate.IsModalActive || Core.mainMenu || Core.loadingGame || Core.ForbidInputs)
                return;
            var player = Player.Instance;
            if (player == null || !player.alive || player.dying || player.inMenu()
                || (player.Inventory != null && player.Inventory.open) || player.openedItemInventory != null
                || (PluginServices.InventoryBridge != null && !PluginServices.InventoryBridge.IsInventoryStateStable(out _)))
                return;
            try
            {
                _coordinator.RequestOpenSecurePouch();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Opening the secure case failed: " + ex);
            }
        }

        private void OnPhaseChanged(SessionPhase phase)
        {
            if (phase != SessionPhase.Hideout)
            {
                _deploy.Hide();
                _quartermaster.Hide();
                _generator.Hide();
                _oven.Hide();
                _saw.Hide();
                _kitchen.Hide();
                _team.Hide();
                _radio.Hide();
                _trade.Hide();
                _talk.Hide();
                CloseBuilder();
                SetHideoutChromeVisible(false);
            }
            if (phase == SessionPhase.LoadingHideout || phase == SessionPhase.GeneratingRaid || phase == SessionPhase.MainMenu)
                _debrief.Hide();
            if (phase != SessionPhase.InRaid)
                _hud.Hide();
            if (phase != SessionPhase.InSiege)
                _hud.HideSiege();
            if (phase != SessionPhase.MainMenu)
                _mainMenu.Hide();
            _hud.SetPrompt(null);
            SyncModal();
        }

        /// <summary>LB and the D-pad belong to the squad or to the panels at home, and not to the hotbar.</summary>
        internal bool OwnsPadChord
        {
            get
            {
                var phase = _coordinator.Phase;
                return PadChords.Chord.sqrMagnitude > 0f && !AnyModalVisible && !_builder.IsActive && CanUseHideoutDeploy()
                    && (phase == SessionPhase.Hideout || phase == SessionPhase.InRaid || phase == SessionPhase.InSiege);
            }
        }

        internal bool TryHandleSecureCasePadChord()
        {
            var pad = InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
            if (pad == null)
            {
                _dpadUpWasHeld = false;
                return false;
            }
            bool upHeld = pad.GetAxisRaw(SecureCasePadAction) > 0.5f;
            bool upPressed = upHeld && !_dpadUpWasHeld;
            _dpadUpWasHeld = upHeld;

            if (!upPressed || !UiInput.ControllerMode || !pad.GetButton("LB") || IsSiegeLocked() || (_root != null && _pouch.IsVisible))
                return false;
            var phase = _coordinator.Phase;
            bool playable = phase == SessionPhase.Hideout || (phase == SessionPhase.InRaid && _coordinator.PlayerPhase == PlayerPhase.Alive);
            if (!playable || (_root != null && AnyModalVisible) || _inputGate.IsModalActive || Core.mainMenu || Core.loadingGame || Core.ForbidInputs)
                return false;
            var player = Player.Instance;
            if (player == null || !player.alive || player.dying || player.inMenu()
                || (player.Inventory != null && player.Inventory.open) || player.openedItemInventory != null)
                return false;

            ToggleSecurePouch(phase);
            return true;
        }

        private void OpenBuildFromHud()
        {
            InputGate.PointerOverChrome = false;
            // The list shows what is owned, so it needs the current state of every container.
            _coordinator.CommitHideoutInventoryIfStable();
            ShowBuild();
        }

        private void OpenDeployBriefingFromHud()
        {
            InputGate.PointerOverChrome = false;
            try
            {
                _coordinator.HandleInteraction(InteractionKind.DeployMap, "hud_deploy", _coordinator.SessionGenerationId);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Opening deploy briefing failed: " + ex);
            }
        }

        private void UpdateHideoutChrome(SessionPhase phase)
        {
            bool visible = phase == SessionPhase.Hideout && !AnyModalVisible && !IsSiegeLocked() && !_builder.IsActive
                && !Core.mainMenu && !Core.loadingGame && CanUseHideoutDeploy();
            SetHideoutChromeVisible(visible);
            if (!visible)
                return;

            if (_buildButtonPad != UiInput.ControllerMode || _keysVersion != ModKeys.Version)
            {
                _keysVersion = ModKeys.Version;
                _buildButtonPad = UiInput.ControllerMode;
                SovietUiStyle.SetButtonLabel(_buildButton, _buildButtonPad ? "BUILD  [" + PadChords.HoldLabel + "]" : "BUILD  " + ModKeys.Tag(ModKey.Build));
                SovietUiStyle.SetButtonLabel(_teamButton, _buildButtonPad ? "TEAM  [" + PadChords.PickLabel + "]" : "TEAM  " + ModKeys.Tag(ModKey.Team));
            }

            bool siege = _coordinator.CurrentProfile?.Hideout?.PendingSiege != null;
            string label = siege
                ? (UiInput.ControllerMode ? "DEFEND  [" + PadChords.OrdersLabel + "]" : "DEFEND HIDEOUT  " + ModKeys.Tag(ModKey.Deploy))
                : (UiInput.ControllerMode ? "DEPLOY  [" + PadChords.OrdersLabel + "]" : "DEPLOY  " + ModKeys.Tag(ModKey.Deploy));
            if (_deployButtonLabel != label)
            {
                _deployButtonLabel = label;
                SovietUiStyle.SetButtonLabel(_deployButton, label);
            }
            if (_deployButtonSiege != siege)
            {
                _deployButtonSiege = siege;
                SovietUiStyle.SetButtonFill(_deployButton, siege ? SovietUiStyle.Blood : SovietUiStyle.SurfaceRow);
            }
        }

        private void SetHideoutChromeVisible(bool visible)
        {
            if (_hideoutChrome != null && _hideoutChrome.activeSelf != visible)
            {
                _hideoutChrome.SetActive(visible);
                if (!visible)
                    InputGate.PointerOverChrome = false;
            }
            else if (!visible)
            {
                InputGate.PointerOverChrome = false;
            }
        }

        private static bool CanUseHideoutDeploy()
        {
            var player = Player.Instance;
            return player != null && player.alive && !player.dying && !player.inMenu()
                && !(player.Inventory != null && player.Inventory.open) && player.openedItemInventory == null;
        }

        internal void OnDriverDestroyed()
        {
            CloseBuilder();
            InputGate.PointerOverChrome = false;
            if (ReferenceEquals(Current, this))
                Current = null;
            _root = null;
            _hideoutChrome = null;
            _lease?.Dispose();
            _lease = null;
        }

        internal void OnApplicationQuit()
        {
            _quitting = true;
        }
    }

    internal sealed class PresentationDriver : MonoBehaviour
    {
        internal RaidPresentationController Owner;

        private void LateUpdate()
        {
            Owner?.Tick();
        }

        private void OnApplicationQuit()
        {
            Owner?.OnApplicationQuit();
        }

        private void OnDestroy()
        {
            Owner?.OnDriverDestroyed();
        }
    }

    internal sealed class HideoutChromeHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public void OnPointerEnter(PointerEventData eventData)
        {
            InputGate.PointerOverChrome = true;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            InputGate.PointerOverChrome = false;
        }

        private void OnDisable()
        {
            InputGate.PointerOverChrome = false;
        }
    }
}
