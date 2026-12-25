using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Shared look of every surface: stamped, weathered field paper on dark bunker card.</summary>
    internal static class SovietUiStyle
    {
        internal static readonly Color Manila = Rgb(0xD8, 0xCE, 0xB4);
        internal static readonly Color Newsprint = Rgb(0xC4, 0xB7, 0x99);
        internal static readonly Color Charcoal = Rgb(0x1A, 0x1B, 0x18);
        internal static readonly Color CharcoalLight = Rgb(0x28, 0x29, 0x24);
        internal static readonly Color Ink = Rgb(0x1F, 0x1E, 0x1A);
        internal static readonly Color InkFaded = Rgb(0x57, 0x51, 0x43);
        internal static readonly Color Olive = Rgb(0x4B, 0x53, 0x3F);
        internal static readonly Color Crimson = Rgb(0x8E, 0x24, 0x1C);
        internal static readonly Color CrimsonBright = Rgb(0xD0, 0x4A, 0x3A);
        internal static readonly Color Amber = Rgb(0xD4, 0x94, 0x35);

        private static Font _font;
        private static Sprite _paper;
        private static Sprite _frame;
        private static Sprite _stampFrame;
        private static Sprite _map;

        internal static Color Rgb(byte r, byte g, byte b)
        {
            return new Color32(r, g, b, 255);
        }

        internal static Color Alpha(Color color, float alpha)
        {
            return new Color(color.r, color.g, color.b, alpha);
        }

        // ---- resources -------------------------------------------------------------------

        internal static Font DocumentFont
        {
            get
            {
                if (_font != null)
                    return _font;
                try
                {
                    _font = Font.CreateDynamicFontFromOSFont(new[] { "Courier New", "Consolas", "Lucida Console" }, 20);
                }
                catch (Exception)
                {
                    _font = null;
                }
                if (_font == null)
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                return _font;
            }
        }

        internal static Sprite PaperSprite
        {
            get { return _paper != null ? _paper : (_paper = BuildPaper()); }
        }

        internal static Sprite FrameSprite
        {
            get { return _frame != null ? _frame : (_frame = BuildFrame(32, 2, 0f)); }
        }

        internal static Sprite StampFrameSprite
        {
            get { return _stampFrame != null ? _stampFrame : (_stampFrame = BuildFrame(48, 5, 0.38f)); }
        }

        internal static Sprite MapSprite
        {
            get { return _map != null ? _map : (_map = BuildMap()); }
        }

        private static Sprite ToSprite(Texture2D texture, Color32[] pixels, float border)
        {
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.hideFlags = HideFlags.HideAndDontSave;
            var sprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(border, border, border, border));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }

        /// <summary>Near-white grain, multiplied by the Image tint so one texture serves every paper.</summary>
        private static Sprite BuildPaper()
        {
            const int size = 512;
            var random = new System.Random(1986);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float blotch = Mathf.PerlinNoise(u * 5f + 3.1f, v * 5f + 8.4f);
                    float fibre = Mathf.PerlinNoise(u * 90f, v * 14f);
                    float value = 0.98f - (1f - blotch) * 0.10f - fibre * 0.045f - (float)random.NextDouble() * 0.045f;

                    // Handling dirt gathers along the edges.
                    float edge = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                    float wear = Mathf.Clamp01(1f - edge / 0.075f);
                    value -= wear * wear * (0.16f + 0.18f * Mathf.PerlinNoise(u * 22f, v * 22f));

                    // Two old folds.
                    float fold = Mathf.Min(Mathf.Abs(u - 0.5f), Mathf.Abs(v - 0.52f));
                    if (fold < 0.0025f)
                        value -= 0.05f;

                    // Faint ring left by a mug.
                    float ring = Mathf.Abs(Vector2.Distance(new Vector2(u, v), new Vector2(0.83f, 0.2f)) - 0.085f);
                    float stain = ring < 0.006f ? 0.055f * (1f - ring / 0.006f) : 0f;

                    value = Mathf.Clamp01(value);
                    pixels[y * size + x] = new Color(value, Mathf.Clamp01(value - stain * 0.8f), Mathf.Clamp01(value - 0.015f - stain * 1.8f), 1f);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>Hollow sliced border; wear knocks random ink out of it, as on a rubber stamp.</summary>
        private static Sprite BuildFrame(int size, int thickness, float wear)
        {
            var random = new System.Random(size);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    float alpha = edge < thickness ? 1f : 0f;
                    if (alpha > 0f && wear > 0f && random.NextDouble() < wear)
                        alpha = 0.45f;
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, thickness + 3f);
        }

        /// <summary>Hand-annotated sector sheet, used in the briefing and as the prop by the exit door.</summary>
        private static Sprite BuildMap()
        {
            const int size = 256;
            var random = new System.Random(41);
            var pixels = new Color32[size * size];
            Color paper = Manila;
            Color contour = Color.Lerp(Manila, Olive, 0.55f);
            Color forest = Color.Lerp(Manila, Olive, 0.28f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float height = Mathf.PerlinNoise(u * 4.2f + 11f, v * 4.2f + 2f);
                    var color = height > 0.52f ? forest : paper;
                    float band = Mathf.Repeat(height * 11f, 1f);
                    if (band < 0.09f)
                        color = contour;

                    float road = Mathf.Abs(v - (0.42f + 0.12f * Mathf.Sin(u * 7f)));
                    if (road < 0.008f)
                        color = InkFaded;

                    // Four sectors.
                    if (Mathf.Abs(x - size / 2) < 1 || Mathf.Abs(y - size / 2) < 1)
                        color = Color.Lerp(color, Ink, 0.75f);

                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    if (edge < 3 || edge == 7)
                        color = Ink;

                    // Two pencilled radio posts.
                    if (IsRing(u, v, 0.24f, 0.76f) || IsRing(u, v, 0.77f, 0.27f))
                        color = Crimson;

                    float grain = 1f - (float)random.NextDouble() * 0.08f;
                    pixels[y * size + x] = new Color(color.r * grain, color.g * grain, color.b * grain, 1f);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        private static bool IsRing(float u, float v, float centerU, float centerV)
        {
            float distance = Mathf.Sqrt((u - centerU) * (u - centerU) + (v - centerV) * (v - centerV));
            return Mathf.Abs(distance - 0.055f) < 0.008f || distance < 0.012f;
        }

        // ---- layout helpers --------------------------------------------------------------

        internal static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        /// <summary>Places a rect by its top-left corner, y growing downwards.</summary>
        internal static RectTransform TopLeft(RectTransform rect, float x, float y, float width, float height)
        {
            return Anchor(rect, new Vector2(0f, 1f), new Vector2(x, -y), new Vector2(width, height));
        }

        /// <summary>Anchors and pivots a rect on the same normalized point of its parent.</summary>
        internal static RectTransform Anchor(RectTransform rect, Vector2 point, Vector2 offset, Vector2 size)
        {
            rect.anchorMin = point;
            rect.anchorMax = point;
            rect.pivot = point;
            rect.sizeDelta = size;
            rect.anchoredPosition = offset;
            return rect;
        }

        internal static RectTransform Stretch(RectTransform rect, float left, float top, float right, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
            return rect;
        }

        internal static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                // Destroy is deferred; hiding first keeps old rows out of this frame's layout.
                child.SetActive(false);
                UObject.Destroy(child);
            }
        }

        // ---- factories -------------------------------------------------------------------

        internal static Canvas CreateCanvas(string name, Transform parent, int sortingOrder, bool interactive)
        {
            var rect = NewRect(name, parent);
            var canvas = rect.gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = rect.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            if (interactive)
                rect.gameObject.AddComponent<GraphicRaycaster>();
            return canvas;
        }

        internal static void EnsureEventSystem()
        {
            var current = EventSystem.current;
            if (current != null && current.isActiveAndEnabled)
            {
                EnsureInputModule(current);
                return;
            }
            var existing = UObject.FindObjectOfType<EventSystem>();
            if (existing != null)
            {
                existing.enabled = true;
                EnsureInputModule(existing);
                return;
            }

            var go = new GameObject("DWX_EventSystem");
            UObject.DontDestroyOnLoad(go);
            EnsureInputModule(go.AddComponent<EventSystem>());
        }

        /// <summary>An event system without an enabled input module silently ignores every click.</summary>
        private static void EnsureInputModule(EventSystem system)
        {
            foreach (var existing in system.GetComponents<BaseInputModule>())
            {
                if (existing.enabled)
                    return;
            }

            var module = system.GetComponent<StandaloneInputModule>();
            if (module == null)
                module = system.gameObject.AddComponent<StandaloneInputModule>();
            var input = system.GetComponent<UiInput>();
            if (input == null)
                input = system.gameObject.AddComponent<UiInput>();
            module.inputOverride = input;
            module.enabled = true;
        }

        internal static Image CreatePanel(string name, Transform parent, Color color, bool raycast)
        {
            var image = NewRect(name, parent).gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = raycast;
            return image;
        }

        internal static Image CreateFrame(string name, Transform parent, Color color)
        {
            var image = CreatePanel(name, parent, color, false);
            image.sprite = FrameSprite;
            image.type = Image.Type.Sliced;
            image.fillCenter = false;
            Stretch(image.rectTransform, 0f, 0f, 0f, 0f);
            return image;
        }

        /// <summary>Paper sheet with a shadowed backing card, double rule and form header.</summary>
        internal static RectTransform CreateDocumentCard(string name, Transform parent, Vector2 size, string title, string formNumber)
        {
            var root = NewRect(name, parent);
            Anchor(root, new Vector2(0.5f, 0.5f), Vector2.zero, size);

            var backing = CreatePanel("Backing", root, Alpha(Charcoal, 0.96f), true);
            Stretch(backing.rectTransform, -10f, -10f, -14f, -16f);
            CreateFrame("BackingRule", backing.transform, CharcoalLight);

            var paper = CreatePanel("Paper", root, Manila, true);
            paper.sprite = PaperSprite;
            Stretch(paper.rectTransform, 0f, 0f, 0f, 0f);

            var outer = CreateFrame("OuterRule", root, Alpha(Ink, 0.8f));
            Stretch(outer.rectTransform, 14f, 14f, 14f, 14f);
            var inner = CreateFrame("InnerRule", root, Alpha(Ink, 0.3f));
            Stretch(inner.rectTransform, 20f, 20f, 20f, 20f);

            var heading = CreateText("Title", root, title, 34, Ink, TextAnchor.UpperLeft, FontStyle.Bold);
            TopLeft(heading.rectTransform, 40f, 32f, size.x - 330f, 44f);
            heading.horizontalOverflow = HorizontalWrapMode.Overflow;
            var form = CreateText("Form", root, formNumber, 15, InkFaded, TextAnchor.UpperRight, FontStyle.Normal);
            Anchor(form.rectTransform, new Vector2(1f, 1f), new Vector2(-40f, -36f), new Vector2(210f, 40f));
            CreateDivider(root, 40f, 80f, size.x - 80f, 3f, Ink);
            return root;
        }

        internal static Text CreateText(string name, Transform parent, string content, int size, Color color, TextAnchor anchor, FontStyle style)
        {
            var text = NewRect(name, parent).gameObject.AddComponent<Text>();
            text.font = DocumentFont;
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.alignment = anchor;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = false;
            text.raycastTarget = false;
            text.text = content ?? string.Empty;
            return text;
        }

        /// <summary>Rotated rubber stamp. The returned Text sits inside the inked frame.</summary>
        internal static Text CreateStamp(string name, Transform parent, string content, int size, Color color, Vector2 dimensions, float angle)
        {
            var frame = CreatePanel(name, parent, Alpha(color, 0.85f), false);
            frame.sprite = StampFrameSprite;
            frame.type = Image.Type.Sliced;
            frame.fillCenter = false;
            frame.rectTransform.sizeDelta = dimensions;
            frame.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
            var text = CreateText("Label", frame.transform, content, size, Alpha(color, 0.9f), TextAnchor.MiddleCenter, FontStyle.Bold);
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 10;
            text.resizeTextMaxSize = size;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            Stretch(text.rectTransform, 12f, 6f, 12f, 6f);
            return text;
        }

        internal static void SetStamp(Text stamp, string content, Color color)
        {
            stamp.text = content;
            stamp.color = Alpha(color, 0.9f);
            stamp.transform.parent.GetComponent<Image>().color = Alpha(color, 0.85f);
        }

        internal static UButton CreateButton(string name, Transform parent, string label, int fontSize, Color fill, Color textColor, Action onClick)
        {
            var image = CreatePanel(name, parent, fill, true);
            image.sprite = PaperSprite;
            CreateFrame("Rule", image.transform, Alpha(textColor, 0.7f));

            var button = image.gameObject.AddComponent<UButton>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.86f, 0.84f, 0.78f, 1f);
            colors.selectedColor = new Color(0.86f, 0.84f, 0.78f, 1f);
            colors.pressedColor = new Color(0.62f, 0.6f, 0.55f, 1f);
            colors.disabledColor = new Color(0.55f, 0.55f, 0.52f, 0.45f);
            colors.fadeDuration = 0.06f;
            button.colors = colors;
            if (onClick != null)
                button.onClick.AddListener(() => onClick());

            var text = CreateText("Label", image.transform, label, fontSize, textColor, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch(text.rectTransform, 6f, 2f, 6f, 2f);
            return button;
        }

        internal static void SetButtonLabel(UButton button, string label)
        {
            var text = button.transform.Find("Label");
            if (text != null)
                text.GetComponent<Text>().text = label;
        }

        internal static Image CreateDivider(Transform parent, float x, float y, float width, float thickness, Color color)
        {
            var line = CreatePanel("Divider", parent, color, false);
            TopLeft(line.rectTransform, x, y, width, thickness);
            return line;
        }

        /// <summary>Creates a vertical scroll list and returns the content rect that rows go into.</summary>
        internal static RectTransform CreateScrollArea(string name, Transform parent, float x, float y, float width, float height, float spacing)
        {
            var root = CreatePanel(name, parent, Alpha(Ink, 0.07f), true);
            TopLeft(root.rectTransform, x, y, width, height);

            var viewport = NewRect("Viewport", root.transform);
            Stretch(viewport, 6f, 6f, 22f, 6f);
            viewport.gameObject.AddComponent<RectMask2D>();

            var content = NewRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = Vector2.zero;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var track = CreatePanel("Scrollbar", root.transform, Alpha(Ink, 0.18f), true);
            track.rectTransform.anchorMin = new Vector2(1f, 0f);
            track.rectTransform.anchorMax = new Vector2(1f, 1f);
            track.rectTransform.pivot = new Vector2(1f, 0.5f);
            track.rectTransform.sizeDelta = new Vector2(12f, -12f);
            track.rectTransform.anchoredPosition = new Vector2(-4f, 0f);
            var handle = CreatePanel("Handle", track.transform, Alpha(Ink, 0.7f), true);
            Stretch(handle.rectTransform, 0f, 0f, 0f, 0f);
            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle.rectTransform;
            scrollbar.targetGraphic = handle;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            var navigation = scrollbar.navigation;
            navigation.mode = Navigation.Mode.None;
            scrollbar.navigation = navigation;

            var scroll = root.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 42f;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return content;
        }

        /// <summary>Adds a fixed-height row to a scroll list.</summary>
        internal static RectTransform CreateRow(Transform content, float height, Color fill)
        {
            var row = CreatePanel("Row", content, fill, false);
            var element = row.gameObject.AddComponent<LayoutElement>();
            element.minHeight = height;
            element.preferredHeight = height;
            return row.rectTransform;
        }

        /// <summary>Progress bar whose fill is driven with <see cref="SetProgress"/>.</summary>
        internal static RectTransform CreateProgressBar(string name, Transform parent, Color back, Color fill)
        {
            var root = CreatePanel(name, parent, back, false);
            var bar = CreatePanel("Fill", root.transform, fill, false);
            bar.rectTransform.pivot = new Vector2(0f, 0.5f);
            bar.rectTransform.anchorMin = Vector2.zero;
            bar.rectTransform.anchorMax = new Vector2(0f, 1f);
            bar.rectTransform.offsetMin = new Vector2(4f, 4f);
            bar.rectTransform.offsetMax = new Vector2(-4f, -4f);
            CreateFrame("Rule", root.transform, fill);
            return root.rectTransform;
        }

        internal static void SetProgress(RectTransform bar, float value01)
        {
            var fill = (RectTransform)bar.Find("Fill");
            float value = Mathf.Clamp01(value01);
            fill.gameObject.SetActive(value > 0.001f);
            // Insets are 4px each side, so the anchor alone would overshoot or invert near zero.
            fill.anchorMax = new Vector2(value, 1f);
            fill.offsetMax = new Vector2(Mathf.Lerp(4f, -4f, value), -4f);
        }

        // ---- text formatting -------------------------------------------------------------

        internal static string Clock(float seconds)
        {
            int total = Mathf.Max(0, Mathf.CeilToInt(seconds));
            return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
        }

        internal static string Signed(int value)
        {
            return value > 0 ? "+" + value : value.ToString();
        }
    }

    /// <summary>
    /// uGUI input source that reads the gamepad through Rewired and never throws for a missing axis.
    /// </summary>
    internal sealed class UiInput : BaseInput
    {
        public override float GetAxisRaw(string axisName)
        {
            bool vertical = axisName == "Vertical";
            float keys = 0f;
            if (Input.GetKey(vertical ? KeyCode.UpArrow : KeyCode.RightArrow))
                keys += 1f;
            if (Input.GetKey(vertical ? KeyCode.DownArrow : KeyCode.LeftArrow))
                keys -= 1f;
            if (keys != 0f)
                return keys;

            var input = PadInput();
            if (input == null)
                return 0f;
            float value = vertical ? input.GetVerticalRawAxis(true) : input.GetHorizontalRawAxis(true);
            return Mathf.Abs(value) < 0.5f ? 0f : Mathf.Sign(value);
        }

        public override bool GetButtonDown(string buttonName)
        {
            if (buttonName == "Submit")
                return Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || PadDown("A");
            return false;
        }

        internal static bool PadDown(string button)
        {
            var input = PadInput();
            return input != null && input.rewiredPlayer.GetButtonDown(button);
        }

        internal static bool PadHeld(string button)
        {
            var input = PadInput();
            return input != null && (input.rewiredPlayer.GetButton(button) || input.rewiredPlayer.GetButtonUp(button));
        }

        internal static bool ControllerMode
        {
            get { return Globals.Instance != null && Globals.Instance.controllerMode; }
        }

        private static InputScript PadInput()
        {
            // Action "A" may also be bound to keys, so only trust it while a pad is in use.
            var input = InputScript.Instance;
            return ControllerMode && input != null && input.rewiredPlayer != null ? input : null;
        }
    }
}
