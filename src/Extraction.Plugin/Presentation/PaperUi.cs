using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    internal enum Side
    {
        Left = 0,
        Center = 1,
        Right = 2
    }

    /// <summary>
    /// Pages of the game's journal and map as panels: its paper, its handwriting, pencil strokes and map drawings.
    /// Everything is placed on a page of 1920 x 1080, x to the right and y down. Writing stands on its y.
    /// </summary>
    internal static class Paper
    {
        internal const float Body = 2f;
        internal const float Title = 3f;
        internal const float LineHeight = 33f;
        internal const string Leaf = "journal_04_pages_01";
        internal const string Spread = "journal_04_pages_02";
        internal const string LastSpread = "journal_04_pages_03";
        internal const string Edges = "journal_02_bookmars_all";
        internal const string MapSheet = "map_bg_world";

        internal static readonly Color Ink = new Color32(10, 8, 7, 255);
        internal static readonly Color Red = new Color32(112, 26, 18, 255);
        internal static readonly Color Grey = new Color32(64, 56, 49, 255);
        internal static readonly Color Faint = new Color32(116, 107, 98, 255);
        internal static readonly Color RuleInk = new Color32(48, 40, 34, 255);
        internal static readonly Color Bone = new Color32(227, 222, 207, 255);
        internal static readonly Color Ash = new Color32(181, 175, 158, 255);
        internal static readonly Color Rust = new Color32(229, 149, 103, 255);
        internal static readonly Color Alarm = new Color32(255, 98, 77, 255);
        internal static readonly Color Unlit = new Color32(74, 71, 65, 255);

        internal static readonly Color Lit = new Color(0.83f, 0.83f, 0.83f, 1f);
        private static readonly Dictionary<string, Texture2D> Swatches = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static Texture2D _soft;

        // ---- Sheets ----

        internal static RectTransform Page(string name, Transform parent)
        {
            return SovietUiStyle.Anchor(SovietUiStyle.NewRect(name, parent), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1920f, 1080f));
        }

        internal static RectTransform Layer(string name, Transform parent)
        {
            return SovietUiStyle.TopLeft(SovietUiStyle.NewRect(name, parent), 0f, 0f, 1920f, 1080f);
        }

        /// <summary>A soft shadow, from slightly above.</summary>
        internal static void Shadow(Transform parent, float x, float y, float width, float height)
        {
            RawImage shadow = Picture("Shadow", parent, Soft, x - 26f, y - 20f, width + 60f, height + 60f);
            shadow.color = new Color(0f, 0f, 0f, 0.92f);
        }

        /// <summary>A sheet from the journal, or the part of it given in pixels from its upper left corner.</summary>
        internal static RawImage Sheet(Transform parent, string sprite, Rect part, float x, float y, float width, float height, bool lit = true)
        {
            Shadow(parent, x, y, width, height);
            return Piece(parent, sprite, part, x, y, width, height, lit ? Lit : Color.white);
        }

        internal static RawImage Piece(Transform parent, string name, Rect part, float x, float y, float width, float height, Color tint)
        {
            Sprite sprite = DarkwoodAssetBridge.FindMapSprite(name);
            RawImage sheet = Picture("Sheet", parent, sprite != null ? sprite.texture : null, x, y, width, height);
            sheet.color = sprite != null ? tint : new Color(0.6f * tint.r, 0.59f * tint.g, 0.57f * tint.b, 1f);
            if (sprite != null && part.width > 0f)
            {
                float w = sprite.texture.width, h = sprite.texture.height;
                sheet.uvRect = new Rect(part.x / w, 1f - (part.y + part.height) / h, part.width / w, part.height / h);
            }

            return sheet;
        }

        /// <summary>One leaf of the journal, blank.</summary>
        internal static void SingleLeaf(Transform parent, float x, float y)
        {
            Sheet(parent, Leaf, new Rect(248f, 9f, 241f, 360f), x, y, 642f, 960f);
        }

        /// <summary>The open journal with the edges of its other pages.</summary>
        internal static void OpenBook(Transform parent, string spread)
        {
            Shadow(parent, 293f, 24f, 1320f, 1018f);
            Piece(parent, Edges, new Rect(28f, 3f, 526f, 378f), 259f, 32f, 1420f, 1021f, Color.white);
            // Without the first row of the picture: that one belongs to its neighbor.
            Sprite sprite = DarkwoodAssetBridge.FindMapSprite(spread);
            float rows = sprite != null ? sprite.texture.height : 390f, row = 1018f / rows;
            Piece(parent, spread, sprite != null ? new Rect(0f, 1f, sprite.texture.width, rows - 1f) : Rect.zero, 293f, 24f + row, 1320f, 1018f - row, Lit);
        }

        internal static RawImage Picture(string name, Transform parent, Texture texture, float x, float y, float width, float height)
        {
            RawImage image = SovietUiStyle.NewRect(name, parent).gameObject.AddComponent<RawImage>();
            image.texture = texture;
            image.raycastTarget = false;
            SovietUiStyle.TopLeft(image.rectTransform, x, y, width, height);
            return image;
        }

        internal static void SlipShadow(Transform parent, float x, float y, float width, float height)
        {
            Picture("Shadow", parent, Soft, x, y, width, height).color = new Color(0f, 0f, 0f, 0.45f);
        }

        /// <summary>Paper slips at the right edge of a sheet, one for each part of it. Has to be drawn before the sheet.</summary>
        internal static void Tabs(Transform parent, float x, float y, string[] names, int chosen, Action<int> pick)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                bool open = i == chosen;
                float height = Writing.WidthOf(names[i], Body) + 44f, width = open ? 62f : 50f;
                SlipShadow(parent, x - 4f, y + 2f, width + 10f, height + 6f);
                RawImage slip = Piece(parent, Leaf, new Rect(286f, 20f + i * 70f, width / 2.6f, height / 2.6f), x, y, width, height, open ? Lit : new Color(0.56f, 0.55f, 0.53f, 1f));
                slip.name = "Slip";
                InkButton button = Zone(parent, "Tab" + names[i], x, y, width, height, x + 10f, y + height - 12f, width - 18f, () => pick(index));
                RectTransform turned = SovietUiStyle.NewRect("Turned", button.transform);
                SovietUiStyle.TopLeft(turned, width - 13f, height - 22f, 0f, 0f);
                turned.localRotation = Quaternion.Euler(0f, 0f, 90f);
                Write(turned, 0f, 0f, names[i], Body, open ? Ink : Grey, Side.Left);
                y += height + 5f;
            }
        }

        // ---- Marks ----

        internal static Writing Write(Transform parent, float x, float y, string text, float size, Color color, Side side)
        {
            Writing one = SovietUiStyle.NewRect("Writing", parent).gameObject.AddComponent<Writing>();
            one.raycastTarget = false;
            one.Place(x, y, side, size);
            one.color = color;
            one.Text = text;
            return one;
        }

        internal static Writing Write(Transform parent, float x, float y, string text)
        {
            return Write(parent, x, y, text, Body, Ink, Side.Left);
        }

        /// <summary>Smaller if it has to be, and cut off if that is not enough.</summary>
        internal static Writing WriteFit(Transform parent, float x, float y, string text, float size, Color color, Side side, float width)
        {
            float full = Writing.WidthOf(text, size);
            if (full > width)
            {
                size *= Mathf.Max(0.7f, width / full);
                text = Cut(text, size, width);
            }

            return Write(parent, x, y, text, size, color, side);
        }

        private static string Cut(string text, float size, float width)
        {
            bool cut = false;
            while (text.Length > 3 && Writing.WidthOf(text + (cut ? "." : string.Empty), size) > width + 1f)
            {
                text = text.Substring(0, text.Length - 1).TrimEnd(' ', '/', ':', '.', ',', '-');
                cut = true;
            }

            return cut ? text + "." : text;
        }

        /// <summary>As many lines as it takes. The y below the last one.</summary>
        internal static float WriteLines(Transform parent, float x, float y, string text, float size, Color color, float width)
        {
            foreach (string line in Wrap(text, size, width))
            {
                WriteFit(parent, x, y, line, size, color, Side.Left, width);
                y += LineHeight * size / Body;
            }

            return y;
        }

        internal static List<string> Wrap(string text, float size, float width)
        {
            return Wrap(text, width, line => Writing.WidthOf(line, size));
        }

        internal static List<string> Wrap(string text, float width, Func<string, float> measure)
        {
            List<string> lines = new List<string>();
            foreach (string part in (text ?? string.Empty).Split('\n'))
            {
                string line = string.Empty;
                foreach (string word in part.Split(' '))
                {
                    string longer = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && measure(longer) > width)
                    {
                        lines.Add(line.TrimEnd());
                        longer = word;
                    }

                    line = longer;
                }

                if (line.Trim().Length > 0)
                    lines.Add(line.TrimEnd());
            }

            return lines;
        }

        private static Pencil Draw(Transform parent, string name, float x, float y, float width, float height, Color color)
        {
            Pencil pencil = SovietUiStyle.NewRect(name, parent).gameObject.AddComponent<Pencil>();
            pencil.raycastTarget = false;
            pencil.color = color;
            SovietUiStyle.TopLeft(pencil.rectTransform, x, y, width, height);
            pencil.Hand = new System.Random((int)(x * 7f + y * 131f + width));
            return pencil;
        }

        internal static Pencil Rule(Transform parent, float x, float y, float width)
        {
            Pencil pencil = Draw(parent, "Rule", x, y - 4f, width, 10f, RuleInk);
            for (int pass = 0; pass < 2; pass++)
            {
                List<Vector2> points = new List<Vector2>();
                for (float at = pass * 12f; at <= width - pass * 8f; at += 12f)
                    points.Add(new Vector2(at, 4f + pencil.Range(-1f, 1f) + pass + at * (pass - 0.5f) * 0.009f));
                pencil.Line(points, 2f - pass * 0.7f);
            }

            return pencil;
        }

        /// <summary>Under a word that does something.</summary>
        internal static Pencil Underline(Transform parent, float x, float y, float width, Color color)
        {
            Pencil pencil = Draw(parent, "Underline", x, y - 4f, width, 8f, color);
            List<Vector2> points = new List<Vector2>();
            for (float at = 0f; at < width; at += 16f)
                points.Add(new Vector2(at, 4f + pencil.Range(-0.8f, 0.8f)));
            points.Add(new Vector2(width, 4f + pencil.Range(-0.8f, 0.8f)));
            pencil.Line(points, 2f);
            return pencil;
        }

        /// <summary>Drawn around a place: this is the one that is chosen.</summary>
        internal static Pencil Ring(Transform parent, float x, float y, float width, float height, Color color)
        {
            Pencil pencil = Draw(parent, "Ring", x - width / 2f - 10f, y - height / 2f - 10f, width + 20f, height + 20f, color);
            for (int pass = 0; pass < 2; pass++)
            {
                List<Vector2> points = new List<Vector2>();
                for (int i = 0; i < 82; i++)
                {
                    float angle = i * 0.083f + pass * 2f, across = Mathf.Cos(angle) * (width / 2f + pencil.Range(-2f, 2f) + 4f * pass);
                    points.Add(new Vector2(width / 2f + 10f + across, height / 2f + 10f + Mathf.Sin(angle) * (height / 2f + pencil.Range(-1f, 2f) + pass * 3f) - across * 0.041f));
                }

                pencil.Line(points, 3f - pass);
            }

            return pencil;
        }

        internal static Pencil Stroke(Transform parent, Color color, float width, params Vector2[] points)
        {
            Vector2 least = points[0], most = points[0];
            foreach (Vector2 point in points)
            {
                least = Vector2.Min(least, point);
                most = Vector2.Max(most, point);
            }

            Pencil pencil = Draw(parent, "Stroke", least.x - width, least.y - width, most.x - least.x + 2f * width, most.y - least.y + 2f * width, color);
            pencil.Line(points.Select(point => point - least + new Vector2(width, width)).ToList(), width);
            return pencil;
        }

        /// <summary>A line of a drawing: gone over twice, never quite in the same place.</summary>
        internal static void Pen(Transform parent, float x, float y, Color color, float width, params Vector2[] points)
        {
            System.Random hand = new System.Random((int)(x * 7f + y * 31f + points.Length));
            for (int pass = 0; pass < 2; pass++)
                Stroke(parent, color, Mathf.Max(1f, width - pass), points.Select(point => new Vector2(x + point.x + Crayon.Range(hand, -1f, 1f), y + point.y + Crayon.Range(hand, -1f, 1f))).ToArray());
        }

        /// <summary>A part of a sheet, turned to the left by a quarter.</summary>
        internal static void Turned(Transform parent, string sprite, Rect part, float x, float y, float width, float height, Color tint)
        {
            RectTransform turned = SovietUiStyle.NewRect("Turned", parent);
            turned.anchorMin = turned.anchorMax = new Vector2(0f, 1f);
            turned.pivot = new Vector2(0.5f, 0.5f);
            turned.anchoredPosition = new Vector2(x + width / 2f, -y - height / 2f);
            turned.sizeDelta = new Vector2(height, width);
            turned.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Piece(turned, sprite, part, 0f, 0f, height, width, tint);
        }

        /// <summary>The picture of an item, as large as this place allows.</summary>
        internal static void ItemIn(Transform parent, string typeId, float x, float y, float width, float height)
        {
            Sprite sprite = DarkwoodAssetBridge.GetItemPixels(typeId);
            if (sprite != null)
                Centered(parent, sprite, x, y, Mathf.Min(width / sprite.rect.width, height / sprite.rect.height));
        }

        /// <summary>Through a word that stands at this place.</summary>
        internal static void Strike(Transform parent, float x, float y, float width, Color color)
        {
            Stroke(parent, color, 3f, new Vector2(x - 10f, y - 6f), new Vector2(x + width + 22f, y - 18f));
        }

        /// <summary>A row of short strokes that fills from the left.</summary>
        internal static Tally Scratches(Transform parent, float x, float y, int count, float pitch, float height, float slant, Color on, Color off)
        {
            Tally tally = SovietUiStyle.NewRect("Scratches", parent).gameObject.AddComponent<Tally>();
            tally.raycastTarget = false;
            SovietUiStyle.TopLeft(tally.rectTransform, x, y - 4f, count * pitch + slant, height + 8f);
            tally.Set(count, pitch, height, slant, on, off);
            return tally;
        }

        internal static void Swatch(Transform parent, string side, float x, float y, int width, int height)
        {
            if (string.IsNullOrEmpty(side))
                return;
            string key = side + "|" + width + "|" + height;
            Texture2D texture;
            if (!Swatches.TryGetValue(key, out texture) || texture == null)
                Swatches[key] = texture = Crayon.Swatch(side, width, height);
            Picture("Swatch", parent, texture, x, y, width, height);
        }

        /// <summary>A drawing from the game's map, by the place it stands for.</summary>
        internal static Image MapIcon(Transform parent, string landmarkId, float x, float y, float scale)
        {
            Sprite sprite = DarkwoodAssetBridge.FindMapSprite(landmarkId + "_M");
            if (sprite == null && landmarkId.StartsWith("med_maskFamily", StringComparison.OrdinalIgnoreCase))
                sprite = DarkwoodAssetBridge.FindMapSprite("sub_maskFamily_cottage_01_M");
            return Centered(parent, sprite ?? DarkwoodAssetBridge.FindMapSprite("generic_marker"), x, y, scale);
        }

        internal static Image Item(Transform parent, string typeId, float x, float y, float room)
        {
            return Item(parent, typeId, DarkwoodAssetBridge.GetItemPixels(typeId), x, y, room);
        }

        /// <summary>The same with the parts that are fitted to it.</summary>
        internal static Image Item(Transform parent, SerializedItem item, float x, float y, float room)
        {
            return Item(parent, item.TypeId, WithParts(item), x, y, room);
        }

        private static Sprite WithParts(SerializedItem item)
        {
            var parts = WeaponPartPolicy.PartsOf(PluginServices.Catalog?.WeaponParts, item.UpgradeIds);
            return (parts.Count > 0 ? Darkwood.Inventory.WeaponPartArt.SpriteOf(item.TypeId, parts.Select(p => p.PartId)) : null) ?? DarkwoodAssetBridge.GetItemPixels(item.TypeId);
        }

        private static Image Item(Transform parent, string typeId, Sprite sprite, float x, float y, float room)
        {
            if (sprite == null)
                return null;
            float scale = room / Mathf.Max(sprite.rect.width, sprite.rect.height);
            // Whole steps. A little too large looks better than half the size.
            scale = scale >= 1f ? Mathf.Clamp(Mathf.Floor(scale * 1.2f), 1f, 3f) : scale;
            Image image = Centered(parent, sprite, x, y, scale);
            if (typeId == Darkwood.Inventory.SmallRound.TypeId)
            {
                image.color = Darkwood.Inventory.SmallRound.IconColor;
                image.rectTransform.localScale = Vector3.one * Darkwood.Inventory.SmallRound.IconScale;
            }

            return image;
        }

        /// <summary>A weapon as it looks with its parts, in whole steps. Null without a picture.</summary>
        internal static Image Weapon(Transform parent, SerializedItem weapon, float x, float y, float width, float height, float most)
        {
            Sprite sprite = WithParts(weapon);
            return sprite == null ? null : Centered(parent, sprite, x, y, Mathf.Clamp(Mathf.Floor(Mathf.Min(width / sprite.rect.width, height / sprite.rect.height)), 1f, most));
        }

        private static Image Centered(Transform parent, Sprite sprite, float x, float y, float scale)
        {
            if (sprite == null)
                return null;
            Image image = SovietUiStyle.CreatePanel("Icon", parent, Color.white, false);
            image.sprite = sprite;
            float width = Mathf.Round(sprite.rect.width * scale), height = Mathf.Round(sprite.rect.height * scale);
            RectTransform rect = image.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(Mathf.Round(x - width / 2f) + width / 2f, -(Mathf.Round(y - height / 2f) + height / 2f));
            return image;
        }

        // ---- Things to click ----

        /// <summary>A place that reacts to the mouse and the gamepad. While it has the focus, a pencil line stands under it.</summary>
        internal static InkButton Zone(Transform parent, string name, float x, float y, float width, float height, float lineX, float lineY, float lineWidth, Action onClick)
        {
            Image area = SovietUiStyle.CreatePanel(name, parent, Color.clear, true);
            SovietUiStyle.TopLeft(area.rectTransform, x, y, width, height);
            InkButton button = area.gameObject.AddComponent<InkButton>();
            button.transition = UnityEngine.UI.Selectable.Transition.None;
            button.targetGraphic = area;
            if (lineWidth > 0f)
            {
                button.Focus = Rule(area.transform, lineX - x, lineY - y, lineWidth).gameObject;
                button.Focus.SetActive(false);
            }

            button.onClick.AddListener(() =>
            {
                if (!button.Quiet)
                    DarkwoodAssetBridge.PlayClick();
                if (onClick != null)
                    onClick();
            });
            return button;
        }

        /// <summary>A written word to click.</summary>
        internal static InkButton Verb(Transform parent, string name, float x, float y, string text, float size, Color color, Side side, float fit, Action onClick)
        {
            float full = Writing.WidthOf(text, size);
            if (full > fit)
            {
                size *= Mathf.Max(0.7f, fit / full);
                text = Cut(text, size, fit);
            }

            float width = Writing.WidthOf(text, size), left = x - width * (int)side / 2f, height = 15f * size;
            InkButton button = Zone(parent, name, left - 12f, y - height - 8f, width + 24f, height + 26f, left - 2f, y + 11f, width + 4f, onClick);
            button.Label = Write(button.transform, 12f, height + 8f, text, size, color, Side.Left);
            button.SetInk(color);
            return button;
        }

        /// <summary>A printed word to click, for the dark around the pages.</summary>
        internal static InkButton Printed(Transform parent, string name, float x, float y, string text, Color color, Side side, Action onClick)
        {
            float width = Print.WidthOf(text, 2f, true), left = x - width * (int)side / 2f;
            InkButton button = Zone(parent, name, left - 10f, y - 10f, width + 20f, 38f, 0f, 0f, 0f, onClick);
            button.Label = Type(button.transform, 10f, 10f, text, 2f, color, Side.Left, true);
            button.Bright = Color.white;
            button.SetInk(color);
            return button;
        }

        /// <summary>The game's small print. Unlike writing it hangs from its y.</summary>
        internal static Print Type(Transform parent, float x, float y, string text, float size, Color color, Side side, bool bold)
        {
            Print one = SovietUiStyle.NewRect("Print", parent).gameObject.AddComponent<Print>();
            one.raycastTarget = false;
            one.Place(x, y, side, size, bold);
            one.color = color;
            one.Text = text;
            return one;
        }

        /// <summary>A part of a page that can be longer than its place. The caller sets the height of what it returns.</summary>
        internal static RectTransform Roll(Transform parent, string name, float x, float y, float width, float height)
        {
            Image root = SovietUiStyle.CreatePanel(name, parent, Color.clear, true);
            SovietUiStyle.TopLeft(root.rectTransform, x, y, width, height);
            RectTransform viewport = SovietUiStyle.Stretch(SovietUiStyle.NewRect("Viewport", root.transform), 0f, 0f, 0f, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();
            RectTransform content = SovietUiStyle.TopLeft(SovietUiStyle.NewRect("Content", viewport), 0f, 0f, width, height);

            Image track = SovietUiStyle.CreatePanel("Track", root.transform, SovietUiStyle.Alpha(RuleInk, 0.22f), true);
            SovietUiStyle.TopLeft(track.rectTransform, width + 2f, 4f, 5f, height - 8f);
            Image handle = SovietUiStyle.CreatePanel("Handle", track.transform, SovietUiStyle.Alpha(RuleInk, 0.8f), true);
            SovietUiStyle.Stretch(handle.rectTransform, 0f, 0f, 0f, 0f);
            Scrollbar bar = track.gameObject.AddComponent<Scrollbar>();
            bar.handleRect = handle.rectTransform;
            bar.targetGraphic = handle;
            bar.direction = Scrollbar.Direction.BottomToTop;
            Navigation navigation = bar.navigation;
            navigation.mode = Navigation.Mode.None;
            bar.navigation = navigation;

            ScrollRect scroll = root.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 48f;
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            root.gameObject.AddComponent<PadScroll>().Area = scroll;
            return content;
        }

        internal static void SetHeight(RectTransform content, float height)
        {
            content.sizeDelta = new Vector2(content.sizeDelta.x, height);
        }

        // ---- Dark panels ----

        private static Sprite _half;

        /// <summary>The dark frame of the game's notices with the same border on both sides, on the axis x.</summary>
        internal static RectTransform Frame(string name, Transform parent, Vector2 anchor, float y, float width, float height)
        {
            RectTransform root = SovietUiStyle.Anchor(SovietUiStyle.NewRect(name, parent), anchor, new Vector2(0f, y), new Vector2(width, height));
            Sprite band = DarkwoodAssetBridge.InfoPopupBand;
            if (_half == null && band != null)
            {
                _half = Sprite.Create(band.texture, new Rect(band.rect.x + 90f, band.rect.y, 77f, 46f), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(0f, 8f, 8f, 8f));
                _half.hideFlags = HideFlags.HideAndDontSave;
            }

            for (int i = 0; i < 2; i++)
            {
                Image half = SovietUiStyle.CreatePanel(i == 0 ? "Left" : "Right", root, _half != null ? Color.white : SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.9f), false);
                half.sprite = _half;
                half.rectTransform.anchorMin = new Vector2(0.5f, 0f);
                half.rectTransform.anchorMax = new Vector2(0.5f, 1f);
                half.rectTransform.pivot = new Vector2(0f, 0.5f);
                half.rectTransform.anchoredPosition = Vector2.zero;
                half.rectTransform.sizeDelta = new Vector2(width / 2f, 0f);
                if (i == 0)
                    half.rectTransform.localScale = new Vector3(-1f, 1f, 1f);
            }

            return root;
        }

        internal static Image Divider(Transform parent, float x, float y, float width)
        {
            Image line = SovietUiStyle.CreatePanel("Divider", parent, Color.white, false);
            line.sprite = DarkwoodAssetBridge.FindMapSprite("itemPopup_line_01");
            if (line.sprite == null)
                line.color = SovietUiStyle.Rgb(0x3A, 0x38, 0x34);
            SovietUiStyle.TopLeft(line.rectTransform, x, y, width, line.sprite != null ? 6f : 2f);
            return line;
        }

        private static Texture2D Soft
        {
            get
            {
                if (_soft != null)
                    return _soft;
                const int size = 128;
                Color32[] pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        float edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y)) / 8f;
                        pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(edge))));
                    }
                }

                _soft = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                _soft.SetPixels32(pixels);
                _soft.Apply(false, true);
                return _soft;
            }
        }
    }

    /// <summary>The game's handwriting. Its pixels stay hard when they fall on whole pixels of the screen.</summary>
    internal sealed class Writing : MaskableGraphic
    {
        private sealed class Glyph
        {
            internal Rect Uv;
            internal int Width;
            internal int Height;
            internal int Rise;
            internal float Advance;
        }

        private const float SpaceAdvance = 5f;
        private const float Above = 17f;
        private const float Below = 4f;
        private static readonly Dictionary<char, Glyph> Glyphs = new Dictionary<char, Glyph>();
        private static Texture2D _crisp;
        private static Texture2D _smooth;

        private string _text = string.Empty;
        private float _x;
        private float _y;
        private float _size = 2f;
        private Side _side;

        internal float Width
        {
            get { return WidthOf(_text, _size); }
        }

        internal string Text
        {
            get { return _text; }
            set
            {
                string clean = Clean(value);
                if (clean == _text)
                    return;
                _text = clean;
                Arrange();
                SetVerticesDirty();
            }
        }

        internal void Place(float x, float y, Side side, float size)
        {
            _x = x;
            _y = y;
            _side = side;
            _size = size;
            Arrange();
        }

        private void Arrange()
        {
            float width = Width;
            SovietUiStyle.TopLeft(rectTransform, Mathf.Round(_x - width * (int)_side / 2f), _y - Above * _size, Mathf.Max(1f, width), (Above + Below) * _size);
        }

        public override Texture mainTexture
        {
            get
            {
                Load();
                float scale = _size * (canvas != null ? canvas.scaleFactor : 1f);
                Texture2D atlas = Mathf.Abs(scale - Mathf.Round(scale)) < 0.02f ? _crisp : _smooth;
                return atlas != null ? atlas : base.mainTexture;
            }
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Load();
            float at = 0f;
            foreach (char letter in _text)
            {
                Glyph glyph;
                if (!Glyphs.TryGetValue(letter, out glyph))
                {
                    at += SpaceAdvance * _size;
                    continue;
                }

                float bottom = -(Above - glyph.Rise) * _size, top = bottom + glyph.Height * _size, right = at + glyph.Width * _size;
                int first = mesh.currentVertCount;
                mesh.AddVert(new Vector3(at, bottom), color, new Vector2(glyph.Uv.xMin, glyph.Uv.yMin));
                mesh.AddVert(new Vector3(at, top), color, new Vector2(glyph.Uv.xMin, glyph.Uv.yMax));
                mesh.AddVert(new Vector3(right, top), color, new Vector2(glyph.Uv.xMax, glyph.Uv.yMax));
                mesh.AddVert(new Vector3(right, bottom), color, new Vector2(glyph.Uv.xMax, glyph.Uv.yMin));
                mesh.AddTriangle(first, first + 1, first + 2);
                mesh.AddTriangle(first, first + 2, first + 3);
                at += glyph.Advance * _size;
            }
        }

        internal static float WidthOf(string text, float size)
        {
            float width = 0f;
            foreach (char letter in Clean(text))
            {
                Glyph glyph;
                width += Glyphs.TryGetValue(letter, out glyph) ? glyph.Advance : SpaceAdvance;
            }

            return width * size;
        }

        private static string Clean(string text)
        {
            Load();
            StringBuilder clean = new StringBuilder();
            foreach (char one in (text ?? string.Empty).ToUpperInvariant())
            {
                char letter = one == '\u2019' ? '\'' : one == '\u2212' || one == '\u2014' || one == '\u2013' ? '-' : one == '\u2022' ? '/' : one == '\u00d7' ? 'X' : one == '\u2192' ? '>' : one;
                if (letter == ' ' || Glyphs.ContainsKey(letter))
                    clean.Append(letter);
            }

            return clean.ToString();
        }

        private static void Load()
        {
            if (_crisp != null)
                return;
            // The one the journal is written in. Another of the same type does not fit its own picture.
            GameObject entry = Resources.Load("Prefabs/UI/Journal/JournalEntryText") as GameObject;
            tk2dFontData font = entry != null ? entry.GetComponent<tk2dTextMesh>().font : null;
            if (font == null)
                return;
            font = font.inst;
            font.InitDictionary();
            Texture source = font.materialInst != null ? font.materialInst.mainTexture : font.material.mainTexture;
            Texture2D atlas = DarkwoodAssetBridge.GetReadableAtlas(source);
            if (atlas == null)
                return;
            int width = atlas.width, height = atlas.height;
            Color32[] pixels = atlas.GetPixels32();
            Glyphs.Clear();
            for (char letter = '!'; letter < 384; letter++)
            {
                tk2dFontChar found = null;
                if (font.useDictionary)
                    font.charDict?.TryGetValue(letter, out found);
                else if (font.chars != null && letter < font.chars.Length)
                    found = font.chars[letter];
                if (found == null || found.advance <= 0f || char.IsLower(letter))
                    continue;
                int left = Mathf.RoundToInt(Mathf.Min(found.uv0.x, found.uv1.x) * width), right = Mathf.RoundToInt(Mathf.Max(found.uv0.x, found.uv1.x) * width);
                int low = Mathf.RoundToInt(Mathf.Min(found.uv0.y, found.uv1.y) * height), high = Mathf.RoundToInt(Mathf.Max(found.uv0.y, found.uv1.y) * height);
                int minX = right, maxX = left - 1, minY = high, maxY = low - 1;
                for (int y = Mathf.Max(0, low); y < Mathf.Min(height, high); y++)
                {
                    for (int x = Mathf.Max(0, left); x < Mathf.Min(width, right); x++)
                    {
                        if (pixels[y * width + x].a < 14)
                            continue;
                        minX = Mathf.Min(minX, x);
                        maxX = Mathf.Max(maxX, x);
                        minY = Mathf.Min(minY, y);
                        maxY = Mathf.Max(maxY, y);
                    }
                }

                if (maxX < minX)
                    continue;
                Glyphs[letter] = new Glyph
                {
                    Uv = Rect.MinMaxRect(minX / (float)width, minY / (float)height, (maxX + 1) / (float)width, (maxY + 1) / (float)height),
                    Width = maxX + 1 - minX,
                    Height = maxY + 1 - minY,
                    Rise = Mathf.RoundToInt(found.p1.y) + minY - low,
                    Advance = Mathf.Max(found.advance, maxX + 2 - minX)
                };
            }

            Glyph stands;
            if (Glyphs.TryGetValue('E', out stands))
            {
                int floor = stands.Rise;
                foreach (Glyph glyph in Glyphs.Values)
                    glyph.Rise -= floor;
            }

            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.Min(255, (int)(pixels[i].a * 2.35f)));
            _smooth = Make(pixels, width, height, FilterMode.Bilinear);
            _crisp = Make(pixels, width, height, FilterMode.Point);
        }

        private static Texture2D Make(Color32[] pixels, int width, int height, FilterMode filter)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = filter };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }

    /// <summary>The game's print: Tahoma at eleven pixels, enlarged with hard pixels, with a black shadow.</summary>
    internal sealed class Print : MaskableGraphic
    {
        private const int FontSize = 11;
        private const float Capitals = 8f;
        private const float Room = 4f;
        private static Font _font;
        private static readonly List<Print> Live = new List<Print>();

        private string _text = string.Empty;
        private float _x;
        private float _y;
        private float _size = 2f;
        private Side _side;
        private bool _bold;

        internal float Width
        {
            get { return WidthOf(_text, _size, _bold); }
        }

        internal bool Bold
        {
            get { return _bold; }
        }

        internal float Top
        {
            get { return _y; }
        }

        internal string Text
        {
            get { return _text; }
            set
            {
                value = value ?? string.Empty;
                if (value == _text)
                    return;
                _text = value;
                Arrange();
                SetVerticesDirty();
            }
        }

        internal void Place(float x, float y, Side side, float size, bool bold)
        {
            _x = x;
            _y = y;
            _side = side;
            _size = size;
            _bold = bold;
            Arrange();
            SetVerticesDirty();
        }

        internal void MoveTo(float x, float y)
        {
            if (x == _x && y == _y)
                return;
            _x = x;
            _y = y;
            Arrange();
        }

        private void Arrange()
        {
            float width = Width;
            SovietUiStyle.TopLeft(rectTransform, Mathf.Round(_x - width * (int)_side / 2f), _y - Room * _size, Mathf.Max(1f, width), (Capitals + 2f * Room) * _size);
        }

        private static Font Face
        {
            get
            {
                if (_font == null)
                {
                    _font = Font.CreateDynamicFontFromOSFont(new[] { "Tahoma", "Segoe UI", "Arial" }, FontSize);
                    Font.textureRebuilt += OnRebuilt;
                    StringBuilder usual = new StringBuilder();
                    for (char letter = ' '; letter < 127; letter++)
                        usual.Append(letter);
                    _font.RequestCharactersInTexture(usual.ToString(), FontSize, FontStyle.Normal);
                    _font.RequestCharactersInTexture(usual.ToString(), FontSize, FontStyle.Bold);
                }

                return _font;
            }
        }

        private static void OnRebuilt(Font font)
        {
            if (font != _font)
                return;
            foreach (Print one in Live)
                one.SetAllDirty();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            Live.Add(this);
            Face.RequestCharactersInTexture(_text, FontSize, Style);
        }

        protected override void OnDisable()
        {
            Live.Remove(this);
            base.OnDisable();
        }

        private FontStyle Style
        {
            get { return _bold ? FontStyle.Bold : FontStyle.Normal; }
        }

        public override Texture mainTexture
        {
            get
            {
                Texture texture = Face.material.mainTexture;
                float scale = 2f * (canvas != null ? canvas.scaleFactor : 1f);
                texture.filterMode = Mathf.Abs(scale - Mathf.Round(scale)) < 0.02f ? FilterMode.Point : FilterMode.Bilinear;
                return texture;
            }
        }

        internal static float WidthOf(string text, float size, bool bold)
        {
            FontStyle style = bold ? FontStyle.Bold : FontStyle.Normal;
            Face.RequestCharactersInTexture(text ?? string.Empty, FontSize, style);
            float width = 0f;
            foreach (char letter in text ?? string.Empty)
            {
                CharacterInfo info;
                if (Face.GetCharacterInfo(letter, out info, FontSize, style))
                    width += info.advance;
            }

            return width * size;
        }

        internal static List<string> Wrap(string text, float size, bool bold, float width)
        {
            return Paper.Wrap(text, width, line => WidthOf(line, size, bold));
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Color shadow = new Color(0f, 0f, 0f, color.a);
            Lay(mesh, _size, shadow);
            Lay(mesh, 0f, color);
        }

        private void Lay(VertexHelper mesh, float offset, Color ink)
        {
            float at = offset, floor = -(Capitals + Room) * _size - offset;
            foreach (char letter in _text)
            {
                CharacterInfo info;
                if (!Face.GetCharacterInfo(letter, out info, FontSize, Style))
                    continue;
                float left = at + info.minX * _size, right = at + info.maxX * _size, bottom = floor + info.minY * _size, top = floor + info.maxY * _size;
                int first = mesh.currentVertCount;
                mesh.AddVert(new Vector3(left, bottom), ink, info.uvBottomLeft);
                mesh.AddVert(new Vector3(left, top), ink, info.uvTopLeft);
                mesh.AddVert(new Vector3(right, top), ink, info.uvTopRight);
                mesh.AddVert(new Vector3(right, bottom), ink, info.uvBottomRight);
                mesh.AddTriangle(first, first + 1, first + 2);
                mesh.AddTriangle(first, first + 2, first + 3);
                at += info.advance * _size;
            }
        }
    }

    /// <summary>Pencil lines. Points run from the upper left corner of its rect, y down.</summary>
    internal sealed class Pencil : MaskableGraphic
    {
        private readonly List<Vector2> _corners = new List<Vector2>();
        internal System.Random Hand = new System.Random(1);

        internal float Range(float from, float to)
        {
            return Crayon.Range(Hand, from, to);
        }

        internal void Line(List<Vector2> points, float width)
        {
            for (int i = 1; i < points.Count; i++)
                AddSegment(_corners, points[i - 1], points[i], width);
            SetVerticesDirty();
        }

        internal static void AddSegment(List<Vector2> corners, Vector2 from, Vector2 to, float width)
        {
            Vector2 along = (to - from).normalized, side = new Vector2(-along.y, along.x) * width / 2f;
            from -= along * width * 0.3f;
            to += along * width * 0.3f;
            corners.Add(from - side);
            corners.Add(to - side);
            corners.Add(to + side);
            corners.Add(from + side);
        }

        internal static void AddQuad(VertexHelper mesh, List<Vector2> corners, int from, Color color)
        {
            int first = mesh.currentVertCount;
            for (int i = 0; i < 4; i++)
                mesh.AddVert(new Vector3(corners[from + i].x, -corners[from + i].y), color, new Vector2(0.5f, 0.5f));
            mesh.AddTriangle(first, first + 1, first + 2);
            mesh.AddTriangle(first, first + 2, first + 3);
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            for (int i = 0; i + 3 < _corners.Count; i += 4)
                AddQuad(mesh, _corners, i, color);
        }
    }

    /// <summary>A row of scratches, some of them lit.</summary>
    internal sealed class Tally : MaskableGraphic
    {
        private readonly List<Vector2> _corners = new List<Vector2>();
        private Color _on;
        private Color _off;
        private int _lit;

        internal void Set(int count, float pitch, float height, float slant, Color on, Color off)
        {
            _on = on;
            _off = off;
            System.Random hand = new System.Random(count * 31 + (int)height);
            _corners.Clear();
            for (int i = 0; i < count; i++)
            {
                Pencil.AddSegment(_corners, new Vector2(i * pitch + slant, 4f + Crayon.Range(hand, -3f, 3f)),
                    new Vector2(i * pitch, 4f + height + Crayon.Range(hand, -3f, 3f)), 3f);
            }

            SetVerticesDirty();
        }

        internal float Fill
        {
            set { Lit = Mathf.RoundToInt(Mathf.Clamp01(value) * (_corners.Count / 4)); }
        }

        internal int Lit
        {
            set
            {
                if (value == _lit)
                    return;
                _lit = value;
                SetVerticesDirty();
            }
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            for (int i = 0; i + 3 < _corners.Count; i += 4)
                Pencil.AddQuad(mesh, _corners, i, i / 4 < _lit ? _on : _off);
        }
    }

    /// <summary>A place on a page that can be clicked. The pencil line under it shows the focus.</summary>
    internal sealed class InkButton : UButton
    {
        internal GameObject Focus;
        internal Graphic Label;
        internal Color? Bright;
        /// <summary>Told when the mouse or the gamepad comes to it.</summary>
        internal Action Entered;
        /// <summary>What it does makes a noise of its own.</summary>
        internal bool Quiet;
        private Color _ink = Color.black;

        internal void SetInk(Color ink)
        {
            _ink = ink;
            if (Label != null)
                Label.color = ink;
        }

        public override void OnPointerEnter(PointerEventData eventData)
        {
            base.OnPointerEnter(eventData);
            if (interactable)
                DarkwoodAssetBridge.PlayHover();
            Entered?.Invoke();
        }

        public override void OnSelect(BaseEventData eventData)
        {
            base.OnSelect(eventData);
            if (interactable && UiInput.ControllerMode)
                DarkwoodAssetBridge.PlayHover();
            Entered?.Invoke();
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            bool isHere = state == SelectionState.Highlighted || state == SelectionState.Pressed || state == SelectionState.Selected;
            if (Focus != null && Focus.activeSelf != isHere)
                Focus.SetActive(isHere);
            if (Label != null && Bright.HasValue)
                Label.color = isHere ? Bright.Value : _ink;
        }
    }

    /// <summary>A page that is drawn anew whenever what it shows has changed. Focus and scrolling stay where they were.</summary>
    internal abstract class PaperPanel
    {
        protected readonly RectTransform Page;
        protected readonly RectTransform Under;
        protected readonly RectTransform Sheets;
        protected readonly RectTransform Body;
        private readonly Print _status;
        private readonly Dictionary<string, float> _scrolled = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, RectTransform>> _rolls = new List<KeyValuePair<string, RectTransform>>();

        protected PaperPanel(Transform parent, string name, Action onClose)
        {
            Page = Paper.Page(name, parent);
            Under = Paper.Layer("Under", Page);
            Sheets = Paper.Layer("Sheets", Page);
            Body = Paper.Layer("Body", Page);
            _status = Paper.Type(Page, 960f, 1053f, string.Empty, 2f, Paper.Rust, Side.Center, true);
            if (onClose != null)
                CloseButton = Paper.Printed(Page, "Close", 1890f, 1053f, "ESC  CLOSE", Paper.Ash, Side.Right, onClose);
            Page.gameObject.SetActive(false);
        }

        protected InkButton CloseButton { get; private set; }

        internal bool IsVisible
        {
            get { return Page.gameObject.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get
            {
                InkButton first = Find(FirstName);
                return first != null ? first.gameObject : CloseButton != null ? CloseButton.gameObject : null;
            }
        }

        protected abstract string FirstName { get; }

        protected abstract void DrawSheets();

        protected abstract void Draw();

        protected InkButton Find(string name)
        {
            return Page.GetComponentsInChildren<InkButton>(false).FirstOrDefault(one => one.name == name);
        }

        protected string StatusText
        {
            get { return _status.Text; }
        }

        protected void SetStatus(string text, bool ok)
        {
            text = text ?? string.Empty;
            // One line above the lower edge of the screen, left of the word that closes the page.
            for (float size = 2f; size >= 1.5f; size -= 0.5f)
            {
                _status.Place(960f, size < 2f ? 1055f : 1053f, Side.Center, size, true);
                if (Print.WidthOf(text, size, true) < 1500f)
                    break;
            }

            _status.color = ok ? Paper.Bone : Paper.Alarm;
            _status.Text = text;
        }

        protected void Open()
        {
            if (Sheets.childCount == 0)
                DrawSheets();
            _scrolled.Clear();
            Page.gameObject.SetActive(true);
        }

        protected void Close()
        {
            Page.gameObject.SetActive(false);
        }

        protected RectTransform Roll(string name, float x, float y, float width, float height, Transform parent = null)
        {
            RectTransform content = Paper.Roll(parent != null ? parent : Body, name, x, y, width, height);
            _rolls.Add(new KeyValuePair<string, RectTransform>(name, content));
            return content;
        }

        protected void Redraw()
        {
            EventSystem events = EventSystem.current;
            GameObject chosen = events != null ? events.currentSelectedGameObject : null;
            string focus = chosen != null && chosen.transform.IsChildOf(Page) ? chosen.name : null;
            foreach (KeyValuePair<string, RectTransform> roll in _rolls)
            {
                if (roll.Value != null)
                    _scrolled[roll.Key] = roll.Value.anchoredPosition.y;
            }

            _rolls.Clear();
            SovietUiStyle.Clear(Under);
            SovietUiStyle.Clear(Body);
            Draw();
            foreach (KeyValuePair<string, RectTransform> roll in _rolls)
            {
                float at;
                float room = ((RectTransform)roll.Value.parent.parent).sizeDelta.y;
                if (_scrolled.TryGetValue(roll.Key, out at))
                    roll.Value.anchoredPosition = new Vector2(0f, Mathf.Clamp(at, 0f, Mathf.Max(0f, roll.Value.sizeDelta.y - room)));
            }

            if (events == null || focus == null && !UiInput.ControllerMode)
                return;
            InkButton same = focus != null ? Find(focus) : null;
            events.SetSelectedGameObject(same != null ? same.gameObject : UiInput.ControllerMode ? FirstSelected : null);
        }
    }
}
