using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Labels in build mode: what each room is and gives or still needs, or who has which post and bed.</summary>
    internal sealed class BuilderTags
    {
        private sealed class Tag
        {
            public RectTransform Rect;
            public Text Name;
            public Text State;
            public Vector3 At;
            public bool Used;
        }

        private const float RowHeight = 17f;
        private const float TagBelow = 62f;
        private const float OpeningTagIn = 48f;

        private readonly RectTransform _canvas;
        private readonly RectTransform _root;
        private readonly List<Tag> _tags = new List<Tag>();

        internal BuilderTags(RectTransform canvas, Transform parent)
        {
            _canvas = canvas;
            _root = SovietUiStyle.NewRect("Tags", parent);
            SovietUiStyle.Stretch(_root, 0f, 0f, 0f, 0f);
        }

        internal void ShowRooms(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var rooms = HideoutRoomPolicy.RoomsOf(config, profile).Where(r => r.Kind != null).ToList();
            Hide();
            foreach (var room in rooms)
            {
                // In the middle of its longest row, so that it is inside of rooms with corners as well.
                var row = room.Cells.GroupBy(c => c[1]).OrderByDescending(g => g.Count()).ThenBy(g => Mathf.Abs(g.Key - (float)room.Cells.Average(c => c[1]))).First();
                Put(room.Kind.DisplayName + (room.Crowded ? "  CROWDED" : string.Empty), room.Works ? SovietUiStyle.Bone : SovietUiStyle.Ash, room.Works ? HideoutRoomPolicy.Effects(config, profile, room) : HideoutRoomPolicy.MissingText(room),
                    room.Works && !room.Crowded ? SovietUiStyle.MossBright : SovietUiStyle.Ember, new Vector3((HideoutPlanGrid.ToWorld(row.Min(c => c[0])) + HideoutPlanGrid.ToWorld(row.Max(c => c[0]) + 1)) / 2f, 0f, HideoutPlanGrid.ToWorld(row.Key) + HideoutPlanGrid.CellSize / 2f));
            }
        }

        internal void ShowMen(FurnitureCatalogConfig config, CampaignProfile profile, string chosen)
        {
            Hide();
            var ownBed = HideoutBuildPolicy.PlayerBed(config, profile);
            if (ownBed != null)
            {
                var ownArea = PluginServices.Furniture?.AreaOf(ownBed.FurnitureId) ?? new Rect();
                var ownAt = ownArea.width > 0f ? new Vector3(ownArea.center.x, 0f, ownArea.center.y) : new Vector3(ownBed.WorldX, 0f, ownBed.WorldZ);
                Put("YOU", chosen == TeamPolicy.PlayerId ? SovietUiStyle.Ember : SovietUiStyle.Bone, "YOUR BED", SovietUiStyle.MossBright, ownAt);
            }
            if (PluginServices.Hideout is HideoutController hideout && hideout.HasLiveMerchant)
            {
                var custom = profile.Hideout?.MerchantSpot != null;
                Put("TRADER", chosen == TeamPolicy.TraderId ? SovietUiStyle.Ember : SovietUiStyle.Bone, custom ? "CUSTOM" : "DEFAULT",
                    custom ? SovietUiStyle.MossBright : SovietUiStyle.Ash, new Vector3(hideout.MerchantSpotFlat.x, 0f, hideout.MerchantSpotFlat.y - TagBelow));
            }
            var beds = TeamPolicy.AssignBeds(config, profile);
            foreach (var man in TeamPolicy.Members(profile))
            {
                var name = man.Id == chosen ? SovietUiStyle.Ember : SovietUiStyle.Bone;
                var station = TeamPolicy.StationOf(config, profile, man);
                if (station != null)
                    Put(man.Name, name, "POST", SovietUiStyle.MossBright, new Vector3(station.X, 0f, station.Z - TagBelow));
                if (beds.TryGetValue(man.Id, out var bed))
                {
                    var bedArea = PluginServices.Furniture?.AreaOf(bed.FurnitureId) ?? new Rect();
                    var bedAt = bedArea.width > 0f ? new Vector3(bedArea.center.x, 0f, bedArea.center.y) : new Vector3(bed.WorldX, 0f, bed.WorldZ);
                    Put(man.Name, name, bed.FurnitureId == man.BedId ? "OWN BED" : "ANY BED", bed.FurnitureId == man.BedId ? SovietUiStyle.MossBright : SovietUiStyle.Ash, bedAt);
                }
            }
        }

        /// <summary>How strong each way in is, and what covers it.</summary>
        internal void ShowDefense(List<DefenseOpening> openings)
        {
            Hide();
            foreach (var o in openings)
            {
                var cover = (o.Men > 0 ? "MEN " + o.Men + "  " : string.Empty) + (o.Traps > 0 ? "TRAPS " + o.Traps + "  " : string.Empty) + (o.Cameras > 0 ? "CAM " + o.Cameras : string.Empty);
                Put(HideoutBuilder.StateOf(o), o.IsOpen ? SovietUiStyle.BloodBright : o.IsDamaged || !o.Record.Barricaded ? SovietUiStyle.Ember : SovietUiStyle.MossBright,
                    cover.Length > 0 ? cover.Trim() : "NO COVER", o.IsCovered ? SovietUiStyle.MossBright : SovietUiStyle.Ash, new Vector3(o.X - o.OutX * OpeningTagIn, 0f, o.Z - o.OutZ * OpeningTagIn), -o.OutX);
            }
        }

        /// <summary>Adds what makes the house invalid to the labels that are shown.</summary>
        internal void AppendCompliance(HideoutOpeningReport report)
        {
            if (report == null || report.IsCompliant)
                return;
            foreach (var span in report.SolidWallSpans)
                Put("NEEDS OPENING", SovietUiStyle.BloodBright, "SOLID " + span.Length + "/" + span.MaxAllowed, SovietUiStyle.Ember, new Vector3(span.CenterX, 0f, span.CenterZ));
            foreach (var choke in report.ChokeRooms)
                Put(choke.Reason, SovietUiStyle.BloodBright, choke.Reason == "CLUSTERED ENTRIES" ? "SPREAD ENTRIES" : "NEEDS 2 WAYS", SovietUiStyle.Ember, new Vector3(choke.CenterX, 0f, choke.CenterZ));
            foreach (var s in report.ShieldedOpenings)
                Put("SHIELDED", SovietUiStyle.BloodBright, "BLOCKED OUTSIDE", SovietUiStyle.Ember, new Vector3(s.WorldX, 0f, s.WorldZ));
            if (report.FreestandingWalls.Count > 0)
            {
                const float half = HideoutPlanGrid.CellSize / 2f;
                var x = report.FreestandingWalls.Average(e => HideoutPlanGrid.ToWorld(e.Vertical ? e.Line : e.At) + (e.Vertical ? 0f : half));
                var z = report.FreestandingWalls.Average(e => HideoutPlanGrid.ToWorld(e.Vertical ? e.At : e.Line) + (e.Vertical ? half : 0f));
                Put("YARD WALL", SovietUiStyle.BloodBright, "NEEDS FLOOR", SovietUiStyle.Ember, new Vector3(x, 0f, z));
            }
        }

        private void Hide()
        {
            foreach (var tag in _tags)
                tag.Used = false;
        }

        /// <param name="side">-1 ends there, 1 begins there, 0 is centered.</param>
        private void Put(string name, Color nameColor, string state, Color stateColor, Vector3 at, float side = 0f)
        {
            var tag = _tags.Find(t => !t.Used);
            if (tag == null)
                _tags.Add(tag = Create());
            tag.Used = true;
            tag.At = at;
            tag.Rect.pivot = new Vector2(0.5f - side / 2f, 0.5f);
            tag.Name.text = name;
            tag.Name.color = nameColor;
            tag.State.text = state;
            tag.State.color = stateColor;
            var width = Mathf.Max(tag.Name.preferredWidth, tag.State.preferredWidth) + 18f;
            tag.Rect.sizeDelta = new Vector2(width, 2f * RowHeight + 6f);
            SovietUiStyle.TopLeft(tag.Name.rectTransform, 0f, 3f, width, RowHeight);
            SovietUiStyle.TopLeft(tag.State.rectTransform, 0f, 3f + RowHeight, width, RowHeight);
        }

        internal void Tick()
        {
            var camera = Camera.main;
            var scale = _canvas.localScale.x > 0f ? _canvas.localScale.x : 1f;
            foreach (var tag in _tags)
            {
                var shown = tag.Used && camera != null;
                if (tag.Rect.gameObject.activeSelf != shown)
                    tag.Rect.gameObject.SetActive(shown);
                if (shown)
                    tag.Rect.anchoredPosition = (Vector2)camera.WorldToScreenPoint(tag.At) / scale;
            }
        }

        private Tag Create()
        {
            var back = SovietUiStyle.CreatePanel("Room", _root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.72f), false);
            back.raycastTarget = false;
            var tag = new Tag { Rect = back.rectTransform };
            tag.Rect.anchorMin = tag.Rect.anchorMax = Vector2.zero;
            tag.Rect.pivot = new Vector2(0.5f, 0.5f);
            tag.Name = SovietUiStyle.CreateText("Name", tag.Rect, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            tag.State = SovietUiStyle.CreateText("State", tag.Rect, string.Empty, 12, SovietUiStyle.MossBright, TextAnchor.MiddleCenter, FontStyle.Bold);
            tag.Name.raycastTarget = tag.State.raycastTarget = false;
            return tag;
        }
    }
}
