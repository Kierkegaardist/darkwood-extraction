using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>One big leaf of the journal, laid on its side: the head, two columns and a foot between two rules.</summary>
    internal abstract class StationSheet : WrittenPages
    {
        protected const float L = 400f;
        protected const float R = 1520f;
        protected const float Wide = R - L;
        protected const float ListTop = 315f;
        private const float Clear = 12f;

        protected StationSheet(Transform parent, string name, Action onClose)
            : base(parent, name, onClose)
        {
        }

        protected override void DrawSheets()
        {
            Paper.Shadow(Sheets, 288f, 90f, 1344f, 900f);
            RectTransform leaf = SovietUiStyle.NewRect("Leaf", Sheets);
            leaf.anchorMin = leaf.anchorMax = new Vector2(0f, 1f);
            leaf.pivot = new Vector2(0.5f, 0.5f);
            leaf.anchoredPosition = new Vector2(960f, -540f);
            leaf.sizeDelta = new Vector2(900f, 1344f);
            leaf.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Paper.Piece(leaf, Paper.Leaf, new Rect(248f, 9f, 240f, 360f), 0f, 0f, 900f, 1344f, Paper.Lit);
        }

        /// <summary>As many lines as it takes. Returns by how much the last one lies lower than the first.</summary>
        protected static float Block(Transform parent, float x, float y, string text, float size, Color color, Side side, float width)
        {
            float down = 0f;
            foreach (string line in LinesOf(text, ref size, width))
            {
                Paper.Write(parent, x, y + down, line, size, color, side);
                down += Pitch;
            }

            return Mathf.Max(0f, down - Pitch);
        }

        /// <summary>A name and a value on one line. The name gets what the value leaves over.</summary>
        protected static float Pair(Transform parent, float left, float right, float y, string name, float nameSize, Color nameColor, string value, float valueSize, Color valueColor, float valueWidth)
        {
            float valueDown = Block(parent, right, y, value, valueSize, valueColor, Side.Right, valueWidth);
            float taken = value.Length == 0 ? 0f : Mathf.Min(valueWidth, Writing.WidthOf(value, SizeFor(value, valueSize, valueWidth))) + Clear;
            return Mathf.Max(valueDown, Block(parent, left, y, name, nameSize, nameColor, Side.Left, right - left - taken));
        }

        /// <summary>The reason at the foot of the sheet, to the right of what it forbids.</summary>
        protected void Foot(string text, Color color, float width)
        {
            float size = Paper.Body;
            List<string> lines = LinesOf(text, ref size, width);
            float y = lines.Count > 1 ? 839f : 856f;
            foreach (string line in lines)
            {
                Paper.Write(Body, R, y, line, size, color, Side.Right);
                y += 43f;
            }
        }

        /// <summary>The gamepad brings along the row it goes to.</summary>
        protected static void Reveal(RectTransform list, float top, float bottom)
        {
            ScrollRect area = list.GetComponentInParent<ScrollRect>();
            if (area == null || !UiInput.ControllerMode)
                return;
            float view = ((RectTransform)area.transform).sizeDelta.y, at = list.anchoredPosition.y;
            float to = top < at ? top : bottom > at + view ? bottom - view : at;
            list.anchoredPosition = new Vector2(list.anchoredPosition.x, Mathf.Clamp(to, 0f, Mathf.Max(0f, list.sizeDelta.y - view)));
        }

        /// <summary>Up and down through a list, on to the deed at the foot, and then to CLOSE.</summary>
        protected void LeadThrough(IList<InkButton> rows, InkButton deed, string lastRow)
        {
            List<InkButton> list = rows.Where(row => row != null).ToList();
            InkButton back = list.FirstOrDefault(row => row.name == lastRow) ?? list.FirstOrDefault();
            for (int i = 0; i < list.Count; i++)
                Lead(list[i], i > 0 ? list[i - 1] : null, i + 1 < list.Count ? list[i + 1] : deed ?? CloseButton, deed ?? CloseButton, deed ?? CloseButton);
            Lead(deed, back, CloseButton, null, back ?? CloseButton);
            Lead(CloseButton, deed ?? back, null, deed ?? back, null);
        }

        /// <summary>A list redrawn under the gamepad must not leave it with nothing.</summary>
        protected static bool HasFocus(InkButton button)
        {
            return EventSystem.current != null && button != null && EventSystem.current.currentSelectedGameObject == button.gameObject;
        }
    }
}
