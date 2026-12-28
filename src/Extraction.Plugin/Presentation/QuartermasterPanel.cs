using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Merchant and hideout panel styled after Darkwood's dialogue, trade, and workbench UI.</summary>
    internal sealed class QuartermasterPanel
    {
        internal enum Tab
        {
            Buy = 0,
            Sell = 1,
            Contracts = 2,
            Upgrades = 3,
            Radio = 4,
            Quests = 5
        }

        private const float Width = 1260f;
        private const float Height = 880f;
        private const float Inner = Width - 48f;
        private const float RowHeight = 56f;
        private const int MaxBuyQuantity = 20;
        private const int CallInRadioLevel = 2;
        private const string RadioUpgradeId = "field_radio";
        private const string MedUpgradeId = "med_station";

        private static readonly string[] TabLabels = { "BUY", "SELL", "CONTRACTS", "UPGRADES", "RADIO", "QUESTS" };

        private static readonly string[] QuestMerchants = { "wolfman", "trader", "piotrek", "the_three" };

        private readonly GameObject _root;
        private readonly Text _title;
        private readonly DarkwoodPortraitView _portrait;
        private readonly Text _specialty;
        private readonly Text _next;
        private readonly Text _credits;
        private readonly Text _standing;
        private readonly Text _faction;
        private readonly Text _status;
        private readonly UButton _sortStash;
        private readonly RectTransform _rows;
        private readonly UButton[] _tabs = new UButton[TabLabels.Length];
        private readonly Dictionary<string, int> _quantities = new Dictionary<string, int>(StringComparer.Ordinal);
        private Tab _tab;

        internal QuartermasterPanel(Transform parent, Action onClose)
        {
            var card = SovietUiStyle.CreateDocumentCard("Quartermaster", parent, new Vector2(Width, Height), "TRADING", string.Empty);
            _root = card.gameObject;
            _title = card.Find("Title").GetComponent<Text>();

            // Merchant banner: animated B&W dialogue portrait + info + credits/standing.
            _portrait = DarkwoodPortraitView.Create(card, "Portrait", 24f, 62f, 128f, 96f);

            _specialty = SovietUiStyle.CreateText("Specialty", card, string.Empty, 13, SovietUiStyle.MossBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_specialty, 10);
            SovietUiStyle.TopLeft(_specialty.rectTransform, 166f, 78f, 710f, 24f);
            _next = SovietUiStyle.CreateText("Next", card, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_next, 9);
            SovietUiStyle.TopLeft(_next.rectTransform, 166f, 110f, 710f, 22f);

            _credits = SovietUiStyle.CreateHeading("Credits", card, string.Empty, 19, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.TopLeft(_credits.rectTransform, 890f, 64f, 346f, 30f);
            _standing = SovietUiStyle.CreateText("Standing", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_standing, 9);
            SovietUiStyle.TopLeft(_standing.rectTransform, 890f, 96f, 346f, 24f);
            _faction = SovietUiStyle.CreateText("Faction", card, string.Empty, 12, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_faction, 9);
            SovietUiStyle.TopLeft(_faction.rectTransform, 890f, 124f, 346f, 24f);

            // Tab strip.
            const float tabGap = 8f;
            float tabWidth = (Inner - tabGap * (TabLabels.Length - 1)) / TabLabels.Length;
            for (int i = 0; i < TabLabels.Length; i++)
            {
                var tab = (Tab)i;
                _tabs[i] = SovietUiStyle.CreateButton(TabLabels[i] + "Tab", card, TabLabels[i], 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () =>
                {
                    DarkwoodAssetBridge.PlayTab();
                    SetTab(tab);
                }, true);
                SovietUiStyle.TopLeft((RectTransform)_tabs[i].transform, 24f + i * (tabWidth + tabGap), 170f, tabWidth, 36f);
            }

            _rows = SovietUiStyle.CreateScrollArea("Rows", card, 24f, 214f, Inner, 594f, 3f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.AddOutline(_status);
            SovietUiStyle.FitText(_status, 10);
            SovietUiStyle.TopLeft(_status.rectTransform, 24f, 818f, 876f, 42f);
            _sortStash = SovietUiStyle.CreateButton("SortStash", card, "SORT STASH", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnSortStash);
            SovietUiStyle.TopLeft((RectTransform)_sortStash.transform, 912f, 818f, 164f, 40f);
            _sortStash.gameObject.SetActive(false);
            var close = SovietUiStyle.CreateButton("Close", card, "CLOSE", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, Width - 174f, 818f, 150f, 40f);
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
            Show(Tab.Buy);
        }

        internal void Show(Tab initialTab)
        {
            if (IsVisible)
            {
                if (_tab != initialTab)
                    SetTab(initialTab);
                else
                    Refresh();
                return;
            }
            _quantities.Clear();
            _root.SetActive(true);
            SetStatus(string.Empty, true);
            SetTab(initialTab);
        }

        internal void Hide()
        {
            _portrait.StopPortrait();
            _root.SetActive(false);
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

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
            _title.text = MerchantName(merchant) + (string.IsNullOrEmpty(role) ? string.Empty : " \u2014 " + role.ToUpperInvariant());
            _portrait.ShowPortrait(MerchantPortraitPath(merchant));

            var faction = merchant != null ? FactionStandingPolicy.Find(merchant.MerchantId) : null;
            int factionStanding = faction != null ? FactionStandingPolicy.GetStanding(profile, faction.FactionId) : 0;
            FactionStance stance = FactionStandingPolicy.GetStance(factionStanding);
            int trust = merchant != null ? MerchantTrustPolicy.GetTrust(profile, merchant.MerchantId) : profile.Standing;
            bool trusted = merchant != null && MerchantTrustPolicy.IsTrusted(profile, merchant.MerchantId);
            _specialty.text = merchant != null
                ? "PAYS " + BonusTag(merchant) + ": " + Specialties(merchant) + (trusted ? "  \u2022  -10% TRUSTED BUY" : string.Empty)
                : string.Empty;

            var next = RadioLevel(profile) >= 1 ? PluginServices.MerchantRotation?.GetNextMerchant(profile) : null;
            _next.text = next != null ? "NEXT: " + MerchantName(next) : string.Empty;
            _credits.text = "CREDITS " + profile.Credits;
            _standing.text = "TRUST " + trust + (trusted ? "  (-10% BUY)" : "  (DISCOUNT AT " + MerchantTrustPolicy.TrustedDiscountThreshold + ")");
            _standing.color = trusted ? SovietUiStyle.MossBright : SovietUiStyle.Bone;
            _faction.text = faction != null
                ? faction.ShortName + " REP " + SovietUiStyle.Signed(factionStanding) + " (" + FactionStandingPolicy.FormatStanceLabel(stance) + ")"
                : string.Empty;
            _faction.color = StanceColor(stance);
        }

        private static Color StanceColor(FactionStance stance)
        {
            switch (stance)
            {
                case FactionStance.Friendly: return SovietUiStyle.MossBright;
                case FactionStance.Hostile: return SovietUiStyle.BloodBright;
                default: return SovietUiStyle.Bone;
            }
        }

        private void SetTab(Tab tab)
        {
            _tab = tab;
            for (int i = 0; i < _tabs.Length; i++)
                SovietUiStyle.SetButtonChosen(_tabs[i], i == (int)tab);
            _rows.anchoredPosition = Vector2.zero;
            Refresh();
        }

        private void Refresh()
        {
            var coordinator = PluginServices.Coordinator;
            var trade = PluginServices.TradeService;
            var profile = coordinator != null ? coordinator.CurrentProfile : null;
            SovietUiStyle.Clear(_rows);
            _sortStash.gameObject.SetActive(_tab == Tab.Sell && profile != null
                && coordinator.Phase == SessionPhase.Hideout && !PluginServices.IsInSiege);
            if (UiInput.ControllerMode && EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(FirstSelected);
            if (profile == null || trade == null)
            {
                SetStatus("TRADING UNAVAILABLE", false);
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
                    FillContracts(profile, merchant);
                    break;
                case Tab.Upgrades:
                    FillUpgrades(profile);
                    break;
                case Tab.Radio:
                    FillRadio(profile, merchant);
                    break;
                case Tab.Quests:
                    FillQuests(profile, merchant);
                    break;
            }
        }

        private void AddEmptyRow(string text)
        {
            var row = SovietUiStyle.CreateRow(_rows, RowHeight, Color.clear);
            var empty = SovietUiStyle.CreateText("Empty", row, text, 14, SovietUiStyle.Ash, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
        }

        private static Text AddText(RectTransform row, string content, int size, Color color, FontStyle style, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", row, content, size, color, TextAnchor.UpperLeft, style);
            SovietUiStyle.FitText(text, 9);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
            return text;
        }

        private static UButton AddButton(RectTransform row, string label, Color fill, Color textColor, bool enabled, float x, float y, float width, float height, Action onClick, bool suppressClickSound = false)
        {
            var button = SovietUiStyle.CreateButton("Action", row, label, 13, fill, textColor, onClick, suppressClickSound);
            SovietUiStyle.TopLeft((RectTransform)button.transform, x, y, width, height);
            button.interactable = enabled;
            return button;
        }

        // ---- contracts -------------------------------------------------------------------

        private void FillContracts(CampaignProfile profile, MerchantProfileConfig merchant)
        {
            var active = ContractText.Active(profile);
            if (active.Count == 0)
            {
                AddEmptyRow("\u2014 NO CONTRACTS \u2014");
                return;
            }

            int rerollCost = PluginServices.Catalog?.Contracts != null ? PluginServices.Catalog.Contracts.RerollCost : 50;
            foreach (var entry in active)
            {
                var definition = ContractText.Definition(entry);
                string title = (definition != null ? definition.Title : entry.ContractId).ToUpperInvariant();
                bool priority = definition != null && definition.OneTime;
                string issuer = string.IsNullOrEmpty(definition?.IssuerMerchantId)
                    ? null
                    : PluginServices.Catalog?.FindMerchant(definition.IssuerMerchantId)?.DisplayName;
                bool hasIssuer = !string.IsNullOrEmpty(issuer);
                string reason;
                bool ready = ContractText.CanTurnIn(profile, entry, out reason);
                int progress = ContractText.Progress(profile, entry, ready);

                var row = SovietUiStyle.CreateRow(_rows, 146f, SovietUiStyle.RowTint);
                AddText(row, title, 16, SovietUiStyle.Bone, FontStyle.Bold, 14f, 10f, priority ? 620f : hasIssuer ? 730f : 860f, 24f);
                if (priority)
                {
                    var pTag = SovietUiStyle.CreateStamp("Priority", row, "PRIORITY", 11, SovietUiStyle.Ember, new Vector2(96f, 24f), 0f);
                    SovietUiStyle.TopLeft((RectTransform)pTag.transform.parent, 646f, 9f, 96f, 24f);
                }
                if (hasIssuer)
                {
                    bool present = merchant != null && string.Equals(merchant.MerchantId, definition.IssuerMerchantId, StringComparison.OrdinalIgnoreCase);
                    AddText(row, "ISSUER: " + issuer.ToUpperInvariant(), 12, present ? SovietUiStyle.Ember : SovietUiStyle.Ash,
                        FontStyle.Bold, 754f, 9f, 180f, 24f).alignment = TextAnchor.MiddleRight;
                }
                AddText(row, definition != null ? definition.Description : ContractText.Objective(entry), 13, SovietUiStyle.Ash, FontStyle.Normal, 14f, 36f, 860f, 22f);

                var bar = SovietUiStyle.CreateProgressBar("Progress", row, BarStyle.Neutral);
                SovietUiStyle.TopLeft(bar, 14f, 64f, 620f, 20f);
                SovietUiStyle.SetProgress(bar, progress / (float)Mathf.Max(1, entry.Target));
                AddText(row, progress + " / " + entry.Target, 14, SovietUiStyle.Bone, FontStyle.Bold, 648f, 64f, 180f, 22f);

                AddText(row, "REWARD: " + RewardText(definition), 13, SovietUiStyle.MossBright, FontStyle.Bold, 14f, 94f, 860f, 22f);
                if (!ready && !string.IsNullOrEmpty(reason))
                    AddText(row, reason, 12, SovietUiStyle.Ash, FontStyle.Normal, 14f, 118f, 860f, 20f);

                string instanceId = entry.InstanceId;
                AddButton(row, "TURN IN", SovietUiStyle.Moss, SovietUiStyle.Bone, ready, 946f, 20f, 228f, 46f,
                    () => Request(c => c.RequestTurnInContract(instanceId), p => HasContract(p, instanceId), "CONTRACT CLOSED: " + title, "TURN-IN REFUSED", true), true);
                AddButton(row, "REROLL (" + rerollCost + " CR)", SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, !priority && !entry.Completed && profile.Credits >= rerollCost, 946f, 80f, 228f, 40f,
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
            {
                string issuerName = string.IsNullOrEmpty(definition.IssuerMerchantId)
                    ? null
                    : PluginServices.Catalog?.FindMerchant(definition.IssuerMerchantId)?.DisplayName;
                text += (issuerName != null ? "   " + SovietUiStyle.Signed(definition.RewardStanding) + " " + issuerName.ToUpperInvariant() + " TRUST" : string.Empty) + "   " + SovietUiStyle.Signed(definition.RewardStanding) + " RENOWN";
            }
            if (!string.IsNullOrEmpty(definition.BonusItemTypeId) && definition.BonusItemAmount > 0)
                text += "   " + definition.BonusItemAmount + "x " + ItemText.Name(definition.BonusItemTypeId).ToUpperInvariant();
            return text;
        }

        // ---- quests ----------------------------------------------------------------------

        private void FillQuests(CampaignProfile profile, MerchantProfileConfig visiting)
        {
            if (PluginServices.Questlines == null)
            {
                AddEmptyRow("\u2014 NO QUESTS \u2014");
                return;
            }
            foreach (var merchantId in QuestMerchants)
            {
                try
                {
                    AddQuestRow(profile, visiting, merchantId);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogError("[Quartermaster] Reading the quests of " + merchantId + " failed: " + ex);
                }
            }
        }

        private void AddQuestRow(CampaignProfile profile, MerchantProfileConfig visiting, string merchantId)
        {
            var merchant = PluginServices.Catalog?.FindMerchant(merchantId);
            string name = merchant != null && !string.IsNullOrEmpty(merchant.DisplayName)
                ? merchant.DisplayName.ToUpperInvariant()
                : merchantId.Replace('_', ' ').ToUpperInvariant();
            bool present = visiting != null && string.Equals(visiting.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase);
            var steps = QuestSteps(merchantId);
            MerchantQuestProgress state;
            var step = PluginServices.Questlines.GetActiveStep(profile, merchantId, out state);
            var contract = step?.Contract;

            var row = SovietUiStyle.CreateRow(_rows, 144f, SovietUiStyle.RowTint);
            if (contract == null)
            {
                bool done = steps.Count > 0;
                AddText(row, name, 12, present ? SovietUiStyle.Ember : SovietUiStyle.Ash, FontStyle.Bold, 14f, 8f, 860f, 18f);
                AddText(row, done ? "ALL QUESTS COMPLETE" : "\u2014 NO QUESTS \u2014", 16, done ? SovietUiStyle.Bone : SovietUiStyle.Ash, FontStyle.Bold, 14f, 28f, 860f, 24f);
                if (!done)
                    return;
                AddText(row, steps.Count + " / " + steps.Count + " STEPS", 13, SovietUiStyle.Ash, FontStyle.Normal, 14f, 54f, 860f, 20f);
                var mark = SovietUiStyle.CreateStamp("Complete", row, "COMPLETE", 14, SovietUiStyle.MossBright, new Vector2(140f, 34f), 0f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-20f, 0f), new Vector2(140f, 34f));
                return;
            }

            int number = steps.FindIndex(s => s?.Contract != null && string.Equals(s.Contract.ContractId, contract.ContractId, StringComparison.Ordinal)) + 1;
            AddText(row, name + (number > 0 ? " \u2014 STEP " + number + " OF " + steps.Count : string.Empty), 12,
                present ? SovietUiStyle.Ember : SovietUiStyle.Ash, FontStyle.Bold, 14f, 8f, 860f, 18f);
            string title = contract.Title.ToUpperInvariant();
            AddText(row, title, 16, SovietUiStyle.Bone, FontStyle.Bold, 14f, 27f, 860f, 23f);
            AddText(row, contract.Description, 13, SovietUiStyle.Ash, FontStyle.Normal, 14f, 52f, 860f, 20f);

            string reason;
            bool ready = PluginServices.Questlines.CanClaim(profile, profile.HomeInventory, merchantId, out reason);
            int target = Mathf.Max(1, contract.TargetCount);
            int progress = QuestProgress(profile, contract, state, target, ready);
            var bar = SovietUiStyle.CreateProgressBar("Progress", row, BarStyle.Neutral);
            SovietUiStyle.TopLeft(bar, 14f, 76f, 620f, 18f);
            SovietUiStyle.SetProgress(bar, progress / (float)target);
            AddText(row, ready ? "COMPLETE" : progress + " / " + target, 14, ready ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 648f, 75f, 226f, 20f);

            string reward = QuestRewardText(step, merchantId);
            if (reward.Length > 0)
                AddText(row, "REWARD: " + reward, 13, SovietUiStyle.MossBright, FontStyle.Bold, 14f, 99f, 860f, 20f);
            string unlocks = UnlockText(contract.GrantsFlag);
            if (unlocks.Length > 0)
                AddText(row, "UNLOCKS: " + unlocks, 12, SovietUiStyle.Ember, FontStyle.Bold, 14f, reward.Length > 0 ? 120f : 100f, 860f, 18f);

            string stepId = contract.ContractId;
            AddButton(row, "CLAIM", SovietUiStyle.Moss, SovietUiStyle.Bone, ready, 946f, 20f, 228f, 46f,
                () => OnClaimQuest(merchantId, stepId, title), true);
            if (!ready && !string.IsNullOrEmpty(reason))
                AddText(row, reason, 12, SovietUiStyle.Ash, FontStyle.Normal, 946f, 74f, 228f, 60f).alignment = TextAnchor.UpperCenter;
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

        /// <summary>Empty for a step that only unlocks something.</summary>
        private static string QuestRewardText(QuestlineStepDefinition step, string merchantId)
        {
            var contract = step.Contract;
            var parts = new List<string>();
            if (contract.RewardCredits > 0)
                parts.Add(contract.RewardCredits + " CR");
            // A quest always earns a known merchant's trust, even when its content lists none.
            int trustEarned = MerchantTrustPolicy.IsKnownMerchant(merchantId) ? Math.Max(1, contract.RewardStanding) : Math.Max(0, contract.RewardStanding);
            if (trustEarned > 0)
                parts.Add("+" + trustEarned + " TRUST");
            if (contract.RewardStanding > 0)
                parts.Add("+" + contract.RewardStanding + " RENOWN");
            if (step.RewardRawEssence > 0)
                parts.Add("+" + step.RewardRawEssence + " RAW ESSENCE");
            if (!string.IsNullOrEmpty(contract.BonusItemTypeId) && contract.BonusItemAmount > 0)
                parts.Add(contract.BonusItemAmount + "x " + ItemText.Name(contract.BonusItemTypeId).ToUpperInvariant());
            return string.Join("   ", parts.ToArray());
        }

        /// <summary>What a campaign flag opens up, read from the content that requires it.</summary>
        private static string UnlockText(string flag)
        {
            if (string.IsNullOrEmpty(flag))
                return string.Empty;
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
            return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : flag.Replace('_', ' ').ToUpperInvariant();
        }

        /// <summary>The coordinator refreshes this panel itself, whether or not the claim succeeds.</summary>
        private void OnClaimQuest(string merchantId, string stepId, string title)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                var result = coordinator.RequestClaimQuestStep(merchantId, stepId);
                // A claim that was saved but could not be shown succeeds and still leaves an error.
                bool ok = result.Success && string.IsNullOrEmpty(coordinator.LastError);
                string message = ok || !result.Success ? result.Message : coordinator.LastError;
                if (ok)
                    DarkwoodAssetBridge.PlayConfirm();
                Refresh();
                SetStatus(string.IsNullOrEmpty(message) ? (ok ? "QUEST COMPLETE: " + title : "CLAIM REFUSED") : message.ToUpperInvariant(), ok);
            }
            catch (Exception ex)
            {
                SetStatus("CLAIM FAILED: " + ex.Message.ToUpperInvariant(), false);
                PluginServices.Diagnostics?.LogError("[Quartermaster] Claiming a quest reward failed: " + ex);
            }
        }

        // ---- upgrades --------------------------------------------------------------------

        private void FillUpgrades(CampaignProfile profile)
        {
            AddTreatmentRow(profile);
            AddDefenseRows(profile);
            var service = PluginServices.Upgrades;
            var definitions = service != null ? service.GetDefinitions() : null;
            if (definitions == null || definitions.Count == 0)
            {
                AddEmptyRow("\u2014 NO UPGRADES \u2014");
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

            var row = SovietUiStyle.CreateRow(_rows, 84f, SovietUiStyle.RowTint);
            AddText(row, name, 15, SovietUiStyle.Bone, FontStyle.Bold, 14f, 8f, 430f, 22f);
            AddText(row, "LV " + level + " / " + definition.MaxLevel, 13, SovietUiStyle.MossBright, FontStyle.Bold, 456f, 9f, 160f, 20f);
            AddText(row, "NOW:  " + (current != null ? current.Description : BaseBonus(upgradeId)), 12, SovietUiStyle.Bone, FontStyle.Normal, 14f, 34f, 620f, 20f);

            if (next == null)
            {
                var mark = SovietUiStyle.CreateStamp("Maxed", row, "MAXED", 14, SovietUiStyle.MossBright, new Vector2(140f, 34f), 0f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-20f, 0f), new Vector2(140f, 34f));
                return;
            }

            AddText(row, "NEXT: " + next.Description, 12, SovietUiStyle.Bone, FontStyle.Bold, 14f, 56f, 620f, 20f);
            AddText(row, "COST: " + next.Credits + " CR", 13, profile.Credits >= next.Credits ? SovietUiStyle.Ember : SovietUiStyle.BloodBright, FontStyle.Bold, 650f, 8f, 286f, 20f);
            if (next.Materials != null)
            {
                var home = profile.HomeInventory ?? new HomeInventorySnapshot();
                float y = 30f;
                foreach (var material in next.Materials)
                {
                    if (material == null)
                        continue;
                    int owned = ItemText.CountOwned(material.TypeId, InventoryOperations.EnumerateAllInventories(home));
                    AddText(row, owned + "/" + material.Amount + " " + ItemText.Name(material.TypeId).ToUpperInvariant(), 12,
                        owned >= material.Amount ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, FontStyle.Bold, 650f, y, 286f, 20f);
                    y += 22f;
                }
            }

            string reason;
            bool allowed = service.CanUpgrade(profile, upgradeId, out reason);
            AddButton(row, "UPGRADE", SovietUiStyle.Moss, SovietUiStyle.Bone, allowed, 974f, 12f, 200f, 40f,
                () => Request(c => c.RequestPurchaseUpgrade(upgradeId), p => UpgradeLevel(p, upgradeId), name + " NOW LV " + (level + 1), "UPGRADE REFUSED", true), true);
            if (!allowed && !string.IsNullOrEmpty(reason))
                AddText(row, reason, 11, SovietUiStyle.BloodBright, FontStyle.Normal, 974f, 56f, 200f, 38f);
        }

        private static string BaseBonus(string upgradeId)
        {
            return "No bonus";
        }

        private void AddTreatmentRow(CampaignProfile profile)
        {
            var service = PluginServices.Upgrades;
            int level = service != null ? service.GetCurrentLevel(profile, MedUpgradeId) : profile.Upgrades != null ? profile.Upgrades.MedStationLevel : 0;
            bool prepared = IsTreatmentPrepared(profile);
            var modifiers = HideoutPower.Modifiers(profile);
            int cost = HideoutPower.Cost(profile, HideoutPower.TreatmentCost);

            var row = SovietUiStyle.CreateRow(_rows, 72f, prepared ? SovietUiStyle.Rgb(0x1E, 0x26, 0x1C) : SovietUiStyle.RowTint);
            AddText(row, "MED STATION \u2014 EMERGENCY TREATMENT", 15, SovietUiStyle.Bone, FontStyle.Bold, 14f, 10f, 760f, 22f);
            AddText(row, "TRIGGERS AT " + Percent(modifiers.EmergencyTriggerHealthFraction) + " HP, HEALS +" + Percent(modifiers.EmergencyHealFraction),
                13, SovietUiStyle.MossBright, FontStyle.Bold, 14f, 38f, 760f, 20f);

            if (level < 1 || prepared)
            {
                var status = SovietUiStyle.CreateText("Status", row, prepared ? "PREPARED FOR NEXT RAID" : "LOCKED \u2014 MED STATION LV 1", 13,
                    prepared ? SovietUiStyle.MossBright : SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
                SovietUiStyle.FitText(status, 10);
                SovietUiStyle.TopLeft(status.rectTransform, 810f, 16f, 364f, 40f);
                return;
            }

            string refusal = HideoutPower.PowerRefusal(profile, cost)
                ?? HideoutPower.Refusal(PluginServices.HideoutActions?.QuotePrepareEmergencyTreatment(profile));
            AddButton(row, "PREPARE (" + cost + " FUEL)", SovietUiStyle.Moss, SovietUiStyle.Bone, refusal == null, 946f, 12f, 228f, 40f,
                () => Request(c => c.RequestPrepareEmergencyTreatment(), p => IsTreatmentPrepared(p).ToString(), "EMERGENCY TREATMENT PREPARED (-" + cost + " FUEL)", "TREATMENT REFUSED", true), true);
            if (refusal != null)
                AddText(row, refusal, 11, SovietUiStyle.BloodBright, FontStyle.Bold, 946f, 56f, 228f, 28f).alignment = TextAnchor.UpperCenter;
        }

        // ---- defense ---------------------------------------------------------------------

        private void AddDefenseRows(CampaignProfile profile)
        {
            var hideout = profile.Hideout;
            if (hideout == null)
                return;
            bool pending = hideout.PendingSiege != null;
            var audit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, profile);
            bool baseInvalid = audit != null && !audit.IsCompliant;
            var row = SovietUiStyle.CreateRow(_rows, 68f, pending ? SovietUiStyle.Alpha(SovietUiStyle.Blood, 0.45f) : SovietUiStyle.RowTint);
            string note = pending
                ? SiegeText.Kind(hideout.PendingSiege.Kind, hideout.PendingSiege.AttackerFactionId) + " TIER " + hideout.PendingSiege.ThreatTier + " INCOMING"
                    + (AssaultStyle.Of(hideout.PendingSiege.AttackerFactionId).InSiege.Length > 0 ? " \u2014 " + AssaultStyle.Of(hideout.PendingSiege.AttackerFactionId).InSiege : string.Empty)
                : SiegeText.HeatNote(hideout);
            AddText(row, "HIDEOUT DEFENSE" + (note.Length > 0 ? " \u2014 " + note : string.Empty), 15, SovietUiStyle.Bone, FontStyle.Bold, 14f, 8f, 900f, 22f);
            AddText(row, "HEAT: " + SiegeText.Heat(hideout) + "/" + SiegeText.MaxHeat, 13, SiegeText.HeatColor(hideout), FontStyle.Bold, 14f, 36f, 180f, 22f);

            var perimeter = PluginServices.Fortifications;
            int total = perimeter != null ? perimeter.TotalPerimeterCount : 0;
            int fortified = perimeter != null ? perimeter.FortifiedPerimeterCount : 0;
            AddText(row, "PERIMETER FORTIFIED: " + fortified + "/" + total, 13, total > 0 && fortified >= total ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 210f, 36f, 330f, 22f);
            int armed = 0;
            if (hideout.PlacedTraps != null)
            {
                foreach (var trap in hideout.PlacedTraps)
                {
                    if (trap != null && trap.Armed && !trap.Triggered)
                        armed++;
                }
            }
            AddText(row, "TRAPS ARMED: " + armed + "/" + HideoutFortificationCatalog.MaxPlacedTraps, 13, armed > 0 ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 560f, 36f, 180f, 22f);
            var barricades = HideoutBuildPolicy.Barricades(PluginServices.Catalog?.Furniture, profile);
            int standing = barricades.FindAll(b => b.Health > 0).Count;
            AddText(row, "BARRICADES: " + standing + "/" + barricades.Count, 13, standing > 0 && standing == barricades.Count ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 750f, 36f, 190f, 22f);
            if (pending)
                AddButton(row, baseInvalid ? "FIX BASE " + ModKeys.Tag(ModKey.Build) : "DEFEND HIDEOUT", SovietUiStyle.Blood, SovietUiStyle.Bone, !baseInvalid, 946f, 14f, 228f, 40f, OnDefend);
            if (baseInvalid)
            {
                var warning = SovietUiStyle.CreateRow(_rows, 34f, SovietUiStyle.Alpha(SovietUiStyle.Blood, 0.35f));
                AddText(warning, "BASE INVALID: " + audit.Summary + " " + ModKeys.Tag(ModKey.Build), 12, SovietUiStyle.BloodBright, FontStyle.Bold, 14f, 8f, 1160f, 20f);
            }

            float mult = PluginServices.OvenPerks?.ResolveModifiers(profile).BarricadeHpMultiplier ?? 1f;
            foreach (var spec in HideoutFortificationCatalog.GetSpecs(hideout))
            {
                var fixture = HideoutFortificationCatalog.ResolveEffective(hideout, spec.FixtureId, mult);
                string damage = DescribeDamage(spec, fixture, mult);
                if (damage.Length > 0)
                    AddFixtureRow(profile, spec, damage);
            }
        }

        private void AddFixtureRow(CampaignProfile profile, FixtureBaselineSpec spec, string damage)
        {
            string fixtureId = spec.FixtureId;
            string name = spec.DisplayName.ToUpperInvariant();
            string price = HideoutFortificationCatalog.RepairWoodCost + "W " + HideoutFortificationCatalog.RepairNailCost + "N";
            string refusal = RepairRefusal(profile, fixtureId);

            var row = SovietUiStyle.CreateRow(_rows, 44f, SovietUiStyle.RowTint);
            AddText(row, name, 13, SovietUiStyle.Bone, FontStyle.Bold, 28f, 12f, 270f, 22f);
            AddText(row, damage, 12, SovietUiStyle.BloodBright, FontStyle.Bold, 308f, 12f, 320f, 22f);
            if (refusal != null)
                AddText(row, refusal, 11, SovietUiStyle.Ash, FontStyle.Normal, 640f, 6f, 290f, 32f).alignment = TextAnchor.MiddleRight;
            AddButton(row, "REPAIR (" + price + ")", SovietUiStyle.Moss, SovietUiStyle.Bone, refusal == null, 946f, 6f, 228f, 32f,
                () => Request(c => c.RequestRepairFixture(fixtureId), p => FixtureState(p, fixtureId), name + " REPAIRED (-" + price + ")", "REPAIR REFUSED", true), true);
        }

        private static string DescribeDamage(FixtureBaselineSpec spec, HideoutFortificationRecord fixture, float barricadeHpMultiplier)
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

        private static string FixtureState(CampaignProfile profile, string fixtureId)
        {
            var fixture = HideoutFortificationCatalog.ResolveEffective(profile?.Hideout, fixtureId);
            return fixture == null ? string.Empty : fixture.DoorHealth + "/" + fixture.BarricadeHealth + "/" + fixture.Barricaded + "/" + fixture.DoorDestroyed;
        }

        private static string RepairRefusal(CampaignProfile profile, string fixtureId)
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

        private void OnDefend()
        {
            string error;
            if (!SiegeText.TryStartSiege(out error))
                SetStatus(error, false);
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

        // ---- radio -----------------------------------------------------------------------

        private void FillRadio(CampaignProfile profile, MerchantProfileConfig active)
        {
            AddDefenseRows(profile);
            var plan = PluginServices.Upgrades?.ResolveCapacityPlan(profile);
            if (plan == null || !plan.MerchantCallInUnlocked)
            {
                var locked = SovietUiStyle.CreateRow(_rows, 140f, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.90f));
                var mark = SovietUiStyle.CreateStamp("Locked", locked, "REQUIRES FIELD RADIO DESK LV " + CallInRadioLevel, 16, SovietUiStyle.Ember, new Vector2(460f, 44f), 0f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(460f, 44f));
                return;
            }

            var catalog = PluginServices.Catalog?.Merchants;
            if (catalog == null || catalog.Merchants == null || catalog.Merchants.Count == 0)
            {
                AddEmptyRow("\u2014 NO MERCHANTS \u2014");
                return;
            }

            int cost = catalog.RadioCallInCost;
            int fuel = HideoutPower.Cost(profile, HideoutPower.RadioCost);
            string price = cost + " CR + " + fuel + " FUEL";
            string unpowered = HideoutPower.PowerRefusal(profile, fuel);
            foreach (var merchant in catalog.Merchants)
            {
                if (merchant == null)
                    continue;
                string merchantId = merchant.MerchantId;
                string name = MerchantName(merchant);
                bool visiting = active != null && string.Equals(active.MerchantId, merchantId, StringComparison.OrdinalIgnoreCase);

                var row = SovietUiStyle.CreateRow(_rows, 86f, SovietUiStyle.RowTint);
                var faction = FactionStandingPolicy.Find(merchantId);
                int trust = MerchantTrustPolicy.GetTrust(profile, merchantId);
                bool trusted = MerchantTrustPolicy.IsTrusted(profile, merchantId);
                string detailLine = "TRUST " + trust + (trusted ? " (-10%)" : string.Empty);
                Color detailColor = trusted ? SovietUiStyle.MossBright : SovietUiStyle.Ash;
                if (faction != null)
                {
                    int rep = FactionStandingPolicy.GetStanding(profile, faction.FactionId);
                    FactionStance stance = FactionStandingPolicy.GetStance(rep);
                    var rival = FactionStandingPolicy.Find(faction.RivalFactionId);
                    detailLine += "  \u2022  " + faction.ShortName + " REP " + SovietUiStyle.Signed(rep) + " " + FactionStandingPolicy.FormatStanceLabel(stance)
                        + (rival != null ? "  \u2022  RIVAL: " + rival.ShortName : string.Empty);
                    detailColor = StanceColor(stance);
                }
                AddText(row, name + " \u2014 " + merchant.RoleTag, 15, SovietUiStyle.Bone, FontStyle.Bold, 14f, 10f, 880f, 24f);
                AddText(row, "PAYS " + BonusTag(merchant) + ": " + Specialties(merchant) + "  \u2022  " + detailLine, 13, detailColor, FontStyle.Bold, 14f, 38f, 880f, 22f);
                string refusal = null;
                if (!visiting)
                {
                    refusal = unpowered ?? (profile.Credits < cost ? "NOT ENOUGH CREDITS" : null)
                        ?? HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteRadioCallIn(profile, merchantId));
                }
                AddButton(row, visiting ? "VISITING NOW" : "SUMMON\n" + price, visiting ? SovietUiStyle.SurfaceRow : SovietUiStyle.Moss,
                    SovietUiStyle.Bone, !visiting && refusal == null, 946f, 10f, 228f, 44f,
                    () => Request(c => c.RequestCallMerchant(merchantId), ActiveMerchantId, name + " IS ON THE WAY (-" + cost + " CR, -" + fuel + " FUEL)", "CALL FAILED", true), true);
                if (!visiting)
                    AddText(row, refusal ?? "GEN ON", 11, refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.MossBright, FontStyle.Bold, 946f, 58f, 228f, 22f).alignment = TextAnchor.UpperCenter;
            }
        }

        private static string ActiveMerchantId(CampaignProfile profile)
        {
            var merchant = ActiveMerchant(profile);
            return merchant != null ? merchant.MerchantId : string.Empty;
        }

        private void Request(Action<IRaidCoordinator> request, Func<CampaignProfile, string> probe, string success, string refused, bool confirmSound = false)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                string before = probe(coordinator.CurrentProfile);
                request(coordinator);
                bool changed = probe(coordinator.CurrentProfile) != before;
                if (changed && confirmSound)
                    DarkwoodAssetBridge.PlayConfirm();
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
                AddEmptyRow("\u2014 NO STOCK \u2014");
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
                foreach (var container in home.FurnitureContainers ?? new List<HideoutContainerSnapshot>())
                {
                    if (container != null)
                        count += AddSellRows(trade, merchant, Storage(container), container.Inventory);
                }
            }
            if (count == 0)
                AddEmptyRow("\u2014 NOTHING TO SELL \u2014");
        }

        private static string Storage(HideoutContainerSnapshot container)
        {
            string label = PluginServices.InventoryBridge?.GetContainerDisplayLabel(InventoryOperations.MakeFurnitureKind(container.ContainerId));
            return string.IsNullOrEmpty(label) ? "FURNITURE" : label;
        }

        /// <summary>The coordinator refreshes this panel itself, whether or not the sort succeeds.</summary>
        private void OnSortStash()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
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
        }

        private void AddBuyRow(ITradeService trade, TraderOfferEntry offer, int credits)
        {
            string name = ItemText.Name(offer.TypeId);
            int price = trade.GetBuyPrice(offer);
            string detail = ItemText.Category(offer.TypeId)
                + ItemText.Condition(offer.TypeId, offer.InitialDurability, offer.InitialAmmo)
                + (string.IsNullOrEmpty(offer.Note) ? string.Empty : "  \u2014 " + offer.Note);
            string title = offer.BundleAmount > 1 ? name + " x" + offer.BundleAmount : name;
            BuildRow("buy:" + offer.TypeId, offer.TypeId, title, detail, price, MaxBuyQuantity, credits, "BUY", SovietUiStyle.Moss,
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
                    BuildStampRow(item.TypeId, title, detail, "ISSUED");
                    continue;
                }
                var unit = item.Clone();
                unit.Amount = 1;
                int unitPrice = merchant != null ? trade.GetSellPriceForMerchant(unit, merchant) : trade.GetSellPrice(unit);
                if (unitPrice <= 0)
                {
                    BuildStampRow(item.TypeId, title, detail, "NO VALUE");
                    continue;
                }
                string instanceId = item.InstanceId;
                var row = BuildRow("sell:" + instanceId, item.TypeId, title, detail, unitPrice, Mathf.Max(1, item.Amount), int.MaxValue, "SELL", SovietUiStyle.Blood,
                    quantity => Trade(() => trade.SellItemInstance(instanceId, quantity), "SOLD", name, quantity));
                if (IsSpecialty(item.TypeId, merchant))
                {
                    var badge = SovietUiStyle.CreateStamp("Bonus", row, BonusTag(merchant), 12, SovietUiStyle.MossBright, new Vector2(68f, 26f), 0f);
                    SovietUiStyle.TopLeft((RectTransform)badge.transform.parent, 646f, 15f, 68f, 26f);
                }
            }
            return count;
        }

        private RectTransform BuildStampRow(string typeId, string title, string detail, string stamp)
        {
            var row = BuildRowText(typeId, title, detail);
            var mark = SovietUiStyle.CreateStamp("Stamp", row, stamp, 12, SovietUiStyle.BloodBright, new Vector2(120f, 28f), 0f);
            SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(120f, 28f));
            return row;
        }

        private RectTransform BuildRowText(string typeId, string title, string detail)
        {
            var row = SovietUiStyle.CreateRow(_rows, RowHeight, SovietUiStyle.RowTint);
            SovietUiStyle.CreateItemSlot(row, typeId, 10f, 7f, 42f);
            var name = SovietUiStyle.CreateText("Name", row, title.ToUpperInvariant(), 15, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(name, 11);
            SovietUiStyle.TopLeft(name.rectTransform, 62f, 6f, 574f, 24f);
            var info = SovietUiStyle.CreateText("Detail", row, detail, 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(info, 9);
            SovietUiStyle.TopLeft(info.rectTransform, 62f, 31f, 574f, 19f);
            return row;
        }

        private RectTransform BuildRow(string key, string typeId, string title, string detail, int unitPrice, int maxQuantity, int credits, string verb, Color color, Action<int> onTrade)
        {
            var row = BuildRowText(typeId, title, detail);

            int stored;
            int quantity = _quantities.TryGetValue(key, out stored) ? Mathf.Clamp(stored, 1, maxQuantity) : 1;

            var price = SovietUiStyle.CreateText("Price", row, string.Empty, 14, SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(price, 10);
            SovietUiStyle.TopLeft(price.rectTransform, 728f, 6f, 190f, 44f);
            var amount = SovietUiStyle.CreateText("Quantity", row, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.TopLeft(amount.rectTransform, 970f, 11f, 36f, 34f);

            var action = SovietUiStyle.CreateButton("Action", row, verb, 13, color, SovietUiStyle.Bone, () => onTrade(quantity), true);
            SovietUiStyle.TopLeft((RectTransform)action.transform, 1056f, 11f, 120f, 34f);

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
            minus = SovietUiStyle.CreateButton("Minus", row, "-", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => { quantity = Mathf.Max(1, quantity - 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)minus.transform, 930f, 11f, 36f, 34f);
            plus = SovietUiStyle.CreateButton("Plus", row, "+", 14, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => { quantity = Mathf.Min(maxQuantity, quantity + 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)plus.transform, 1010f, 11f, 36f, 34f);
            refresh();
            return row;
        }

        private void Trade(Func<TradeResult> execute, string verb, string name, int quantity)
        {
            try
            {
                var result = execute();
                if (result == null)
                {
                    SetStatus("NO ANSWER FROM " + MerchantName(ActiveMerchant(PluginServices.Coordinator?.CurrentProfile)), false);
                }
                else if (result.Success)
                {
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
            Refresh();
        }

        private void SetStatus(string text, bool ok)
        {
            _status.color = ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            _status.text = text;
        }
    }
}
