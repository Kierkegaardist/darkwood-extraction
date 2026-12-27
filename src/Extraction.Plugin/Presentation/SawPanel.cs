using System;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The hideout table saw: turns wood logs into boards on generator power.</summary>
    internal sealed class SawPanel
    {
        private const float Width = 680f;
        private const float Height = 460f;
        private const float Inner = Width - 48f;
        private const float PollSeconds = 0.25f;
        private const int AllLogs = 0; // what the action service takes as "as many as possible"
        private const string LogType = "woodLog";
        private const string BoardType = "wood";

        private readonly GameObject _root;
        private readonly Image _badge;
        private readonly Image _badgeRule;
        private readonly Text _badgeText;
        private readonly Text _tank;
        private readonly RectTransform _tankBar;
        private readonly RectTransform _icons;
        private readonly Text _logs;
        private readonly Text _rate;
        private readonly Text _discount;
        private readonly Text _status;
        private readonly UButton _sawOne;
        private readonly UButton _sawAll;
        private readonly HideoutFeedback _feedback;
        private readonly UButton _close;

        private string _shown;
        private float _nextPoll;

        internal SawPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Saw", parent, new Vector2(Width, Height), "TABLE SAW", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            // Generator power and tank.
            _badge = SovietUiStyle.CreatePanel("Power", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(_badge.rectTransform, 24f, 68f, 120f, 30f);
            _badgeRule = SovietUiStyle.CreateFrame("Rule", _badge.transform, SovietUiStyle.BloodBright);
            _badgeText = SovietUiStyle.CreateHeading("Text", _badge.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(_badgeText, 10);
            SovietUiStyle.Stretch(_badgeText.rectTransform, 4f, 2f, 4f, 2f);

            _tank = SovietUiStyle.CreateHeading("Tank", card, string.Empty, 19, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.FitText(_tank, 12);
            SovietUiStyle.TopLeft(_tank.rectTransform, 154f, 68f, Inner - 130f, 30f);

            _tankBar = SovietUiStyle.CreateProgressBar("TankBar", card, BarStyle.Generator);
            SovietUiStyle.TopLeft(_tankBar, 24f, 106f, Inner, 22f);

            // Logs, conversion rate and what stands in the way.
            var plate = SovietUiStyle.CreatePanel("Readout", card, SovietUiStyle.SurfaceInset, false);
            SovietUiStyle.TopLeft(plate.rectTransform, 24f, 144f, Inner, 158f);
            SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.BorderMid);
            _icons = SovietUiStyle.NewRect("Icons", plate.transform);
            SovietUiStyle.TopLeft(_icons, 14f, 14f, 112f, 48f);

            const float textX = 142f;
            const float textW = Inner - textX - 14f;
            _logs = SovietUiStyle.CreateHeading("Logs", plate.transform, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_logs, 12);
            SovietUiStyle.TopLeft(_logs.rectTransform, textX, 12f, textW, 28f);
            var where = CreateLine(plate.transform, "Where", 11, SovietUiStyle.Ash, textX, 40f, textW, 20f);
            where.text = "IN STORAGE, BACKPACK AND HOTBAR";
            SovietUiStyle.CreateDivider(plate.transform, 14f, 72f, Inner - 28f, 1f, SovietUiStyle.BorderMid);
            _rate = CreateLine(plate.transform, "Rate", 14, SovietUiStyle.Bone, 14f, 78f, Inner - 28f, 24f);
            _discount = CreateLine(plate.transform, "Discount", 12, SovietUiStyle.MossBright, 14f, 102f, Inner - 28f, 20f);
            _status = CreateLine(plate.transform, "Status", 12, SovietUiStyle.Ash, 14f, 126f, Inner - 28f, 24f);

            const float buttonGap = 12f;
            const float oneW = 230f;
            // The saw makes its own noise, so the buttons keep quiet.
            _sawOne = SovietUiStyle.CreateButton("SawOne", card, "SAW 1 LOG", 14, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => Saw(1), true);
            SovietUiStyle.TopLeft((RectTransform)_sawOne.transform, 24f, 320f, oneW, 48f);
            _sawAll = SovietUiStyle.CreateButton("SawAll", card, "SAW ALL", 14, SovietUiStyle.Blood, SovietUiStyle.Bone, () => Saw(AllLogs), true);
            SovietUiStyle.TopLeft((RectTransform)_sawAll.transform, 24f + oneW + buttonGap, 320f, Inner - oneW - buttonGap, 48f);

            _feedback = new HideoutFeedback(card, "Saw", 24f, 392f, Inner, 42f);
            _root.SetActive(false);
        }

        private static Text CreateLine(Transform parent, string name, int size, Color color, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText(name, parent, string.Empty, size, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _sawOne.interactable ? _sawOne.gameObject : _sawAll.interactable ? _sawAll.gameObject : _close.gameObject; }
        }

        internal void Show(CampaignProfile profile)
        {
            if (!IsVisible)
            {
                _feedback.Clear();
                // The panel is built before the game's item art is sure to be loaded.
                SovietUiStyle.Clear(_icons);
                SovietUiStyle.CreateItemSlot(_icons, LogType, 0f, 0f, 48f);
                SovietUiStyle.CreateItemSlot(_icons, BoardType, 60f, 0f, 48f);
                _root.SetActive(true);
            }
            Refresh(true, profile);
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true, CurrentProfile);
        }

        internal void Tick()
        {
            if (!IsVisible || Time.unscaledTime < _nextPoll)
                return;
            try
            {
                Refresh(false, CurrentProfile);
            }
            catch (Exception ex)
            {
                _nextPoll = Time.unscaledTime + 2f;
                _feedback.Set("TABLE SAW UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Saw] Refresh failed: " + ex);
            }
        }

        private static CampaignProfile CurrentProfile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private void Refresh(bool force, CampaignProfile profile)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            string signature = Signature(profile);
            if (!force && signature == _shown)
                return;
            _shown = signature;

            FillPower(profile);
            FillSawing(profile);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        private static string Signature(CampaignProfile profile)
        {
            var text = new StringBuilder();
            text.Append(profile != null ? profile.CampaignRevision : -1L).Append('/').Append(HideoutPower.Fuel(profile))
                .Append('/').Append(HideoutPower.MaxFuel(profile)).Append(HideoutPower.IsOn(profile) ? '+' : '-');
            var bridge = PluginServices.InventoryBridge;
            if (bridge == null)
                return text.ToString();
            string unstable;
            text.Append(bridge.IsInventoryStateStable(out unstable) ? 's' : 'u');
            foreach (var item in bridge.ListCarryableItems(includeStash: true))
            {
                if (item != null && item.TypeId == LogType)
                    text.Append('|').Append(item.ContainerKind).Append(item.SlotIndex).Append('x').Append(item.Amount);
            }
            return text.ToString();
        }

        /// <summary>The live inventory, or the last saved one while the live one is busy or unavailable.</summary>
        private static HomeInventorySnapshot Home(CampaignProfile profile)
        {
            try
            {
                string unstable;
                var bridge = PluginServices.InventoryBridge;
                if (bridge != null && bridge.IsInventoryStateStable(out unstable))
                    return bridge.CaptureHomeInventory() ?? profile.HomeInventory;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogWarning("[Saw] Showing the saved inventory: " + ex.Message);
            }
            return profile.HomeInventory;
        }

        private void FillPower(CampaignProfile profile)
        {
            bool on = HideoutPower.IsOn(profile);
            int fuel = HideoutPower.Fuel(profile);
            int max = HideoutPower.MaxFuel(profile);
            _badge.color = on ? SovietUiStyle.Moss : SovietUiStyle.EmberDeep;
            _badgeRule.color = SovietUiStyle.Alpha(on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, 0.75f);
            _badgeText.text = on ? "GEN ON" : "GEN OFF";
            _badgeText.color = on ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
            _tank.text = fuel + " / " + max + " FUEL";
            _tank.color = fuel > 0 ? SovietUiStyle.Ember : SovietUiStyle.BloodBright;
            SovietUiStyle.SetProgress(_tankBar, fuel / (float)Mathf.Max(1, max));
        }

        private void FillSawing(CampaignProfile profile)
        {
            const int perLog = HideoutActionService.SawBoardsPerLog;
            var home = profile != null ? Home(profile) : null;
            int logs = InventoryOperations.CountItems(
                InventoryOperations.EnumerateItems(home).Where(item => !InventoryOperations.IsIssued(item)), LogType);
            var actions = PluginServices.HideoutActions;
            var one = profile != null ? actions?.QuoteSawLogs(profile, home, 1) : null;
            var all = profile != null ? actions?.QuoteSawLogs(profile, home, AllLogs) : null;
            bool canOne = one != null && one.Allowed;
            bool canAll = all != null && all.Allowed;

            int cost = canOne ? one.ResolvedFuelCost : HideoutPower.Cost(profile, HideoutPower.SawLogCost);
            _logs.text = "WOOD LOGS: " + logs;
            _logs.color = logs > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash;
            _rate.text = "1 WOOD LOG + " + cost + " FUEL \u2192 " + perLog + " WOOD BOARDS";
            float multiplier = HideoutPower.Modifiers(profile).FuelCostMultiplier;
            _discount.text = multiplier < 0.999f
                ? "ENGINEER I (\u2212" + Mathf.RoundToInt((1f - multiplier) * 100f) + "%)" + (cost != HideoutPower.SawLogCost ? "  (WAS " + HideoutPower.SawLogCost + " FUEL)" : string.Empty)
                : string.Empty;

            // The service may saw fewer logs than there are, if the fuel or the room for boards runs out first.
            int batch = canAll ? LogsUsed(all, logs) : logs;
            string refusal = null;
            if (profile == null)
                refusal = "NO CAMPAIGN LOADED";
            else if (logs <= 0)
                refusal = "NO WOOD LOGS TO SAW";
            else if (!HideoutPower.IsOn(profile))
                refusal = "GENERATOR OFF \u2014 TURN IT ON FIRST";
            else if (HideoutPower.Fuel(profile) < cost)
                refusal = "INSUFFICIENT FUEL \u2014 " + HideoutPower.Fuel(profile) + " OF " + cost + " IN THE TANK";
            // A stack used up whole frees its slot, so the whole batch can fit where one log does not.
            else if (!canOne)
                refusal = (canAll ? "SAW 1 LOG: " : string.Empty) + (HideoutPower.Refusal(one) ?? "TABLE SAW UNAVAILABLE");
            else if (!canAll)
                refusal = "SAW ALL: " + (HideoutPower.Refusal(all) ?? "NOT POSSIBLE NOW");
            _status.text = refusal ?? "READY \u2014 SAWING " + batch + (batch == 1 ? " LOG" : " LOGS") + " TAKES " + all.ResolvedFuelCost + " FUEL";
            _status.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;

            SovietUiStyle.SetButtonLabel(_sawOne, "SAW 1 LOG (\u2212" + cost + " FUEL)");
            _sawOne.interactable = canOne;
            SovietUiStyle.SetButtonLabel(_sawAll, "SAW ALL (" + batch + (batch == 1 ? " LOG" : " LOGS") + " \u2192 " + batch * perLog + " BOARDS)");
            _sawAll.interactable = canAll;
        }

        private static int LogsUsed(HideoutActionQuote quote, int fallback)
        {
            int used = 0;
            if (quote.MaterialDeltas != null)
            {
                foreach (var delta in quote.MaterialDeltas)
                {
                    if (delta != null && delta.TypeId == LogType)
                        used += Math.Abs(delta.Amount);
                }
            }
            return used > 0 ? used : fallback;
        }

        private void Saw(int logCount)
        {
            HideoutActionResult result = null;
            _feedback.Run(c => result = c.RequestSawLogs(logCount), p => result != null && result.Success ? 1 : 0,
                change => string.IsNullOrEmpty(result.Feedback) ? "LOGS SAWN INTO BOARDS" : result.Feedback.ToUpperInvariant(),
                "THE SAW DID NOT RUN", () => Refresh(true, CurrentProfile));
        }
    }
}
