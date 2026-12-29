using System;
using System.Collections.Generic;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>Lets the player sit on seats and lie in their own bed inside the hideout.</summary>
    internal sealed class PlayerRestController
    {
        private enum Mode
        {
            None,
            Sitting,
            Lying
        }

        private const float SlideSeconds = 0.25f;
        private const float StandSlideSeconds = 0.2f;
        private const float GraceSeconds = 0.25f;
        /// <summary>From the middle of the bed. The head of the sleeping picture is 20 units ahead of its center.</summary>
        private const float PillowOffset = 40f;
        /// <summary>In the sleeping picture he lies askew.</summary>
        private const float CurledTurn = 36f;
        private const float LookLimitDegrees = 75f;
        private const float LookSmooth = 10f;
        private const float FurnitureFrontReach = 160f;
        private const float OccupyRadius = 40f;

        private static readonly MethodInfo HideHeldItemMethod = AccessTools.Method(typeof(Player), "hideHeldItem");
        private static readonly FieldInfo YPosField = AccessTools.Field(typeof(Player), "yPos");
        private static PlayerRestController _active;

        private Mode _mode;
        private Player _player;
        private string _furnitureId = string.Empty;
        private Vector3 _furniturePos;
        private float _furnitureYaw;
        private Vector3 _occupyAt;
        private Vector3 _standAt;
        private Vector3 _targetPos;
        private float _baseYaw;
        private float _currentYaw;
        private float _savedYPos;
        private Collider _body;
        private bool _wasColliderEnabled;
        private bool _wasKinematic;
        private Renderer _legsRenderer;
        private bool _wasLegsEnabled;
        private tk2dSpriteAnimation _savedLibrary;
        private Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip> _savedAnimCompleted;
        private Action<tk2dSpriteAnimator, tk2dSpriteAnimationClip, int> _savedAnimEvent;
        private float _enteredAt;
        private bool _slidingIn;
        private bool _slidingOut;
        private float _slideElapsed;
        private Vector3 _slideFrom;
        private Vector3 _slideTo;
        private float _slideFromYaw;
        private float _slideToYaw;
        private bool _promptOwned;

        internal static bool IsResting
        {
            get { return _active != null && _active._mode != Mode.None; }
        }

        /// <summary>He sits or lies on this piece.</summary>
        internal static bool Uses(string furnitureId)
        {
            return IsResting && string.Equals(_active._furnitureId, furnitureId, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsRestingPlayer(Player player)
        {
            return IsResting && player != null && player == _active._player;
        }

        internal static bool IsOccupying(Vector3 spot)
        {
            return IsResting && RaidWorldUtil.FlatDistance(_active._occupyAt, spot) < OccupyRadius;
        }

        internal void TrySitOnSeat(string furnitureId, CampaignProfile profile)
        {
            var player = Player.Instance;
            if (!CanStart(player))
                return;
            if (_mode != Mode.None)
            {
                StandUp(false);
                return;
            }
            var furniture = PluginServices.Furniture;
            if (furniture == null || !furniture.TryGetFurniturePose(furnitureId, profile, out var worldPos, out var yaw, out var definition))
                return;
            if (definition?.Seats == null || definition.Seats.Count == 0)
                return;

            var playerY = Core.getYpos(PosType.player, false);
            Vector3 chosen = Vector3.zero;
            var found = false;
            var bestDist = float.MaxValue;
            foreach (var seat in definition.Seats)
            {
                if (seat == null || seat.Length < 2)
                    continue;
                var seatPos = new Vector3(worldPos.x, playerY, worldPos.z) + Quaternion.Euler(0f, yaw, 0f) * new Vector3(seat[0], 0f, seat[1]);
                if (TeamDirector.IsSeatOccupied(seatPos))
                    continue;
                var dist = RaidWorldUtil.FlatDistance(player.transform.position, seatPos);
                if (dist >= bestDist)
                    continue;
                bestDist = dist;
                chosen = seatPos;
                found = true;
            }
            if (!found)
            {
                HideoutRules.Say("SEAT TAKEN");
                return;
            }

            var front = definition.Faces.HasValue
                ? Quaternion.Euler(0f, yaw + definition.Faces.Value, 0f) * Vector3.forward
                : FrontOfStool(profile, chosen);
            var baseYaw = Mathf.Atan2(front.x, front.z) * Mathf.Rad2Deg;
            Enter(player, Mode.Sitting, furnitureId, worldPos, yaw, chosen, chosen, baseYaw);
        }

        internal void TryRestOnBed(string furnitureId, CampaignProfile profile)
        {
            var player = Player.Instance;
            if (!CanStart(player))
                return;
            if (_mode != Mode.None)
            {
                StandUp(false);
                return;
            }
            if (!HideoutBuildPolicy.IsPlayerBed(PluginServices.Catalog?.Furniture, profile, furnitureId))
                return;
            var furniture = PluginServices.Furniture;
            if (furniture == null || !furniture.TryGetFurniturePose(furnitureId, profile, out var worldPos, out var yaw, out _))
                return;

            var playerY = Core.getYpos(PosType.player, false);
            var center = new Vector3(worldPos.x, playerY, worldPos.z);
            // The pillow is on the left at yaw 0.
            var toPillow = Quaternion.Euler(0f, yaw, 0f) * Vector3.left;
            Enter(player, Mode.Lying, furnitureId, worldPos, yaw, center, center + toPillow * PillowOffset, yaw - 90f + CurledTurn);
        }

        internal void Tick(CampaignProfile profile)
        {
            if (_mode == Mode.None)
                return;
            if (_player == null || !_player.alive || _player.dying
                || !PluginServices.IsInExtractionHideout || PluginServices.IsInSiege
                || InputGate.Placing
                || (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive)
                || (_player.Inventory != null && _player.Inventory.open)
                || Core.Paused
                || !FurnitureStillThere(profile))
            {
                StandUp(true);
                return;
            }

            _player.immobilised = true;
            _player.performingAction = true;
            if (_legsRenderer != null && _legsRenderer.enabled)
                _legsRenderer.enabled = false;
            if (_player.Rigidbody != null)
            {
                _player.Rigidbody.velocity = Vector3.zero;
                _player.Rigidbody.angularVelocity = Vector3.zero;
            }

            if (_slidingIn)
            {
                _slideElapsed += Time.deltaTime;
                var t = Mathf.Clamp01(_slideElapsed / SlideSeconds);
                var share = Mathf.SmoothStep(0f, 1f, t);
                _player._transform.position = Vector3.Lerp(_slideFrom, _targetPos, share);
                _currentYaw = Mathf.LerpAngle(_slideFromYaw, _baseYaw, share);
                _player._transform.rotation = Quaternion.Euler(90f, _currentYaw, 0f);
                if (t >= 1f)
                    _slidingIn = false;
            }
            else if (_slidingOut)
            {
                _slideElapsed += Time.deltaTime;
                var t = Mathf.Clamp01(_slideElapsed / StandSlideSeconds);
                var share = Mathf.SmoothStep(0f, 1f, t);
                _player._transform.position = Vector3.Lerp(_slideFrom, _slideTo, share);
                _player._transform.rotation = Quaternion.Euler(90f, Mathf.LerpAngle(_slideFromYaw, _slideToYaw, share), 0f);
                if (t >= 1f)
                {
                    FinishStandUp();
                    return;
                }
            }
            else if (_mode == Mode.Sitting)
            {
                _player._transform.position = _targetPos;
                var targetYaw = DesiredLookYaw();
                var delta = Mathf.Clamp(Mathf.DeltaAngle(_baseYaw, targetYaw), -LookLimitDegrees, LookLimitDegrees);
                _currentYaw = Mathf.LerpAngle(_currentYaw, _baseYaw + delta, Mathf.Clamp01(Time.deltaTime * LookSmooth));
                _player._transform.rotation = Quaternion.Euler(90f, _currentYaw, 0f);
            }
            else
            {
                _player._transform.position = _targetPos;
                _player._transform.rotation = Quaternion.Euler(90f, _baseYaw, 0f);
            }

            PluginServices.Presentation?.SetInteractionPrompt(_mode == Mode.Sitting ? "SEATED \u2014 [WASD] STAND UP" : "RESTING \u2014 [WASD] GET UP");
            _promptOwned = true;

            if (!_slidingOut && Time.unscaledTime >= _enteredAt + GraceSeconds && ShouldStandUp())
                StandUp(false);
        }

        internal void StandUp(bool immediate)
        {
            if (_mode == Mode.None)
                return;
            if (immediate || _player == null)
            {
                if (_player != null)
                {
                    var off = WayOff();
                    _player._transform.position = new Vector3(off.x, _savedYPos, off.z);
                }
                FinishStandUp();
                return;
            }
            if (_slidingOut)
                return;
            _slidingIn = false;
            _slidingOut = true;
            _slideElapsed = 0f;
            _slideFrom = _player._transform.position;
            _slideTo = WayOff();
            _slideTo.y = _savedYPos;
            _slideFromYaw = _player._transform.eulerAngles.y;
            _slideToYaw = _baseYaw;
            var animator = _player.torsoAnimator;
            if (animator != null)
            {
                var idle = animator.GetClipByName("Idle");
                if (idle != null && !idle.Empty)
                {
                    animator.Resume();
                    animator.Play(idle);
                }
            }
        }

        internal void Cleanup()
        {
            if (_mode != Mode.None)
                FinishStandUp();
            else if (_active == this)
                _active = null;
        }

        private static bool CanStart(Player player)
        {
            if (player == null || !player.alive || player.dying)
                return false;
            if (!PluginServices.IsInExtractionHideout || PluginServices.IsInSiege)
                return false;
            if (InputGate.Placing || (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive))
                return false;
            if (player.Inventory != null && player.Inventory.open)
                return false;
            return true;
        }

        private void Enter(Player player, Mode mode, string furnitureId, Vector3 furniturePos, float furnitureYaw, Vector3 occupyAt, Vector3 targetPos, float baseYaw)
        {
            _player = player;
            _mode = mode;
            _active = this;
            _furnitureId = furnitureId;
            _furniturePos = furniturePos;
            _furnitureYaw = furnitureYaw;
            _occupyAt = occupyAt;
            _standAt = player.transform.position;
            _targetPos = targetPos;
            _baseYaw = baseYaw;
            _currentYaw = player.transform.eulerAngles.y;
            _savedYPos = YPosField != null ? (float)YPosField.GetValue(player) : player.transform.position.y;
            _body = player.GetComponent<Collider>();
            _wasColliderEnabled = _body != null && _body.enabled;
            _wasKinematic = player.Rigidbody != null && player.Rigidbody.isKinematic;
            _legsRenderer = player.legs != null ? player.legs.GetComponent<Renderer>() : null;
            _wasLegsEnabled = _legsRenderer != null && _legsRenderer.enabled;
            _savedLibrary = player.torsoAnimator != null ? player.torsoAnimator.Library : null;
            _savedAnimCompleted = player.torsoAnimator != null ? player.torsoAnimator.AnimationCompleted : null;
            _savedAnimEvent = player.torsoAnimator != null ? player.torsoAnimator.AnimationEventTriggered : null;
            _enteredAt = Time.unscaledTime;
            _slidingIn = true;
            _slidingOut = false;
            _slideElapsed = 0f;
            _slideFrom = player.transform.position;
            _slideFromYaw = _currentYaw;

            try { player.halt(); } catch (Exception) { }
            try { player.deselectObject(true); } catch (Exception) { }
            try { HideHeldItemMethod?.Invoke(player, null); } catch (Exception) { }
            try
            {
                if (player.itemBeingDragged != null)
                    player.itemBeingDragged.stopDragging(false);
            }
            catch (Exception) { }

            player.immobilised = true;
            player.performingAction = true;
            YPosField?.SetValue(player, targetPos.y);
            if (player.Rigidbody != null)
            {
                player.Rigidbody.velocity = Vector3.zero;
                player.Rigidbody.angularVelocity = Vector3.zero;
                player.Rigidbody.isKinematic = true;
            }
            if (_body != null)
                _body.enabled = false;
            if (_legsRenderer != null)
                _legsRenderer.enabled = false;

            var animator = player.torsoAnimator;
            if (animator != null)
            {
                animator.AnimationCompleted = null;
                animator.AnimationEventTriggered = null;
                try { player.switchAniLibrary("PlayerNoneAnims"); } catch (Exception) { }
                animator.enabled = true;
                if (mode == Mode.Sitting)
                {
                    var idle = animator.GetClipByName("Idle");
                    if (idle != null && !idle.Empty)
                        animator.Play(idle);
                }
                else
                {
                    // It starts with him curled up on his side. The rest of it is getting up.
                    var clip = animator.GetClipByName("Sleep");
                    if (clip != null && !clip.Empty)
                    {
                        animator.Play(clip);
                        animator.SetFrame(0, false);
                        animator.Pause();
                    }
                }
            }
        }

        private void FinishStandUp()
        {
            var player = _player;
            if (player != null)
            {
                var animator = player.torsoAnimator;
                if (animator != null)
                {
                    animator.AnimationCompleted = _savedAnimCompleted;
                    animator.AnimationEventTriggered = _savedAnimEvent;
                    if (_savedLibrary != null)
                        animator.Library = _savedLibrary;
                    animator.Resume();
                    var idle = animator.GetClipByName("Idle");
                    if (idle != null && !idle.Empty)
                        animator.Play(idle);
                }
                if (_legsRenderer != null)
                    _legsRenderer.enabled = _wasLegsEnabled;
                if (_body != null)
                    _body.enabled = _wasColliderEnabled;
                if (player.Rigidbody != null)
                    player.Rigidbody.isKinematic = _wasKinematic;
                YPosField?.SetValue(player, _savedYPos);
                player.immobilised = false;
                player.performingAction = false;
                try { player.selectCurrentHotbarSlot(); } catch (Exception) { }
            }

            if (_promptOwned)
            {
                PluginServices.Presentation?.SetInteractionPrompt(null);
                _promptOwned = false;
            }

            _mode = Mode.None;
            _player = null;
            _furnitureId = string.Empty;
            _body = null;
            _legsRenderer = null;
            _savedLibrary = null;
            _savedAnimCompleted = null;
            _savedAnimEvent = null;
            _slidingIn = false;
            _slidingOut = false;
            if (_active == this)
                _active = null;
        }

        private bool FurnitureStillThere(CampaignProfile profile)
        {
            var furniture = PluginServices.Furniture;
            if (furniture == null || !furniture.TryGetFurniturePose(_furnitureId, profile, out var pos, out var yaw, out _))
                return false;
            return Mathf.Abs(pos.x - _furniturePos.x) < 1f
                && Mathf.Abs(pos.z - _furniturePos.z) < 1f
                && Mathf.Abs(Mathf.DeltaAngle(yaw, _furnitureYaw)) < 1f;
        }

        private Vector3 WayOff()
        {
            try
            {
                if (Core.isPointWalkable(_standAt))
                    return _standAt;
                var around = Core.getWalkablePointAround(_standAt);
                return around == Vector3.zero ? _standAt : new Vector3(around.x, _standAt.y, around.z);
            }
            catch (Exception)
            {
                return _standAt;
            }
        }

        private float DesiredLookYaw()
        {
            try
            {
                if (UiInput.ControllerMode && InputScript.Instance != null && InputScript.Instance.rewiredPlayer != null)
                {
                    var pad = InputScript.Instance.rewiredPlayer;
                    var stick = new Vector2(pad.GetAxisRaw("Cursor Horizontal"), pad.GetAxisRaw("Cursor Vertical"));
                    if (stick.sqrMagnitude > 0.04f)
                        return Mathf.Atan2(stick.x, stick.y) * Mathf.Rad2Deg;
                    return _currentYaw;
                }
                var mouse = Core.mouseWorldPosition();
                var dir = new Vector3(mouse.x - _targetPos.x, 0f, mouse.z - _targetPos.z);
                if (dir.sqrMagnitude > 1f)
                    return Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            }
            catch (Exception)
            {
                // Fallback to keeping the current facing.
            }
            return _currentYaw;
        }

        private static bool ShouldStandUp()
        {
            if (Input.GetKeyDown(KeyCode.W) || Input.GetKeyDown(KeyCode.A) || Input.GetKeyDown(KeyCode.S) || Input.GetKeyDown(KeyCode.D)
                || Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.DownArrow)
                || Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.RightArrow)
                || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.Escape)
                || Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1))
                return true;

            try
            {
                var pad = InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
                if (pad == null)
                    return false;
                if (Mathf.Abs(pad.GetAxisRaw("Move Horizontal")) > 0.25f || Mathf.Abs(pad.GetAxisRaw("Move Vertical")) > 0.25f)
                    return true;
                return pad.GetButtonDown("Use") || pad.GetButtonDown("A") || pad.GetButtonDown("B")
                    || pad.GetButtonDown("Run") || pad.GetButtonDown("Dodge");
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static Vector3 FrontOfStool(CampaignProfile profile, Vector3 at)
        {
            var best = Vector3.back;
            var closest = FurnitureFrontReach;
            var furniture = PluginServices.Catalog?.Furniture;
            if (furniture == null)
                return best;
            foreach (var piece in profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
            {
                if (piece == null)
                    continue;
                var definition = furniture.Find(piece.TypeId);
                if (definition == null || !definition.Used || (definition.Seats != null && definition.Seats.Count > 0))
                    continue;
                var standing = HideoutFurniturePolicy.Standing(profile, piece);
                var way = new Vector3(standing.WorldX - at.x, 0f, standing.WorldZ - at.z);
                if (way.magnitude >= closest || way.sqrMagnitude < 1f)
                    continue;
                closest = way.magnitude;
                best = way.normalized;
            }
            return best;
        }
    }

    [HarmonyPatch(typeof(Player), "ProcessAnims")]
    internal static class PlayerRestAnimsPatch
    {
        private static bool Prefix(Player __instance)
        {
            return !PlayerRestController.IsRestingPlayer(__instance);
        }
    }
}
