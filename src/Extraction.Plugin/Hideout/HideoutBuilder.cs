using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    internal enum BuilderTool
    {
        Select,
        Room,
        Floor,
        /// <summary>The look of all walls of a room.</summary>
        Finish,
        Wall,
        SmallDoor,
        Door,
        Window,
        Demolish,
        /// <summary>A whole room hangs on the pointer.</summary>
        Blueprint,
        CopyRoom,
        /// <summary>The post and the bed of one man.</summary>
        Station,
        /// <summary>A trap hangs on the pointer.</summary>
        Trap,
        /// <summary>A piece of furniture hangs on the pointer.</summary>
        Place
    }

    /// <summary>
    /// Build mode: the player steps out of the way, the camera is free, and rooms, walls, doors and furniture are drawn
    /// straight into the hideout. Every stroke is priced and checked while it is drawn, and paid when it is let go.
    /// </summary>
    internal sealed partial class HideoutBuilder
    {
        private const float WallGrab = 15f;
        private const float OpeningReach = 70f;
        private const float ConfirmSeconds = 3f;

        private readonly BuilderCamera _camera = new BuilderCamera();
        private readonly BuilderOverlay _overlay = new BuilderOverlay();
        private readonly HideoutBuildMode _furniture;

        private bool _drawing;
        private Vector2 _from;
        private HideoutPlanTool _demolish;
        private HideoutPlanEdit _shown;
        private HideoutBuiltFurnitureRecord _hovered;
        private Item _hoveredNative;
        private bool _hoveredTrader;
        private string _confirmId;
        private float _confirmUntil;
        private int _startFrame;
        private bool _flip;

        internal HideoutBuilder(HideoutBuildMode furniture)
        {
            _furniture = furniture;
        }

        internal bool IsActive { get; private set; }
        internal BuilderTool Tool { get; private set; }
        internal int FloorStyle { get; private set; }
        internal int WallFinish { get; private set; }
        /// <summary>The type of furniture on the pointer, or an empty string.</summary>
        internal string Placing { get; private set; } = string.Empty;
        /// <summary>What the current stroke does and costs, or null.</summary>
        internal HideoutPlanChange Change { get; private set; }
        /// <summary>Size of the stroke or name of the thing under the pointer.</summary>
        internal string Label { get; private set; } = string.Empty;
        internal string Problem { get; private set; } = string.Empty;
        /// <summary>Written with the default keys, read with the ones that the player set.</summary>
        internal string Hint
        {
            get { return _hint; }
            private set
            {
                if (_hintWritten == value && _hintVersion == ModKeys.Version && _hintPad == UiInput.ControllerMode)
                    return;
                _hintWritten = value;
                _hintVersion = ModKeys.Version;
                _hintPad = UiInput.ControllerMode;
                _hint = _hintPad ? value : ModKeys.Builder(value);
            }
        }

        private string _hint = string.Empty;
        private string _hintWritten = string.Empty;
        private int _hintVersion = -1;
        private bool _hintPad;
        /// <summary>Goes up with everything that the bar has to show again.</summary>
        internal int Revision { get; private set; }

        /// <param name="first">The furniture to place at once. Without it, a station that stands nowhere yet.</param>
        internal void Enter(string first = null)
        {
            if (IsActive)
                return;
            var player = Player.Instance;
            if (player == null)
                return;
            (PluginServices.Hideout as HideoutController)?.StandUpImmediate();
            IsActive = true;
            InputGate.Placing = true;
            _startFrame = Time.frameCount;
            player.deselectObject(true);
            player.halt();
            // The bar covers the lower part of the picture.
            var middle = PluginServices.StructureView.Bounds(0f).center;
            _camera.Enter(new Vector3(middle.x, 0f, middle.y - 150f));
            ClearDefenseCache();
            Pick(BuilderTool.Select);
            if (first != null)
                PickFurniture(first);
            else
                PlaceNext();
        }

        /// <summary>Puts a station that is bought but stands nowhere on the pointer.</summary>
        private void PlaceNext()
        {
            var next = HideoutBuildPolicy.Unplaced(PluginServices.Catalog?.Furniture, Profile).FirstOrDefault();
            if (next != null)
                PickFurniture(next.TypeId);
        }

        internal void Exit()
        {
            if (!IsActive)
                return;
            IsActive = false;
            StopStroke();
            _picked.Clear();
            DropRoom();
            _furniture.Cancel();
            Placing = string.Empty;
            _overlay.Destroy();
            _camera.Exit();
            InputGate.EndPlacing();
            HideoutController.Unstick();
            ClearDefenseCache();
            var audit = OpeningAudit;
            if (audit != null && !audit.IsCompliant)
                Coordinator?.TellPlayer("BASE INVALID: " + audit.Summary);
            var waiting = HideoutBuildPolicy.Unplaced(PluginServices.Catalog?.Furniture, Profile);
            if (waiting.Count > 0)
                Coordinator?.TellPlayer("NOT PLACED: " + string.Join(", ", waiting.Select(d => d.DisplayName).ToArray()));
        }

        // ---- choosing --------------------------------------------------------------------

        internal void Pick(BuilderTool tool)
        {
            StopStroke();
            DropRoom();
            _furniture.Cancel();
            InputGate.Placing = true;
            Placing = string.Empty;
            ManId = null;
            Tool = tool;
            if (tool != BuilderTool.Select && tool != BuilderTool.Place)
                _picked.Clear();
            _overlay.ShowGrid(tool != BuilderTool.Select && tool != BuilderTool.Place && tool != BuilderTool.Station && tool != BuilderTool.Trap);
            Revision++;
        }

        internal void PickFloor(int style)
        {
            FloorStyle = style;
            if (Tool != BuilderTool.Room && Tool != BuilderTool.Floor)
                Pick(BuilderTool.Floor);
            Revision++;
        }

        internal void PickFinish(int finish)
        {
            WallFinish = finish;
            Pick(BuilderTool.Finish);
        }

        internal void PickFurniture(string typeId)
        {
            var definition = PluginServices.Catalog?.Furniture?.Find(typeId);
            if (definition == null)
                return;
            var refusal = PluginServices.Building.FindBuildRefusal(Profile, typeId);
            if (refusal.Length > 0)
            {
                Problem = refusal.TrimEnd('.').ToUpperInvariant();
                return;
            }
            var yaw = _copiedYaw;
            _picked.Clear();
            Pick(BuilderTool.Place);
            if (yaw.HasValue)
                _furniture.TurnTo(yaw.Value);
            _copiedYaw = null;
            Placing = typeId;
            _furniture.BeginBuild(definition);
            Revision++;
        }

        private float? _copiedYaw;

        internal void Undo()
        {
            // What hangs on the pointer may be gone or somewhere else afterwards.
            if (Tool == BuilderTool.Place)
                Pick(BuilderTool.Select);
            StopStroke();
            Coordinator?.RequestUndoBuilding();
            HideoutController.Unstick();
            Revision++;
        }

        internal void RepairAll()
        {
            Coordinator?.RequestRepairBarricade(null);
            Revision++;
        }

        private static RaidCoordinator Coordinator
        {
            get { return PluginServices.Coordinator as RaidCoordinator; }
        }

        private static CampaignProfile Profile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        // ---- every frame -----------------------------------------------------------------

        internal void Tick(bool overUi)
        {
            if (!IsActive)
                return;
            // Also after a placement, which hands the input back.
            InputGate.Placing = true;
            if (ModKeys.Down(ModKey.WholeHouse))
                _camera.ToggleOverview();
            _camera.Tick(ReadPan(), overUi);
            _overlay.ShowDirt(HideoutMessPolicy.Of(Profile));
            _overlay.ShowCompliance(OpeningAudit);
            var fresh = Time.frameCount > _startFrame + 1;

            if (fresh && (BuilderInput.GetKeyDown(KeyCode.Escape) || BuilderInput.GetMouseButtonDown(1) || UiInput.PadDown("B")))
            {
                StepBack();
                return;
            }
            if (BuilderInput.GetKeyDown(KeyCode.Z) && (BuilderInput.GetKey(KeyCode.LeftControl) || BuilderInput.GetKey(KeyCode.RightControl))
                || Tool == BuilderTool.Select && UiInput.PadDown("LB"))
            {
                Undo();
                return;
            }

            var at = HideoutBuildMode.Pointer();
            var press = fresh && !overUi && (BuilderInput.GetMouseButtonDown(0) || UiInput.PadDown("A"));
            switch (Tool)
            {
                case BuilderTool.Select:
                    TickSelect(at, press, overUi);
                    break;
                case BuilderTool.Place:
                    TickPlace(overUi);
                    break;
                case BuilderTool.Blueprint:
                    TickRoom(at, press, overUi);
                    break;
                case BuilderTool.CopyRoom:
                    TickCopyRoom(at, press, overUi);
                    break;
                case BuilderTool.Station:
                    TickStation(at, press, overUi);
                    break;
                case BuilderTool.Trap:
                    TickTrap(at, press, overUi);
                    break;
                case BuilderTool.SmallDoor:
                case BuilderTool.Door:
                case BuilderTool.Window:
                    TickOpening(at, press, overUi);
                    break;
                default:
                    TickStroke(at, press, overUi);
                    break;
            }
        }

        private void StepBack()
        {
            if (_drawing)
                StopStroke();
            else if (_turning)
            {
                _turning = false;
                _stationShown = null;
            }
            else if (Tool != BuilderTool.Select)
                Pick(BuilderTool.Select);
            else if (_picked.Count > 0)
                ClearPicked();
            else
                Exit();
        }

        private static Vector2 ReadPan()
        {
            if (BuilderInput.GetKey(KeyCode.LeftControl) || BuilderInput.GetKey(KeyCode.RightControl))
                return Vector2.zero;
            var pan = new Vector2((BuilderInput.GetKey(KeyCode.RightArrow) ? 1f : 0f) - (BuilderInput.GetKey(KeyCode.LeftArrow) ? 1f : 0f),
                (BuilderInput.GetKey(KeyCode.UpArrow) ? 1f : 0f) - (BuilderInput.GetKey(KeyCode.DownArrow) ? 1f : 0f));
            var input = InputScript.Instance != null ? InputScript.Instance.rewiredPlayer : null;
            if (input != null)
                pan += new Vector2(input.GetAxisRaw("Move Horizontal"), input.GetAxisRaw("Move Vertical"));
            return Vector2.ClampMagnitude(pan, 1f);
        }

        // ---- select ----------------------------------------------------------------------

        private void TickSelect(Vector2 at, bool press, bool overUi)
        {
            var found = overUi ? null : PluginServices.Furniture?.BuiltAt(at);
            var native = overUi || found != null ? null : PluginServices.Furniture?.NativeAt(at);
            if (TickDefense(at, press, overUi, found == null && native == null && _picked.Count == 0 && !_boxing))
                return;
            var hideout = PluginServices.Hideout as HideoutController;
            var onTrader = !overUi && found == null && native == null && hideout != null && hideout.HasLiveMerchant && hideout.MerchantArea.Contains(at);
            // A click on the trader is his. It does not start a selection, and ends the one there is.
            var takesTrader = press && onTrader && !ShiftHeld && !_boxing;
            if (takesTrader && _picked.Count > 0)
                ClearPicked();
            if (TickGroup(at, press && !takesTrader, overUi, found?.FurnitureId ?? (native != null ? PluginServices.Furniture.IdOf(native) : null)))
                return;
            if (found?.FurnitureId != _hovered?.FurnitureId || native != _hoveredNative || onTrader != _hoveredTrader)
            {
                _hoveredNative = native;
                _hovered = found;
                _hoveredTrader = onTrader;
                _confirmId = null;
                if (found != null)
                {
                    _overlay.ShowMark(PluginServices.Furniture.AreaOf(found.FurnitureId), true);
                    var spot = PluginServices.Furniture.AreaOf(found.FurnitureId).center;
                    ShowReach(PluginServices.Catalog.Furniture.Find(found.TypeId), spot, found.RotationY, found.FurnitureId);
                }
                else if (native != null)
                    _overlay.ShowMark(HideoutFurnitureService.AreaOf(native), true);
                else if (onTrader)
                    _overlay.ShowMark(hideout.MerchantArea, true);
                else
                    _overlay.ClearStroke();
            }
            Problem = string.Empty;
            if (_hoveredTrader && hideout != null)
            {
                var hasCustom = Profile?.Hideout?.MerchantSpot != null;
                Label = "TRADER: " + hideout.ActiveMerchantName;
                Hint = (UiInput.ControllerMode ? "[A] MOVE TRADER" : "[LMB] MOVE TRADER") + (hasCustom ? "   [X] RESET DEFAULT" : string.Empty);
                if (press)
                {
                    PickMan(TeamPolicy.TraderId);
                    return;
                }
                if (hasCustom && (ModKeys.Down(ModKey.Scrap) || UiInput.PadDown("X")))
                {
                    ClearMerchantSpot();
                    Forget();
                }
                return;
            }
            if (_hoveredNative != null)
            {
                Label = HideoutFurnitureService.NameOf(_hoveredNative);
                Hint = UiInput.ControllerMode ? "[A] MOVE   [LB] UNDO   [B] EXIT" : "[LMB] MOVE   [SHIFT+LMB] SELECT   [CTRL+Z] UNDO   [RMB] EXIT";
                if (!press)
                    return;
                var item = _hoveredNative;
                Pick(BuilderTool.Place);
                _furniture.BeginMove(item);
                return;
            }
            if (_hovered == null)
            {
                Label = string.Empty;
                Hint = UiInput.ControllerMode ? "[A] MOVE FURNITURE   [HOLD A] SELECT AREA   [LB] UNDO   [B] EXIT" : "[LMB] MOVE FURNITURE   [DRAG] SELECT AREA   [WASD] CAMERA   [WHEEL] ZOOM   [SPACE] WHOLE HOUSE   [CTRL+Z] UNDO   [RMB] EXIT";
                return;
            }

            var config = PluginServices.Catalog.Furniture;
            var definition = config.Find(_hovered.TypeId);
            var isBed = HideoutBuildPolicy.IsBed(definition);
            var isPlayerBed = isBed && HideoutBuildPolicy.IsPlayerBed(config, Profile, _hovered.FurnitureId);
            var max = HideoutBuildPolicy.MaxHealth(definition, Profile);
            var damaged = HideoutBuildPolicy.IsBarricade(definition) && _hovered.Health < max;
            Label = HideoutBuildPolicy.LabelOf(config, Profile, _hovered) + (isPlayerBed && !definition.Personal ? "  (YOUR BED)" : string.Empty) + (HideoutBuildPolicy.IsBarricade(definition) ? "  " + _hovered.Health + "/" + max + " HP" : string.Empty) + _reachText;
            var confirming = _confirmId == _hovered.FurnitureId && Time.unscaledTime < _confirmUntil;
            var pad = UiInput.ControllerMode;
            Hint = (pad ? "[A] MOVE   " : "[LMB] MOVE   [SHIFT+LMB] SELECT   ") + (definition != null && !definition.Personal ? pad ? "[Y] COPY   " : "[C] COPY   " : string.Empty) + (definition != null && definition.Personal ? string.Empty : "[X] ") + (definition != null && definition.Personal ? string.Empty : confirming ? "AGAIN TO SCRAP: +" + Amounts(HideoutBuildPolicy.Refund(config, _hovered, Profile)) : "SCRAP")
                + (damaged ? (pad ? "   [RB] REPAIR: " : "   [F] REPAIR: ") + Amounts(PluginServices.Building.QuoteRepair(Profile, _hovered.FurnitureId)) : string.Empty)
                + (isBed && !isPlayerBed ? (pad ? "   [RB] YOUR BED" : "   [F] YOUR BED") : string.Empty);
            if (press && definition != null)
            {
                MoveOne(_hovered);
            }
            else if ((ModKeys.Down(ModKey.Copy) || UiInput.PadDown("Y")) && definition != null && !definition.Personal)
            {
                var refusal = PluginServices.Building.FindBuildRefusal(Profile, definition.TypeId);
                if (refusal.Length > 0)
                {
                    Coordinator?.TellPlayer(refusal);
                    return;
                }
                _copiedYaw = _hovered.RotationY;
                PickFurniture(definition.TypeId);
            }
            else if (ModKeys.Down(ModKey.Scrap) || UiInput.PadDown("X"))
            {
                if (!confirming)
                {
                    _confirmId = _hovered.FurnitureId;
                    _confirmUntil = Time.unscaledTime + ConfirmSeconds;
                    return;
                }
                Scrap(_hovered.FurnitureId);
            }
            else if (damaged && (ModKeys.Down(ModKey.Repair) || UiInput.PadDown("RB")))
            {
                Coordinator?.RequestRepairBarricade(_hovered.FurnitureId);
                Forget();
            }
            else if (isBed && !isPlayerBed && (ModKeys.Down(ModKey.Repair) || UiInput.PadDown("RB")))
            {
                Coordinator?.RequestTeamChange("set your bed", service => service.SetPlayerBed(_hovered.FurnitureId));
                Forget();
            }
        }

        private void MoveOne(HideoutBuiltFurnitureRecord record)
        {
            var config = PluginServices.Catalog.Furniture;
            Pick(BuilderTool.Place);
            _furniture.BeginMove(config.Find(record.TypeId), record, HideoutBuildPolicy.LabelOf(config, record));
        }

        private void Scrap(string furnitureId)
        {
            Coordinator?.RequestScrapFurniture(furnitureId);
            Forget();
        }

        /// <summary>The record under the pointer is a new one after every change.</summary>
        private void Forget()
        {
            _hovered = null;
            _confirmId = null;
            _overlay.ClearStroke();
            Revision++;
        }

        private FurnitureDefinition _reachShown;
        private Vector2 _reachAt;
        private float _reachYaw;
        private string _reachText = string.Empty;

        /// <summary>What a device covers from here. For wire, the boxes that would electrify it.</summary>
        private void ShowReach(FurnitureDefinition definition, Vector2 spot, float yaw, string id)
        {
            _reachShown = definition;
            _reachAt = spot;
            _reachYaw = yaw;
            var devices = new List<DeviceReach>();
            _reachText = string.Empty;
            var at = new Vector3(spot.x, 0f, spot.y);
            if (HideoutBuildPolicy.IsPost(definition))
            {
                devices.Add(DeviceReach.Of(definition, at, yaw));
                _reachText = Core.isPointWalkable(devices[0].Targets[0]) ? string.Empty : "   NO ROOM FOR A MAN";
            }
            else if (HideoutBuildPolicy.IsDevice(definition) && definition.Reach > 0f)
            {
                devices.Add(DeviceReach.Of(definition, at, yaw));
                _reachText = HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceWinder) ? "   TRAPS " + devices[0].Targets.Count
                    : HideoutBuildPolicy.IsDevice(definition, FurnitureDefinition.DeviceShock) ? "   WIRE " + devices[0].Targets.Count : string.Empty;
            }
            else if (HideoutBuildPolicy.IsBarricade(definition) && definition.Thorns > 0)
            {
                foreach (var box in SecurityDevice.All.Where(d => d.Is(FurnitureDefinition.DeviceShock)))
                {
                    var reach = DeviceReach.Of(box.Definition, box.Position, 0f);
                    reach.Targets.Clear();
                    if (box.Reaches(at))
                        reach.Targets.Add(at);
                    devices.Add(reach);
                }
            }
            _overlay.ShowReach(devices);
        }

        // ---- furniture -------------------------------------------------------------------

        private void TickPlace(bool overUi)
        {
            Hint = UiInput.ControllerMode ? "[A] PLACE   [LB/RB] ROTATE   [B] CANCEL" : "[LMB] PLACE   " + (_furniture.IsMoving || HideoutBuildPolicy.IsUpgrade(_furniture.Definition) ? string.Empty : "[SHIFT] PLACE MORE   ") + "[R] ROTATE 90   [Q/E] ROTATE 15   [ALT] NO SNAP   [RMB] CANCEL";
            if (_furniture.IsActive && !_furniture.IsGroup && (_reachShown != _furniture.Definition || _reachAt != _furniture.Spot || _reachYaw != _furniture.Yaw))
                ShowReach(_furniture.Definition, _furniture.Spot, _furniture.Yaw, _furniture.MovedId);
            Label = _furniture.Title + _reachText;
            Problem = _furniture.Problem;
            var isGroup = _furniture.IsGroup;
            if (_furniture.IsActive && _furniture.Tick(overUi))
            {
                if (isGroup)
                {
                    AfterGroup();
                    return;
                }
                var typeId = Placing;
                HideoutController.Unstick();
                var again = typeId.Length > 0 && (BuilderInput.GetKey(KeyCode.LeftShift) || BuilderInput.GetKey(KeyCode.RightShift));
                Pick(BuilderTool.Select);
                if (HideoutBuildPolicy.IsUpgrade(PluginServices.Catalog?.Furniture?.Find(typeId)))
                    PlaceNext();
                else if (again)
                    PickFurniture(typeId);
            }
            else if (!_furniture.IsActive)
                Pick(BuilderTool.Select);
        }

        // ---- doors and windows -----------------------------------------------------------

        private void TickOpening(Vector2 at, bool press, bool overUi)
        {
            Hint = UiInput.ControllerMode ? "[A] PLACE   [RB] TURN   [B] CANCEL" : "[LMB] PLACE   [R] TURN   [RMB] CANCEL";
            if (ModKeys.Down(ModKey.Turn) || UiInput.PadDown("RB"))
                _flip = !_flip;
            Label = Tool == BuilderTool.Window ? "WINDOW" : Tool == BuilderTool.Door ? "DOOR" : "SMALL DOOR";
            if (overUi)
            {
                Show(null, new Rect());
                return;
            }
            var edit = FindOpening(at);
            if (edit == null)
            {
                Show(null, new Rect());
                Problem = "NEEDS WALL";
                return;
            }
            Show(edit, new Rect());
            if (press)
                Build();
        }

        /// <summary>The place on the nearest wall that works, moved along the wall by a tile if that helps.</summary>
        private HideoutPlanEdit FindOpening(Vector2 at)
        {
            if (!FindWall(at, OpeningReach, out var vertical, out var line, out var cell))
                return null;
            var tool = Tool == BuilderTool.Window ? HideoutPlanTool.Window : Tool == BuilderTool.Door ? HideoutPlanTool.Door : HideoutPlanTool.SmallDoor;
            HideoutPlanEdit first = null;
            foreach (var shift in new[] { -1, -2, 0 })
            {
                var edit = new HideoutPlanEdit { Tool = tool, Vertical = vertical, Line = line, From = cell + shift, Flip = _flip };
                if (first == null)
                {
                    first = edit;
                    // The pointer has not moved to another tile.
                    if (_shown != null && _shown.Tool == tool && _shown.Vertical == vertical && _shown.Line == line && _shown.Flip == _flip && _lastCell == cell)
                        return _shown;
                    _lastCell = cell;
                }
                if (PluginServices.Structure.Preview(Profile, edit, HideoutBuildMode.Scenery()).Problem.Length == 0)
                    return edit;
            }
            return first;
        }

        private int _lastCell;

        private static bool FindWall(Vector2 at, float reach, out bool vertical, out int line, out int cell)
        {
            var grid = PluginServices.StructureView.Grid;
            int x = HideoutPlanGrid.ToLine(at.x), z = HideoutPlanGrid.ToLine(at.y), cx = HideoutPlanGrid.ToCell(at.x), cz = HideoutPlanGrid.ToCell(at.y);
            var dx = grid.HasWall(true, x, cz) ? Mathf.Abs(at.x - HideoutPlanGrid.ToWorld(x)) : float.MaxValue;
            var dz = grid.HasWall(false, z, cx) ? Mathf.Abs(at.y - HideoutPlanGrid.ToWorld(z)) : float.MaxValue;
            vertical = dx <= dz;
            line = vertical ? x : z;
            cell = vertical ? cz : cx;
            return Mathf.Min(dx, dz) <= reach;
        }

        // ---- strokes ---------------------------------------------------------------------

        private void TickStroke(Vector2 at, bool press, bool overUi)
        {
            Hint = Tool == BuilderTool.Demolish
                ? "[LMB] DEMOLISH   [DRAG] AREA OR WALL   REFUND " + (PluginServices.Catalog.Furniture.Structure.RefundPercent) + "%   [RMB] CANCEL"
: Tool == BuilderTool.Finish ? "[LMB] WALLS OF THE ROOM   [CTRL+Z] UNDO   [RMB] CANCEL"
                : "[DRAG] DRAW " + Tool.ToString().ToUpperInvariant() + (Tool == BuilderTool.Floor ? "   [SHIFT] WHOLE ROOM" : string.Empty) + "   [CTRL+Z] UNDO   [RMB] CANCEL";
            if (press)
            {
                _drawing = true;
                _from = at;
                _demolish = TargetAt(at);
                var piece = Tool == BuilderTool.Demolish ? PluginServices.Furniture?.BuiltAt(at) : null;
                if (piece != null)
                {
                    StopStroke();
                    Scrap(piece.FurnitureId);
                    return;
                }
            }
            if (!_drawing)
            {
                if (overUi)
                {
                    Show(null, new Rect());
                    Label = string.Empty;
                    return;
                }
                _demolish = TargetAt(at);
                var piece = Tool == BuilderTool.Demolish ? PluginServices.Furniture?.BuiltAt(at) : null;
                if (piece != null)
                {
                    Show(null, new Rect());
                    var refusal = PluginServices.Building.FindScrapRefusal(Profile, piece.FurnitureId);
                    Label = HideoutBuildPolicy.LabelOf(PluginServices.Catalog.Furniture, piece) + "  +"
                        + Amounts(HideoutBuildPolicy.Refund(PluginServices.Catalog.Furniture, piece, Profile));
                    Problem = refusal.TrimEnd('.').ToUpperInvariant();
                    _overlay.ShowMark(PluginServices.Furniture.AreaOf(piece.FurnitureId), false);
                    return;
                }
                ShowStroke(at, at);
                return;
            }

            ShowStroke(_from, at);
            if (BuilderInput.GetMouseButton(0) || UiInput.PadHeld("A"))
                return;
            _drawing = false;
            if (!overUi)
                Build();
        }

        /// <summary>A door or window goes first, then a wall that the pointer is right on, then the floor.</summary>
        private HideoutPlanTool TargetAt(Vector2 at)
        {
            if (!FindWall(at, WallGrab, out var vertical, out var line, out var cell))
                return HideoutPlanTool.DemolishArea;
            return PluginServices.StructureView.Grid.OpeningAt(vertical, line, cell) != null ? HideoutPlanTool.DemolishOpening : HideoutPlanTool.DemolishWall;
        }

        private void ShowStroke(Vector2 from, Vector2 to)
        {
            int x0 = HideoutPlanGrid.ToCell(from.x), z0 = HideoutPlanGrid.ToCell(from.y), x1 = HideoutPlanGrid.ToCell(to.x), z1 = HideoutPlanGrid.ToCell(to.y);
            var outline = new Rect();
            HideoutPlanEdit edit = null;
            if (Tool == BuilderTool.Wall)
            {
                int ax = HideoutPlanGrid.ToLine(from.x), az = HideoutPlanGrid.ToLine(from.y), bx = HideoutPlanGrid.ToLine(to.x), bz = HideoutPlanGrid.ToLine(to.y);
                var vertical = Math.Abs(bz - az) > Math.Abs(bx - ax);
                var length = vertical ? Math.Abs(bz - az) : Math.Abs(bx - ax);
                if (length > 0)
                    edit = new HideoutPlanEdit { Tool = HideoutPlanTool.Wall, Vertical = vertical, Line = vertical ? ax : az, From = vertical ? Math.Min(az, bz) : Math.Min(ax, bx), Length = length };
                else
                    outline = new Rect(HideoutPlanGrid.ToWorld(ax) - 9f, HideoutPlanGrid.ToWorld(az) - 9f, 18f, 18f);
                Label = "WALL  " + length;
            }
            else if (Tool == BuilderTool.Demolish && _demolish != HideoutPlanTool.DemolishArea && FindWall(from, WallGrab, out var vertical, out var line, out var cell))
            {
                var end = vertical ? z1 : x1;
                edit = _demolish == HideoutPlanTool.DemolishOpening
                    ? new HideoutPlanEdit { Tool = _demolish, Vertical = vertical, Line = line, From = cell }
                    : new HideoutPlanEdit { Tool = _demolish, Vertical = vertical, Line = line, From = Math.Min(cell, end), Length = Math.Abs(end - cell) + 1 };
                var opening = PluginServices.StructureView.Grid.OpeningAt(vertical, line, cell);
                Label = opening == null ? "WALL  " + edit.Length : opening.Kind == HideoutPlanOpening.KindWindow ? "WINDOW" : "DOOR";
            }
            else if (Tool == BuilderTool.Finish)
            {
                var grid = PluginServices.StructureView.Grid;
                var room = grid.RoomAt(x1, z1);
                if (room.Count > 0)
                    edit = new HideoutPlanEdit { Tool = HideoutPlanTool.Finish, X0 = x1, X1 = x1, Z0 = z1, Z1 = z1, Style = WallFinish };
                Label = room.Count > 0 ? "ROOM  " + room.Sum(c => grid.WallsAround(c[0], c[1])) + " WALL TILES" : string.Empty;
            }
            else if (Tool == BuilderTool.Floor && (BuilderInput.GetKey(KeyCode.LeftShift) || BuilderInput.GetKey(KeyCode.RightShift)))
            {
                edit = new HideoutPlanEdit { Tool = HideoutPlanTool.FloorRoom, X0 = x1, X1 = x1, Z0 = z1, Z1 = z1, Style = FloorStyle };
                Label = "ROOM  " + PluginServices.StructureView.Grid.RoomAt(x1, z1).Count + " TILES";
            }
            else
            {
                var isArea = Tool != BuilderTool.Demolish || PluginServices.StructureView.Grid.HasFloor(x0, z0) || _drawing;
                if (isArea)
                    edit = new HideoutPlanEdit
                    {
                        Tool = Tool == BuilderTool.Room ? HideoutPlanTool.Room : Tool == BuilderTool.Floor ? HideoutPlanTool.Floor : HideoutPlanTool.DemolishArea,
                        X0 = x0, X1 = x1, Z0 = z0, Z1 = z1, Style = FloorStyle
                    };
                Label = !_drawing && Tool == BuilderTool.Demolish ? string.Empty : (Math.Abs(x1 - x0) + 1) + " x " + (Math.Abs(z1 - z0) + 1);
                outline = Rect.MinMaxRect(HideoutPlanGrid.ToWorld(Math.Min(x0, x1)), HideoutPlanGrid.ToWorld(Math.Min(z0, z1)),
                    HideoutPlanGrid.ToWorld(Math.Max(x0, x1) + 1), HideoutPlanGrid.ToWorld(Math.Max(z0, z1) + 1));
            }
            // A room starts with its first corner, and that alone is no mistake yet.
            if (!_drawing && Tool == BuilderTool.Room)
                edit = null;
            Show(edit, outline);
        }

        private Rect _outline;

        /// <summary>Checks and draws the stroke, but only when it is another one than before.</summary>
        private void Show(HideoutPlanEdit edit, Rect outline)
        {
            if (Same(edit, _shown) && outline == _outline)
                return;
            _shown = edit;
            _outline = outline;
            Change = null;
            Problem = string.Empty;
            if (edit != null)
            {
                Change = PluginServices.Structure.Preview(Profile, edit, HideoutBuildMode.Scenery());
                Problem = Change.Problem;
                if (Problem.Length == 0 && PluginServices.Structure.FindMissing(Profile, Change).Length > 0)
                    Problem = "MISSING MATERIALS";
            }
            _overlay.ShowStroke(Change, Problem.Length == 0, outline, Problem == "NOTHING TO CHANGE");
        }

        private static bool Same(HideoutPlanEdit a, HideoutPlanEdit b)
        {
            if (a == null || b == null)
                return a == b;
            return a.Tool == b.Tool && a.X0 == b.X0 && a.X1 == b.X1 && a.Z0 == b.Z0 && a.Z1 == b.Z1 && a.Vertical == b.Vertical && a.Line == b.Line
                && a.From == b.From && a.Length == b.Length && a.Flip == b.Flip && a.Style == b.Style;
        }

        private void Build()
        {
            var edit = _shown;
            if (edit == null || Change == null || Change.Problem == "NOTHING TO CHANGE")
            {
                StopStroke();
                return;
            }
            StopStroke();
            Coordinator?.RequestEditStructure(edit);
            HideoutController.Unstick();
            Revision++;
        }

        private void StopStroke()
        {
            _boxing = false;
            _pickedShown = null;
            _drawing = false;
            _shown = null;
            _outline = new Rect(-1f, -1f, 0f, 0f);
            _hovered = null;
            _hoveredNative = null;
            _hoveredTrader = false;
            _confirmId = null;
            Change = null;
            Problem = string.Empty;
            Label = string.Empty;
            _reachShown = null;
            _reachText = string.Empty;
            _defenseShown = null;
            DropTrap();
            _overlay.ClearStroke();
        }

        internal static string Amounts(IEnumerable<KeyValuePair<string, int>> materials)
        {
            return string.Join(", ", materials.Select(m => m.Value + " " + (PluginServices.Catalog.FindItem(m.Key)?.DisplayName ?? m.Key)).ToArray()).ToUpperInvariant();
        }
    }
}
