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
    /// <summary>Slips of paper in build mode: what each room is and gives or still needs, or who has which post and bed. None lies on another.</summary>
    internal sealed class BuilderTags
    {
        private enum Order
        {
            Violation,
            Opening,
            Man,
            Room
        }

        private sealed class Tag
        {
            public string Key;
            public Order Order;
            public string Name;
            public float Side;
            public Vector3 At;
            public Vector2 Size;
            public RectTransform Rect;
            public Image Tie;
            /// <summary>How far it lies from its place, because others were there first.</summary>
            public Vector2 Moved;
        }

        internal const float NameSize = 1.625f;
        internal const float StateSize = 1.5f;
        internal const float NameRow = 38f;
        internal const float StateRow = 29f;
        internal const float Top = 78f;
        internal const float Bottom = 774f;
        private const float Edge = 8f;
        private const float MaxWidth = 320f;
        private const float Gap = 8f;
        private const float TagBelow = 62f;
        private const float OpeningTagIn = 48f;
        /// <summary>Health, stamina and the slots of the belt.</summary>
        private static readonly Rect[] Hud = { new Rect(0f, 0f, 306f, 108f), new Rect(0f, 136f, 66f, 250f) };

        private readonly RectTransform _canvas;
        private readonly RectTransform _ties;
        private readonly RectTransform _slips;
        private readonly Dictionary<string, Vector2> _moved = new Dictionary<string, Vector2>();
        private readonly List<Rect> _taken = new List<Rect>();
        private List<Tag> _tags = new List<Tag>();

        internal BuilderTags(RectTransform canvas, Transform page)
        {
            _canvas = canvas;
            _ties = Paper.Layer("Ties", page);
            _slips = Paper.Layer("Tags", page);
        }

        internal void ShowRooms(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var rooms = HideoutRoomPolicy.RoomsOf(config, profile).Where(r => r.Kind != null).ToList();
            Clear();
            foreach (var room in rooms)
            {
                // In the middle of its longest row, so that it is inside of rooms with corners as well.
                var row = room.Cells.GroupBy(c => c[1]).OrderByDescending(g => g.Count()).ThenBy(g => Mathf.Abs(g.Key - (float)room.Cells.Average(c => c[1]))).First();
                Put(Order.Room, room.Kind.DisplayName + (room.Crowded ? "  CROWDED" : string.Empty), room.Crowded ? Paper.Red : Paper.Ink,
                    room.Works ? HideoutRoomPolicy.Effects(config, profile, room) : HideoutRoomPolicy.MissingText(room), room.Works ? Paper.Grey : Paper.Red,
                    new Vector3((HideoutPlanGrid.ToWorld(row.Min(c => c[0])) + HideoutPlanGrid.ToWorld(row.Max(c => c[0]) + 1)) / 2f, 0f, HideoutPlanGrid.ToWorld(row.Key) + HideoutPlanGrid.CellSize / 2f));
            }
        }

        internal void ShowMen(FurnitureCatalogConfig config, CampaignProfile profile, string chosen)
        {
            Clear();
            var ownBed = HideoutBuildPolicy.PlayerBed(config, profile);
            if (ownBed != null)
                Put(Order.Man, "YOU", Paper.Ink, "YOUR BED", Paper.Grey, BedAt(ownBed), 0f, chosen == TeamPolicy.PlayerId);
            if (PluginServices.Hideout is HideoutController hideout && hideout.HasLiveMerchant)
            {
                Put(Order.Man, "TRADER", Paper.Ink, profile.Hideout?.MerchantSpot != null ? "CUSTOM" : "DEFAULT", Paper.Grey,
                    new Vector3(hideout.MerchantSpotFlat.x, 0f, hideout.MerchantSpotFlat.y - TagBelow), 0f, chosen == TeamPolicy.TraderId);
            }
            var beds = TeamPolicy.AssignBeds(config, profile);
            foreach (var man in TeamPolicy.Members(profile))
            {
                var station = TeamPolicy.StationOf(config, profile, man);
                if (station != null)
                    Put(Order.Man, man.Name, Paper.Ink, "POST", Paper.Grey, new Vector3(station.X, 0f, station.Z - TagBelow), 0f, man.Id == chosen);
                if (beds.TryGetValue(man.Id, out var bed))
                    Put(Order.Man, man.Name, Paper.Ink, bed.FurnitureId == man.BedId ? "OWN BED" : "ANY BED", Paper.Grey, BedAt(bed), 0f, man.Id == chosen);
            }
        }

        private static Vector3 BedAt(HideoutBuiltFurnitureRecord bed)
        {
            var area = PluginServices.Furniture?.AreaOf(bed.FurnitureId) ?? new Rect();
            return area.width > 0f ? new Vector3(area.center.x, 0f, area.center.y) : new Vector3(bed.WorldX, 0f, bed.WorldZ);
        }

        /// <summary>How strong each way in is, and what covers it.</summary>
        internal void ShowDefense(List<DefenseOpening> openings)
        {
            Clear();
            foreach (var o in openings)
            {
                var cover = (o.Men > 0 ? "MEN " + o.Men + "  " : string.Empty) + (o.Traps > 0 ? "TRAPS " + o.Traps + "  " : string.Empty) + (o.Cameras > 0 ? "CAM " + o.Cameras : string.Empty);
                Put(Order.Opening, HideoutBuilder.StateOf(o), o.IsOpen || o.IsDamaged || !o.Record.Barricaded ? Paper.Red : Paper.Ink,
                    cover.Length > 0 ? cover.Trim() : "NO COVER", o.IsCovered ? Paper.Grey : Paper.Red, new Vector3(o.X - o.OutX * OpeningTagIn, 0f, o.Z - o.OutZ * OpeningTagIn), -o.OutX);
            }
        }

        /// <summary>Adds what makes the house invalid to the labels that are shown.</summary>
        internal void AppendCompliance(HideoutOpeningReport report)
        {
            if (report == null || report.IsCompliant)
                return;
            foreach (var span in report.SolidWallSpans)
                Violation("NEEDS OPENING", "SOLID " + span.Length + "/" + span.MaxAllowed, new Vector3(span.CenterX, 0f, span.CenterZ));
            foreach (var choke in report.ChokeRooms)
                Violation(choke.Reason, choke.Reason == "CLUSTERED ENTRIES" ? "SPREAD ENTRIES" : "NEEDS 2 WAYS", new Vector3(choke.CenterX, 0f, choke.CenterZ));
            foreach (var s in report.ShieldedOpenings)
                Violation("SHIELDED", "BLOCKED OUTSIDE", new Vector3(s.WorldX, 0f, s.WorldZ));
            if (report.FreestandingWalls.Count > 0)
            {
                const float half = HideoutPlanGrid.CellSize / 2f;
                var x = report.FreestandingWalls.Average(e => HideoutPlanGrid.ToWorld(e.Vertical ? e.Line : e.At) + (e.Vertical ? 0f : half));
                var z = report.FreestandingWalls.Average(e => HideoutPlanGrid.ToWorld(e.Vertical ? e.At : e.Line) + (e.Vertical ? half : 0f));
                Violation("YARD WALL", "NEEDS FLOOR", new Vector3(x, 0f, z));
            }
        }

        private void Violation(string name, string state, Vector3 at)
        {
            Put(Order.Violation, name, Paper.Red, state, Paper.Red, at);
        }

        private void Clear()
        {
            _moved.Clear();
            foreach (var tag in _tags)
                _moved[tag.Key] = tag.Moved;
            SovietUiStyle.Clear(_ties);
            SovietUiStyle.Clear(_slips);
            _tags = new List<Tag>();
        }

        /// <param name="side">-1 ends there, 1 begins there, 0 is centered.</param>
        private void Put(Order order, string name, Color nameInk, string state, Color stateInk, Vector3 at, float side = 0f, bool marked = false)
        {
            var lines = Paper.Wrap(state, StateSize, MaxWidth);
            var width = Mathf.Max(Writing.WidthOf(name, NameSize), lines.Select(l => Writing.WidthOf(l, StateSize)).DefaultIfEmpty(0f).Max()) + 28f;
            var height = NameRow + StateRow * lines.Count;
            var rect = SovietUiStyle.NewRect("Slip", _slips);
            Slip(rect, width, height);
            Paper.Write(rect, width / 2f, 28f, name, NameSize, nameInk, Side.Center);
            for (var i = 0; i < lines.Count; i++)
                Paper.Write(rect, width / 2f, 28f + StateRow * (i + 1), lines[i], StateSize, stateInk, Side.Center);
            if (marked)
                Paper.Underline(rect, width / 2f - Writing.WidthOf(name, NameSize) / 2f, 34f, Writing.WidthOf(name, NameSize), Paper.Red);
            var tie = SovietUiStyle.CreatePanel("Tie", _ties, Paper.RuleInk, false);
            tie.rectTransform.anchorMin = tie.rectTransform.anchorMax = new Vector2(0f, 1f);
            tie.rectTransform.pivot = new Vector2(0f, 0.5f);
            var tag = new Tag
            {
                Key = order + "|" + name + "|" + Mathf.RoundToInt(at.x) + "|" + Mathf.RoundToInt(at.z), Order = order, Name = name,
                At = at, Size = new Vector2(width, height), Rect = rect, Tie = tie, Side = side
            };
            _moved.TryGetValue(tag.Key, out tag.Moved);
            rect.gameObject.SetActive(false);
            tie.gameObject.SetActive(false);
            _tags.Add(tag);
        }

        /// <summary>A small piece of paper under what is written there.</summary>
        internal static void Slip(RectTransform rect, float width, float height)
        {
            SovietUiStyle.TopLeft(rect, 0f, 0f, width, height);
            Paper.Piece(rect, Paper.Leaf, new Rect(8f, 10f, 95f, Mathf.Round(height / 2f)), 0f, 0f, width, height, new Color(0.94f, 0.94f, 0.94f, 1f));
        }

        /// <summary>A place on the screen, in pixels from the lower left corner, as a place on the page.</summary>
        internal static Vector2 ToPage(RectTransform canvas, Vector2 screen)
        {
            var scale = canvas.localScale.x > 0f ? canvas.localScale.x : 1f;
            return new Vector2(960f + (screen.x - Screen.width / 2f) / scale, 540f - (screen.y - Screen.height / 2f) / scale);
        }

        /// <summary>Half of what the screen shows of the page to the side.</summary>
        internal static float HalfWidth(RectTransform canvas)
        {
            return Screen.width / 2f / (canvas.localScale.x > 0f ? canvas.localScale.x : 1f);
        }

        /// <param name="pointer">Where the label at the pointer lies. Without a width there is none.</param>
        /// <param name="named">What that label says.</param>
        internal void Tick(Rect pointer, string named)
        {
            var camera = Camera.main;
            var half = HalfWidth(_canvas);
            float left = 960f - half + Edge, right = 960f + half - Edge;
            _taken.Clear();
            foreach (var part in Hud)
                _taken.Add(new Rect(part.x + 960f - half, part.y, part.width, part.height));
            if (pointer.width > 0f)
                _taken.Add(pointer);
            var ordered = _tags.OrderBy(t => (int)t.Order).ToList();
            foreach (var tag in ordered)
            {
                var anchor = camera != null ? ToPage(_canvas, camera.WorldToScreenPoint(tag.At)) : Vector2.zero;
                // The pointer says the same already.
                var repeats = pointer.width > 0f && named == tag.Name && tag.Order == Order.Opening && (anchor - pointer.center).magnitude < 220f;
                var found = false;
                var at = new Rect();
                if (camera != null && !repeats && anchor.x > left && anchor.x < right && anchor.y > Top && anchor.y < Bottom)
                {
                    var home = new Rect(anchor.x - tag.Size.x * (0.5f - tag.Side / 2f), anchor.y - tag.Size.y / 2f, tag.Size.x, tag.Size.y);
                    home.x = Mathf.Clamp(home.x, left, right - home.width);
                    home.y = Mathf.Clamp(home.y, Top, Bottom - home.height);
                    found = Find(home, tag, left, right, out at);
                    if (found)
                    {
                        tag.Moved = at.position - home.position;
                        Tie(tag, at, anchor);
                    }
                }
                if (tag.Rect.gameObject.activeSelf != found)
                    tag.Rect.gameObject.SetActive(found);
                if (!found)
                {
                    if (tag.Tie.gameObject.activeSelf)
                        tag.Tie.gameObject.SetActive(false);
                    continue;
                }
                _taken.Add(at);
                tag.Rect.anchoredPosition = new Vector2(Mathf.Round(at.x), -Mathf.Round(at.y));
            }
        }

        private bool Find(Rect home, Tag tag, float left, float right, out Rect found)
        {
            // It goes back only when there is clearly room again, so that it does not jump to and fro.
            if (tag.Moved != Vector2.zero && !IsFree(home, left, right, Gap + 12f) && Try(home, tag.Moved, left, right, out found))
                return true;
            if (Try(home, Vector2.zero, left, right, out found))
                return true;
            float down = home.height + Gap, across = home.width + Gap;
            for (var column = 0; column <= 2; column++)
            {
                for (var row = column == 0 ? 1 : 0; row <= 3; row++)
                {
                    foreach (var x in column == 0 ? new[] { 0f } : new[] { across * column, -across * column })
                    {
                        foreach (var y in row == 0 ? new[] { 0f } : new[] { down * row, -down * row })
                        {
                            if (Try(home, new Vector2(x, y), left, right, out found))
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        private bool Try(Rect home, Vector2 by, float left, float right, out Rect found)
        {
            found = new Rect(home.position + by, home.size);
            return IsFree(found, left, right, Gap);
        }

        private bool IsFree(Rect area, float left, float right, float gap)
        {
            if (area.x < left - 0.5f || area.xMax > right + 0.5f || area.y < Top - 0.5f || area.yMax > Bottom + 0.5f)
                return false;
            var wide = new Rect(area.x - gap, area.y - gap, area.width + 2f * gap, area.height + 2f * gap);
            foreach (var other in _taken)
            {
                if (other.Overlaps(wide))
                    return false;
            }
            return true;
        }

        /// <summary>A line from a slip that had to move to the place it is about.</summary>
        private static void Tie(Tag tag, Rect at, Vector2 anchor)
        {
            var from = new Vector2(Mathf.Clamp(anchor.x, at.x, at.xMax), Mathf.Clamp(anchor.y, at.y, at.yMax));
            var way = anchor - from;
            var shown = tag.Moved != Vector2.zero && way.magnitude > 6f;
            if (tag.Tie.gameObject.activeSelf != shown)
                tag.Tie.gameObject.SetActive(shown);
            if (!shown)
                return;
            var line = tag.Tie.rectTransform;
            line.anchoredPosition = new Vector2(from.x, -from.y);
            line.sizeDelta = new Vector2(way.magnitude, 2f);
            line.localRotation = Quaternion.Euler(0f, 0f, -Mathf.Atan2(way.y, way.x) * Mathf.Rad2Deg);
        }
    }
}
