using System.Collections.Generic;
using System.Linq;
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
        private const float PanelTop = 8f;
        private const float PanelWidth = 228f;
        private const float ClockHeight = 60f;
        private const float PanelMiddle = PanelWidth / 2f;
        private const float RowPitch = 26f;
        private const float SignalBottom = 45f;
        private const float SignalWidth = 524f;
        private const float SignalHeight = 153f;
        private const float WarningBottom = 164f;
        private const float PromptBottom = 118f;
        private const float BannerWidth = 524f;
        private const float NoteWidth = 390f;
        private const float NoteHeight = 36f;
        private const float ToastLine = 15f;
        private const float CornerMargin = 20f;
        private const float StackGap = 6f;
        private const float SiegeWidth = 340f;
        private const float SiegeHeight = 134f;
        private const int SiegeFinalSeconds = 20;
        private const int SiegeLowFuel = 15;
        private const string InterceptTitle = "RADIO SIGNAL";
        private const string DaylightTitle = "NIGHTFALL";
        private const string DuskTitle = "DUSK";
        private const string WatchTitle = "NOTICE";

        private readonly HoverName _hoverName = new HoverName();
        private readonly GameObject _root;
        private readonly RectTransform _panel;
        private readonly Print _clock;
        private readonly RaidCompass _compass;
        private readonly RectTransform _signal;
        private readonly Print _signalKind;
        private readonly Print _signalTask;
        private readonly Print _signalTime;
        private readonly Print _signalLoud;
        private readonly Tally _signalFill;
        private readonly RectTransform _banner;
        private readonly RectTransform _bannerLines;
        private string _bannerShown;
        private float _panelHeight;
        private readonly GameObject _warning;
        private readonly Print _warningText;
        private readonly Image _status;
        private readonly Text _statusText;
        private readonly GameObject _treatment;
        private readonly Image _treatmentRule;
        private readonly Text _treatmentText;
        private sealed class ActiveSkillSlot
        {
            internal Image Icon;
            internal Print Key;
            internal Print Charges;
            internal Print Timer;
        }
        private readonly GameObject _activeSkillsStrip;
        private readonly List<ActiveSkillSlot> _activeSkillSlots = new List<ActiveSkillSlot>();
        private string _shownSkills;
        private readonly GameObject _toast;
        private readonly CanvasGroup _toastFade;
        private readonly Text _toastText;
        private readonly GameObject _prompt;
        private readonly Text _promptText;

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

        private readonly TerritoryNotice _notice;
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
        private LightPhase _lastPhase;

        internal RaidHudOverlay(Transform parent)
        {
            var root = SovietUiStyle.NewRect("RaidHud", parent);
            SovietUiStyle.Stretch(root, 0f, 0f, 0f, 0f);
            _root = root.gameObject;
            var top = new Vector2(0.5f, 1f);
            var bottom = new Vector2(0.5f, 0f);

            // The clock by itself, for those who switched the compass off.
            _panel = Paper.Frame("Watch", root, top, -PanelTop, PanelWidth, ClockHeight);
            _clock = Paper.Type(_panel, PanelMiddle, 14f, "--:--", 3f, Paper.Bone, Side.Center, true);
            _compass = new RaidCompass(root);

            // Extraction signal or the lock of the vault, on the same axis.
            _signal = Paper.Frame("Signal", root, bottom, SignalBottom, SignalWidth, SignalHeight);
            _signalKind = Paper.Type(_signal, 40f, 28f, "RADIO", 2f, Paper.Rust, Side.Left, true);
            _signalTask = Paper.Type(_signal, SignalWidth / 2f, 28f, "HOLD POSITION", 2f, Paper.Bone, Side.Center, false);
            _signalTime = Paper.Type(_signal, 484f, 25f, string.Empty, 3f, Paper.Bone, Side.Right, true);
            Paper.Divider(_signal, 37f, 65f, 450f);
            _signalFill = Paper.Scratches(_signal, 39f, 80f, 50, 9f, 31f, 6f, Paper.Rust, Paper.Unlit);
            _signalLoud = Paper.Type(_signal, SignalWidth / 2f, 126f, "LOUD", 2f, Paper.Alarm, Side.Center, true);

            // Radio, daylight and other notices, below the clock.
            _banner = Paper.Frame("Transmission", root, top, -136f, BannerWidth, 96f);
            _bannerLines = SovietUiStyle.Stretch(SovietUiStyle.NewRect("Lines", _banner), 0f, 0f, 0f, 0f);

            // Perimeter warning.
            var warning = Paper.Frame("Perimeter", root, bottom, WarningBottom, 700f, 58f);
            _warning = warning.gameObject;
            _warningText = Paper.Type(warning, 350f, 21f, string.Empty, 2f, Paper.Alarm, Side.Center, true);

            // Bottom-right cards styled after Darkwood's native discovery popups (top-right stays clear for native notices).
            var corner = new Vector2(1f, 0f);
            _status = CreatePopupCard("Status", root, new Vector2(NoteWidth, NoteHeight), corner);
            AddRightAccent(_status.transform, SovietUiStyle.Ember);
            _statusText = CreateLabel("Text", _status.transform, string.Empty, 13, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.Stretch(_statusText.rectTransform, 22f, 3f, 14f, 3f);
            SovietUiStyle.FitText(_statusText, 10);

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
            SovietUiStyle.Anchor(skillsStrip, Vector2.zero, new Vector2(24f, 200f), new Vector2(186f, 84f));
            _activeSkillsStrip = skillsStrip.gameObject;
            _activeSkillsStrip.SetActive(false);

            _notice = new TerritoryNotice(root);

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
            UpdateClock(snapshot);
            UpdateStatus();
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
            y = StackCard(_status.rectTransform, NoteHeight, y);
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
            _compass.Forget();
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
            _notice.Tick(_requested && !blocked);
            _hoverName.Tick(!blocked && (_requested || _siegeRequested || PluginServices.IsInExtractionHideout && !InputGate.Placing) && !CommandWheel.HoldsMouse && !UiInput.ControllerMode);
            UpdateActiveSkillsStrip(blocked);
        }

        private void UpdateActiveSkillsStrip(bool blocked)
        {
            var ctrl = PluginServices.ActiveSkills;
            bool show = !blocked && (_requested || _siegeRequested) && ctrl != null && ctrl.HasAnyUnlocked;
            SetActive(_activeSkillsStrip, show);
            if (!show)
                return;

            ActiveSkillState[] slots = ctrl.All.Where(one => one != null && one.Unlocked).ToArray();
            string shown = ModKeys.Version + "|" + string.Join("|", slots.Select(one => one.SkillId).ToArray());
            if (shown != _shownSkills)
            {
                _shownSkills = shown;
                BuildActiveSkills(slots);
            }

            for (int i = 0; i < slots.Length; i++)
            {
                ActiveSkillState state = slots[i];
                ActiveSkillSlot slot = _activeSkillSlots[i];
                bool active = state.ActiveRemaining > 0f, cooling = !active && state.CooldownRemaining > 0f, empty = state.UsesLeft <= 0;
                slot.Icon.color = new Color(1f, 1f, 1f, active || !cooling && !empty ? 1f : 0.52f);
                slot.Key.color = active ? Paper.Bone : Paper.Rust;
                slot.Charges.Text = state.UsesLeft.ToString();
                slot.Charges.color = empty ? Paper.Alarm : Paper.Bone;
                // The plus tells what is left of the effect from what is left to wait.
                slot.Timer.Text = active ? "+" + Mathf.CeilToInt(state.ActiveRemaining) + "s" : cooling ? Mathf.CeilToInt(state.CooldownRemaining) + "s" : empty ? "EMPTY" : "READY";
                slot.Timer.color = active ? Paper.Rust : cooling ? Paper.Ash : empty ? Paper.Alarm : Paper.Bone;
            }
        }

        private void BuildActiveSkills(ActiveSkillState[] slots)
        {
            const float height = 84f, keyRoom = 44f;
            RectTransform strip = (RectTransform)_activeSkillsStrip.transform;
            SovietUiStyle.Clear(strip);
            _activeSkillSlots.Clear();
            string[] keys = slots.Select(one => ModKeys.Short(one.Key)).ToArray();
            float[] sizes = new float[keys.Length], wider = new float[keys.Length];
            float width = 40f;
            for (int i = 0; i < keys.Length; i++)
            {
                sizes[i] = 2f;
                while (sizes[i] > 1.5f && Print.WidthOf(keys[i], sizes[i], true) > keyRoom)
                    sizes[i] -= 0.125f;
                wider[i] = Mathf.Max(0f, Mathf.Ceil(Print.WidthOf(keys[i], sizes[i], true) - keyRoom));
                width += 146f + wider[i];
            }

            strip.sizeDelta = new Vector2(width, height);
            Paper.Frame("Frame", strip, Vector2.zero, 0f, width, height);
            float x = 20f;
            for (int i = 0; i < slots.Length; i++)
            {
                if (i > 0)
                {
                    RectTransform line = Paper.Divider(strip, x - 27f, 39f, 54f).rectTransform;
                    line.pivot = new Vector2(0.5f, 0.5f);
                    line.anchoredPosition = new Vector2(x, -42f);
                    line.localRotation = Quaternion.Euler(0f, 0f, 90f);
                }

                _activeSkillSlots.Add(new ActiveSkillSlot
                {
                    Icon = OvenPerkPanel.SkillPrint(strip, slots[i].IconSpriteName, x + 32f, 42f, 48f, 1f),
                    Key = Paper.Type(strip, x + 82f + wider[i] / 2f, 18f, keys[i], sizes[i], Paper.Rust, Side.Center, true),
                    Charges = Paper.Type(strip, x + 123f + wider[i], 18f, string.Empty, 2f, Paper.Bone, Side.Center, true),
                    Timer = Paper.Type(strip, x + 101f + wider[i] / 2f, 49f, string.Empty, 2f, Paper.Bone, Side.Center, true)
                });
                x += 146f + wider[i];
            }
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
            _clock.color = _compass.Clock.color = night ? Paper.Alarm : second <= amberAt ? Paper.Rust : Paper.Bone;
            _clock.Text = _compass.Clock.Text = night ? "+" + SovietUiStyle.Clock(second) : SovietUiStyle.Clock(second);
        }

        /// <summary>What goes on at a base: the attack, the prisoner or the outpost.</summary>
        private void UpdateStatus()
        {
            var encounters = PluginServices.Encounters as EncounterDirector;
            string text = encounters?.AssaultText ?? encounters?.PrisonerText ?? encounters?.OutpostText;
            SetActive(_status.gameObject, text != null);
            if (text != null && _statusText.text != text)
                _statusText.text = text;
        }

        private void UpdateToast(RaidHudSnapshot snapshot)
        {
            bool visible = snapshot.ContractToastRemainingSeconds > 0f && !string.IsNullOrEmpty(snapshot.ContractToastText);
            SetActive(_toast, visible);
            if (!visible)
                return;
            if (_toastText.text != snapshot.ContractToastText)
            {
                _toastText.text = snapshot.ContractToastText;
                // Two lines fit; every further one makes the card higher.
                int lines = _toastText.text.Split('\n').Length;
                ((RectTransform)_toast.transform).sizeDelta = new Vector2(NoteWidth, NoteHeight + Mathf.Max(0, lines - 2) * ToastLine);
            }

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

        private void UpdateCompass(RaidHudSnapshot snapshot)
        {
            bool shown = ModKeys.IsOn(ModKeys.ShowCompass);
            SetActive(_panel.gameObject, !shown);
            _compass.Shown = shown;
            _panelHeight = shown ? RaidCompass.Reserved * _compass.Scale - PanelTop : ClockHeight;
            if (shown)
                _compass.Update(snapshot);
        }

        private void UpdateSignal(RaidHudSnapshot snapshot)
        {
            bool leaving = snapshot.ExtractionPhase == ExtractionPhase.Signalling;
            bool unlocking = !leaving && snapshot.Vault != null && snapshot.Vault.State == VaultLifecycleState.Unlocking, active = leaving || unlocking;
            SetActive(_signal.gameObject, active);
            // The other rows at the lower edge make room.
            float up = active ? SignalBottom + SignalHeight + 8f : 0f;
            ((RectTransform)_warning.transform).anchoredPosition = new Vector2(0f, Mathf.Max(WarningBottom, up));
            ((RectTransform)_prompt.transform).anchoredPosition = new Vector2(0f, active ? up + 66f : PromptBottom);
            if (!active)
                return;
            bool shortcut = leaving && IsShortcutSignal(snapshot);
            _signalKind.Text = unlocking ? "VAULT" : shortcut ? ShortcutSignalName() : "RADIO";
            _signalTask.Text = unlocking ? "UNLOCKING" : "HOLD POSITION";
            _signalTime.Text = Mathf.Max(0f, unlocking ? snapshot.Vault.UnlockRemainingSeconds : snapshot.ExtractionRemainingSeconds).ToString("0.0") + " s";
            _signalFill.Fill = unlocking ? snapshot.Vault.UnlockProgress01 : snapshot.ExtractionProgress01;
            SetActive(_signalLoud.gameObject, shortcut);
            _signal.sizeDelta = new Vector2(SignalWidth, SignalHeight + (shortcut ? 12f : 0f));
        }

        private static string ShortcutSignalName()
        {
            return string.Equals(PluginServices.Extracts?.ActiveShortcutItem, "gasoline", System.StringComparison.OrdinalIgnoreCase)
                ? "GAS FIRE"
                : "FLARE";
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
                || message == RaidCoordinator.NightfallBanner;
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
            SetActive(_banner.gameObject, active);
            if (!active)
                return;
            _banner.anchoredPosition = new Vector2(0f, -(PanelTop + _panelHeight + 8f));
            if (_bannerShown == title + message)
                return;
            _bannerShown = title + message;
            SovietUiStyle.Clear(_bannerLines);
            Paper.Type(_bannerLines, BannerWidth / 2f, 18f, title, 2f, Paper.Rust, Side.Center, true);
            float y = 46f;
            foreach (string line in Print.Wrap(message, 2f, false, BannerWidth - 60f))
            {
                Paper.Type(_bannerLines, BannerWidth / 2f, y, line, 2f, Paper.Bone, Side.Center, false);
                y += RowPitch;
            }
            _banner.sizeDelta = new Vector2(BannerWidth, y + 12f);
        }

        private void UpdatePerimeter(RaidHudSnapshot snapshot)
        {
            bool grace = snapshot.SectorOccupancy == SectorOccupancy.BoundaryGrace;
            bool outside = snapshot.SectorOccupancy == SectorOccupancy.Outside;
            bool damage = snapshot.BoundaryDamageActive;
            SetActive(_warning, damage || grace || outside);
            if (damage)
                _warningText.Text = "OUTSIDE AREA \u2014 TURN BACK";
            else if (grace)
                _warningText.Text = "LEAVING AREA \u2014 TURN BACK (" + Mathf.Max(0f, snapshot.BoundaryGraceRemainingSeconds).ToString("0.0") + "s)";
            else if (outside)
                _warningText.Text = "EDGE OF AREA \u2014 STEP BACK IN";
        }

        private static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active)
                go.SetActive(active);
        }
    }
}
