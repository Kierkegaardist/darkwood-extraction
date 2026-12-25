using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// Plain IMGUI stand-in for the debrief. It shares nothing with the uGUI surfaces, so whatever
    /// broke them cannot also leave the player without a way back to the hideout.
    /// </summary>
    internal sealed class EmergencyDebrief : MonoBehaviour
    {
        private const float ClickCooldown = 2f;

        private IInputGate _inputGate;
        private IDiagnosticsService _diagnostics;
        private IDisposable _lease;
        private SessionPhase _shownPhase;
        private bool _retry;
        private bool _actionRequested;
        private bool _abandonRequested;
        private float _nextActionAt;
        private float _nextHoldAt;
        private string _text = string.Empty;

        internal static EmergencyDebrief Show(
            IInputGate inputGate, IDiagnosticsService diagnostics, RaidSummaryReport summary, bool retryRequired, string errorMessage)
        {
            var go = new GameObject("DWX_EmergencyDebrief");
            UObject.DontDestroyOnLoad(go);
            var fallback = go.AddComponent<EmergencyDebrief>();
            fallback._inputGate = inputGate;
            fallback._diagnostics = diagnostics;
            fallback._retry = retryRequired;
            fallback._shownPhase = CurrentPhase(SessionPhase.RaidSummary);
            fallback._text = Describe(summary, retryRequired, errorMessage);
            fallback.HoldInput();
            return fallback;
        }

        internal void Close()
        {
            ReleaseInput();
            enabled = false;
            UObject.Destroy(gameObject);
        }

        private static string Describe(RaidSummaryReport summary, bool retryRequired, string errorMessage)
        {
            string text = "FIELD REPORT\n\n";
            if (summary != null)
                text += "OUTCOME: " + summary.Outcome + "\nSECTOR: " + summary.SectorDisplayName + "\n";
            if (retryRequired)
                text += "\nTHIS REPORT IS NOT SAVED YET. RETRY BEFORE LEAVING.\n";
            if (!string.IsNullOrEmpty(errorMessage))
                text += "\n" + errorMessage + "\n";
            return text;
        }

        private static SessionPhase CurrentPhase(SessionPhase fallback)
        {
            var coordinator = PluginServices.Coordinator;
            return coordinator != null ? coordinator.Phase : fallback;
        }

        private void Update()
        {
            var phase = CurrentPhase(_shownPhase);
            if (phase != _shownPhase)
            {
                _shownPhase = phase;
                if (phase == SessionPhase.LoadingHideout || phase == SessionPhase.GeneratingRaid || phase == SessionPhase.MainMenu)
                {
                    Close();
                    return;
                }
            }

            // A scene change voids every lease.
            if (_inputGate != null && !_inputGate.IsModalActive && Time.unscaledTime >= _nextHoldAt)
                HoldInput();

            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || UiInput.PadDown("A"))
                _actionRequested = true;
            if (!_actionRequested && !_abandonRequested)
                return;
            bool abandon = _abandonRequested;
            _actionRequested = false;
            _abandonRequested = false;
            if (Time.unscaledTime < _nextActionAt)
                return;
            _nextActionAt = Time.unscaledTime + ClickCooldown;
            if (abandon)
                AbandonActivation();
            else
                Act();
        }

        private void OnGUI()
        {
            float scale = Mathf.Max(1f, Screen.height / 1080f);
            var previousMatrix = GUI.matrix;
            int previousDepth = GUI.depth;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            GUI.depth = -1000;
            try
            {
                var area = new Rect((Screen.width / scale - 640f) * 0.5f, (Screen.height / scale - 380f) * 0.5f, 640f, 380f);
                // Two layers, because one default box is too transparent to read over the game.
                GUI.Box(area, GUIContent.none);
                GUI.Box(area, GUIContent.none);
                GUI.Label(new Rect(area.x + 30f, area.y + 24f, area.width - 60f, 250f), _text);
                bool canAbandon = _retry && (PluginServices.Coordinator as RaidCoordinator)?.ActivationMirrorPending == true;
                if (canAbandon)
                {
                    if (GUI.Button(new Rect(area.x + 40f, area.yMax - 80f, 260f, 50f), "[RETRY SAVE]"))
                        _actionRequested = true;
                    if (GUI.Button(new Rect(area.x + 340f, area.yMax - 80f, 260f, 50f), "[ABANDON RAID]"))
                        _abandonRequested = true;
                }
                else if (GUI.Button(new Rect(area.x + 170f, area.yMax - 80f, 300f, 50f), _retry ? "[RETRY SAVE]" : "[RETURN TO HIDEOUT]"))
                {
                    _actionRequested = true;
                }
            }
            finally
            {
                GUI.matrix = previousMatrix;
                GUI.depth = previousDepth;
            }
        }

        private void Act()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                if (_retry)
                    coordinator.RetryPendingSettlement();
                else
                    coordinator.ReturnToHideoutFromSummary();
            }
            catch (Exception ex)
            {
                _text += "\n" + ex.Message;
                _diagnostics?.LogError("[EmergencyDebrief] Action failed: " + ex);
            }
        }

        private void AbandonActivation()
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            if (coordinator == null)
                return;
            try
            {
                coordinator.AbandonActivationMirrorWait();
            }
            catch (Exception ex)
            {
                _text += "\n" + ex.Message;
                _diagnostics?.LogError("[EmergencyDebrief] Abandon failed: " + ex);
            }
        }

        private void HoldInput()
        {
            ReleaseInput();
            _nextHoldAt = Time.unscaledTime + 1f;
            try
            {
                _lease = _inputGate?.AcquireModalLease("EmergencyDebrief");
            }
            catch (Exception ex)
            {
                // The button still works without the lock.
                _diagnostics?.LogError("[EmergencyDebrief] Input lock failed: " + ex.Message);
            }
        }

        private void ReleaseInput()
        {
            var lease = _lease;
            _lease = null;
            lease?.Dispose();
        }

        private void OnDestroy()
        {
            ReleaseInput();
        }
    }
}
