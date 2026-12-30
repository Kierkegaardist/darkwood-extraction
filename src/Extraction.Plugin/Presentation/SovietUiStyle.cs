using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;
using UObject = UnityEngine.Object;
using UOutline = UnityEngine.UI.Outline;
using UShadow = UnityEngine.UI.Shadow;

namespace DarkwoodExtraction.Plugin.Presentation
{
    internal enum BarStyle
    {
        Neutral = 0,
        Crimson = 1,
        Generator = 2
    }

    /// <summary>Shared look of every surface: Darkwood obsidian concrete, dried oxblood crimson, and crisp Tahoma type.</summary>
    internal static class SovietUiStyle
    {
        // Cold monochrome surfaces, darkest first.
        internal static readonly Color SurfaceDeep = Rgb(0x09, 0x09, 0x0A);
        internal static readonly Color SurfaceCard = Rgb(0x14, 0x14, 0x15);
        internal static readonly Color SurfaceInset = Rgb(0x1C, 0x1C, 0x1E);
        internal static readonly Color SurfaceRow = Rgb(0x25, 0x25, 0x27);
        internal static readonly Color SurfaceHover = Rgb(0x35, 0x35, 0x38);
        internal static readonly Color BorderDim = Rgb(0x06, 0x06, 0x06);
        internal static readonly Color BorderMid = Rgb(0x3E, 0x3E, 0x40);
        internal static readonly Color BorderLit = Rgb(0x6E, 0x6E, 0x6C);

        // Inks.
        internal static readonly Color Bone = Rgb(0xE4, 0xE4, 0xE0);
        internal static readonly Color Ash = Rgb(0x96, 0x96, 0x92);
        internal static readonly Color AshDim = Rgb(0x5E, 0x5E, 0x5B);

        // Accents (dried oxblood crimson, restrained warm ochre from help_01, desaturated sage).
        internal static readonly Color Ember = Rgb(0xCC, 0xA3, 0x6A);
        internal static readonly Color EmberDeep = Rgb(0x2A, 0x24, 0x1E);
        internal static readonly Color Blood = Rgb(0x6E, 0x19, 0x19);
        internal static readonly Color BloodBright = Rgb(0xC4, 0x2A, 0x2A);
        internal static readonly Color Moss = Rgb(0x22, 0x2B, 0x20);
        internal static readonly Color MossBright = Rgb(0x82, 0x99, 0x78);

        /// <summary>Tint of a list row lying in a scroll trough.</summary>
        internal static readonly Color RowTint = Alpha(SurfaceRow, 0.72f);

        // Names of the former palette, kept for callers outside this folder.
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

        internal const float HeaderHeight = 54f;

        private static Font _displayFont;
        private static Font _headerFont;
        private static Font _documentFont;
        private static Sprite _paper;
        private static Sprite _grime;
        private static Sprite _frame;
        private static Sprite _stampFrame;
        private static Sprite _fadeLeft;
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

        /// <summary>Condensed uppercase display face used only for floating Main Menu buttons.</summary>
        internal static Font DisplayFont
        {
            get
            {
                return _displayFont != null
                    ? _displayFont
                    : (_displayFont = LoadFont(36, "Impact", "Haettenschweiler", "Arial Narrow", "Tahoma"));
            }
        }

        /// <summary>Crisp Tahoma face for headings, readouts, and the HUD clock.</summary>
        internal static Font UiHeaderFont
        {
            get
            {
                return _headerFont != null
                    ? _headerFont
                    : (_headerFont = LoadFont(18, "Tahoma", "Segoe UI", "Arial"));
            }
        }

        /// <summary>Crisp Tahoma body face matching Darkwood's native bitmap font.</summary>
        internal static Font DocumentFont
        {
            get
            {
                return _documentFont != null
                    ? _documentFont
                    : (_documentFont = LoadFont(15, "Tahoma", "Segoe UI", "Arial"));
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

        /// <summary>Cold obsidian corner vignette laid untinted over weathered stone slabs and portraits.</summary>
        internal static Sprite GrimeSprite
        {
            get { return _grime != null ? _grime : (_grime = BuildGrime()); }
        }

        internal static Sprite FrameSprite
        {
            get { return _frame != null ? _frame : (_frame = BuildFrame(32, 1)); }
        }

        internal static Sprite StampFrameSprite
        {
            get { return _stampFrame != null ? _stampFrame : (_stampFrame = BuildFrame(32, 1)); }
        }

        /// <summary>Horizontal fade-from-left backing matching Darkwood's info_popup_background.</summary>
        internal static Sprite FadeLeftSprite
        {
            get { return _fadeLeft != null ? _fadeLeft : (_fadeLeft = BuildFadeLeft()); }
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

        /// <summary>Desaturated fine weathered concrete grain for fallback dark slabs and buttons.</summary>
        private static Sprite BuildPaper()
        {
            const int size = 256;
            var random = new System.Random(1986);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float blotch = Mathf.PerlinNoise(u * 6f + 2.3f, v * 6f + 9.1f);
                    float fine = Mathf.PerlinNoise(u * 28f + 1.4f, v * 28f + 5.7f);
                    float speckle = (float)random.NextDouble() * 0.05f;
                    float value = 1f - (1f - blotch) * 0.10f - fine * 0.06f - speckle;
                    float bruise = Vignette(u, v);
                    value = Mathf.Clamp(value - bruise * 0.14f, 0.76f, 1f);
                    pixels[y * size + x] = new Color(value, value, value * 0.99f, 1f);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>Cold obsidian edge vignette with zero warm glow.</summary>
        private static Sprite BuildGrime()
        {
            const int size = 128;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float soot = 0.50f * Vignette(u, v) * (0.72f + 0.28f * Mathf.PerlinNoise(u * 7f + 3f, v * 7f + 5f));
                    pixels[y * size + x] = new Color(0.02f, 0.02f, 0.024f, Mathf.Clamp01(soot));
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>0 in the middle, 1 in the corners.</summary>
        private static float Vignette(float u, float v)
        {
            float x = u * 2f - 1f;
            float y = v * 2f - 1f;
            return Mathf.Clamp01((x * x * x * x + y * y * y * y) * 0.5f);
        }

        /// <summary>Clean crisp hollow sliced border.</summary>
        private static Sprite BuildFrame(int size, int thickness)
        {
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    byte a = edge < thickness ? (byte)255 : (byte)0;
                    pixels[y * size + x] = new Color32(255, 255, 255, a);
                }
            }
            return ToSprite(new Texture2D(size, size, TextureFormat.RGBA32, false), pixels, thickness + 2f);
        }

        private static Sprite BuildFadeLeft()
        {
            const int width = 64;
            const int height = 8;
            var pixels = new Color32[width * height];
            for (int x = 0; x < width; x++)
            {
                float u = x / (float)(width - 1);
                float alpha = Mathf.Clamp01(u / 0.25f) * 0.90f;
                var c = new Color(0.05f, 0.05f, 0.055f, alpha);
                for (int y = 0; y < height; y++)
                    pixels[y * width + x] = c;
            }
            return ToSprite(new Texture2D(width, height, TextureFormat.RGBA32, false), pixels, 0f);
        }

        /// <summary>Dark charcoal monochrome forest chart with crimson radio marks, also used on the hideout prop.</summary>
        private static Sprite BuildMap()
        {
            const int size = 256;
            var random = new System.Random(41);
            var pixels = new Color32[size * size];
            Color baseDark = Rgb(0x16, 0x16, 0x17);
            Color forest = Rgb(0x23, 0x24, 0x23);
            Color contour = Color.Lerp(forest, Ash, 0.22f);
            Color road = Color.Lerp(baseDark, Ash, 0.48f);
            Color mark = BloodBright;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float height = Mathf.PerlinNoise(u * 4.2f + 11f, v * 4.2f + 2f);
                    var color = Color.Lerp(baseDark, forest, Mathf.Clamp01((height - 0.44f) / 0.1f));

                    if (height > 0.6f && Mathf.Repeat(x + y * 0.5f, 6f) < 1f)
                        color = Color.Lerp(color, SurfaceDeep, 0.45f);
                    if (Mathf.Repeat(height * 11f, 1f) < 0.09f)
                        color = contour;

                    float wobble = 0.012f * Mathf.PerlinNoise(u * 18f, 3f);
                    if (Mathf.Abs(v - (0.42f + wobble + 0.12f * Mathf.Sin(u * 7f))) < 0.008f)
                        color = road;

                    if (Mathf.Abs(x - size / 2) < 1 || Mathf.Abs(y - size / 2) < 1)
                        color = Color.Lerp(color, Ash, 0.28f);

                    if (IsRing(u, v, 0.24f, 0.76f) || IsRing(u, v, 0.77f, 0.27f))
                        color = mark;

                    float shade = (1f - (float)random.NextDouble() * 0.12f) * (1f - 0.45f * Vignette(u, v));
                    shade *= 0.88f + 0.24f * Mathf.PerlinNoise(u * 6f + 20f, v * 6f + 31f);

                    int edge = Mathf.Min(Mathf.Min(x, size - 1 - x), Mathf.Min(y, size - 1 - y));
                    if (edge < 2)
                    {
                        color = BorderDim;
                        shade = 1f;
                    }
                    else if (edge == 2)
                    {
                        color = BorderMid;
                        shade = 1f;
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

        /// <summary>Darkwood weathered concrete panel with crisp 1px outer black edge and compact header bar.</summary>
        internal static RectTransform CreateDocumentCard(string name, Transform parent, Vector2 size, string title, string formNumber)
        {
            var root = NewRect(name, parent);
            Anchor(root, new Vector2(0.5f, 0.5f), Vector2.zero, size);

            var shadow = CreatePanel("Backing", root, Alpha(Color.black, 0.85f), true);
            Stretch(shadow.rectTransform, -5f, -5f, -7f, -7f);

            var nativeBg = DarkwoodAssetBridge.PanelBackground;
            var slab = CreatePanel("Paper", root, nativeBg != null ? new Color(0.86f, 0.86f, 0.86f, 0.98f) : SurfaceCard, true);
            slab.sprite = nativeBg != null ? nativeBg : PaperSprite;
            Stretch(slab.rectTransform, 0f, 0f, 0f, 0f);

            var grime = CreatePanel("Grime", root, Color.white, false);
            grime.sprite = GrimeSprite;
            Stretch(grime.rectTransform, 0f, 0f, 0f, 0f);

            // Compact 54px top header strip matching Darkwood's itemPopup_upperBar.
            var headerSprite = DarkwoodAssetBridge.HeaderBar;
            var header = CreatePanel("Header", root, headerSprite != null ? new Color(0.92f, 0.92f, 0.92f, 0.98f) : Rgb(0x0C, 0x0C, 0x0D), false);
            TopLeft(header.rectTransform, 0f, 0f, size.x, HeaderHeight);
            if (headerSprite != null)
            {
                header.sprite = headerSprite;
                header.type = headerSprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            }

            var heading = CreateHeading("Title", root, title, 19, Bone, TextAnchor.MiddleLeft);
            float titleWidth = size.x - (size.x < 600f ? 210f : 270f);
            TopLeft(heading.rectTransform, 24f, 7f, titleWidth, 40f);
            FitText(heading, 13);

            var form = CreateText("Form", root, formNumber, 12, AshDim, TextAnchor.MiddleRight, FontStyle.Bold);
            AddOutline(form);
            Anchor(form.rectTransform, new Vector2(1f, 1f), new Vector2(-24f, -7f), new Vector2(210f, 40f));
            form.horizontalOverflow = HorizontalWrapMode.Overflow;

            CreateDivider(root, 0f, HeaderHeight, size.x, 1f, Rgb(0x34, 0x34, 0x36));

            var inner = CreateFrame("InnerRule", root, Alpha(BorderMid, 0.85f));
            Stretch(inner.rectTransform, 1f, 1f, 1f, 1f);
            CreateFrame("OuterRule", root, BorderDim);
            return root;
        }

        /// <summary>Bold Tahoma heading with crisp 1px black outline.</summary>
        internal static Text CreateHeading(string name, Transform parent, string content, int size, Color color, TextAnchor anchor)
        {
            var text = CreateText(name, parent, content, size, color, anchor, FontStyle.Bold);
            text.font = UiHeaderFont;
            AddOutline(text);
            return text;
        }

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
            shadow.effectColor = new Color(0f, 0f, 0f, 0.88f);
            shadow.effectDistance = new Vector2(1f, -1f);
        }

        internal static void AddOutline(Graphic graphic)
        {
            var outline = graphic.gameObject.AddComponent<UOutline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.92f);
            outline.effectDistance = new Vector2(1f, -1f);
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

        /// <summary>Flat unrotated Darkwood status tag with crisp 1px border.</summary>
        internal static Text CreateStamp(string name, Transform parent, string content, int size, Color color, Vector2 dimensions, float angle)
        {
            var plate = CreatePanel(name, parent, Alpha(SurfaceDeep, 0.88f), false);
            plate.rectTransform.sizeDelta = dimensions;
            plate.rectTransform.localRotation = Quaternion.identity;
            var inner = CreateFrame("Rule", plate.transform, Alpha(color, 0.8f));
            Stretch(inner.rectTransform, 1f, 1f, 1f, 1f);
            CreateFrame("Outer", plate.transform, BorderDim);

            var text = CreateHeading("Label", plate.transform, content, size, color, TextAnchor.MiddleCenter);
            FitText(text, 10);
            Stretch(text.rectTransform, 8f, 2f, 8f, 2f);
            return text;
        }

        internal static void SetStamp(Text stamp, string content, Color color)
        {
            stamp.text = content;
            stamp.color = color;
            var rule = stamp.transform.parent.Find("Rule");
            if (rule != null)
                rule.GetComponent<Image>().color = Alpha(color, 0.8f);
        }

        internal static UButton CreateButton(string name, Transform parent, string label, int fontSize, Color fill, Color textColor, Action onClick)
        {
            return CreateButton(name, parent, label, fontSize, fill, textColor, onClick, false);
        }

        internal static UButton CreateButton(string name, Transform parent, string label, int fontSize, Color fill, Color textColor, Action onClick, bool suppressClickSound)
        {
            Sprite bgSprite;
            Color bgTint;
            Color ruleColor;
            ResolveButtonVisual(fill, out bgSprite, out bgTint, out ruleColor);

            var image = CreatePanel(name, parent, bgTint, true);
            image.sprite = bgSprite;
            image.type = bgSprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;

            var inner = CreateFrame("Rule", image.transform, ruleColor);
            Stretch(inner.rectTransform, 1f, 1f, 1f, 1f);
            CreateFrame("Outer", image.transform, BorderDim);

            var button = image.gameObject.AddComponent<DarkwoodButton>();
            button.targetGraphic = image;
            var colors = button.colors;
            colors.normalColor = new Color(0.86f, 0.86f, 0.86f, 1f);
            colors.highlightedColor = Color.white;
            colors.selectedColor = Color.white;
            colors.pressedColor = new Color(0.66f, 0.66f, 0.66f, 1f);
            colors.disabledColor = new Color(0.42f, 0.42f, 0.42f, 0.50f);
            colors.fadeDuration = 0.05f;
            button.colors = colors;

            if (onClick != null || !suppressClickSound)
            {
                button.onClick.AddListener(() =>
                {
                    if (!suppressClickSound)
                        DarkwoodAssetBridge.PlayClick();
                    if (onClick != null)
                        onClick();
                });
            }

            var text = CreateText("Label", image.transform, label, fontSize, textColor, TextAnchor.MiddleCenter, FontStyle.Bold);
            Stretch(text.rectTransform, 8f, 2f, 8f, 2f);
            FitText(text, 10);
            AddOutline(text);
            button.Bind(text, inner, ruleColor, ColorMatches(fill, Blood) ? BloodBright : Bone);
            return button;
        }

        /// <summary>Borderless floating condensed uppercase button matching Darkwood's native title screen menu.</summary>
        internal static UButton CreateTitleMenuButton(string name, Transform parent, string label, int fontSize, Action onClick)
        {
            var hit = CreatePanel(name, parent, new Color(0f, 0f, 0f, 0f), true);
            var text = CreateText("Label", hit.transform, label, fontSize, Color.white, TextAnchor.MiddleCenter, FontStyle.Normal);
            text.font = DisplayFont;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            Stretch(text.rectTransform, 0f, 0f, 0f, 0f);
            AddShadow(text);
            AddOutline(text);

            var button = hit.gameObject.AddComponent<DarkwoodButton>();
            button.targetGraphic = text;
            var colors = button.colors;
            colors.normalColor = Rgb(0x9E, 0x9E, 0x9A);
            colors.highlightedColor = Rgb(0xF5, 0xF3, 0xEE);
            colors.selectedColor = Rgb(0xF5, 0xF3, 0xEE);
            colors.pressedColor = Rgb(0xB8, 0xB6, 0xB0);
            colors.disabledColor = Alpha(Rgb(0x4A, 0x4A, 0x48), 0.55f);
            colors.fadeDuration = 0.06f;
            button.colors = colors;
            if (onClick != null)
            {
                button.onClick.AddListener(() =>
                {
                    DarkwoodAssetBridge.PlayClick();
                    onClick();
                });
            }
            button.BindTextOnly(text);
            return button;
        }

        /// <summary>Native Darkwood inventory slot square showing the real B&amp;W item sprite when available.</summary>
        internal static RectTransform CreateItemSlot(Transform parent, string typeId, float x, float y, float size, bool occupied = true)
        {
            Sprite slotSprite = occupied ? (DarkwoodAssetBridge.SlotFull ?? DarkwoodAssetBridge.SlotEmpty) : DarkwoodAssetBridge.SlotEmpty;
            var slot = CreatePanel("Slot", parent, slotSprite != null ? Color.white : SurfaceInset, false);
            TopLeft(slot.rectTransform, x, y, size, size);
            if (slotSprite != null)
            {
                slot.sprite = slotSprite;
                slot.type = slotSprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            }
            CreateFrame("Outer", slot.transform, BorderDim);

            if (occupied && !string.IsNullOrEmpty(typeId))
            {
                var iconSprite = DarkwoodAssetBridge.GetItemIcon(typeId);
                if (iconSprite != null)
                {
                    var icon = CreatePanel("Icon", slot.transform, Color.white, false);
                    icon.sprite = iconSprite;
                    icon.preserveAspect = true;
                    float pad = Mathf.Clamp(size * 0.12f, 2f, 5f);
                    if (typeId == Darkwood.Inventory.SmallRound.TypeId)
                    {
                        icon.color = Darkwood.Inventory.SmallRound.IconColor;
                        pad += (size - 2f * pad) * (1f - Darkwood.Inventory.SmallRound.IconScale) / 2f;
                    }
                    Stretch(icon.rectTransform, pad, pad, pad, pad);
                }
            }
            return slot.rectTransform;
        }

        private static void ResolveButtonVisual(Color fill, out Sprite sprite, out Color tint, out Color rule)
        {
            bool isCrimson = ColorMatches(fill, Blood);
            bool isMoss = ColorMatches(fill, Moss);
            bool isEmber = ColorMatches(fill, EmberDeep);

            var nativeCrimson = DarkwoodAssetBridge.ButtonCrimson;
            var nativeDark = DarkwoodAssetBridge.ButtonDark;

            if (isCrimson && nativeCrimson != null)
            {
                sprite = nativeCrimson;
                tint = Color.white;
                rule = Alpha(BloodBright, 0.72f);
                return;
            }
            if (nativeDark != null)
            {
                sprite = nativeDark;
                if (isCrimson)
                {
                    tint = new Color(1.0f, 0.65f, 0.65f, 1f);
                    rule = Alpha(BloodBright, 0.72f);
                }
                else if (isMoss)
                {
                    tint = new Color(0.84f, 0.96f, 0.82f, 1f);
                    rule = Alpha(MossBright, 0.65f);
                }
                else if (isEmber)
                {
                    tint = new Color(1.0f, 0.88f, 0.72f, 1f);
                    rule = Alpha(Ember, 0.65f);
                }
                else
                {
                    tint = Color.white;
                    rule = BorderMid;
                }
                return;
            }

            sprite = PaperSprite;
            tint = fill;
            rule = isCrimson ? Alpha(BloodBright, 0.72f) : isMoss ? Alpha(MossBright, 0.65f) : isEmber ? Alpha(Ember, 0.65f) : BorderMid;
        }

        private static bool ColorMatches(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.03f && Mathf.Abs(a.g - b.g) < 0.03f && Mathf.Abs(a.b - b.b) < 0.03f;
        }

        /// <summary>Marks a tab or sector card as selected using Darkwood's crimson active button.</summary>
        internal static void SetButtonChosen(UButton button, bool chosen)
        {
            var img = button.targetGraphic as Image;
            if (img != null)
            {
                Sprite sprite;
                Color tint;
                Color rule;
                ResolveButtonVisual(chosen ? Blood : SurfaceRow, out sprite, out tint, out rule);
                img.sprite = sprite;
                img.type = sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
                img.color = tint;
                var styled = button as DarkwoodButton;
                if (styled != null)
                    styled.SetInk(chosen ? Bone : Ash, rule, chosen ? BloodBright : BorderLit);
            }
        }

        /// <summary>Changes the fill of a button together with its native sprite and hairline border.</summary>
        internal static void SetButtonFill(UButton button, Color fill)
        {
            var img = button.targetGraphic as Image;
            if (img != null)
            {
                Sprite sprite;
                Color tint;
                Color rule;
                ResolveButtonVisual(fill, out sprite, out tint, out rule);
                img.sprite = sprite;
                img.type = sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
                img.color = tint;
                var styled = button as DarkwoodButton;
                if (styled != null)
                    styled.SetInk(Bone, rule, ColorMatches(fill, Blood) ? BloodBright : BorderLit);
            }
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

        /// <summary>Creates a vertical scroll list with a slim Darkwood scrollbar and returns its content rect.</summary>
        internal static RectTransform CreateScrollArea(string name, Transform parent, float x, float y, float width, float height, float spacing)
        {
            var root = CreatePanel(name, parent, Alpha(Rgb(0x0E, 0x0E, 0x0F), 0.82f), true);
            TopLeft(root.rectTransform, x, y, width, height);
            var inner = CreateFrame("InnerRule", root.transform, Rgb(0x2A, 0x2A, 0x2C));
            Stretch(inner.rectTransform, 1f, 1f, 1f, 1f);
            CreateFrame("Rule", root.transform, BorderDim);

            var viewport = NewRect("Viewport", root.transform);
            Stretch(viewport, 5f, 5f, 16f, 5f);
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

            var track = CreatePanel("Scrollbar", root.transform, Rgb(0x0C, 0x0C, 0x0D), true);
            track.rectTransform.anchorMin = new Vector2(1f, 0f);
            track.rectTransform.anchorMax = new Vector2(1f, 1f);
            track.rectTransform.pivot = new Vector2(1f, 0.5f);
            track.rectTransform.sizeDelta = new Vector2(8f, -10f);
            track.rectTransform.anchoredPosition = new Vector2(-4f, 0f);
            var handle = CreatePanel("Handle", track.transform, Rgb(0x48, 0x48, 0x4A), true);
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
            root.gameObject.AddComponent<PadScroll>().Area = scroll;
            return content;
        }

        internal static RectTransform CreateRow(Transform content, float height, Color fill)
        {
            var row = CreatePanel("Row", content, fill, false);
            if (fill.a > 0.05f)
            {
                var line = CreatePanel("BottomLine", row.transform, Rgb(0x16, 0x16, 0x18), false);
                line.rectTransform.anchorMin = Vector2.zero;
                line.rectTransform.anchorMax = new Vector2(1f, 0f);
                line.rectTransform.pivot = new Vector2(0.5f, 0f);
                line.rectTransform.sizeDelta = new Vector2(0f, 1f);
                line.rectTransform.anchoredPosition = Vector2.zero;
            }
            var element = row.gameObject.AddComponent<LayoutElement>();
            element.minHeight = height;
            element.preferredHeight = height;
            return row.rectTransform;
        }

        /// <summary>Native Darkwood progress bar (health, generator, or neutral exp bar) with procedural fallback.</summary>
        internal static RectTransform CreateProgressBar(string name, Transform parent, BarStyle style)
        {
            Sprite empty;
            Sprite full;
            Color fallbackFill;
            switch (style)
            {
                case BarStyle.Crimson:
                    empty = DarkwoodAssetBridge.HealthBarEmpty;
                    full = DarkwoodAssetBridge.HealthBarFull;
                    fallbackFill = BloodBright;
                    break;
                case BarStyle.Generator:
                    empty = DarkwoodAssetBridge.GenBarEmpty;
                    full = DarkwoodAssetBridge.GenBarFull;
                    fallbackFill = Ember;
                    break;
                default:
                    empty = DarkwoodAssetBridge.ExpBarEmpty;
                    full = DarkwoodAssetBridge.ExpBarFull;
                    fallbackFill = Bone;
                    break;
            }

            if (empty != null && full != null)
            {
                var root = CreatePanel(name, parent, Color.white, false);
                root.sprite = empty;
                root.type = Image.Type.Simple;
                var fillImg = CreatePanel("Fill", root.transform, Color.white, false);
                fillImg.sprite = full;
                fillImg.type = Image.Type.Filled;
                fillImg.fillMethod = Image.FillMethod.Horizontal;
                fillImg.fillOrigin = (int)Image.OriginHorizontal.Left;
                fillImg.fillAmount = 1f;
                Stretch(fillImg.rectTransform, 1f, 1f, 1f, 1f);
                CreateFrame("Rule", root.transform, Alpha(BorderDim, 0.85f));
                return root.rectTransform;
            }

            return CreateProgressBar(name, parent, SurfaceDeep, fallbackFill);
        }

        /// <summary>Fallback clean 1px-bordered progress bar whose fill is driven with <see cref="SetProgress"/>.</summary>
        internal static RectTransform CreateProgressBar(string name, Transform parent, Color back, Color fill)
        {
            var root = CreatePanel(name, parent, back, false);
            var bar = CreatePanel("Fill", root.transform, fill, false);
            bar.rectTransform.pivot = new Vector2(0f, 0.5f);
            bar.rectTransform.anchorMin = Vector2.zero;
            bar.rectTransform.anchorMax = new Vector2(0f, 1f);
            bar.rectTransform.offsetMin = new Vector2(2f, 2f);
            bar.rectTransform.offsetMax = new Vector2(-2f, -2f);
            CreateFrame("Rule", root.transform, Alpha(BorderMid, 0.8f));
            return root.rectTransform;
        }

        internal static void SetProgress(RectTransform bar, float value01)
        {
            var fillRect = (RectTransform)bar.Find("Fill");
            float value = Mathf.Clamp01(value01);
            var fillImg = fillRect.GetComponent<Image>();
            if (fillImg != null && fillImg.type == Image.Type.Filled)
            {
                fillRect.gameObject.SetActive(value > 0.001f);
                fillImg.fillAmount = value;
                return;
            }
            fillRect.gameObject.SetActive(value > 0.001f);
            // A thin bar has no room for a gap between frame and fill.
            float inset = bar.rect.height < 6f ? 1f : 2f;
            fillRect.anchorMax = new Vector2(value, 1f);
            fillRect.offsetMin = new Vector2(inset, inset);
            fillRect.offsetMax = new Vector2(Mathf.Lerp(inset, -inset, value), -inset);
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
    /// Button that fades label and hairline cleanly when disabled, lights up its border on hover/select,
    /// and plays Darkwood's native UI hover sound.
    /// </summary>
    internal sealed class DarkwoodButton : UButton
    {
        private const float DisabledAlpha = 0.45f;

        private Text _label;
        private Image _rule;
        private Color _labelColor;
        private Color _ruleColor;
        private Color _hoverRuleColor;
        private bool _textOnly;
        private bool _disabled;
        private bool _hovered;

        internal void Bind(Text label, Image rule, Color ruleColor, Color hoverRuleColor)
        {
            _textOnly = false;
            _label = label;
            _rule = rule;
            SetInk(label.color, ruleColor, hoverRuleColor);
        }

        internal void BindTextOnly(Text label)
        {
            _textOnly = true;
            _label = label;
            _labelColor = Color.white;
        }

        internal void SetInk(Color label, Color rule)
        {
            SetInk(label, rule, _hoverRuleColor.a > 0f ? _hoverRuleColor : SovietUiStyle.BorderLit);
        }

        internal void SetInk(Color label, Color rule, Color hoverRule)
        {
            _labelColor = label;
            _ruleColor = rule;
            _hoverRuleColor = hoverRule;
            ApplyInk();
        }

        public override void OnPointerEnter(PointerEventData eventData)
        {
            base.OnPointerEnter(eventData);
            if (interactable)
                DarkwoodAssetBridge.PlayHover();
        }

        public override void OnSelect(BaseEventData eventData)
        {
            base.OnSelect(eventData);
            if (interactable)
                DarkwoodAssetBridge.PlayHover();
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            _disabled = state == SelectionState.Disabled;
            _hovered = state == SelectionState.Highlighted || state == SelectionState.Selected;
            _padHere = state == SelectionState.Selected && UiInput.ControllerMode;
            ApplyInk();
        }

        private bool _padHere;

        private void ApplyInk()
        {
            if (_textOnly || _label == null || _rule == null)
                return;
            float alpha = _disabled ? DisabledAlpha : 1f;
            _label.color = SovietUiStyle.Alpha(_labelColor, _labelColor.a * alpha);
            // The gamepad has no cursor of its own, so its frame looks the same on every button.
            Color targetRule = _padHere ? SovietUiStyle.Bone : _hovered && !_disabled ? _hoverRuleColor : _ruleColor;
            _rule.color = SovietUiStyle.Alpha(targetRule, targetRule.a * alpha);
        }
    }

    /// <summary>
    /// uGUI input source that reads the gamepad through Rewired and never throws for a missing axis.
    /// </summary>
    internal sealed class PadScroll : MonoBehaviour
    {
        private const float Margin = 30f;
        internal ScrollRect Area;
        private GameObject _shown;

        private void LateUpdate()
        {
            var events = EventSystem.current;
            var chosen = UiInput.ControllerMode && events != null ? events.currentSelectedGameObject : null;
            if (chosen == _shown)
                return;
            _shown = chosen;
            if (chosen == null || Area == null || !chosen.transform.IsChildOf(Area.content))
                return;
            Canvas.ForceUpdateCanvases();
            var corners = new Vector3[4];
            ((RectTransform)chosen.transform).GetWorldCorners(corners);
            float low = Area.content.InverseTransformPoint(corners[0]).y - Margin, high = Area.content.InverseTransformPoint(corners[1]).y + Margin;
            float at = Area.content.anchoredPosition.y, view = Area.viewport.rect.height;
            // The content hangs from its upper edge, and goes up as far as it is scrolled.
            if (-high < at)
                at = -high;
            else if (-low > at + view)
                at = -low - view;
            at = Mathf.Clamp(at, 0f, Mathf.Max(0f, Area.content.rect.height - view));
            Area.content.anchoredPosition = new Vector2(Area.content.anchoredPosition.x, at);
        }
    }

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

        /// <summary>What the button of an action is called on this pad.</summary>
        internal static string PadName(string action)
        {
            var map = PadInput()?.rewiredPlayer.controllers.maps.GetFirstElementMapWithAction(Rewired.ControllerType.Joystick, action, true);
            return map == null || string.IsNullOrEmpty(map.elementIdentifierName) ? "A" : map.elementIdentifierName.ToUpperInvariant();
        }

        internal static bool ControllerMode
        {
            get { return Globals.Instance != null && Globals.Instance.controllerMode; }
        }

        private static InputScript PadInput()
        {
            var input = InputScript.Instance;
            return ControllerMode && input != null && input.rewiredPlayer != null ? input : null;
        }
    }
}
