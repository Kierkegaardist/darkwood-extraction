using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Trading with a faction's merchant at its base: his wares on the left, what the player carries on the right.</summary>
    internal sealed class BaseTradePanel
    {
        private const float Width = 1180f;
        private const float Height = 780f;
        private const float Column = (Width - 64f) / 2f;
        private const float Top = 104f;
        private const float RowHeight = 46f;

        private readonly GameObject _root;
        private readonly UButton _close;
        private readonly Text _name;
        private readonly Text _credits;
        private readonly RectTransform _wares;
        private readonly RectTransform _carried;
        private readonly HideoutFeedback _feedback;

        internal BaseTradePanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("BaseTrade", parent, new Vector2(Width, Height), "TRADE", string.Empty);
            _root = card.gameObject;
            _close = HideoutPower.CreateCloseButton(card, onClose);
            _name = SovietUiStyle.CreateHeading("Merchant", card, string.Empty, 16, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.FitText(_name, 10);
            SovietUiStyle.TopLeft(_name.rectTransform, 24f, Top - 34f, Column, 26f);
            _credits = SovietUiStyle.CreateHeading("Credits", card, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleRight);
            SovietUiStyle.TopLeft(_credits.rectTransform, 40f + Column, Top - 34f, Column, 26f);
            _wares = SovietUiStyle.CreateScrollArea("Wares", card, 24f, Top, Column, Height - Top - 72f, 2f);
            _carried = SovietUiStyle.CreateScrollArea("Carried", card, 40f + Column, Top, Column, Height - Top - 72f, 2f);
            _feedback = new HideoutFeedback(card, "BaseTrade", 24f, Height - 56f, Width - 48f, 36f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get
            {
                var first = _wares.GetComponentsInChildren<UButton>().FirstOrDefault(b => b.interactable);
                return (first ?? _close).gameObject;
            }
        }

        internal void Show()
        {
            _feedback.Clear();
            _root.SetActive(true);
            Refresh();
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        private static EncounterDirector Director
        {
            get { return PluginServices.Encounters as EncounterDirector; }
        }

        private static MerchantProfileConfig Merchant
        {
            get { return PluginServices.Catalog?.FindMerchant(Director?.BaseMerchantId ?? string.Empty); }
        }

        private static long Money
        {
            get { return (long)(PluginServices.Coordinator?.CurrentProfile?.Credits ?? 0) + (Director?.CapturedFacts.TradeCredits ?? 0); }
        }

        private void Refresh()
        {
            int ware = HideoutPower.PadIndex(_wares), carried = HideoutPower.PadIndex(_carried);
            SovietUiStyle.Clear(_wares);
            SovietUiStyle.Clear(_carried);
            var merchant = Merchant;
            var catalog = PluginServices.Catalog;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            if (merchant == null || catalog == null || profile == null)
                return;
            _name.text = merchant.DisplayName.ToUpperInvariant() + "  TRUST " + MerchantTrustPolicy.GetTrust(profile, merchant.MerchantId) + "  STOCK +" + BasePolicy.StockOf(profile.War, merchant.MerchantId)
                + (BasePolicy.IsPoor(profile.War, merchant.MerchantId) ? "  PRICES +15%" : string.Empty);
            _credits.text = Money + " CR";

            foreach (var offer in BasePolicy.Offers(merchant, profile, catalog))
            {
                var one = offer;
                int price = BasePolicy.BuyPrice(one, merchant, profile, catalog);
                Row(_wares, catalog.FindItem(one.TypeId).DisplayName, one.BundleAmount, "BUY  \u2212" + price, SovietUiStyle.Moss, price <= Money, () => Buy(one, price));
            }

            int shown = 0;
            foreach (var item in PluginServices.InventoryBridge?.ListCarryableItems(false) ?? new List<NativeItemReference>())
            {
                var one = item;
                var entry = catalog.FindItem(item.TypeId);
                if (entry == null || !entry.Sellable || item.NativeIsRecipe || item.NativeIsWorkbenchUpgrade)
                    continue;
                Row(_carried, entry.DisplayName, item.Amount, "SELL", SovietUiStyle.EmberDeep, !item.IsActiveOrEquipped, () => Sell(one));
                shown++;
            }

            if (shown == 0)
                Label(SovietUiStyle.CreateRow(_carried, RowHeight, SovietUiStyle.RowTint), "EMPTY", SovietUiStyle.Ash, 14f, Column - 60f);
            HideoutPower.RestorePad(_wares, ware);
            HideoutPower.RestorePad(_carried, carried);
            HideoutPower.KeepPadSelection(FirstSelected);
        }

        private static void Row(RectTransform list, string name, int amount, string action, Color color, bool possible, Action onClick)
        {
            var row = SovietUiStyle.CreateRow(list, RowHeight, SovietUiStyle.RowTint);
            Label(row, name.ToUpperInvariant() + (amount > 1 ? "  x" + amount : string.Empty), SovietUiStyle.Bone, 14f, Column - 220f);
            var button = SovietUiStyle.CreateButton("Action", row, action, 13, color, SovietUiStyle.Bone, () => onClick());
            SovietUiStyle.TopLeft((RectTransform)button.transform, Column - 190f, 5f, 160f, RowHeight - 10f);
            button.interactable = possible;
        }

        private static void Label(Transform row, string text, Color color, float x, float width)
        {
            var label = SovietUiStyle.CreateText("Name", row, text, 14, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(label, 9);
            SovietUiStyle.TopLeft(label.rectTransform, x, 0f, width, RowHeight);
        }

        private void Buy(TraderOfferEntry offer, int price)
        {
            var bridge = PluginServices.InventoryBridge;
            string refusal = Director?.BaseTradeRefusal();
            string kind = string.Empty;
            int slot = -1;
            if (refusal == null && price > Money)
                refusal = "NOT ENOUGH CREDITS";
            if (refusal == null && (bridge == null || !bridge.TryFindEmptyCarrySlot(false, out kind, out slot)))
                refusal = "NO FREE SLOT";
            string error = string.Empty;
            if (refusal == null && !bridge.TryMaterializeItemToSlot(kind, slot, EconomyCalculator.CreateOfferedItem(offer, 1), out error))
                refusal = error.ToUpperInvariant();
            if (refusal == null)
                Director.AddTradeCredits(-price, null);
            Finish(refusal, "BOUGHT: " + (PluginServices.Catalog.FindItem(offer.TypeId)?.DisplayName ?? offer.TypeId).ToUpperInvariant() + "  \u2212" + price + " CR");
        }

        private void Sell(NativeItemReference item)
        {
            string refusal = Director?.BaseTradeRefusal();
            SerializedItem removed = null;
            string error = string.Empty;
            if (refusal == null && !PluginServices.InventoryBridge.TryRemoveFullStack(item, out removed, out error))
                refusal = error.ToUpperInvariant();
            int income = 0;
            if (refusal == null)
            {
                income = EconomyCalculator.GetSellPriceForMerchant(removed, Merchant, PluginServices.Catalog) * Math.Max(1, removed.Amount);
                if (income <= 0)
                {
                    // Worth nothing to him: it goes back where it was.
                    PluginServices.InventoryBridge.TryMaterializeItemToSlot(item.ContainerKind, item.SlotIndex, removed, out error);
                    refusal = "WORTH 0 CR";
                }
                else
                {
                    Director.AddTradeCredits(income, removed.InstanceId);
                }
            }

            Finish(refusal, "SOLD: " + (PluginServices.Catalog.FindItem(item.TypeId)?.DisplayName ?? item.TypeId).ToUpperInvariant() + "  +" + income + " CR");
        }

        private void Finish(string refusal, string message)
        {
            _feedback.Set(refusal ?? message, refusal == null);
            if (refusal == null)
                DarkwoodAssetBridge.PlayConfirm();
            Refresh();
        }
    }
}
