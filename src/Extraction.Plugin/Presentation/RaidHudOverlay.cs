using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>In-raid readouts. Lives on a canvas without a raycaster, so it can never eat a click.</summary>
    internal sealed class RaidHudOverlay
    {
        // Darkwood characters are roughly 40 world units across, so 20 units read as one metre.
        private const float UnitsPerMetre = 20f;
        private const float CompassWidth = 620f;
        private const float CompassRange = 180f;
        private const float CompassHeight = 70f;
        private const float MarkerTop = -24f;
        private const float MarkerRowHeight = 21f;
        private const float MarkerGap = 10f;
        private const float NoteWidth = 430f;
        private const float NoteHeight = 48f;
        private const float VaultUnlockingHeight = 78f;
        private const float CornerMargin = 24f;
        private const float StackGap = 6f;
        private const float SiegeWidth = 430f;
        private const float SiegeHeight = 172f;
        private const int SiegeFinalSeconds = 20;
        private const int SiegeLowFuel = 15;
        private const string InterceptTitle = "RADIO SIGNAL";
        private const string DaylightTitle = "NIGHTFALL";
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

        private readonly GameObject _root;
        private readonly Text _clock;
        private readonly Text _clockCaption;
        private readonly Text _kills;
        private readonly Image _clockRule;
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
        private readonly Image _intelRule;
        private readonly Text _intelText;
        private readonly GameObject _intelStamp;
        private readonly GameObject _case;
        private readonly Text _caseText;
        private readonly Image _vault;
        private readonly Image _vaultRule;
        private readonly Text _vaultText;
        private readonly RectTransform _vaultBar;
        private float _vaultHeight = NoteHeight;
        private readonly GameObject _treatment;
        private readonly Image _treatmentRule;
        private readonly Text _treatmentText;
        private readonly GameObject _toast;
        private readonly CanvasGroup _toastFade;
        private readonly Text _toastText;
        private readonly GameObject _prompt;
        private readonly Text _promptText;

        private readonly GameObject _siege;
        private readonly Text _siegeHeader;
        private readonly Image _siegeRule;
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

            var watch = CreateCard("Watch", root, SovietUiStyle.SurfaceCard, 0.86f);
            SovietUiStyle.Anchor(watch.rectTransform, top, new Vector2(0f, -14f), new Vector2(270f, 88f));
            _clockRule = SovietUiStyle.CreateFrame("Rule", watch.transform, SovietUiStyle.Bone);
            _clock = SovietUiStyle.CreateHeading("Clock", watch.transform, "--:--", 34, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            _clock.horizontalOverflow = HorizontalWrapMode.Overflow;
            SovietUiStyle.Stretch(_clock.rectTransform, 4f, 3f, 4f, 45f);
            _clockCaption = CreateLabel("Caption", watch.transform, "DAYLIGHT", 13, SovietUiStyle.Ash, TextAnchor.LowerCenter);
            SovietUiStyle.Stretch(_clockCaption.rectTransform, 4f, 40f, 4f, 27f);
            _kills = CreateLabel("Kills", watch.transform, "KILLS: 0", 15, SovietUiStyle.Bone, TextAnchor.LowerCenter);
            SovietUiStyle.Stretch(_kills.rectTransform, 4f, 62f, 4f, 6f);

            // Starts 10 units right of the watch and has room for the longer gamepad label.
            var secure = CreateCard("SecureCase", root, SovietUiStyle.SurfaceCard, 0.82f);
            SovietUiStyle.Anchor(secure.rectTransform, top, new Vector2(247f, -14f), new Vector2(204f, 34f));
            SovietUiStyle.CreateFrame("Rule", secure.transform, SovietUiStyle.BorderMid);
            _case = secure.gameObject;
            _caseText = CreateLabel("Text", secure.transform, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_caseText.rectTransform, 8f, 2f, 8f, 2f);
            SovietUiStyle.FitText(_caseText, 11);

            var compass = CreateCard("Compass", root, SovietUiStyle.SurfaceDeep, 0.68f);
            _compass = SovietUiStyle.Anchor(compass.rectTransform, top, new Vector2(0f, -108f), new Vector2(CompassWidth, CompassHeight));
            SovietUiStyle.CreateFrame("Rule", compass.transform, SovietUiStyle.BorderDim);
            AddCardinal("W", -90f);
            AddCardinal("N", 0f);
            AddCardinal("E", 90f);
            AddCardinal("S", -180f);
            AddCardinal("S", 180f);

            var signal = CreateCard("Signal", root, SovietUiStyle.SurfaceCard, 0.9f);
            SovietUiStyle.Anchor(signal.rectTransform, bottom, new Vector2(0f, 250f), new Vector2(560f, 92f));
            _signal = signal.gameObject;
            _signalRule = SovietUiStyle.CreateFrame("Rule", signal.transform, SovietUiStyle.BloodBright);
            // Display type has figures of equal width, so a running countdown does not wobble.
            _signalText = SovietUiStyle.CreateHeading("Text", signal.transform, string.Empty, 21, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_signalText.rectTransform, 10f, 9f, 10f, 48f);
            SovietUiStyle.FitText(_signalText, 13);
            _signalBar = SovietUiStyle.CreateProgressBar("Bar", signal.transform, SovietUiStyle.SurfaceDeep, SovietUiStyle.BloodBright);
            SovietUiStyle.Anchor(_signalBar, bottom, new Vector2(0f, 14f), new Vector2(520f, 30f));

            _bannerPaper = CreateCard("Transmission", root, SovietUiStyle.SurfaceCard, 0.88f);
            SovietUiStyle.Anchor(_bannerPaper.rectTransform, new Vector2(0f, 1f), new Vector2(26f, -26f), new Vector2(520f, 128f));
            _banner = _bannerPaper.gameObject;
            SovietUiStyle.CreateFrame("Rule", _bannerPaper.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.7f));
            _bannerTitle = SovietUiStyle.CreateHeading("Title", _bannerPaper.transform, WatchTitle, 16, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_bannerTitle.rectTransform, 14f, 9f, 490f, 24f);
            SovietUiStyle.FitText(_bannerTitle, 11);
            _bannerText = CreateLabel("Text", _bannerPaper.transform, string.Empty, 18, SovietUiStyle.Bone, TextAnchor.UpperLeft);
            _bannerText.fontStyle = FontStyle.Normal;
            SovietUiStyle.Stretch(_bannerText.rectTransform, 14f, 36f, 14f, 8f);
            SovietUiStyle.FitText(_bannerText, 12);

            var warning = CreateCard("Perimeter", root, SovietUiStyle.Blood, 0.94f);
            SovietUiStyle.Anchor(warning.rectTransform, bottom, new Vector2(0f, 186f), new Vector2(640f, 48f));
            SovietUiStyle.CreateFrame("Rule", warning.transform, SovietUiStyle.BloodBright);
            _warning = warning.gameObject;
            _warningText = SovietUiStyle.CreateHeading("Text", warning.transform, string.Empty, 21, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_warningText.rectTransform, 10f, 4f, 10f, 4f);
            SovietUiStyle.FitText(_warningText, 13);

            // Everything below stacks up from the bottom right, see LayoutBottomRight. The top right belongs to Darkwood's own
            // "Location Discovered" and "Journal Updated" notices and has to stay empty.
            var corner = new Vector2(1f, 0f);
            _vault = CreateCard("VaultIntel", root, SovietUiStyle.SurfaceCard, 0.84f);
            SovietUiStyle.Anchor(_vault.rectTransform, corner, new Vector2(-CornerMargin, CornerMargin), new Vector2(NoteWidth, NoteHeight));
            _vaultRule = SovietUiStyle.CreateFrame("Rule", _vault.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.6f));
            _vaultText = CreateLabel("Text", _vault.transform, string.Empty, 16, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_vaultText.rectTransform, 12f, 3f, NoteWidth - 24f, NoteHeight - 6f);
            SovietUiStyle.FitText(_vaultText, 11);
            _vaultBar = SovietUiStyle.CreateProgressBar("Bar", _vault.transform, SovietUiStyle.SurfaceDeep, SovietUiStyle.Ember);
            SovietUiStyle.TopLeft(_vaultBar, 12f, 46f, NoteWidth - 24f, 22f);

            _intelPaper = CreateCard("HvtIntel", root, SovietUiStyle.SurfaceCard, 0.84f);
            SovietUiStyle.Anchor(_intelPaper.rectTransform, corner, new Vector2(-CornerMargin, CornerMargin), new Vector2(NoteWidth, NoteHeight));
            _intel = _intelPaper.gameObject;
            _intelRule = SovietUiStyle.CreateFrame("Rule", _intelPaper.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.6f));
            _intelText = CreateLabel("Text", _intelPaper.transform, string.Empty, 16, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_intelText.rectTransform, 12f, 3f, 12f, 3f);
            SovietUiStyle.FitText(_intelText, 11);
            var defeated = SovietUiStyle.CreateStamp("Defeated", _intelPaper.transform, "DEFEATED", 17, SovietUiStyle.Bone, new Vector2(122f, 34f), -3f);
            _intelStamp = defeated.transform.parent.gameObject;
            SovietUiStyle.Anchor((RectTransform)_intelStamp.transform, new Vector2(1f, 0.5f), new Vector2(-12f, 0f), new Vector2(122f, 34f));

            var toast = CreateCard("ContractToast", root, SovietUiStyle.Moss, 0.94f);
            SovietUiStyle.Anchor(toast.rectTransform, corner, new Vector2(-CornerMargin, CornerMargin), new Vector2(NoteWidth, NoteHeight));
            _toast = toast.gameObject;
            _toastFade = _toast.AddComponent<CanvasGroup>();
            _toastFade.interactable = false;
            _toastFade.blocksRaycasts = false;
            SovietUiStyle.CreateFrame("Rule", toast.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.7f));
            _toastText = CreateLabel("Text", toast.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_toastText.rectTransform, 12f, 3f, 12f, 3f);
            SovietUiStyle.FitText(_toastText, 11);

            // Bottom left, raised to leave the corner itself to the game.
            var treatment = CreateCard("EmergencyTreatment", root, SovietUiStyle.SurfaceCard, 0.84f);
            SovietUiStyle.Anchor(treatment.rectTransform, Vector2.zero, new Vector2(24f, 170f), new Vector2(150f, 34f));
            _treatment = treatment.gameObject;
            _treatmentRule = SovietUiStyle.CreateFrame("Rule", treatment.transform, SovietUiStyle.MossBright);
            _treatmentText = CreateLabel("Text", treatment.transform, string.Empty, 16, SovietUiStyle.MossBright, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_treatmentText.rectTransform, 8f, 2f, 8f, 2f);
            SovietUiStyle.FitText(_treatmentText, 11);
            _treatment.SetActive(false);

            // A siege has its own root. It takes the top left, where a raid shows its transmissions, and the band below
            // the raid's watch; like everything else it stays out of the top right.
            var siege = SovietUiStyle.NewRect("SiegeHud", parent);
            SovietUiStyle.Stretch(siege, 0f, 0f, 0f, 0f);
            _siege = siege.gameObject;
            var plate = CreateCard("Plate", siege, SovietUiStyle.SurfaceCard, 0.88f);
            SovietUiStyle.Anchor(plate.rectTransform, new Vector2(0f, 1f), new Vector2(26f, -26f), new Vector2(SiegeWidth, SiegeHeight));
            _siegeRule = SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.Ember);
            _siegeHeader = SovietUiStyle.CreateHeading("Header", plate.transform, string.Empty, 20, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeHeader.rectTransform, 14f, 8f, SiegeWidth - 28f, 28f);
            SovietUiStyle.FitText(_siegeHeader, 13);
            SovietUiStyle.CreateDivider(plate.transform, 14f, 38f, SiegeWidth - 28f, 1f, SovietUiStyle.BorderMid);
            _siegeClock = SovietUiStyle.CreateHeading("Clock", plate.transform, "--:--", 48, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            _siegeClock.horizontalOverflow = HorizontalWrapMode.Overflow;
            SovietUiStyle.TopLeft(_siegeClock.rectTransform, 14f, 42f, 170f, 56f);
            _siegeCaption = CreateLabel("Caption", plate.transform, "SURVIVE", 17, SovietUiStyle.Ash, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeCaption.rectTransform, 200f, 42f, SiegeWidth - 214f, 56f);
            _siegeWave = CreateLabel("Wave", plate.transform, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_siegeWave.rectTransform, 14f, 102f, SiegeWidth - 28f, 24f);
            SovietUiStyle.FitText(_siegeWave, 11);
            _siegeLights = CreateCard("Lights", plate.transform, SovietUiStyle.Moss, 0.92f);
            SovietUiStyle.TopLeft(_siegeLights.rectTransform, 14f, 130f, SiegeWidth - 28f, 30f);
            _siegeLightsRule = SovietUiStyle.CreateFrame("Rule", _siegeLights.transform, SovietUiStyle.MossBright);
            _siegeLightsText = CreateLabel("Text", _siegeLights.transform, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_siegeLightsText.rectTransform, 8f, 2f, 8f, 2f);
            SovietUiStyle.FitText(_siegeLightsText, 11);

            var alarm = CreateCard("Alarm", siege, SovietUiStyle.Blood, 0.94f);
            SovietUiStyle.Anchor(alarm.rectTransform, top, new Vector2(0f, -124f), new Vector2(640f, 56f));
            _siegeBanner = alarm.gameObject;
            _siegeBannerRule = SovietUiStyle.CreateFrame("Rule", alarm.transform, SovietUiStyle.BloodBright);
            _siegeBannerText = SovietUiStyle.CreateHeading("Text", alarm.transform, string.Empty, 23, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_siegeBannerText.rectTransform, 12f, 4f, 12f, 4f);
            SovietUiStyle.FitText(_siegeBannerText, 13);
            _siegeBanner.SetActive(false);
            _siege.SetActive(false);

            // The hideout uses the same prompt, so the pill sits outside the raid root.
            var prompt = CreateCard("Prompt", parent, SovietUiStyle.SurfaceInset, 0.94f);
            SovietUiStyle.Anchor(prompt.rectTransform, bottom, new Vector2(0f, 128f), new Vector2(460f, 42f));
            SovietUiStyle.CreateFrame("Rule", prompt.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.75f));
            _prompt = prompt.gameObject;
            _promptText = CreateLabel("Text", prompt.transform, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_promptText.rectTransform, 12f, 3f, 12f, 3f);
            SovietUiStyle.FitText(_promptText, 12);

            _root.SetActive(false);
            _prompt.SetActive(false);
        }

        /// <summary>Textured, see-through plate behind a readout.</summary>
        private static Image CreateCard(string name, Transform parent, Color color, float alpha)
        {
            var card = SovietUiStyle.CreatePanel(name, parent, SovietUiStyle.Alpha(color, alpha), false);
            card.sprite = SovietUiStyle.PaperSprite;
            return card;
        }

        /// <summary>Bold body text with a shadow, legible over whatever the plate lets through.</summary>
        private static Text CreateLabel(string name, Transform parent, string content, int size, Color color, TextAnchor anchor)
        {
            var text = SovietUiStyle.CreateText(name, parent, content, size, color, anchor, FontStyle.Bold);
            SovietUiStyle.AddShadow(text);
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
            UpdateClock(snapshot);
            UpdateKills(snapshot);
            UpdateIntel(snapshot.HvtIntel);
            UpdateCase(snapshot);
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

        /// <summary>Returns where the next card goes.</summary>
        private static float StackCard(RectTransform card, float height, float y)
        {
            if (!card.gameObject.activeSelf)
                return y;
            var pos = card.anchoredPosition;
            // Writing an unchanged position would still rebuild the canvas.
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

            if (snapshot.Kind != _siegeKind || snapshot.ThreatTier != _siegeTier)
            {
                _siegeKind = snapshot.Kind;
                _siegeTier = snapshot.ThreatTier;
                _siegeHeader.text = SiegeText.Kind(_siegeKind) + "  \u2022  TIER " + _siegeTier;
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
            _siegeRule.color = final ? SovietUiStyle.Alpha(SovietUiStyle.BloodBright, pulse) : SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.7f);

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
                _siegeLights.color = SovietUiStyle.Alpha(!_siegeLit ? SovietUiStyle.Blood : low ? SovietUiStyle.EmberDeep : SovietUiStyle.Moss, 0.92f);
                _siegeLightsRule.color = SovietUiStyle.Alpha(ink, 0.8f);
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

        /// <summary>Applied once a frame, after native select/deselect pairs have settled.</summary>
        internal void Tick(bool blocked)
        {
            SetActive(_root, _requested && !blocked);
            SetActive(_siege, _siegeRequested && !blocked);
            bool showPrompt = !blocked && _promptValue.Length > 0;
            if (showPrompt && !ReferenceEquals(_promptText.text, _promptValue))
                _promptText.text = _promptValue;
            SetActive(_prompt, showPrompt);
        }

        private void UpdateClock(RaidHudSnapshot snapshot)
        {
            bool night = snapshot.LightPhase == LightPhase.Night || snapshot.RemainingDaylightSeconds <= 0f;
            int second = night ? Mathf.FloorToInt(snapshot.ElapsedNightSeconds) : Mathf.CeilToInt(snapshot.RemainingDaylightSeconds);
            var phase = night ? LightPhase.Night : snapshot.LightPhase;
            if (second == _lastClockSecond && phase == _lastPhase)
                return;
            _lastClockSecond = second;
            _lastPhase = phase;

            var raid = PluginServices.Coordinator != null ? PluginServices.Coordinator.ActiveRaid : null;
            float amberAt = raid != null ? raid.AmberWarningSeconds : 150f;
            Color color = night ? SovietUiStyle.BloodBright : second <= amberAt ? SovietUiStyle.Ember : SovietUiStyle.Bone;
            _clock.color = color;
            _clockRule.color = SovietUiStyle.Alpha(color, 0.8f);
            _clockCaption.color = color;
            _clock.fontSize = night ? 22 : 34;
            _clock.text = night ? "NIGHTFALL +" + SovietUiStyle.Clock(second) : SovietUiStyle.Clock(second);
            _clockCaption.text = night ? "GET OUT" : "DAYLIGHT REMAINING";
        }

        private void UpdateKills(RaidHudSnapshot snapshot)
        {
            if (snapshot.SessionKills == _lastKills)
                return;
            _lastKills = snapshot.SessionKills;
            _kills.text = "KILLS: " + _lastKills;
        }

        private void UpdateIntel(HvtIntelState intel)
        {
            bool visible = intel != null && (intel.Active || intel.Defeated) && !string.IsNullOrEmpty(intel.BossName);
            SetActive(_intel, visible);
            if (!visible)
                return;
            bool defeated = intel.Defeated;
            string text = "HVT: " + intel.BossName;
            if (!defeated)
            {
                if (!string.IsNullOrEmpty(intel.CardinalHint))
                    text += " — ~" + intel.CardinalHint;
                if (!string.IsNullOrEmpty(intel.ApproximateArea))
                    text += " (" + intel.ApproximateArea + ")";
            }
            if (_intelText.text != text)
                _intelText.text = text;
            SetActive(_intelStamp, defeated);
            // Settled business: the whole card turns to moss.
            _intelText.color = defeated ? SovietUiStyle.Bone : SovietUiStyle.Ember;
            _intelText.rectTransform.offsetMax = new Vector2(defeated ? -146f : -12f, -3f);
            _intelPaper.color = defeated ? SovietUiStyle.Alpha(SovietUiStyle.Moss, 0.92f) : SovietUiStyle.Alpha(SovietUiStyle.SurfaceCard, 0.84f);
            _intelRule.color = SovietUiStyle.Alpha(defeated ? SovietUiStyle.MossBright : SovietUiStyle.Ember, 0.6f);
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
                    text = name + (string.IsNullOrEmpty(vault.CardinalHint) ? string.Empty : " — " + vault.CardinalHint)
                        + (vault.KeyInSecurePouch ? " (IN POUCH)" : vault.PlayerHasKey ? " (KEY READY)" : " (KEY REQUIRED)");
                    if (!vault.KeyInSecurePouch && !vault.PlayerHasKey)
                        color = SovietUiStyle.Ash;
                    break;
                case VaultLifecycleState.Unlocking:
                    unlocking = true;
                    text = name + " — UNLOCKING " + Mathf.Max(0f, vault.UnlockRemainingSeconds).ToString("0.0") + "s";
                    SovietUiStyle.SetProgress(_vaultBar, vault.UnlockProgress01);
                    break;
                case VaultLifecycleState.PaidPendingMaterialization:
                    text = name + " — KEY ACCEPTED, OPENING";
                    break;
                case VaultLifecycleState.Unlocked:
                    text = name + " — UNLOCKED";
                    color = SovietUiStyle.Bone;
                    break;
                default:
                    text = "NO VAULT SIGNAL";
                    color = SovietUiStyle.Ash;
                    break;
            }
            if (_vaultText.text != text)
                _vaultText.text = text;
            _vaultText.color = color;
            _vaultRule.color = SovietUiStyle.Alpha(color, 0.6f);
            bool open = vault.Present && vault.State == VaultLifecycleState.Unlocked;
            _vault.color = open ? SovietUiStyle.Alpha(SovietUiStyle.Moss, 0.92f) : SovietUiStyle.Alpha(SovietUiStyle.SurfaceCard, 0.84f);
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
            _treatmentRule.color = SovietUiStyle.Alpha(used ? SovietUiStyle.Ember : SovietUiStyle.MossBright, used ? 0.4f : 0.7f);
        }

        private void AddCardinal(string label, float bearing)
        {
            var text = CreateLabel("Cardinal" + label, _compass, label, 15, SovietUiStyle.Ash, TextAnchor.UpperCenter);
            PlaceOnCompass(text.rectTransform, bearing, -4f, 24f, 18f);
        }

        private static void PlaceOnCompass(RectTransform rect, float bearing, float y, float width, float height)
        {
            SovietUiStyle.Anchor(rect, new Vector2(0.5f, 1f), new Vector2(CompassX(bearing), y), new Vector2(width, height));
        }

        private static float CompassX(float bearing)
        {
            return bearing / CompassRange * (CompassWidth * 0.5f - 34f);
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
            var transmission = snapshot.LastTransmission;
            if (transmission != null && transmission.Triggered && !transmission.Looted)
                SetMarker(used++, "SIGNAL", transmission.BearingDegrees, transmission.DistanceFromPlayer, SovietUiStyle.BloodBright);
            for (int i = used; i < _markers.Count; i++)
            {
                SetActive(_markers[i].Root, false);
                SetActive(_markers[i].Tick.gameObject, false);
            }
            LayOutMarkers(used);
        }

        /// <summary>Short form of the exit's name; the map and the prompts show it in full.</summary>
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

        /// <summary>
        /// Spreads the labels over two rows wherever they would touch. When both rows are taken a label moves sideways;
        /// its tick keeps showing the true bearing.
        /// </summary>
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
                // Stay in the same row unless the other is clearly better, so labels do not flip back and forth.
                if (marker.Row == 0 ? upper > lower + 8f : lower > upper + 8f)
                    marker.Row = 1 - marker.Row;
                marker.X = marker.Row == 0 ? upper : lower;
                if (marker.Row == 0)
                    upperEnd = marker.X + half + MarkerGap;
                else
                    lowerEnd = marker.X + half + MarkerGap;
            }

            // Back from the right edge, for labels that were pushed past it.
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
                var label = CreateLabel("Marker", _compass, string.Empty, 15, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                var tick = SovietUiStyle.CreatePanel("MarkerTick", _compass, SovietUiStyle.Bone, false);
                _markers.Add(new Marker { Root = label.gameObject, Rect = label.rectTransform, Label = label, Tick = tick });
            }

            var marker = _markers[index];
            SetActive(marker.Root, true);
            bearing = Mathf.Repeat(bearing + 180f, 360f) - 180f;
            marker.BearingX = CompassX(bearing);
            SetActive(marker.Tick.gameObject, true);
            PlaceOnCompass(marker.Tick.rectTransform, bearing, -20f, 3f, 5f);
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
                ? "FLARE BEACON — " + Mathf.CeilToInt(Mathf.Max(0f, snapshot.ExtractionRemainingSeconds)) + "s — LOUD"
                : "RADIO — HOLD POSITION " + snapshot.ExtractionRemainingSeconds.ToString("0.0") + "s";
            float pulse = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 7f);
            _signalRule.color = SovietUiStyle.Alpha(SovietUiStyle.BloodBright, pulse);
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

        private void UpdateBanner(RaidHudSnapshot snapshot)
        {
            string message = null;
            string title = WatchTitle;
            var transmission = snapshot.LastTransmission;
            string intercept = transmission != null && transmission.Triggered && transmission.BannerRemainingSeconds > 0f
                ? transmission.Message
                : null;
            // The snapshot repeats an intercept in the warning text when no warning is due.
            bool warning = snapshot.WarningBannerRemainingSeconds > 0f
                && !string.IsNullOrEmpty(snapshot.WarningBannerText)
                && (transmission == null || snapshot.WarningBannerText != transmission.Message);
            if (warning)
            {
                // A warning is shorter than an intercept, which returns once the warning is gone.
                message = snapshot.WarningBannerText;
                var raid = PluginServices.Coordinator != null ? PluginServices.Coordinator.ActiveRaid : null;
                float amberAt = raid != null ? raid.AmberWarningSeconds : 150f;
                title = snapshot.RemainingDaylightSeconds <= amberAt ? DaylightTitle : WatchTitle;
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
            // Irregular flicker, like a weak receiver.
            float crackle = Mathf.PerlinNoise(Time.unscaledTime * 14f, 0.3f);
            _bannerText.color = SovietUiStyle.Alpha(SovietUiStyle.Bone, crackle < 0.28f ? 0.55f : 1f);
            _bannerPaper.color = SovietUiStyle.Alpha(SovietUiStyle.SurfaceCard, 0.8f + crackle * 0.12f);
        }

        private void UpdatePerimeter(RaidHudSnapshot snapshot)
        {
            bool grace = snapshot.SectorOccupancy == SectorOccupancy.BoundaryGrace;
            bool outside = snapshot.SectorOccupancy == SectorOccupancy.Outside;
            // The player counts as outside until well past the line. Between the line and that re-entry inset the damage
            // is only paused, hence outside without damage.
            bool damage = snapshot.BoundaryDamageActive;
            SetActive(_warning, damage || grace || outside);
            if (damage)
                _warningText.text = "OUTSIDE AREA \u2014 TURN BACK";
            else if (grace)
                _warningText.text = "LEAVING AREA — TURN BACK (" + Mathf.Max(0f, snapshot.BoundaryGraceRemainingSeconds).ToString("0.0") + "s)";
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
