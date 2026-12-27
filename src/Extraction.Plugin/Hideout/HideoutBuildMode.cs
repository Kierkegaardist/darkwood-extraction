using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Placing a piece of furniture: a see-through copy follows the pointer, green where it may stand and red where it
    /// may not. The player can walk meanwhile, while clicks and every other action stay with the placement.
    /// </summary>
    internal sealed class HideoutBuildMode
    {
        private const float StationClearance = 24f;
        private const float TrapClearance = 24f;
        private const float QuarterTurn = 90f;
        private const float FineTurn = 15f;
        // Pieces may touch walls and each other.
        private const float Tolerance = 1.5f;
        private const float GhostY = 13f;
        // The visible wall stands 1 to 4 units in front of its body, and a trophy has to touch the visible one.
        private const float WallFace = 3f;
        private const float WallReach = 6f;
        private const float SnapReach = 90f;
        // How far the wall behind a trophy may be uneven.
        private const float WallUneven = 3f;
        // How close to a wall or neighbour a piece jumps to it.
        private const float Magnet = 13f;
        private static readonly float[] StepsBack = { 0f, 25f, 50f };
        private static readonly RaycastHit[] RayHits = new RaycastHit[32];

        private static readonly Color Free = new Color(0.45f, 1f, 0.45f, 0.62f);
        private static readonly Color Blocked = new Color(1f, 0.3f, 0.3f, 0.62f);
        private static readonly Collider[] Hits = new Collider[64];

        private GameObject _ghost;
        private BoxCollider _body;
        private tk2dBaseSprite[] _sprites = new tk2dBaseSprite[0];
        private Quaternion _baseRotation;
        private FurnitureDefinition _definition;
        private string _movedId;
        private float _yaw;
        private float _lastYaw;
        private bool _isNative;
        private List<ReservedFloor> _neighbours = new List<ReservedFloor>();
        private int _startFrame;
        private List<Vector2> _stations = new List<Vector2>();

        internal bool IsActive { get; private set; }

        /// <summary>What the player reads while placing.</summary>
        internal string Title { get; private set; } = string.Empty;
        internal string Problem { get; private set; } = string.Empty;

        internal FurnitureDefinition Definition
        {
            get { return _definition; }
        }

        internal string MovedId
        {
            get { return _movedId; }
        }

        internal Vector2 Spot { get; private set; }

        internal float Yaw
        {
            get { return _yaw; }
        }

        internal void BeginBuild(FurnitureDefinition definition)
        {
            Begin(definition, null, definition.DisplayName, _lastYaw, null);
        }

        internal void BeginMove(FurnitureDefinition definition, HideoutBuiltFurnitureRecord record, string label)
        {
            Begin(definition, record.FurnitureId, label, record.RotationY, null);
        }

        /// <summary>A piece that came with the house.</summary>
        internal void BeginMove(Item item)
        {
            var definition = HideoutFurnitureService.Describe(item);
            Begin(definition, PluginServices.Furniture.IdOf(item), definition.DisplayName, HideoutFurnitureService.HeadingOf(item), item);
        }

        /// <summary>The next new piece starts out turned like this.</summary>
        internal void TurnTo(float yaw)
        {
            _lastYaw = yaw;
        }

        private void Begin(FurnitureDefinition definition, string movedId, string title, float yaw, Item native)
        {
            Cancel();
            try
            {
                var prefab = native != null ? native.gameObject : Resources.Load<GameObject>("Prefabs/" + definition.Prefab);
                if (prefab == null)
                    throw new InvalidOperationException("missing prefab " + definition.Prefab);
                _baseRotation = native != null ? Quaternion.AngleAxis(-yaw, Vector3.up) * prefab.transform.rotation : HideoutFurnitureService.BaseRotation(prefab, definition);
                _isNative = native != null;
                _ghost = HideoutProjectionService.CreateGhost(prefab, "BuildGhost");
                _ghost.transform.localScale = FurnitureDisplay.Stretch(definition, _ghost.transform.localScale);
                _ghost.transform.rotation = _baseRotation;
                HideoutProjectionService.CenterOn(_ghost, Vector2.zero);
                HideoutFurnitureService.FitBody(_ghost, definition, Vector2.zero);
                _body = _ghost.GetComponent<BoxCollider>();
                if (_body != null)
                    _body.enabled = false;
                else
                    throw new InvalidOperationException(definition.Prefab + " has no body");
                _definition = definition;
                _movedId = movedId;
                _yaw = yaw;
                _startFrame = Time.frameCount;
                Title = title;
                _stations = UObject.FindObjectsOfType<ExtractionInteractable>()
                    .Where(marker => movedId == null || PluginServices.Furniture == null || !PluginServices.Furniture.IsPartOf(marker.transform, movedId))
                    .Select(marker => new Vector2(marker.transform.position.x, marker.transform.position.z)).ToList();
                _neighbours = PluginServices.Furniture != null ? PluginServices.Furniture.Boxes(movedId) : new List<ReservedFloor>();
                var player = Player.Instance;
                if (player != null)
                    player.deselectObject(true);
                IsActive = true;
                InputGate.Placing = true;
                var spot = Follow();
                FurnitureDisplay.Attach(_ghost, definition, spot, _yaw, null, true);
                _sprites = _ghost.GetComponentsInChildren<tk2dBaseSprite>();
                Follow();
            }
            catch
            {
                Cancel();
                throw;
            }
        }

        internal void Cancel()
        {
            if (_ghost != null)
                UObject.Destroy(_ghost);
            _ghost = null;
            _body = null;
            _sprites = new tk2dBaseSprite[0];
            _definition = null;
            _movedId = null;
            Title = string.Empty;
            Problem = string.Empty;
            if (IsActive)
                InputGate.EndPlacing();
            IsActive = false;
        }

        /// <summary>Runs once per frame while placing. Returns true when the piece has been put down.</summary>
        internal bool Tick(bool overUi)
        {
            if (!IsActive)
                return false;
            if (_ghost == null)
            {
                Cancel();
                return false;
            }
            // The click or key that started it is still being read.
            var fresh = Time.frameCount > _startFrame + 1;
            if (BuilderInput.GetKeyDown(KeyCode.R) || UiInput.PadDown("RB"))
                _yaw += QuarterTurn;
            else if (UiInput.PadDown("LB"))
                _yaw -= QuarterTurn;
            if (BuilderInput.GetKeyDown(KeyCode.E))
                _yaw += FineTurn;
            else if (BuilderInput.GetKeyDown(KeyCode.Q))
                _yaw -= FineTurn;
            _yaw = Mathf.Repeat(_yaw, 360f);

            var spot = Follow();
            if (!fresh || overUi || Problem.Length > 0 || !(BuilderInput.GetMouseButtonDown(0) || UiInput.PadDown("A")))
                return false;

            var typeId = _definition.TypeId;
            var movedId = _movedId;
            var yaw = _yaw;
            var definition = _definition;
            var native = _isNative;
            var at = _ghost.transform.position;
            if (movedId == null)
                _lastYaw = yaw;
            // Gone before the real piece appears in its place.
            _ghost.SetActive(false);
            Cancel();
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            if (native)
                coordinator?.RequestMoveNativeFurniture(movedId, definition, new Vector2(at.x, at.z), yaw, spot);
            else if (movedId != null)
                coordinator?.RequestMoveFurniture(movedId, spot.x, spot.y, yaw);
            else
                coordinator?.RequestBuildFurniture(typeId, spot.x, spot.y, yaw);
            return true;
        }

        private Vector2 Follow()
        {
            var spot = Pointer();
            spot = new Vector2(Mathf.Round(spot.x), Mathf.Round(spot.y));
            if (_definition.NeedsWall)
                SnapToWall(ref spot);
            else if (!_definition.Flat && !UiInput.ControllerMode && !BuilderInput.GetKey(KeyCode.LeftAlt))
            {
                var near = HideoutBuildPolicy.Snap(HideoutStructurePolicy.PlanOf(PluginServices.Coordinator?.CurrentProfile), _definition, spot.x, spot.y, _yaw, _neighbours, Magnet);
                spot = new Vector2(near[0], near[1]);
            }
            _ghost.transform.rotation = Quaternion.Euler(0f, _yaw, 0f) * _baseRotation;
            _ghost.transform.position = new Vector3(spot.x, GhostY, spot.y);
            HideoutProjectionService.CenterOn(_ghost, spot);
            Spot = spot;
            Problem = FindProblem(spot);
            var color = Problem.Length == 0 ? Free : Blocked;
            foreach (var sprite in _sprites)
            {
                if (sprite != null)
                    sprite.color = color;
            }
            return spot;
        }

        /// <summary>
        /// Puts the back of the piece flat on the nearest wall, facing the room. The pointer may also be on the wall itself.
        /// Without a wall nearby the piece stays at the pointer.
        /// </summary>
        private void SnapToWall(ref Vector2 spot)
        {
            var best = SnapReach;
            var found = spot;
            for (var quarter = 0; quarter < 4; quarter++)
            {
                var yaw = quarter * QuarterTurn;
                var turn = Quaternion.Euler(0f, yaw, 0f);
                var back = turn * Vector3.forward;
                var side = turn * Vector3.right * (_definition.Width * 0.45f);
                foreach (var step in StepsBack)
                {
                    var from = new Vector3(spot.x, 0f, spot.y) - back * step;
                    // Not from inside of a wall: its other side belongs to another room.
                    if (InsideWall(from))
                        continue;
                    float middle, left, right;
                    if (!TryFindWall(from, back, step + SnapReach, out middle) || !TryFindWall(from - side, back, step + SnapReach, out left)
                        || !TryFindWall(from + side, back, step + SnapReach, out right))
                        break;
                    var near = Mathf.Min(middle, Mathf.Min(left, right));
                    if (Mathf.Max(middle, Mathf.Max(left, right)) - near > WallUneven)
                        break;
                    var away = Mathf.Abs(near - step);
                    if (away < best)
                    {
                        best = away;
                        var at = from + back * (near - WallFace - _definition.Depth * 0.5f);
                        found = new Vector2(at.x, at.z);
                        _yaw = yaw;
                    }
                    break;
                }
            }
            spot = found;
        }

        private static bool InsideWall(Vector3 point)
        {
            var count = Physics.OverlapSphereNonAlloc(point, 1f, Hits, HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
            for (var i = 0; i < count; i++)
            {
                if (IsWall(Hits[i]))
                    return true;
            }
            return false;
        }

        private static bool TryFindWall(Vector3 from, Vector3 direction, float reach, out float distance)
        {
            distance = float.MaxValue;
            var count = Physics.RaycastNonAlloc(from, direction, RayHits, reach, HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
            for (var i = 0; i < count; i++)
            {
                if (RayHits[i].distance < distance && IsWall(RayHits[i].collider))
                    distance = RayHits[i].distance;
            }
            return distance < float.MaxValue;
        }

        internal static Vector2 Pointer()
        {
            if (UiInput.ControllerMode && CamMain.Instance != null)
            {
                // The camera is moved instead of a pointer.
                var middle = CamMain.Instance.transform.position;
                return new Vector2(middle.x, middle.z);
            }
            var world = CamMain.Instance.GetComponent<Camera>().ScreenToWorldPoint(BuilderInput.Pointer);
            return new Vector2(world.x, world.z);
        }

        private string FindProblem(Vector2 spot)
        {
            var catalog = PluginServices.Catalog;
            var error = HideoutBuildPolicy.FindFloorError(catalog?.Furniture, HideoutStructurePolicy.PlanOf(PluginServices.Coordinator?.CurrentProfile), _definition, spot.x, spot.y, _yaw,
                HideoutMessPolicy.Reserved(PluginServices.Coordinator?.CurrentProfile));
            if (error.Length > 0)
                return error;

            // The body lies flat with the art: its local Z is the height.
            var scale = _body.transform.lossyScale;
            var half = Vector3.Scale(_body.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))) * 0.5f;
            half = new Vector3(Mathf.Max(1f, half.x - Tolerance), Mathf.Max(1f, half.y - Tolerance), 20f);
            var rotation = _body.transform.rotation;
            var center = _body.transform.TransformPoint(_body.center);
            center.y = 0f;

            var furniture = PluginServices.Furniture;
            var count = Physics.OverlapBoxNonAlloc(center, half, Hits, rotation, HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
            for (var i = 0; i < count; i++)
            {
                // Only walls are in the way of a rug.
                if (_definition.Flat && !IsWall(Hits[i]))
                    continue;
                if (Hits[i].GetComponentInParent<Player>() == null && (_movedId == null || furniture == null || !furniture.IsPartOf(Hits[i].transform, _movedId)))
                    return "NO ROOM";
            }
            if (_definition.NeedsWall)
            {
                var behind = center + rotation * new Vector3(0f, half.y + WallReach * 0.5f, 0f);
                behind.y = 0f;
                count = Physics.OverlapBoxNonAlloc(behind, new Vector3(half.x * 0.5f, WallReach * 0.5f, 20f), Hits, rotation,
                    HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
                if (!Hits.Take(count).Any(IsWall))
                    return "NEEDS WALL";
            }

            if (!_definition.Flat && _stations.Any(s => Gap(center, half, rotation, s.x, s.y) < StationClearance))
                return "STATION";
            var traps = PluginServices.Coordinator?.CurrentProfile?.Hideout?.PlacedTraps;
            if (traps != null && traps.Any(t => t != null && Gap(center, half, rotation, t.WorldX, t.WorldZ) < TrapClearance))
                return "TRAP";
            return string.Empty;
        }

        /// <summary>What stands in the hideout without the campaign knowing where: native furniture and people.
        /// The player is moved out of the way instead.</summary>
        internal static List<PlanObstacle> Scenery()
        {
            var found = new List<PlanObstacle>();
            var view = PluginServices.StructureView;
            if (view == null || !view.IsActive)
                return found;
            var area = view.Bounds(HideoutStructureView.WalkMargin + 400f);
            var hits = Physics.OverlapBox(new Vector3(area.center.x, 0f, area.center.y), new Vector3(area.width / 2f, 60f, area.height / 2f), Quaternion.identity,
                HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
            foreach (var hit in hits)
            {
                if (hit.name == HideoutStructureView.WallName || hit.GetComponentInParent<Door>() != null || hit.GetComponentInParent<Window>() != null
                    || hit.GetComponentInParent<Player>() != null || PluginServices.Furniture?.IsBuilt(hit.transform) == true)
                    continue;
                var item = hit.GetComponentInParent<Item>();
                found.Add(Obstacle(hit.GetComponentInParent<Character>() != null ? "PERSON" : item != null ? "FURNITURE" : "TREE", hit.bounds, item != null));
            }
            return found;
        }

        private static PlanObstacle Obstacle(string label, Bounds at, bool needsFloor)
        {
            return new PlanObstacle { Label = label, X0 = at.min.x, X1 = at.max.x, Z0 = at.min.z, Z1 = at.max.z, Movable = true, NeedsFloor = needsFloor };
        }

        internal static bool IsWall(Collider hit)
        {
            return hit.GetComponentInParent<Item>() == null && hit.GetComponentInParent<Character>() == null && hit.GetComponentInParent<Player>() == null
                && hit.GetComponentInParent<Door>() == null && hit.GetComponentInParent<Window>() == null;
        }

        private static float Gap(Vector3 center, Vector3 half, Quaternion rotation, float x, float z)
        {
            var local = Quaternion.Inverse(rotation) * new Vector3(x - center.x, 0f, z - center.z);
            var dx = Mathf.Max(0f, Mathf.Abs(local.x) - half.x);
            var dy = Mathf.Max(0f, Mathf.Abs(local.y) - half.y);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }

    /// <summary>While placing, the native input is reduced to walking and looking around.</summary>
    internal static class PlacementWalk
    {
        private static readonly AccessTools.FieldRef<Player, Vector3> Movement = AccessTools.FieldRefAccess<Player, Vector3>("inputMovement");
        private static readonly AccessTools.FieldRef<Player, Vector3> Rotation = AccessTools.FieldRefAccess<Player, Vector3>("inputRotation");

        internal static void Read(Player player)
        {
            if (BuilderCamera.IsActive)
            {
                Movement(player) = Vector3.zero;
                Rotation(player) = Vector3.zero;
                return;
            }
            var input = InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
            if (input == null)
                return;
            var walk = new Vector3(input.GetAxisRaw("Move Horizontal"), 0f, input.GetAxisRaw("Move Vertical"));
            if (UiInput.ControllerMode)
            {
                Rotation(player) = new Vector3(input.GetAxisRaw("Cursor Horizontal"), 0f, input.GetAxisRaw("Cursor Vertical"));
            }
            else
            {
                if (player.relativeControls)
                    walk = Quaternion.Euler(0f, player.transform.eulerAngles.y, 0f) * walk;
                var pointer = Core.mouseWorldPosition();
                pointer.y = 0f;
                Rotation(player) = pointer - player.transform.position;
            }
            Movement(player) = player.invertControls ? -walk : walk;
        }
    }
}
