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

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The hideout generator: the tank, the cans to pour into it, and what every powered deed costs.</summary>
    internal sealed class GeneratorPanel : StationSheet
    {
        private const float ListLeft = 388f;
        private const float ListEnd = 958f;
        private const float RowHeight = 150f;
        private const float ListHeight = 3f * RowHeight;
        private const float CostLeft = 1030f;
        private const float PollSeconds = 0.25f;
        private const string GasolineType = "gasoline";
        private const string SwitchName = "Switch";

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

        private string _shown;
        private string _lastCan = string.Empty;
        private float _nextPoll;

        internal GeneratorPanel(Transform parent, Action onClose)
            : base(parent, "Generator", onClose)
        {
        }

        protected override string FirstName
        {
            get { return Find(SwitchName) != null ? SwitchName : "Can0"; }
        }

        internal void Show()
        {
            if (!IsVisible)
            {
                SetStatus(string.Empty, true);
                _lastCan = string.Empty;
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
                SetStatus("GENERATOR UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[Generator] Refresh failed: " + ex);
            }
        }

        private static CampaignProfile CurrentProfile
        {
            get { return PluginServices.Coordinator?.CurrentProfile; }
        }

        private void Refresh(bool force)
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            string signature = Signature(CurrentProfile, OwnedCans());
            if (!force && signature == _shown)
                return;
            _shown = signature;
            Redraw();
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

        protected override void Draw()
        {
            var profile = CurrentProfile;
            bool isOn = HideoutPower.IsOn(profile);
            int fuel = HideoutPower.Fuel(profile), most = HideoutPower.MaxFuel(profile);

            Put(Body, L, 202f, "GENERATOR", Paper.Title, Paper.Ink, Side.Left, 280f);
            Put(Body, 760f, 198f, isOn ? "ON" : "OFF", 2.5f, isOn ? Paper.Ink : Paper.Red, Side.Right, 112f);
            Paper.Scratches(Body, CostLeft, 170f, 20, 9f, 25f, 6f, Paper.Ink, Paper.Faint).Fill = fuel / (float)Mathf.Max(1, most);
            Put(Body, R, 198f, "FUEL  " + fuel + " / " + most, 2.25f, fuel > 0 ? Paper.Ink : Paper.Red, Side.Right, 286f);
            Paper.Rule(Body, L, 229f, Wide);

            string refusal = profile == null ? "NO CAMPAIGN LOADED"
                : !isOn && fuel <= 0 ? "TANK EMPTY"
                : HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteToggleGenerator(profile, !isOn));
            List<InkButton> pours = DrawCans(profile, refusal);
            DrawCosts(profile, fuel);

            Paper.Rule(Body, L, 785f, Wide);
            string word = isOn ? "TURN OFF" : "TURN ON";
            InkButton power = null;
            if (refusal == null)
                power = Act(Body, SwitchName, L, 859f, word, 2.5f, Side.Left, 240f, () => Toggle(!isOn));
            else
                Put(Body, L, 859f, word, 2.5f, Paper.Grey, Side.Left, 240f);
            if (refusal != null)
                Foot(refusal, Paper.Red, 830f);
            else
                Foot("IDLE  0 FUEL", Paper.Grey, 248f);
            LeadThrough(pours, power, _lastCan);
        }

        // ---- The cans ----

        private List<InkButton> DrawCans(CampaignProfile profile, string shared)
        {
            var pours = new List<InkButton>();
            Put(Body, L, 290f, "RESERVES", 2.25f, Paper.Ink, Side.Left, 260f);
            if (profile == null)
                return pours;
            List<NativeItemReference> cans = OwnedCans();
            if (cans.Count == 0)
            {
                Put(Body, L, 362f, "NO GASOLINE", Paper.Body, Paper.Red, Side.Left, 558f);
                return pours;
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

            RectTransform list = Roll("Cans", ListLeft, ListTop, 586f, ListHeight);
            RectTransform page = OnPage(list, ListLeft, ListTop);
            var tops = new List<float>();
            float top = 0f;
            for (int i = 0; i < cans.Count; i++)
            {
                tops.Add(top);
                float height;
                pours.Add(DrawCan(page, list, profile, home, cans[i], i, top, shared, out height));
                top += height;
            }

            tops.Add(top);
            Paper.SetHeight(list, top);
            Writing range = top > ListHeight + 1f ? Paper.Write(Body, ListEnd, 290f, string.Empty, Paper.Body, Paper.Grey, Side.Right) : null;
            if (range != null)
                RowSnap.On(list, tops, RowHeight, (first, last) => range.Text = (first + 1) + "-" + (last + 1) + " / " + cans.Count);
            return pours;
        }

        private InkButton DrawCan(
            RectTransform page, RectTransform list, CampaignProfile profile, HomeInventorySnapshot home, NativeItemReference can, int index, float top, string shared, out float height)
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
            float b = ListTop + top + 43f;
            Paper.Item(page, can.TypeId, 434f, b + 27f, 64f);
            string condition = item != null ? ItemText.Condition(item).Trim() : string.Empty;
            string name = Times(ItemText.Name(can.TypeId).ToUpperInvariant(), can.Amount) + (condition.Length > 0 ? " (" + condition + ")" : string.Empty);
            string place = PluginServices.InventoryBridge?.GetContainerDisplayLabel(can.ContainerKind) ?? string.Empty;
            float down = Pair(page, 490f, ListEnd, b, name, Paper.Body, Paper.Ink, place.ToUpperInvariant().Replace("STASH", "STORAGE"), Small, Paper.Grey, 152f);
            float y = b + 46f + down;
            InkButton pour = null;
            if (full)
            {
                down += Block(page, 490f, y, "TANK FULL", Paper.Body, Paper.Grey, Side.Left, 468f);
            }
            else if (quote != null && quote.Allowed && quote.FuelDelta > 0)
            {
                Put(page, 490f, y, "+" + quote.FuelDelta + " FUEL", Paper.Body, Paper.Ink, Side.Left, 300f);
                float rowTop = top;
                pour = Act(page, "Can" + index, ListEnd, y, "POUR", 2.125f, Side.Right, 145f, () => Pour(can));
                pour.Entered = () =>
                {
                    _lastCan = "Can" + index;
                    Reveal(list, rowTop, rowTop + RowHeight);
                };
                down += Block(page, 490f, y + 41f, Remainder(profile, item, quote), Small, Paper.Grey, Side.Left, 468f);
            }
            else
            {
                string reason = quote == null ? "CAN CONTENTS UNAVAILABLE" : HideoutPower.Refusal(quote) ?? "EMPTY";
                Put(page, ListEnd, y, "POUR", 2.125f, Paper.Grey, Side.Right, 145f);
                // What stands in red at the foot of the sheet is not said again beside every can.
                if (reason != shared)
                    down += Mathf.Max(0f, Block(page, 490f, y, reason, Paper.Body, Paper.Red, Side.Left, 350f) - Pitch);
            }

            height = RowHeight + down;
            return pour;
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

        // ---- The costs ----

        private void DrawCosts(CampaignProfile profile, int fuel)
        {
            Put(Body, CostLeft, 290f, "FUEL COSTS", 2.25f, Paper.Ink, Side.Left, 220f);
            float multiplier = HideoutPower.Modifiers(profile).FuelCostMultiplier;
            if (multiplier < 0.999f)
                Put(Body, R, 290f, "ENGINEER I  -" + Mathf.RoundToInt((1f - multiplier) * 100f) + "%", Small, Paper.Grey, Side.Right, 250f);
            for (int i = 0; i < CostNames.Length; i++)
            {
                float y = 358f + i * 54f;
                int cost = HideoutPower.Cost(profile, CostBases[i]);
                Put(Body, CostLeft, y, CostNames[i], Paper.Body, Paper.Ink, Side.Left, 280f);
                if (cost != CostBases[i])
                    Put(Body, 1438f, y, "(WAS " + CostBases[i] + ")", Small, Paper.Grey, Side.Right, 112f);
                Put(Body, R, y, cost.ToString(), Paper.Body, cost > fuel ? Paper.Red : Paper.Ink, Side.Right, 62f);
            }
        }

        // ---- Deeds ----

        private void Toggle(bool turnOn)
        {
            Run(c => c.RequestSetGeneratorPower(turnOn), p => HideoutPower.IsOn(p) ? 1 : 0,
                change => turnOn ? "GENERATOR RUNNING" : "GENERATOR SHUT DOWN", "GENERATOR UNAVAILABLE");
        }

        private void Pour(NativeItemReference can)
        {
            Run(c => c.RequestRefuelGenerator(can), HideoutPower.Fuel, change => SovietUiStyle.Signed(change) + " FUEL", "REFUEL REFUSED");
        }

        /// <summary>Whether it worked shows in what changed.</summary>
        private void Run(Action<IRaidCoordinator> request, Func<CampaignProfile, int> probe, Func<int, string> success, string refused)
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
                SetStatus(change != 0 ? success(change) : string.IsNullOrEmpty(error) ? refused : error.ToUpperInvariant(), change != 0);
                Refresh(true);
            }
            catch (Exception ex)
            {
                SetStatus(refused, false);
                PluginServices.Diagnostics?.LogError("[Generator] Request failed: " + ex);
            }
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
    }
}
