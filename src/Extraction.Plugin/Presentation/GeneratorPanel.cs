using System;
using System.Collections.Generic;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The hideout generator: its switch, its tank, the cans that can fill it and what the power is spent on.</summary>
    internal sealed class GeneratorPanel
    {
        private const float Width = 900f;
        private const float Height = 800f;
        private const float Inner = Width - 80f;
        private const float RowHeight = 56f;
        private const float PollSeconds = 0.25f;
        private const string GasolineType = "gasoline";

        private static readonly string[] CostNames =
        {
            "RADIO CALL-IN", "TIER 2 CRAFT", "TIER 3 CRAFT", "DISCOUNTED REPAIR", "MED TREATMENT", "OVEN BATCH"
        };

        private static readonly int[] CostBases =
        {
            HideoutPower.RadioCost, HideoutPower.Tier2CraftCost, HideoutPower.Tier3CraftCost,
            HideoutPower.RepairCost, HideoutPower.TreatmentCost, HideoutPower.OvenBatchCost
        };

        private readonly GameObject _root;
        private readonly Image _badge;
        private readonly Image _badgeRule;
        private readonly Text _badgeText;
        private readonly Text _tank;
        private readonly RectTransform _tankBar;
        private readonly UButton _toggle;
        private readonly Text _toggleHint;
        private readonly RectTransform _cans;
        private readonly Text _costNote;
        private readonly Text[] _costs = new Text[CostNames.Length];
        private readonly HideoutFeedback _feedback;
        private readonly UButton _close;

        private string _shown;
        private float _nextPoll;

        internal GeneratorPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Generator", parent, new Vector2(Width, Height), "GENERATOR", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);

            _badge = SovietUiStyle.CreatePanel("Power", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(_badge.rectTransform, 40f, 98f, 170f, 44f);
            _badgeRule = SovietUiStyle.CreateFrame("Rule", _badge.transform, SovietUiStyle.BloodBright);
            _badgeText = SovietUiStyle.CreateHeading("Text", _badge.transform, string.Empty, 24, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_badgeText.rectTransform, 6f, 2f, 6f, 2f);
            SovietUiStyle.FitText(_badgeText, 14);
            _tank = SovietUiStyle.CreateHeading("Tank", card, string.Empty, 28, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.FitText(_tank, 16);
            SovietUiStyle.TopLeft(_tank.rectTransform, 230f, 98f, Inner - 190f, 44f);
            _tankBar = SovietUiStyle.CreateProgressBar("TankBar", card, SovietUiStyle.SurfaceDeep, SovietUiStyle.Ember);
            SovietUiStyle.TopLeft(_tankBar, 40f, 150f, Inner, 28f);
            var idle = SovietUiStyle.CreateText("Idle", card, "0 IDLE DRAIN \u2014 FUEL IS SPENT ONLY ON POWERED ACTIONS", 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(idle, 11);
            SovietUiStyle.TopLeft(idle.rectTransform, 40f, 183f, Inner, 24f);

            _toggle = SovietUiStyle.CreateButton("Toggle", card, "[TURN ON]", 22, SovietUiStyle.Moss, SovietUiStyle.Bone, Toggle);
            SovietUiStyle.TopLeft((RectTransform)_toggle.transform, 40f, 215f, 280f, 52f);
            _toggleHint = SovietUiStyle.CreateText("ToggleHint", card, string.Empty, 17, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_toggleHint, 11);
            SovietUiStyle.TopLeft(_toggleHint.rectTransform, 340f, 215f, Inner - 300f, 52f);

            var reserves = SovietUiStyle.CreateHeading("Reserves", card, "GASOLINE RESERVES", 20, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(reserves.rectTransform, 40f, 280f, Inner, 28f);
            _cans = SovietUiStyle.CreateScrollArea("Cans", card, 40f, 312f, Inner, 4f * RowHeight + 21f, 3f);

            var costs = SovietUiStyle.CreateHeading("Costs", card, "POWERED ACTION COSTS", 20, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(costs.rectTransform, 40f, 570f, 460f, 28f);
            _costNote = SovietUiStyle.CreateText("CostNote", card, string.Empty, 16, SovietUiStyle.MossBright, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_costNote, 11);
            SovietUiStyle.TopLeft(_costNote.rectTransform, 500f, 570f, Inner - 460f, 28f);
            float cell = (Inner - 12f) * 0.5f;
            for (int i = 0; i < CostNames.Length; i++)
            {
                var plate = SovietUiStyle.CreatePanel("Cost", card, SovietUiStyle.RowTint, false);
                SovietUiStyle.TopLeft(plate.rectTransform, 40f + i % 2 * (cell + 12f), 602f + i / 2 * 34f, cell, 31f);
                var name = SovietUiStyle.CreateText("Name", plate.transform, CostNames[i], 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
                SovietUiStyle.FitText(name, 11);
                SovietUiStyle.TopLeft(name.rectTransform, 12f, 2f, 220f, 27f);
                _costs[i] = SovietUiStyle.CreateText("Fuel", plate.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
                SovietUiStyle.FitText(_costs[i], 11);
                SovietUiStyle.TopLeft(_costs[i].rectTransform, 236f, 2f, cell - 248f, 27f);
            }

            _feedback = new HideoutFeedback(card, "Generator", 40f, 716f, Inner, 46f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _toggle.interactable ? _toggle.gameObject : _close.gameObject; }
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                _feedback.Clear();
                _cans.anchoredPosition = Vector2.zero;
                _root.SetActive(true);
            }
            Refresh(true);
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh(true);
        }

        /// <summary>Follows fuel and cans that change without this panel.</summary>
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
                _nextPoll = Time.unscaledTime + 2f; // do not flood the log every frame
                _feedback.Set("GENERATOR UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Generator] Refresh failed: " + ex);
            }
        }

        // ---- contents --------------------------------------------------------------------

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var cans = OwnedCans();

            // Rebuilding destroys the button under the pointer, so polling only does it when something changed.
            string signature = Signature(profile, cans);
            if (!force && signature == _shown)
                return;
            _shown = signature;

            FillPower(profile);
            FillCosts(profile);
            FillCans(profile, cans);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        private static List<NativeItemReference> OwnedCans()
        {
            var result = new List<NativeItemReference>();
            var items = PluginServices.InventoryBridge?.ListCarryableItems(includeStash: true);
            if (items == null)
                return result;
            foreach (var item in items)
            {
                if (item != null && string.Equals(item.TypeId, GasolineType, StringComparison.OrdinalIgnoreCase))
                    result.Add(item);
            }
            return result;
        }

        private static string Signature(CampaignProfile profile, List<NativeItemReference> cans)
        {
            var text = new StringBuilder();
            text.Append(profile != null ? profile.CampaignRevision : -1L).Append('/').Append(HideoutPower.Fuel(profile))
                .Append('/').Append(HideoutPower.MaxFuel(profile)).Append(HideoutPower.IsOn(profile) ? '+' : '-');
            foreach (var can in cans)
                text.Append('|').Append(can.ContainerKind).Append(can.SlotIndex).Append(':').Append(can.InstanceId).Append('x').Append(can.Amount);
            return text.ToString();
        }

        private void FillPower(CampaignProfile profile)
        {
            bool on = HideoutPower.IsOn(profile);
            int fuel = HideoutPower.Fuel(profile);
            int max = HideoutPower.MaxFuel(profile);
            _badge.color = on ? SovietUiStyle.Moss : SovietUiStyle.EmberDeep;
            _badgeRule.color = SovietUiStyle.Alpha(on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, 0.7f);
            _badgeText.text = on ? "ON" : "OFF";
            _badgeText.color = on ? SovietUiStyle.MossBright : SovietUiStyle.Ember;
            _tank.text = fuel + " / " + max + " FUEL";
            _tank.color = fuel > 0 ? SovietUiStyle.Ember : SovietUiStyle.BloodBright;
            SovietUiStyle.SetProgress(_tankBar, fuel / (float)Mathf.Max(1, max));

            string refusal = null;
            if (profile == null)
                refusal = "NO CAMPAIGN LOADED";
            else if (!on && fuel <= 0)
                refusal = "TANK EMPTY \u2014 POUR GASOLINE FIRST";
            else
                refusal = HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteToggleGenerator(profile, !on));
            SovietUiStyle.SetButtonLabel(_toggle, on ? "[TURN OFF]" : "[TURN ON]");
            SovietUiStyle.SetButtonFill(_toggle, on ? SovietUiStyle.Blood : SovietUiStyle.Moss);
            _toggle.interactable = refusal == null;
            _toggleHint.text = refusal ?? (on ? "RADIO, MED STATION, OVEN AND WORKBENCH HAVE POWER" : "POWERED ACTIONS NEED THE GENERATOR RUNNING");
            _toggleHint.color = refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.Ash;
        }

        private void FillCosts(CampaignProfile profile)
        {
            int fuel = HideoutPower.Fuel(profile);
            for (int i = 0; i < _costs.Length; i++)
            {
                int cost = HideoutPower.Cost(profile, CostBases[i]);
                _costs[i].text = cost + " FUEL" + (cost != CostBases[i] ? "  (WAS " + CostBases[i] + ")" : string.Empty);
                _costs[i].color = cost <= fuel ? SovietUiStyle.Bone : SovietUiStyle.BloodBright;
            }
            float multiplier = HideoutPower.Modifiers(profile).FuelCostMultiplier;
            _costNote.text = multiplier < 0.999f ? "ENGINEER I (\u2212" + Mathf.RoundToInt((1f - multiplier) * 100f) + "%)" : string.Empty;
        }

        private void FillCans(CampaignProfile profile, List<NativeItemReference> cans)
        {
            SovietUiStyle.Clear(_cans);
            if (cans.Count == 0 || profile == null)
            {
                var empty = SovietUiStyle.CreateRow(_cans, RowHeight, Color.clear);
                AddText(empty, "\u2014 NO GASOLINE IN STASH, BACKPACK OR HOTBAR \u2014", 18, SovietUiStyle.Ash, 12f, 14f, 760f, 28f);
                return;
            }

            HomeInventorySnapshot home = null;
            try
            {
                home = PluginServices.InventoryBridge?.CaptureHomeInventory();
            }
            catch (InvalidOperationException ex)
            {
                // Without the live contents the cans are listed, but none can be poured.
                PluginServices.Diagnostics?.LogWarning("[Generator] Can contents are unavailable: " + ex.Message);
            }
            foreach (var can in cans)
                AddCanRow(profile, home, can);
        }

        private void AddCanRow(CampaignProfile profile, HomeInventorySnapshot home, NativeItemReference can)
        {
            var item = home != null && !string.IsNullOrEmpty(can.InstanceId) ? InventoryOperations.FindByInstanceId(home, can.InstanceId) : null;
            HideoutActionQuote quote = null;
            if (item != null)
            {
                quote = PluginServices.HideoutActions != null
                    ? PluginServices.HideoutActions.QuoteRefuelGenerator(profile, home, can)
                    : PluginServices.GeneratorFuel?.QuoteRefuel(profile, item.Durability);
            }
            bool full = HideoutPower.Fuel(profile) >= HideoutPower.MaxFuel(profile);
            bool allowed = quote != null && quote.Allowed && quote.FuelDelta > 0 && !full;

            string detail;
            if (full)
                detail = "TANK FULL";
            else if (allowed)
                detail = "+" + quote.FuelDelta + " FUEL  \u2014  " + Remainder(profile, item, quote);
            else if (quote == null)
                detail = "CAN CONTENTS UNAVAILABLE";
            else
                detail = HideoutPower.Refusal(quote) ?? "EMPTY";

            var row = SovietUiStyle.CreateRow(_cans, RowHeight, SovietUiStyle.RowTint);
            string title = ItemText.Name(can.TypeId).ToUpperInvariant() + (can.Amount > 1 ? " x" + can.Amount : string.Empty)
                + (item != null ? ItemText.Condition(item) : string.Empty) + "  \u2014  " + (can.ContainerKind ?? string.Empty).ToUpperInvariant();
            AddText(row, title, 18, allowed ? SovietUiStyle.Bone : SovietUiStyle.Ash, 12f, 5f, 590f, 24f);
            AddText(row, detail, 16, allowed ? SovietUiStyle.MossBright : full ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, 12f, 30f, 590f, 22f);
            var pour = SovietUiStyle.CreateButton("Pour", row, "[POUR]", 18, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => Pour(can));
            SovietUiStyle.TopLeft((RectTransform)pour.transform, 620f, 8f, 154f, 40f);
            pour.interactable = allowed;
        }

        /// <summary>What stays in the can after pouring, and why anything stays at all.</summary>
        private static string Remainder(CampaignProfile profile, SerializedItem item, HideoutActionQuote quote)
        {
            var entry = PluginServices.Catalog?.FindItem(item.TypeId);
            float nominal = entry != null && entry.NominalDurability > 0f ? entry.NominalDurability : 100f;
            // A negative durability means an untouched, full can.
            float before = item.Durability >= 0f ? item.Durability : nominal;
            float poured = 0f;
            if (quote.MaterialDeltas != null)
            {
                foreach (var delta in quote.MaterialDeltas)
                {
                    if (delta != null && string.Equals(delta.TypeId, item.TypeId, StringComparison.OrdinalIgnoreCase))
                        poured += Mathf.Abs(delta.NativeDurabilityDelta);
                }
            }
            if (poured <= 0f)
            {
                int whole = PluginServices.GeneratorFuel != null ? PluginServices.GeneratorFuel.CalculateFuelFromGasolineDurability(before) : quote.FuelDelta;
                poured = before * Mathf.Clamp01(quote.FuelDelta / (float)Mathf.Max(1, whole));
            }
            float left = before - poured;
            bool fills = HideoutPower.Fuel(profile) + quote.FuelDelta >= HideoutPower.MaxFuel(profile);
            string can = left <= nominal * 0.001f ? "CAN EMPTY" : "CAN KEEPS " + Mathf.Max(1, Mathf.RoundToInt(left / nominal * 100f)) + "%";
            return fills ? can + ", TANK FULL" : can;
        }

        private static void AddText(RectTransform row, string content, int size, Color color, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", row, content, size, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 11);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

        // ---- actions ---------------------------------------------------------------------

        private void Toggle()
        {
            bool turnOn = !HideoutPower.IsOn(PluginServices.Coordinator?.CurrentProfile);
            _feedback.Run(c => c.RequestSetGeneratorPower(turnOn), p => HideoutPower.IsOn(p) ? 1 : 0,
                change => turnOn ? "GENERATOR RUNNING" : "GENERATOR SHUT DOWN", "THE GENERATOR DID NOT RESPOND", () => Refresh(true));
        }

        private void Pour(NativeItemReference can)
        {
            _feedback.Run(c => c.RequestRefuelGenerator(can), HideoutPower.Fuel,
                change => SovietUiStyle.Signed(change) + " FUEL POURED INTO THE TANK", "REFUEL REFUSED", () => Refresh(true));
        }
    }

    /// <summary>Generator readouts shared by every surface that spends fuel. Safe before the services are composed.</summary>
    internal static class HideoutPower
    {
        // Before perks.
        internal const int RadioCost = 8;
        internal const int Tier2CraftCost = 3;
        internal const int Tier3CraftCost = 6;
        internal const int RepairCost = 4;
        internal const int TreatmentCost = 5;
        internal const int OvenBatchCost = 10;

        internal static int Fuel(CampaignProfile profile)
        {
            if (profile == null)
                return 0;
            var service = PluginServices.GeneratorFuel;
            return service != null ? service.GetCurrentFuelUnits(profile) : profile.Hideout != null ? profile.Hideout.GeneratorFuelUnits : 0;
        }

        internal static int MaxFuel(CampaignProfile profile)
        {
            var service = PluginServices.GeneratorFuel;
            return profile != null && service != null ? service.GetMaxFuelCapacity(profile) : HideoutState.BaseGeneratorCapacity;
        }

        internal static bool IsOn(CampaignProfile profile)
        {
            if (profile == null)
                return false;
            var service = PluginServices.GeneratorFuel;
            return service != null ? service.IsGeneratorOn(profile) : profile.Hideout != null && profile.Hideout.GeneratorOn;
        }

        internal static int Cost(CampaignProfile profile, int baseCost)
        {
            var service = PluginServices.GeneratorFuel;
            return profile != null && service != null ? service.ResolveFuelCost(profile, baseCost) : baseCost;
        }

        internal static HideoutPerkModifiers Modifiers(CampaignProfile profile)
        {
            var modifiers = profile != null ? PluginServices.OvenPerks?.ResolveModifiers(profile) : null;
            return modifiers ?? HideoutPerkModifiers.Default;
        }

        /// <summary>Short reason why an action has no power, or null when it has.</summary>
        internal static string PowerRefusal(CampaignProfile profile, int cost)
        {
            return !IsOn(profile) ? "GEN OFF" : Fuel(profile) < cost ? "LOW FUEL" : null;
        }

        /// <summary>Why the service refuses, or null when it allows the action or has no opinion.</summary>
        internal static string Refusal(HideoutActionQuote quote)
        {
            if (quote == null || quote.Allowed)
                return null;
            return string.IsNullOrEmpty(quote.RefusalReason) ? "NOT POSSIBLE NOW" : quote.RefusalReason.ToUpperInvariant();
        }

        internal static UButton CreateCloseButton(RectTransform card, Action onClose)
        {
            var hint = SovietUiStyle.CreateText("CloseHint", card, "ESC", 15, SovietUiStyle.Ash, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(hint.rectTransform, new Vector2(1f, 1f), new Vector2(-104f, -32f), new Vector2(60f, 40f));
            var close = SovietUiStyle.CreateButton("Close", card, "[X]", 20, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.Anchor((RectTransform)close.transform, new Vector2(1f, 1f), new Vector2(-40f, -32f), new Vector2(54f, 40f));
            return close;
        }

        /// <summary>Moves the gamepad selection only when a rebuild took away or disabled what it was on.</summary>
        internal static void KeepPadSelection(GameObject fallback)
        {
            var events = EventSystem.current;
            if (!UiInput.ControllerMode || events == null)
                return;
            var selected = events.currentSelectedGameObject;
            var control = selected != null && selected.activeInHierarchy ? selected.GetComponent<UnityEngine.UI.Selectable>() : null;
            if (control == null || !control.interactable)
                events.SetSelectedGameObject(fallback);
        }
    }

    /// <summary>Result line of a hideout panel, together with the request that fills it.</summary>
    internal sealed class HideoutFeedback
    {
        private readonly string _owner;
        private readonly Image _banner;
        private readonly Image _rule;
        private readonly Text _text;

        internal HideoutFeedback(Transform parent, string owner, float x, float y, float width, float height)
        {
            _owner = owner;
            _banner = SovietUiStyle.CreatePanel("Feedback", parent, SovietUiStyle.Moss, false);
            SovietUiStyle.TopLeft(_banner.rectTransform, x, y, width, height);
            _rule = SovietUiStyle.CreateFrame("Rule", _banner.transform, SovietUiStyle.MossBright);
            _text = SovietUiStyle.CreateText("Text", _banner.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_text, 11);
            SovietUiStyle.Stretch(_text.rectTransform, 12f, 2f, 12f, 2f);
            Clear();
        }

        internal void Clear()
        {
            _banner.gameObject.SetActive(false);
        }

        internal void Set(string text, bool ok)
        {
            _text.text = text;
            _banner.color = ok ? SovietUiStyle.Moss : SovietUiStyle.Blood;
            _rule.color = SovietUiStyle.Alpha(ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, 0.7f);
            _banner.gameObject.SetActive(true);
        }

        /// <summary>
        /// Requests return nothing, so success is read from the campaign: <paramref name="probe"/> has to change.
        /// <paramref name="success"/> receives the difference.
        /// </summary>
        internal void Run(Action<IRaidCoordinator> request, Func<CampaignProfile, int> probe, Func<int, string> success, string refused, Action refresh)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                int before = probe(coordinator.CurrentProfile);
                request(coordinator);
                int change = probe(coordinator.CurrentProfile) - before;
                string error = coordinator.LastError;
                Set(change != 0 ? success(change) : string.IsNullOrEmpty(error) ? refused : error.ToUpperInvariant(), change != 0);
                refresh();
            }
            catch (Exception ex)
            {
                Set((refused + ": " + ex.Message).ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[" + _owner + "] Request failed: " + ex);
            }
        }
    }
}
