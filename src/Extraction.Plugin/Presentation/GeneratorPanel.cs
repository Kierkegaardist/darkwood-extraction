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
    /// <summary>The hideout generator styled after Darkwood's workbench and dialogue portrait UI.</summary>
    internal sealed class GeneratorPanel
    {
        private const float Width = 860f;
        private const float Height = 760f;
        private const float Inner = Width - 48f;
        private const float RowHeight = 52f;
        private const float PollSeconds = 0.25f;
        private const string GasolineType = "gasoline";
        private const string PortraitPath = "DialoguePortraits/generator";

        private static readonly string[] CostNames =
        {
            "RADIO CALL-IN", "TIER 2 CRAFT", "TIER 3 CRAFT", "DISCOUNTED REPAIR", "MED TREATMENT", "OVEN BATCH",
            "WEAPON UPGRADE", "SAW LOG"
        };

        private static readonly int[] CostBases =
        {
            HideoutPower.RadioCost, HideoutPower.Tier2CraftCost, HideoutPower.Tier3CraftCost,
            HideoutPower.RepairCost, HideoutPower.TreatmentCost, HideoutPower.OvenBatchCost,
            HideoutPower.WeaponUpgradeCost, HideoutPower.SawLogCost
        };

        private readonly GameObject _root;
        private readonly DarkwoodPortraitView _portrait;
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

            // Top banner: animated B&W generator portrait + tank readout + power switch.
            _portrait = DarkwoodPortraitView.Create(card, "Portrait", 24f, 64f, 128f, 96f);

            const float infoX = 166f;
            const float infoW = Width - 24f - infoX;

            _badge = SovietUiStyle.CreatePanel("Power", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(_badge.rectTransform, infoX, 64f, 88f, 30f);
            _badgeRule = SovietUiStyle.CreateFrame("Rule", _badge.transform, SovietUiStyle.BloodBright);
            _badgeText = SovietUiStyle.CreateHeading("Text", _badge.transform, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.Stretch(_badgeText.rectTransform, 4f, 2f, 4f, 2f);
            SovietUiStyle.FitText(_badgeText, 10);

            _tank = SovietUiStyle.CreateHeading("Tank", card, string.Empty, 19, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.FitText(_tank, 12);
            SovietUiStyle.TopLeft(_tank.rectTransform, infoX + 98f, 64f, infoW - 98f, 30f);

            _tankBar = SovietUiStyle.CreateProgressBar("TankBar", card, BarStyle.Generator);
            SovietUiStyle.TopLeft(_tankBar, infoX, 102f, infoW, 22f);

            var idle = SovietUiStyle.CreateText("Idle", card, "0 IDLE DRAIN \u2014 FUEL IS SPENT ONLY ON POWERED ACTIONS", 11, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(idle, 9);
            SovietUiStyle.TopLeft(idle.rectTransform, infoX, 126f, infoW, 18f);

            _toggle = SovietUiStyle.CreateButton("Toggle", card, "TURN ON", 14, SovietUiStyle.Moss, SovietUiStyle.Bone, Toggle);
            SovietUiStyle.TopLeft((RectTransform)_toggle.transform, infoX, 148f, 180f, 40f);
            _toggleHint = SovietUiStyle.CreateText("ToggleHint", card, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_toggleHint, 10);
            SovietUiStyle.TopLeft(_toggleHint.rectTransform, infoX + 194f, 148f, infoW - 194f, 40f);

            // Gasoline reserves scroll list with real Darkwood item icons.
            var reserves = SovietUiStyle.CreateHeading("Reserves", card, "GASOLINE RESERVES", 14, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(reserves.rectTransform, 24f, 208f, Inner, 24f);
            _cans = SovietUiStyle.CreateScrollArea("Cans", card, 24f, 236f, Inner, 232f, 3f);

            // Powered action costs 2-column table.
            var costs = SovietUiStyle.CreateHeading("Costs", card, "POWERED ACTION COSTS", 14, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(costs.rectTransform, 24f, 480f, 460f, 24f);
            _costNote = SovietUiStyle.CreateText("CostNote", card, string.Empty, 12, SovietUiStyle.MossBright, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_costNote, 10);
            SovietUiStyle.TopLeft(_costNote.rectTransform, 484f, 480f, 352f, 24f);

            float cell = (Inner - 10f) * 0.5f;
            for (int i = 0; i < CostNames.Length; i++)
            {
                var plate = SovietUiStyle.CreatePanel("Cost", card, SovietUiStyle.RowTint, false);
                SovietUiStyle.TopLeft(plate.rectTransform, 24f + (i % 2) * (cell + 10f), 510f + (i / 2) * 31f, cell, 28f);
                SovietUiStyle.CreateFrame("Rule", plate.transform, SovietUiStyle.Rgb(0x28, 0x28, 0x2A));
                var name = SovietUiStyle.CreateText("Name", plate.transform, CostNames[i], 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
                SovietUiStyle.FitText(name, 9);
                SovietUiStyle.TopLeft(name.rectTransform, 10f, 2f, 200f, 24f);
                _costs[i] = SovietUiStyle.CreateText("Fuel", plate.transform, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
                SovietUiStyle.FitText(_costs[i], 9);
                SovietUiStyle.TopLeft(_costs[i].rectTransform, 214f, 2f, cell - 224f, 24f);
            }

            _feedback = new HideoutFeedback(card, "Generator", 24f, 688f, Inner, 42f);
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
            _portrait.ShowPortrait(PortraitPath);
            Refresh(true);
        }

        internal void Hide()
        {
            _portrait.StopPortrait();
            _root.SetActive(false);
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
                _feedback.Set("GENERATOR UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Generator] Refresh failed: " + ex);
            }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            var cans = OwnedCans();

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
            _badgeRule.color = SovietUiStyle.Alpha(on ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, 0.75f);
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
            SovietUiStyle.SetButtonLabel(_toggle, on ? "TURN OFF" : "TURN ON");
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
                AddText(empty, "\u2014 NO GASOLINE IN STORAGE, BACKPACK OR HOTBAR \u2014", 13, SovietUiStyle.Ash, 12f, 12f, 760f, 28f);
                return;
            }

            HomeInventorySnapshot home = null;
            try
            {
                home = PluginServices.InventoryBridge?.CaptureHomeInventory();
            }
            catch (InvalidOperationException ex)
            {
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
            SovietUiStyle.CreateItemSlot(row, can.TypeId, 8f, 6f, 40f);
            string title = ItemText.Name(can.TypeId).ToUpperInvariant() + (can.Amount > 1 ? " x" + can.Amount : string.Empty)
                + (item != null ? ItemText.Condition(item) : string.Empty) + "  \u2014  " + (PluginServices.InventoryBridge?.GetContainerDisplayLabel(can.ContainerKind) ?? string.Empty);
            AddText(row, title, 13, allowed ? SovietUiStyle.Bone : SovietUiStyle.Ash, 56f, 5f, 594f, 22f);
            AddText(row, detail, 12, allowed ? SovietUiStyle.MossBright : full ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, 56f, 27f, 594f, 20f);
            var pour = SovietUiStyle.CreateButton("Pour", row, "POUR", 13, SovietUiStyle.EmberDeep, SovietUiStyle.Bone, () => Pour(can));
            SovietUiStyle.TopLeft((RectTransform)pour.transform, 668f, 9f, 120f, 34f);
            pour.interactable = allowed;
        }

        private static string Remainder(CampaignProfile profile, SerializedItem item, HideoutActionQuote quote)
        {
            var entry = PluginServices.Catalog?.FindItem(item.TypeId);
            float nominal = entry != null && entry.NominalDurability > 0f ? entry.NominalDurability : 100f;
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
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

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
        internal const int RadioCost = 8;
        internal const int Tier2CraftCost = 3;
        internal const int Tier3CraftCost = 6;
        internal const int RepairCost = 4;
        internal const int TreatmentCost = 5;
        internal const int OvenBatchCost = 10;
        internal const int WeaponUpgradeCost = GeneratorFuelService.BaseWeaponUpgradeFuelCost;
        internal const int SawLogCost = GeneratorFuelService.BaseSawLogFuelCost;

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

        internal static string PowerRefusal(CampaignProfile profile, int cost)
        {
            return !IsOn(profile) ? "GEN OFF" : Fuel(profile) < cost ? "LOW FUEL" : null;
        }

        internal static string Refusal(HideoutActionQuote quote)
        {
            if (quote == null || quote.Allowed)
                return null;
            return string.IsNullOrEmpty(quote.RefusalReason) ? "NOT POSSIBLE NOW" : quote.RefusalReason.ToUpperInvariant();
        }

        internal static UButton CreateCloseButton(RectTransform card, Action onClose)
        {
            var hint = SovietUiStyle.CreateText("CloseHint", card, "ESC", 11, SovietUiStyle.Ash, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.AddOutline(hint);
            SovietUiStyle.Anchor(hint.rectTransform, new Vector2(1f, 1f), new Vector2(-64f, -10f), new Vector2(44f, 34f));
            var close = SovietUiStyle.CreateButton("Close", card, "\u00d7", 18, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.Anchor((RectTransform)close.transform, new Vector2(1f, 1f), new Vector2(-20f, -10f), new Vector2(36f, 34f));
            return close;
        }

        /// <summary>Which control of a list the gamepad is on, before the list is made anew. -1 if it is elsewhere.</summary>
        internal static int PadIndex(Transform list)
        {
            var selected = UiInput.ControllerMode && EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return selected == null || !selected.transform.IsChildOf(list) ? -1
                : Array.IndexOf(list.GetComponentsInChildren<UnityEngine.UI.Selectable>(false), selected.GetComponent<UnityEngine.UI.Selectable>());
        }

        /// <summary>Back to the same place in the new list, or to the closest button of the same kind: never from ACCEPT to ABANDON.</summary>
        internal static void RestorePad(Transform list, int index)
        {
            var controls = list.GetComponentsInChildren<UnityEngine.UI.Selectable>(false);
            if (index < 0 || controls.Length == 0 || EventSystem.current == null)
                return;
            string kind = controls[Math.Min(index, controls.Length - 1)].name;
            int best = -1;
            for (int i = 0; i < controls.Length; i++)
            {
                if (controls[i].interactable && controls[i].name == kind && (best < 0 || Math.Abs(i - index) < Math.Abs(best - index)))
                    best = i;
            }
            if (best >= 0)
                EventSystem.current.SetSelectedGameObject(controls[best].gameObject);
        }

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
            _text = SovietUiStyle.CreateText("Text", _banner.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.AddOutline(_text);
            SovietUiStyle.FitText(_text, 10);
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
            _rule.color = SovietUiStyle.Alpha(ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, 0.72f);
            _banner.gameObject.SetActive(true);
        }

        internal void Run(Action<IRaidCoordinator> request, Func<CampaignProfile, int> probe, Func<int, string> success, string refused, Action refresh)
        {
            Run(request, probe, success, refused, refresh, null);
        }

        internal void Run(Action<IRaidCoordinator> request, Func<CampaignProfile, int> probe, Func<int, string> success, string refused, Action refresh, Action onSuccessSound)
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
                if (change != 0 && onSuccessSound != null)
                    onSuccessSound();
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
