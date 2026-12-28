using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>In-raid and siege readouts styled directly after Darkwood's minimal dark UI popups.</summary>
    internal sealed class RaidHudOverlay
    {
        private const float UnitsPerMetre = 20f;
        private const float CompassWidth = 560f;
        private const float CompassRange = 180f;
        private const float CompassHeight = 50f;
        private const float MarkerTop = -17f;
        private const float MarkerRowHeight = 16f;
        private const float MarkerGap = 14f;
        private const float NoteWidth = 390f;
        private const float NoteHeight = 36f;
        private const float VaultUnlockingHeight = 62f;
        private const float CornerMargin = 20f;
        private const float StackGap = 6f;
        private const float SiegeWidth = 340f;
        private const float SiegeHeight = 134f;
        private const int SiegeFinalSeconds = 20;
        private const int SiegeLowFuel = 15;
        private const int MaxFactionTags = 6;
        private const float FactionTagHoverPixels = 95f;
        private const float FactionTagHoverWorldRange = 650f;
        private const float FactionTagProximityRange = 340f;
        private const float FactionTagHeightOffset = 28f;
        private const int WallLayerMask = 1 << 15;
        private const string InterceptTitle = "RADIO SIGNAL";
        private const string DaylightTitle = "NIGHTFALL";
        private const string DuskTitle = "DUSK";
        private const string WatchTitle = "NOTICE";

        private sealed class Marker
        {
            internal GameObject Root;
            internal RectTransform Rect;
            internal Text Label;
            internal Image Tick;
            internal float BearingX;
            internal float X;
            internal float Width;
            internal int Row;
            internal int LastMetres = -1;
            internal string LastName;
        }

        private sealed class FactionTag
        {
            internal GameObject Root;
            internal RectTransform Rect;
            internal Image Accent;
            internal Text Label;
        }

        private readonly GameObject _root;
        private readonly Text _clock;
        private readonly Text _clockSub;
        private readonly Image _clockAccent;
        private readonly RectTransform _compass;
        private readonly List<Marker> _markers = new List<Marker>();
        private readonly List<Marker> _markerOrder = new List<Marker>();
        private readonly GameObject _signal;
        private readonly Text _signalText;
        private readonly RectTransform _signalBar;
        private readonly Image _signalRule;
        private readonly GameObject _banner;
        private readonly Text _bannerTitle;
        private readonly Text _bannerText;
        private readonly Image _bannerPaper;
        private readonly GameObject _warning;
        private readonly Text _warningText;
        private readonly GameObject _intel;
        private readonly Image _intelPaper;
        private readonly Image _intelAccent;
        private readonly Text _intelText;
        private readonly GameObject _case;
        private readonly Text _caseText;
        private readonly GameObject _condition;
        private readonly Text _conditionText;
        private readonly Image _vault;
        private readonly Image _vaultAccent;
        private readonly Text _vaultText;
        private readonly RectTransform _vaultBar;
        private float _vaultHeight = NoteHeight;
        private readonly GameObject _treatment;
        private readonly Image _treatmentRule;
        private readonly Text _treatmentText;
        private sealed class ActiveSkillTile
        {
            internal GameObject Root;
            internal Image Border;
            internal Image Icon;
            internal Text Key;
            internal Text Charges;
            internal Text Timer;
        }
        private readonly GameObject _activeSkillsStrip;
        private readonly ActiveSkillTile[] _activeSkillTiles = new ActiveSkillTile[3];
        private readonly GameObject _toast;
        private readonly CanvasGroup _toastFade;
        private readonly Text _toastText;
        private readonly GameObject _prompt;
        private readonly Text _promptText;
        private readonly RectTransform _tagLayer;
        private readonly FactionTag[] _factionTags = new FactionTag[MaxFactionTags];

        private readonly GameObject _siege;
        private readonly Text _siegeHeader;
        private readonly Image _siegeAccent;
        private readonly Text _siegeClock;
        private readonly Text _siegeCaption;
        private readonly Text _siegeWave;
        private readonly Image _siegeLights;
        private readonly Image _siegeLightsRule;
        private readonly Text _siegeLightsText;
        private readonly GameObject _siegeBanner;
        private readonly Image _siegeBannerRule;
        private readonly Text _siegeBannerText;

        private bool _siegeRequested;
        private int _siegeSecond = -1;
        private SiegeKind _siegeKind;
        private string _siegeAttackerFactionId = string.Empty;
        private int _siegeTier = -1;
        private int _siegeWaveIndex = -1;
        private int _siegeWaveTotal = -1;
        private int _siegeHostiles = -1;
        private int _siegeSlain = -1;
        private int _siegeFuel = -1;
        private bool _siegeLit;
        private bool _requested;
        private string _promptValue = string.Empty;
        private int _lastClockSecond = int.MinValue;
        private int _lastKills = -1;
        private int _lastCaseUsed = -1;
        private int _lastCaseCapacity = -1;
        private bool _lastCasePad;
        private LightPhase _lastPhase;

        internal RaidHudOverlay(Transform parent)
        {
            var root = SovietUiStyle.NewRect("RaidHud", parent);
            SovietUiStyle.Stretch(root, 0f, 0f, 0f, 0f);
            _root = root.gameObject;
            var top = new Vector2(0.5f, 1f);
            var bottom = new Vector2(0.5f, 0f);

            // Top-center compact watch (210x62).
            var watch = CreateCard("Watch", root, SovietUiStyle.SurfaceDeep, 0.80f);
            SovietUiStyle.Anchor(watch.rectTransform, top, new Vector2(0f, -12f), new Vector2(210f, 62f));
            SovietUiStyle.CreateFrame("Outer", watch.transform, SovietUiStyle.BorderDim);
            _clockAccent = SovietUiStyle.CreateDivider(watch.transform, 1f, 1f, 208f, 1f, SovietUiStyle.Rgb(0x34, 0x34, 0x36));
            _clock = SovietUiStyle.CreateHeading("Clock", watch.transform, "--:--", 24, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            _clock.horizontalOverflow = HorizontalWrapMode.Overflow;
            SovietUiStyle.Stretch(_clock.rectTransform, 6f, 4f, 6f, 22f);
            _clockSub = CreateLabel("Subline", watch.transform, "DAYLIGHT  \u2022  0 KILLS", 11, SovietUiStyle.Ash, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_clockSub.rectTransform, 6f, 38f, 6f, 4f);
            SovietUiStyle.FitText(_clockSub, 9);

            // Secure Case pill (10px right of watch, 140x28).
            var secure = CreateCard("SecureCase", root, SovietUiStyle.SurfaceDeep, 0.78f);
            SovietUiStyle.Anchor(secure.rectTransform, top, new Vector2(185f, -12f), new Vector2(140f, 28f));
            SovietUiStyle.CreateFrame("Outer", secure.transform, SovietUiStyle.BorderDim);
            _case = secure.gameObject;
            AddTinyIcon(secure.transform, DarkwoodAssetBridge.InfoKeyIcon, 7f, 6f, 16f);
            _caseText = CreateLabel("Text", secure.transform, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_caseText.rectTransform, 27f, 2f, 6f, 2f);
            SovietUiStyle.FitText(_caseText, 9);

            // Raid condition pill, mirroring the case pill on the left of the watch.
            var condition = CreateCard("Condition", root, SovietUiStyle.SurfaceDeep, 0.62f);
            SovietUiStyle.Anchor(condition.rectTransform, top, new Vector2(-185f, -12f), new Vector2(140f, 28f));
            SovietUiStyle.CreateFrame("Outer", condition.transform, SovietUiStyle.BorderDim);
            _condition = condition.gameObject;
            _conditionText = CreateLabel("Text", condition.transform, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_conditionText.rectTransform, 6f, 2f, 6f, 2f);
            SovietUiStyle.FitText(_conditionText, 9);
            _condition.SetActive(false);

            // Subtle translucent compass strip with top/bottom hairlines only.
            var compass = SovietUiStyle.CreatePanel("Compass", root, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.58f), false);
            _compass = SovietUiStyle.Anchor(compass.rectTransform, top, new Vector2(0f, -78f), new Vector2(CompassWidth, CompassHeight));
            SovietUiStyle.CreateDivider(_compass, 0f, 0f, CompassWidth, 1f, SovietUiStyle.Rgb(0x2A, 0x2A, 0x2C));
            SovietUiStyle.CreateDivider(_compass, 0f, CompassHeight - 1f, CompassWidth, 1f, SovietUiStyle.Rgb(0x2A, 0x2A, 0x2C));
            AddCardinal("W", -90f);
            AddCardinal("N", 0f);
            AddCardinal("E", 90f);
            AddCardinal("S", -180f);
            AddCardinal("S", 180f);

            // Extraction signal panel (bottom-center).
            var signal = CreateCard("Signal", root, SovietUiStyle.SurfaceDeep, 0.88f);
            SovietUiStyle.Anchor(signal.rectTransform, bottom, new Vector2(0f, 214f), new Vector2(480f, 74f));
            _signal = signal.gameObject;
            _signalRule = SovietUiStyle.CreateFrame("Rule", signal.transform, SovietUiStyle.BloodBright);
            SovietUiStyle.Stretch(_signalRule.rectTransform, 1f, 1f, 1f, 1f);
            SovietUiStyle.CreateFrame("Outer", signal.transform, SovietUiStyle.BorderDim);
            _signalText = SovietUiStyle.CreateHeading("Text", signal.transform, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_signalText.rectTransform, 12f, 8f, 12f, 36f);
            SovietUiStyle.FitText(_signalText, 11);
            _signalBar = SovietUiStyle.CreateProgressBar("Bar", signal.transform, BarStyle.Crimson);
            SovietUiStyle.Anchor(_signalBar, bottom, new Vector2(0f, 10f), new Vector2(440f, 20f));

            // Top-center radio / nightfall notice banner (below compass, clear of native top-left bars).
            _bannerPaper = CreateCard("Transmission", root, SovietUiStyle.SurfaceDeep, 0.84f);
            SovietUiStyle.Anchor(_bannerPaper.rectTransform, top, new Vector2(0f, -136f), new Vector2(460f, 74f));
            _banner = _bannerPaper.gameObject;
            SovietUiStyle.CreateFrame("Outer", _bannerPaper.transform, SovietUiStyle.BorderDim);
            SovietUiStyle.CreateDivider(_bannerPaper.transform, 0f, 0f, 2f, 74f, SovietUiStyle.Ember);
            _bannerTitle = SovietUiStyle.CreateHeading("Title", _bannerPaper.transform, WatchTitle, 12, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_bannerTitle.rectTransform, 12f, 7f, 434f, 18f);
            SovietUiStyle.FitText(_bannerTitle, 10);
            _bannerText = CreateLabel("Text", _bannerPaper.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.UpperLeft);
            _bannerText.fontStyle = FontStyle.Normal;
            SovietUiStyle.Stretch(_bannerText.rectTransform, 12f, 28f, 12f, 8f);
            SovietUiStyle.FitText(_bannerText, 10);

            // Perimeter warning bar.
            var warning = SovietUiStyle.CreatePanel("Perimeter", root, SovietUiStyle.Alpha(SovietUiStyle.Rgb(0x4E, 0x12, 0x12), 0.92f), false);
            SovietUiStyle.Anchor(warning.rectTransform, bottom, new Vector2(0f, 164f), new Vector2(560f, 38f));
            SovietUiStyle.CreateFrame("Rule", warning.transform, SovietUiStyle.BloodBright);
            _warning = warning.gameObject;
            _warningText = SovietUiStyle.CreateHeading("Text", warning.transform, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_warningText.rectTransform, 10f, 3f, 10f, 3f);
            SovietUiStyle.FitText(_warningText, 11);

            // Bottom-right cards styled after Darkwood's native discovery popups (top-right stays clear for native notices).
            var corner = new Vector2(1f, 0f);
            _vault = CreatePopupCard("VaultIntel", root, new Vector2(NoteWidth, NoteHeight), corner);
            _vaultAccent = AddRightAccent(_vault.transform, SovietUiStyle.Ember);
            AddRightIcon(_vault.transform, DarkwoodAssetBridge.InfoKeyIcon, -10f, -8f, 20f);
            _vaultText = CreateLabel("Text", _vault.transform, string.Empty, 13, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_vaultText.rectTransform, 22f, 4f, NoteWidth - 62f, 28f);
            SovietUiStyle.FitText(_vaultText, 10);
            _vaultBar = SovietUiStyle.CreateProgressBar("Bar", _vault.transform, BarStyle.Neutral);
            SovietUiStyle.TopLeft(_vaultBar, 22f, 38f, NoteWidth - 36f, 14f);

            _intelPaper = CreatePopupCard("HvtIntel", root, new Vector2(NoteWidth, NoteHeight), corner);
            _intel = _intelPaper.gameObject;
            _intelAccent = AddRightAccent(_intelPaper.transform, SovietUiStyle.Ember);
            AddRightIcon(_intelPaper.transform, DarkwoodAssetBridge.InfoJournalIcon, -10f, -8f, 20f);
            _intelText = CreateLabel("Text", _intelPaper.transform, string.Empty, 13, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_intelText.rectTransform, 22f, 3f, 38f, 3f);
            SovietUiStyle.FitText(_intelText, 10);

            var toast = CreatePopupCard("ContractToast", root, new Vector2(NoteWidth, NoteHeight), corner);
            _toast = toast.gameObject;
            _toastFade = _toast.AddComponent<CanvasGroup>();
            _toastFade.interactable = false;
            _toastFade.blocksRaycasts = false;
            AddRightAccent(toast.transform, SovietUiStyle.MossBright);
            AddRightIcon(toast.transform, DarkwoodAssetBridge.InfoJournalIcon, -10f, -8f, 20f);
            _toastText = CreateLabel("Text", toast.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_toastText.rectTransform, 22f, 3f, 38f, 3f);
            SovietUiStyle.FitText(_toastText, 10);

            // Bottom-left emergency med badge.
            var treatment = CreateCard("EmergencyTreatment", root, SovietUiStyle.SurfaceDeep, 0.78f);
            SovietUiStyle.Anchor(treatment.rectTransform, Vector2.zero, new Vector2(24f, 166f), new Vector2(120f, 28f));
            _treatment = treatment.gameObject;
            _treatmentRule = SovietUiStyle.CreateFrame("Rule", treatment.transform, SovietUiStyle.BorderDim);
            AddTinyIcon(treatment.transform, DarkwoodAssetBridge.MedIcon, 6f, 5f, 18f);
            _treatmentText = CreateLabel("Text", treatment.transform, string.Empty, 12, SovietUiStyle.MossBright, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_treatmentText.rectTransform, 28f, 2f, 6f, 2f);
            SovietUiStyle.FitText(_treatmentText, 9);
            _treatment.SetActive(false);

            // Bottom-left Active Essence Skill strip ([Z], [X], [C]).
            var skillsStrip = SovietUiStyle.NewRect("ActiveSkillsStrip", parent);
            SovietUiStyle.Anchor(skillsStrip, Vector2.zero, new Vector2(24f, 200f), new Vector2(194f, 58f));
            _activeSkillsStrip = skillsStrip.gameObject;
            string[] hotkeys = { "Z", "X", "C" };
            for (int i = 0; i < _activeSkillTiles.Length; i++)
            {
                var tile = CreateCard("ActiveSkill" + hotkeys[i], skillsStrip, SovietUiStyle.SurfaceDeep, 0.85f);
                SovietUiStyle.TopLeft(tile.rectTransform, i * 64f, 0f, 58f, 58f);
                var border = SovietUiStyle.CreateFrame("Rule", tile.transform, SovietUiStyle.BorderMid);
                var icon = SovietUiStyle.CreatePanel("Icon", tile.transform, Color.white, false);
                icon.preserveAspect = true;
                SovietUiStyle.Stretch(icon.rectTransform, 6f, 6f, 6f, 12f);
                var key = CreateLabel("Key", tile.transform, hotkeys[i], 10, SovietUiStyle.Ember, TextAnchor.UpperLeft);
                SovietUiStyle.TopLeft(key.rectTransform, 4f, 2f, 18f, 14f);
                var charges = CreateLabel("Charges", tile.transform, string.Empty, 10, SovietUiStyle.Bone, TextAnchor.UpperRight);
                SovietUiStyle.TopLeft(charges.rectTransform, 32f, 2f, 22f, 14f);
                var timer = CreateLabel("Timer", tile.transform, string.Empty, 10, SovietUiStyle.MossBright, TextAnchor.LowerCenter);
                SovietUiStyle.TopLeft(timer.rectTransform, 2f, 40f, 54f, 16f);
                tile.gameObject.SetActive(false);
                _activeSkillTiles[i] = new ActiveSkillTile
                {
                    Root = tile.gameObject,
                    Border = border,
                    Icon = icon,
                    Key = key,
                    Charges = charges,
                    Timer = timer
                };
            }
            _activeSkillsStrip.SetActive(false);

            // Siege HUD (top-left, right of native health/stamina bars).
            var siege = SovietUiStyle.NewRect("SiegeHud", parent);
            SovietUiStyle.Stretch(siege, 0f, 0f, 0f, 0f);
            _siege = siege.gameObject;
            var plate = CreateCard("Plate", siege, SovietUiStyle.SurfaceDeep, 0.88f);
            SovietUiStyle.Anchor(plate.rectTransform, new Vector2(0f, 1f), new Vector2(232f, -12f), new Vector2(SiegeWidth, SiegeHeight));
            SovietUiStyle.CreateFrame("Outer", plate.transform, SovietUiStyle.BorderDim);
            _siegeAccent = SovietUiStyle.CreateDivider(plate.transform, 0f, 0f, 2f, SiegeHeight, SovietUiStyle.BloodBright);
            _siegeHeader = SovietUiStyle.CreateHeading("Header", plate.transform, string.Empty, 13, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeHeader.rectTransform, 12f, 6f, SiegeWidth - 24f, 20f);
            SovietUiStyle.FitText(_siegeHeader, 10);
            SovietUiStyle.CreateDivider(plate.transform, 12f, 28f, SiegeWidth - 24f, 1f, SovietUiStyle.Rgb(0x34, 0x34, 0x36));
            _siegeClock = SovietUiStyle.CreateHeading("Clock", plate.transform, "--:--", 32, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            _siegeClock.horizontalOverflow = HorizontalWrapMode.Overflow;
            SovietUiStyle.TopLeft(_siegeClock.rectTransform, 12f, 32f, 130f, 42f);
            _siegeCaption = CreateLabel("Caption", plate.transform, "SURVIVE", 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeCaption.rectTransform, 146f, 32f, SiegeWidth - 158f, 42f);
            _siegeWave = CreateLabel("Wave", plate.transform, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeWave.rectTransform, 12f, 76f, SiegeWidth - 24f, 20f);
            SovietUiStyle.FitText(_siegeWave, 9);
            _siegeLights = CreateCard("Lights", plate.transform, SovietUiStyle.Moss, 0.90f);
            SovietUiStyle.TopLeft(_siegeLights.rectTransform, 12f, 102f, SiegeWidth - 24f, 24f);
            _siegeLightsRule = SovietUiStyle.CreateFrame("Rule", _siegeLights.transform, SovietUiStyle.MossBright);
            _siegeLightsText = CreateLabel("Text", _siegeLights.transform, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_siegeLightsText.rectTransform, 6f, 1f, 6f, 1f);
            SovietUiStyle.FitText(_siegeLightsText, 9);

            var alarm = SovietUiStyle.CreatePanel("Alarm", siege, SovietUiStyle.Alpha(SovietUiStyle.Rgb(0x4E, 0x12, 0x12), 0.92f), false);
            SovietUiStyle.Anchor(alarm.rectTransform, top, new Vector2(0f, -104f), new Vector2(560f, 44f));
            _siegeBanner = alarm.gameObject;
            _siegeBannerRule = SovietUiStyle.CreateFrame("Rule", alarm.transform, SovietUiStyle.BloodBright);
            _siegeBannerText = SovietUiStyle.CreateHeading("Text", alarm.transform, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_siegeBannerText.rectTransform, 10f, 3f, 10f, 3f);
            SovietUiStyle.FitText(_siegeBannerText, 11);
            _siegeBanner.SetActive(false);
            _siege.SetActive(false);

            // Interaction prompt bar (bottom-center, sits outside raid root for hideout prompts too).
            var prompt = CreateCard("Prompt", parent, SovietUiStyle.SurfaceDeep, 0.80f);
            SovietUiStyle.Anchor(prompt.rectTransform, bottom, new Vector2(0f, 118f), new Vector2(440f, 34f));
            SovietUiStyle.CreateDivider(prompt.transform, 0f, 0f, 440f, 1f, SovietUiStyle.Rgb(0x38, 0x38, 0x3A));
            SovietUiStyle.CreateDivider(prompt.transform, 0f, 33f, 440f, 1f, SovietUiStyle.Rgb(0x38, 0x38, 0x3A));
            _prompt = prompt.gameObject;
            _promptText = CreateLabel("Text", prompt.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_promptText.rectTransform, 12f, 2f, 12f, 2f);
            SovietUiStyle.FitText(_promptText, 10);

            _tagLayer = SovietUiStyle.NewRect("FactionTags", parent);
            SovietUiStyle.Stretch(_tagLayer, 0f, 0f, 0f, 0f);
            for (int i = 0; i < _factionTags.Length; i++)
            {
                var pill = CreateCard("FactionTag" + i, _tagLayer, SovietUiStyle.SurfaceDeep, 0.82f);
                SovietUiStyle.CreateFrame("Outer", pill.transform, SovietUiStyle.BorderDim);
                var accent = SovietUiStyle.CreateDivider(pill.transform, 0f, 0f, 2f, 22f, SovietUiStyle.Bone);
                var label = CreateLabel("Label", pill.transform, string.Empty, 11, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                SovietUiStyle.Stretch(label.rectTransform, 8f, 2f, 6f, 2f);
                pill.rectTransform.sizeDelta = new Vector2(150f, 22f);
                pill.gameObject.SetActive(false);
                _factionTags[i] = new FactionTag
                {
                    Root = pill.gameObject,
                    Rect = pill.rectTransform,
                    Accent = accent,
                    Label = label
                };
            }

            _root.SetActive(false);
            _prompt.SetActive(false);
        }

        private static Image CreateCard(string name, Transform parent, Color color, float alpha)
        {
            var card = SovietUiStyle.CreatePanel(name, parent, SovietUiStyle.Alpha(color, alpha), false);
            card.sprite = SovietUiStyle.PaperSprite;
            return card;
        }

        private static Image CreatePopupCard(string name, Transform parent, Vector2 size, Vector2 anchor)
        {
            Sprite bg = DarkwoodAssetBridge.InfoPopupBg ?? SovietUiStyle.FadeLeftSprite;
            var card = SovietUiStyle.CreatePanel(name, parent, Color.white, false);
            card.sprite = bg;
            SovietUiStyle.Anchor(card.rectTransform, anchor, new Vector2(-CornerMargin, CornerMargin), size);
            return card;
        }

        private static Image AddRightAccent(Transform parent, Color color)
        {
            var accent = SovietUiStyle.CreatePanel("Accent", parent, color, false);
            accent.rectTransform.anchorMin = new Vector2(1f, 0f);
            accent.rectTransform.anchorMax = Vector2.one;
            accent.rectTransform.pivot = new Vector2(1f, 0.5f);
            accent.rectTransform.sizeDelta = new Vector2(2f, 0f);
            accent.rectTransform.anchoredPosition = Vector2.zero;
            return accent;
        }

        private static void AddRightIcon(Transform parent, Sprite sprite, float x, float y, float size)
        {
            if (sprite == null)
                return;
            var icon = SovietUiStyle.CreatePanel("Icon", parent, Color.white, false);
            icon.sprite = sprite;
            icon.preserveAspect = true;
            SovietUiStyle.Anchor(icon.rectTransform, new Vector2(1f, 1f), new Vector2(x, y), new Vector2(size, size));
        }

        private static void AddTinyIcon(Transform parent, Sprite sprite, float x, float y, float size)
        {
            if (sprite == null)
                return;
            var icon = SovietUiStyle.CreatePanel("Icon", parent, Color.white, false);
            icon.sprite = sprite;
            icon.preserveAspect = true;
            SovietUiStyle.TopLeft(icon.rectTransform, x, y, size, size);
        }

        private static Text CreateLabel(string name, Transform parent, string content, int size, Color color, TextAnchor anchor)
        {
            var text = SovietUiStyle.CreateText(name, parent, content, size, color, anchor, FontStyle.Bold);
            SovietUiStyle.AddOutline(text);
            return text;
        }

        internal void Update(RaidHudSnapshot snapshot)
        {
            if (snapshot == null)
            {
                Hide();
                return;
            }
            _requested = true;
            UpdateClockAndKills(snapshot);
            UpdateIntel(snapshot.HvtIntel);
            UpdateCase(snapshot);
            UpdateCondition(snapshot.ActiveConditionName);
            UpdateVault(snapshot.Vault);
            UpdateToast(snapshot);
            UpdateTreatment(snapshot);
            UpdateCompass(snapshot);
            UpdateSignal(snapshot);
            UpdateBanner(snapshot);
            UpdatePerimeter(snapshot);
            LayoutBottomRight();
        }

        /// <summary>Stacks the visible cards from the corner up, so a hidden one leaves no gap.</summary>
        private void LayoutBottomRight()
        {
            float y = CornerMargin;
            y = StackCard(_vault.rectTransform, _vaultHeight, y);
            y = StackCard(_intelPaper.rectTransform, NoteHeight, y);
            StackCard((RectTransform)_toast.transform, NoteHeight, y);
        }

        private static float StackCard(RectTransform card, float height, float y)
        {
            if (!card.gameObject.activeSelf)
                return y;
            var pos = card.anchoredPosition;
            if (Mathf.Abs(pos.y - y) > 0.01f || Mathf.Abs(pos.x + CornerMargin) > 0.01f)
                card.anchoredPosition = new Vector2(-CornerMargin, y);
            return y + height + StackGap;
        }

        internal void Hide()
        {
            _requested = false;
            _lastClockSecond = int.MinValue;
            SetActive(_root, false);
        }

        internal void UpdateSiege(SiegeHudSnapshot snapshot)
        {
            if (snapshot == null || !snapshot.Active)
            {
                HideSiege();
                return;
            }
            _siegeRequested = true;

            string attackerId = snapshot.AttackerFactionId ?? string.Empty;
            if (snapshot.Kind != _siegeKind || snapshot.ThreatTier != _siegeTier || attackerId != _siegeAttackerFactionId)
            {
                _siegeKind = snapshot.Kind;
                _siegeTier = snapshot.ThreatTier;
                _siegeAttackerFactionId = attackerId;
                _siegeHeader.text = SiegeText.Kind(_siegeKind, _siegeAttackerFactionId) + "  \u2022  TIER " + _siegeTier;
            }

            int second = Mathf.Max(0, Mathf.CeilToInt(snapshot.RemainingSeconds));
            bool final = second <= SiegeFinalSeconds;
            if (second != _siegeSecond)
            {
                _siegeSecond = second;
                _siegeClock.text = SovietUiStyle.Clock(second);
                _siegeClock.color = final ? SovietUiStyle.BloodBright : SovietUiStyle.Bone;
                _siegeCaption.text = final ? "HOLD ON" : "SURVIVE";
                _siegeCaption.color = final ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            }
            float pulse = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 7f);
            _siegeAccent.color = final ? SovietUiStyle.Alpha(SovietUiStyle.BloodBright, pulse) : SovietUiStyle.BloodBright;

            if (snapshot.WaveIndex != _siegeWaveIndex || snapshot.TotalWaves != _siegeWaveTotal
                || snapshot.ActiveHostiles != _siegeHostiles || snapshot.EnemiesDefeated != _siegeSlain)
            {
                _siegeWaveIndex = snapshot.WaveIndex;
                _siegeWaveTotal = snapshot.TotalWaves;
                _siegeHostiles = snapshot.ActiveHostiles;
                _siegeSlain = snapshot.EnemiesDefeated;
                _siegeWave.text = "WAVE " + _siegeWaveIndex + "/" + _siegeWaveTotal
                    + "  \u2022  ALIVE " + _siegeHostiles + "  \u2022  KILLED " + _siegeSlain;
            }

            if (snapshot.GeneratorOn != _siegeLit || snapshot.RemainingFuelUnits != _siegeFuel)
            {
                _siegeLit = snapshot.GeneratorOn;
                _siegeFuel = snapshot.RemainingFuelUnits;
                bool low = _siegeFuel <= SiegeLowFuel;
                var ink = !_siegeLit ? SovietUiStyle.BloodBright : low ? SovietUiStyle.Ember : SovietUiStyle.MossBright;
                _siegeLights.color = SovietUiStyle.Alpha(!_siegeLit ? SovietUiStyle.Blood : low ? SovietUiStyle.EmberDeep : SovietUiStyle.Moss, 0.90f);
                _siegeLightsRule.color = SovietUiStyle.Alpha(ink, 0.72f);
                _siegeLightsText.text = _siegeLit ? "GENERATOR ON  \u2022  " + _siegeFuel + " FUEL" : "NO POWER";
            }

            bool alarm = snapshot.WarningBannerRemainingSeconds > 0f && !string.IsNullOrEmpty(snapshot.WarningBannerText);
            SetActive(_siegeBanner, alarm);
            if (!alarm)
                return;
            if (_siegeBannerText.text != snapshot.WarningBannerText)
                _siegeBannerText.text = snapshot.WarningBannerText;
            _siegeBannerRule.color = SovietUiStyle.Alpha(SovietUiStyle.BloodBright, pulse);
        }

        internal void HideSiege()
        {
            _siegeRequested = false;
            SetActive(_siege, false);
        }

        internal void SetPrompt(string text)
        {
            _promptValue = text ?? string.Empty;
        }

        internal void Tick(bool blocked)
        {
            SetActive(_root, _requested && !blocked);
            SetActive(_siege, _siegeRequested && !blocked);
            bool showPrompt = !blocked && _promptValue.Length > 0;
            if (showPrompt && !ReferenceEquals(_promptText.text, _promptValue))
                _promptText.text = _promptValue;
            SetActive(_prompt, showPrompt);
            UpdateFactionTags(blocked);
            UpdateActiveSkillsStrip(blocked);
        }

        private void UpdateActiveSkillsStrip(bool blocked)
        {
            var ctrl = PluginServices.ActiveSkills;
            bool show = !blocked && (_requested || _siegeRequested) && ctrl != null && ctrl.HasAnyUnlocked;
            SetActive(_activeSkillsStrip, show);
            if (!show)
                return;

            var slots = ctrl.All;
            float x = 0f;
            for (int i = 0; i < _activeSkillTiles.Length; i++)
            {
                var tile = _activeSkillTiles[i];
                var state = i < slots.Length ? slots[i] : null;
                bool visible = state != null && state.Unlocked;
                SetActive(tile.Root, visible);
                if (!visible)
                    continue;

                SovietUiStyle.TopLeft((RectTransform)tile.Root.transform, x, 0f, 58f, 58f);
                x += 64f;

                if (tile.Icon.sprite == null)
                    tile.Icon.sprite = DarkwoodAssetBridge.GetSkillIcon(state.IconSpriteName);

                bool active = state.ActiveRemaining > 0f;
                bool cooling = !active && state.CooldownRemaining > 0f;
                bool empty = state.UsesLeft <= 0 && !active;

                tile.Icon.color = active ? Color.white : (cooling || empty ? new Color(0.45f, 0.45f, 0.45f, 0.7f) : Color.white);
                tile.Border.color = active ? SovietUiStyle.MossBright : (empty ? SovietUiStyle.BorderDim : cooling ? SovietUiStyle.AshDim : SovietUiStyle.Ember);
                tile.Key.text = state.Hotkey;
                tile.Key.color = active ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
                tile.Charges.text = state.UsesLeft.ToString();
                tile.Charges.color = state.UsesLeft > 0 ? SovietUiStyle.Bone : SovietUiStyle.BloodBright;
                if (active)
                {
                    tile.Timer.text = Mathf.CeilToInt(state.ActiveRemaining) + "s";
                    tile.Timer.color = SovietUiStyle.MossBright;
                }
                else if (cooling)
                {
                    tile.Timer.text = Mathf.CeilToInt(state.CooldownRemaining) + "s";
                    tile.Timer.color = SovietUiStyle.Ash;
                }
                else
                {
                    tile.Timer.text = empty ? "EMPTY" : "READY";
                    tile.Timer.color = empty ? SovietUiStyle.BloodBright : SovietUiStyle.AshDim;
                }
            }
        }

        private void UpdateFactionTags(bool blocked)
        {
            int used = 0;
            if (!blocked && (_requested || _siegeRequested))
            {
                Camera cam = Camera.main;
                if (cam == null && CamMain.Instance != null)
                    cam = CamMain.Instance.GetComponent<Camera>();
                Player player = Player.Instance;
                if (cam != null && player != null)
                {
                    Vector3 playerPos = player.transform.position;
                    Vector2 mouse = Input.mousePosition;
                    EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
                    IReadOnlyList<Character> chars = _siegeRequested
                        ? (PluginServices.SiegeDirector as HideoutSiegeDirector)?.GetActiveHostileCharacters()
                        : encounters?.GetTrackedFactionCharacters();
                    if (chars != null)
                    {
                        for (int i = 0; i < chars.Count && used < _factionTags.Length; i++)
                        {
                            Character ch = chars[i];
                            if (ch == null || !ch.alive || ch.dying || !ch.gameObject.activeInHierarchy)
                                continue;
                            RaidEncounterIdentity id = ch.GetComponent<RaidEncounterIdentity>();
                            if (id == null || (string.IsNullOrEmpty(id.FactionId) && !id.IsOutsider))
                                continue;
                            var descriptor = FactionStandingPolicy.Find(id.FactionId);
                            if (descriptor == null && !id.IsOutsider)
                                continue;
                            Vector3 worldPos = ch.transform.position;
                            float dist = RaidWorldUtil.FlatDistance(playerPos, worldPos);
                            if (dist > FactionTagHoverWorldRange)
                                continue;
                            Vector3 screen = cam.WorldToScreenPoint(worldPos + Vector3.forward * FactionTagHeightOffset);
                            if (screen.z <= 0f)
                                continue;
                            bool hovered = Vector2.Distance(new Vector2(screen.x, screen.y), mouse) <= FactionTagHoverPixels;
                            if (!hovered && dist > FactionTagProximityRange)
                                continue;
                            if (Physics.Linecast(playerPos, worldPos, WallLayerMask))
                                continue;
                            Vector2 local;
                            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_tagLayer, new Vector2(screen.x, screen.y), null, out local))
                                continue;

                            FactionStance stance = _siegeRequested
                                ? FactionStance.Hostile
                                : (encounters != null ? encounters.GetLiveStance(id) : FactionStance.Neutral);
                            bool isTerritorial = id.Origin == EncounterOrigin.PoiDefender
                                || id.Origin == EncounterOrigin.FieldCacheGuard
                                || id.Origin == EncounterOrigin.TransmissionGuard
                                || id.Origin == EncounterOrigin.LandmarkEncounter;
                            bool warning = !_siegeRequested && descriptor != null && stance == FactionStance.Neutral && isTerritorial
                                && encounters != null && encounters.IsFactionWarningPlayer(descriptor.FactionId);
                            string labelText = (id.Person != null ? id.Person.Name + " \u00b7 " : string.Empty)
                                + (descriptor != null ? descriptor.ShortName : "OUTSIDER") + " \u00b7 "
                                + (warning ? "BACK OFF" : id.Wounded ? "WOUNDED" : FactionStandingPolicy.FormatStanceLabel(stance));
                            if (hovered && id.Person != null && id.Person.Traits.Count > 0)
                                labelText += " \u00b7 " + string.Join(", ", id.Person.Traits.ToArray());
                            FactionTag tag = _factionTags[used++];
                            SetActive(tag.Root, true);
                            tag.Accent.color = FactionCombatAdapter.GetFactionAccentColor(id.FactionId);
                            tag.Label.color = warning ? SovietUiStyle.Ember
                                : stance == FactionStance.Hostile ? SovietUiStyle.BloodBright
                                : stance == FactionStance.Friendly ? SovietUiStyle.MossBright : SovietUiStyle.Bone;
                            if (tag.Label.text != labelText)
                            {
                                tag.Label.text = labelText;
                                tag.Rect.sizeDelta = new Vector2(Mathf.Max(110f, tag.Label.preferredWidth + 20f), 22f);
                            }
                            tag.Rect.anchoredPosition = local;
                        }
                    }
                }
            }

            for (int i = used; i < _factionTags.Length; i++)
                SetActive(_factionTags[i].Root, false);
        }

        private void UpdateClockAndKills(RaidHudSnapshot snapshot)
        {
            bool night = snapshot.LightPhase == LightPhase.Night || snapshot.RemainingDaylightSeconds <= 0f;
            int second = night ? Mathf.FloorToInt(snapshot.ElapsedNightSeconds) : Mathf.CeilToInt(snapshot.RemainingDaylightSeconds);
            var phase = night ? LightPhase.Night : snapshot.LightPhase;
            if (second == _lastClockSecond && phase == _lastPhase && snapshot.SessionKills == _lastKills)
                return;
            _lastClockSecond = second;
            _lastPhase = phase;
            _lastKills = snapshot.SessionKills;

            var raid = PluginServices.Coordinator != null ? PluginServices.Coordinator.ActiveRaid : null;
            float amberAt = raid != null ? raid.AmberWarningSeconds : 150f;
            Color color = night ? SovietUiStyle.BloodBright : second <= amberAt ? SovietUiStyle.Ember : SovietUiStyle.Bone;
            _clock.color = color;
            _clockAccent.color = night ? SovietUiStyle.BloodBright : second <= amberAt ? SovietUiStyle.Ember : SovietUiStyle.Rgb(0x34, 0x34, 0x36);
            _clock.fontSize = night ? 18 : 24;
            _clock.text = night ? "NIGHTFALL +" + SovietUiStyle.Clock(second) : SovietUiStyle.Clock(second);
            _clockSub.color = night ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
            _clockSub.text = (night ? "GET OUT" : "DAYLIGHT") + "  \u2022  " + _lastKills + " KILLS";
        }

        private void UpdateIntel(HvtIntelState intel)
        {
            bool visible = intel != null && (intel.Active || intel.Defeated) && !string.IsNullOrEmpty(intel.BossName);
            SetActive(_intel, visible);
            if (!visible)
                return;
            bool defeated = intel.Defeated;
            string text = "HVT: " + intel.BossName;
            if (defeated)
            {
                text += " \u2014 DEFEATED";
            }
            else
            {
                if (!string.IsNullOrEmpty(intel.CardinalHint))
                    text += " \u2014 ~" + intel.CardinalHint;
                if (!string.IsNullOrEmpty(intel.ApproximateArea))
                    text += " (" + intel.ApproximateArea + ")";
            }
            if (_intelText.text != text)
                _intelText.text = text;
            Color accent = defeated ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
            _intelText.color = accent;
            _intelAccent.color = accent;
        }

        private void UpdateCase(RaidHudSnapshot snapshot)
        {
            SetActive(_case, snapshot.SecurePouchCapacity > 0);
            bool pad = UiInput.ControllerMode;
            if (snapshot.SecurePouchUsedSlots == _lastCaseUsed && snapshot.SecurePouchCapacity == _lastCaseCapacity && pad == _lastCasePad)
                return;
            _lastCaseUsed = snapshot.SecurePouchUsedSlots;
            _lastCaseCapacity = snapshot.SecurePouchCapacity;
            _lastCasePad = pad;
            _caseText.text = "CASE " + _lastCaseUsed + "/" + _lastCaseCapacity + " [" + (pad ? RaidPresentationController.SecureCasePadLabel : "V") + "]";
        }

        private void UpdateCondition(string name)
        {
            bool visible = ConditionText.IsSpecial(name);
            SetActive(_condition, visible);
            if (visible && _conditionText.text != name)
                _conditionText.text = name;
        }

        private void UpdateVault(VaultHudState vault)
        {
            SetActive(_vault.gameObject, vault != null);
            if (vault == null)
                return;
            string name = string.IsNullOrEmpty(vault.DisplayName) ? "VAULT" : vault.DisplayName;
            bool unlocking = false;
            var color = SovietUiStyle.Ember;
            string text;
            switch (vault.Present ? vault.State : VaultLifecycleState.NotPresent)
            {
                case VaultLifecycleState.Locked:
                    text = name + (string.IsNullOrEmpty(vault.CardinalHint) ? string.Empty : " \u2014 " + vault.CardinalHint)
                        + (vault.KeyInSecurePouch ? " (IN POUCH)" : vault.PlayerHasKey ? " (KEY READY)" : " (KEY REQUIRED)");
                    if (!vault.KeyInSecurePouch && !vault.PlayerHasKey)
                        color = SovietUiStyle.Ash;
                    break;
                case VaultLifecycleState.Unlocking:
                    unlocking = true;
                    text = name + " \u2014 UNLOCKING " + Mathf.Max(0f, vault.UnlockRemainingSeconds).ToString("0.0") + "s";
                    SovietUiStyle.SetProgress(_vaultBar, vault.UnlockProgress01);
                    break;
                case VaultLifecycleState.PaidPendingMaterialization:
                    text = name + " \u2014 KEY ACCEPTED, OPENING";
                    break;
                case VaultLifecycleState.Unlocked:
                    text = name + " \u2014 UNLOCKED";
                    color = SovietUiStyle.MossBright;
                    break;
                default:
                    text = "NO VAULT SIGNAL";
                    color = SovietUiStyle.Ash;
                    break;
            }
            if (_vaultText.text != text)
                _vaultText.text = text;
            _vaultText.color = color;
            _vaultAccent.color = color;
            SetActive(_vaultBar.gameObject, unlocking);
            _vaultHeight = unlocking ? VaultUnlockingHeight : NoteHeight;
            _vault.rectTransform.sizeDelta = new Vector2(NoteWidth, _vaultHeight);
        }

        private void UpdateToast(RaidHudSnapshot snapshot)
        {
            bool visible = snapshot.ContractToastRemainingSeconds > 0f && !string.IsNullOrEmpty(snapshot.ContractToastText);
            SetActive(_toast, visible);
            if (!visible)
                return;
            if (_toastText.text != snapshot.ContractToastText)
                _toastText.text = snapshot.ContractToastText;
            _toastFade.alpha = Mathf.Clamp01(snapshot.ContractToastRemainingSeconds * 2f);
        }

        private void UpdateTreatment(RaidHudSnapshot snapshot)
        {
            bool used = snapshot.EmergencyTreatmentTriggered;
            bool visible = used || snapshot.EmergencyTreatmentReady;
            SetActive(_treatment, visible);
            if (!visible)
                return;
            string text = used ? "MED USED" : "MED READY";
            if (_treatmentText.text != text)
                _treatmentText.text = text;
            _treatmentText.color = used ? SovietUiStyle.Ash : SovietUiStyle.MossBright;
            _treatmentRule.color = SovietUiStyle.Alpha(used ? SovietUiStyle.BorderMid : SovietUiStyle.MossBright, used ? 0.6f : 0.7f);
        }

        private void AddCardinal(string label, float bearing)
        {
            var text = CreateLabel("Cardinal" + label, _compass, label, 12, SovietUiStyle.Ash, TextAnchor.UpperCenter);
            PlaceOnCompass(text.rectTransform, bearing, -2f, 20f, 15f);
        }

        private static void PlaceOnCompass(RectTransform rect, float bearing, float y, float width, float height)
        {
            SovietUiStyle.Anchor(rect, new Vector2(0.5f, 1f), new Vector2(CompassX(bearing), y), new Vector2(width, height));
        }

        private static float CompassX(float bearing)
        {
            return bearing / CompassRange * (CompassWidth * 0.5f - 30f);
        }

        private void UpdateCompass(RaidHudSnapshot snapshot)
        {
            int used = 0;
            if (snapshot.Extracts != null)
            {
                for (int i = 0; i < snapshot.Extracts.Count; i++)
                {
                    var point = snapshot.Extracts[i];
                    if (point == null)
                        continue;
                    var color = point.IsActiveSignal || point.PlayerInsideZone ? SovietUiStyle.Ember : SovietUiStyle.Bone;
                    SetMarker(used++, MarkerName(point), point.BearingDegrees, point.DistanceFromPlayer, color);
                }
            }
            for (int i = 0; snapshot.Transmissions != null && i < snapshot.Transmissions.Count; i++)
            {
                var transmission = snapshot.Transmissions[i];
                if (transmission == null || !transmission.Triggered || transmission.Looted)
                    continue;
                string name = snapshot.Transmissions.Count == 1 ? "SIGNAL" : i == 0 ? "SIGNAL A" : "SIGNAL B";
                if (!string.IsNullOrEmpty(transmission.TakenBy))
                    name += " (LOOTED)";
                SetMarker(used++, name, transmission.BearingDegrees, transmission.DistanceFromPlayer, SovietUiStyle.BloodBright);
            }
            for (int i = used; i < _markers.Count; i++)
            {
                SetActive(_markers[i].Root, false);
                SetActive(_markers[i].Tick.gameObject, false);
            }
            LayOutMarkers(used);
        }

        private static string MarkerName(ExtractionPointInfo point)
        {
            if (point.Kind == ExtractionPointKind.ConditionalShortcut)
                return "EVAC";
            string name = point.DisplayName ?? string.Empty;
            if (name.StartsWith("NORTH", System.StringComparison.Ordinal))
                return "N-EXT";
            if (name.StartsWith("EAST", System.StringComparison.Ordinal))
                return "E-EXT";
            if (name.StartsWith("SOUTH", System.StringComparison.Ordinal))
                return "S-EXT";
            return name.StartsWith("WEST", System.StringComparison.Ordinal) ? "W-EXT" : "EXT";
        }

        private void LayOutMarkers(int count)
        {
            _markerOrder.Clear();
            for (int i = 0; i < count; i++)
                _markerOrder.Add(_markers[i]);
            _markerOrder.Sort((a, b) => a.BearingX.CompareTo(b.BearingX));

            const float edge = CompassWidth * 0.5f - 6f;
            float upperEnd = -edge;
            float lowerEnd = -edge;
            for (int i = 0; i < count; i++)
            {
                var marker = _markerOrder[i];
                float half = marker.Width * 0.5f;
                bool alone = (i == 0 || !Crowds(_markerOrder[i - 1], marker)) && (i == count - 1 || !Crowds(marker, _markerOrder[i + 1]));
                if (alone)
                    marker.Row = 0;
                float upper = Mathf.Max(marker.BearingX, upperEnd + half);
                float lower = Mathf.Max(marker.BearingX, lowerEnd + half);
                if (marker.Row == 0 ? upper > lower + 8f : lower > upper + 8f)
                    marker.Row = 1 - marker.Row;
                marker.X = marker.Row == 0 ? upper : lower;
                if (marker.Row == 0)
                    upperEnd = marker.X + half + MarkerGap;
                else
                    lowerEnd = marker.X + half + MarkerGap;
            }

            upperEnd = edge;
            lowerEnd = edge;
            for (int i = count - 1; i >= 0; i--)
            {
                var marker = _markerOrder[i];
                float half = marker.Width * 0.5f;
                marker.X = Mathf.Min(marker.X, (marker.Row == 0 ? upperEnd : lowerEnd) - half);
                if (marker.Row == 0)
                    upperEnd = marker.X - half - MarkerGap;
                else
                    lowerEnd = marker.X - half - MarkerGap;
                SovietUiStyle.Anchor(marker.Rect, new Vector2(0.5f, 1f),
                    new Vector2(marker.X, MarkerTop - marker.Row * MarkerRowHeight), new Vector2(marker.Width, MarkerRowHeight));
            }
        }

        private static bool Crowds(Marker left, Marker right)
        {
            return right.BearingX - left.BearingX < (left.Width + right.Width) * 0.5f + MarkerGap * 2f;
        }

        private void SetMarker(int index, string name, float bearing, float distance, Color color)
        {
            while (_markers.Count <= index)
            {
                var label = CreateLabel("Marker", _compass, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                var tick = SovietUiStyle.CreatePanel("MarkerTick", _compass, SovietUiStyle.Bone, false);
                _markers.Add(new Marker { Root = label.gameObject, Rect = label.rectTransform, Label = label, Tick = tick });
            }

            var marker = _markers[index];
            SetActive(marker.Root, true);
            bearing = Mathf.Repeat(bearing + 180f, 360f) - 180f;
            marker.BearingX = CompassX(bearing);
            SetActive(marker.Tick.gameObject, true);
            PlaceOnCompass(marker.Tick.rectTransform, bearing, -14f, 2f, 4f);
            marker.Tick.color = color;
            marker.Label.color = color;
            int metres = Mathf.RoundToInt(distance / UnitsPerMetre);
            if (metres == marker.LastMetres && name == marker.LastName)
                return;
            marker.LastMetres = metres;
            marker.LastName = name;
            marker.Label.text = name + " " + Direction(bearing) + " " + metres + "m";
            marker.Width = marker.Label.preferredWidth;
        }

        private static string Direction(float bearing)
        {
            string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            return names[Mathf.RoundToInt(Mathf.Repeat(bearing, 360f) / 45f) % 8];
        }

        private void UpdateSignal(RaidHudSnapshot snapshot)
        {
            bool active = snapshot.ExtractionPhase == ExtractionPhase.Signalling;
            SetActive(_signal, active);
            if (!active)
                return;
            SovietUiStyle.SetProgress(_signalBar, snapshot.ExtractionProgress01);
            _signalText.text = IsShortcutSignal(snapshot)
                ? ShortcutSignalName() + " \u2014 " + Mathf.CeilToInt(Mathf.Max(0f, snapshot.ExtractionRemainingSeconds)) + "s \u2014 LOUD"
                : "RADIO \u2014 HOLD POSITION " + snapshot.ExtractionRemainingSeconds.ToString("0.0") + "s";
            float pulse = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 7f);
            _signalRule.color = SovietUiStyle.Alpha(SovietUiStyle.BloodBright, pulse);
        }

        private static string ShortcutSignalName()
        {
            return string.Equals(PluginServices.Extracts?.ActiveShortcutItem, "gasoline", System.StringComparison.OrdinalIgnoreCase)
                ? "GASOLINE FIRE"
                : "FLARE BEACON";
        }

        private static bool IsShortcutSignal(RaidHudSnapshot snapshot)
        {
            if (snapshot.Extracts != null)
            {
                foreach (var point in snapshot.Extracts)
                {
                    if (point != null && point.IsActiveSignal)
                        return point.Kind == ExtractionPointKind.ConditionalShortcut;
                }
            }
            return PluginServices.Extracts != null && PluginServices.Extracts.ActivePointKind == ExtractionPointKind.ConditionalShortcut;
        }

        /// <summary>
        /// Matches the daylight warnings of RaidCoordinator.UpdateDaylightBanner. Not a loose word search: other banners
        /// carry vault and target names, which may well contain "NIGHT" or "DARK".
        /// </summary>
        private static bool IsDaylightWarning(string message)
        {
            return message == "GETTING DARK"
                || message == "DUSK APPROACHING"
                || message == "ALMOST DARK"
                || message.StartsWith("NIGHTFALL", System.StringComparison.Ordinal);
        }

        private void UpdateBanner(RaidHudSnapshot snapshot)
        {
            string message = null;
            string title = WatchTitle;
            string intercept = snapshot.Transmissions?.Find(t => t != null && t.Triggered && t.BannerRemainingSeconds > 0f)?.Message;
            bool warning = snapshot.WarningBannerRemainingSeconds > 0f
                && !string.IsNullOrEmpty(snapshot.WarningBannerText)
                && snapshot.WarningBannerText != intercept;
            if (warning)
            {
                message = snapshot.WarningBannerText;
                if (IsDaylightWarning(message))
                    title = snapshot.LightPhase == LightPhase.Night ? DaylightTitle : DuskTitle;
            }
            else if (!string.IsNullOrEmpty(intercept))
            {
                message = intercept;
                title = InterceptTitle;
            }

            bool active = !string.IsNullOrEmpty(message);
            SetActive(_banner, active);
            if (!active)
                return;
            if (_bannerTitle.text != title)
                _bannerTitle.text = title;
            if (_bannerText.text != message)
                _bannerText.text = message;
            float crackle = Mathf.PerlinNoise(Time.unscaledTime * 14f, 0.3f);
            _bannerText.color = SovietUiStyle.Alpha(SovietUiStyle.Bone, crackle < 0.28f ? 0.62f : 1f);
            _bannerPaper.color = SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.78f + crackle * 0.12f);
        }

        private void UpdatePerimeter(RaidHudSnapshot snapshot)
        {
            bool grace = snapshot.SectorOccupancy == SectorOccupancy.BoundaryGrace;
            bool outside = snapshot.SectorOccupancy == SectorOccupancy.Outside;
            bool damage = snapshot.BoundaryDamageActive;
            SetActive(_warning, damage || grace || outside);
            if (damage)
                _warningText.text = "OUTSIDE AREA \u2014 TURN BACK";
            else if (grace)
                _warningText.text = "LEAVING AREA \u2014 TURN BACK (" + Mathf.Max(0f, snapshot.BoundaryGraceRemainingSeconds).ToString("0.0") + "s)";
            else if (outside)
                _warningText.text = "EDGE OF AREA \u2014 STEP BACK IN";
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
                go.SetActive(active);
        }
    }
}
