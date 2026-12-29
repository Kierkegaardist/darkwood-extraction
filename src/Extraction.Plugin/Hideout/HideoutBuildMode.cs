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
    /// <summary>A piece to be put down, alone or as part of a group.</summary>
    internal sealed class BuilderPiece
    {
        internal FurnitureDefinition Definition;
        /// <summary>Null for a new piece.</summary>
        internal string MovedId;
        /// <summary>Only for furniture that came with the house.</summary>
        internal Item Native;
        /// <summary>From the middle of the group.</summary>
        internal Vector2 Offset;
        /// <summary>How it stands in the group. A single piece is turned by the placement alone.</summary>
        internal float Yaw;
    }

    /// <summary>
    /// Placing a piece of furniture: see-through copies follow the pointer, green where it may stand and red where it
    /// may not. The player can walk meanwhile, while clicks and every other action stay with the placement.
    /// </summary>
    internal sealed class HideoutBuildMode
    {
        private const float StationClearance = 24f;
        private const float TrapClearance = 24f;
        private const float QuarterTurn = 90f;
        private const float FineTurn = 15f;
        // Pieces may touch walls and each other.
        private const float Tolerance = 4f;
        private const float GhostY = 13f;
        // The visible wall stands 1 to 4 units in front of its body, and a trophy has to touch the visible one.
        private const float WallFace = 3f;
        private const float WallReach = 6f;
        private const float SnapReach = 90f;
        // How far the wall behind a trophy may be uneven.
        private const float WallUneven = 3f;
        // How close to a wall or neighbour a piece jumps to it.
        private const float Magnet = 13f;
        private const int CheckFrames = 15;
        private static readonly float[] StepsBack = { 0f, 25f, 50f };
        private static readonly RaycastHit[] RayHits = new RaycastHit[32];

        private static readonly Color Free = new Color(0.45f, 1f, 0.45f, 0.62f);
        private static readonly Color Blocked = new Color(1f, 0.3f, 0.3f, 0.62f);
        private static readonly Collider[] Hits = new Collider[64];

        /// <summary>One see-through piece. Its place and yaw are those within the group; a single piece has none.</summary>
        internal sealed class Ghost
        {
            internal GameObject Object;
            internal BoxCollider Body;
            internal tk2dBaseSprite[] Sprites = new tk2dBaseSprite[0];
            internal Quaternion BaseRotation;
            internal BuilderPiece Piece;
        }

        private readonly List<Ghost> _ghosts = new List<Ghost>();
        private FurnitureDefinition _definition;
        private float _yaw;
        private float _lastYaw;
        private bool _isGroup;
        private Vector2 _grab;
        private Vector2 _checkedSpot;
        private float _checkedYaw;
        private int _checkedFrame;
        private List<ReservedFloor> _neighbours = new List<ReservedFloor>();
        private int _startFrame;
        private List<Vector2> _stations = new List<Vector2>();

        internal bool IsActive { get; private set; }

        /// <summary>What the player reads while placing.</summary>
        internal string Title { get; private set; } = string.Empty;
        internal string Problem { get; private set; } = string.Empty;

        /// <summary>Of a single piece, or null.</summary>
        internal FurnitureDefinition Definition
        {
            get { return _definition; }
        }

        internal string MovedId
        {
            get { return _isGroup || _ghosts.Count == 0 ? null : _ghosts[0].Piece.MovedId; }
        }

        internal Vector2 Spot { get; private set; }

        internal float Yaw
        {
            get { return _yaw; }
        }

        /// <summary>Something that already stands in the house.</summary>
        internal bool IsMoving
        {
            get { return _ghosts.Count > 0 && _ghosts[0].Piece.MovedId != null; }
        }

        internal bool IsGroup
        {
            get { return _isGroup; }
        }

        internal void BeginBuild(FurnitureDefinition definition)
        {
            Begin(new[] { new BuilderPiece { Definition = definition } }, definition.DisplayName, _lastYaw, null);
        }

        internal void BeginMove(FurnitureDefinition definition, HideoutBuiltFurnitureRecord record, string label)
        {
            var yaw = PluginServices.Furniture?.LiveYaw(record.FurnitureId) ?? record.RotationY;
            Begin(new[] { new BuilderPiece { Definition = definition, MovedId = record.FurnitureId } }, label, yaw, null);
        }

        /// <summary>A piece that came with the house.</summary>
        internal void BeginMove(Item item)
        {
            var definition = HideoutFurnitureService.Describe(item);
            Begin(new[] { new BuilderPiece { Definition = definition, MovedId = PluginServices.Furniture.IdOf(item), Native = item } },
                definition.DisplayName, HideoutFurnitureService.HeadingOf(item), null);
        }

        /// <summary>Several pieces that keep their places to each other.</summary>
        /// <param name="grab">From the pointer to the middle of the group.</param>
        internal void BeginGroup(List<BuilderPiece> pieces, string label, Vector2 grab, float turn)
        {
            Begin(pieces, label, turn, grab);
        }

        /// <summary>The next new piece starts out turned like this.</summary>
        internal void TurnTo(float yaw)
        {
            _lastYaw = yaw;
        }

        private void Begin(IEnumerable<BuilderPiece> pieces, string title, float yaw, Vector2? grab)
        {
            Cancel();
            try
            {
                foreach (var piece in pieces)
                    _ghosts.Add(MakeGhost(piece, piece.Native != null && grab == null ? yaw : piece.Yaw));
                _isGroup = grab.HasValue;
                _grab = grab ?? Vector2.zero;
                _definition = _isGroup ? null : _ghosts[0].Piece.Definition;
                _yaw = yaw;
                _startFrame = Time.frameCount;
                _checkedFrame = 0;
                Title = title;
                var furniture = PluginServices.Furniture;
                _stations = UObject.FindObjectsOfType<ExtractionInteractable>().Where(marker => marker.GetComponentInParent<NPC>() != null && !IsMoved(marker.transform))
                    .Select(marker => new Vector2(marker.transform.position.x, marker.transform.position.z)).ToList();
                _neighbours = furniture != null ? furniture.Boxes(_ghosts.Select(g => g.Piece.MovedId).Where(id => id != null).ToList()) : new List<ReservedFloor>();
                var player = Player.Instance;
                if (player != null)
                    player.deselectObject(true);
                IsActive = true;
                InputGate.Placing = true;
                var spot = Follow();
                foreach (var ghost in _ghosts)
                {
                    FurnitureDisplay.Attach(ghost.Object, ghost.Piece.Definition, SpotOf(ghost, spot), _yaw + ghost.Piece.Yaw, null, true);
                    ghost.Sprites = ghost.Object.GetComponentsInChildren<tk2dBaseSprite>();
                    if (HideoutBuildPolicy.IsUpgrade(ghost.Piece.Definition))
                        ghost.Sprites = ghost.Sprites.Where(s => s.GetComponentInParent<FurnitureDisplay>() != null).ToArray();
                }
                _checkedFrame = 0;
                Follow();
            }
            catch
            {
                Cancel();
                throw;
            }
        }

        internal static Ghost MakeGhost(BuilderPiece piece, float yaw)
        {
            var definition = piece.Definition = HideoutBuildPolicy.AsStanding(piece.Definition, PluginServices.CampaignStore?.Current);
            var prefab = piece.Native != null ? piece.Native.gameObject : Resources.Load<GameObject>("Prefabs/" + definition.Prefab);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + definition.Prefab);
            var ghost = new Ghost
            {
                Piece = piece,
                BaseRotation = piece.Native != null ? Quaternion.AngleAxis(-yaw, Vector3.up) * prefab.transform.rotation : HideoutFurnitureService.BaseRotation(prefab, definition),
                Object = HideoutProjectionService.CreateGhost(prefab, "BuildGhost")
            };
            try
            {
                ghost.Object.transform.localScale = FurnitureDisplay.Stretch(definition, ghost.Object.transform.localScale);
                ghost.Object.transform.rotation = ghost.BaseRotation;
                HideoutProjectionService.CenterOn(ghost.Object, Vector2.zero);
                HideoutFurnitureService.FitBody(ghost.Object, definition, ghost.BaseRotation, Vector2.zero);
                ghost.Body = ghost.Object.GetComponent<BoxCollider>();
                if (ghost.Body == null)
                    throw new InvalidOperationException(definition.Prefab + " has no body");
                ghost.Body.enabled = false;
                return ghost;
            }
            catch
            {
                UObject.Destroy(ghost.Object);
                throw;
            }
        }

        internal void Cancel()
        {
            foreach (var ghost in _ghosts)
            {
                if (ghost.Object != null)
                    UObject.Destroy(ghost.Object);
            }
            _ghosts.Clear();
            _definition = null;
            _isGroup = false;
            Title = string.Empty;
            Problem = string.Empty;
            if (IsActive)
                InputGate.EndPlacing();
            IsActive = false;
        }

        private bool IsMoved(Transform part)
        {
            var furniture = PluginServices.Furniture;
            return furniture != null && _ghosts.Any(g => g.Piece.MovedId != null && furniture.IsPartOf(part, g.Piece.MovedId));
        }

        private Vector2 SpotOf(Ghost ghost, Vector2 spot)
        {
            var offset = HideoutBuildPolicy.Turn(ghost.Piece.Offset.x, ghost.Piece.Offset.y, _yaw);
            return spot + new Vector2(offset[0], offset[1]);
        }

        /// <summary>Runs once per frame while placing. Returns true when the piece has been put down.</summary>
        internal bool Tick(bool overUi)
        {
            if (!IsActive)
                return false;
            if (_ghosts.Any(g => g.Object == null))
            {
                Cancel();
                return false;
            }
            // The click or key that started it is still being read.
            var fresh = Time.frameCount > _startFrame + 1;
            if (ModKeys.Down(ModKey.Turn) || UiInput.PadDown("RB"))
                _yaw += QuarterTurn;
            else if (UiInput.PadDown("LB"))
                _yaw -= QuarterTurn;
            if (ModKeys.Down(ModKey.TurnRight))
                _yaw += FineTurn;
            else if (ModKeys.Down(ModKey.TurnLeft))
                _yaw -= FineTurn;
            _yaw = Mathf.Repeat(_yaw, 360f);

            var spot = Follow();
            if (!fresh || overUi || Problem.Length > 0 || !(BuilderInput.GetMouseButtonDown(0) || UiInput.PadDown("A")))
                return false;

            if (_isGroup)
            {
                // Someone may have walked in since the last look.
                _checkedFrame = 0;
                Follow();
                if (Problem.Length > 0)
                    return false;
            }
            else if (MovedId == null)
                _lastYaw = _yaw;
            var isGroup = _isGroup;
            var isCopy = _ghosts[0].Piece.MovedId == null;
            var isNative = _ghosts[0].Piece.Native != null;
            var spots = _ghosts.Select(g =>
            {
                var at = SpotOf(g, spot);
                return new GroupSpot
                {
                    FurnitureId = g.Piece.MovedId, TypeId = g.Piece.Definition.TypeId, Body = g.Piece.Native != null ? g.Piece.Definition : null,
                    X = at.x, Z = at.y, Yaw = Mathf.Repeat(_yaw + g.Piece.Yaw, 360f), ObjectX = g.Object.transform.position.x, ObjectZ = g.Object.transform.position.z
                };
            }).ToList();
            // Gone before the real piece appears in its place.
            foreach (var ghost in _ghosts)
                ghost.Object.SetActive(false);
            Cancel();
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            var one = spots[0];
            if (isGroup)
                coordinator?.RequestPlaceGroup(spots, isCopy);
            else if (isNative)
                coordinator?.RequestMoveNativeFurniture(one.FurnitureId, one.Body, new Vector2(one.ObjectX, one.ObjectZ), one.Yaw, new Vector2(one.X, one.Z));
            else if (!isCopy)
                coordinator?.RequestMoveFurniture(one.FurnitureId, one.X, one.Z, one.Yaw);
            else
                coordinator?.RequestBuildFurniture(one.TypeId, one.X, one.Z, one.Yaw);
            return true;
        }

        private Vector2 Follow()
        {
            var spot = Pointer() + _grab;
            spot = new Vector2(Mathf.Round(spot.x), Mathf.Round(spot.y));
            var free = UiInput.ControllerMode || BuilderInput.GetKey(KeyCode.LeftAlt);
            if (_isGroup)
            {
                if (!free)
                    SnapGroup(ref spot);
            }
            else if (_definition.NeedsWall)
                SnapToWall(_definition, ref spot, ref _yaw, false);
            else if (!_definition.Flat && !free)
            {
                var near = HideoutBuildPolicy.Snap(HideoutStructurePolicy.PlanOf(PluginServices.Coordinator?.CurrentProfile), _definition, spot.x, spot.y, _yaw, _neighbours, Magnet);
                spot = new Vector2(near[0], near[1]);
            }
            foreach (var ghost in _ghosts)
            {
                var at = SpotOf(ghost, spot);
                MoveGhost(ghost, at, _yaw + ghost.Piece.Yaw);
            }
            Spot = spot;
            // Many pieces are only looked at again when they have moved, or now and then for people walking about.
            if (_isGroup && _checkedFrame > 0 && _checkedSpot == spot && _checkedYaw == _yaw && Time.frameCount < _checkedFrame + CheckFrames)
                return spot;
            _checkedFrame = Time.frameCount;
            _checkedSpot = spot;
            _checkedYaw = _yaw;
            Problem = string.Empty;
            var plan = HideoutStructurePolicy.PlanOf(PluginServices.Coordinator?.CurrentProfile);
            foreach (var ghost in _ghosts)
            {
                var problem = FindProblem(ghost, SpotOf(ghost, spot), _yaw + ghost.Piece.Yaw, plan);
                if (Problem.Length == 0)
                    Problem = problem;
                TintGhost(ghost, problem.Length == 0);
            }
            return spot;
        }

        private static void MoveGhost(Ghost ghost, Vector2 at, float yaw)
        {
            ghost.Object.transform.rotation = Quaternion.Euler(0f, yaw, 0f) * ghost.BaseRotation;
            ghost.Object.transform.position = new Vector3(at.x, GhostY, at.y);
            HideoutProjectionService.CenterOn(ghost.Object, at);
        }

        private static void TintGhost(Ghost ghost, bool isFree)
        {
            foreach (var sprite in ghost.Sprites)
            {
                if (sprite != null)
                    sprite.color = isFree ? Free : Blocked;
            }
        }

        /// <summary>For pieces that something else than this placement moves about.</summary>
        internal static void PutGhost(Ghost ghost, Vector2 at, float yaw, bool isFree)
        {
            MoveGhost(ghost, at, yaw);
            TintGhost(ghost, isFree);
        }

        /// <summary>
        /// What hangs on a wall takes the others along to it. Without that the outer edge of all pieces together goes to walls
        /// and neighbours, as that of a single one does.
        /// </summary>
        private void SnapGroup(ref Vector2 spot)
        {
            var hung = _ghosts.Find(g => g.Piece.Definition.NeedsWall);
            if (hung != null)
            {
                Vector2 from = SpotOf(hung, spot), to = from;
                var yaw = _yaw + hung.Piece.Yaw;
                if (SnapToWall(hung.Piece.Definition, ref to, ref yaw, true))
                {
                    spot += to - from;
                    return;
                }
            }
            var middle = spot;
            var boxes = _ghosts.Select(g =>
            {
                var at = SpotOf(g, middle);
                return HideoutBuildPolicy.Around(g.Piece.Definition, at.x, at.y, _yaw + g.Piece.Yaw);
            }).ToList();
            float x0 = boxes.Min(b => b.X0), x1 = boxes.Max(b => b.X1), z0 = boxes.Min(b => b.Z0), z1 = boxes.Max(b => b.Z1);
            var box = new FurnitureDefinition { Width = x1 - x0, Depth = z1 - z0 };
            float x = (x0 + x1) / 2f, z = (z0 + z1) / 2f;
            var near = HideoutBuildPolicy.Snap(HideoutStructurePolicy.PlanOf(PluginServices.Coordinator?.CurrentProfile), box, x, z, 0f, _neighbours, Magnet);
            spot += new Vector2(near[0] - x, near[1] - z);
        }

        /// <summary>
        /// Puts the back of the piece flat on the nearest wall, facing the room. The pointer may also be on the wall itself.
        /// Without a wall nearby the piece stays at the pointer.
        /// </summary>
        /// <param name="keepsYaw">Only the wall that is already behind it will do.</param>
        private static bool SnapToWall(FurnitureDefinition definition, ref Vector2 spot, ref float pieceYaw, bool keepsYaw)
        {
            var best = SnapReach;
            var found = spot;
            for (var quarter = 0; quarter < 4; quarter++)
            {
                var yaw = quarter * QuarterTurn;
                if (keepsYaw && Mathf.Abs(Mathf.DeltaAngle(yaw, pieceYaw)) > 0.1f)
                    continue;
                var turn = Quaternion.Euler(0f, yaw, 0f);
                var back = turn * Vector3.forward;
                var side = turn * Vector3.right * (definition.Width * 0.45f);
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
                        var at = from + back * (near - WallFace - definition.Depth * 0.5f);
                        found = new Vector2(at.x, at.z);
                        pieceYaw = yaw;
                    }
                    break;
                }
            }
            spot = found;
            return best < SnapReach;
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

        private string FindProblem(Ghost ghost, Vector2 spot, float yaw, HideoutPlan plan)
        {
            var definition = ghost.Piece.Definition;
            var body = ghost.Body;
            var error = HideoutBuildPolicy.FindFloorError(PluginServices.Catalog?.Furniture, plan, definition, spot.x, spot.y, yaw,
                HideoutMessPolicy.Reserved(PluginServices.Coordinator?.CurrentProfile));
            if (error.Length > 0)
                return error;

            // The body lies flat with the art: its local Z is the height.
            var scale = body.transform.lossyScale;
            var half = Vector3.Scale(body.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))) * 0.5f;
            var back = half.y;
            half = new Vector3(Mathf.Max(1f, half.x - Tolerance), Mathf.Max(1f, half.y - Tolerance), 20f);
            var rotation = body.transform.rotation;
            var center = body.transform.TransformPoint(body.center);
            center.y = 0f;

            var count = Physics.OverlapBoxNonAlloc(center, half, Hits, rotation, HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
            for (var i = 0; i < count; i++)
            {
                if (Hits[i].name == HideoutStructureView.WallName)
                    continue;
                if (Hits[i].GetComponentInParent<Door>() != null || Hits[i].GetComponentInParent<Window>() != null)
                    continue;
                // Only walls are in the way of a rug.
                if (definition.Flat && !IsWall(Hits[i]))
                    continue;
                if (Hits[i].GetComponentInParent<Player>() == null && !IsMoved(Hits[i].transform))
                    return "NO ROOM";
            }
            if (definition.NeedsWall)
            {
                var behind = center + rotation * new Vector3(0f, back + WallReach * 0.5f, 0f);
                behind.y = 0f;
                count = Physics.OverlapBoxNonAlloc(behind, new Vector3(half.x * 0.5f, WallReach * 0.5f, 20f), Hits, rotation,
                    HideoutProjectionService.SolidMask(), QueryTriggerInteraction.Ignore);
                if (!Hits.Take(count).Any(IsWall))
                    return "NEEDS WALL";
            }

            if (!definition.Flat && _stations.Any(s => Gap(center, half, rotation, s.x, s.y) < StationClearance))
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
                var machine = HideoutFurnitureService.IsMachine(item);
                found.Add(Obstacle(hit.GetComponentInParent<Character>() != null ? "PERSON" : machine ? HideoutFurnitureService.NameOf(item) : item != null ? "FURNITURE" : "TREE", hit.bounds, item != null && (!machine || HideoutFurnitureService.IsBench(item))));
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
