using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>What the writing on every paper page has in common.</summary>
    internal abstract class WrittenPages : PaperPanel
    {
        protected const float Small = 1.875f;
        protected const float Least = 1.75f;
        protected const float Pitch = 38f;

        protected WrittenPages(Transform parent, string name, Action onClose)
            : base(parent, name, onClose)
        {
        }

        /// <summary>A little smaller where that is enough to fit.</summary>
        protected static float SizeFor(string text, float size, float width)
        {
            while (size > Least && Writing.WidthOf(text, size) > width)
                size = Mathf.Max(Least, size - 0.125f);
            return size;
        }

        /// <summary>One line a little smaller if that is enough, and more of them if not.</summary>
        protected static List<string> LinesOf(string text, ref float size, float width)
        {
            size = SizeFor(text, size, width);
            return Paper.Wrap(text, size, width);
        }

        /// <summary>The same lines, and more of them where one is too long even in small writing.</summary>
        protected static List<string> Fitting(List<string> lines, float width)
        {
            return lines.SelectMany(line =>
            {
                float size = Paper.Body;
                return LinesOf(line, ref size, width);
            }).ToList();
        }

        protected static Writing Put(Transform parent, float x, float y, string text, float size, Color color, Side side, float width)
        {
            return Paper.Write(parent, x, y, text, SizeFor(text, size, width), color, side);
        }

        /// <summary>The y that the next line would have.</summary>
        protected static float Paragraph(Transform parent, float x, float y, string text, float size, Color color, float width, float pitch)
        {
            foreach (string line in Paper.Wrap(text, size, width))
            {
                Paper.Write(parent, x, y, line, size, color, Side.Left);
                y += pitch;
            }

            return y;
        }

        /// <summary>As many of these on a line as fit, and none of them torn apart if it can be helped.</summary>
        protected static List<string> Groups(IEnumerable<string> parts, float size, float width)
        {
            List<string> lines = new List<string>();
            foreach (string part in parts.Where(one => !string.IsNullOrEmpty(one)))
            {
                string longer = lines.Count > 0 ? lines[lines.Count - 1] + " / " + part : part;
                if (lines.Count > 0 && Writing.WidthOf(longer, size) <= width)
                    lines[lines.Count - 1] = longer;
                else
                    lines.AddRange(Paper.Wrap(part, size, width));
            }

            return lines;
        }

        /// <summary>One below the other. Returns the y after the last one.</summary>
        protected static float Stack(Transform parent, float x, float y, IEnumerable<string> lines, float size, Color color)
        {
            foreach (string line in lines)
            {
                Paper.Write(parent, x, y, line, size, color, Side.Left);
                y += Pitch;
            }

            return y;
        }

        /// <summary>One of several to choose from. A ring is around what is chosen.</summary>
        protected static InkButton Option(Transform parent, string name, float x, float y, string text, bool chosen, bool can, float width, Action onClick)
        {
            float size = SizeFor(text, Paper.Body, width), wide = Writing.WidthOf(text, size);
            if (chosen)
                Circle(parent, x, y, wide);
            if (!can)
            {
                Paper.Write(parent, x, y, text, size, Paper.Grey, Side.Left);
                return null;
            }

            if (!chosen)
                Paper.Underline(parent, x, y + 7f, wide, Paper.Ink);
            return Paper.Verb(parent, name, x, y, text, size, Paper.Ink, Side.Left, Mathf.Max(width, wide), onClick);
        }

        /// <summary>A ring around a word, level with it.</summary>
        protected static void Circle(Transform parent, float x, float y, float wide)
        {
            RectTransform ring = Paper.Ring(parent, x + wide / 2f, y - 11f, wide + (wide > 200f ? 66f : 46f), 46f, Paper.Red).rectTransform;
            // Pencils draw from the upper left corner, so the pivot stays there and the turn is made up for.
            Vector3 middle = new Vector3(ring.sizeDelta.x / 2f, -ring.sizeDelta.y / 2f);
            Quaternion turn = Quaternion.Euler(0f, 0f, -2.35f);
            ring.localRotation = turn;
            ring.anchoredPosition += (Vector2)(middle - turn * middle);
        }

        /// <summary>The place in a list where the coordinates of the page hold.</summary>
        protected static RectTransform OnPage(RectTransform list, float x, float y)
        {
            return SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Page", list), -x, -y, 1920f, 1080f);
        }

        /// <summary>Something that can be done: red and underlined.</summary>
        protected static InkButton Act(Transform parent, string name, float x, float y, string text, float size, Side side, float width, Action onClick)
        {
            size = SizeFor(text, size, width);
            float wide = Writing.WidthOf(text, size);
            InkButton button = Paper.Verb(parent, name, x, y, text, size, Paper.Red, side, Mathf.Max(width, wide), onClick);
            Paper.Underline(parent, x - wide * (int)side / 2f, y + 7f, wide, Paper.Red);
            return button;
        }

        protected static void Lead(InkButton from, InkButton up, InkButton down, InkButton left, InkButton right)
        {
            if (from != null)
                from.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = up, selectOnDown = down, selectOnLeft = left, selectOnRight = right };
        }

        /// <summary>The name of what has the focus, if it lies in this part of the page.</summary>
        protected static string FocusIn(Transform part)
        {
            GameObject chosen = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return chosen != null && chosen.transform.IsChildOf(part) ? chosen.name : null;
        }

        protected static void Focus(InkButton target)
        {
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(target != null ? target.gameObject : null);
        }

        protected static string Times(string name, int amount)
        {
            return amount > 1 ? name + " X" + amount : name;
        }
    }

    /// <summary>What the pages of an open journal have in common: two leaves and pairs across them.</summary>
    internal abstract class BookPages : WrittenPages
    {
        protected const float L = 380f;
        protected const float LR = 864f;
        protected const float R = 1040f;
        protected const float RR = 1524f;
        protected const float Leaf = 484f;
        private const float Clear = 16f;

        protected BookPages(Transform parent, string name, Action onClose)
            : base(parent, name, onClose)
        {
        }

        protected override void DrawSheets()
        {
            Paper.OpenBook(Sheets, Paper.Spread);
        }

        /// <summary>A name and at the other edge its value. The value has the first claim on the line.</summary>
        protected static void Pair(Transform parent, float left, float y, string name, string value, float size, Color nameColor, Color valueColor, float valueSize = 0f)
        {
            float end = left + Leaf;
            Writing right = Paper.Write(parent, end, y, value, valueSize > 0f ? valueSize : size, valueColor, Side.Right);
            Put(parent, left, y, name, size, nameColor, Side.Left, Leaf - right.Width - (value.Length > 0 ? Clear : 0f));
        }
    }

    /// <summary>Lets a list stand only at whole rows, and tells which of them can be seen.</summary>
    internal sealed class RowSnap : MonoBehaviour
    {
        private ScrollRect _area;
        private RectMask2D _mask;
        private float[] _tops = new float[0];
        private Action<int, int> _seen;
        private int _first = -1;
        private int _last = -1;

        /// <summary>The upper edge of each row, and after them the lower edge of the last one.</summary>
        internal static void On(RectTransform content, IEnumerable<float> tops, float wheel, Action<int, int> seen)
        {
            ScrollRect area = content.GetComponentInParent<ScrollRect>();
            area.inertia = false;
            area.scrollSensitivity = wheel;
            RowSnap snap = area.gameObject.AddComponent<RowSnap>();
            snap._area = area;
            snap._mask = area.viewport.GetComponent<RectMask2D>();
            snap._tops = tops.ToArray();
            snap._seen = seen;
        }

        private void LateUpdate()
        {
            if (_tops.Length < 2)
                return;
            float view = ((RectTransform)_area.transform).sizeDelta.y, at = _area.content.anchoredPosition.y, most = Mathf.Max(0f, _tops[_tops.Length - 1] - view);
            if (!Input.GetMouseButton(0))
            {
                float nearest = most;
                foreach (float top in _tops)
                {
                    if (top <= most && Mathf.Abs(top - at) < Mathf.Abs(nearest - at))
                        nearest = top;
                }

                if (Mathf.Abs(nearest - at) > 0.01f)
                    _area.content.anchoredPosition = new Vector2(_area.content.anchoredPosition.x, at = nearest);
            }

            int first = 0, last = _tops.Length - 2;
            while (first < last && _tops[first] < at - 1f)
                first++;
            while (last > first && _tops[last + 1] > at + view + 1f)
                last--;
            // What does not fit in whole stays hidden, unless the list is on its way.
            bool rests = !Input.GetMouseButton(0);
            _mask.padding = rests ? new Vector4(0f, Mathf.Max(0f, at + view - _tops[last + 1]), 0f, Mathf.Max(0f, _tops[first] - at)) : Vector4.zero;
            if (first == _first && last == _last)
                return;
            _first = first;
            _last = last;
            _seen?.Invoke(first, last);
        }
    }
}
