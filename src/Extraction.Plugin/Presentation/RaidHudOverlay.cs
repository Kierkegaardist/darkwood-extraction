using System.Collections.Generic;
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
        private const string InterceptTitle = "/// INTERCEPT — LAST TRANSMISSION";
        private const string DaylightTitle = "/// DAYLIGHT WARNING";
        private const string WatchTitle = "/// FIELD WATCH";

        private sealed class Marker
        {
            internal GameObject Root;
            internal RectTransform Rect;
            internal Text Label;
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
        private readonly GameObject _toast;
        private readonly CanvasGroup _toastFade;
        private readonly Text _toastText;
        private readonly GameObject _prompt;
        private readonly Text _promptText;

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

            var watch = SovietUiStyle.CreatePanel("Watch", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.78f), false);
            SovietUiStyle.Anchor(watch.rectTransform, top, new Vector2(0f, -14f), new Vector2(270f, 88f));
            _clockRule = SovietUiStyle.CreateFrame("Rule", watch.transform, SovietUiStyle.Manila);
            _clock = SovietUiStyle.CreateText("Clock", watch.transform, "--:--", 34, SovietUiStyle.Manila, TextAnchor.UpperCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_clock.rectTransform, 4f, 4f, 4f, 42f);
            _clockCaption = SovietUiStyle.CreateText("Caption", watch.transform, "DAYLIGHT", 13, SovietUiStyle.Newsprint, TextAnchor.LowerCenter, FontStyle.Normal);
            SovietUiStyle.Stretch(_clockCaption.rectTransform, 4f, 40f, 4f, 27f);
            _kills = SovietUiStyle.CreateText("Kills", watch.transform, "KILLS: 0", 15, SovietUiStyle.Manila, TextAnchor.LowerCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_kills.rectTransform, 4f, 62f, 4f, 6f);

            var secure = SovietUiStyle.CreatePanel("SecureCase", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.72f), false);
            SovietUiStyle.Anchor(secure.rectTransform, top, new Vector2(235f, -14f), new Vector2(184f, 34f));
            SovietUiStyle.CreateFrame("Rule", secure.transform, SovietUiStyle.Alpha(SovietUiStyle.Manila, 0.6f));
            _case = secure.gameObject;
            _caseText = SovietUiStyle.CreateText("Text", secure.transform, string.Empty, 15, SovietUiStyle.Manila, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_caseText.rectTransform, 4f, 2f, 4f, 2f);
            _caseText.horizontalOverflow = HorizontalWrapMode.Overflow;

            var compass = SovietUiStyle.CreatePanel("Compass", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.6f), false);
            _compass = SovietUiStyle.Anchor(compass.rectTransform, top, new Vector2(0f, -108f), new Vector2(CompassWidth, 48f));
            AddCardinal("W", -90f);
            AddCardinal("N", 0f);
            AddCardinal("E", 90f);
            AddCardinal("S", -180f);
            AddCardinal("S", 180f);

            var signal = SovietUiStyle.CreatePanel("Signal", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.88f), false);
            SovietUiStyle.Anchor(signal.rectTransform, bottom, new Vector2(0f, 250f), new Vector2(560f, 92f));
            _signal = signal.gameObject;
            _signalRule = SovietUiStyle.CreateFrame("Rule", signal.transform, SovietUiStyle.CrimsonBright);
            _signalText = SovietUiStyle.CreateText("Text", signal.transform, string.Empty, 21, SovietUiStyle.Manila, TextAnchor.UpperCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_signalText.rectTransform, 10f, 12f, 10f, 46f);
            _signalBar = SovietUiStyle.CreateProgressBar("Bar", signal.transform, SovietUiStyle.Charcoal, SovietUiStyle.Crimson);
            SovietUiStyle.Anchor(_signalBar, bottom, new Vector2(0f, 14f), new Vector2(520f, 30f));

            _bannerPaper = SovietUiStyle.CreatePanel("Transmission", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.86f), false);
            SovietUiStyle.Anchor(_bannerPaper.rectTransform, new Vector2(0f, 1f), new Vector2(26f, -26f), new Vector2(520f, 128f));
            _banner = _bannerPaper.gameObject;
            SovietUiStyle.CreateFrame("Rule", _bannerPaper.transform, SovietUiStyle.Amber);
            _bannerTitle = SovietUiStyle.CreateText("Title", _bannerPaper.transform, WatchTitle, 16, SovietUiStyle.Amber, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_bannerTitle.rectTransform, 14f, 10f, 490f, 22f);
            _bannerText = SovietUiStyle.CreateText("Text", _bannerPaper.transform, string.Empty, 18, SovietUiStyle.Manila, TextAnchor.UpperLeft, FontStyle.Normal);
            _bannerText.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.Stretch(_bannerText.rectTransform, 14f, 36f, 14f, 8f);

            var warning = SovietUiStyle.CreatePanel("Perimeter", root, SovietUiStyle.Alpha(SovietUiStyle.Crimson, 0.9f), false);
            SovietUiStyle.Anchor(warning.rectTransform, bottom, new Vector2(0f, 186f), new Vector2(640f, 48f));
            _warning = warning.gameObject;
            _warningText = SovietUiStyle.CreateText("Text", warning.transform, string.Empty, 21, SovietUiStyle.Manila, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_warningText.rectTransform, 8f, 0f, 8f, 0f);

            var corner = new Vector2(1f, 1f);
            _intelPaper = SovietUiStyle.CreatePanel("HvtIntel", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.72f), false);
            SovietUiStyle.Anchor(_intelPaper.rectTransform, corner, new Vector2(-26f, -26f), new Vector2(520f, 56f));
            _intel = _intelPaper.gameObject;
            _intelRule = SovietUiStyle.CreateFrame("Rule", _intelPaper.transform, SovietUiStyle.Alpha(SovietUiStyle.Amber, 0.6f));
            _intelText = SovietUiStyle.CreateText("Text", _intelPaper.transform, string.Empty, 16, SovietUiStyle.Amber, TextAnchor.MiddleLeft, FontStyle.Bold);
            _intelText.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.Stretch(_intelText.rectTransform, 12f, 4f, 12f, 4f);
            var defeated = SovietUiStyle.CreateStamp("Defeated", _intelPaper.transform, "DEFEATED", 19, SovietUiStyle.Manila, new Vector2(140f, 38f), -3f);
            _intelStamp = defeated.transform.parent.gameObject;
            SovietUiStyle.Anchor((RectTransform)_intelStamp.transform, new Vector2(1f, 0.5f), new Vector2(-12f, 0f), new Vector2(140f, 38f));

            _vault = SovietUiStyle.CreatePanel("VaultIntel", root, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.72f), false);
            SovietUiStyle.Anchor(_vault.rectTransform, corner, new Vector2(-26f, -92f), new Vector2(520f, 56f));
            _vaultRule = SovietUiStyle.CreateFrame("Rule", _vault.transform, SovietUiStyle.Alpha(SovietUiStyle.Amber, 0.6f));
            _vaultText = SovietUiStyle.CreateText("Text", _vault.transform, string.Empty, 16, SovietUiStyle.Amber, TextAnchor.MiddleLeft, FontStyle.Bold);
            _vaultText.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_vaultText.rectTransform, 12f, 4f, 496f, 48f);
            _vaultBar = SovietUiStyle.CreateProgressBar("Bar", _vault.transform, SovietUiStyle.Charcoal, SovietUiStyle.Amber);
            SovietUiStyle.TopLeft(_vaultBar, 12f, 54f, 496f, 24f);

            var toast = SovietUiStyle.CreatePanel("ContractToast", root, SovietUiStyle.Alpha(SovietUiStyle.Olive, 0.92f), false);
            // Below the vault card, also while that shows its progress bar.
            SovietUiStyle.Anchor(toast.rectTransform, corner, new Vector2(-26f, -188f), new Vector2(520f, 56f));
            _toast = toast.gameObject;
            _toastFade = _toast.AddComponent<CanvasGroup>();
            _toastFade.interactable = false;
            _toastFade.blocksRaycasts = false;
            SovietUiStyle.CreateFrame("Rule", toast.transform, SovietUiStyle.Manila);
            _toastText = SovietUiStyle.CreateText("Text", toast.transform, string.Empty, 17, SovietUiStyle.Manila, TextAnchor.MiddleLeft, FontStyle.Bold);
            _toastText.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.Stretch(_toastText.rectTransform, 12f, 4f, 12f, 4f);

            // The hideout uses the same prompt, so the pill sits outside the raid root.
            var prompt = SovietUiStyle.CreatePanel("Prompt", parent, SovietUiStyle.Alpha(SovietUiStyle.Newsprint, 0.92f), false);
            prompt.sprite = SovietUiStyle.PaperSprite;
            SovietUiStyle.Anchor(prompt.rectTransform, bottom, new Vector2(0f, 128f), new Vector2(460f, 42f));
            _prompt = prompt.gameObject;
            _promptText = SovietUiStyle.CreateText("Text", prompt.transform, string.Empty, 19, SovietUiStyle.Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(_promptText.rectTransform, 10f, 0f, 10f, 0f);

            _root.SetActive(false);
            _prompt.SetActive(false);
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
            UpdateCompass(snapshot);
            UpdateSignal(snapshot);
            UpdateBanner(snapshot);
            UpdatePerimeter(snapshot);
        }

        internal void Hide()
        {
            _requested = false;
            _lastClockSecond = int.MinValue;
            SetActive(_root, false);
        }

        internal void SetPrompt(string text)
        {
            _promptValue = text ?? string.Empty;
        }

        /// <summary>Applied once a frame, after native select/deselect pairs have settled.</summary>
        internal void Tick(bool blocked)
        {
            SetActive(_root, _requested && !blocked);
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
            Color color = night ? SovietUiStyle.CrimsonBright : second <= amberAt ? SovietUiStyle.Amber : SovietUiStyle.Manila;
            _clock.color = color;
            _clockRule.color = SovietUiStyle.Alpha(color, 0.8f);
            _clockCaption.color = color;
            _clock.fontSize = night ? 23 : 34;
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
            // Olive ink is unreadable on charcoal, so the whole card turns olive instead.
            _intelText.color = defeated ? SovietUiStyle.Manila : SovietUiStyle.Amber;
            _intelText.rectTransform.offsetMax = new Vector2(defeated ? -164f : -12f, -4f);
            _intelPaper.color = defeated ? SovietUiStyle.Alpha(SovietUiStyle.Olive, 0.88f) : SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.72f);
            _intelRule.color = SovietUiStyle.Alpha(defeated ? SovietUiStyle.Manila : SovietUiStyle.Amber, 0.6f);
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
            var color = SovietUiStyle.Amber;
            string text;
            switch (vault.Present ? vault.State : VaultLifecycleState.NotPresent)
            {
                case VaultLifecycleState.Locked:
                    text = name + (string.IsNullOrEmpty(vault.CardinalHint) ? string.Empty : " — " + vault.CardinalHint)
                        + (vault.KeyInSecurePouch ? " (IN POUCH)" : vault.PlayerHasKey ? " (KEY READY)" : " (KEY REQUIRED)");
                    if (!vault.KeyInSecurePouch && !vault.PlayerHasKey)
                        color = SovietUiStyle.Newsprint;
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
                    color = SovietUiStyle.Manila;
                    break;
                default:
                    text = "NO VAULT SIGNAL";
                    color = SovietUiStyle.Newsprint;
                    break;
            }
            if (_vaultText.text != text)
                _vaultText.text = text;
            _vaultText.color = color;
            _vaultRule.color = SovietUiStyle.Alpha(color, 0.6f);
            bool open = vault.Present && vault.State == VaultLifecycleState.Unlocked;
            _vault.color = open ? SovietUiStyle.Alpha(SovietUiStyle.Olive, 0.88f) : SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.72f);
            SetActive(_vaultBar.gameObject, unlocking);
            _vault.rectTransform.sizeDelta = new Vector2(520f, unlocking ? 88f : 56f);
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

        private void AddCardinal(string label, float bearing)
        {
            var text = SovietUiStyle.CreateText("Cardinal" + label, _compass, label, 15, SovietUiStyle.Alpha(SovietUiStyle.Newsprint, 0.75f), TextAnchor.UpperCenter, FontStyle.Bold);
            PlaceOnCompass(text.rectTransform, bearing, -4f, 24f, 18f);
        }

        private static void PlaceOnCompass(RectTransform rect, float bearing, float y, float width, float height)
        {
            float x = bearing / CompassRange * (CompassWidth * 0.5f - 34f);
            SovietUiStyle.Anchor(rect, new Vector2(0.5f, 1f), new Vector2(x, y), new Vector2(width, height));
        }

        private void UpdateCompass(RaidHudSnapshot snapshot)
        {
            int used = 0;
            int radios = 0;
            if (snapshot.Extracts != null)
            {
                for (int i = 0; i < snapshot.Extracts.Count; i++)
                {
                    var point = snapshot.Extracts[i];
                    if (point == null)
                        continue;
                    var color = point.IsActiveSignal || point.PlayerInsideZone ? SovietUiStyle.Amber : SovietUiStyle.Manila;
                    string name = point.Kind == ExtractionPointKind.ConditionalShortcut ? "[SC]" : "[R" + ++radios + "]";
                    SetMarker(used++, name, point.BearingDegrees, point.DistanceFromPlayer, color);
                }
            }
            var transmission = snapshot.LastTransmission;
            if (transmission != null && transmission.Triggered && !transmission.Looted)
                SetMarker(used++, "[TX]", transmission.BearingDegrees, transmission.DistanceFromPlayer, SovietUiStyle.CrimsonBright);
            for (int i = used; i < _markers.Count; i++)
                SetActive(_markers[i].Root, false);
        }

        private void SetMarker(int index, string name, float bearing, float distance, Color color)
        {
            while (_markers.Count <= index)
            {
                var label = SovietUiStyle.CreateText("Marker", _compass, string.Empty, 15, SovietUiStyle.Manila, TextAnchor.LowerCenter, FontStyle.Bold);
                _markers.Add(new Marker { Root = label.gameObject, Rect = label.rectTransform, Label = label });
            }

            var marker = _markers[index];
            SetActive(marker.Root, true);
            bearing = Mathf.Repeat(bearing + 180f, 360f) - 180f;
            PlaceOnCompass(marker.Rect, bearing, -22f, 150f, 22f);
            marker.Label.color = color;
            int metres = Mathf.RoundToInt(distance / UnitsPerMetre);
            if (metres == marker.LastMetres && name == marker.LastName)
                return;
            marker.LastMetres = metres;
            marker.LastName = name;
            marker.Label.text = name + " " + Direction(bearing) + " " + metres + "m";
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
                ? "SHORTCUT BEACON — " + Mathf.CeilToInt(Mathf.Max(0f, snapshot.ExtractionRemainingSeconds)) + "s — LOUD"
                : "TRANSMITTING — HOLD ZONE  " + snapshot.ExtractionRemainingSeconds.ToString("0.0") + "s";
            float pulse = 0.55f + 0.45f * Mathf.Sin(Time.unscaledTime * 7f);
            _signalRule.color = SovietUiStyle.Alpha(SovietUiStyle.CrimsonBright, pulse);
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
            _bannerText.color = SovietUiStyle.Alpha(SovietUiStyle.Manila, crackle < 0.28f ? 0.55f : 1f);
            _bannerPaper.color = SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.8f + crackle * 0.12f);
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
                _warningText.text = "OUTSIDE SECTOR \u2014 RETURN TO SECTOR";
            else if (grace)
                _warningText.text = "SIGNAL LOST — RETURN TO SECTOR (" + Mathf.Max(0f, snapshot.BoundaryGraceRemainingSeconds).ToString("0.0") + "s)";
            else if (outside)
                _warningText.text = "PERIMETER EDGE \u2014 STEP DEEPER INSIDE";
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
                go.SetActive(active);
        }
    }
}
