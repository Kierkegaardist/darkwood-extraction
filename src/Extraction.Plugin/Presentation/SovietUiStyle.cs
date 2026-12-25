using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;
using UObject = UnityEngine.Object;
using UShadow = UnityEngine.UI.Shadow;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Shared look of every surface: bone ink on soot-stained wood and parchment, lit by a candle.</summary>
    internal static class SovietUiStyle
    {
        // Surfaces, darkest first.
        internal static readonly Color SurfaceDeep = Rgb(0x0B, 0x0A, 0x08);
        internal static readonly Color SurfaceCard = Rgb(0x14, 0x12, 0x0F);
        internal static readonly Color SurfaceInset = Rgb(0x1C, 0x19, 0x15);
        internal static readonly Color SurfaceRow = Rgb(0x25, 0x21, 0x1C);
        internal static readonly Color BorderDim = Rgb(0x3D, 0x37, 0x2E);
        internal static readonly Color BorderMid = Rgb(0x5F, 0x55, 0x46);

        // Inks. AshDim is for decoration only: it is too faint for anything the player has to read.
        internal static readonly Color Bone = Rgb(0xD8, 0xCE, 0xBA);
        internal static readonly Color Ash = Rgb(0x93, 0x89, 0x76);
        internal static readonly Color AshDim = Rgb(0x66, 0x5E, 0x50);

        // Accents. The plain tone is a fill under bone text, the bright one is an ink.
        internal static readonly Color Ember = Rgb(0xC7, 0x8E, 0x43);
        internal static readonly Color EmberDeep = Rgb(0x4A, 0x35, 0x1D);
        internal static readonly Color Blood = Rgb(0x6B, 0x1E, 0x17);
        internal static readonly Color BloodBright = Rgb(0xCB, 0x4D, 0x3E);
        internal static readonly Color Moss = Rgb(0x2C, 0x3A, 0x27);
        internal static readonly Color MossBright = Rgb(0x88, 0xA6, 0x76);

        /// <summary>Tint of a list row lying in a scroll trough.</summary>
        internal static readonly Color RowTint = Alpha(SurfaceRow, 0.6f);

        // Names of the former paper palette, kept for callers outside this folder.
        internal static readonly Color Manila = Bone;
        internal static readonly Color Newsprint = Ash;
        internal static readonly Color Charcoal = SurfaceDeep;
        internal static readonly Color CharcoalLight = SurfaceRow;
        internal static readonly Color Ink = Bone;
        internal static readonly Color InkFaded = Ash;
        internal static readonly Color Olive = Moss;
        internal static readonly Color Crimson = Blood;
        internal static readonly Color CrimsonBright = BloodBright;
        internal static readonly Color Amber = Ember;

        private static Font _displayFont;
        private static Font _documentFont;
        private static Sprite _paper;
        private static Sprite _grime;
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

        /// <summary>Titles, headings, stamps and the clock.</summary>
        internal static Font DisplayFont
        {
            get
            {
                return _displayFont != null
                    ? _displayFont
                    : (_displayFont = LoadFont(24, "Palatino Linotype", "Georgia", "Cambria", "Times New Roman"));
            }
        }

        /// <summary>Body text.</summary>
        internal static Font DocumentFont
        {
            get
            {
                return _documentFont != null
                    ? _documentFont
                    : (_documentFont = LoadFont(20, "Georgia Pro Cond", "Constantia", "Georgia", "Cambria"));
            }
        }

        private static Font LoadFont(int size, params string[] names)
        {
            Font font = null;
            try
            {
                font = Font.CreateDynamicFontFromOSFont(names, size);
            }
            catch (Exception)
            {
                // The built-in font below always exists.
            }
            return font != null ? font : Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        internal static Sprite PaperSprite
        {
            get { return _paper != null ? _paper : (_paper = BuildPaper()); }
        }

        /// <summary>Candlelight, fibres and corner soot, laid untinted over a finished card.</summary>
        private static Sprite GrimeSprite
        {
            get { return _grime != null ? _grime : (_grime = BuildGrime()); }
        }

        internal static Sprite FrameSprite
        {
            get { return _frame != null ? _frame : (_frame = BuildFrame(64, 2, 0.12f)); }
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

        /// <summary>
        /// Damp grain, multiplied by the Image tint so one texture serves every surface. Kept above 0.78, because the
        /// tints are nearly black already.
        /// </summary>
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
                    // Long horizontal fibres, like planed wood.
                    float fibre = Mathf.PerlinNoise(u * 9f + 1.7f, v * 120f);
                    float value = 1f - (1f - blotch) * 0.09f - fibre * 0.08f - (float)random.NextDouble() * 0.04f;

                    // Damp patches with a slightly darker rim.
                    float damp = Mathf.PerlinNoise(u * 2.6f + 40f, v * 2.6f + 17f);
                    if (damp > 0.6f)
                        value -= damp < 0.625f ? 0.06f : 0.03f;

                    float bruise = Vignette(u, v);
                    value = Mathf.Clamp(value - bruise * 0.2f, 0.78f, 1f);
                    // Bruised corners lose their warmth, the middle keeps it.
                    pixels[y * size + x] = new Color(value, value * (0.985f - bruise * 0.02f), value * (0.955f + bruise * 0.03f), 1f);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>
        /// Multiplying cannot make grain visible on a nearly black card, so this one is blended on top: faint warm
        /// light and fibres in the middle, soot in the corners.
        /// </summary>
        private static Sprite BuildGrime()
        {
            const int size = 256;
            var random = new System.Random(7);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float distance = Vector2.Distance(new Vector2(u, v), new Vector2(0.42f, 0.86f));
                    float glow = 0.045f * Mathf.Clamp01(1f - distance / 0.75f);
                    float fibre = 0.035f * Mathf.PerlinNoise(u * 7f, v * 70f) * Mathf.PerlinNoise(u * 4f + 9f, v * 4f + 2f)
                        + 0.012f * (float)random.NextDouble();
                    float light = glow + fibre;
                    float soot = 0.55f * Vignette(u, v) * (0.6f + 0.4f * Mathf.PerlinNoise(u * 8f + 5f, v * 8f + 5f));

                    // Soot over light over nothing.
                    float alpha = soot + light * (1f - soot);
                    var ink = Color.Lerp(Bone, Ember, glow / Mathf.Max(0.0001f, light));
                    float lit = light * (1f - soot) / Mathf.Max(0.0001f, alpha);
                    pixels[y * size + x] = new Color(ink.r * lit, ink.g * lit, ink.b * lit, alpha);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>0 in the middle, 1 in the corners.</summary>
        private static float Vignette(float u, float v)
        {
            float x = u * 2f - 1f;
            float y = v * 2f - 1f;
            float distance = (x * x * x * x + y * y * y * y) * 0.5f;
            return Mathf.Clamp01(distance);
        }

        /// <summary>Hollow sliced border; wear thins it out, as on a worn rule or a rubber stamp.</summary>
        private static Sprite BuildFrame(int size, int thickness, float wear)
        {
            var random = new System.Random(size);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    float alpha = 0f;
                    if (edge < thickness)
                    {
                        // The border is stretched along its length, so a soft change here reads as uneven pressure.
                        alpha = Mathf.Lerp(0.7f, 1f, Mathf.PerlinNoise(x * 0.19f + 3f, y * 0.19f + 7f));
                        if (random.NextDouble() < wear)
                            alpha *= 0.45f;
                    }
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, thickness + 3f);
        }

        /// <summary>Hand-drawn forest chart, used in the briefing and as the prop by the exit door.</summary>
        private static Sprite BuildMap()
        {
            const int size = 256;
            var random = new System.Random(41);
            var pixels = new Color32[size * size];
            Color parchment = Rgb(0x23, 0x1E, 0x18);
            Color forest = Rgb(0x33, 0x3C, 0x29);
            Color contour = Color.Lerp(forest, Ash, 0.28f);
            Color road = Color.Lerp(parchment, Ash, 0.6f);
            Color blood = Color.Lerp(Blood, BloodBright, 0.55f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float height = Mathf.PerlinNoise(u * 4.2f + 11f, v * 4.2f + 2f);
                    var color = Color.Lerp(parchment, forest, Mathf.Clamp01((height - 0.44f) / 0.1f));

                    // Charcoal hatching for the deep woods.
                    if (height > 0.6f && Mathf.Repeat(x + y * 0.5f, 6f) < 1f)
                        color = Color.Lerp(color, SurfaceDeep, 0.45f);
                    if (Mathf.Repeat(height * 11f, 1f) < 0.09f)
                        color = contour;

                    float wobble = 0.012f * Mathf.PerlinNoise(u * 18f, 3f);
                    if (Mathf.Abs(v - (0.42f + wobble + 0.12f * Mathf.Sin(u * 7f))) < 0.008f)
                        color = road;

                    // Four sectors.
                    if (Mathf.Abs(x - size / 2) < 1 || Mathf.Abs(y - size / 2) < 1)
                        color = Color.Lerp(color, Ash, 0.35f);

                    // Two radio posts, ringed in something that dried brown.
                    if (IsRing(u, v, 0.24f, 0.76f) || IsRing(u, v, 0.77f, 0.27f))
                        color = blood;

                    float shade = (1f - (float)random.NextDouble() * 0.12f) * (1f - 0.45f * Vignette(u, v));
                    shade *= 0.88f + 0.24f * Mathf.PerlinNoise(u * 6f + 20f, v * 6f + 31f);

                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    if (edge < 3 || edge == 7)
                    {
                        color = BorderMid;
                        shade = Mathf.Max(shade, 0.8f);
                    }
                    pixels[y * size + x] = new Color(color.r * shade, color.g * shade, color.b * shade, 1f);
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

        /// <summary>Smoked card on a soot shadow, with a double rule and form header.</summary>
        internal static RectTransform CreateDocumentCard(string name, Transform parent, Vector2 size, string title, string formNumber)
        {
            var root = NewRect(name, parent);
            Anchor(root, new Vector2(0.5f, 0.5f), Vector2.zero, size);

            var backing = CreatePanel("Backing", root, Alpha(SurfaceDeep, 0.94f), true);
            Stretch(backing.rectTransform, -10f, -10f, -14f, -16f);
            CreateFrame("BackingRule", backing.transform, BorderDim);

            var paper = CreatePanel("Paper", root, SurfaceCard, true);
            paper.sprite = PaperSprite;
            Stretch(paper.rectTransform, 0f, 0f, 0f, 0f);
            var grime = CreatePanel("Grime", root, Color.white, false);
            grime.sprite = GrimeSprite;
            Stretch(grime.rectTransform, 0f, 0f, 0f, 0f);

            var outer = CreateFrame("OuterRule", root, BorderMid);
            Stretch(outer.rectTransform, 14f, 14f, 14f, 14f);
            var inner = CreateFrame("InnerRule", root, BorderDim);
            Stretch(inner.rectTransform, 20f, 20f, 20f, 20f);

            // A narrow card only carries a short form tag, so its title may come closer.
            var heading = CreateHeading("Title", root, title, 34, Bone, TextAnchor.MiddleLeft);
            TopLeft(heading.rectTransform, 40f, 27f, size.x - (size.x < 600f ? 240f : 310f), 50f);
            FitText(heading, 18);
            var form = CreateText("Form", root, formNumber, 15, AshDim, TextAnchor.UpperRight, FontStyle.Normal);
            Anchor(form.rectTransform, new Vector2(1f, 1f), new Vector2(-40f, -34f), new Vector2(210f, 42f));
            form.horizontalOverflow = HorizontalWrapMode.Overflow;
            CreateDivider(root, 40f, 80f, size.x - 80f, 2f, Ember);
            CreateDivider(root, 40f, 84f, size.x - 80f, 1f, BorderMid);
            return root;
        }

        /// <summary>Bold display type with a shadow.</summary>
        internal static Text CreateHeading(string name, Transform parent, string content, int size, Color color, TextAnchor anchor)
        {
            var text = CreateText(name, parent, content, size, color, anchor, FontStyle.Bold);
            text.font = DisplayFont;
            AddShadow(text);
            return text;
        }

        /// <summary>
        /// Shrinks text that would not fit its rect instead of clipping it. The current font size becomes the upper limit.
        /// </summary>
        internal static Text FitText(Text text, int minSize)
        {
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = minSize;
            text.resizeTextMaxSize = text.fontSize;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            return text;
        }

        internal static void AddShadow(Graphic graphic)
        {
            var shadow = graphic.gameObject.AddComponent<UShadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.75f);
            shadow.effectDistance = new Vector2(1.5f, -1.5f);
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

        /// <summary>Rotated rubber stamp; takes a bright ink. The returned Text sits inside the inked frame.</summary>
        internal static Text CreateStamp(string name, Transform parent, string content, int size, Color color, Vector2 dimensions, float angle)
        {
            var frame = CreatePanel(name, parent, Alpha(color, 0.85f), false);
            frame.sprite = StampFrameSprite;
            frame.type = Image.Type.Sliced;
            frame.fillCenter = false;
            frame.rectTransform.sizeDelta = dimensions;
            frame.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
            var text = CreateHeading("Label", frame.transform, content, size, Alpha(color, 0.95f), TextAnchor.MiddleCenter);
            FitText(text, 10);
            Stretch(text.rectTransform, 12f, 4f, 12f, 4f);
            return text;
        }

        internal static void SetStamp(Text stamp, string content, Color color)
        {
            stamp.text = content;
            stamp.color = Alpha(color, 0.95f);
            stamp.transform.parent.GetComponent<Image>().color = Alpha(color, 0.85f);
        }

        internal static UButton CreateButton(string name, Transform parent, string label, int fontSize, Color fill, Color textColor, Action onClick)
        {
            var image = CreatePanel(name, parent, fill, true);
            image.sprite = PaperSprite;
            var rule = CreateFrame("Rule", image.transform, ButtonRule(fill, textColor));

            var button = image.gameObject.AddComponent<DarkwoodButton>();
            button.targetGraphic = image;
            var colors = button.colors;
            // Resting below full brightness leaves room for the pointer to light a dark button up.
            colors.normalColor = new Color(0.84f, 0.82f, 0.78f, 1f);
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(0.62f, 0.60f, 0.56f, 1f);
            colors.disabledColor = new Color(0.45f, 0.43f, 0.40f, 0.45f);
            colors.fadeDuration = 0.06f;
            button.colors = colors;
            if (onClick != null)
                button.onClick.AddListener(() => onClick());

            var text = CreateText("Label", image.transform, label, fontSize, textColor, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch(text.rectTransform, 6f, 2f, 6f, 2f);
            FitText(text, 10);
            AddShadow(text);
            button.Bind(text, rule);
            return button;
        }

        private static Color ButtonRule(Color fill, Color textColor)
        {
            return Color.Lerp(fill, textColor, 0.35f);
        }

        /// <summary>Marks a tab or card as the chosen one of its group.</summary>
        internal static void SetButtonChosen(UButton button, bool chosen)
        {
            button.targetGraphic.color = chosen ? EmberDeep : SurfaceRow;
            var styled = button as DarkwoodButton;
            if (styled != null)
                styled.SetInk(chosen ? Bone : Ash, chosen ? Ember : BorderMid);
        }

        /// <summary>Changes the fill of a button together with the border that belongs to it.</summary>
        internal static void SetButtonFill(UButton button, Color fill)
        {
            button.targetGraphic.color = fill;
            var styled = button as DarkwoodButton;
            if (styled != null)
                styled.SetInk(Bone, ButtonRule(fill, Bone));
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
            var root = CreatePanel(name, parent, Alpha(SurfaceDeep, 0.72f), true);
            TopLeft(root.rectTransform, x, y, width, height);
            CreateFrame("Rule", root.transform, BorderDim);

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

            var track = CreatePanel("Scrollbar", root.transform, Alpha(BorderDim, 0.5f), true);
            track.rectTransform.anchorMin = new Vector2(1f, 0f);
            track.rectTransform.anchorMax = new Vector2(1f, 1f);
            track.rectTransform.pivot = new Vector2(1f, 0.5f);
            track.rectTransform.sizeDelta = new Vector2(12f, -12f);
            track.rectTransform.anchoredPosition = new Vector2(-4f, 0f);
            var handle = CreatePanel("Handle", track.transform, Alpha(Ash, 0.8f), true);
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
            CreateFrame("Rule", root.transform, Alpha(fill, 0.6f));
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
    /// Button whose label and border fade along with its fill. A dimmed fill alone is invisible on a dark card.
    /// </summary>
    internal sealed class DarkwoodButton : UButton
    {
        private const float DisabledAlpha = 0.5f;

        private Text _label;
        private Image _rule;
        private Color _labelColor;
        private Color _ruleColor;
        private bool _disabled;

        internal void Bind(Text label, Image rule)
        {
            _label = label;
            _rule = rule;
            SetInk(label.color, rule.color);
        }

        internal void SetInk(Color label, Color rule)
        {
            _labelColor = label;
            _ruleColor = rule;
            ApplyInk();
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            _disabled = state == SelectionState.Disabled;
            ApplyInk();
        }

        private void ApplyInk()
        {
            // The first transition runs while the component is being added, before Bind.
            if (_label == null || _rule == null)
                return;
            float alpha = _disabled ? DisabledAlpha : 1f;
            _label.color = SovietUiStyle.Alpha(_labelColor, _labelColor.a * alpha);
            _rule.color = SovietUiStyle.Alpha(_ruleColor, _ruleColor.a * alpha);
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
