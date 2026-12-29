using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The hideout table saw: turns wood logs into boards on generator power. One leaf of the journal, laid on its side.</summary>
    internal sealed class SawPanel : WrittenPages
    {
        private const float L = 604f;
        private const float R = 1316f;
        private const float Middle = 960f;
        private const float Wide = R - L;
        private const float PollSeconds = 0.25f;
        private const int AllLogs = 0; // what the action service takes as "as many as possible"
        private const string LogType = "woodLog";
        private const string BoardType = "wood";
        private const string FuelType = "gasoline";

        private string _shown;
        private string _last = "One";
        private float _nextPoll;

        internal SawPanel(Transform parent, Action onClose)
            : base(parent, "Saw", onClose)
        {
        }

        protected override string FirstName
        {
            get { return Find("One") != null ? "One" : "All"; }
        }

        protected override void DrawSheets()
        {
            Paper.Shadow(Sheets, 528f, 251f, 864f, 578f);
            var leaf = SovietUiStyle.NewRect("Leaf", Sheets);
            leaf.anchorMin = leaf.anchorMax = new Vector2(0f, 1f);
            leaf.pivot = new Vector2(0.5f, 0.5f);
            leaf.anchoredPosition = new Vector2(Middle, -540f);
            leaf.sizeDelta = new Vector2(578f, 864f);
            leaf.localRotation = Quaternion.Euler(0f, 0f, 90f);
            Paper.Piece(leaf, Paper.Leaf, new Rect(248f, 9f, 241f, 360f), 0f, 0f, 578f, 864f, Paper.Lit);
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                SetStatus(string.Empty, true);
                _last = "One";
                Open();
            }
            Refresh(true);
        }

        internal void Hide()
        {
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        internal void Tick()
        {
            if (!IsVisible || Time.unscaledTime < _nextPoll)
                return;
            try
            {
                Refresh(false);
            }
            catch (Exception ex)
            {
                _nextPoll = Time.unscaledTime + 2f;
                SetStatus("TABLE SAW UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Saw] Refresh failed: " + ex);
            }
        }

        private static CampaignProfile CurrentProfile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            string signature = Signature(CurrentProfile);
            if (!force && signature == _shown)
                return;
            _shown = signature;
            Redraw();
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

        protected override void Draw()
        {
            const int perLog = HideoutActionService.SawBoardsPerLog;
            var profile = CurrentProfile;
            var home = profile != null ? Home(profile) : null;
            int logs = InventoryOperations.CountItems(
                InventoryOperations.EnumerateItems(home).Where(item => !InventoryOperations.IsIssued(item)), LogType);
            var actions = PluginServices.HideoutActions;
            var one = profile != null ? actions?.QuoteSawLogs(profile, home, 1) : null;
            var all = profile != null ? actions?.QuoteSawLogs(profile, home, AllLogs) : null;
            bool canOne = one != null && one.Allowed;
            bool canAll = all != null && all.Allowed;
            bool isOn = HideoutPower.IsOn(profile);
            int fuel = HideoutPower.Fuel(profile), most = HideoutPower.MaxFuel(profile);
            int cost = canOne ? one.ResolvedFuelCost : HideoutPower.Cost(profile, HideoutPower.SawLogCost);
            bool isShort = profile != null && logs > 0 && isOn && fuel < cost;

            // What the head of the sheet already says in red is not said again below.
            string reason = string.Empty;
            if (profile == null)
                reason = "NO CAMPAIGN LOADED";
            else if (isShort)
                reason = "INSUFFICIENT FUEL";
            else if (logs > 0 && isOn && !(canOne && canAll))
                reason = ReasonOf(canOne ? all : one);

            // The service may saw fewer logs than there are, if the fuel or the room for boards runs out first.
            int batch = canAll ? LogsUsed(all, logs) : 0;
            string yield = !canAll || logs == 1 ? string.Empty
                : batch == 1 ? "1 LOG ONLY" : batch + " LOGS  /  " + batch * perLog + " BOARDS  /  " + all.ResolvedFuelCost + " FUEL";
            float multiplier = HideoutPower.Modifiers(profile).FuelCostMultiplier;
            string discount = multiplier < 0.999f
                ? "ENGINEER I  -" + Mathf.RoundToInt((1f - multiplier) * 100f) + "%" + (cost != HideoutPower.SawLogCost ? "  (WAS " + HideoutPower.SawLogCost + " FUEL)" : string.Empty)
                : string.Empty;

            float size = Small;
            List<string> reasons = reason.Length > 0 ? LinesOf(reason, ref size, Wide) : new List<string>();
            bool isTight = discount.Length > 0 && reasons.Count > 1 || yield.Length > 0 && reasons.Count > 0;
            float up = isTight ? 26f : 0f;
            float line = isTight ? 626f : discount.Length > 0 ? 677f : 641f;
            float act = isTight ? 677f : discount.Length > 0 ? 729f : 698f;

            Paper.Write(Body, L, 345f, "TABLE SAW", Paper.Title, Paper.Ink, Side.Left);
            Put(Body, R, 341f, logs > 0 ? "WOOD LOGS: " + logs : "NO WOOD LOGS", 2.25f, logs > 0 ? Paper.Ink : Paper.Red, Side.Right, 345f);
            Paper.Rule(Body, L, 369f, Wide);
            Paper.Write(Body, L, 425f, isOn ? "GENERATOR ON" : "GENERATOR OFF", Paper.Body, isOn ? Paper.Ink : Paper.Red, Side.Left);
            Paper.Scratches(Body, 866f, 400f, 20, 9f, 25f, 6f, Paper.Ink, Paper.Faint).Fill = fuel / (float)Mathf.Max(1, most);
            Put(Body, R, 425f, "FUEL  " + fuel + " / " + most, Paper.Body, isShort ? Paper.Red : Paper.Ink, Side.Right, 248f);

            Part(LogType, 714f, up, "1 WOOD LOG", Paper.Ink);
            Paper.Write(Body, 839f, 535f - up, "+", 4f, Paper.Ink, Side.Center);
            Part(FuelType, Middle, up, cost + " FUEL", isShort ? Paper.Red : Paper.Ink);
            Paper.Stroke(Body, Paper.Ink, 3f, new Vector2(1052f, 516f - up), new Vector2(1109f, 512f - up));
            Paper.Stroke(Body, Paper.Ink, 3f, new Vector2(1091f, 499f - up), new Vector2(1109f, 512f - up), new Vector2(1090f, 527f - up));
            Part(BoardType, 1206f, up, perLog + " WOOD BOARDS", Paper.Ink);
            if (discount.Length > 0)
                Put(Body, Middle, isTight ? 608f : 648f, discount, Small, Paper.Grey, Side.Center, Wide);

            Paper.Rule(Body, L, line, Wide);
            InkButton first = Choice("One", L, act, "SAW 1", Side.Left, canOne, 1);
            InkButton second = Choice("All", R, act, "SAW ALL", Side.Right, canAll, AllLogs);
            if (yield.Length > 0)
                Put(Body, R, isTight ? 719f : act + 45f, yield, Paper.Body, Paper.Ink, Side.Right, Wide);
            float y = !isTight ? act + 48f : yield.Length > 0 ? 757f : 725f;
            foreach (string text in reasons)
            {
                Paper.Write(Body, L, y, text, size, Paper.Red, Side.Left);
                y += isTight ? 34f : Pitch;
            }

            Lead(first, null, CloseButton, null, second);
            Lead(second, null, CloseButton, first, null);
            InkButton back = _last == "All" ? second ?? first : first ?? second;
            Lead(CloseButton, back, null, back, null);
        }

        private void Part(string typeId, float x, float up, string caption, Color color)
        {
            Paper.Item(Body, typeId, x, 515f - up, 94f);
            Paper.Write(Body, x, 600f - up, caption, Paper.Body, color, Side.Center);
        }

        private InkButton Choice(string name, float x, float y, string text, Side side, bool can, int logCount)
        {
            if (!can)
            {
                Paper.Write(Body, x, y, text, 2.5f, Paper.Grey, side);
                return null;
            }

            InkButton button = Act(Body, name, x, y, text, 2.5f, side, 240f, () => Saw(logCount));
            button.Quiet = true; // the saw makes its own noise
            button.Entered = () =>
            {
                _last = name;
                Lead(CloseButton, button, null, button, null);
            };
            return button;
        }

        private static string ReasonOf(HideoutActionQuote quote)
        {
            if (quote?.RefusalReason != null && quote.RefusalReason.StartsWith(HideoutActionService.NoRoomForBoards, StringComparison.Ordinal))
                return "NO ROOM";
            return HideoutPower.Refusal(quote) ?? "TABLE SAW UNAVAILABLE";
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
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                var result = coordinator.RequestSawLogs(logCount);
                bool done = result != null && result.Success;
                string text = done ? result.Feedback : coordinator.LastError;
                SetStatus(!string.IsNullOrEmpty(text) ? text.ToUpperInvariant() : done ? "LOGS SAWN INTO BOARDS" : "THE SAW DID NOT RUN", done);
                Refresh(true);
            }
            catch (Exception ex)
            {
                SetStatus(("THE SAW DID NOT RUN: " + ex.Message).ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Saw] Request failed: " + ex);
            }
        }
    }
}
