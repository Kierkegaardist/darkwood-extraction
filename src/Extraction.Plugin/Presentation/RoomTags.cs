using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Build mode: what each room is, and what it gives or still needs.</summary>
    internal sealed class RoomTags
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

        private readonly RectTransform _canvas;
        private readonly RectTransform _root;
        private readonly List<Tag> _tags = new List<Tag>();

        internal RoomTags(RectTransform canvas, Transform parent)
        {
            _canvas = canvas;
            _root = SovietUiStyle.NewRect("RoomTags", parent);
            SovietUiStyle.Stretch(_root, 0f, 0f, 0f, 0f);
        }

        internal void Set(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var rooms = HideoutRoomPolicy.RoomsOf(config, profile).Where(r => r.Kind != null).ToList();
            while (_tags.Count < rooms.Count)
                _tags.Add(Create());
            for (var i = 0; i < _tags.Count; i++)
            {
                var tag = _tags[i];
                tag.Used = i < rooms.Count;
                if (!tag.Used)
                    continue;
                var room = rooms[i];
                tag.Name.text = room.Kind.DisplayName;
                tag.Name.color = room.Works ? SovietUiStyle.Bone : SovietUiStyle.Ash;
                tag.State.text = room.Works ? HideoutRoomPolicy.Effects(room.Kind) : HideoutRoomPolicy.MissingText(room);
                tag.State.color = room.Works ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
                var width = Mathf.Max(tag.Name.preferredWidth, tag.State.preferredWidth) + 18f;
                tag.Rect.sizeDelta = new Vector2(width, 2f * RowHeight + 6f);
                SovietUiStyle.TopLeft(tag.Name.rectTransform, 0f, 3f, width, RowHeight);
                SovietUiStyle.TopLeft(tag.State.rectTransform, 0f, 3f + RowHeight, width, RowHeight);
                // In the middle of its longest row, so that it is inside of rooms with corners as well.
                var row = room.Cells.GroupBy(c => c[1]).OrderByDescending(g => g.Count()).ThenBy(g => Mathf.Abs(g.Key - (float)room.Cells.Average(c => c[1]))).First();
                tag.At = new Vector3((HideoutPlanGrid.ToWorld(row.Min(c => c[0])) + HideoutPlanGrid.ToWorld(row.Max(c => c[0]) + 1)) / 2f, 0f, HideoutPlanGrid.ToWorld(row.Key) + HideoutPlanGrid.CellSize / 2f);
            }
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
