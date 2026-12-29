using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Trading with a faction's merchant at its base: his wares on the left leaf, what the player carries on the right.</summary>
    internal sealed class BaseTradePanel : MerchantPages
    {
        private const float RowHeight = 83f;
        private const float ExtraLine = 35f;
        private const float ListY = 311f;
        private const float ListHeight = 664f;

        private readonly List<InkButton> _wares = new List<InkButton>();
        private readonly List<InkButton> _carried = new List<InkButton>();

        internal BaseTradePanel(Transform parent, Action onClose)
            : base(parent, "BaseTrade", onClose)
        {
        }

        protected override string FirstName
        {
            get
            {
                InkButton first = _wares.Concat(_carried).FirstOrDefault(one => one != null && !one.name.StartsWith("Row_", StringComparison.Ordinal));
                return first != null ? first.name : "Close";
            }
        }

        internal void Show()
        {
            SetStatus(string.Empty, true);
            Open();
            Redraw();
        }

        internal void Hide()
        {
            Close();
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
            get { return Director?.CreditsLeft ?? 0; }
        }

        protected override void Draw()
        {
            _wares.Clear();
            _carried.Clear();
            var merchant = Merchant;
            var catalog = PluginServices.Catalog;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            if (merchant == null || catalog == null || profile == null)
                return;
            Put(Body, L, 166f, merchant.DisplayName, Paper.Title, Paper.Ink, Side.Left, Leaf);
            Paper.Rule(Body, L, 185f, Leaf);
            Pair(Body, L, 236f, "TRUST " + MerchantTrustPolicy.GetTrust(profile, merchant.MerchantId), "STOCK +" + BasePolicy.StockOf(profile.War, merchant.MerchantId), Paper.Body, Paper.Ink, Paper.Ink);
            if (BasePolicy.IsPoor(profile.War, merchant.MerchantId))
                Paper.Write(Body, LR, 287f, "PRICES +15%", Paper.Body, Paper.Red, Side.Right);
            Put(Body, R, 166f, "CARRIED", Paper.Title, Paper.Ink, Side.Left, 300f);
            Put(Body, RR, 161f, Money + " CR", 2.25f, Paper.Ink, Side.Right, 168f);
            Paper.Rule(Body, R, 185f, Leaf);
            Paper.Write(Body, RR, 236f, "FULL STACK", Paper.Body, Paper.Grey, Side.Right);

            Column wares = new Column(Roll("Wares", L - 12f, ListY, 508f, ListHeight), _wares, Paper.Write(Body, L, 287f, string.Empty, Paper.Body, Paper.Grey, Side.Left), "WARES ");
            foreach (var offer in BasePolicy.Offers(merchant, profile, catalog))
            {
                var one = offer;
                int price = BasePolicy.BuyPrice(one, merchant, profile, catalog);
                Row(wares, one.TypeId, one.TypeId, Times(catalog.FindItem(one.TypeId).DisplayName, one.BundleAmount), price + " CR", price > Money, "BUY", price <= Money, false, () => Buy(one, price));
            }

            Finish(wares);
            Column carried = new Column(Roll("Carried", R - 12f, ListY, 508f, ListHeight), _carried, Paper.Write(Body, R, 236f, string.Empty, Paper.Body, Paper.Grey, Side.Left), string.Empty);
            foreach (var item in PluginServices.InventoryBridge?.ListCarryableItems(false) ?? new List<NativeItemReference>())
            {
                var one = item;
                var entry = catalog.FindItem(item.TypeId);
                if (entry == null || !entry.Sellable || item.NativeIsRecipe || item.NativeIsWorkbenchUpgrade)
                    continue;
                SerializedItem copy = (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.Peek(item);
                string worth = copy != null ? Worth(copy) + " CR" : string.Empty;
                Row(carried, item.ContainerKind + item.SlotIndex, item.TypeId, Times(entry.DisplayName, item.Amount), worth, false, "SELL", !item.IsActiveOrEquipped, item.IsActiveOrEquipped, () => Sell(one));
            }

            Finish(carried);
            Connect();
        }

        private static int Worth(SerializedItem item)
        {
            return EconomyCalculator.GetSellPriceForMerchant(item, Merchant, PluginServices.Catalog) * Math.Max(1, item.Amount);
        }

        private sealed class Column
        {
            internal readonly RectTransform List;
            internal readonly List<InkButton> Targets;
            internal readonly Writing Range;
            internal readonly string Before;
            internal readonly List<float> Tops = new List<float> { 0f };

            internal Column(RectTransform list, List<InkButton> targets, Writing range, string before)
            {
                List = list;
                Targets = targets;
                Range = range;
                Before = before;
            }

            internal float End
            {
                get { return Tops[Tops.Count - 1]; }
            }
        }

        private static void Row(Column column, string key, string typeId, string title, string price, bool dear, string verb, bool possible, bool equipped, Action onClick)
        {
            RectTransform list = column.List;
            float top = column.End, b = top + 33f, size = Paper.Body, right = 496f, wide = Writing.WidthOf(verb, Paper.Body);
            Writing cost = Put(list, right, b, price, Paper.Body, dear ? Paper.Red : Paper.Ink, Side.Right, 124f);
            // The price keeps its room, and the name gets the rest.
            float room = Mathf.Min(300f, right - 88f - (price.Length > 0 ? cost.Width + 16f : 0f));
            List<string> name = LinesOf(title, ref size, room);
            int extra = Mathf.Max(0, name.Count - (equipped ? 1 : 2));
            float down = b + ExtraLine + ExtraLine * extra, height = RowHeight + ExtraLine * extra;
            for (int i = 0; i < name.Count; i++)
                Paper.Write(list, 88f, b + ExtraLine * i, name[i], size, Paper.Ink, Side.Left);
            if (equipped)
                Paper.Write(list, 88f, down, "EQUIPPED", Paper.Body, Paper.Grey, Side.Left);
            Paper.Item(list, typeId, 41f, b + 5f + (height - RowHeight) / 2f, 54f);
            Paper.Write(list, right, down, verb, Paper.Body, possible ? Paper.Red : Paper.Grey, Side.Right);
            if (possible)
                Paper.Underline(list, right - wide, down + 7f, wide, Paper.Red);
            column.Targets.Add(possible
                ? Paper.Zone(list, "Do_" + verb + key, 0f, top, 508f, height, right - wide, down + 11f, wide, onClick)
                : Paper.Zone(list, "Row_" + verb + key, 0f, top, 508f, height, 88f, b + ExtraLine * (name.Count - 1) + 11f, Writing.WidthOf(name[name.Count - 1], size), null));
            column.Tops.Add(top + height);
        }

        private static void Finish(Column column)
        {
            int count = column.Targets.Count;
            Paper.SetHeight(column.List, Mathf.Max(ListHeight, column.End));
            if (count == 0)
            {
                Paper.Write(column.List, 12f, 33f, "EMPTY", Paper.Body, Paper.Grey, Side.Left);
                column.Range.Text = column.Before;
                return;
            }

            RowSnap.On(column.List, column.Tops, RowHeight * 3f, (first, last) => column.Range.Text = column.Before + (first + 1) + "-" + (last + 1) + " / " + count);
        }

        // ---- Gamepad ----

        private void Connect()
        {
            Connect(_wares, null, _carried);
            Connect(_carried, _wares, null);
            Lead(CloseButton, _carried.LastOrDefault() ?? _wares.LastOrDefault(), null, _wares.LastOrDefault(), null);
        }

        private void Connect(List<InkButton> column, List<InkButton> left, List<InkButton> right)
        {
            for (int i = 0; i < column.Count; i++)
            {
                InkButton one = column[i];
                Lead(one, i > 0 ? column[i - 1] : null, i + 1 < column.Count ? column[i + 1] : CloseButton, Beside(left, i), Beside(right, i));
                List<InkButton> other = left ?? right;
                bool isLeft = left != null;
                one.Entered = () =>
                {
                    // The nearest row that can be seen on the other leaf depends on how far both have been scrolled.
                    if (!UiInput.ControllerMode || other.Count == 0)
                        return;
                    float height = one.transform.position.y;
                    InkButton near = other.Where(IsSeen).OrderBy(it => Mathf.Abs(it.transform.position.y - height)).FirstOrDefault() ?? other[0];
                    var way = one.navigation;
                    if (isLeft)
                        way.selectOnLeft = near;
                    else
                        way.selectOnRight = near;
                    one.navigation = way;
                };
            }
        }

        private static InkButton Beside(List<InkButton> column, int index)
        {
            return column == null || column.Count == 0 ? null : column[Mathf.Min(index, column.Count - 1)];
        }

        private static bool IsSeen(InkButton one)
        {
            RectTransform row = (RectTransform)one.transform, list = (RectTransform)row.parent;
            float top = -row.anchoredPosition.y - list.anchoredPosition.y;
            return top > -1f && top + row.sizeDelta.y < ListHeight + 1f;
        }

        // ---- Trade ----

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
                income = Worth(removed);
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
            SetStatus(refusal ?? message, refusal == null);
            if (refusal == null)
                DarkwoodAssetBridge.PlayConfirm();
            Redraw();
        }
    }
}
