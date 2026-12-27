using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>Several pieces at once: a box around them selects, and then they move, are copied or scrapped together.</summary>
    internal sealed partial class HideoutBuilder
    {
        private const string GroupId = "group";
        // A click that slips a little is no box.
        private const float SmallestBox = 12f;

        private readonly List<string> _picked = new List<string>();
        private bool _boxing;
        /// <summary>A rug the box started on. A click without drawing takes the rug.</summary>
        private string _boxedOn;
        private List<string> _boxed = new List<string>();
        private string _pickedShown;
        private string _pickedHint = string.Empty;
        private List<BuilderPiece> _copies;
        private bool _isGroupCopy;

        private static bool ShiftHeld
        {
            get { return BuilderInput.GetKey(KeyCode.LeftShift) || BuilderInput.GetKey(KeyCode.RightShift); }
        }

        private void ClearPicked()
        {
            _picked.Clear();
            StopStroke();
            Revision++;
        }

        /// <summary>Returns true while the pointer belongs to the selection and not to a single piece.</summary>
        private bool TickGroup(Vector2 at, bool press, bool overUi, string under)
        {
            // Scrapped or undone meanwhile.
            _picked.RemoveAll(id => PluginServices.Furniture.PickArea(id).width <= 0f);
            var onRug = press && !ShiftHeld && under != null && !_picked.Contains(under) && IsRug(under);
            if (press && (under == null || onRug))
            {
                _boxedOn = onRug ? under : null;
                if (!ShiftHeld)
                    _picked.Clear();
                _boxing = _drawing = true;
                _from = at;
                _boxed = new List<string>();
            }
            else if (press && ShiftHeld)
            {
                if (!_picked.Remove(under))
                    _picked.Add(under);
                _confirmId = null;
                if (_picked.Count == 0)
                {
                    ClearPicked();
                    return true;
                }
            }
            else if (press && _picked.Count > 0 && !_picked.Contains(under))
            {
                // Another piece is taken on its own.
                ClearPicked();
                return false;
            }

            var box = new Rect();
            if (_boxing)
            {
                box = Rect.MinMaxRect(Mathf.Min(_from.x, at.x), Mathf.Min(_from.y, at.y), Mathf.Max(_from.x, at.x), Mathf.Max(_from.y, at.y));
                _boxed = Mathf.Max(box.width, box.height) < SmallestBox ? new List<string>() : PluginServices.Furniture.Inside(box);
                if (!BuilderInput.GetMouseButton(0) && !UiInput.PadHeld("A"))
                {
                    _picked.AddRange(_boxed.Where(id => !_picked.Contains(id)));
                    _boxing = _drawing = false;
                    var isClick = Mathf.Max(box.width, box.height) < SmallestBox;
                    box = new Rect();
                    if (_picked.Count == 0)
                    {
                        ClearPicked();
                        var rug = isClick && _boxedOn != null ? Profile.Hideout.BuiltFurniture.Find(b => b != null && b.FurnitureId == _boxedOn) : null;
                        if (rug != null)
                            MoveOne(rug);
                        return true;
                    }
                }
            }
            else if (_picked.Count == 0)
                return false;

            var all = _boxing ? _picked.Concat(_boxed.Where(id => !_picked.Contains(id))).ToList() : _picked;
            ShowPicked(all, _boxing ? null : under, box);
            Problem = string.Empty;
            Label = all.Count == 0 ? string.Empty : Count(all.Count);
            if (_boxing)
            {
                Hint = UiInput.ControllerMode ? "[RELEASE A] SELECT   [B] CANCEL" : "[RELEASE] SELECT   [RMB] CANCEL";
                return true;
            }

            var confirming = _confirmId == GroupId && Time.unscaledTime < _confirmUntil;
            var ours = Scrappable();
            Hint = UiInput.ControllerMode ? "[A] MOVE ALL   " + (ours.Count == 0 ? string.Empty : "[Y] COPY   [X] " + (confirming ? "AGAIN TO SCRAP " + ours.Count + ": +" + Amounts(PluginServices.Building.QuoteScrap(Profile, ours)) : "SCRAP") + "   ") + "[B] DESELECT"
                : "[LMB] MOVE ALL   [SHIFT] ADD / REMOVE   " + (ours.Count == 0 ? string.Empty : confirming
                    ? "[X] AGAIN TO SCRAP " + ours.Count + ": +" + Amounts(PluginServices.Building.QuoteScrap(Profile, ours)) + "   "
                    : _pickedHint) + "[RMB] DESELECT";
            if (press && under != null && !ShiftHeld)
                MoveGroup(at);
            else if (ours.Count > 0 && (BuilderInput.GetKeyDown(KeyCode.C) || UiInput.PadDown("Y")))
                CopyGroup(ours);
            else if (ours.Count > 0 && (BuilderInput.GetKeyDown(KeyCode.X) || BuilderInput.GetKeyDown(KeyCode.Delete) || UiInput.PadDown("X")))
            {
                var refusal = PluginServices.Building.FindScrapRefusal(Profile, ours);
                if (refusal.Length > 0)
                    Coordinator?.TellPlayer(refusal);
                else if (!confirming)
                {
                    _confirmId = GroupId;
                    _confirmUntil = Time.unscaledTime + ConfirmSeconds;
                }
                else
                {
                    Coordinator?.RequestScrapGroup(ours);
                    ClearPicked();
                }
            }
            return true;
        }

        private static bool IsRug(string id)
        {
            var type = TypeOf(id);
            return type != null && PluginServices.Catalog.Furniture.Find(type)?.Flat == true;
        }

        private static string Count(int pieces)
        {
            return pieces + (pieces == 1 ? " PIECE" : " PIECES");
        }

        /// <summary>Built by the player and not one of a kind.</summary>
        private List<string> Scrappable()
        {
            var built = Profile?.Hideout?.BuiltFurniture;
            return _picked.Where(id =>
            {
                var record = built?.Find(b => b != null && string.Equals(b.FurnitureId, id, StringComparison.OrdinalIgnoreCase));
                return record != null && PluginServices.Catalog.Furniture.Find(record.TypeId)?.Personal == false;
            }).ToList();
        }

        /// <summary>Draws the selection anew, but only when it is another one than before.</summary>
        private void ShowPicked(List<string> all, string hovered, Rect box)
        {
            var areas = all.Select(id => PluginServices.Furniture.PickArea(id)).ToList();
            var key = string.Join(";", all.ToArray()) + "|" + hovered + "|" + box + "|" + (areas.Count > 0 ? areas[0].ToString() : string.Empty) + Profile?.CampaignRevision;
            if (key == _pickedShown)
                return;
            _pickedShown = key;
            _hovered = null;
            _hoveredNative = null;
            _reachText = string.Empty;
            _overlay.ShowPicked(areas, hovered != null && !all.Contains(hovered) ? PluginServices.Furniture.PickArea(hovered) : new Rect(), box);
            if (_boxing)
                return;
            var ours = Scrappable();
            if (ours.Count == 0)
                return;
            PluginServices.Building.FindBuildRefusal(Profile, ours.Select(TypeOf), out var price);
            _pickedHint = "[C] COPY" + (ours.Count < all.Count ? " " + ours.Count : string.Empty) + ": " + Amounts(price) + "   [X] SCRAP" + (ours.Count < all.Count ? " " + ours.Count : string.Empty) + "   ";
        }

        private static string TypeOf(string id)
        {
            return Profile.Hideout.BuiltFurniture.Find(b => b != null && string.Equals(b.FurnitureId, id, StringComparison.OrdinalIgnoreCase))?.TypeId;
        }

        private void MoveGroup(Vector2 at)
        {
            var pieces = Gather(_picked, out var middle);
            if (pieces.Count == 0)
                return;
            _isGroupCopy = false;
            Pick(BuilderTool.Place);
            _furniture.BeginGroup(pieces, Count(pieces.Count), middle - at, 0f);
        }

        private void CopyGroup(List<string> ids)
        {
            var refusal = PluginServices.Building.FindBuildRefusal(Profile, ids.Select(TypeOf), out _);
            if (refusal.Length > 0)
            {
                Coordinator?.TellPlayer(refusal);
                return;
            }
            var pieces = Gather(ids, out _);
            foreach (var piece in pieces)
                piece.MovedId = null;
            _picked.Clear();
            BeginCopies(pieces, 0f);
        }

        private void BeginCopies(List<BuilderPiece> pieces, float turn)
        {
            _isGroupCopy = true;
            _copies = pieces;
            Pick(BuilderTool.Place);
            _furniture.BeginGroup(pieces, "COPY " + Count(pieces.Count), Vector2.zero, turn);
        }

        /// <summary>The pieces with their places around a common middle.</summary>
        private static List<BuilderPiece> Gather(List<string> ids, out Vector2 middle)
        {
            var furniture = PluginServices.Furniture;
            var found = new List<BuilderPiece>();
            foreach (var id in ids)
            {
                var native = furniture.NativeOf(id);
                var record = Profile.Hideout.BuiltFurniture.Find(b => b != null && string.Equals(b.FurnitureId, id, StringComparison.OrdinalIgnoreCase));
                if (native != null)
                    found.Add(new BuilderPiece
                    {
                        MovedId = id, Native = native, Definition = HideoutFurnitureService.Describe(native), Offset = furniture.PickArea(id).center,
                        Yaw = HideoutFurnitureService.HeadingOf(native)
                    });
                else if (record != null && PluginServices.Catalog.Furniture.Find(record.TypeId) != null)
                    found.Add(new BuilderPiece
                    {
                        MovedId = record.FurnitureId, Definition = PluginServices.Catalog.Furniture.Find(record.TypeId), Offset = new Vector2(record.WorldX, record.WorldZ),
                        Yaw = record.RotationY
                    });
            }
            middle = Vector2.zero;
            if (found.Count == 0)
                return found;
            middle = new Vector2(Mathf.Round((found.Min(p => p.Offset.x) + found.Max(p => p.Offset.x)) / 2f), Mathf.Round((found.Min(p => p.Offset.y) + found.Max(p => p.Offset.y)) / 2f));
            foreach (var piece in found)
                piece.Offset -= middle;
            return found;
        }

        /// <summary>What follows once a group has been put down: with shift another copy, turned the same way.</summary>
        private void AfterGroup()
        {
            var turn = _furniture.Yaw;
            HideoutController.Unstick();
            Pick(BuilderTool.Select);
            if (_isGroupCopy && ShiftHeld)
            {
                var refusal = PluginServices.Building.FindBuildRefusal(Profile, _copies.Select(p => p.Definition.TypeId), out _);
                if (refusal.Length == 0)
                    BeginCopies(_copies, turn);
            }
        }
    }
}
