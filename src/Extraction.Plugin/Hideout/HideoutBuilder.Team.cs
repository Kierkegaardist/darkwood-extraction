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
    /// <summary>Where each man stands in a siege, and which bed is his.</summary>
    internal sealed partial class HideoutBuilder
    {
        private const float TurnDrag = 30f;
        private const float SandbagSnap = 75f;

        private bool _turning;
        private Vector2 _stationAt;
        private float _stationYaw;
        private string _stationShown;

        /// <summary>The man whose post is being chosen, or null.</summary>
        internal string ManId { get; private set; }

        internal void PickMan(string id)
        {
            Pick(BuilderTool.Station);
            ManId = id;
            _turning = false;
            _stationShown = null;
            Revision++;
        }

        internal void ClearStation(string id)
        {
            Coordinator?.RequestTeamChange("clear the post", service => service.ClearStation(id));
            Revision++;
        }

        internal void ClearMerchantSpot()
        {
            Report(Coordinator?.RequestTeamChange("reset trader spot", service => service.ClearMerchantSpot()));
            (PluginServices.Hideout as HideoutController)?.RefreshMerchantPosition();
            _stationShown = null;
            Revision++;
        }

        /// <summary>Marks the posts of everyone else and the live trader spawn.</summary>
        internal void ShowStations(bool visible)
        {
            var config = PluginServices.Catalog.Furniture;
            var marks = !visible ? new List<KeyValuePair<Vector2, float>>() : TeamPolicy.Members(Profile).Select(p => TeamPolicy.StationOf(config, Profile, p)).Where(s => s != null)
                .Select(s => new KeyValuePair<Vector2, float>(new Vector2(s.X, s.Z), s.Yaw)).ToList();
            if (visible && PluginServices.Hideout is HideoutController hideout && hideout.HasLiveMerchant)
                marks.Add(new KeyValuePair<Vector2, float>(hideout.MerchantSpotFlat, hideout.MerchantYaw));
            _overlay.ShowStations(marks);
        }

        private void TickStation(Vector2 at, bool press, bool overUi)
        {
            var config = PluginServices.Catalog.Furniture;
            if (ManId == TeamPolicy.TraderId)
            {
                var hasCustom = Profile?.Hideout?.MerchantSpot != null;
                Hint = _turning ? "[MOUSE] TURN   [RELEASE] SET   [RMB] CANCEL"
                    : (UiInput.ControllerMode ? "[HOLD A] PLACE TRADER   " : "[LMB] PLACE TRADER, DRAG TO TURN   ")
                    + (hasCustom ? "[X] RESET DEFAULT   " : string.Empty)
                    + (UiInput.ControllerMode ? "[B] BACK" : "[RMB] BACK");
                if (!_turning && hasCustom && (BuilderInput.GetKeyDown(KeyCode.X) || UiInput.PadDown("X")))
                {
                    ClearMerchantSpot();
                    return;
                }
                if (overUi && !_turning)
                {
                    Show("ui", string.Empty, string.Empty, () => _overlay.ClearStroke());
                    return;
                }
                if (!_turning)
                {
                    _stationAt = at;
                    _stationYaw = OutwardYaw(at);
                }
                else if ((at - _stationAt).magnitude > TurnDrag)
                    _stationYaw = Mathf.Repeat(Mathf.Atan2(at.x - _stationAt.x, at.y - _stationAt.y) * Mathf.Rad2Deg, 360f);

                var traderRefusal = TeamPolicy.FindMerchantSpotRefusal(config, Profile, _stationAt.x, _stationAt.y);
                if (traderRefusal.Length == 0 && !Core.isPointWalkable(new Vector3(_stationAt.x, Core.getYpos(PosType.character, false), _stationAt.y)))
                    traderRefusal = "BLOCKED";
                Show("trader:" + Mathf.RoundToInt(_stationAt.x) + "," + Mathf.RoundToInt(_stationAt.y) + "," + Mathf.RoundToInt(_stationYaw) + traderRefusal,
                    "TRADER SPAWN", traderRefusal, () => _overlay.ShowStation(_stationAt, _stationYaw, traderRefusal.Length == 0));
                if (press && traderRefusal.Length == 0)
                    _turning = true;
                else if (_turning && !BuilderInput.GetMouseButton(0) && !UiInput.PadHeld("A"))
                {
                    _turning = false;
                    _stationShown = null;
                    if (traderRefusal.Length > 0)
                        return;
                    float x = _stationAt.x, z = _stationAt.y, yaw = _stationYaw;
                    Report(Coordinator?.RequestTeamChange("move trader", service => service.SetMerchantSpot(x, z, yaw)));
                    (PluginServices.Hideout as HideoutController)?.RefreshMerchantPosition();
                    Revision++;
                }
                return;
            }
            if (ManId == TeamPolicy.PlayerId)
            {
                Hint = UiInput.ControllerMode ? "[A] ON BED: SET YOUR BED   [B] BACK" : "[LMB] ON BED: SET YOUR BED   [RMB] BACK";
                if (overUi)
                {
                    Show("ui", string.Empty, string.Empty, () => _overlay.ClearStroke());
                    return;
                }
                var targetBed = PluginServices.Furniture?.BuiltAt(at);
                if (targetBed != null && HideoutBuildPolicy.IsBed(config.Find(targetBed.TypeId)))
                {
                    var isYours = HideoutBuildPolicy.IsPlayerBed(config, Profile, targetBed.FurnitureId);
                    Show("pbed" + targetBed.FurnitureId + isYours, HideoutBuildPolicy.LabelOf(config, Profile, targetBed) + (isYours ? "  (YOUR BED)" : "  \u2192  YOU"), string.Empty,
                        () => _overlay.ShowMark(PluginServices.Furniture.AreaOf(targetBed.FurnitureId), true));
                    if (press && !isYours)
                    {
                        Report(Coordinator?.RequestTeamChange("set your bed", service => service.SetPlayerBed(targetBed.FurnitureId)));
                        _stationShown = null;
                        Revision++;
                    }
                    return;
                }
                Show("pbed_none", "YOUR BED: SELECT BED", string.Empty, () => _overlay.ClearStroke());
                return;
            }

            var man = TeamPolicy.Members(Profile).Find(p => p.Id == ManId);
            if (man == null)
            {
                Pick(BuilderTool.Select);
                return;
            }

            Hint = _turning ? "[MOUSE] TURN   [RELEASE] SET   [RMB] CANCEL"
                : UiInput.ControllerMode ? "[HOLD A] POST AND DIRECTION   [A] ON BED: ASSIGN   [X] CLEAR POST   [B] BACK" : "[LMB] POST, DRAG TO TURN   [LMB] ON BED: ASSIGN   [X] CLEAR POST   [RMB] BACK";
            if (!_turning && man.Station != null && (BuilderInput.GetKeyDown(KeyCode.X) || UiInput.PadDown("X")))
            {
                ClearStation(man.Id);
                return;
            }

            if (overUi && !_turning)
            {
                Show("ui", string.Empty, string.Empty, () => _overlay.ClearStroke());
                return;
            }

            var bed = _turning ? null : PluginServices.Furniture?.BuiltAt(at);
            if (bed != null && HideoutBuildPolicy.IsBed(config.Find(bed.TypeId)))
            {
                if (HideoutBuildPolicy.IsPlayerBed(config, Profile, bed.FurnitureId))
                {
                    Show("bed_player" + bed.FurnitureId, HideoutBuildPolicy.LabelOf(config, Profile, bed), "YOUR BED",
                        () => _overlay.ShowMark(PluginServices.Furniture.AreaOf(bed.FurnitureId), false));
                    return;
                }
                var own = man.BedId == bed.FurnitureId;
                Show("bed" + bed.FurnitureId + own, HideoutBuildPolicy.LabelOf(config, Profile, bed) + (own ? "  \u2192  ANY MAN" : "  \u2192  " + man.Name), string.Empty,
                    () => _overlay.ShowMark(PluginServices.Furniture.AreaOf(bed.FurnitureId), true));
                if (press)
                {
                    Report(Coordinator?.RequestTeamChange("assign the bed", service => service.ToggleBed(man.Id, bed.FurnitureId)));
                    _stationShown = null;
                    Revision++;
                }
                return;
            }

            if (!_turning)
            {
                _stationAt = at;
                _stationYaw = OutwardYaw(at);
                var post = PostNear(at);
                if (post != null)
                {
                    _stationAt = new Vector2(post.Stand.x, post.Stand.z);
                    _stationYaw = Mathf.Repeat(post.Yaw + 180f, 360f);
                }
            }
            else if ((at - _stationAt).magnitude > TurnDrag && PostNear(_stationAt) == null)
                _stationYaw = Mathf.Repeat(Mathf.Atan2(at.x - _stationAt.x, at.y - _stationAt.y) * Mathf.Rad2Deg, 360f);

            var refusal = TeamPolicy.FindStationRefusal(config, Profile, man, _stationAt.x, _stationAt.y);
            if (refusal.Length == 0 && !Core.isPointWalkable(new Vector3(_stationAt.x, Core.getYpos(PosType.character, false), _stationAt.y)))
                refusal = "BLOCKED";
            Show(Mathf.RoundToInt(_stationAt.x) + "," + Mathf.RoundToInt(_stationAt.y) + "," + Mathf.RoundToInt(_stationYaw) + refusal, "POST: " + man.Name, refusal,
                () => _overlay.ShowStation(_stationAt, _stationYaw, refusal.Length == 0));
            if (press && refusal.Length == 0)
                _turning = true;
            else if (_turning && !BuilderInput.GetMouseButton(0) && !UiInput.PadHeld("A"))
            {
                _turning = false;
                _stationShown = null;
                if (refusal.Length > 0)
                    return;
                float x = _stationAt.x, z = _stationAt.y, yaw = _stationYaw;
                Report(Coordinator?.RequestTeamChange("set the post", service => service.SetStation(man.Id, x, z, yaw)));
                Revision++;
            }
        }

        private void Report(Domain.Economy.TradeResult result)
        {
            Problem = result == null ? "NOT NOW" : result.Success ? string.Empty : result.Message;
        }

        /// <summary>Draws only what has changed.</summary>
        private void Show(string key, string label, string problem, Action draw)
        {
            if (_stationShown == key)
                return;
            _stationShown = key;
            Label = label;
            Problem = problem;
            draw();
        }

        private static FiringPost PostNear(Vector2 at)
        {
            var point = new Vector3(at.x, 0f, at.y);
            return (PluginServices.Furniture?.Barricades.Posts() ?? new List<FiringPost>())
                .Where(p => Mathf.Min(Raid.RaidWorldUtil.FlatDistance(p.Center, point), Raid.RaidWorldUtil.FlatDistance(p.Stand, point)) < SandbagSnap)
                .OrderBy(p => Raid.RaidWorldUtil.FlatDistance(p.Stand, point)).FirstOrDefault();
        }

        /// <summary>To the closest way in, else away from the middle of the house.</summary>
        private static float OutwardYaw(Vector2 at)
        {
            var best = at - PluginServices.StructureView.Bounds(0f).center;
            var closest = 260f;
            foreach (var opening in PluginServices.StructureView.Grid.Openings)
            {
                var line = HideoutPlanGrid.ToWorld(opening.Line);
                var middle = HideoutPlanGrid.ToWorld(opening.Start) + HideoutPlanGrid.OpeningEdges * HideoutPlanGrid.CellSize / 2f;
                var way = (opening.Vertical ? new Vector2(line, middle) : new Vector2(middle, line)) - at;
                if (way.magnitude >= closest)
                    continue;
                closest = way.magnitude;
                best = way;
            }
            return Mathf.Repeat(Mathf.Atan2(best.x, best.y) * Mathf.Rad2Deg, 360f);
        }
    }
}
