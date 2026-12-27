using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>Takes the camera off the player: free panning, zoom, and the whole house in view instead of a cone.</summary>
    internal sealed class BuilderCamera
    {
        private const float MinZoom = 0.3f;
        private const float MaxZoom = 1.4f;
        private const float StartZoom = 0.55f;
        private const float PanSpeed = 1000f;
        private const float PanMargin = 500f;
        private const float Smooth = 5f;
        private const float RefreshDistance = 250f;
        private const float ViewRadius = 7000f;
        private const float OverviewMargin = 120f;
        // The bars at the top and bottom cover the rest.
        private const float OverviewPart = 0.62f;
        private const float OverviewDown = 0.11f;

        private struct LightState
        {
            internal Light2D Light;
            internal float Radius;
            internal float Cone;
            internal LayerMask Shadows;
        }

        private GameObject _target;
        private Transform _previousTarget;
        private float _previousSmooth;
        private List<tk2dCamera> _cameras = new List<tk2dCamera>();
        private readonly List<LightState> _lights = new List<LightState>();
        private float _zoom;
        private float _wantedZoom;
        private Vector3 _refreshedAt;
        private Vector3 _dragFrom;
        private bool _dragging;
        private bool _overview;
        private float _zoomBefore;
        private Vector3 _before;

        /// <summary>While set, the game does not narrow the player's view.</summary>
        internal static bool IsActive { get; private set; }

        internal void Enter(Vector3 at)
        {
            Exit();
            var camera = CamMain.Instance;
            if (camera == null)
                return;
            _target = new GameObject("DWX_BuildCamera");
            _target.transform.position = at;
            _previousTarget = camera.followTarget;
            _previousSmooth = camera.smoothAmount;
            camera.followTarget = _target.transform;
            camera.smoothAmount = Smooth;
            _cameras = camera.GetComponentsInChildren<tk2dCamera>(true).ToList();
            _zoom = 1f;
            _wantedZoom = StartZoom;
            _refreshedAt = at;
            var player = Player.Instance;
            // The view of the player and the light around them, which shows the rooms as they are.
            foreach (var light in player != null ? player.GetComponentsInChildren<Light2D>() : new Light2D[0])
            {
                if (light.name != "PlayerFOVLight" && light.name != "PlayerFOVLightDot" && light.name != "PlayerLightDot")
                    continue;
                _lights.Add(new LightState { Light = light, Radius = light.LightRadius, Cone = light.LightConeAngle, Shadows = light.ShadowLayer });
            }
            IsActive = true;
            LightUp();
        }

        internal void Exit()
        {
            if (!IsActive)
                return;
            IsActive = false;
            _dragging = _overview = false;
            var camera = CamMain.Instance;
            if (camera != null)
            {
                camera.followTarget = _previousTarget;
                camera.smoothAmount = _previousSmooth;
            }
            SetZoom(1f);
            foreach (var state in _lights.Where(s => s.Light != null))
            {
                state.Light.LightRadius = state.Radius;
                state.Light.LightConeAngle = state.Cone;
                state.Light.ShadowLayer = state.Shadows;
            }
            _lights.Clear();
            if (_target != null)
                UObject.Destroy(_target);
            _target = null;
            if (Player.Instance != null)
                WorldGrid.Instance?.refreshPosition(Player.Instance.transform.position, true, true);
        }

        /// <summary>The whole house above the bar, and back to the picture before.</summary>
        internal void ToggleOverview()
        {
            var view = PluginServices.StructureView;
            var camera = CamMain.Instance != null ? CamMain.Instance.GetComponent<Camera>() : null;
            if (!IsActive || _target == null || camera == null || view == null)
                return;
            if (_overview)
            {
                _overview = false;
                _wantedZoom = _zoomBefore;
                _target.transform.position = _before;
                return;
            }
            var area = view.Bounds(OverviewMargin);
            float height = (camera.ScreenToWorldPoint(new Vector3(0f, Screen.height, 0f)) - camera.ScreenToWorldPoint(Vector3.zero)).z * _zoom;
            var width = height * Screen.width / Screen.height;
            _overview = true;
            _zoomBefore = _wantedZoom;
            _before = _target.transform.position;
            _wantedZoom = Mathf.Clamp(Mathf.Min(width / area.width, height * OverviewPart / area.height), MinZoom, MaxZoom);
            _target.transform.position = new Vector3(area.center.x, 0f, area.center.y - height / _wantedZoom * OverviewDown);
        }

        internal void Tick(Vector2 pan, bool overUi)
        {
            if (!IsActive || _target == null)
                return;
            LightUp();
            var step = Mathf.Min(0.05f, Time.unscaledDeltaTime);
            var at = _target.transform.position + new Vector3(pan.x, 0f, pan.y) * (PanSpeed * step / Mathf.Max(0.35f, _zoom));

            if (BuilderInput.GetMouseButtonDown(2) && !overUi)
            {
                _dragging = true;
                _dragFrom = BuilderInput.Pointer;
            }
            if (!BuilderInput.GetMouseButton(2))
                _dragging = false;
            if (_dragging)
            {
                var camera = CamMain.Instance.GetComponent<Camera>();
                var moved = camera.ScreenToWorldPoint(_dragFrom) - camera.ScreenToWorldPoint(BuilderInput.Pointer);
                at += new Vector3(moved.x, 0f, moved.z);
                _dragFrom = BuilderInput.Pointer;
            }

            var view = PluginServices.StructureView;
            if (view != null && view.IsActive)
            {
                var area = view.Bounds(PanMargin);
                at.x = Mathf.Clamp(at.x, area.xMin, area.xMax);
                at.z = Mathf.Clamp(at.z, area.yMin, area.yMax);
            }
            _target.transform.position = at;

            var wheel = overUi ? 0f : Input.mouseScrollDelta.y;
            if (Mathf.Abs(wheel) > 0.01f || _dragging || pan != Vector2.zero)
                _overview = false;
            if (Mathf.Abs(wheel) > 0.01f)
                _wantedZoom = Mathf.Clamp(_wantedZoom * (wheel > 0f ? 1.13f : 1f / 1.13f), MinZoom, MaxZoom);
            _zoom = Mathf.Lerp(_zoom, _wantedZoom, 1f - Mathf.Exp(-12f * step));
            SetZoom(_zoom);

            // Things far from the player are switched off by the game.
            if ((at - _refreshedAt).sqrMagnitude > RefreshDistance * RefreshDistance)
            {
                _refreshedAt = at;
                WorldGrid.Instance?.refreshPosition(at, true);
            }
        }

        /// <summary>Again every frame, as the game sets the lights of the player anew whenever their inventory changes.</summary>
        private void LightUp()
        {
            foreach (var light in _lights.Select(s => s.Light).Where(l => l != null))
            {
                if (light.LightRadius != ViewRadius)
                    light.LightRadius = ViewRadius;
                if (light.ShadowLayer.value != 0)
                    light.ShadowLayer = 0;
                if (light.LightConeAngle != 360f)
                    light.LightConeAngle = 360f;
            }
        }

        private void SetZoom(float zoom)
        {
            var full = (Controller.Instance != null ? Controller.Instance.cameraZoom : 1f) * zoom;
            foreach (var camera in _cameras)
            {
                if (camera != null && !Mathf.Approximately(camera.ZoomFactor, full))
                    camera.ZoomFactor = full;
            }
        }
    }

    [HarmonyPatch(typeof(Player), "getFOVAngle", new System.Type[0])]
    internal static class PlayerFovPatch
    {
        private static bool Prefix()
        {
            return !BuilderCamera.IsActive;
        }
    }
}
