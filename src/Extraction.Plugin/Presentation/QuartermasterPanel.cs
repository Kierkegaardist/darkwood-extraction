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

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// The merchant's journal: on the left leaf the merchant and what is chosen, on the right his wares. For contracts, upgrades
    /// and quests the left leaf lists them and the right one shows the chosen one.
    /// </summary>
    internal sealed class QuartermasterPanel : BookPages
    {
        internal enum Tab
        {
            Buy = 0,
            Sell = 1,
            Contracts = 2,
            Upgrades = 3,
            Quests = 4
        }

        private const int MaxBuyQuantity = 20;
        private const string RadioUpgradeId = "field_radio";
        private const string MedUpgradeId = "med_station";
        private const float RowHeight = 82f;
        private const float ExtraLine = 34f;
        private const float ListX = 1020f;
        private const float ListY = 252f;
        private const float ListHeight = 738f;
        private const float DetailBottom = 874f;

        private static readonly string[] TabLabels = { "BUY", "SELL", "CONTRACTS", "UPGRADES", "QUESTS" };

        private static readonly string[] QuestMerchants = { "wolfman", "trader", "piotrek", "the_three" };

        /// <summary>A row of the list of wares, or an entry of an index.</summary>
        private sealed class Entry
        {
            internal string Key;
            internal string Title;
            // Wares
            internal string TypeId;
            /// <summary>What is sold. Wares on offer have none.</summary>
            internal SerializedItem Item;
            internal string Meta = string.Empty;
            internal string Place = string.Empty;
            internal string Note = string.Empty;
            internal string Bonus = string.Empty;
            /// <summary>Why it cannot be traded at all.</summary>
            internal string Stamp;
            internal int Price;
            internal int Most = 1;
            internal Action<int> Trade;
            // Index
            internal string Under = string.Empty;
            internal string Value = string.Empty;
            internal bool Priority;
            internal Action<Entry> Detail;
            // Drawn
            internal Vector2 Mark;
            internal Vector2 MarkSize;
            internal GameObject Line;
            internal InkButton Target;
        }

        private readonly Dictionary<Tab, string> _picked = new Dictionary<Tab, string>();
        private readonly Dictionary<Tab, int> _places = new Dictionary<Tab, int>();
        private readonly List<InkButton> _acts = new List<InkButton>();
        private readonly List<InkButton> _stops = new List<InkButton>();
        private DarkwoodPortraitView _portrait;
        private List<Entry> _entries = new List<Entry>();
        private Entry _chosen;
        private RectTransform _marks;
        private RectTransform _part;
        private InkButton _sort;
        private InkButton _prepare;
        private InkButton _minus;
        private InkButton _plus;
        private InkButton _batch;
        private CampaignProfile _profile;
        private MerchantProfileConfig _merchant;
        private int _quantity = 1;
        private bool _asking;
        private Tab _tab;

        internal QuartermasterPanel(Transform parent, Action onClose)
            : base(parent, "Quartermaster", onClose)
        {
        }

        private bool IsTrade
        {
            get { return _tab == Tab.Buy || _tab == Tab.Sell; }
        }

        protected override string FirstName
        {
            get { return _chosen != null && _chosen.Target != null ? _chosen.Target.name : "Tab" + TabLabels[(int)_tab]; }
        }

        internal void Show()
        {
            Show(Tab.Buy);
        }

        internal void Show(Tab initialTab, string upgradeId = null)
        {
            if (!IsVisible)
            {
                _picked.Clear();
                _places.Clear();
                _quantity = 1;
                SetStatus(string.Empty, true);
                Open();
            }

            _tab = initialTab;
            if (upgradeId != null)
                _picked[Tab.Upgrades] = upgradeId;
            Refresh();
        }

        internal void Hide()
        {
            if (_portrait != null)
                _portrait.StopPortrait();
            Close();
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible && !_asking)
                Refresh();
        }

        // ---- Merchants, shared with the field radio ----

        internal static MerchantProfileConfig ActiveMerchant(CampaignProfile profile)
        {
            MerchantProfileConfig merchant = null;
            if (profile != null)
                merchant = PluginServices.MerchantRotation?.GetActiveMerchant(profile);
            return merchant ?? PluginServices.TradeService?.GetActiveMerchant();
        }

        internal static string MerchantName(MerchantProfileConfig merchant)
        {
            if (merchant != null && !string.IsNullOrEmpty(merchant.DisplayName))
                return merchant.DisplayName.ToUpperInvariant();
            var trader = PluginServices.Catalog?.Trader;
            return trader == null || string.IsNullOrEmpty(trader.TraderName) ? "THE WOLFMAN" : trader.TraderName.ToUpperInvariant();
        }

        private static string MerchantPortraitPath(MerchantProfileConfig merchant)
        {
            string id = merchant != null ? merchant.MerchantId : null;
            if (string.Equals(id, "wolfman", StringComparison.OrdinalIgnoreCase))
                return "DialoguePortraits/wolf";
            if (string.Equals(id, "trader", StringComparison.OrdinalIgnoreCase))
                return "DialoguePortraits/nighttrader";
            if (string.Equals(id, "piotrek", StringComparison.OrdinalIgnoreCase))
                return "DialoguePortraits/piotrek";
            if (string.Equals(id, "the_three", StringComparison.OrdinalIgnoreCase))
                return "DialoguePortraits/thethree";
            return "DialoguePortraits/wolf";
        }

        internal static string BonusTag(MerchantProfileConfig merchant)
        {
            return "+" + Mathf.RoundToInt((merchant.SpecialtySellMultiplier - 1f) * 100f) + "%";
        }

        internal static string Specialties(MerchantProfileConfig merchant)
        {
            return merchant.SpecialtyCategories == null || merchant.SpecialtyCategories.Count == 0
                ? "NOTHING"
                : string.Join(", ", merchant.SpecialtyCategories.ToArray()).ToUpperInvariant();
        }

        private static bool IsSpecialty(string typeId, MerchantProfileConfig merchant)
        {
            if (merchant == null || merchant.SpecialtyCategories == null || merchant.SpecialtySellMultiplier <= 1f)
                return false;
            string category = ItemText.Category(typeId);
            foreach (var specialty in merchant.SpecialtyCategories)
            {
                if (string.Equals(specialty, category, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static int RadioLevel(CampaignProfile profile)
        {
            var upgrades = PluginServices.Upgrades;
            if (upgrades != null)
                return upgrades.GetCurrentLevel(profile, RadioUpgradeId);
            return profile.Upgrades != null ? profile.Upgrades.FieldRadioLevel : 0;
        }

        // ---- Pages ----

        protected override void DrawSheets()
        {
            base.DrawSheets();
            _portrait = DarkwoodPortraitView.Create(Sheets, "Portrait", L, 117f, 144f, 108f, false);
        }

        private void Refresh()
        {
            _profile = PluginServices.Coordinator?.CurrentProfile;
            _merchant = _profile != null ? ActiveMerchant(_profile) : null;
            if (_profile == null || PluginServices.TradeService == null)
                SetStatus("TRADING UNAVAILABLE", false);
            Redraw();
        }

        private void PickTab(int index)
        {
            if ((int)_tab == index)
                return;
            DarkwoodAssetBridge.PlayTab();
            _tab = (Tab)index;
            _quantity = 1;
            SetStatus(string.Empty, true);
            Refresh();
            if (UiInput.ControllerMode && _chosen != null)
                Focus(_chosen.Target);
        }

        protected override void Draw()
        {
            _entries = new List<Entry>();
            _chosen = null;
            _part = null;
            _sort = _prepare = _minus = _plus = _batch = null;
            _acts.Clear();
            _stops.Clear();
            Paper.Tabs(Under, 1648f, 84f, TabLabels, (int)_tab, PickTab);
            if (_profile == null || PluginServices.TradeService == null)
            {
                _portrait.StopPortrait();
                return;
            }

            DrawHeader();
            switch (_tab)
            {
                case Tab.Buy:
                    ReadOffers();
                    break;
                case Tab.Sell:
                    ReadGoods();
                    break;
                case Tab.Contracts:
                    ReadContracts();
                    break;
                case Tab.Upgrades:
                    ReadUpgrades();
                    break;
                case Tab.Quests:
                    ReadQuests();
                    break;
            }

            KeepChoice();
            _part = Paper.Layer("Part", Body);
            if (IsTrade)
                DrawWares();
            else
                DrawIndex();
            Mark();
            DrawPart();
            Connect();
        }

        /// <summary>The same one as before, or what has moved up to its place.</summary>
        private void KeepChoice()
        {
            string key;
            int place;
            _picked.TryGetValue(_tab, out key);
            _places.TryGetValue(_tab, out place);
            int at = _entries.FindIndex(one => one.Key == key);
            if (at < 0)
            {
                _quantity = 1;
                at = Mathf.Clamp(place, 0, _entries.Count - 1);
            }

            _chosen = at >= 0 && at < _entries.Count ? _entries[at] : null;
            Remember();
        }

        private void Remember()
        {
            if (_chosen == null)
                return;
            _picked[_tab] = _chosen.Key;
            _places[_tab] = _entries.IndexOf(_chosen);
        }

        /// <summary>Only the mark and the other leaf change. The list keeps its place and the focus.</summary>
        private void Pick(Entry entry)
        {
            if (entry == null || entry == _chosen || _part == null)
                return;
            _chosen = entry;
            _quantity = 1;
            Remember();
            Mark();
            RedrawPart();
        }

        private void Mark()
        {
            SovietUiStyle.Clear(_marks);
            foreach (Entry one in _entries)
            {
                if (one.Line != null)
                    one.Line.SetActive(one != _chosen);
            }

            if (_chosen != null)
                Paper.Ring(_marks, _chosen.Mark.x, _chosen.Mark.y, _chosen.MarkSize.x, _chosen.MarkSize.y, Paper.Red);
        }

        private void RedrawPart()
        {
            string focus = FocusIn(_part);
            SovietUiStyle.Clear(_part);
            _acts.Clear();
            _stops.Clear();
            _minus = _plus = _batch = null;
            DrawPart();
            Connect();
            if (focus == null)
                return;
            InkButton same = Find(focus) ?? _plus ?? _minus ?? _batch ?? _acts.FirstOrDefault() ?? (_chosen != null ? _chosen.Target : null);
            Focus(same);
        }

        private void DrawPart()
        {
            if (_chosen == null)
                return;
            if (IsTrade)
                DrawQuote(_chosen);
            else
                _chosen.Detail(_chosen);
        }

        private void DrawHeader()
        {
            string role = _merchant != null ? _merchant.RoleTag : null;
            _portrait.ShowPortrait(MerchantPortraitPath(_merchant));
            Put(Body, 548f, 161f, MerchantName(_merchant), Paper.Title, Paper.Ink, Side.Left, 316f);
            Put(Body, 548f, 208f, role, Paper.Body, Paper.Grey, Side.Left, 316f);

            var faction = _merchant != null ? FactionStandingPolicy.Find(_merchant.MerchantId) : null;
            int trust = _merchant != null ? MerchantTrustPolicy.GetTrust(_profile, _merchant.MerchantId) : _profile.Standing;
            bool trusted = _merchant != null && MerchantTrustPolicy.IsTrusted(_profile, _merchant.MerchantId);
            Pair(Body, L, 277f, "TRUST " + trust, trusted ? "-10% BUY" : "DISCOUNT AT " + MerchantTrustPolicy.TrustedDiscountThreshold, Paper.Body, Paper.Ink, Paper.Ink);
            if (faction != null)
            {
                int standing = FactionStandingPolicy.GetStanding(_profile, faction.FactionId);
                Pair(Body, L, 323f, faction.ShortName + " REP " + SovietUiStyle.Signed(standing), FactionStandingPolicy.FormatStanceLabel(FactionStandingPolicy.GetStance(standing)), Paper.Body, Paper.Ink, Paper.Ink);
            }

            if (_merchant != null)
                Put(Body, L, 369f, "PAYS " + BonusTag(_merchant) + ": " + Specialties(_merchant), Paper.Body, Paper.Grey, Side.Left, Leaf);
            var next = RadioLevel(_profile) >= 1 ? PluginServices.MerchantRotation?.GetNextMerchant(_profile) : null;
            if (next != null)
                Put(Body, L, 415f, "NEXT: " + MerchantName(next), Paper.Body, Paper.Grey, Side.Left, Leaf);
            Paper.Rule(Body, L, 440f, Leaf);

            Put(Body, R, 166f, TabLabels[(int)_tab], Paper.Title, Paper.Ink, Side.Left, 300f);
            Put(Body, RR, 161f, _profile.Credits + " CR", 2.25f, Paper.Ink, Side.Right, 168f);
            Paper.Rule(Body, R, 185f, Leaf);
        }

        // ---- Wares ----

        private void ReadOffers()
        {
            var trade = PluginServices.TradeService;
            foreach (var one in trade.GetVisibleOffers() ?? new List<TraderOfferEntry>())
            {
                var offer = one;
                if (offer == null)
                    continue;
                string name = ItemText.Name(offer.TypeId);
                string category = ItemText.Category(offer.TypeId);
                _entries.Add(new Entry
                {
                    Key = offer.TypeId,
                    TypeId = offer.TypeId,
                    Title = Times(name, offer.BundleAmount),
                    Place = category,
                    Meta = category + ItemText.Condition(offer.TypeId, offer.InitialDurability, offer.InitialAmmo),
                    Note = offer.Note ?? string.Empty,
                    Price = trade.GetBuyPrice(offer),
                    Most = MaxBuyQuantity,
                    Trade = quantity => Trade(() => trade.BuyOffer(offer.TypeId, quantity), "BOUGHT", name, quantity)
                });
            }
        }

        private void ReadGoods()
        {
            var home = _profile.HomeInventory;
            if (home == null)
                return;
            ReadGoods("STASH", home.Stash);
            ReadGoods("CARRIED", home.PlayerInventory);
            ReadGoods("HOTBAR", home.Hotbar);
            foreach (var container in home.FurnitureContainers ?? new List<HideoutContainerSnapshot>())
            {
                if (container != null)
                    ReadGoods(Storage(container), container.Inventory);
            }
        }

        private void ReadGoods(string place, SerializedInventory inventory)
        {
            if (inventory == null || inventory.Slots == null)
                return;
            var trade = PluginServices.TradeService;
            foreach (var slot in inventory.Slots)
            {
                var item = slot != null ? slot.Item : null;
                if (item == null || string.IsNullOrEmpty(item.TypeId))
                    continue;
                string name = ItemText.Name(item.TypeId), instanceId = item.InstanceId;
                var unit = item.Clone();
                unit.Amount = 1;
                bool issued = item.Origin == ItemOrigin.IssuedRecovery;
                int price = issued ? 0 : _merchant != null ? trade.GetSellPriceForMerchant(unit, _merchant) : trade.GetSellPrice(unit);
                bool bonus = price > 0 && IsSpecialty(item.TypeId, _merchant);
                _entries.Add(new Entry
                {
                    Key = instanceId,
                    TypeId = item.TypeId,
                    Item = item,
                    Title = Times(name, item.Amount),
                    Place = place,
                    Meta = place + " / " + ItemText.Category(item.TypeId) + ItemText.Condition(item),
                    Note = bonus ? "PAYS " + BonusTag(_merchant) : string.Empty,
                    Bonus = bonus ? BonusTag(_merchant) : string.Empty,
                    Stamp = issued ? "ISSUED" : price <= 0 ? "NO VALUE" : null,
                    Price = price,
                    Most = Mathf.Max(1, item.Amount),
                    Trade = quantity => Trade(() => trade.SellItemInstance(instanceId, quantity), "SOLD", name, quantity)
                });
            }
        }

        private static string Storage(HideoutContainerSnapshot container)
        {
            string label = PluginServices.InventoryBridge?.GetContainerDisplayLabel(InventoryOperations.MakeFurnitureKind(container.ContainerId));
            return string.IsNullOrEmpty(label) ? "FURNITURE" : label;
        }

        private void DrawWares()
        {
            bool buying = _tab == Tab.Buy;
            string verb = buying ? "BUY 1" : "SELL 1";
            if (buying)
                Paper.Write(Body, RR, 232f, "CR / BUNDLE", Paper.Body, Paper.Grey, Side.Right);
            else if (PluginServices.Coordinator.Phase == SessionPhase.Hideout && !PluginServices.IsInSiege)
                _sort = Act(Body, "SortStash", RR, 232f, "SORT STASH", Paper.Body, Side.Right, 300f, OnSortStash);
            RectTransform list = Roll(buying ? "Offers" : "Goods", ListX, ListY, 524f, ListHeight);
            _marks = Paper.Layer("Marks", list);
            if (_entries.Count == 0)
            {
                Paper.Write(Body, R, 285f, buying ? "EMPTY" : "NOTHING TO SELL", Paper.Body, Paper.Grey, Side.Left);
                return;
            }

            float top = 0f, verbWidth = Writing.WidthOf(verb, Paper.Body);
            List<float> tops = new List<float>();
            foreach (Entry one in _entries)
            {
                Entry entry = one;
                tops.Add(top);
                float size = Paper.Body, second = Small, b = top + 33f;
                List<string> name = LinesOf(entry.Title, ref size, 302f);
                string place = entry.Bonus.Length > 0 ? entry.Place + "  " + entry.Bonus : entry.Place;
                List<string> under = LinesOf(place, ref second, 268f);
                float down = b + ExtraLine * name.Count;
                float height = RowHeight + ExtraLine * (name.Count - 1 + Mathf.Max(0, under.Count - 1));
                for (int i = 0; i < name.Count; i++)
                    Paper.Write(list, 98f, b + ExtraLine * i, name[i], size, Paper.Ink, Side.Left);
                for (int i = 0; i < under.Count; i++)
                    Paper.Write(list, 98f, down + ExtraLine * i, under[i], second, Paper.Grey, Side.Left);
                entry.Mark = new Vector2(50f, b + 6f + (height - RowHeight) / 2f);
                entry.MarkSize = new Vector2(70f, 66f);
                DrawItem(list, entry, entry.Mark.x, entry.Mark.y, 54f);

                InkButton pick = Paper.Zone(list, "Row_" + entry.Key, 0f, top, 370f, height, 98f, b + ExtraLine * (name.Count - 1) + 6f, Writing.WidthOf(name[name.Count - 1], size), () => Pick(entry));
                entry.Target = pick;
                if (entry.Stamp != null)
                {
                    Paper.Write(list, 504f, down, entry.Stamp, Small, Paper.Grey, Side.Right);
                }
                else
                {
                    bool can = !buying || entry.Price <= _profile.Credits;
                    Put(list, 504f, b, entry.Price.ToString(), Paper.Body, can ? Paper.Ink : Paper.Red, Side.Right, 84f);
                    Paper.Write(list, 504f, down, verb, Paper.Body, can ? Paper.Red : Paper.Grey, Side.Right);
                    if (can)
                    {
                        Paper.Underline(list, 504f - verbWidth, down + 7f, verbWidth, Paper.Red);
                        entry.Target = Paper.Zone(list, "Do_" + entry.Key, 370f, top, 154f, height, 504f - verbWidth, down + 11f, verbWidth, () =>
                        {
                            Pick(entry);
                            entry.Trade(1);
                        });
                    }
                }

                if (entry.Target != pick)
                    pick.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
                // The gamepad has no pointer: what it stands on is what is quoted.
                entry.Target.Entered = () =>
                {
                    if (UiInput.ControllerMode)
                        Pick(entry);
                };
                top += height;
            }

            tops.Add(top);
            Paper.SetHeight(list, Mathf.Max(ListHeight, top));
            Writing range = Paper.Write(Body, R, 232f, string.Empty, Paper.Body, Paper.Grey, Side.Left);
            int count = _entries.Count;
            RowSnap.On(list, tops, RowHeight * 3f, (first, last) => range.Text = first + 1 + "-" + (last + 1) + " / " + count);
        }

        private void DrawQuote(Entry entry)
        {
            bool buying = _tab == Tab.Buy;
            float size = 2.5f, second = Paper.Body;
            List<string> name = LinesOf(entry.Title, ref size, 352f);
            List<string> meta = LinesOf(entry.Meta, ref second, 352f);
            bool crowded = name.Count > 1 || meta.Count > 1;
            DrawItem(_part, entry, 439f, 541f, 92f);
            float y = crowded ? 496f : 522f;
            foreach (string line in name)
            {
                Paper.Write(_part, 512f, y, line, size, Paper.Ink, Side.Left);
                y += ExtraLine;
            }

            y = crowded ? 568f : 570f;
            foreach (string line in meta)
            {
                Paper.Write(_part, 512f, y, line, second, Paper.Grey, Side.Left);
                y += ExtraLine;
            }

            Put(_part, L, crowded ? 642f : 633f, entry.Note, Paper.Body, Paper.Grey, Side.Left, Leaf);
            Paper.Rule(_part, L, 663f, Leaf);
            if (entry.Stamp != null)
            {
                Paper.Write(_part, L, 718f, entry.Stamp, Paper.Body, Paper.Grey, Side.Left);
                return;
            }

            _quantity = Mathf.Clamp(_quantity, 1, entry.Most);
            long total = (long)entry.Price * _quantity;
            bool can = !buying || total <= _profile.Credits;
            Pair(_part, L, 718f, buying ? "BUNDLE" : "UNIT", entry.Price + " CR", Paper.Body, Paper.Ink, Paper.Ink);
            Paper.Write(_part, L, 785f, "QUANTITY", Paper.Body, Paper.Ink, Side.Left);
            _minus = Sign("Minus", 652f, "-", _quantity > 1, -1);
            Paper.Write(_part, 738f, 785f, _quantity.ToString(), 2.5f, Paper.Ink, Side.Center);
            _plus = Sign("Plus", 832f, "+", _quantity < entry.Most, 1);
            Paper.Rule(_part, L, 818f, Leaf);
            Pair(_part, L, 878f, "TOTAL", total + " CR", 2.5f, Paper.Ink, can ? Paper.Ink : Paper.Red);
            if (can)
                _batch = Act(_part, "Batch", L, 952f, (buying ? "BUY X" : "SELL X") + _quantity, 2.5f, Side.Left, Leaf, () => entry.Trade(_quantity));
            else
                Paper.Write(_part, L, 952f, "NOT ENOUGH CREDITS", Paper.Body, Paper.Grey, Side.Left);
        }

        private InkButton Sign(string name, float x, string sign, bool can, int change)
        {
            Paper.Write(_part, x, 785f, sign, 3f, can ? Paper.Red : Paper.Grey, Side.Center);
            if (!can)
                return null;
            Paper.Underline(_part, x - 8f, 792f, 16f, Paper.Red);
            return Paper.Zone(_part, name, x - 32f, 741f, 64f, 64f, x - 9f, 797f, 18f, () =>
            {
                _quantity += change;
                RedrawPart();
            });
        }

        // ---- Index ----

        private void DrawIndex()
        {
            _marks = Paper.Layer("Marks", Body);
            float pitch = _tab == Tab.Contracts ? 156f : _tab == Tab.Quests ? 125f : 64f, b = 496f;
            // Below the upgrades is the treatment.
            if (_tab == Tab.Upgrades)
                pitch = Mathf.Min(pitch, 262f / Mathf.Max(1, _entries.Count - 1));
            if (_entries.Count == 0)
                Paper.Write(Body, L, b, "NO " + TabLabels[(int)_tab], Paper.Body, Paper.Grey, Side.Left);
            foreach (Entry one in _entries)
            {
                Entry entry = one;
                bool single = entry.Under.Length == 0;
                float room = single ? 342f : Leaf, size = SizeFor(entry.Title, Paper.Body, room), wide = Writing.WidthOf(entry.Title, size);
                Paper.Write(Body, L, b, entry.Title, size, Paper.Ink, Side.Left);
                entry.Line = Paper.Underline(Body, L, b + 7f, wide, Paper.Ink).gameObject;
                Paper.Write(Body, LR, single ? b : b + 44f, entry.Value, Small, Paper.Ink, Side.Right);
                if (!single)
                    Put(Body, L, b + 44f, entry.Under, Small, Paper.Grey, Side.Left, 360f);
                if (entry.Priority)
                    Paper.Write(Body, LR, b + 88f, "PRIORITY", Small, Paper.Red, Side.Right);
                entry.Mark = new Vector2(L + wide / 2f, b - 11f);
                entry.MarkSize = new Vector2(wide + 28f, 46f);
                entry.Target = Paper.Zone(Body, "Entry_" + entry.Key, 366f, b - 36f, 512f, pitch, L, b + 11f, wide, () => Pick(entry));
                entry.Target.Entered = () =>
                {
                    if (UiInput.ControllerMode)
                        Pick(entry);
                };
                b += pitch;
            }
        }

        /// <summary>Between the heading and the verbs of the right leaf. It becomes a roll when it does not fit there.</summary>
        private void DrawBlocks(Func<Transform, float, float, float> draw)
        {
            RectTransform blocks = Paper.Layer("Blocks", _part);
            float last = draw(blocks, 0f, 0f);
            if (last <= DetailBottom)
                return;
            SovietUiStyle.Clear(blocks);
            RectTransform roll = Paper.Roll(blocks, "Detail", 1028f, 331f, 516f, 558f);
            draw(roll, 1028f, 331f);
            float height = last - 331f + 20f;
            Paper.SetHeight(roll, height);
            const float step = 2f * Pitch;
            for (float y = 0f; y < height; y += step)
                _stops.Add(Paper.Zone(roll, "Stop" + _stops.Count, 0f, y, 500f, Mathf.Min(step, height - y), 0f, 0f, 0f, null));
        }

        // ---- Contracts ----

        private static void DrawItem(Transform to, Entry entry, float x, float y, float room)
        {
            if (entry.Item != null)
                Paper.Item(to, entry.Item, x, y, room);
            else
                Paper.Item(to, entry.TypeId, x, y, room);
        }

        private void ReadContracts()
        {
            foreach (var entry in ContractText.Active(_profile))
            {
                var definition = ContractText.Definition(entry);
                string reason;
                bool ready = ContractText.CanTurnIn(_profile, entry, out reason);
                var contract = entry;
                _entries.Add(new Entry
                {
                    Key = entry.InstanceId,
                    Title = (definition != null ? definition.Title : entry.ContractId).ToUpperInvariant(),
                    Under = Issuer(definition) ?? " ",
                    Value = ContractText.Progress(_profile, entry, ready) + "/" + entry.Target,
                    Priority = definition != null && definition.OneTime,
                    Detail = one => DrawContract(one, contract, definition, ready, reason)
                });
            }
        }

        private static string Issuer(ContractDefinition definition)
        {
            string name = string.IsNullOrEmpty(definition?.IssuerMerchantId) ? null : PluginServices.Catalog?.FindMerchant(definition.IssuerMerchantId)?.DisplayName;
            return string.IsNullOrEmpty(name) ? null : name.ToUpperInvariant();
        }

        private void DrawContract(Entry entry, ContractProgressEntry contract, ContractDefinition definition, bool ready, string reason)
        {
            string issuer = Issuer(definition);
            Put(_part, R, 252f, entry.Title, 2.5f, Paper.Ink, Side.Left, Leaf);
            Pair(_part, R, 305f, issuer != null ? "ISSUER: " + issuer : string.Empty, entry.Priority ? "PRIORITY" : string.Empty, Paper.Body, Paper.Grey, Paper.Red);
            DrawBlocks((parent, x, y) =>
            {
                bool delivers = definition != null && definition.Kind == ContractObjectiveKind.DeliverItems;
                float left = delivers ? 1146f : R;
                if (delivers)
                    Paper.Item(parent, definition.TargetItemTypeId, 1081f - x, 395f - y, 76f);
                float at = Paragraph(parent, left - x, 389f - y, ContractText.Objective(contract), Paper.Body, Paper.Ink, RR - left, Pitch) - Pitch + 48f;
                Paper.Write(parent, left - x, at, entry.Value, Paper.Body, Paper.Ink, Side.Left);
                float rule = Mathf.Max(480f - y, at + 43f);
                Paper.Rule(parent, R - x, rule, Leaf);
                Paper.Write(parent, R - x, rule + 59f, "REWARD", Paper.Body, Paper.Grey, Side.Left);
                float last = rule + 108f;
                List<string> rewards = Rewards(definition);
                for (int i = 0; i < rewards.Count; i++)
                {
                    last = rule + (i == 0 ? 108f : i == 1 ? 153f : 191f + Pitch * (i - 2));
                    Put(parent, R - x, last, rewards[i], Paper.Body, Paper.Ink, Side.Left, Leaf);
                }

                rule = last + 37f;
                Paper.Rule(parent, R - x, rule, Leaf);
                if (ready || string.IsNullOrEmpty(reason))
                    return rule + y;
                return Paragraph(parent, R - x, rule + 58f, reason, Small, Paper.Grey, Leaf, Pitch) - Pitch + y;
            });

            string instanceId = contract.InstanceId;
            int cost = PluginServices.Catalog?.Contracts != null ? PluginServices.Catalog.Contracts.RerollCost : 50;
            Verb("TurnIn", R, "TURN IN", Paper.Body, Side.Left, ready, () => Request(c => c.RequestTurnInContract(instanceId), p => HasContract(p, instanceId), "CONTRACT CLOSED: " + entry.Title, "TURN-IN REFUSED", true));
            Verb("Reroll", RR, "REROLL (" + cost + " CR)", Paper.Body, Side.Right, !entry.Priority && !contract.Completed && _profile.Credits >= cost,
                () => Request(c => c.RequestRerollContract(instanceId), p => HasContract(p, instanceId), "CONTRACT REPLACED (-" + cost + " CR)", "REROLL REFUSED"));
        }

        /// <summary>At the foot of the right leaf. Grey if it cannot be done.</summary>
        private void Verb(string name, float x, string text, float size, Side side, bool can, Action onClick, float y = 957f)
        {
            if (can)
                _acts.Add(Act(_part, name, x, y, text, size, side, Leaf, onClick));
            else
                Paper.Write(_part, x, y, text, size, Paper.Grey, side);
        }

        private static string HasContract(CampaignProfile profile, string instanceId)
        {
            return ContractText.Active(profile).Exists(e => e.InstanceId == instanceId).ToString();
        }

        /// <summary>One line each: credits, what others think of it, the item.</summary>
        private static List<string> Rewards(ContractDefinition definition)
        {
            List<string> lines = new List<string>();
            if (definition == null)
                return new List<string> { "UNKNOWN" };
            lines.Add(definition.RewardCredits + " CR");
            if (definition.RewardStanding != 0)
            {
                string signed = SovietUiStyle.Signed(definition.RewardStanding), issuer = Issuer(definition);
                lines.Add((issuer != null ? signed + " " + issuer + " TRUST   " : string.Empty) + signed + " RENOWN");
            }

            if (!string.IsNullOrEmpty(definition.BonusItemTypeId) && definition.BonusItemAmount > 0)
                lines.Add(definition.BonusItemAmount + "X " + ItemText.Name(definition.BonusItemTypeId));
            return lines;
        }

        // ---- Quests ----

        private void ReadQuests()
        {
            if (PluginServices.Questlines == null)
                return;
            foreach (string merchantId in QuestMerchants)
            {
                try
                {
                    ReadQuest(merchantId);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("[Quartermaster] Reading the quests of " + merchantId + " failed: " + ex);
                }
            }
        }

        private void ReadQuest(string merchantId)
        {
            var merchant = PluginServices.Catalog?.FindMerchant(merchantId);
            string name = merchant != null && !string.IsNullOrEmpty(merchant.DisplayName)
                ? merchant.DisplayName.ToUpperInvariant()
                : merchantId.Replace('_', ' ').ToUpperInvariant();
            var steps = QuestSteps(merchantId);
            MerchantQuestProgress state;
            var step = PluginServices.Questlines.GetActiveStep(_profile, merchantId, out state);
            var contract = step?.Contract;
            if (contract == null)
            {
                bool done = steps.Count > 0;
                string title = done ? "ALL QUESTS COMPLETE" : "NO QUESTS", count = done ? steps.Count + "/" + steps.Count : string.Empty;
                _entries.Add(new Entry
                {
                    Key = merchantId,
                    Title = title,
                    Under = name,
                    Value = count,
                    Detail = one =>
                    {
                        Put(_part, R, 252f, title, 2.5f, Paper.Ink, Side.Left, Leaf);
                        Pair(_part, R, 305f, name, done ? count + " STEPS" : string.Empty, Paper.Body, Paper.Grey, Paper.Grey);
                    }
                });
                return;
            }

            string reason;
            bool ready = PluginServices.Questlines.CanClaim(_profile, _profile.HomeInventory, merchantId, out reason);
            int target = Mathf.Max(1, contract.TargetCount);
            int number = steps.FindIndex(s => s?.Contract != null && string.Equals(s.Contract.ContractId, contract.ContractId, StringComparison.Ordinal)) + 1;
            _entries.Add(new Entry
            {
                Key = merchantId,
                Title = contract.Title.ToUpperInvariant(),
                Under = name,
                Value = QuestProgress(_profile, contract, state, target, ready) + "/" + target,
                Detail = one => DrawQuest(one, step, merchantId, number > 0 ? "STEP " + number + " OF " + steps.Count : string.Empty, ready, ready ? string.Empty : reason ?? string.Empty)
            });
        }

        private void DrawQuest(Entry entry, QuestlineStepDefinition step, string merchantId, string number, bool ready, string reason)
        {
            var contract = step.Contract;
            Put(_part, R, 252f, entry.Title, 2.5f, Paper.Ink, Side.Left, Leaf);
            Pair(_part, R, 305f, entry.Under, number, Paper.Body, Paper.Grey, Paper.Grey);
            List<string> rewards = QuestRewards(step, merchantId), unlocks = Fitting(Unlocks(contract.GrantsFlag), Leaf);
            string state = ready ? "COMPLETE" : "PROGRESS";
            List<string> objective = Paper.Wrap(contract.Description, Paper.Body, Leaf);
            bool plain = reason.Length == 0 && objective.Count <= 3 && rewards.Count <= 2 && unlocks.Count <= 2;
            if (plain)
            {
                Paragraph(_part, R, 386f, contract.Description, Paper.Body, Paper.Ink, Leaf, Pitch);
                Pair(_part, R, 527f, state, entry.Value, Paper.Body, Paper.Ink, Paper.Ink);
                Paper.Rule(_part, R, 555f, Leaf);
                Group(_part, R, 612f, 659f, 50f, "REWARD", rewards);
                Group(_part, R, 780f, 827f, Pitch, "UNLOCKS", unlocks);
                Paper.Rule(_part, R, 901f, Leaf);
            }
            else
            {
                DrawBlocks((parent, x, y) =>
                {
                    const float pitch = 36f;
                    float left = R - x, at = Paragraph(parent, left, 358f - y, contract.Description, Paper.Body, Paper.Ink, Leaf, pitch);
                    Pair(parent, left, at, state, entry.Value, Paper.Body, Paper.Ink, Paper.Ink);
                    Paper.Rule(parent, left, at + 18f, Leaf);
                    at += 18f + 46f;
                    if (rewards.Count > 0)
                        at = Group(parent, left, at, at + pitch, pitch, "REWARD", rewards);
                    if (unlocks.Count > 0)
                        at = Group(parent, left, at, at + pitch, pitch, "UNLOCKS", unlocks);
                    if (reason.Length > 0)
                        at = Paragraph(parent, left, at, reason, Small, Paper.Grey, Leaf, pitch);
                    return at - pitch + y;
                });
            }

            Verb("Claim", R, "CLAIM", 2.5f, Side.Left, ready, () => OnClaimQuest(merchantId, contract.ContractId, entry.Title), 961f);
        }

        /// <summary>A grey word and lines under it. The y that the next line would have.</summary>
        private static float Group(Transform parent, float x, float y, float first, float pitch, string name, List<string> lines)
        {
            if (lines.Count == 0)
                return y;
            Paper.Write(parent, x, y, name, Paper.Body, Paper.Grey, Side.Left);
            foreach (string line in lines)
            {
                Put(parent, x, first, line, Paper.Body, Paper.Ink, Side.Left, Leaf);
                first += pitch;
            }

            return first;
        }

        private static List<QuestlineStepDefinition> QuestSteps(string merchantId)
        {
            var line = PluginServices.Catalog?.Questlines?.Questlines?.Find(q =>
                q != null && string.Equals(q.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase));
            return line?.Steps ?? new List<QuestlineStepDefinition>();
        }

        private static int QuestProgress(CampaignProfile profile, ContractDefinition contract, MerchantQuestProgress state, int target, bool ready)
        {
            if (ready)
                return target;
            int progress = state != null ? state.Progress : 0;
            if (contract.Kind == ContractObjectiveKind.DeliverItems && profile.HomeInventory != null)
                progress = Mathf.Max(progress, ItemText.CountOwned(contract.TargetItemTypeId, InventoryOperations.EnumerateStorageInventories(profile.HomeInventory)));
            return Mathf.Clamp(progress, 0, target);
        }

        /// <summary>Money and standing on the first line, things on lines of their own. Empty for a step that only unlocks something.</summary>
        private static List<string> QuestRewards(QuestlineStepDefinition step, string merchantId)
        {
            var contract = step.Contract;
            var first = new List<string>();
            var lines = new List<string>();
            if (contract.RewardCredits > 0)
                first.Add(contract.RewardCredits + " CR");
            // A quest always earns a known merchant's trust, even when its content lists none.
            int trustEarned = MerchantTrustPolicy.IsKnownMerchant(merchantId) ? Math.Max(1, contract.RewardStanding) : Math.Max(0, contract.RewardStanding);
            if (trustEarned > 0)
                first.Add("+" + trustEarned + " TRUST");
            if (contract.RewardStanding > 0)
                first.Add("+" + contract.RewardStanding + " RENOWN");
            if (first.Count > 0)
                lines.Add(string.Join(" ", first.ToArray()));
            if (step.RewardRawEssence > 0)
                lines.Add("+" + step.RewardRawEssence + " RAW ESSENCE");
            if (!string.IsNullOrEmpty(contract.BonusItemTypeId) && contract.BonusItemAmount > 0)
                lines.Add(contract.BonusItemAmount + "X " + ItemText.Name(contract.BonusItemTypeId));
            return lines;
        }

        /// <summary>What a campaign flag opens up, read from the content that requires it.</summary>
        private static List<string> Unlocks(string flag)
        {
            if (string.IsNullOrEmpty(flag))
                return new List<string>();
            var parts = new List<string>();
            var catalog = PluginServices.Catalog;
            foreach (var raid in catalog?.Raids?.Raids ?? new List<RaidDefinition>())
            {
                if (raid?.UnlockRequiredFlags != null && raid.UnlockRequiredFlags.Contains(flag))
                    parts.Add(raid.DisplayName.ToUpperInvariant());
            }
            foreach (var merchant in catalog?.Merchants?.Merchants ?? new List<MerchantProfileConfig>())
            {
                if (merchant?.Offers == null)
                    continue;
                foreach (var offer in merchant.Offers)
                {
                    if (offer != null && offer.RequiredFlag == flag)
                        parts.Add(ItemText.Name(offer.TypeId).ToUpperInvariant() + " AT " + MerchantName(merchant));
                }
            }
            if (parts.Count == 0)
                parts.Add(flag.Replace('_', ' ').ToUpperInvariant());
            return parts;
        }

        private void OnClaimQuest(string merchantId, string stepId, string title)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _asking = true;
            try
            {
                var result = coordinator.RequestClaimQuestStep(merchantId, stepId);
                // A claim that was saved but could not be shown succeeds and still leaves an error.
                bool ok = result.Success && string.IsNullOrEmpty(coordinator.LastError);
                string message = ok || !result.Success ? result.Message : coordinator.LastError;
                if (ok)
                    DarkwoodAssetBridge.PlayConfirm();
                SetStatus(string.IsNullOrEmpty(message) ? (ok ? "QUEST COMPLETE: " + title : "CLAIM REFUSED") : message.ToUpperInvariant(), ok);
            }
            catch (Exception ex)
            {
                SetStatus("CLAIM FAILED: " + ex.Message.ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Claiming a quest reward failed: " + ex);
            }
            finally
            {
                _asking = false;
            }

            Refresh();
        }

        // ---- Upgrades ----

        private void ReadUpgrades()
        {
            DrawTreatment();
            var service = PluginServices.Upgrades;
            foreach (var one in service?.GetDefinitions() ?? new List<HideoutUpgradeDefinition>())
            {
                var definition = one;
                if (definition == null)
                    continue;
                int level = service.GetCurrentLevel(_profile, definition.UpgradeId);
                _entries.Add(new Entry
                {
                    Key = definition.UpgradeId,
                    Title = definition.DisplayName.ToUpperInvariant(),
                    Value = "LV " + level + "/" + definition.MaxLevel,
                    Detail = entry => DrawUpgrade(entry, service, definition, level)
                });
            }
        }

        private void DrawUpgrade(Entry entry, IHideoutUpgradeService service, HideoutUpgradeDefinition definition, int level)
        {
            Put(_part, R, 245f, entry.Title, 2.25f, Paper.Ink, Side.Left, 344f);
            Put(_part, RR, 245f, entry.Value, Paper.Body, Paper.Ink, Side.Right, 124f);
            var current = FindLevel(definition, level);
            var next = level >= definition.MaxLevel ? null : FindLevel(definition, level + 1);
            string now = "NOW: " + (current != null ? current.Description : "NO BONUS");
            if (next == null)
            {
                Paragraph(_part, R, 307f, now, Small, Paper.Grey, Leaf, Pitch);
                Paper.Write(_part, R, 960f, "MAXED", Paper.Body, Paper.Grey, Side.Left);
                return;
            }

            string reason, then = "NEXT: " + next.Description;
            bool allowed = service.CanUpgrade(_profile, definition.UpgradeId, out reason);
            reason = allowed ? string.Empty : reason ?? string.Empty;
            int materials = next.Materials != null ? next.Materials.Count(one => one != null) : 0;
            float more = 52f * Mathf.Max(0, materials - 3), pitch = Pitch, gap = 17f;
            int nowLines = Paper.Wrap(now, Small, Leaf).Count, nextLines = Paper.Wrap(then, Small, Leaf).Count, reasonLines = Paper.Wrap(reason, Small, Leaf).Count;
            Func<float> from = () => Mathf.Max(540f, 307f + pitch * (nowLines + nextLines) + 2f * gap);
            if (reasonLines > 0 && from() + more + 255f + pitch * (reasonLines - 1) > 908f)
            {
                pitch = 34f;
                gap = 12f;
            }

            float y = Paragraph(_part, R, 307f, now, Small, Paper.Grey, Leaf, pitch) + gap;
            Paragraph(_part, R, y, then, Small, Paper.Ink, Leaf, pitch);
            y = from();
            Paper.Rule(_part, R, y - 25f, Leaf);
            Pair(_part, R, y + 22f, "COST", next.Credits + " CR", Paper.Body, Paper.Ink, _profile.Credits >= next.Credits ? Paper.Ink : Paper.Red, 2.25f);
            float m = y + 82f;
            var home = _profile.HomeInventory ?? new HomeInventorySnapshot();
            foreach (var material in next.Materials ?? new List<RecipeIngredientSpec>())
            {
                if (material == null)
                    continue;
                int owned = ItemText.CountOwned(material.TypeId, InventoryOperations.EnumerateAllInventories(home));
                Paper.Item(_part, material.TypeId, 1068f, m - 10f, 40f);
                Put(_part, 1114f, m, ItemText.Name(material.TypeId), Paper.Body, Paper.Ink, Side.Left, 304f);
                Put(_part, RR, m, owned + "/" + material.Amount, Paper.Body, owned >= material.Amount ? Paper.Ink : Paper.Red, Side.Right, 98f);
                m += 52f;
            }

            Paper.Rule(_part, R, y + 214f + more, Leaf);
            Paragraph(_part, R, y + 255f + more, reason, Small, Paper.Grey, Leaf, pitch);
            Verb("Upgrade", R, "UPGRADE", 2.5f, Side.Left, allowed, () => Request(c => c.RequestPurchaseUpgrade(definition.UpgradeId), p => UpgradeLevel(p, definition.UpgradeId), entry.Title + " NOW LV " + (level + 1), "UPGRADE REFUSED", true), 960f);
        }

        private void DrawTreatment()
        {
            var service = PluginServices.Upgrades;
            int level = service != null ? service.GetCurrentLevel(_profile, MedUpgradeId) : _profile.Upgrades != null ? _profile.Upgrades.MedStationLevel : 0;
            bool prepared = IsTreatmentPrepared(_profile);
            var modifiers = HideoutPower.Modifiers(_profile);
            int cost = HideoutPower.Cost(_profile, HideoutPower.TreatmentCost);
            string refusal = level < 1 || prepared ? null : HideoutPower.PowerRefusal(_profile, cost)
                ?? HideoutPower.Refusal(PluginServices.HideoutActions?.QuotePrepareEmergencyTreatment(_profile));
            float size = Least;
            List<string> lines = refusal != null ? LinesOf(refusal, ref size, Leaf) : new List<string>();
            bool tight = lines.Count > 1;
            Paper.Rule(Body, L, 790f, Leaf);
            Put(Body, L, tight ? 829f : 843f, "EMERGENCY TREATMENT", 2.25f, Paper.Ink, Side.Left, Leaf);
            Put(Body, L, tight ? 866f : 894f, "TRIGGERS AT " + Percent(modifiers.EmergencyTriggerHealthFraction) + " HP, HEALS +" + Percent(modifiers.EmergencyHealFraction), Small, Paper.Grey, Side.Left, Leaf);
            string verb = "PREPARE (" + cost + " FUEL)";
            if (level < 1 || prepared)
            {
                Put(Body, L, 953f, prepared ? "PREPARED FOR NEXT RAID" : "LOCKED - MED STATION LV 1", Paper.Body, prepared ? Paper.Ink : Paper.Grey, Side.Left, Leaf);
                return;
            }

            if (refusal == null)
            {
                _prepare = Act(Body, "Prepare", L, 953f, verb, Paper.Body, Side.Left, Leaf,
                    () => Request(c => c.RequestPrepareEmergencyTreatment(), p => IsTreatmentPrepared(p).ToString(), "EMERGENCY TREATMENT PREPARED (-" + cost + " FUEL)", "TREATMENT REFUSED", true));
                return;
            }

            Paper.Write(Body, L, tight ? 904f : 935f, verb, Paper.Body, Paper.Grey, Side.Left);
            for (int i = 0; i < lines.Count; i++)
                Paper.Write(Body, L, (tight ? 940f : 975f) + 34f * i, lines[i], size, Paper.Grey, Side.Left);
        }

        private static bool IsTreatmentPrepared(CampaignProfile profile)
        {
            return profile != null && profile.Hideout != null && profile.Hideout.PreparedEmergencyTreatment;
        }

        private static string Percent(float fraction)
        {
            return Mathf.RoundToInt(fraction * 100f) + "%";
        }

        private static UpgradeLevelCost FindLevel(HideoutUpgradeDefinition definition, int level)
        {
            return definition.Levels != null ? definition.Levels.Find(l => l != null && l.Level == level) : null;
        }

        private static string UpgradeLevel(CampaignProfile profile, string upgradeId)
        {
            return PluginServices.Upgrades != null ? PluginServices.Upgrades.GetCurrentLevel(profile, upgradeId).ToString() : string.Empty;
        }

        // ---- Repairs, shared with the field radio ----

        internal static string DescribeDamage(FixtureBaselineSpec spec, HideoutFortificationRecord fixture, float barricadeHpMultiplier)
        {
            if (fixture == null)
                return string.Empty;
            var parts = new List<string>();
            if (fixture.DoorDestroyed)
            {
                if (!spec.InitiallyDestroyed)
                    parts.Add("DOOR DESTROYED");
            }
            else if (fixture.DoorHealth < fixture.MaxDoorHealth)
            {
                parts.Add("DOOR " + fixture.DoorHealth + "/" + fixture.MaxDoorHealth);
            }
            if (fixture.Barricaded)
            {
                int targetMax = Math.Max(fixture.MaxBarricadeHealth,
                    HideoutFortificationCatalog.ComputeMaxBarricadeHealth(fixture.Kind, barricadeHpMultiplier));
                if (fixture.BarricadeHealth < targetMax)
                    parts.Add("BARRICADE " + fixture.BarricadeHealth + "/" + targetMax);
            }
            return string.Join("   ", parts.ToArray());
        }

        internal static string FixtureState(CampaignProfile profile, string fixtureId)
        {
            var fixture = HideoutFortificationCatalog.ResolveEffective(profile?.Hideout, fixtureId);
            return fixture == null ? string.Empty : fixture.DoorHealth + "/" + fixture.BarricadeHealth + "/" + fixture.Barricaded + "/" + fixture.DoorDestroyed;
        }

        internal static string RepairRefusal(CampaignProfile profile, string fixtureId)
        {
            var service = PluginServices.HideoutActions;
            if (service == null)
                return "REPAIRS UNAVAILABLE";
            try
            {
                var quote = service.QuoteRepairFixture(profile, profile.HomeInventory, fixtureId);
                return quote == null ? "REPAIRS UNAVAILABLE" : HideoutPower.Refusal(quote);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Quartermaster] Quoting the repair of " + fixtureId + " failed: " + ex.Message);
                return "REPAIRS UNAVAILABLE";
            }
        }

        // ---- Gamepad ----

        private void Connect()
        {
            InkButton slip = Find("Tab" + TabLabels[(int)_tab]), chosen = _chosen != null ? _chosen.Target : null;
            InkButton quote = _plus ?? _minus ?? _batch, first = _stops.FirstOrDefault() ?? _acts.FirstOrDefault(), below = _prepare ?? CloseButton;
            for (int i = 0; i < _entries.Count; i++)
            {
                InkButton up = i > 0 ? _entries[i - 1].Target : _sort, down = i + 1 < _entries.Count ? _entries[i + 1].Target : below;
                if (IsTrade)
                    Lead(_entries[i].Target, up, down, quote, slip);
                else
                    Lead(_entries[i].Target, up, down, null, first ?? slip);
            }

            InkButton last = _entries.Count > 0 ? _entries[_entries.Count - 1].Target : null;
            Lead(_sort, null, _entries.Count > 0 ? _entries[0].Target : CloseButton, quote, slip);
            Lead(_prepare, last, CloseButton, null, first ?? slip);
            Lead(_minus, null, _batch ?? CloseButton, null, _plus ?? chosen);
            Lead(_plus, null, _batch ?? CloseButton, _minus, chosen);
            Lead(_batch, _plus ?? _minus, CloseButton, null, chosen);
            for (int i = 0; i < _stops.Count; i++)
                Lead(_stops[i], i > 0 ? _stops[i - 1] : null, i + 1 < _stops.Count ? _stops[i + 1] : _acts.FirstOrDefault() ?? CloseButton, chosen, slip);
            for (int i = 0; i < _acts.Count; i++)
                Lead(_acts[i], _stops.LastOrDefault(), CloseButton, i > 0 ? _acts[i - 1] : chosen, i + 1 < _acts.Count ? _acts[i + 1] : slip);
            for (int i = 0; i < TabLabels.Length; i++)
            {
                Lead(Find("Tab" + TabLabels[i]), i > 0 ? Find("Tab" + TabLabels[i - 1]) : null, i + 1 < TabLabels.Length ? Find("Tab" + TabLabels[i + 1]) : CloseButton, chosen, null);
            }

            Lead(CloseButton, _prepare ?? chosen ?? slip, null, _batch ?? chosen, slip);
        }

        // ---- Requests ----

        private void Request(Action<IRaidCoordinator> request, Func<CampaignProfile, string> probe, string success, string refused, bool confirmSound = false)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _asking = true;
            try
            {
                string before = probe(coordinator.CurrentProfile);
                request(coordinator);
                bool changed = probe(coordinator.CurrentProfile) != before;
                if (changed && confirmSound)
                    DarkwoodAssetBridge.PlayConfirm();
                string error = coordinator.LastError;
                SetStatus(changed ? success : string.IsNullOrEmpty(error) ? refused : error.ToUpperInvariant(), changed);
            }
            catch (Exception ex)
            {
                SetStatus((refused + ": " + ex.Message).ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Request failed: " + ex);
            }
            finally
            {
                _asking = false;
            }

            Refresh();
        }

        private void OnSortStash()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            _asking = true;
            try
            {
                var result = coordinator.RequestSortStash();
                // A sort that was saved but could not be shown succeeds and still leaves an error.
                bool ok = result.Success && string.IsNullOrEmpty(coordinator.LastError);
                string message = ok || !result.Success ? result.Feedback : coordinator.LastError;
                if (ok)
                    DarkwoodAssetBridge.PlayConfirm();
                SetStatus(string.IsNullOrEmpty(message) ? (ok ? "STASH SORTED" : "SORT REFUSED") : message.ToUpperInvariant(), ok);
            }
            catch (Exception ex)
            {
                SetStatus("SORT FAILED: " + ex.Message.ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Sorting the stash failed: " + ex);
            }
            finally
            {
                _asking = false;
            }

            Refresh();
        }

        private void Trade(Func<TradeResult> execute, string verb, string name, int quantity)
        {
            _asking = true;
            try
            {
                var result = execute();
                if (result == null)
                {
                    SetStatus("NO ANSWER FROM " + MerchantName(_merchant), false);
                }
                else if (result.Success)
                {
                    _quantity = 1;
                    DarkwoodAssetBridge.PlayConfirm();
                    SetStatus(verb + " " + name.ToUpperInvariant() + (quantity > 1 ? " x" + quantity : string.Empty) + " (" + SovietUiStyle.Signed(result.CreditsDelta) + " CR)", true);
                }
                else
                {
                    SetStatus(string.IsNullOrEmpty(result.Message) ? "REFUSED" : result.Message.ToUpperInvariant(), false);
                }
            }
            catch (Exception ex)
            {
                SetStatus("TRADE FAILED: " + ex.Message.ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Trade failed: " + ex);
            }
            finally
            {
                _asking = false;
            }

            Refresh();
        }
    }
}
