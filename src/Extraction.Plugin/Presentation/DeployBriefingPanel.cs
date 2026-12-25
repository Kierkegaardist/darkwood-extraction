using System;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Annotated sector map and kit check shown before a raid.</summary>
    internal sealed class DeployBriefingPanel
    {
        private const float Width = 1240f;

        private readonly GameObject _root;
        private readonly Text _sector;
        private readonly Text _conditions;
        private readonly Text _kitValue;
        private readonly Text _liquidity;
        private readonly Text _status;
        private readonly RectTransform _kit;
        private readonly UButton _recovery;
        private readonly UButton _deploy;
        private string _sectorId;

        internal DeployBriefingPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("DeployBriefing", parent, new Vector2(Width, 860f), "DEPLOYMENT ORDER", "FORM 12\nSIGN BEFORE DEPARTURE");
            _root = card.gameObject;

            var map = SovietUiStyle.CreatePanel("Map", card, Color.white, false);
            map.sprite = SovietUiStyle.MapSprite;
            SovietUiStyle.TopLeft(map.rectTransform, 40f, 104f, 430f, 430f);
            var stamp = SovietUiStyle.CreateStamp("Secret", map.transform, "RESTRICTED", 26, SovietUiStyle.Crimson, new Vector2(230f, 50f), 11f);
            SovietUiStyle.Anchor((RectTransform)stamp.transform.parent, new Vector2(0.5f, 0f), new Vector2(40f, 34f), new Vector2(230f, 50f));

            _sector = SovietUiStyle.CreateText("Sector", card, string.Empty, 26, SovietUiStyle.Ink, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_sector.rectTransform, 40f, 550f, 430f, 60f);
            _conditions = SovietUiStyle.CreateText("Conditions", card, string.Empty, 18, SovietUiStyle.Ink, TextAnchor.UpperLeft, FontStyle.Normal);
            _conditions.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_conditions.rectTransform, 40f, 614f, 430f, 150f);

            var heading = SovietUiStyle.CreateText("KitHeading", card, "KIT CARRIED INTO SECTOR — LOST ON DEATH", 20, SovietUiStyle.Crimson, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(heading.rectTransform, 500f, 106f, 700f, 28f);
            _kit = SovietUiStyle.CreateScrollArea("Kit", card, 500f, 140f, 700f, 394f, 2f);

            _kitValue = SovietUiStyle.CreateText("KitValue", card, string.Empty, 22, SovietUiStyle.Ink, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_kitValue.rectTransform, 500f, 550f, 700f, 30f);
            _liquidity = SovietUiStyle.CreateText("Liquidity", card, string.Empty, 17, SovietUiStyle.InkFaded, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.TopLeft(_liquidity.rectTransform, 500f, 584f, 700f, 66f);

            _recovery = SovietUiStyle.CreateButton("Recovery", card, "[ISSUE RECOVERY KIT]", 19, SovietUiStyle.Olive, SovietUiStyle.Manila, OnRecovery);
            SovietUiStyle.TopLeft((RectTransform)_recovery.transform, 500f, 664f, 330f, 58f);
            _deploy = SovietUiStyle.CreateButton("Deploy", card, "[DEPLOY INTO SECTOR]", 22, SovietUiStyle.Crimson, SovietUiStyle.Manila, OnDeploy);
            SovietUiStyle.TopLeft((RectTransform)_deploy.transform, 850f, 664f, 350f, 58f);
            var close = SovietUiStyle.CreateButton("Close", card, "[CLOSE]", 19, SovietUiStyle.Newsprint, SovietUiStyle.Ink, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, 1010f, 776f, 190f, 48f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 18, SovietUiStyle.Crimson, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 776f, 950f, 48f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _deploy.gameObject; }
        }

        internal void Show(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _status.text = string.Empty;
            _root.SetActive(true);
            Fill(profile, raid ?? new RaidDefinition(), recovery ?? new RecoveryEligibilityResult());
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        private void Fill(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery)
        {
            _sectorId = raid.SectorId;
            _sector.text = raid.DisplayName + " — " + raid.ExpectedChunkCount + " SECTORS";
            _conditions.text = "DAYLIGHT: " + SovietUiStyle.Clock(raid.DaylightDurationSeconds) + " -> NIGHTFALL\n"
                + "EXITS:    " + raid.RequiredExtractionCount + "x FIELD RADIO — " + Mathf.RoundToInt(raid.ExtractionDurationSeconds) + "s SIGNAL\n\n"
                + raid.Description;

            SovietUiStyle.Clear(_kit);
            int total = 0;
            int count = 0;
            var home = profile != null ? profile.HomeInventory : null;
            if (home != null)
            {
                count += AddItems("HOTBAR", home.Hotbar, ref total);
                count += AddItems("CARRIED", home.PlayerInventory, ref total);
            }
            if (count == 0)
                AddLine("— NOTHING EQUIPPED —", string.Empty, SovietUiStyle.Crimson);

            _kitValue.text = "KIT VALUE AT RISK: " + total + " CR";
            var liquidity = new StringBuilder();
            liquidity.Append("CREDITS ").Append(recovery.AvailableCredits)
                .Append(" + SELLABLE GOODS ").Append(recovery.LiquidatableValue)
                .Append(" = ").Append(recovery.CombinedLiquidity).Append(" CR");
            if (recovery.Eligible)
                liquidity.Append("\nBELOW THE ").Append(recovery.Threshold).Append(" CR LINE: A RECOVERY KIT CAN BE ISSUED.");
            else if (!string.IsNullOrEmpty(recovery.Reason))
                liquidity.Append("\nRECOVERY KIT: ").Append(recovery.Reason);
            _liquidity.text = liquidity.ToString();

            _recovery.interactable = recovery.Eligible;
            _deploy.interactable = profile != null;
        }

        private int AddItems(string place, SerializedInventory inventory, ref int total)
        {
            int count = 0;
            if (inventory == null || inventory.Slots == null)
                return count;
            foreach (var slot in inventory.Slots)
            {
                if (slot == null || slot.Item == null || string.IsNullOrEmpty(slot.Item.TypeId))
                    continue;
                var item = slot.Item;
                int value = ItemText.Value(item);
                total += value;
                count++;
                bool issued = item.Origin == ItemOrigin.IssuedRecovery;
                AddLine(
                    place.PadRight(8) + ItemText.Name(item.TypeId) + (item.Amount > 1 ? " x" + item.Amount : string.Empty) + ItemText.Condition(item),
                    issued ? "ISSUED" : value + " CR",
                    SovietUiStyle.Ink);
            }
            return count;
        }

        private void AddLine(string left, string right, Color color)
        {
            var row = SovietUiStyle.CreateRow(_kit, 32f, SovietUiStyle.Alpha(SovietUiStyle.Ink, 0.05f));
            var name = SovietUiStyle.CreateText("Name", row, left, 18, color, TextAnchor.MiddleLeft, FontStyle.Normal);
            name.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.Stretch(name.rectTransform, 10f, 0f, 130f, 0f);
            var price = SovietUiStyle.CreateText("Value", row, right, 18, color, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(price.rectTransform, new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(120f, 32f));
        }

        private void OnRecovery()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _recovery.interactable = false;
            string before = coordinator.CurrentProfile != null ? coordinator.CurrentProfile.ActiveRecoveryKitId : string.Empty;
            try
            {
                coordinator.RequestClaimRecoveryKit();
                var profile = coordinator.CurrentProfile;
                bool issued = profile != null && !string.IsNullOrEmpty(profile.ActiveRecoveryKitId) && profile.ActiveRecoveryKitId != before;
                RefreshFromServices(coordinator.CurrentProfile);
                _status.color = issued ? SovietUiStyle.Olive : SovietUiStyle.Crimson;
                _status.text = issued ? "RECOVERY KIT ISSUED" : Fallback(coordinator.LastError, "RECOVERY KIT REFUSED");
            }
            catch (Exception ex)
            {
                ReportFailure("Recovery kit", ex);
            }
        }

        private void RefreshFromServices(CampaignProfile profile)
        {
            var trade = PluginServices.TradeService;
            var raid = PluginServices.Catalog != null ? PluginServices.Catalog.FindRaid(_sectorId) : null;
            Fill(profile, raid ?? new RaidDefinition(), trade != null ? trade.CheckRecoveryEligibility() : new RecoveryEligibilityResult());
        }

        private void OnDeploy()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _deploy.interactable = false;
            _status.color = SovietUiStyle.Ink;
            _status.text = "PREPARING DEPLOYMENT...";
            try
            {
                coordinator.RequestDeploy(_sectorId);
                if (coordinator.Phase != SessionPhase.Hideout)
                    return;
                _deploy.interactable = true;
                _status.color = SovietUiStyle.Crimson;
                _status.text = Fallback(coordinator.LastError, "DEPLOYMENT REFUSED");
            }
            catch (Exception ex)
            {
                _deploy.interactable = true;
                ReportFailure("Deployment", ex);
            }
        }

        private void ReportFailure(string what, Exception ex)
        {
            _status.color = SovietUiStyle.Crimson;
            _status.text = (what + " failed: " + ex.Message).ToUpperInvariant();
            PluginServices.Diagnostics?.LogError("[DeployBriefing] " + what + " failed: " + ex);
        }

        private static string Fallback(string message, string fallback)
        {
            return string.IsNullOrEmpty(message) ? fallback : message;
        }
    }

    /// <summary>Consistent item wording across the paper surfaces.</summary>
    internal static class ItemText
    {
        internal static string Name(string typeId)
        {
            var trade = PluginServices.TradeService;
            string name = trade != null ? trade.ResolveDisplayName(typeId) : null;
            return string.IsNullOrEmpty(name) ? typeId : name;
        }

        internal static string Category(string typeId)
        {
            var entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            return entry == null || string.IsNullOrEmpty(entry.Category) ? "MISC" : entry.Category.ToUpperInvariant();
        }

        /// <summary>Sale value of the whole stack.</summary>
        internal static int Value(SerializedItem item)
        {
            return Mathf.Max(0, EconomyCalculator.GetStackSellValue(item, PluginServices.Catalog));
        }

        /// <summary>Durability and ammunition, or empty when neither applies.</summary>
        internal static string Condition(SerializedItem item)
        {
            return Condition(item.TypeId, item.Durability, item.Ammo);
        }

        internal static string Condition(string typeId, float durability, int ammo)
        {
            var entry = PluginServices.Catalog != null ? PluginServices.Catalog.FindItem(typeId) : null;
            string text = string.Empty;
            if (entry != null && !entry.IgnoreDurabilityInValue && durability >= 0f && entry.NominalDurability > 0f)
                text += "  " + Mathf.RoundToInt(Mathf.Clamp01(durability / entry.NominalDurability) * 100f) + "%";
            if (entry != null && entry.HasAmmo)
                text += "  " + ammo + "/" + entry.MaxAmmo + " RDS";
            return text;
        }
    }
}
