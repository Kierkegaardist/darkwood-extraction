using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Carbon-copy supply ledger for buying and selling.</summary>
    internal sealed class QuartermasterPanel
    {
        private const float RowHeight = 62f;
        private const int MaxBuyQuantity = 20;

        private readonly GameObject _root;
        private readonly Text _form;
        private readonly Text _rotation;
        private readonly Text _credits;
        private readonly Text _standing;
        private readonly Text _status;
        private readonly RectTransform _rows;
        private readonly UButton _buyTab;
        private readonly UButton _sellTab;
        private readonly Dictionary<string, int> _quantities = new Dictionary<string, int>(StringComparer.Ordinal);
        private bool _selling;

        internal QuartermasterPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Quartermaster", parent, new Vector2(1240f, 900f), "SUPPLY LEDGER", "FORM 31 / COPY 2\n" + MerchantName());
            _root = card.gameObject;
            _form = card.Find("Form").GetComponent<Text>();

            // Sits in the gap between the tabs and the credits, clear of the scroll rows below.
            _rotation = SovietUiStyle.CreateText("Rotation", card, RotationNote(), 14, SovietUiStyle.InkFaded, TextAnchor.MiddleLeft, FontStyle.Normal);
            _rotation.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_rotation.rectTransform, 426f, 100f, 330f, 50f);

            _credits = SovietUiStyle.CreateText("Credits", card, string.Empty, 24, SovietUiStyle.Ink, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(_credits.rectTransform, 770f, 96f, 430f, 30f);
            _standing = SovietUiStyle.CreateText("Standing", card, string.Empty, 18, SovietUiStyle.Olive, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(_standing.rectTransform, 770f, 126f, 430f, 26f);

            _buyTab = SovietUiStyle.CreateButton("BuyTab", card, "BUY", 22, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => SetTab(false));
            SovietUiStyle.TopLeft((RectTransform)_buyTab.transform, 40f, 100f, 180f, 50f);
            _sellTab = SovietUiStyle.CreateButton("SellTab", card, "SELL", 22, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => SetTab(true));
            SovietUiStyle.TopLeft((RectTransform)_sellTab.transform, 230f, 100f, 180f, 50f);

            _rows = SovietUiStyle.CreateScrollArea("Rows", card, 40f, 162f, 1160f, 640f, 3f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 20, SovietUiStyle.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 816f, 950f, 48f);
            var close = SovietUiStyle.CreateButton("Close", card, "[CLOSE]", 19, SovietUiStyle.Newsprint, SovietUiStyle.Ink, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, 1010f, 816f, 190f, 48f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _buyTab.gameObject; }
        }

        internal void Show()
        {
            _quantities.Clear();
            _form.text = "FORM 31 / COPY 2\n" + MerchantName();
            _rotation.text = RotationNote();
            _root.SetActive(true);
            SetStatus(string.Empty, true);
            SetTab(false);
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        private static string MerchantName()
        {
            var trader = PluginServices.Catalog?.Trader;
            return trader == null || string.IsNullOrEmpty(trader.TraderName) ? "THE WOLFMAN" : trader.TraderName.ToUpperInvariant();
        }

        private static string RotationNote()
        {
            var trader = PluginServices.Catalog?.Trader;
            return trader == null || string.IsNullOrEmpty(trader.RotationNote)
                ? "ROTATING MERCHANT — ACTIVE: " + MerchantName()
                : trader.RotationNote;
        }

        private void SetTab(bool selling)
        {
            _selling = selling;
            _buyTab.targetGraphic.color = selling ? SovietUiStyle.Newsprint : SovietUiStyle.Amber;
            _sellTab.targetGraphic.color = selling ? SovietUiStyle.Amber : SovietUiStyle.Newsprint;
            _rows.anchoredPosition = Vector2.zero;
            Refresh();
        }

        private void Refresh()
        {
            var coordinator = PluginServices.Coordinator;
            var trade = PluginServices.TradeService;
            var profile = coordinator != null ? coordinator.CurrentProfile : null;
            SovietUiStyle.Clear(_rows);
            if (profile == null || trade == null)
            {
                SetStatus("LEDGER UNAVAILABLE", false);
                return;
            }

            _credits.text = "CREDITS " + profile.Credits;
            _standing.text = "STANDING " + profile.Standing;

            int count = 0;
            if (_selling)
            {
                var home = profile.HomeInventory;
                if (home != null)
                {
                    count += AddSellRows(trade, "STASH", home.Stash);
                    count += AddSellRows(trade, "CARRIED", home.PlayerInventory);
                    count += AddSellRows(trade, "HOTBAR", home.Hotbar);
                }
            }
            else
            {
                foreach (var offer in trade.GetVisibleOffers())
                {
                    if (offer == null)
                        continue;
                    AddBuyRow(trade, offer, profile.Credits);
                    count++;
                }
            }

            if (count == 0)
            {
                var row = SovietUiStyle.CreateRow(_rows, RowHeight, Color.clear);
                var empty = SovietUiStyle.CreateText("Empty", row, _selling ? "— NOTHING TO SELL —" : "— NO STOCK —", 20, SovietUiStyle.InkFaded, TextAnchor.MiddleCenter, FontStyle.Bold);
                SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
            }
        }

        private void AddBuyRow(ITradeService trade, TraderOfferEntry offer, int credits)
        {
            string name = ItemText.Name(offer.TypeId);
            int price = trade.GetBuyPrice(offer);
            string detail = ItemText.Category(offer.TypeId)
                + ItemText.Condition(offer.TypeId, offer.InitialDurability, offer.InitialAmmo)
                + (string.IsNullOrEmpty(offer.Note) ? string.Empty : "  — " + offer.Note);
            string title = offer.BundleAmount > 1 ? name + " x" + offer.BundleAmount : name;
            BuildRow("buy:" + offer.TypeId, title, detail, price, MaxBuyQuantity, credits, "[BUY]", SovietUiStyle.Olive,
                quantity => Trade(() => trade.BuyOffer(offer.TypeId, quantity), "BOUGHT", name, quantity));
        }

        private int AddSellRows(ITradeService trade, string place, SerializedInventory inventory)
        {
            int count = 0;
            if (inventory == null || inventory.Slots == null)
                return count;
            foreach (var slot in inventory.Slots)
            {
                var item = slot != null ? slot.Item : null;
                if (item == null || string.IsNullOrEmpty(item.TypeId))
                    continue;
                count++;

                string name = ItemText.Name(item.TypeId);
                string title = item.Amount > 1 ? name + " x" + item.Amount : name;
                string detail = place + "  " + ItemText.Category(item.TypeId) + ItemText.Condition(item);

                if (item.Origin == ItemOrigin.IssuedRecovery)
                {
                    BuildStampRow(title, detail, "ISSUED");
                    continue;
                }
                var unit = item.Clone();
                unit.Amount = 1;
                int unitPrice = trade.GetSellPrice(unit);
                if (unitPrice <= 0)
                {
                    BuildStampRow(title, detail, "NO VALUE");
                    continue;
                }
                string instanceId = item.InstanceId;
                BuildRow("sell:" + instanceId, title, detail, unitPrice, Mathf.Max(1, item.Amount), int.MaxValue, "[SELL]", SovietUiStyle.Crimson,
                    quantity => Trade(() => trade.SellItemInstance(instanceId, quantity), "SOLD", name, quantity));
            }
            return count;
        }

        private RectTransform BuildStampRow(string title, string detail, string stamp)
        {
            var row = BuildRowText(title, detail);
            var mark = SovietUiStyle.CreateStamp("Stamp", row, stamp, 18, SovietUiStyle.Crimson, new Vector2(150f, 38f), -3f);
            SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(150f, 38f));
            return row;
        }

        private RectTransform BuildRowText(string title, string detail)
        {
            var row = SovietUiStyle.CreateRow(_rows, RowHeight, SovietUiStyle.Alpha(SovietUiStyle.Ink, 0.06f));
            var name = SovietUiStyle.CreateText("Name", row, title.ToUpperInvariant(), 20, SovietUiStyle.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
            name.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(name.rectTransform, 12f, 4f, 590f, 28f);
            var info = SovietUiStyle.CreateText("Detail", row, detail, 15, SovietUiStyle.InkFaded, TextAnchor.MiddleLeft, FontStyle.Normal);
            info.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(info.rectTransform, 12f, 34f, 590f, 22f);
            return row;
        }

        private void BuildRow(string key, string title, string detail, int unitPrice, int maxQuantity, int credits, string verb, Color color, Action<int> onTrade)
        {
            var row = BuildRowText(title, detail);

            int stored;
            int quantity = _quantities.TryGetValue(key, out stored) ? Mathf.Clamp(stored, 1, maxQuantity) : 1;

            var price = SovietUiStyle.CreateText("Price", row, string.Empty, 18, SovietUiStyle.Ink, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(price.rectTransform, 606f, 6f, 190f, 50f);
            var amount = SovietUiStyle.CreateText("Quantity", row, string.Empty, 20, SovietUiStyle.Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.TopLeft(amount.rectTransform, 862f, 10f, 46f, 42f);

            var action = SovietUiStyle.CreateButton("Action", row, verb, 18, color, SovietUiStyle.Manila, () => onTrade(quantity));
            SovietUiStyle.TopLeft((RectTransform)action.transform, 976f, 10f, 140f, 42f);

            UButton minus = null;
            UButton plus = null;
            Action refresh = () =>
            {
                _quantities[key] = quantity;
                amount.text = quantity.ToString();
                price.text = quantity > 1 ? unitPrice + " CR EA\n= " + unitPrice * quantity + " CR" : unitPrice + " CR";
                minus.interactable = quantity > 1;
                plus.interactable = quantity < maxQuantity;
                action.interactable = (long)unitPrice * quantity <= credits;
            };
            minus = SovietUiStyle.CreateButton("Minus", row, "-1", 18, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => { quantity = Mathf.Max(1, quantity - 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)minus.transform, 808f, 10f, 50f, 42f);
            plus = SovietUiStyle.CreateButton("Plus", row, "+1", 18, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => { quantity = Mathf.Min(maxQuantity, quantity + 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)plus.transform, 912f, 10f, 50f, 42f);
            refresh();
        }

        private void Trade(Func<TradeResult> execute, string verb, string name, int quantity)
        {
            try
            {
                var result = execute();
                if (result == null)
                    SetStatus("NO ANSWER FROM " + MerchantName(), false);
                else if (result.Success)
                    SetStatus(verb + " " + name.ToUpperInvariant() + (quantity > 1 ? " x" + quantity : string.Empty) + " (" + SovietUiStyle.Signed(result.CreditsDelta) + " CR)", true);
                else
                    SetStatus(string.IsNullOrEmpty(result.Message) ? "REFUSED" : result.Message.ToUpperInvariant(), false);
            }
            catch (Exception ex)
            {
                SetStatus("TRADE FAILED: " + ex.Message.ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Trade failed: " + ex);
            }
            Refresh();
        }

        private void SetStatus(string text, bool ok)
        {
            _status.color = ok ? SovietUiStyle.Olive : SovietUiStyle.Crimson;
            _status.text = text;
        }
    }
}
