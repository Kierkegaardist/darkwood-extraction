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
        internal enum Tab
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
        private const string MedUpgradeId = "med_station";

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

            _specialty = SovietUiStyle.CreateText("Specialty", card, string.Empty, 18, SovietUiStyle.MossBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_specialty, 12);
            SovietUiStyle.TopLeft(_specialty.rectTransform, 40f, 90f, 790f, 26f);
            _next = SovietUiStyle.CreateText("Next", card, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_next, 12);
            SovietUiStyle.TopLeft(_next.rectTransform, 40f, 117f, 790f, 24f);

            _credits = SovietUiStyle.CreateHeading("Credits", card, string.Empty, 24, SovietUiStyle.Ember, TextAnchor.MiddleRight);
            SovietUiStyle.TopLeft(_credits.rectTransform, 850f, 88f, 430f, 30f);
            _standing = SovietUiStyle.CreateText("Standing", card, string.Empty, 18, SovietUiStyle.MossBright, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.TopLeft(_standing.rectTransform, 850f, 118f, 430f, 24f);

            for (int i = 0; i < TabLabels.Length; i++)
            {
                var tab = (Tab)i;
                _tabs[i] = SovietUiStyle.CreateButton(TabLabels[i] + "Tab", card, TabLabels[i], 21, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => SetTab(tab));
                SovietUiStyle.TopLeft((RectTransform)_tabs[i].transform, 40f + i * 250f, 150f, 240f, 46f);
            }

            _rows = SovietUiStyle.CreateScrollArea("Rows", card, 40f, 206f, Width - 80f, 608f, 3f);

            _status = SovietUiStyle.CreateText("Status", card, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_status, 12);
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 828f, 1030f, 48f);
            var close = SovietUiStyle.CreateButton("Close", card, "[CLOSE]", 19, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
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
            var empty = SovietUiStyle.CreateText("Empty", row, text, 20, SovietUiStyle.Ash, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.Stretch(empty.rectTransform, 0f, 0f, 0f, 0f);
        }

        /// <summary>One clipped line or block of text placed inside a row.</summary>
        private static Text AddText(RectTransform row, string content, int size, Color color, FontStyle style, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", row, content, size, color, TextAnchor.UpperLeft, style);
            SovietUiStyle.FitText(text, 10);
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

                var row = SovietUiStyle.CreateRow(_rows, 190f, SovietUiStyle.RowTint);
                AddText(row, title, 22, SovietUiStyle.Bone, FontStyle.Bold, 16f, 10f, priority ? 640f : 880f, 30f);
                if (priority)
                    AddText(row, "[PRIORITY / GATE]", 20, SovietUiStyle.Ember, FontStyle.Bold, 676f, 11f, 240f, 28f);
                AddText(row, definition != null ? definition.Description : ContractText.Objective(entry), 17, SovietUiStyle.Ash, FontStyle.Normal, 16f, 42f, 880f, 24f);

                var bar = SovietUiStyle.CreateProgressBar("Progress", row, SovietUiStyle.SurfaceDeep, ready ? SovietUiStyle.MossBright : SovietUiStyle.Ember);
                SovietUiStyle.TopLeft(bar, 16f, 76f, 640f, 26f);
                SovietUiStyle.SetProgress(bar, progress / (float)Mathf.Max(1, entry.Target));
                AddText(row, progress + " / " + entry.Target, 20, SovietUiStyle.Bone, FontStyle.Bold, 676f, 76f, 220f, 28f);

                AddText(row, "REWARD: " + RewardText(definition), 18, SovietUiStyle.MossBright, FontStyle.Bold, 16f, 116f, 880f, 26f);
                if (!ready && !string.IsNullOrEmpty(reason))
                    AddText(row, reason, 15, SovietUiStyle.Ash, FontStyle.Normal, 16f, 152f, 880f, 22f);

                string instanceId = entry.InstanceId;
                AddButton(row, "[TURN IN]", SovietUiStyle.Moss, SovietUiStyle.Bone, ready, 940f, 24f, 250f, 62f,
                    () => Request(c => c.RequestTurnInContract(instanceId), p => HasContract(p, instanceId), "CONTRACT CLOSED: " + title, "TURN-IN REFUSED"));
                // A finished contract is a reward waiting to be collected, so it cannot be thrown away.
                // Priority contracts gate the campaign and come straight back, so they cannot be either.
                AddButton(row, "[REROLL (" + rerollCost + " CR)]", SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, !priority && !entry.Completed && profile.Credits >= rerollCost, 940f, 106f, 250f, 50f,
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
            AddTreatmentRow(profile);
            AddDefenseRows(profile);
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

            var row = SovietUiStyle.CreateRow(_rows, 116f, SovietUiStyle.RowTint);
            AddText(row, name, 20, SovietUiStyle.Bone, FontStyle.Bold, 14f, 8f, 440f, 26f);
            AddText(row, "LV " + level + " / " + definition.MaxLevel, 18, SovietUiStyle.MossBright, FontStyle.Bold, 470f, 9f, 180f, 24f);
            AddText(row, definition.Summary, 15, SovietUiStyle.Ash, FontStyle.Italic, 14f, 36f, 650f, 22f);
            AddText(row, "NOW:  " + (current != null ? current.Description : "Basic issue"), 15, SovietUiStyle.Bone, FontStyle.Normal, 14f, 60f, 650f, 22f);

            if (next == null)
            {
                var mark = SovietUiStyle.CreateStamp("Maxed", row, "MAXED", 24, SovietUiStyle.MossBright, new Vector2(170f, 54f), -4f);
                SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(170f, 54f));
                return;
            }

            AddText(row, "NEXT: " + next.Description, 15, SovietUiStyle.Bone, FontStyle.Bold, 14f, 84f, 650f, 22f);
            AddText(row, "COST: " + next.Credits + " CR", 17, profile.Credits >= next.Credits ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, FontStyle.Bold, 680f, 8f, 320f, 24f);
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
                        owned >= material.Amount ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright, FontStyle.Bold, 680f, y, 320f, 22f);
                    y += 25f;
                }
            }

            string reason;
            bool allowed = service.CanUpgrade(profile, upgradeId, out reason);
            AddButton(row, "[UPGRADE]", SovietUiStyle.Moss, SovietUiStyle.Bone, allowed, 1020f, 14f, 176f, 48f,
                () => Request(c => c.RequestPurchaseUpgrade(upgradeId), p => UpgradeLevel(p, upgradeId), name + " NOW LV " + (level + 1), "UPGRADE REFUSED"));
            if (!allowed && !string.IsNullOrEmpty(reason))
                AddText(row, reason, 14, SovietUiStyle.BloodBright, FontStyle.Normal, 1020f, 66f, 180f, 46f);
        }

        /// <summary>One treatment can be prepared at a time; it leaves with the next deployment.</summary>
        private void AddTreatmentRow(CampaignProfile profile)
        {
            var service = PluginServices.Upgrades;
            int level = service != null ? service.GetCurrentLevel(profile, MedUpgradeId) : profile.Upgrades != null ? profile.Upgrades.MedStationLevel : 0;
            bool prepared = IsTreatmentPrepared(profile);
            var modifiers = HideoutPower.Modifiers(profile);
            int cost = HideoutPower.Cost(profile, HideoutPower.TreatmentCost);

            var row = SovietUiStyle.CreateRow(_rows, 116f, prepared ? SovietUiStyle.Alpha(SovietUiStyle.Moss, 0.5f) : SovietUiStyle.RowTint);
            AddText(row, "MED STATION \u2014 EMERGENCY TREATMENT", 20, SovietUiStyle.Bone, FontStyle.Bold, 14f, 8f, 800f, 26f);
            AddText(row, "TRIGGERS AT " + Percent(modifiers.EmergencyTriggerHealthFraction) + " HP, HEALS +" + Percent(modifiers.EmergencyHealFraction),
                17, SovietUiStyle.MossBright, FontStyle.Bold, 14f, 38f, 800f, 24f);
            AddText(row, "Goes with you when you deploy: returned if the deployment is refunded, consumed once you are in the raid.",
                15, SovietUiStyle.Ash, FontStyle.Italic, 14f, 66f, 800f, 42f);

            if (level < 1 || prepared)
            {
                var status = SovietUiStyle.CreateText("Status", row, prepared ? "PREPARED FOR NEXT RAID" : "LOCKED \u2014 MED STATION LV 1", 18,
                    prepared ? SovietUiStyle.MossBright : SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
                SovietUiStyle.FitText(status, 12);
                SovietUiStyle.TopLeft(status.rectTransform, 830f, 14f, 366f, 48f);
                return;
            }

            string refusal = HideoutPower.PowerRefusal(profile, cost)
                ?? HideoutPower.Refusal(PluginServices.HideoutActions?.QuotePrepareEmergencyTreatment(profile));
            AddButton(row, "[PREPARE (" + cost + " FUEL)]", SovietUiStyle.Moss, SovietUiStyle.Bone, refusal == null, 940f, 14f, 256f, 48f,
                () => Request(c => c.RequestPrepareEmergencyTreatment(), p => IsTreatmentPrepared(p).ToString(), "EMERGENCY TREATMENT PREPARED (-" + cost + " FUEL)", "TREATMENT REFUSED"));
            if (refusal != null)
                AddText(row, refusal, 15, SovietUiStyle.BloodBright, FontStyle.Bold, 940f, 68f, 256f, 40f).alignment = TextAnchor.UpperCenter;
        }

        // ---- defense ---------------------------------------------------------------------

        /// <summary>Heat, perimeter and traps at a glance, with one more row for every fixture that needs work.</summary>
        private void AddDefenseRows(CampaignProfile profile)
        {
            var hideout = profile.Hideout;
            if (hideout == null)
                return;
            bool pending = hideout.PendingSiege != null;
            var row = SovietUiStyle.CreateRow(_rows, 76f, pending ? SovietUiStyle.Alpha(SovietUiStyle.Blood, 0.45f) : SovietUiStyle.RowTint);
            string note = pending
                ? SiegeText.Kind(hideout.PendingSiege.Kind) + " TIER " + hideout.PendingSiege.ThreatTier + " AT THE DOOR"
                : SiegeText.HeatNote(hideout);
            AddText(row, "HIDEOUT DEFENSE" + (note.Length > 0 ? " \u2014 " + note : string.Empty), 20, SovietUiStyle.Bone, FontStyle.Bold, 14f, 8f, 900f, 26f);
            AddText(row, "HEAT: " + SiegeText.Heat(hideout) + "/" + SiegeText.MaxHeat, 17, SiegeText.HeatColor(hideout), FontStyle.Bold, 14f, 42f, 180f, 24f);

            var perimeter = PluginServices.Fortifications;
            int total = perimeter != null ? perimeter.TotalPerimeterCount : 0;
            int fortified = perimeter != null ? perimeter.FortifiedPerimeterCount : 0;
            AddText(row, "PERIMETER FORTIFIED: " + fortified + "/" + total, 17, total > 0 && fortified >= total ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 210f, 42f, 330f, 24f);
            int armed = 0;
            if (hideout.PlacedTraps != null)
            {
                foreach (var trap in hideout.PlacedTraps)
                {
                    if (trap != null && trap.Armed && !trap.Triggered)
                        armed++;
                }
            }
            AddText(row, "TRAPS ARMED: " + armed + "/" + HideoutFortificationCatalog.MaxPlacedTraps, 17, armed > 0 ? SovietUiStyle.MossBright : SovietUiStyle.Bone,
                FontStyle.Bold, 560f, 42f, 330f, 24f);
            if (pending)
                AddButton(row, "[DEFEND HIDEOUT]", SovietUiStyle.Blood, SovietUiStyle.Bone, true, 940f, 14f, 256f, 48f, OnDefend);

            float mult = PluginServices.OvenPerks?.ResolveModifiers(profile).BarricadeHpMultiplier ?? 1f;
            foreach (var spec in HideoutFortificationCatalog.GetSpecs(hideout.LayoutId, hideout.LayoutVersion))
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

            var row = SovietUiStyle.CreateRow(_rows, 48f, SovietUiStyle.RowTint);
            AddText(row, name, 17, SovietUiStyle.Bone, FontStyle.Bold, 34f, 13f, 270f, 24f);
            AddText(row, damage, 16, SovietUiStyle.BloodBright, FontStyle.Bold, 314f, 13f, 320f, 24f);
            if (refusal != null)
                AddText(row, refusal, 14, SovietUiStyle.Ash, FontStyle.Normal, 644f, 5f, 280f, 38f).alignment = TextAnchor.MiddleRight;
            AddButton(row, "[REPAIR (" + price + ")]", SovietUiStyle.Moss, SovietUiStyle.Bone, refusal == null, 940f, 5f, 256f, 38f,
                () => Request(c => c.RequestRepairFixture(fixtureId), p => FixtureState(p, fixtureId), name + " REPAIRED (-" + price + ")", "REPAIR REFUSED"));
        }

        /// <summary>Empty for a sound fixture. A door that was never hung counts as sound.</summary>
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

        /// <summary>Why the fixture cannot be repaired now, or null when it can. A quote that fails costs only its own button.</summary>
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
                var locked = SovietUiStyle.CreateRow(_rows, 220f, SovietUiStyle.Alpha(SovietUiStyle.SurfaceDeep, 0.92f));
                var mark = SovietUiStyle.CreateStamp("Locked", locked, "REQUIRES FIELD RADIO DESK LV " + CallInRadioLevel, 30, SovietUiStyle.Ember, new Vector2(720f, 84f), -3f);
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

                var row = SovietUiStyle.CreateRow(_rows, 144f, SovietUiStyle.RowTint);
                AddText(row, name + " — " + merchant.RoleTag, 21, SovietUiStyle.Bone, FontStyle.Bold, 16f, 12f, 880f, 30f);
                AddText(row, "PAYS " + BonusTag(merchant) + ": " + Specialties(merchant), 17, SovietUiStyle.MossBright, FontStyle.Bold, 16f, 50f, 880f, 26f);
                AddText(row, "\"" + merchant.Greeting + "\"", 16, SovietUiStyle.Ash, FontStyle.Italic, 16f, 84f, 880f, 44f);
                string refusal = null;
                if (!visiting)
                {
                    refusal = unpowered ?? (profile.Credits < cost ? "NOT ENOUGH CREDITS" : null)
                        ?? HideoutPower.Refusal(PluginServices.HideoutActions?.QuoteRadioCallIn(profile, merchantId));
                }
                AddButton(row, visiting ? "[VISITING NOW]" : "[SUMMON]\n" + price, visiting ? SovietUiStyle.SurfaceRow : SovietUiStyle.Moss,
                    SovietUiStyle.Bone, !visiting && refusal == null, 940f, 24f, 250f, 60f,
                    () => Request(c => c.RequestCallMerchant(merchantId), ActiveMerchantId, name + " IS ON THE WAY (-" + cost + " CR, -" + fuel + " FUEL)", "NO ANSWER ON THE RADIO"));
                if (!visiting)
                    AddText(row, refusal ?? "GEN ON", 15, refusal != null ? SovietUiStyle.BloodBright : SovietUiStyle.MossBright, FontStyle.Bold, 940f, 90f, 250f, 40f).alignment = TextAnchor.UpperCenter;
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
            BuildRow("buy:" + offer.TypeId, title, detail, price, MaxBuyQuantity, credits, "[BUY]", SovietUiStyle.Moss,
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
                var row = BuildRow("sell:" + instanceId, title, detail, unitPrice, Mathf.Max(1, item.Amount), int.MaxValue, "[SELL]", SovietUiStyle.Blood,
                    quantity => Trade(() => trade.SellItemInstance(instanceId, quantity), "SOLD", name, quantity));
                if (IsSpecialty(item.TypeId, merchant))
                {
                    var badge = SovietUiStyle.CreateStamp("Bonus", row, BonusTag(merchant), 18, SovietUiStyle.MossBright, new Vector2(88f, 36f), -3f);
                    SovietUiStyle.Anchor((RectTransform)badge.transform.parent, new Vector2(0f, 0.5f), new Vector2(566f, 0f), new Vector2(88f, 36f));
                }
            }
            return count;
        }

        private RectTransform BuildStampRow(string title, string detail, string stamp)
        {
            var row = BuildRowText(title, detail);
            var mark = SovietUiStyle.CreateStamp("Stamp", row, stamp, 18, SovietUiStyle.BloodBright, new Vector2(150f, 38f), -3f);
            SovietUiStyle.Anchor((RectTransform)mark.transform.parent, new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(150f, 38f));
            return row;
        }

        private RectTransform BuildRowText(string title, string detail)
        {
            var row = SovietUiStyle.CreateRow(_rows, RowHeight, SovietUiStyle.RowTint);
            var name = SovietUiStyle.CreateText("Name", row, title.ToUpperInvariant(), 20, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(name, 13);
            SovietUiStyle.TopLeft(name.rectTransform, 12f, 4f, 546f, 28f);
            var info = SovietUiStyle.CreateText("Detail", row, detail, 15, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(info, 11);
            SovietUiStyle.TopLeft(info.rectTransform, 12f, 34f, 546f, 22f);
            return row;
        }

        private RectTransform BuildRow(string key, string title, string detail, int unitPrice, int maxQuantity, int credits, string verb, Color color, Action<int> onTrade)
        {
            var row = BuildRowText(title, detail);

            int stored;
            int quantity = _quantities.TryGetValue(key, out stored) ? Mathf.Clamp(stored, 1, maxQuantity) : 1;

            var price = SovietUiStyle.CreateText("Price", row, string.Empty, 18, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(price, 11);
            SovietUiStyle.TopLeft(price.rectTransform, 660f, 6f, 190f, 50f);
            var amount = SovietUiStyle.CreateText("Quantity", row, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.TopLeft(amount.rectTransform, 920f, 10f, 46f, 42f);

            var action = SovietUiStyle.CreateButton("Action", row, verb, 18, color, SovietUiStyle.Bone, () => onTrade(quantity));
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
            minus = SovietUiStyle.CreateButton("Minus", row, "-1", 18, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => { quantity = Mathf.Max(1, quantity - 1); refresh(); });
            SovietUiStyle.TopLeft((RectTransform)minus.transform, 866f, 10f, 50f, 42f);
            plus = SovietUiStyle.CreateButton("Plus", row, "+1", 18, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, () => { quantity = Mathf.Min(maxQuantity, quantity + 1); refresh(); });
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
            _status.color = ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            _status.text = text;
        }
    }
}
