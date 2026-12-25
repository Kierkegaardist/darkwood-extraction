using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;
using UButton = UnityEngine.UI.Button;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>Stamped field report shown after every run and every siege.</summary>
    internal sealed class RaidDebriefPanel
    {
        private const int MaxContractLines = 4;
        private const float ContractLineHeight = 21f;
        private const float ListTop = 286f;
        private const float ListBottom = 636f;
        private const float ButtonOffset = 240f;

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
            var card = SovietUiStyle.CreateDocumentCard("Debrief", parent, new Vector2(1100f, 940f), "FIELD REPORT", "FORM 19\nFOR THE FILE");
            _root = card.gameObject;
            _title = card.Find("Title").GetComponent<Text>();

            _stamp = SovietUiStyle.CreateStamp("Outcome", card, "EXTRACTED", 36, SovietUiStyle.MossBright, new Vector2(430f, 82f), -5f);
            SovietUiStyle.Anchor((RectTransform)_stamp.transform.parent, new Vector2(1f, 1f), new Vector2(-56f, -112f), new Vector2(430f, 82f));

            _facts = SovietUiStyle.CreateText("Facts", card, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Normal);
            SovietUiStyle.FitText(_facts, 13);
            SovietUiStyle.TopLeft(_facts.rectTransform, 40f, 104f, 550f, 110f);
            _badges = SovietUiStyle.CreateText("Badges", card, string.Empty, 18, SovietUiStyle.Ember, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_badges, 12);
            SovietUiStyle.TopLeft(_badges.rectTransform, 40f, 254f, 1020f, 26f);
            _combat = SovietUiStyle.CreateText("Combat", card, string.Empty, 19, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_combat, 12);
            SovietUiStyle.TopLeft(_combat.rectTransform, 40f, 220f, 520f, 28f);
            var hvt = SovietUiStyle.CreatePanel("HvtBadge", card, SovietUiStyle.Moss, false);
            SovietUiStyle.TopLeft(hvt.rectTransform, 580f, 219f, 480f, 30f);
            _hvtBadge = hvt.gameObject;
            SovietUiStyle.CreateFrame("Rule", hvt.transform, SovietUiStyle.Alpha(SovietUiStyle.MossBright, 0.7f));
            _hvtText = SovietUiStyle.CreateText("Text", hvt.transform, string.Empty, 16, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.FitText(_hvtText, 11);
            SovietUiStyle.Stretch(_hvtText.rectTransform, 8f, 2f, 8f, 2f);
            _contracts = SovietUiStyle.CreateText("Contracts", card, string.Empty, 17, SovietUiStyle.MossBright, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_contracts, 11);

            _listHeading = SovietUiStyle.CreateHeading("ListHeading", card, string.Empty, 20, SovietUiStyle.Ember, TextAnchor.UpperLeft);
            _items = SovietUiStyle.CreateScrollArea("Items", card, 40f, ListTop + 32f, 1020f, ListBottom - ListTop - 32f, 2f);

            _totals = SovietUiStyle.CreateText("Totals", card, string.Empty, 21, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_totals, 13);
            SovietUiStyle.TopLeft(_totals.rectTransform, 40f, 646f, 1020f, 100f);
            var essence = SovietUiStyle.CreatePanel("EssenceBadge", card, SovietUiStyle.EmberDeep, false);
            SovietUiStyle.TopLeft(essence.rectTransform, 760f, 648f, 300f, 46f);
            _essenceBadge = essence.gameObject;
            SovietUiStyle.CreateFrame("Rule", essence.transform, SovietUiStyle.Alpha(SovietUiStyle.Ember, 0.8f));
            _essenceText = SovietUiStyle.CreateHeading("Text", essence.transform, string.Empty, 23, SovietUiStyle.Bone, TextAnchor.MiddleCenter);
            SovietUiStyle.FitText(_essenceText, 13);
            SovietUiStyle.Stretch(_essenceText.rectTransform, 8f, 2f, 8f, 2f);
            _next = SovietUiStyle.CreateText("NextVisitor", card, string.Empty, 18, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_next, 12);
            SovietUiStyle.TopLeft(_next.rectTransform, 40f, 750f, 410f, 26f);
            _heat = SovietUiStyle.CreateText("Heat", card, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.FitText(_heat, 12);
            SovietUiStyle.TopLeft(_heat.rectTransform, 460f, 748f, 600f, 30f);
            _credits = SovietUiStyle.CreateText("Credits", card, string.Empty, 23, SovietUiStyle.Bone, TextAnchor.UpperLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_credits, 14);
            SovietUiStyle.TopLeft(_credits.rectTransform, 40f, 644f, 700f, 30f);

            var banner = SovietUiStyle.CreatePanel("ErrorBanner", card, SovietUiStyle.Blood, false);
            SovietUiStyle.TopLeft(banner.rectTransform, 40f, 784f, 1020f, 46f);
            _errorBanner = banner.gameObject;
            SovietUiStyle.CreateFrame("Rule", banner.transform, SovietUiStyle.BloodBright);
            _error = SovietUiStyle.CreateText("Error", banner.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_error, 11);
            SovietUiStyle.Stretch(_error.rectTransform, 12f, 2f, 12f, 2f);

            _action = SovietUiStyle.CreateButton("Action", card, string.Empty, 23, SovietUiStyle.Moss, SovietUiStyle.Bone, OnAction);
            _abandon = SovietUiStyle.CreateButton("Abandon", card, "[ABANDON RAID]", 23, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, OnAbandon);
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
            SovietUiStyle.SetStamp(_stamp, OutcomeText(summary.Outcome), extracted ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright);

            string facts = "SECTOR: " + summary.SectorDisplayName + "\nSURVIVED: " + SovietUiStyle.Clock(summary.SurvivalSeconds);
            if (extracted && !string.IsNullOrEmpty(summary.ExtractionPointName))
                facts += "\nEXIT: " + summary.ExtractionPointName;
            if (extracted)
                facts += "\nMETHOD: " + MethodText(summary);
            _facts.text = facts;

            _combat.text = "KILLS: " + summary.PlayerKills + "  (SCAVS: " + summary.ScavKills + " / MUTANTS: " + summary.MutantKills + ")";
            _hvtBadge.SetActive(summary.HvtDefeated);
            _hvtText.text = "HVT DEFEATED: " + (string.IsNullOrEmpty(summary.HvtName) ? "UNIDENTIFIED" : summary.HvtName.ToUpperInvariant());
            FillContracts(summary.ContractUpdates);
            _next.text = string.IsNullOrEmpty(summary.NextMerchantName) ? string.Empty : "NEXT VISITOR: " + summary.NextMerchantName.ToUpperInvariant();

            var badges = new List<string>();
            if (summary.ReachedNightfall)
                badges.Add("[NIGHTFALL REACHED]");
            if (summary.LootedLastTransmission)
                badges.Add("[LAST TRANSMISSION RECOVERED]");
            if (summary.VaultsUnlocked > 0)
                badges.Add("[VAULTS UNLOCKED: " + summary.VaultsUnlocked + "]");
            _badges.text = string.Join("  ", badges.ToArray());

            string heading = extracted ? "RECOVERED MATERIEL" : refunded ? "KIT RETURNED TO STORES" : "MATERIEL WRITTEN OFF";
            var secured = summary.SecuredItems;
            bool anySecured = secured != null && secured.Count > 0;
            SovietUiStyle.Clear(_items);
            _listHeading.text = heading;
            if (anySecured)
            {
                // First, because after a death this is all that is left.
                _listHeading.text = "SECURED IN POUCH (" + (summary.SecuredItemCount > 0 ? summary.SecuredItemCount : secured.Count) + ")";
                FillItems(secured);
                AddHeading(heading);
            }
            FillItems(kept ? summary.RecoveredItems : summary.LostItems);

            string totals = extracted ? "ESTIMATED HAUL: " + summary.EstimatedHaulValue + " CR"
                : refunded ? "NO LOSSES CHARGED"
                : "KIT LOST: " + summary.LostKitValue + " CR";
            totals += "     STANDING: " + SovietUiStyle.Signed(summary.StandingDelta);
            if (summary.ReclaimedIssuedCount > 0)
                totals += "\nISSUED ITEMS RECLAIMED: " + summary.ReclaimedIssuedCount;
            if (!string.IsNullOrEmpty(summary.Notes))
                totals += "\n" + summary.Notes;
            _totals.text = totals;
            FillEssence(summary.RawEssenceEarned, 646f, 100f);

            // An unsaved report is provisional and does not know the heat yet.
            _heat.text = retryRequired ? string.Empty
                : (summary.HeatDelta < 0 ? string.Empty : "+") + summary.HeatDelta + " HEAT \u2192 " + summary.HeatAfter + "/" + SiegeText.MaxHeat
                    + (summary.SiegeTriggered ? "   SIEGE TRIGGERED \u2014 RETURN TO FORTIFY" : string.Empty);
            _heat.color = summary.SiegeTriggered ? SovietUiStyle.BloodBright : SiegeText.HeatColor(summary.HeatAfter);
            FillFooter(retryRequired, errorMessage);

            // Only a raid whose backup checkpoint failed can still be given up from here.
            bool canAbandon = retryRequired && (PluginServices.Coordinator as RaidCoordinator)?.ActivationMirrorPending == true;
            _abandon.gameObject.SetActive(canAbandon);
            _abandon.interactable = true;
            PlaceButton(_action, canAbandon ? -ButtonOffset : 0f);
        }

        /// <summary>The same card for a siege; whatever only a raid has is blanked.</summary>
        internal void ShowSiege(SiegeSummaryReport summary, bool retryRequired, string errorMessage)
        {
            summary = summary ?? new SiegeSummaryReport();
            Open(true, retryRequired);

            bool victory = summary.Outcome == SiegeOutcomeKind.Victory;
            bool refunded = summary.Outcome == SiegeOutcomeKind.Refunded;
            SovietUiStyle.SetStamp(_stamp, SiegeText.Outcome(summary.Outcome),
                victory ? SovietUiStyle.MossBright : refunded ? SovietUiStyle.Ember : SovietUiStyle.BloodBright);
            _facts.text = "ASSAULT: " + SiegeText.Kind(summary.Kind) + "\nTHREAT: TIER " + summary.ThreatTier
                + "\nSURVIVED: " + SovietUiStyle.Clock(summary.SurvivalSeconds) + "\nFUEL BURNED: " + summary.FuelConsumed;
            _combat.text = "HOSTILES SLAIN: " + summary.EnemiesDefeated;
            _hvtBadge.SetActive(false);
            _badges.text = string.Empty;
            _next.text = string.Empty;
            FillContracts(null);

            SovietUiStyle.Clear(_items);
            _listHeading.text = string.Empty;
            if (victory)
                AddSection("SPOILS OF THE SIEGE", summary.RewardItems);
            AddSection("LOST IN THE SIEGE", summary.LostItems);
            if (!victory)
                AddSection("SPOILS OF THE SIEGE", summary.RewardItems);
            AddSection(refunded ? "KIT RETURNED TO STORES" : "KIT RECOVERED", summary.RecoveredItems);
            if (_listHeading.text.Length == 0)
            {
                _listHeading.text = "MATERIEL";
                FillItems(null);
            }

            _credits.text = "CREDITS: " + SovietUiStyle.Signed(summary.CreditsDelta) + " CR";
            _credits.color = summary.CreditsDelta > 0 ? SovietUiStyle.MossBright : summary.CreditsDelta < 0 ? SovietUiStyle.BloodBright : SovietUiStyle.Bone;
            string totals = "STANDING: " + SovietUiStyle.Signed(summary.StandingDelta);
            if (summary.LostKitValue > 0)
                totals += "     KIT LOST: " + summary.LostKitValue + " CR";
            if (summary.ReclaimedIssuedCount > 0)
                totals += "\nISSUED ITEMS RECLAIMED: " + summary.ReclaimedIssuedCount;
            if (!string.IsNullOrEmpty(summary.Notes))
                totals += "\n" + summary.Notes;
            _totals.text = totals;
            FillEssence(summary.RawEssenceEarned, 676f, 70f);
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
            _title.text = siege ? "SIEGE REPORT" : "FIELD REPORT";
            _credits.gameObject.SetActive(siege);
            _items.anchoredPosition = Vector2.zero;
            _root.SetActive(true);
        }

        /// <summary>The badge takes the right end of the totals block.</summary>
        private void FillEssence(int earned, float totalsTop, float totalsHeight)
        {
            bool harvested = earned > 0;
            _essenceBadge.SetActive(harvested);
            _essenceText.text = "+" + earned + " RAW ESSENCE";
            SovietUiStyle.TopLeft(_totals.rectTransform, 40f, totalsTop, harvested ? 700f : 1020f, totalsHeight);
        }

        /// <summary>Skips an empty section. The first one uses the fixed heading above the list.</summary>
        private void AddSection(string heading, List<SummaryItemLine> lines)
        {
            if (lines == null || lines.Count == 0)
                return;
            if (_listHeading.text.Length == 0)
                _listHeading.text = heading;
            else
                AddHeading(heading);
            FillItems(lines);
        }

        private void FillFooter(bool retryRequired, string errorMessage)
        {
            bool hasError = retryRequired || !string.IsNullOrEmpty(errorMessage);
            _errorBanner.SetActive(hasError);
            _error.text = string.IsNullOrEmpty(errorMessage)
                ? "THIS REPORT IS NOT SAVED YET. RETRY BEFORE LEAVING."
                : errorMessage;

            SovietUiStyle.SetButtonLabel(_action, retryRequired ? "[RETRY SAVE]" : "[RETURN TO HIDEOUT]");
            SovietUiStyle.SetButtonFill(_action, retryRequired ? SovietUiStyle.Blood : SovietUiStyle.Moss);
            SovietUiStyle.SetButtonLabel(_abandon, _siege ? "[ABANDON SIEGE]" : "[ABANDON RAID]");
            _action.interactable = true;
        }

        private static void PlaceButton(UButton button, float x)
        {
            SovietUiStyle.Anchor((RectTransform)button.transform, new Vector2(0.5f, 0f), new Vector2(x, 34f), new Vector2(440f, 58f));
        }

        internal void Hide()
        {
            _root.SetActive(false);
        }

        internal void Tick()
        {
            // Double clicks are ignored, but a request that silently went nowhere stays repeatable.
            if (!IsVisible)
                return;
            bool ready = Time.unscaledTime - _clickedAt > 2f;
            _action.interactable = ready;
            _abandon.interactable = ready;
        }

        private static string MethodText(RaidSummaryReport summary)
        {
            // The kind is free text in the save; anything that is not the shortcut is a field radio.
            string kind = string.IsNullOrEmpty(summary.ExtractionKind) ? summary.ExtractionPointName : summary.ExtractionKind;
            bool shortcut = kind != null
                && (kind.IndexOf("shortcut", StringComparison.OrdinalIgnoreCase) >= 0 || kind.IndexOf("flare", StringComparison.OrdinalIgnoreCase) >= 0);
            return shortcut ? "VIA FLARE SHORTCUT" : "VIA RADIO";
        }

        /// <summary>Writes the contract lines and gives the item list whatever height they leave.</summary>
        private void FillContracts(List<string> updates)
        {
            var lines = new List<string>();
            if (updates != null)
            {
                foreach (var update in updates)
                {
                    if (!string.IsNullOrEmpty(update))
                        lines.Add("CONTRACT — " + update);
                }
            }
            if (lines.Count > MaxContractLines)
            {
                int hidden = lines.Count - (MaxContractLines - 1);
                lines.RemoveRange(MaxContractLines - 1, hidden);
                lines.Add("+" + hidden + " MORE CONTRACT UPDATES");
            }
            _contracts.text = string.Join("\n", lines.ToArray());

            float height = lines.Count * ContractLineHeight;
            float top = ListTop + (lines.Count > 0 ? height + 8f : 0f);
            SovietUiStyle.TopLeft(_contracts.rectTransform, 40f, ListTop, 1020f, height + 4f);
            SovietUiStyle.TopLeft(_listHeading.rectTransform, 40f, top, 1020f, 26f);
            // The list root is the content's grandparent (root / viewport / content).
            SovietUiStyle.TopLeft((RectTransform)_items.parent.parent, 40f, top + 32f, 1020f, ListBottom - top - 32f);
        }

        private void FillItems(List<SummaryItemLine> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                AddLine("— NONE —", string.Empty);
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
                    name += "  [FOUND]";
                AddLine(name, line.Origin == ItemOrigin.IssuedRecovery ? "ISSUED" : line.EstimatedValue + " CR");
            }
        }

        private void AddHeading(string text)
        {
            var row = SovietUiStyle.CreateRow(_items, 40f, Color.clear);
            var label = SovietUiStyle.CreateHeading("Heading", row, text, 20, SovietUiStyle.Ember, TextAnchor.LowerLeft);
            SovietUiStyle.Stretch(label.rectTransform, 4f, 0f, 4f, 4f);
        }

        private void AddLine(string left, string right)
        {
            var row = SovietUiStyle.CreateRow(_items, 32f, SovietUiStyle.RowTint);
            var name = SovietUiStyle.CreateText("Name", row, left, 18, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Normal);
            SovietUiStyle.FitText(name, 12);
            SovietUiStyle.Stretch(name.rectTransform, 10f, 0f, 150f, 0f);
            var value = SovietUiStyle.CreateText("Value", row, right, 18, SovietUiStyle.Bone, TextAnchor.MiddleRight, FontStyle.Bold);
            SovietUiStyle.Anchor(value.rectTransform, new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(140f, 32f));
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
