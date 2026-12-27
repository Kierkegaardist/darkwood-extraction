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
    /// <summary>Whole rooms: ready-made ones and copies of the player's own, put down with everything in them.</summary>
    internal sealed partial class HideoutBuilder
    {
        private const float RecheckSeconds = 0.5f;

        private readonly List<HideoutBuildMode.Ghost> _roomGhosts = new List<HideoutBuildMode.Ghost>();
        private RoomPlacement _placement;
        private int _quarters;
        private string _roomShown;
        private float _roomChecked;

        /// <summary>The room on the pointer, or null.</summary>
        internal RoomBlueprint Room { get; private set; }
        internal bool Furnished { get; private set; } = true;
        /// <summary>What stays out of the room on the pointer, or an empty string.</summary>
        internal string Note { get; private set; } = string.Empty;

        internal void PickRoom(RoomBlueprint room)
        {
            if (room == null)
                return;
            Pick(BuilderTool.Blueprint);
            Room = room;
            try
            {
                foreach (var piece in room.Pieces)
                {
                    var definition = PluginServices.Catalog.Furniture.Find(piece.TypeId);
                    var ghost = definition == null ? null : HideoutBuildMode.MakeGhost(new BuilderPiece { Definition = definition }, piece.Yaw);
                    _roomGhosts.Add(ghost);
                    if (ghost == null)
                        continue;
                    FurnitureDisplay.Attach(ghost.Object, definition, Vector2.zero, 0f, null, true);
                    ghost.Sprites = ghost.Object.GetComponentsInChildren<tk2dBaseSprite>();
                    ghost.Object.SetActive(false);
                }
            }
            catch
            {
                DropRoom();
                throw;
            }
            Revision++;
        }

        private void DropRoom()
        {
            foreach (var ghost in _roomGhosts.Where(g => g?.Object != null))
                UnityEngine.Object.Destroy(ghost.Object);
            _roomGhosts.Clear();
            _placement = null;
            _roomShown = null;
            Room = null;
            Note = string.Empty;
        }

        private void HideRoom()
        {
            foreach (var ghost in _roomGhosts.Where(g => g?.Object != null))
                ghost.Object.SetActive(false);
            _roomShown = null;
            _placement = null;
            Change = null;
            Label = Problem = Note = string.Empty;
            _overlay.ClearStroke();
        }

        private void TickRoom(Vector2 at, bool press, bool overUi)
        {
            Hint = UiInput.ControllerMode ? "[A] PLACE   [LB/RB] ROTATE   [Y] " + (Furnished ? "WITHOUT FURNITURE" : "WITH FURNITURE") + "   [B] CANCEL"
                : "[LMB] PLACE   [SHIFT] PLACE MORE   [R] ROTATE   [F] " + (Furnished ? "WITHOUT FURNITURE" : "WITH FURNITURE") + "   [RMB] CANCEL";
            if (BuilderInput.GetKeyDown(KeyCode.R) || BuilderInput.GetKeyDown(KeyCode.E) || UiInput.PadDown("RB"))
                _quarters = (_quarters + 1) % 4;
            else if (BuilderInput.GetKeyDown(KeyCode.Q) || UiInput.PadDown("LB"))
                _quarters = (_quarters + 3) % 4;
            if (BuilderInput.GetKeyDown(KeyCode.F) || UiInput.PadDown("Y"))
            {
                Furnished = !Furnished;
                Revision++;
            }
            if (overUi)
            {
                if (_roomShown != null)
                    HideRoom();
                return;
            }

            var isTurned = _quarters % 2 == 1;
            int width = isTurned ? Room.Depth : Room.Width, depth = isTurned ? Room.Width : Room.Depth;
            int x = HideoutPlanGrid.ToLine(at.x - width * HideoutPlanGrid.CellSize / 2f), z = HideoutPlanGrid.ToLine(at.y - depth * HideoutPlanGrid.CellSize / 2f);
            // Someone may walk in or out while it hangs there.
            ShowRoom(x, z, width, depth, press || Time.unscaledTime > _roomChecked + RecheckSeconds);
            if (!press || Problem.Length > 0)
                return;
            var room = Room;
            var quarters = _quarters;
            HideRoom();
            Coordinator?.RequestBuildRoom(room, x, z, quarters, Furnished);
            HideoutController.Unstick();
            if (ShiftHeld)
                Revision++;
            else
                Pick(BuilderTool.Select);
        }

        private void ShowRoom(int x, int z, int width, int depth, bool again)
        {
            var key = x + "," + z + "," + _quarters + "," + Furnished + "," + Profile?.CampaignRevision;
            if (key == _roomShown && !again)
                return;
            _roomShown = key;
            _roomChecked = Time.unscaledTime;
            _placement = PluginServices.Rooms.Preview(Profile, Room, x, z, _quarters, Furnished, HideoutBuildMode.Scenery());
            Change = _placement.Change;
            Problem = _placement.Problem;
            var idle = Problem == "NOTHING TO CHANGE";
            _overlay.ShowStroke(Change, Problem.Length == 0, Rect.MinMaxRect(HideoutPlanGrid.ToWorld(x), HideoutPlanGrid.ToWorld(z), HideoutPlanGrid.ToWorld(x + width),
                HideoutPlanGrid.ToWorld(z + depth)), idle);
            for (var i = 0; i < _roomGhosts.Count; i++)
            {
                var ghost = _roomGhosts[i];
                if (ghost?.Object == null)
                    continue;
                var state = i < _placement.Pieces.Count ? _placement.Pieces[i] : null;
                var visible = state != null && !state.IsRefused;
                ghost.Object.SetActive(visible);
                if (visible)
                    HideoutBuildMode.PutGhost(ghost, new Vector2(state.Spot.X, state.Spot.Z), state.Spot.Yaw, state.Reason.Length == 0 && (Problem.Length == 0 || idle));
            }
            var placed = _placement.Spots.Count;
            Label = Room.DisplayName + (Furnished && Room.Pieces.Count > 0 ? "   " + placed + "/" + Room.Pieces.Count + (_placement.Credits > 0 ? "   " + _placement.Credits + " CR" : string.Empty) : string.Empty);
            var config = PluginServices.Catalog.Furniture;
            var left = _placement.Pieces.Where(p => p.Reason.Length > 0).GroupBy(p => config.Find(p.Spot.TypeId)?.DisplayName ?? p.Spot.TypeId).Select(g => g.Key).ToList();
            Note = left.Count == 0 ? string.Empty : "WITHOUT " + string.Join(", ", left.Take(3).ToArray()) + (left.Count > 3 ? " +" + (left.Count - 3) : string.Empty);
        }

        // ---- copying ---------------------------------------------------------------------

        private void TickCopyRoom(Vector2 at, bool press, bool overUi)
        {
            Hint = UiInput.ControllerMode ? "[A] COPY ROOM   [B] CANCEL" : "[LMB] COPY ROOM   [RMB] CANCEL";
            int x = HideoutPlanGrid.ToCell(at.x), z = HideoutPlanGrid.ToCell(at.y);
            var key = overUi ? "none" : x + "," + z + "," + Profile?.CampaignRevision;
            if (key != _roomShown)
            {
                _roomShown = key;
                var cells = overUi ? new List<int[]>() : PluginServices.StructureView.Grid.RoomAt(x, z);
                _overlay.ShowCells(cells);
                var room = cells.Count > 0 ? RoomBlueprint.Copy(PluginServices.Catalog.Furniture, Profile, x, z) : null;
                Label = room == null ? string.Empty : room.DisplayName + "   " + Count(room.Pieces.Count);
            }
            if (!press)
                return;
            var copy = RoomBlueprint.Copy(PluginServices.Catalog.Furniture, Profile, x, z);
            if (copy == null)
                return;
            PluginServices.SavedRooms.Add(copy);
            if (PluginServices.SavedRooms.LastError.Length > 0)
                Coordinator?.TellPlayer("Rooms cannot be saved: " + PluginServices.SavedRooms.LastError);
            _quarters = 0;
            PickRoom(copy);
        }

        internal void ForgetRoom(RoomBlueprint room)
        {
            if (ReferenceEquals(Room, room))
                Pick(BuilderTool.Select);
            PluginServices.SavedRooms.Remove(room);
            Revision++;
        }
    }
}
