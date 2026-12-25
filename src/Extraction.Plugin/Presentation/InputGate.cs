using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// Reference-counted lock that keeps native input away from the game while a uGUI modal is open.
    /// Never touches Core.ForbidInputs unless it holds the lock, so world loading keeps its own lock.
    /// </summary>
    public sealed class InputGate : IInputGate
    {
        private sealed class Lease : IDisposable
        {
            private InputGate _gate;
            internal readonly string Owner;

            internal Lease(InputGate gate, string owner)
            {
                _gate = gate;
                Owner = owner;
            }

            public void Dispose()
            {
                var gate = _gate;
                _gate = null;
                gate?.Release(this);
            }
        }

        private readonly List<Lease> _leases = new List<Lease>();
        private bool _locked;
        private bool _previousForbid;
        private bool _previousCursorVisible;
        private CursorLockMode _previousLockState;
        private int _releaseReadyFrame = -1;

        private readonly IDiagnosticsService _diagnostics;

        public InputGate(IDiagnosticsService diagnostics = null)
        {
            _diagnostics = diagnostics;
            Current = this;
        }

        internal static InputGate Current { get; private set; }

        /// <summary>True while the pointer rests on a non-modal clickable, such as a hideout tab.</summary>
        internal static bool PointerOverChrome { get; set; }

        public bool IsModalActive
        {
            get { return _leases.Count > 0; }
        }

        public string CurrentOwner
        {
            get { return _leases.Count > 0 ? _leases[_leases.Count - 1].Owner : string.Empty; }
        }

        public ModalInputPolicy ActivePolicy { get; private set; } = ModalInputPolicy.Exclusive;

        public bool IsCombatVulnerableActive
        {
            get { return false; }
        }

        public IDisposable AcquireModalLease(string owner, ModalInputPolicy policy)
        {
            return AcquireModalLease(owner);
        }

        public IDisposable AcquireModalLease(string owner)
        {
            var lease = new Lease(this, owner ?? string.Empty);
            _leases.Add(lease);
            _releaseReadyFrame = -1;
            try
            {
                if (!_locked)
                    Lock();
            }
            catch
            {
                // The caller never receives this lease, so nobody else could release it.
                // With no lease left, Tick lifts a half-finished lock.
                _leases.Remove(lease);
                throw;
            }
            return lease;
        }

        public bool ShouldSuppressNativeInput()
        {
            return _locked || PointerOverChrome;
        }

        public void ResetForSceneChange()
        {
            _leases.Clear();
            PointerOverChrome = false;
            if (_locked)
                Unlock();
        }

        /// <summary>Runs every frame from the native input pump and from the overlay driver.</summary>
        internal void Tick()
        {
            if (PointerOverChrome && !_locked)
                ClearNativeClickState();
            if (!_locked)
                return;

            if (_leases.Count > 0)
            {
                Enforce();
                return;
            }

            // Wait for a frame with no trace of the closing click or key, then one more, so the
            // native pump cannot read either as a fresh press.
            if (IsClosingInputHeld())
            {
                _releaseReadyFrame = -1;
                Enforce();
            }
            else if (_releaseReadyFrame < 0)
            {
                _releaseReadyFrame = Time.frameCount + 1;
                Enforce();
            }
            else if (Time.frameCount >= _releaseReadyFrame)
            {
                Unlock();
            }
        }

        /// <summary>Must run before Controller.Update, which would otherwise finish a timed unlock.</summary>
        internal void AbsorbTimedUnlock()
        {
            if (!_locked)
                return;
            var controller = Controller.Instance;
            if (controller != null && controller.waitingToUnforbidInputs)
            {
                controller.waitingToUnforbidInputs = false;
                _previousForbid = false;
            }
        }

        private void Release(Lease lease)
        {
            _leases.Remove(lease);
        }

        private void Lock()
        {
            try
            {
                PluginServices.InventoryBridge?.ResolveCursorHeldItem();
            }
            catch (Exception ex)
            {
                (_diagnostics ?? PluginServices.Diagnostics)?.LogWarning("[InputGate] Could not put back the held item: " + ex.Message);
            }

            _previousForbid = Core.ForbidInputs;
            _previousCursorVisible = UnityEngine.Cursor.visible;
            _previousLockState = UnityEngine.Cursor.lockState;
            _locked = true;
            AbsorbTimedUnlock();

            var player = Player.Instance;
            if (player != null)
            {
                player.deselectObject(true);
                player.halt();
            }
            Enforce();
        }

        private void Enforce()
        {
            AbsorbTimedUnlock();
            // Written to the field because the property is a no-op under cantChangeForbidInputs.
            Core.ForbidInputs = true;
            ClearNativeClickState();
            UnityEngine.Cursor.visible = true;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
        }

        private void Unlock()
        {
            _locked = false;
            _releaseReadyFrame = -1;
            ClearNativeClickState();

            UnityEngine.Cursor.lockState = _previousLockState;
            var globals = Globals.Instance;
            bool hardwareCursor = globals != null && globals.useHardwareCursor && !globals.controllerMode;
            UnityEngine.Cursor.visible = hardwareCursor || _previousCursorVisible;

            // The loader and the death sequence own the lock in these states.
            if (Core.loadingGame)
                return;
            var player = Player.Instance;
            bool dying = player != null && !player.alive;
            Core.ForbidInputs = _previousForbid || dying;
            if (!Core.ForbidInputs && player != null)
                player.checkInputs();
        }

        private static void ClearNativeClickState()
        {
            var input = InputScript.Instance;
            if (input == null)
                return;
            input.clicked = false;
            input.lmbDown = false;
        }

        private static bool IsClosingInputHeld()
        {
            return Input.GetMouseButton(0) || Input.GetMouseButton(1)
                || Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1)
                || Input.GetKey(KeyCode.Escape) || Input.GetKeyUp(KeyCode.Escape)
                || UiInput.PadHeld("A") || UiInput.PadHeld("B");
        }
    }
}
