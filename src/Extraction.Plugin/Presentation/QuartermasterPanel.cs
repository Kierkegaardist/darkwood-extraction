using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Merchant and hideout dossier: trade, contracts, station upgrades and the call-in radio.</summary>
    internal sealed class QuartermasterPanel
    {
        private enum Tab
        {
            Buy = 0,
            Sell = 1,
            Contracts = 2,
            Upgrades = 3,
            Radio = 4
        }

        private const float Width = 1320f;
        private const float RowHeight = 62f;
        private const int MaxBuyQuantity = 20;
        private const int CallInRadioLevel = 2;
        private const string RadioUpgradeId = "field_radio";

        private static readonly string[] TabLabels = { "BUY", "SELL", "CONTRACTS", "UPGRADES", "RADIO" };

        private readonly GameObject _root;
        private readonly Text _title;
        private readonly Text _specialty;
        private readonly Text _next;
        private readonly Text _credits;
        private readonly Text _standing;
        private readonly Text _status;
        private readonly RectTransform _rows;
        private readonly UButton[] _tabs = new UButton[TabLabels.Length];
        private readonly Dictionary<string, int> _quantities = new Dictionary<string, int>(StringComparer.Ordinal);
        private Tab _tab;

        internal QuartermasterPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Quartermaster", parent, new Vector2(Width, 920f), "SUPPLY LEDGER", "FORM 31 / COPY 2\nMERCHANT DOSSIER");
            _root = card.gameObject;
            _title = card.Find("Title").GetComponent<Text>();

            _specialty = SovietUiStyle.CreateText("Specialty", card, string.Empty, 18, SovietUiStyle.Olive, TextAnchor.MiddleLeft, FontStyle.Bold);
            _specialty.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_specialty.rectTransform, 40f, 90f, 790f, 26f);
            _next = SovietUiStyle.CreateText("Next", card, string.Empty, 16, SovietUiStyle.InkFaded, TextAnchor.MiddleLeft, FontStyle.Bold);
            _next.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_next.rectTransform, 40f, 117f, 790f, 24f);

            _credits = SovietUiStyle.CreateText("Credits", card, string.Empty, 24, SovietUiStyle.Ink, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(_credits.rectTransform, 850f, 88f, 430f, 30f);
            _standing = SovietUiStyle.CreateText("Standing", card, string.Empty, 18, SovietUiStyle.Olive, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(_standing.rectTransform, 850f, 118f, 430f, 24f);

            for (int i = 0; i < TabLabels.Length; i++)
            {
                var tab = (Tab)i;
                _tabs[i] = SovietUiStyle.CreateButton(TabLabels[i] + "Tab", card, TabLabels[i], 21, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => SetTab(tab));
                SovietUiStyle.TopLeft((RectTransform)_tabs[i].transform, 40f + i * 250f, 150f, 240f, 46f);
            }

            _rows = SovietUiStyle.CreateScrollArea("Rows", card, 40f, 206f, Width - 80f, 608f, 3f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 19, SovietUiStyle.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
            _status.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 828f, 1030f, 48f);
            var close = SovietUiStyle.CreateButton("Close", card, "[CLOSE]", 19, SovietUiStyle.Newsprint, SovietUiStyle.Ink, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, 1090f, 828f, 190f, 48f);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _tabs[(int)_tab].gameObject; }
        }

        internal void Show()
        {
            // Shown again while open is a refresh: the reader keeps their tab, scroll position and status.
            if (IsVisible)
            {
                Refresh();
                return;
            }
            _quantities.Clear();
            _root.SetActive(true);
            SetStatus(string.Empty, true);
            SetTab(Tab.Buy);
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        /// <summary>Re-reads the campaign after a coordinator action; tab and status line stay.</summary>
        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

        // ---- merchant --------------------------------------------------------------------

        private static MerchantProfileConfig ActiveMerchant(CampaignProfile profile)
        {
            MerchantProfileConfig merchant = null;
            if (profile != null)
                merchant = PluginServices.MerchantRotation?.GetActiveMerchant(profile);
            return merchant ?? PluginServices.TradeService?.GetActiveMerchant();
        }

        private static string MerchantName(MerchantProfileConfig merchant)
        {
            if (merchant != null && !string.IsNullOrEmpty(merchant.DisplayName))
                return merchant.DisplayName.ToUpperInvariant();
            var trader = PluginServices.Catalog?.Trader;
            return trader == null || string.IsNullOrEmpty(trader.TraderName) ? "THE WOLFMAN" : trader.TraderName.ToUpperInvariant();
        }

        private static string BonusTag(MerchantProfileConfig merchant)
        {
            return "+" + Mathf.RoundToInt((merchant.SpecialtySellMultiplier - 1f) * 100f) + "%";
        }

        private static string Specialties(MerchantProfileConfig merchant)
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

        private void FillHeader(CampaignProfile profile, MerchantProfileConfig merchant)
        {
            string role = merchant != null ? merchant.RoleTag : null;
            _title.text = MerchantName(merchant) + (string.IsNullOrEmpty(role) ? string.Empty : " — " + role.ToUpperInvariant());
            _specialty.text = merchant != null ? "PAYS " + BonusTag(merchant) + ": " + Specialties(merchant) : string.Empty;

            var next = RadioLevel(profile) >= 1 ? PluginServices.MerchantRotation?.GetNextMerchant(profile) : null;
            _next.text = next != null ? "NEXT: " + MerchantName(next) : string.Empty;
            _credits.text = "CREDITS " + profile.Credits;
            _standing.text = "STANDING " + profile.Standing;
        }

        // ---- tabs ------------------------------------------------------------------------

        private void SetTab(Tab tab)
        {
            _tab = tab;
            for (int i = 0; i < _tabs.Length; i++)
                _tabs[i].targetGraphic.color = i == (int)tab ? SovietUiStyle.Amber : SovietUiStyle.Newsprint;
            _rows.anchoredPosition = Vector2.zero;
            Refresh();
        }

        private void Refresh()
        {
            var coordinator = PluginServices.Coordinator;
            var trade = PluginServices.TradeService;
            var profile = coordinator != null ? coordinator.CurrentProfile : null;
            SovietUiStyle.Clear(_rows);
            // The rows just removed may have held the gamepad selection.
            if (UiInput.ControllerMode && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(FirstSelected);
            if (profile == null || trade == null)
            {
                SetStatus("LEDGER UNAVAILABLE", false);
                return;
            }

            var merchant = ActiveMerchant(profile);
            FillHeader(profile, merchant);
            switch (_tab)
            {
                case Tab.Buy:
                    FillBuy(trade, profile);
                    break;
                case Tab.Sell:
                    FillSell(trade, profile, merchant);
                    break;
                case Tab.Contracts:
                    FillContracts(profile);
                    break;
                case Tab.Upgrades:
                    FillUpgrades(profile);
                    break;
                case Tab.Radio:
                    FillRadio(profile, merchant);
                    break;
            }
        }

        private void AddEmptyRow(string text)
        {
            var row = SovietUiStyle.CreateRow(_rows, RowHeight, Color.clear);
            var empty = SovietUiStyle.CreateText("Empty", row, text, 20, SovietUiStyle.InkFaded, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
        }

        /// <summary>One clipped line or block of text placed inside a row.</summary>
        private static Text AddText(RectTransform row, string content, int size, Color color, FontStyle style, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", row, content, size, color, TextAnchor.UpperLeft, style);
            text.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        private static UButton AddButton(RectTransform row, string label, Color fill, Color textColor, bool enabled, float x, float y, float width, float height, Action onClick)
        {
            var button = SovietUiStyle.CreateButton("Action", row, label, 17, fill, textColor, onClick);
            SovietUiStyle.TopLeft((RectTransform)button.transform, x, y, width, height);
            button.interactable = enabled;
            return button;
        }

        // ---- contracts -------------------------------------------------------------------

        private void FillContracts(CampaignProfile profile)
        {
            var active = ContractText.Active(profile);
            if (active.Count == 0)
            {
                AddEmptyRow("— NO CONTRACTS POSTED —");
                return;
            }

            int rerollCost = PluginServices.Catalog?.Contracts != null ? PluginServices.Catalog.Contracts.RerollCost : 25;
            foreach (var entry in active)
            {
                var definition = ContractText.Definition(entry);
                string title = (definition != null ? definition.Title : entry.ContractId).ToUpperInvariant();
                bool priority = definition != null && definition.OneTime;
                string reason;
                bool ready = ContractText.CanTurnIn(profile, entry, out reason);
                int progress = ContractText.Progress(profile, entry, ready);

                var row = SovietUiStyle.CreateRow(_rows, 190f, SovietUiStyle.Alpha(SovietUiStyle.Ink, 0.06f));
                AddText(row, title, 22, SovietUiStyle.Ink, FontStyle.Bold, 16f, 10f, priority ? 640f : 880f, 30f);
                if (priority)
                    AddText(row, "[PRIORITY / GATE]", 20, SovietUiStyle.Crimson, FontStyle.Bold, 676f, 11f, 240f, 28f);
                AddText(row, definition != null ? definition.Description : ContractText.Objective(entry), 17, SovietUiStyle.InkFaded, FontStyle.Normal, 16f, 42f, 880f, 24f);

                var bar = SovietUiStyle.CreateProgressBar("Progress", row, SovietUiStyle.Charcoal, ready ? SovietUiStyle.Olive : SovietUiStyle.Amber);
                SovietUiStyle.TopLeft(bar, 16f, 76f, 640f, 26f);
                SovietUiStyle.SetProgress(bar, progress / (float)Mathf.Max(1, entry.Target));
                AddText(row, progress + " / " + entry.Target, 20, SovietUiStyle.Ink, FontStyle.Bold, 676f, 76f, 220f, 28f);

                AddText(row, "REWARD: " + RewardText(definition), 18, SovietUiStyle.Olive, FontStyle.Bold, 16f, 116f, 880f, 26f);
                if (!ready && !string.IsNullOrEmpty(reason))
                    AddText(row, reason, 15, SovietUiStyle.InkFaded, FontStyle.Normal, 16f, 152f, 880f, 22f);

                string instanceId = entry.InstanceId;
                AddButton(row, "[TURN IN]", SovietUiStyle.Olive, SovietUiStyle.Manila, ready, 940f, 24f, 250f, 62f,
                    () => Request(c => c.RequestTurnInContract(instanceId), p => HasContract(p, instanceId), "CONTRACT CLOSED: " + title, "TURN-IN REFUSED"));
                // A finished contract is a reward waiting to be collected, so it cannot be thrown away.
                // Priority contracts gate the campaign and come straight back, so they cannot be either.
                AddButton(row, "[REROLL (" + rerollCost + " CR)]", SovietUiStyle.Newsprint, SovietUiStyle.Ink, !priority && !entry.Completed && profile.Credits >= rerollCost, 940f, 106f, 250f, 50f,
                    () => Request(c => c.RequestRerollContract(instanceId), p => HasContract(p, instanceId), "CONTRACT REPLACED (-" + rerollCost + " CR)", "REROLL REFUSED"));
            }
        }

        private static string HasContract(CampaignProfile profile, string instanceId)
        {
            return ContractText.Active(profile).Exists(e => e.InstanceId == instanceId).ToString();
        }

        private static string RewardText(ContractDefinition definition)
        {
            if (definition == null)
                return "UNKNOWN";
            string text = definition.RewardCredits + " CR";
            if (definition.RewardStanding != 0)
                text += "   " + SovietUiStyle.Signed(definition.RewardStanding) + " STANDING";
            if (!string.IsNullOrEmpty(definition.BonusItemTypeId) && definition.BonusItemAmount > 0)
                text += "   " + definition.BonusItemAmount + "x " + ItemText.Name(definition.BonusItemTypeId).ToUpperInvariant();
            return text;
        }

        // ---- upgrades --------------------------------------------------------------------

        private void FillUpgrades(CampaignProfile profile)
        {
            var service = PluginServices.Upgrades;
            var definitions = service != null ? service.GetDefinitions() : null;
            if (definitions == null || definitions.Count == 0)
            {
                AddEmptyRow("— STATION PLANS UNAVAILABLE —");
                return;
            }

            foreach (var definition in definitions)
            {
                if (definition != null)
                    AddUpgradeRow(service, profile, definition);
            }
        }

        private void AddUpgradeRow(IHideoutUpgradeService service, CampaignProfile profile, HideoutUpgradeDefinition definition)
        {
            string upgradeId = definition.UpgradeId;
            int level = service.GetCurrentLevel(profile, upgradeId);
            var current = FindLevel(definition, level);
            var next = level >= definition.MaxLevel ? null : FindLevel(definition, level + 1);
            string name = definition.DisplayName.ToUpperInvariant();

            // Five stations fill the list; the sixth is reached by scrolling.
            var row = SovietUiStyle.CreateRow(_rows, 116f, SovietUiStyle.Alpha(SovietUiStyle.Ink, 0.06f));
            AddText(row, name, 20, SovietUiStyle.Ink, FontStyle.Bold, 14f, 8f, 440f, 26f);
            AddText(row, "LV " + level + " / " + definition.MaxLevel, 18, SovietUiStyle.Olive, FontStyle.Bold, 470f, 9f, 180f, 24f);
            AddText(row, definition.Summary, 15, SovietUiStyle.InkFaded, FontStyle.Italic, 14f, 36f, 650f, 22f);
            AddText(row, "NOW:  " + (current != null ? current.Description : "Basic issue"), 15, SovietUiStyle.Ink, FontStyle.Normal, 14f, 60f, 650f, 22f);

            if (next == null)
            {
                var mark = SovietUiStyle.CreateStamp("Maxed", row, "MAXED", 24, SovietUiStyle.Olive, new Vector2(170f, 54f), -4f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(170f, 54f));
                return;
            }

            AddText(row, "NEXT: " + next.Description, 15, SovietUiStyle.Ink, FontStyle.Bold, 14f, 84f, 650f, 22f);
            AddText(row, "COST: " + next.Credits + " CR", 17, profile.Credits >= next.Credits ? SovietUiStyle.Olive : SovietUiStyle.Crimson, FontStyle.Bold, 680f, 8f, 320f, 24f);
            if (next.Materials != null)
            {
                var home = profile.HomeInventory ?? new HomeInventorySnapshot();
                float y = 34f;
                foreach (var material in next.Materials)
                {
                    if (material == null)
                        continue;
                    int owned = ItemText.CountOwned(material.TypeId, home.Stash, home.PlayerInventory, home.Hotbar);
                    AddText(row, owned + "/" + material.Amount + " " + ItemText.Name(material.TypeId).ToUpperInvariant(), 15,
                        owned >= material.Amount ? SovietUiStyle.Olive : SovietUiStyle.Crimson, FontStyle.Bold, 680f, y, 320f, 22f);
                    y += 25f;
                }
            }

            string reason;
            bool allowed = service.CanUpgrade(profile, upgradeId, out reason);
            AddButton(row, "[UPGRADE]", SovietUiStyle.Olive, SovietUiStyle.Manila, allowed, 1020f, 14f, 176f, 48f,
                () => Request(c => c.RequestPurchaseUpgrade(upgradeId), p => UpgradeLevel(p, upgradeId), name + " NOW LV " + (level + 1), "UPGRADE REFUSED"));
            if (!allowed && !string.IsNullOrEmpty(reason))
                AddText(row, reason, 13, SovietUiStyle.Crimson, FontStyle.Normal, 1020f, 66f, 180f, 46f);
        }

        private static UpgradeLevelCost FindLevel(HideoutUpgradeDefinition definition, int level)
        {
            return definition.Levels != null ? definition.Levels.Find(l => l != null && l.Level == level) : null;
        }

        private static string UpgradeLevel(CampaignProfile profile, string upgradeId)
        {
            return PluginServices.Upgrades != null ? PluginServices.Upgrades.GetCurrentLevel(profile, upgradeId).ToString() : string.Empty;
        }

        // ---- radio -----------------------------------------------------------------------

        private void FillRadio(CampaignProfile profile, MerchantProfileConfig active)
        {
            var plan = PluginServices.Upgrades?.ResolveCapacityPlan(profile);
            if (plan == null || !plan.MerchantCallInUnlocked)
            {
                var locked = SovietUiStyle.CreateRow(_rows, 220f, SovietUiStyle.Alpha(SovietUiStyle.Charcoal, 0.92f));
                var mark = SovietUiStyle.CreateStamp("Locked", locked, "REQUIRES FIELD RADIO DESK LV " + CallInRadioLevel, 30, SovietUiStyle.Amber, new Vector2(720f, 84f), -3f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(720f, 84f));
                return;
            }

            var catalog = PluginServices.Catalog?.Merchants;
            if (catalog == null || catalog.Merchants == null || catalog.Merchants.Count == 0)
            {
                AddEmptyRow("— NO ONE ON THE AIR —");
                return;
            }

            int cost = catalog.RadioCallInCost;
            foreach (var merchant in catalog.Merchants)
            {
                if (merchant == null)
                    continue;
                string merchantId = merchant.MerchantId;
                string name = MerchantName(merchant);
                bool visiting = active != null && string.Equals(active.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase);

                var row = SovietUiStyle.CreateRow(_rows, 144f, SovietUiStyle.Alpha(SovietUiStyle.Ink, 0.06f));
                AddText(row, name + " — " + merchant.RoleTag, 21, SovietUiStyle.Ink, FontStyle.Bold, 16f, 12f, 880f, 30f);
                AddText(row, "PAYS " + BonusTag(merchant) + ": " + Specialties(merchant), 17, SovietUiStyle.Olive, FontStyle.Bold, 16f, 50f, 880f, 26f);
                AddText(row, "\"" + merchant.Greeting + "\"", 16, SovietUiStyle.InkFaded, FontStyle.Italic, 16f, 84f, 880f, 44f);
                AddButton(row, visiting ? "[VISITING NOW]" : "[SUMMON (" + cost + " CR)]", visiting ? SovietUiStyle.Newsprint : SovietUiStyle.Olive,
                    visiting ? SovietUiStyle.Ink : SovietUiStyle.Manila, !visiting && profile.Credits >= cost, 940f, 42f, 250f, 60f,
                    () => Request(c => c.RequestCallMerchant(merchantId), ActiveMerchantId, name + " IS ON THE WAY (-" + cost + " CR)", "NO ANSWER ON THE RADIO"));
            }
        }

        private static string ActiveMerchantId(CampaignProfile profile)
        {
            var merchant = ActiveMerchant(profile);
            return merchant != null ? merchant.MerchantId : string.Empty;
        }

        /// <summary>
        /// Runs a coordinator request. Requests return nothing, so success is read from the campaign:
        /// <paramref name="probe"/> has to change.
        /// </summary>
        private void Request(Action<IRaidCoordinator> request, Func<CampaignProfile, string> probe, string success, string refused)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                string before = probe(coordinator.CurrentProfile);
                request(coordinator);
                bool changed = probe(coordinator.CurrentProfile) != before;
                Refresh();
                string error = coordinator.LastError;
                SetStatus(changed ? success : string.IsNullOrEmpty(error) ? refused : error.ToUpperInvariant(), changed);
            }
            catch (Exception ex)
            {
                SetStatus((refused + ": " + ex.Message).ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Request failed: " + ex);
            }
        }

        // ---- trade -----------------------------------------------------------------------

        private void FillBuy(ITradeService trade, CampaignProfile profile)
        {
            int count = 0;
            var offers = trade.GetVisibleOffers();
            if (offers != null)
            {
                foreach (var offer in offers)
                {
                    if (offer == null)
                        continue;
                    AddBuyRow(trade, offer, profile.Credits);
                    count++;
                }
            }
            if (count == 0)
                AddEmptyRow("— NO STOCK —");
        }

        private void FillSell(ITradeService trade, CampaignProfile profile, MerchantProfileConfig merchant)
        {
            int count = 0;
            var home = profile.HomeInventory;
            if (home != null)
            {
                count += AddSellRows(trade, merchant, "STASH", home.Stash);
                count += AddSellRows(trade, merchant, "CARRIED", home.PlayerInventory);
                count += AddSellRows(trade, merchant, "HOTBAR", home.Hotbar);
            }
            if (count == 0)
                AddEmptyRow("— NOTHING TO SELL —");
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

        private int AddSellRows(ITradeService trade, MerchantProfileConfig merchant, string place, SerializedInventory inventory)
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
                int unitPrice = merchant != null ? trade.GetSellPriceForMerchant(unit, merchant) : trade.GetSellPrice(unit);
                if (unitPrice <= 0)
                {
                    BuildStampRow(title, detail, "NO VALUE");
                    continue;
                }
                string instanceId = item.InstanceId;
                var row = BuildRow("sell:" + instanceId, title, detail, unitPrice, Mathf.Max(1, item.Amount), int.MaxValue, "[SELL]", SovietUiStyle.Crimson,
                    quantity => Trade(() => trade.SellItemInstance(instanceId, quantity), "SOLD", name, quantity));
                if (IsSpecialty(item.TypeId, merchant))
                {
                    var badge = SovietUiStyle.CreateStamp("Bonus", row, BonusTag(merchant), 18, SovietUiStyle.Olive, new Vector2(88f, 36f), -3f);
                    SovietUiStyle.Anchor((RectTransform)badge.transform.parent, new Vector2(0f, 0.5f), new Vector2(566f, 0f), new Vector2(88f, 36f));
                }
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
            SovietUiStyle.TopLeft(name.rectTransform, 12f, 4f, 546f, 28f);
            var info = SovietUiStyle.CreateText("Detail", row, detail, 15, SovietUiStyle.InkFaded, TextAnchor.MiddleLeft, FontStyle.Normal);
            info.verticalOverflow = VerticalWrapMode.Truncate;
            SovietUiStyle.TopLeft(info.rectTransform, 12f, 34f, 546f, 22f);
            return row;
        }

        private RectTransform BuildRow(string key, string title, string detail, int unitPrice, int maxQuantity, int credits, string verb, Color color, Action<int> onTrade)
        {
            var row = BuildRowText(title, detail);

            int stored;
            int quantity = _quantities.TryGetValue(key, out stored) ? Mathf.Clamp(stored, 1, maxQuantity) : 1;

            var price = SovietUiStyle.CreateText("Price", row, string.Empty, 18, SovietUiStyle.Ink, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(price.rectTransform, 660f, 6f, 190f, 50f);
            var amount = SovietUiStyle.CreateText("Quantity", row, string.Empty, 20, SovietUiStyle.Ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.TopLeft(amount.rectTransform, 920f, 10f, 46f, 42f);

            var action = SovietUiStyle.CreateButton("Action", row, verb, 18, color, SovietUiStyle.Manila, () => onTrade(quantity));
            SovietUiStyle.TopLeft((RectTransform)action.transform, 1046f, 10f, 150f, 42f);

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
            SovietUiStyle.TopLeft((RectTransform)minus.transform, 866f, 10f, 50f, 42f);
            plus = SovietUiStyle.CreateButton("Plus", row, "+1", 18, SovietUiStyle.Newsprint, SovietUiStyle.Ink, () => { quantity = Mathf.Min(maxQuantity, quantity + 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)plus.transform, 970f, 10f, 50f, 42f);
            refresh();
            return row;
        }

        private void Trade(Func<TradeResult> execute, string verb, string name, int quantity)
        {
            try
            {
                var result = execute();
                if (result == null)
                    SetStatus("NO ANSWER FROM " + MerchantName(ActiveMerchant(PluginServices.Coordinator?.CurrentProfile)), false);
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
