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
    /// Never touches Core.ForbidInputs unless it holds the exclusive lock, so world loading keeps its own lock.
    /// Player.getHit ignores damage while Core.ForbidInputs is set. A combat-vulnerable modal therefore never
    /// writes it, nor swallows native timed unlocks: the input patches hold back clicks and movement instead.
    /// </summary>
    public sealed class InputGate : IInputGate
    {
        private sealed class Lease : IDisposable
        {
            private InputGate _gate;
            internal readonly string Owner;
            internal readonly ModalInputPolicy Policy;

            internal Lease(InputGate gate, string owner, ModalInputPolicy policy)
            {
                _gate = gate;
                Owner = owner;
                Policy = policy;
            }

            public void Dispose()
            {
                var gate = _gate;
                _gate = null;
                gate?.Release(this);
            }
        }

        private readonly List<Lease> _leases = new List<Lease>();

        // At most one of the two is set. Each outlives its last lease until the closing click or key is over.
        private bool _locked;
        private bool _vulnerable;

        // After a hit the player can move at once, while the click that was still held stays swallowed.
        private bool _clickSwallowOnly;

        private bool _previousForbid;
        private bool _previousCursorVisible;
        private bool _ownPointer;
        private CursorLockMode _previousLockState;
        private int _releaseReadyFrame = -1;
        private int _movementIntentFrame = -10;
        private bool _movementArmed = true;

        private const float MovementCancelMagnitude = 0.25f;

        private readonly IDiagnosticsService _diagnostics;

        public InputGate(IDiagnosticsService diagnostics = null)
        {
            _diagnostics = diagnostics;
            Current = this;
        }

        internal static InputGate Current { get; private set; }

        /// <summary>True while the pointer rests on a non-modal clickable, such as a hideout tab.</summary>
        internal static bool PointerOverChrome { get; set; }

        /// <summary>True while furniture is being placed: the player can walk, and nothing else reaches the game.</summary>
        internal static bool Placing { get; set; }

        /// <summary>The click or key that ended the placement stays swallowed until it is released.</summary>
        internal static void EndPlacing()
        {
            Placing = false;
            if (Current == null)
                return;
            Current._clickSwallowOnly = true;
            ClearNativeClickState();
        }

        public bool IsModalActive
        {
            get { return _leases.Count > 0; }
        }

        public string CurrentOwner
        {
            get { return _leases.Count > 0 ? _leases[_leases.Count - 1].Owner : string.Empty; }
        }

        public ModalInputPolicy ActivePolicy
        {
            get { return IsCombatVulnerableActive ? ModalInputPolicy.CombatVulnerable : ModalInputPolicy.Exclusive; }
        }

        /// <summary>Also true for the few frames after the last such modal closed, while its closing input is swallowed.</summary>
        public bool IsCombatVulnerableActive
        {
            get { return _vulnerable && !_locked; }
        }

        public IDisposable AcquireModalLease(string owner)
        {
            return AcquireModalLease(owner, ModalInputPolicy.Exclusive);
        }

        public IDisposable AcquireModalLease(string owner, ModalInputPolicy policy)
        {
            var lease = new Lease(this, owner ?? string.Empty, policy);
            _leases.Add(lease);
            _releaseReadyFrame = -1;
            try
            {
                ApplyPolicy();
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
            return _locked || _vulnerable || _clickSwallowOnly || PointerOverChrome || Placing;
        }

        public void ResetForSceneChange()
        {
            _leases.Clear();
            PointerOverChrome = false;
            Placing = false;
            _clickSwallowOnly = false;
            _movementIntentFrame = -10;
            if (_vulnerable)
                EndVulnerable();
            if (_locked)
                Unlock();
        }

        /// <summary>
        /// True if the player is trying to move right now, which is the way out of a pouch or vault channel. A
        /// key already held when a combat-vulnerable modal opened only counts once it has been let go. The D-pad
        /// does not count, so a pad user can still navigate the modal with it.
        /// </summary>
        internal bool ConsumeMovementCancelIntent()
        {
            // Update runs before Tick, so a key pressed this very frame has to be sampled here.
            TrackMovementIntent();
            // Tick may run after the consumer within a frame, so the previous frame still counts. Older
            // presses must not cancel something that started later.
            var pressed = Time.frameCount - _movementIntentFrame <= 1;
            _movementIntentFrame = -10;
            return pressed;
        }

        /// <summary>
        /// Skips the closing phase of a combat-vulnerable modal that a hit has just closed, so the player can move or
        /// dodge on the same frame. Call it after the modal's lease is gone: while another one is open it does nothing.
        /// </summary>
        internal void ReleaseMovementForDamageInterrupt()
        {
            if (!_vulnerable || _locked || _leases.Count > 0)
                return;
            _clickSwallowOnly = IsClosingClickHeld();
            EndVulnerable();
        }

        /// <summary>Runs every frame from the native input pump and from the overlay driver.</summary>
        internal void Tick()
        {
            TrackMovementIntent();
            if (!_locked && !_vulnerable)
                ShowPointer((PointerOverChrome || Placing) && !UiInput.ControllerMode && !Core.loadingGame);
            if ((PointerOverChrome || Placing) && !_locked)
                ClearNativeClickState();
            if (_clickSwallowOnly)
            {
                ClearNativeClickState();
                if (!IsClosingClickHeld())
                    _clickSwallowOnly = false;
            }
            if (!_locked && !_vulnerable)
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
                if (_vulnerable)
                    EndVulnerable();
                if (_locked)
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
            // With no lease left the current policy stays until Tick has seen the closing input end.
            if (_leases.Remove(lease) && _leases.Count > 0)
                ApplyPolicy();
        }

        /// <summary>One exclusive lease outranks any number of combat-vulnerable ones.</summary>
        private void ApplyPolicy()
        {
            if (_leases.Exists(l => l.Policy == ModalInputPolicy.Exclusive))
            {
                if (_vulnerable)
                    EndVulnerable();
                if (!_locked)
                    Lock();
            }
            else if (!_vulnerable)
            {
                // Also cuts short the closing phase of an exclusive modal, which would keep the player invulnerable.
                if (_locked)
                    Unlock();
                BeginVulnerable();
            }
        }

        private void PutBackHeldItem()
        {
            try
            {
                PluginServices.InventoryBridge?.ResolveCursorHeldItem();
            }
            catch (Exception ex)
            {
                (_diagnostics ?? PluginServices.Diagnostics)?.LogWarning("[InputGate] Could not put back the held item: " + ex.Message);
            }
        }

        /// <summary>
        /// The game draws its cursor into its own picture, so panels of the mod cover it. Around those the pointer of the
        /// system is shown instead, as in every menu of the mod.
        /// </summary>
        private void ShowPointer(bool show)
        {
            if (!show && !_ownPointer)
                return;
            var globals = Globals.Instance;
            var hardwareCursor = globals != null && globals.useHardwareCursor && !globals.controllerMode;
            _ownPointer = show;
            UnityEngine.Cursor.visible = show || hardwareCursor;
            var native = UI.Instance != null && UI.Instance.cursor != null ? UI.Instance.cursor.GetComponent<Renderer>() : null;
            if (native != null)
                native.enabled = !show && !hardwareCursor;
        }

        private void RememberCursor()
        {
            _previousCursorVisible = UnityEngine.Cursor.visible;
            _previousLockState = UnityEngine.Cursor.lockState;
        }

        private void RestoreCursor()
        {
            UnityEngine.Cursor.lockState = _previousLockState;
            var globals = Globals.Instance;
            bool hardwareCursor = globals != null && globals.useHardwareCursor && !globals.controllerMode;
            UnityEngine.Cursor.visible = hardwareCursor || _previousCursorVisible;
        }

        private void BeginVulnerable()
        {
            PutBackHeldItem();
            RememberCursor();
            _vulnerable = true;
            _clickSwallowOnly = false;
            _movementArmed = false;
            _movementIntentFrame = -10;

            var player = Player.Instance;
            if (player != null && player.alive && !player.dying)
            {
                player.deselectObject(true);
                player.halt();
                // The release of the aim button will not be seen while input is held back.
                if (player.aiming)
                    player.onReleaseAim();
            }
            Enforce();
        }

        private void EndVulnerable()
        {
            _vulnerable = false;
            _releaseReadyFrame = -1;
            ClearNativeClickState();
            RestoreCursor();

            var player = Player.Instance;
            if (!Core.loadingGame && player != null && player.alive && !player.dying)
                player.checkInputs();
        }

        private void Lock()
        {
            PutBackHeldItem();
            _previousForbid = Core.ForbidInputs;
            RememberCursor();
            _locked = true;
            _clickSwallowOnly = false;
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
            if (_locked)
            {
                AbsorbTimedUnlock();
                // Written to the field because the property is a no-op under cantChangeForbidInputs.
                Core.ForbidInputs = true;
            }
            ClearNativeClickState();
            UnityEngine.Cursor.visible = true;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
        }

        private void Unlock()
        {
            _locked = false;
            _releaseReadyFrame = -1;
            ClearNativeClickState();
            RestoreCursor();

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

        private void TrackMovementIntent()
        {
            if (!IsMovementHeld())
                _movementArmed = true;
            else if (_movementArmed)
                _movementIntentFrame = Time.frameCount;
        }

        private static bool IsMovementHeld()
        {
            if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D)
                || Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.DownArrow)
                || Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow))
                return true;
            // The left stick, and rebound movement keys.
            var pad = InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
            return pad != null
                && new Vector2(pad.GetAxisRaw("Move Horizontal"), pad.GetAxisRaw("Move Vertical")).magnitude > MovementCancelMagnitude;
        }

        private static bool IsClosingClickHeld()
        {
            return Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)
                || Input.GetKey(KeyCode.Escape) || Input.GetKeyUp(KeyCode.Escape)
                || UiInput.PadHeld("A") || UiInput.PadHeld("B");
        }

        private static bool IsClosingInputHeld()
        {
            return Input.GetMouseButton(1) || Input.GetMouseButtonUp(1) || IsClosingClickHeld();
        }
    }
}
