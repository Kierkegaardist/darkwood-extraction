using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Owns the persistent overlay canvases and the single modal lease they share.</summary>
    public sealed class RaidPresentationController : IRaidPresentation
    {
        private readonly IRaidCoordinator _coordinator;
        private readonly IInputGate _inputGate;
        private readonly IDiagnosticsService _diagnostics;

        private GameObject _root;
        private GameObject _backdrop;
        private Transform _modalCanvas;
        private RaidHudOverlay _hud;
        private ExtractionMainMenuOverlay _mainMenu;
        private DeployBriefingPanel _deploy;
        private QuartermasterPanel _quartermaster;
        private RaidDebriefPanel _debrief;
        private EmergencyDebrief _emergencyDebrief;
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
        }

        private bool AnyModalVisible
        {
            get { return _deploy.IsVisible || _quartermaster.IsVisible || _debrief.IsVisible; }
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
            if (!Build())
                return;
            _quartermaster.Hide();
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
            if (!Build())
                return;
            _deploy.Hide();
            ShowModal("Quartermaster", () =>
            {
                _quartermaster.Show();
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
            // Implemented in M3-D.
        }

        public void HideSecurePouch()
        {
            // Implemented in M3-D.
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
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Refreshing the open panel failed: " + ex);
            }
        }

        public void UpdateRaidHud(RaidHudSnapshot snapshot)
        {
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
            CloseEmergencyDebrief();
            bool shown = false;
            try
            {
                if (Build())
                {
                    _deploy.Hide();
                    _quartermaster.Hide();
                    _hud.Hide();
                    shown = ShowModal("Debrief", () =>
                    {
                        _debrief.Show(summary, retryRequired, errorMessage);
                        SelectForPad(_debrief.FirstSelected);
                    }, _debrief.Hide);
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("[Presentation] Debrief failed: " + ex);
            }

            // Nothing else leads out of the summary phase, so the player always gets some button.
            if (shown || _quitting)
                return;
            _diagnostics?.LogWarning("[Presentation] Using the emergency debrief.");
            _emergencyDebrief = EmergencyDebrief.Show(_inputGate, _diagnostics, summary, retryRequired, errorMessage);
        }

        public void HideDebrief()
        {
            CloseEmergencyDebrief();
            if (_root == null)
                return;
            _debrief.Hide();
            SyncModal();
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
            _deploy.Hide();
            _quartermaster.Hide();
            _debrief.Hide();
            _hud.Hide();
            _hud.SetPrompt(null);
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
                var menuCanvas = SovietUiStyle.CreateCanvas("MainMenu", root.transform, 4950, true);
                _mainMenu = new ExtractionMainMenuOverlay(menuCanvas.transform);

                _modalCanvas = SovietUiStyle.CreateCanvas("Modal", root.transform, 5000, true).transform;
                var backdrop = SovietUiStyle.CreatePanel("Backdrop", _modalCanvas, new Color(0.02f, 0.02f, 0.015f, 0.72f), true);
                SovietUiStyle.Stretch(backdrop.rectTransform, 0f, 0f, 0f, 0f);
                _backdrop = backdrop.gameObject;
                _backdrop.SetActive(false);
                _deploy = new DeployBriefingPanel(_modalCanvas, HideDeployBriefing);
                _quartermaster = new QuartermasterPanel(_modalCanvas, HideQuartermaster);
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
        }

        /// <summary>
        /// Opens a surface together with its input lease, or neither: a failure hides the surface
        /// and gives input back to the game.
        /// </summary>
        private bool ShowModal(string owner, Action show, Action hide)
        {
            try
            {
                // Lease first: it returns any item held on the cursor before the kit is on screen.
                OpenModal(owner);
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

        private void OpenModal(string owner)
        {
            SovietUiStyle.EnsureEventSystem();
            // Each surface names itself as owner; overlap keeps the native lock continuous.
            var previous = _lease;
            _lease = _inputGate.AcquireModalLease(owner);
            previous?.Dispose();
        }

        private void SyncModal()
        {
            bool visible = AnyModalVisible;
            if (_backdrop.activeSelf != visible)
                _backdrop.SetActive(visible);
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

            if (AnyModalVisible)
            {
                // A scene change voids every lease; a surface that outlived it needs a new one.
                if (!_inputGate.IsModalActive)
                    OpenModal("Restored");
                if (Input.GetKeyDown(KeyCode.Escape) || UiInput.PadDown("B"))
                {
                    // The debrief has to be answered, so it does not close this way.
                    if (_quartermaster.IsVisible)
                        HideQuartermaster();
                    else if (_deploy.IsVisible)
                        HideDeployBriefing();
                }
            }

            _debrief.Tick();
            _mainMenu.Tick(AnyModalVisible);
            _hud.Tick(Core.mainMenu || AnyModalVisible);
            InputGate.Current?.Tick();
        }

        private void OnPhaseChanged(SessionPhase phase)
        {
            if (phase != SessionPhase.Hideout)
            {
                _deploy.Hide();
                _quartermaster.Hide();
            }
            if (phase == SessionPhase.LoadingHideout || phase == SessionPhase.GeneratingRaid || phase == SessionPhase.MainMenu)
                _debrief.Hide();
            if (phase != SessionPhase.InRaid)
                _hud.Hide();
            if (phase != SessionPhase.MainMenu)
                _mainMenu.Hide();
            _hud.SetPrompt(null);
            SyncModal();
        }

        internal void OnDriverDestroyed()
        {
            _root = null;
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
}
