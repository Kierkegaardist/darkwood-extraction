using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Stark monochrome debrief report shown after every run and siege.</summary>
    internal sealed class RaidDebriefPanel
    {
        private const float Width = 1060f;
        private const float Height = 890f;
        private const float Inner = Width - 48f;
        private const int MaxUpdateLines = 6;
        private const float ContractLineHeight = 19f;
        private const float ListTop = 232f;
        private const float ListBottom = 610f;
        private const float ButtonOffset = 206f;

        private readonly GameObject _root;
        private readonly Text _title;
        private readonly Text _stamp;
        private readonly Text _facts;
        private readonly Text _combat;
        private readonly GameObject _hvtBadge;
        private readonly Text _hvtText;
        private readonly Text _badges;
        private readonly Text _contracts;
        private readonly Text _next;
        private readonly Text _heat;
        private readonly Text _credits;
        private readonly Text _listHeading;
        private readonly Text _totals;
        private readonly GameObject _essenceBadge;
        private readonly Text _essenceText;
        private readonly Text _error;
        private readonly GameObject _errorBanner;
        private readonly RectTransform _items;
        private readonly UButton _action;
        private readonly UButton _abandon;
        private bool _retry;
        private bool _siege;
        private float _clickedAt = -100f;

        internal RaidDebriefPanel(Transform parent)
        {
            var card = SovietUiStyle.CreateDocumentCard("Debrief", parent, new Vector2(Width, Height), "RAID SUMMARY", string.Empty);
            _root = card.gameObject;
            _title = card.Find("Title").GetComponent<Text>();

            _stamp = SovietUiStyle.CreateStamp("Outcome", card, "EXTRACTED", 22, SovietUiStyle.MossBright, new Vector2(340f, 54f), 0f);
            SovietUiStyle.Anchor((RectTransform)_stamp.transform.parent, new Vector2(1f, 1f), new Vector2(-24f, -68f), new Vector2(340f, 54f));

            _facts = SovietUiStyle.CreateText("Facts", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_facts, 10);
            _facts.lineSpacing = 1.25f;
            SovietUiStyle.TopLeft(_facts.rectTransform, 24f, 68f, 620f, 96f);

            _combat = SovietUiStyle.CreateText("Combat", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_combat, 10);
            SovietUiStyle.TopLeft(_combat.rectTransform, 24f, 170f, 500f, 24f);

            var hvt = SovietUiStyle.CreatePanel("HvtBadge", card, SovietUiStyle.Rgb(0x1E, 0x26, 0x1C), false);
            SovietUiStyle.TopLeft(hvt.rectTransform, 540f, 168f, 496f, 26f);
            _hvtBadge = hvt.gameObject;
            SovietUiStyle.CreateFrame("Rule", hvt.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.72f));
            _hvtText = SovietUiStyle.CreateText("Text", hvt.transform, string.Empty, 12, SovietUiStyle.MossBright, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.FitText(_hvtText, 9);
            SovietUiStyle.Stretch(_hvtText.rectTransform, 8f, 2f, 8f, 2f);

            _badges = SovietUiStyle.CreateText("Badges", card, string.Empty, 12, SovietUiStyle.Ember, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_badges, 9);
            SovietUiStyle.TopLeft(_badges.rectTransform, 24f, 200f, Inner, 24f);

            _contracts = SovietUiStyle.CreateText("Contracts", card, string.Empty, 12, SovietUiStyle.MossBright, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_contracts, 9);

            _listHeading = SovietUiStyle.CreateHeading("ListHeading", card, string.Empty, 14, SovietUiStyle.Ember, TextAnchor.UpperLeft);
            _items = SovietUiStyle.CreateScrollArea("Items", card, 24f, ListTop + 28f, Inner, ListBottom - ListTop - 28f, 2f);

            _totals = SovietUiStyle.CreateText("Totals", card, string.Empty, 14, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_totals, 10);
            SovietUiStyle.TopLeft(_totals.rectTransform, 24f, 622f, Inner, 90f);

            var essence = SovietUiStyle.CreatePanel("EssenceBadge", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(essence.rectTransform, 756f, 622f, 280f, 38f);
            _essenceBadge = essence.gameObject;
            SovietUiStyle.CreateFrame("Rule", essence.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.78f));
            _essenceText = SovietUiStyle.CreateHeading("Text", essence.transform, string.Empty, 15, SovietUiStyle.Ember, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(_essenceText, 11);
            SovietUiStyle.Stretch(_essenceText.rectTransform, 8f, 2f, 8f, 2f);

            _next = SovietUiStyle.CreateText("NextVisitor", card, string.Empty, 12, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_next, 9);
            SovietUiStyle.TopLeft(_next.rectTransform, 24f, 718f, 420f, 24f);
            _heat = SovietUiStyle.CreateText("Heat", card, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_heat, 10);
            SovietUiStyle.TopLeft(_heat.rectTransform, 454f, 718f, 582f, 24f);

            _credits = SovietUiStyle.CreateText("Credits", card, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_credits, 12);
            SovietUiStyle.TopLeft(_credits.rectTransform, 24f, 622f, 700f, 28f);

            var banner = SovietUiStyle.CreatePanel("ErrorBanner", card, SovietUiStyle.Rgb(0x4E, 0x12, 0x12), false);
            SovietUiStyle.TopLeft(banner.rectTransform, 24f, 750f, Inner, 42f);
            _errorBanner = banner.gameObject;
            SovietUiStyle.CreateFrame("Rule", banner.transform, SovietUiStyle.BloodBright);
            _error = SovietUiStyle.CreateText("Error", banner.transform, string.Empty, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.AddOutline(_error);
            SovietUiStyle.FitText(_error, 10);
            SovietUiStyle.Stretch(_error.rectTransform, 12f, 2f, 12f, 2f);

            _action = SovietUiStyle.CreateButton("Action", card, string.Empty, 15, SovietUiStyle.Moss, SovietUiStyle.Bone, OnAction);
            _abandon = SovietUiStyle.CreateButton("Abandon", card, "ABANDON RAID", 15, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnAbandon);
            PlaceButton(_action, 0f);
            PlaceButton(_abandon, ButtonOffset);
            _abandon.gameObject.SetActive(false);
            _root.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _action.gameObject; }
        }

        internal void Show(RaidSummaryReport summary, bool retryRequired, string errorMessage)
        {
            summary = summary ?? new RaidSummaryReport();
            Open(false, retryRequired);

            bool extracted = summary.Outcome == RunOutcomeKind.Extracted;
            bool refunded = summary.Outcome == RunOutcomeKind.Refunded;
            bool kept = extracted || refunded;
            SovietUiStyle.SetStamp(_stamp, OutcomeText(summary.Outcome), extracted ? SovietUiStyle.MossBright : refunded ? SovietUiStyle.Ember : SovietUiStyle.BloodBright);

            string facts = "SECTOR: " + summary.SectorDisplayName + "\nSURVIVED: " + SovietUiStyle.Clock(summary.SurvivalSeconds);
            if (extracted && !string.IsNullOrEmpty(summary.ExtractionPointName))
                facts += "\nEXIT: " + summary.ExtractionPointName;
            if (extracted)
                facts += "\nMETHOD: " + MethodText(summary);
            _facts.text = facts;

            _combat.text = "KILLS: " + summary.PlayerKills + "  (SCAVS: " + summary.ScavKills + " / MUTANTS: " + summary.MutantKills + ")";
            _hvtBadge.SetActive(summary.HvtDefeated);
            _hvtText.text = "HVT DEFEATED: " + (string.IsNullOrEmpty(summary.HvtName) ? "UNKNOWN" : summary.HvtName.ToUpperInvariant());
            FillUpdates(summary.ContractUpdates, summary.QuestUpdates);
            _next.text = string.IsNullOrEmpty(summary.NextMerchantName) ? string.Empty : "NEXT VISITOR: " + summary.NextMerchantName.ToUpperInvariant();

            var badges = new List<string>();
            if (ConditionText.IsSpecial(summary.ConditionDisplayName))
                badges.Add("CONDITION: " + summary.ConditionDisplayName.ToUpperInvariant());
            // CreditsDelta already includes the bounties.
            int conditionCredits = Math.Max(0, summary.CreditsDelta - summary.FactionBountyCredits);
            if (conditionCredits > 0)
                badges.Add("+" + conditionCredits + " CR CONDITION BONUS");
            if (summary.ReachedNightfall)
                badges.Add("NIGHTFALL REACHED");
            if (summary.LootedLastTransmission)
                badges.Add("RADIO CACHE RECOVERED");
            if (summary.VaultsUnlocked > 0)
                badges.Add("VAULTS UNLOCKED: " + summary.VaultsUnlocked);
            _badges.text = string.Join("  \u2022  ", badges.ToArray());

            string heading = extracted ? "BROUGHT BACK" : refunded ? "RETURNED" : "LOST";
            var secured = summary.SecuredItems;
            bool anySecured = secured != null && secured.Count > 0;
            SovietUiStyle.Clear(_items);
            _listHeading.text = string.Empty;
            AddTeam(summary.Squad);
            if (anySecured)
            {
                Head("SECURED (" + (summary.SecuredItemCount > 0 ? summary.SecuredItemCount : secured.Count) + ")");
                FillItems(secured);
            }
            Head(heading);
            FillItems(kept ? summary.RecoveredItems : summary.LostItems);

            string totals = extracted ? "HAUL VALUE: " + summary.EstimatedHaulValue + " CR"
                : refunded ? "NO LOSSES"
                : "LOST VALUE: " + summary.LostKitValue + " CR";
            totals += "     STANDING: " + SovietUiStyle.Signed(summary.StandingDelta);
            if (summary.TradeCredits != 0)
                totals += "     TRADE: " + SovietUiStyle.Signed(summary.TradeCredits) + " CR";
            if (summary.IsVisit)
                totals += "     VISIT: NO TIME PASSED";
            if (summary.FactionBountyCredits > 0)
                totals += "     RIVAL BOUNTY: +" + summary.FactionBountyCredits + " CR";
            string factionRep = FormatFactionDeltas(summary.FactionStandingDeltas);
            if (factionRep.Length > 0)
                totals += "\nFACTION REP: " + factionRep;
            if (summary.WarUpdates != null && summary.WarUpdates.Count > 0)
                totals += "\nWAR: " + string.Join("  \u2022  ", summary.WarUpdates.ToArray());
            if (summary.PeopleUpdates != null && summary.PeopleUpdates.Count > 0)
                totals += "\nMEN: " + string.Join("  \u2022  ", summary.PeopleUpdates.ToArray());
            if (!string.IsNullOrEmpty(summary.EntryKeyConsumedName))
                totals += (summary.EntryKeyRefunded ? "\nENTRY KEY REFUNDED: " : "\nENTRY KEY USED: ") + summary.EntryKeyConsumedName.ToUpperInvariant();
            if (summary.InsuranceFeePaid > 0 || !string.IsNullOrEmpty(summary.InsuranceStatus))
                totals += "\n" + InsuranceText(summary);
            if (summary.ReclaimedIssuedCount > 0)
                totals += "\nISSUED ITEMS RECLAIMED: " + summary.ReclaimedIssuedCount;
            if (!string.IsNullOrEmpty(summary.Notes))
                totals += "\n" + summary.Notes;
            _totals.text = totals;
            FillEssence(summary.RawEssenceEarned, 622f, 90f, extracted && summary.ReachedNightfall);

            _heat.text = retryRequired ? string.Empty
                : (summary.HeatDelta < 0 ? string.Empty : "+") + summary.HeatDelta + " HEAT \u2192 " + summary.HeatAfter + "/" + SiegeText.MaxHeat
                    + (summary.SiegeTriggered ? "   ATTACK INCOMING" : string.Empty);
            _heat.color = summary.SiegeTriggered ? SovietUiStyle.BloodBright : SiegeText.HeatColor(summary.HeatAfter);
            FillFooter(retryRequired, errorMessage);

            bool canAbandon = retryRequired && (PluginServices.Coordinator as RaidCoordinator)?.ActivationMirrorPending == true;
            _abandon.gameObject.SetActive(canAbandon);
            _abandon.interactable = true;
            PlaceButton(_action, canAbandon ? -ButtonOffset : 0f);
        }

        internal void ShowSiege(SiegeSummaryReport summary, bool retryRequired, string errorMessage)
        {
            summary = summary ?? new SiegeSummaryReport();
            Open(true, retryRequired);

            bool victory = summary.Outcome == SiegeOutcomeKind.Victory;
            bool refunded = summary.Outcome == SiegeOutcomeKind.Refunded;
            SovietUiStyle.SetStamp(_stamp, SiegeText.Outcome(summary.Outcome),
                victory ? SovietUiStyle.MossBright : refunded ? SovietUiStyle.Ember : SovietUiStyle.BloodBright);
            _facts.text = "ATTACK: " + SiegeText.Kind(summary.Kind, summary.AttackerFactionId) + "\nTHREAT: TIER " + summary.ThreatTier
                + "\nSURVIVED: " + SovietUiStyle.Clock(summary.SurvivalSeconds) + "\nFUEL BURNED: " + summary.FuelConsumed;
            _combat.text = "KILLS: " + summary.EnemiesDefeated;
            _hvtBadge.SetActive(false);
            _badges.text = string.Empty;
            _next.text = string.Empty;
            FillUpdates(summary.ContractUpdates, summary.QuestUpdates);

            SovietUiStyle.Clear(_items);
            _listHeading.text = string.Empty;
            AddTeam(summary.Squad);
            if (victory)
                AddSection("REWARDS", summary.RewardItems);
            AddSection("LOST IN SIEGE", summary.LostItems);
            if (!victory)
                AddSection("REWARDS", summary.RewardItems);
            AddSection(refunded ? "RETURNED" : "KEPT", summary.RecoveredItems);
            if (_listHeading.text.Length == 0)
            {
                _listHeading.text = "ITEMS";
                FillItems(null);
            }

            _credits.text = "CREDITS: " + SovietUiStyle.Signed(summary.CreditsDelta) + " CR";
            _credits.color = summary.CreditsDelta > 0 ? SovietUiStyle.MossBright : summary.CreditsDelta < 0 ? SovietUiStyle.BloodBright : SovietUiStyle.Bone;
            string totals = "STANDING: " + SovietUiStyle.Signed(summary.StandingDelta);
            if (summary.LostKitValue > 0)
                totals += "     LOST VALUE: " + summary.LostKitValue + " CR";
            if (summary.ReclaimedIssuedCount > 0)
                totals += "\nISSUED ITEMS RECLAIMED: " + summary.ReclaimedIssuedCount;
            if (!string.IsNullOrEmpty(summary.Notes))
                totals += "\n" + summary.Notes;
            if (summary.PeopleUpdates != null && summary.PeopleUpdates.Count > 0)
                totals += "\nMEN: " + string.Join("  \u2022  ", summary.PeopleUpdates.ToArray());
            if (!string.IsNullOrEmpty(summary.BonusNotes))
                totals += "\n" + summary.BonusNotes;
            _totals.text = totals;
            FillEssence(summary.RawEssenceEarned, 654f, 60f);
            _heat.text = retryRequired ? string.Empty : "HEAT NOW: " + summary.HeatAfter + "/" + SiegeText.MaxHeat;
            _heat.color = SiegeText.HeatColor(summary.HeatAfter);

            FillFooter(retryRequired, errorMessage);
            bool canAbandon = retryRequired && (PluginServices.Coordinator as RaidCoordinator)?.SiegeActivationMirrorPending == true;
            _abandon.gameObject.SetActive(canAbandon);
            _abandon.interactable = true;
            PlaceButton(_action, canAbandon ? -ButtonOffset : 0f);
        }

        internal void HideSiege()
        {
            if (_siege)
                Hide();
        }

        private void Open(bool siege, bool retryRequired)
        {
            _siege = siege;
            _retry = retryRequired;
            _clickedAt = -100f;
            _title.text = siege ? "SIEGE SUMMARY" : "RAID SUMMARY";
            _credits.gameObject.SetActive(siege);
            _items.anchoredPosition = Vector2.zero;
            _root.SetActive(true);
        }

        private void FillEssence(int earned, float totalsTop, float totalsHeight, bool night = false)
        {
            bool harvested = earned > 0;
            _essenceBadge.SetActive(harvested);
            _essenceText.text = "+" + earned + " RAW ESSENCE" + (night ? " (NIGHT)" : string.Empty);
            SovietUiStyle.TopLeft(_totals.rectTransform, 24f, totalsTop, harvested ? 716f : Inner, totalsHeight);
        }

        private void AddSection(string heading, List<SummaryItemLine> lines)
        {
            if (lines == null || lines.Count == 0)
                return;
            Head(heading);
            FillItems(lines);
        }

        /// <summary>The first one has its place above the list.</summary>
        private void Head(string heading)
        {
            if (_listHeading.text.Length == 0)
                _listHeading.text = heading;
            else
                AddHeading(heading);
        }

        private void AddTeam(List<SquadReportLine> men)
        {
            if (men == null || men.Count == 0)
                return;
            Head("TEAM");
            foreach (var man in men)
            {
                var row = SovietUiStyle.CreateRow(_items, 30f, SovietUiStyle.RowTint);
                Cell(row, man.Name, 10f, 210f, SovietUiStyle.Bone);
                var bad = man.Status == SquadReportLine.Killed || man.Status == SquadReportLine.Hurt || man.Status == SquadReportLine.StillMissing;
                Cell(row, man.Status + (man.WentDown && man.Status != SquadReportLine.Killed ? "  \u2022  WENT DOWN" : string.Empty), 226f, 210f, bad ? SovietUiStyle.BloodBright : SovietUiStyle.MossBright);
                Cell(row, man.Rank + (man.Promoted ? "  \u2022  PROMOTED" : string.Empty), 442f, 190f, man.Promoted ? SovietUiStyle.Ember : SovietUiStyle.Ash);
                Cell(row, "KILLS " + man.Kills, 640f, 90f, man.Kills > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash);
                Cell(row, "SHOTS " + man.Shots, 736f, 100f, SovietUiStyle.Ash);
                Cell(row, "FIRST AID " + man.Aid, 842f, 130f, man.Aid > 0 ? SovietUiStyle.Bone : SovietUiStyle.Ash);
            }
        }

        private static void Cell(Transform row, string text, float x, float width, Color color)
        {
            var cell = SovietUiStyle.CreateText("Cell", row, text, 13, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(cell, 9);
            SovietUiStyle.TopLeft(cell.rectTransform, x, 0f, width, 30f);
        }

        private void FillFooter(bool retryRequired, string errorMessage)
        {
            bool hasError = retryRequired || !string.IsNullOrEmpty(errorMessage);
            _errorBanner.SetActive(hasError);
            _error.text = string.IsNullOrEmpty(errorMessage)
                ? "NOT SAVED YET. RETRY BEFORE LEAVING."
                : errorMessage;

            SovietUiStyle.SetButtonLabel(_action, retryRequired ? "RETRY SAVE" : "RETURN TO HIDEOUT");
            SovietUiStyle.SetButtonFill(_action, retryRequired ? SovietUiStyle.Blood : SovietUiStyle.Moss);
            SovietUiStyle.SetButtonLabel(_abandon, _siege ? "ABANDON SIEGE" : "ABANDON RAID");
            _action.interactable = true;
        }

        private static void PlaceButton(UButton button, float x)
        {
            SovietUiStyle.Anchor((RectTransform)button.transform, new Vector2(0.5f, 0f), new Vector2(x, 26f), new Vector2(380f, 48f));
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void Tick()
        {
            if (!IsVisible)
                return;
            bool ready = Time.unscaledTime - _clickedAt > 2f;
            _action.interactable = ready;
            _abandon.interactable = ready;
        }

        private static string MethodText(RaidSummaryReport summary)
        {
            string kind = string.IsNullOrEmpty(summary.ExtractionKind) ? summary.ExtractionPointName : summary.ExtractionKind;
            bool shortcut = kind != null
                && (kind.IndexOf("shortcut", StringComparison.OrdinalIgnoreCase) >= 0 || kind.IndexOf("flare", StringComparison.OrdinalIgnoreCase) >= 0);
            return shortcut ? "VIA FLARE SHORTCUT" : "VIA RADIO";
        }

        private static string InsuranceText(RaidSummaryReport summary)
        {
            switch (summary.InsuranceStatus)
            {
                case "Refunded": return "INSURANCE: REFUNDED (+" + summary.InsuranceFeePaid + " CR)";
                case "Expired": return "INSURANCE: EXPIRED (KIT EXTRACTED)";
                case "Forfeited": return "INSURANCE: FORFEITED";
                default:
                    return "INSURANCE: " + summary.InsuranceRecoveredCount + " OF " + summary.InsuranceEligibleCount + " RECOVERED"
                        + (summary.InsuranceRecoveredCount > 0 ? " \u2014 ARRIVES AFTER NEXT RAID OR SIEGE" : string.Empty);
            }
        }

        private static void AddUpdates(List<string> lines, string label, List<string> updates)
        {
            if (updates == null)
                return;
            foreach (var update in updates)
            {
                if (!string.IsNullOrEmpty(update))
                    lines.Add(label + " \u2014 " + update);
            }
        }

        private void FillUpdates(List<string> contracts, List<string> quests)
        {
            var lines = new List<string>();
            AddUpdates(lines, "QUEST", quests);
            AddUpdates(lines, "CONTRACT", contracts);
            if (lines.Count > MaxUpdateLines)
            {
                int hidden = lines.Count - (MaxUpdateLines - 1);
                lines.RemoveRange(MaxUpdateLines - 1, hidden);
                lines.Add("+" + hidden + " MORE UPDATES");
            }
            _contracts.text = string.Join("\n", lines.ToArray());

            float height = lines.Count * ContractLineHeight;
            float top = ListTop + (lines.Count > 0 ? height + 12f : 0f);
            SovietUiStyle.TopLeft(_contracts.rectTransform, 24f, ListTop, Inner, height + 4f);
            SovietUiStyle.TopLeft(_listHeading.rectTransform, 24f, top, Inner, 24f);
            SovietUiStyle.TopLeft((RectTransform)_items.parent.parent, 24f, top + 28f, Inner, ListBottom - top - 28f);
        }

        private void FillItems(List<SummaryItemLine> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                AddLine(null, "\u2014 NONE \u2014", string.Empty);
                return;
            }
            foreach (var line in lines)
            {
                if (line == null)
                    continue;
                string name = string.IsNullOrEmpty(line.DisplayName) ? ItemText.Name(line.TypeId) : line.DisplayName;
                if (line.Amount > 1)
                    name += " x" + line.Amount;
                name += ItemText.Condition(line.TypeId, line.Durability, line.Ammo);
                if (line.Origin == ItemOrigin.FoundInRaid)
                    name += "  \u2022  FOUND";
                AddLine(line.TypeId, name, line.Origin == ItemOrigin.IssuedRecovery ? "ISSUED" : line.EstimatedValue + " CR");
            }
        }

        private void AddHeading(string text)
        {
            var row = SovietUiStyle.CreateRow(_items, 32f, Color.clear);
            var label = SovietUiStyle.CreateHeading("Heading", row, text, 14, SovietUiStyle.Ember, TextAnchor.LowerLeft);
            SovietUiStyle.Stretch(label.rectTransform, 4f, 0f, 4f, 3f);
        }

        private void AddLine(string typeId, string left, string right)
        {
            var row = SovietUiStyle.CreateRow(_items, 38f, SovietUiStyle.RowTint);
            float nameLeft = 10f;
            if (!string.IsNullOrEmpty(typeId))
            {
                SovietUiStyle.CreateItemSlot(row, typeId, 8f, 5f, 28f);
                nameLeft = 46f;
            }
            var name = SovietUiStyle.CreateText("Name", row, left, 13, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(name, 10);
            SovietUiStyle.Stretch(name.rectTransform, nameLeft, 0f, 136f, 0f);
            var value = SovietUiStyle.CreateText("Value", row, right, 13, right == "ISSUED" ? SovietUiStyle.Ash : SovietUiStyle.Ember, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(value.rectTransform, new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(124f, 38f));
        }

        private static string FormatFactionDeltas(Dictionary<string, int> deltas)
        {
            if (deltas == null || deltas.Count == 0)
                return string.Empty;
            var parts = new List<string>();
            for (int i = 0; i < FactionStandingPolicy.All.Count; i++)
            {
                var descriptor = FactionStandingPolicy.All[i];
                int delta = 0;
                if (deltas.TryGetValue(descriptor.FactionId, out var direct))
                    delta = direct;
                else
                {
                    foreach (var kv in deltas)
                    {
                        if (string.Equals(kv.Key, descriptor.FactionId, StringComparison.OrdinalIgnoreCase))
                        {
                            delta = kv.Value;
                            break;
                        }
                    }
                }
                if (delta != 0)
                    parts.Add(descriptor.ShortName + " " + SovietUiStyle.Signed(delta));
            }
            return string.Join("  \u2022  ", parts.ToArray());
        }

        private static string OutcomeText(RunOutcomeKind outcome)
        {
            switch (outcome)
            {
                case RunOutcomeKind.Extracted: return "EXTRACTED";
                case RunOutcomeKind.KilledInAction: return "KILLED IN ACTION";
                case RunOutcomeKind.Abandoned: return "ABANDONED";
                case RunOutcomeKind.Refunded: return "DEPLOYMENT REFUNDED";
                default: return "UNRESOLVED";
            }
        }

        private void OnAction()
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            Run(() =>
            {
                if (_retry)
                    coordinator.RetryPendingSettlement();
                else
                    coordinator.ReturnToHideoutFromSummary();
            });
        }

        private void OnAbandon()
        {
            var coordinator = PluginServices.Coordinator as RaidCoordinator;
            if (coordinator == null)
                return;
            if (_siege)
                Run(() => coordinator.RequestAbandonActiveSiege("Abandoned after siege backup checkpoint failure."));
            else
                Run(coordinator.AbandonActivationMirrorWait);
        }

        private void Run(Action action)
        {
            _clickedAt = Time.unscaledTime;
            _action.interactable = false;
            _abandon.interactable = false;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _errorBanner.SetActive(true);
                _error.text = ex.Message;
                PluginServices.Diagnostics?.LogError("[Debrief] Action failed: " + ex);
            }
        }
    }
}
