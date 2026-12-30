using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>The page after every raid and siege: how it went on the left, what it brought or cost on the right.</summary>
    internal sealed class RaidDebriefPanel : PaperPanel
    {
        private const float ClickLock = 2f;
        private const float Left = 1040f;
        private const float Right = 1504f;
        private const string ContinueName = "Continue";

        private struct Entry
        {
            internal string Label;
            internal string Text;
            internal bool IsBad;
        }

        private struct Section
        {
            internal List<SummaryItemLine> Items;
            internal bool IsLost;
            /// <summary>In front of the amount, for items that share the page with others.</summary>
            internal string Mark;
        }

        private string _outcome = string.Empty;
        private bool _isGood;
        private bool _isDead;
        private string _place = string.Empty;
        private string _survived = string.Empty;
        private List<string> _icons = new List<string>();
        private string _listTitle = string.Empty;
        private bool _isListBad;
        private readonly List<Entry> _stats = new List<Entry>();
        private readonly List<Entry> _totals = new List<Entry>();
        private readonly List<Entry> _report = new List<Entry>();
        private const int LongList = 3;
        private readonly List<Section> _sections = new List<Section>();
        private List<SquadReportLine> _team = new List<SquadReportLine>();
        private bool _retry;
        private bool _canAbandon;
        private bool _siege;
        private int _tab;
        private float _clickedAt = -100f;

        internal RaidDebriefPanel(Transform parent)
            : base(parent, "Debrief", null)
        {
        }

        protected override string FirstName
        {
            get { return ContinueName; }
        }

        internal void Show(RaidSummaryReport summary, bool retryRequired, string errorMessage)
        {
            summary = summary ?? new RaidSummaryReport();
            Begin(false, retryRequired);
            bool extracted = summary.Outcome == RunOutcomeKind.Extracted, refunded = summary.Outcome == RunOutcomeKind.Refunded;
            _outcome = OutcomeText(summary.Outcome);
            _isGood = extracted;
            _isDead = !extracted && !refunded;
            _place = summary.SectorDisplayName;
            _survived = SovietUiStyle.Clock(summary.SurvivalSeconds);
            RaidDefinition raid = FindRaid(summary.SectorDisplayName);
            _icons = (raid?.Territory ?? new List<RaidAreaConfig>()).Take(3).Select(area => area.LandmarkId).ToList();

            _stats.Add(new Entry { Label = "KILLS", Text = summary.PlayerKills.ToString() });
            _stats.Add(new Entry { Label = "SCAVS", Text = summary.ScavKills.ToString() });
            _stats.Add(new Entry { Label = "MUTANTS", Text = summary.MutantKills.ToString() });
            _stats.Add(new Entry { Label = "VAULTS", Text = summary.VaultsUnlocked.ToString() });
            if (!retryRequired)
            {
                _stats.Add(new Entry { Label = summary.SiegeTriggered ? "HEAT / ATTACK INCOMING" : "HEAT", IsBad = summary.SiegeTriggered,
                    Text = (summary.HeatDelta != 0 ? SovietUiStyle.Signed(summary.HeatDelta) + "   " : string.Empty) + summary.HeatAfter + " / " + SiegeText.MaxHeat });
            }

            if (summary.HvtDefeated)
                _stats.Add(new Entry { Label = "BOSS", Text = string.IsNullOrEmpty(summary.HvtName) ? "KILLED" : summary.HvtName });

            _listTitle = extracted ? "RECOVERED" : refunded ? "RETURNED" : "LOST";
            _isListBad = _isDead;
            _sections.Add(new Section { Items = extracted || refunded ? summary.RecoveredItems : summary.LostItems, IsLost = _isDead });
            _sections.Add(new Section { Items = summary.SecuredItems, Mark = "CASE" });

            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            if (summary.RawEssenceEarned > 0)
                _totals.Add(new Entry { Label = "ESSENCE", Text = "+" + summary.RawEssenceEarned });
            else if (extracted)
                _totals.Add(new Entry { Label = "HAUL VALUE", Text = summary.EstimatedHaulValue + " CR" });
            else
                _totals.Add(new Entry { Label = "SECURE CASE", Text = SecureCaseSlots.UsedSlots(profile?.SecurePouch) + " / " + SecureCaseSlots.PlannedCapacity(profile) });
            AddCredits(profile, summary.CreditsDelta + summary.TradeCredits);

            if (extracted)
                Report("EXIT", (string.IsNullOrEmpty(summary.ExtractionPointName) ? string.Empty : summary.ExtractionPointName + " / ") + MethodText(summary));
            Report(extracted ? "HAUL VALUE" : refunded ? "LOSSES" : "LOST VALUE", extracted ? summary.EstimatedHaulValue + " CR" : refunded ? "NONE" : summary.LostKitValue + " CR", _isDead);
            if (ConditionText.IsSpecial(summary.ConditionDisplayName))
                Report("CONDITION", summary.ConditionDisplayName);
            // CreditsDelta already includes the bounties.
            if (summary.CreditsDelta - summary.FactionBountyCredits > 0)
                Report("BONUS", "+" + (summary.CreditsDelta - summary.FactionBountyCredits) + " CR");
            if (summary.FactionBountyCredits > 0)
                Report("BOUNTY", "+" + summary.FactionBountyCredits + " CR");
            if (summary.TradeCredits != 0)
                Report("TRADE", SovietUiStyle.Signed(summary.TradeCredits) + " CR");
            if (summary.IsVisit)
                Report("VISIT", "NO TIME PASSED");
            if (summary.ReachedNightfall)
                Report("NIGHTFALL", "REACHED");
            if (summary.LootedLastTransmission)
                Report("RADIO CACHE", "RECOVERED");
            Report("RENOWN", SovietUiStyle.Signed(summary.StandingDelta));
            Report("REP", FormatFactionDeltas(summary.FactionStandingDeltas));
            ReportAll("QUEST", summary.QuestUpdates);
            ReportAll("CONTRACT", summary.ContractUpdates);
            ReportAll("WAR", summary.WarUpdates);
            ReportAll("MEN", summary.PeopleUpdates);
            if (!string.IsNullOrEmpty(summary.EntryKeyConsumedName))
                Report("ENTRY KEY", summary.EntryKeyConsumedName + (summary.EntryKeyRefunded ? " REFUNDED" : " USED"));
            if (summary.InsuranceFeePaid > 0 || !string.IsNullOrEmpty(summary.InsuranceStatus))
                Report("INSURANCE", InsuranceText(summary));
            if (summary.ReclaimedIssuedCount > 0)
                Report("ISSUED", summary.ReclaimedIssuedCount + " RECLAIMED");
            Report("NEXT VISIT", summary.NextMerchantName);
            Report("NOTE", summary.Notes);
            _team = summary.Squad ?? new List<SquadReportLine>();
            _canAbandon = retryRequired && (PluginServices.Coordinator as RaidCoordinator)?.ActivationMirrorPending == true;
            Finish(errorMessage);
        }

        /// <summary>Draws the page once unseen, so that the first real one does not have to wait for its pictures.</summary>
        internal void Rehearse(RaidSummaryReport summary)
        {
            if (IsVisible)
                return;
            Show(summary, false, string.Empty);
            _tab = 1;
            Redraw();
            Close();
        }

        internal void ShowSiege(SiegeSummaryReport summary, bool retryRequired, string errorMessage)
        {
            summary = summary ?? new SiegeSummaryReport();
            Begin(true, retryRequired);
            bool victory = summary.Outcome == SiegeOutcomeKind.Victory, refunded = summary.Outcome == SiegeOutcomeKind.Refunded;
            _outcome = victory ? "DEFENDED" : refunded ? "REFUNDED" : summary.Outcome == SiegeOutcomeKind.Defeat ? "OVERRUN" : "UNRESOLVED";
            _isGood = victory;
            _isDead = summary.Outcome == SiegeOutcomeKind.Defeat;
            _place = "HIDEOUT";
            _survived = SovietUiStyle.Clock(summary.SurvivalSeconds);
            _icons = new List<string> { "big_hideout_03" };

            _stats.Add(new Entry { Label = "KILLS", Text = summary.EnemiesDefeated.ToString() });
            _stats.Add(new Entry { Label = "TIER", Text = summary.ThreatTier.ToString() });
            _stats.Add(new Entry { Label = "FUEL BURNED", Text = summary.FuelConsumed.ToString() });
            if (!retryRequired)
                _stats.Add(new Entry { Label = "HEAT", Text = summary.HeatAfter + " / " + SiegeText.MaxHeat });

            bool anyReward = summary.RewardItems != null && summary.RewardItems.Count > 0, anyLost = summary.LostItems != null && summary.LostItems.Count > 0;
            Section rewards = new Section { Items = summary.RewardItems, Mark = "NEW" }, lost = new Section { Items = summary.LostItems, IsLost = true };
            _isListBad = !victory && anyLost;
            _listTitle = _isListBad ? "LOST" : anyReward ? "REWARDS" : refunded ? "RETURNED" : "ITEMS";
            _sections.Add(_isListBad ? lost : rewards);
            _sections.Add(_isListBad ? rewards : lost);
            _sections.Add(new Section { Items = summary.RecoveredItems, Mark = "KEPT" });

            if (summary.RawEssenceEarned > 0)
                _totals.Add(new Entry { Label = "ESSENCE", Text = "+" + summary.RawEssenceEarned });
            else
                _totals.Add(new Entry { Label = "LOST VALUE", Text = summary.LostKitValue + " CR", IsBad = summary.LostKitValue > 0 });
            AddCredits(PluginServices.Coordinator?.CurrentProfile, summary.CreditsDelta);

            Report("ATTACK", SiegeText.Kind(summary.Kind, summary.AttackerFactionId) + " / TIER " + summary.ThreatTier);
            Report("CREDITS", SovietUiStyle.Signed(summary.CreditsDelta) + " CR", summary.CreditsDelta < 0);
            Report("RENOWN", SovietUiStyle.Signed(summary.StandingDelta));
            if (summary.LostKitValue > 0)
                Report("LOST VALUE", summary.LostKitValue + " CR", true);
            if (summary.ReclaimedIssuedCount > 0)
                Report("ISSUED", summary.ReclaimedIssuedCount + " RECLAIMED");
            ReportAll("QUEST", summary.QuestUpdates);
            ReportAll("CONTRACT", summary.ContractUpdates);
            ReportAll("MEN", summary.PeopleUpdates);
            Report("BONUS", summary.BonusNotes);
            Report("NOTE", summary.Notes);
            _team = summary.Squad ?? new List<SquadReportLine>();
            _canAbandon = retryRequired && (PluginServices.Coordinator as RaidCoordinator)?.SiegeActivationMirrorPending == true;
            Finish(errorMessage);
        }

        internal void HideSiege()
        {
            if (_siege)
                Hide();
        }

        internal void Hide()
        {
            Close();
        }

        private void Begin(bool siege, bool retryRequired)
        {
            if (!IsVisible || _siege != siege)
                _tab = 0;
            _siege = siege;
            _retry = retryRequired;
            _clickedAt = -100f;
            _stats.Clear();
            _totals.Clear();
            _report.Clear();
            _sections.Clear();
        }

        private void Finish(string errorMessage)
        {
            Open();
            Redraw();
            SetStatus(!string.IsNullOrEmpty(errorMessage) ? errorMessage : _retry ? "NOT SAVED YET. RETRY BEFORE LEAVING." : string.Empty, false);
        }

        private void AddCredits(CampaignProfile profile, int change)
        {
            _totals.Add(new Entry { Label = "CREDITS", Text = (change != 0 ? "(" + SovietUiStyle.Signed(change) + ")  " : string.Empty) + (profile?.Credits ?? 0) + " CR" });
        }

        private void Report(string label, string text, bool isBad = false)
        {
            if (!string.IsNullOrEmpty(text))
                _report.Add(new Entry { Label = label, Text = text, IsBad = isBad });
        }

        private void ReportAll(string label, List<string> lines)
        {
            foreach (string line in lines ?? new List<string>())
                Report(label, line);
        }

        private static RaidDefinition FindRaid(string displayName)
        {
            ContentCatalog catalog = PluginServices.Catalog;
            return catalog == null ? null : (catalog.Raids?.Raids ?? new List<RaidDefinition>()).Concat(catalog.Bases?.Raids ?? new List<RaidDefinition>())
                .FirstOrDefault(raid => raid != null && string.Equals(raid.DisplayName, displayName, StringComparison.OrdinalIgnoreCase));
        }

        // ---- Pages ----

        protected override void DrawSheets()
        {
            Paper.OpenBook(Sheets, Paper.LastSpread);
        }

        protected override void Draw()
        {
            Paper.Tabs(Under, 1648f, 84f, _team.Count > 0 ? new[] { "ITEMS", "REPORT", "TEAM" } : new[] { "ITEMS", "REPORT" }, _tab, index =>
            {
                _tab = index;
                Redraw();
            });
            DrawOutcome();
            if (_tab == 0)
                DrawItems();
            else if (_tab == 1)
                DrawReport();
            else
                DrawTeam();

            if (_retry)
            {
                Paper.Verb(Body, ContinueName, 1275f, 914f, "RETRY SAVE", Paper.Title, Paper.Red, Side.Center, 420f, OnAction);
                Paper.Ring(Body, 1270f, 896f, 380f, 92f, Paper.Red);
                if (_canAbandon)
                    Paper.Verb(Body, "Abandon", 1275f, 986f, _siege ? "ABANDON SIEGE" : "ABANDON RAID", Paper.Body, Paper.Ink, Side.Center, 420f, OnAbandon);
                return;
            }

            Paper.Verb(Body, ContinueName, 1275f, 931f, "CONTINUE", Paper.Title, Paper.Red, Side.Center, 420f, OnAction);
            Paper.Ring(Body, 1270f, 911f, 329f, 108f, Paper.Red);
        }

        private void DrawOutcome()
        {
            Paper.Write(Body, 381f, 168f, _outcome, Paper.Title, _isDead ? Paper.Red : Paper.Ink, Side.Left);
            Paper.Rule(Body, 379f, 187f, 478f);
            Paper.MapIcon(Body, "gridObj_trees_3_01", 435f, 288f, 2f);
            Paper.MapIcon(Body, "gridObj_blackTrees_4_01", 774f, 247f, 2f);
            Paper.MapIcon(Body, "gridObj_trees_3_01", 802f, 369f, 2f);
            float[] across = { 599f, 476f, 620f }, down = { 269f, 392f, 388f };
            for (int i = 0; i < _icons.Count && i < across.Length; i++)
                Paper.MapIcon(Body, _icons[i], across[i], down[i], 2f);
            if (_isDead)
            {
                Paper.Stroke(Body, Paper.Red, 5f, new Vector2(746f, 318f), new Vector2(710f, 362f));
                Paper.Stroke(Body, Paper.Red, 5f, new Vector2(710f, 318f), new Vector2(746f, 362f));
                Paper.Ring(Body, 728f, 340f, 72f, 74f, Paper.Red);
            }
            else if (_isGood)
            {
                Paper.Stroke(Body, Paper.Ink, 5f, new Vector2(704f, 318f), new Vector2(742f, 342f), new Vector2(704f, 352f));
            }

            Paper.WriteFit(Body, 616f, 479f, _place, Paper.Title, Paper.Ink, Side.Center, 470f);
            Paper.Write(Body, 616f, 540f, "SURVIVED   " + _survived, Paper.Body, Paper.Grey, Side.Center);
            Paper.Rule(Body, 381f, 594f, 471f);
            for (int i = 0; i < _stats.Count; i++)
            {
                Writing value = Paper.WriteFit(Body, 846f, 658f + i * 62f, _stats[i].Text, Paper.Body, _stats[i].IsBad ? Paper.Red : Paper.Ink, Side.Right, 330f);
                Paper.WriteFit(Body, 385f, 658f + i * 62f, _stats[i].Label, Paper.Body, _stats[i].IsBad ? Paper.Red : Paper.Ink, Side.Left, 445f - value.Width);
            }
        }

        private void Head(string title, bool isBad)
        {
            Paper.Write(Body, 1042f, 166f, title, Paper.Title, isBad ? Paper.Red : Paper.Ink, Side.Left);
            Paper.Rule(Body, 1040f, 187f, 475f);
        }

        private void DrawItems()
        {
            Head(_listTitle, _isListBad);
            int count = _sections.Sum(section => section.Items?.Count(item => item != null) ?? 0);
            float pitch = count <= 4 ? 109f : 72f, y = 0f;
            RectTransform list = Roll("Items", 1030f, 204f, 486f, 458f);
            foreach (Section section in _sections)
            {
                foreach (SummaryItemLine item in section.Items ?? new List<SummaryItemLine>())
                {
                    if (item == null)
                        continue;
                    float middle = y + pitch / 2f, line = middle + 13f;
                    string name = string.IsNullOrEmpty(item.DisplayName) ? ItemText.Name(item.TypeId) : item.DisplayName;
                    Paper.Item(list, item.TypeId, 54f, middle, Mathf.Min(96f, pitch - 4f));
                    Writing amount = Paper.Write(list, 465f, line, (section.Mark != null ? section.Mark + "  " : string.Empty) + Mathf.Max(1, item.Amount), Paper.Body, Paper.Ink, Side.Right);
                    Writing word = Paper.WriteFit(list, 130f, line, name, Paper.Body, Paper.Ink, Side.Left, 312f - amount.Width);
                    if (section.IsLost)
                        Paper.Strike(list, 130f, line, word.rectTransform.sizeDelta.x, Paper.Red);
                    string detail = name.ToUpperInvariant() + ItemText.Condition(item.TypeId, item.Durability, item.Ammo) + "   "
                        + (item.Origin == ItemOrigin.IssuedRecovery ? "ISSUED" : item.EstimatedValue + " CR") + (item.Origin == ItemOrigin.FoundInRaid ? "   FOUND" : string.Empty)
                        + (section.IsLost ? "   LOST" : section.Mark == "CASE" ? "   IN THE SECURE CASE" : string.Empty);
                    Paper.Zone(list, "Item" + y, 0f, y, 480f, pitch, 130f, line + 11f, 150f, null).Entered = () =>
                    {
                        if (!_retry)
                            SetStatus(detail, true);
                    };
                    y += pitch;
                }
            }

            Paper.SetHeight(list, y);
            if (count == 0)
                Paper.Write(Body, 1042f, 266f, "NOTHING", Paper.Body, Paper.Grey, Side.Left);
            Paper.Rule(Body, 1040f, 673f, 476f);
            for (int i = 0; i < _totals.Count; i++)
            {
                Paper.Write(Body, Left, 732f + i * 62f, _totals[i].Label, Paper.Body, Paper.Ink, Side.Left);
                Paper.Write(Body, Right, 732f + i * 62f, _totals[i].Text, Paper.Body, _totals[i].IsBad ? Paper.Red : Paper.Ink, Side.Right);
            }
        }

        private void DrawReport()
        {
            Head("REPORT", false);
            RectTransform list = Roll("Report", 1030f, 204f, 486f, 624f);
            float y = 48f;
            string last = null;
            foreach (Entry entry in _report)
            {
                // A long list gets the whole width below its label, and room between its entries.
                bool isLong = _report.Count(e => e.Label == entry.Label) >= LongList;
                if (entry.Label != last)
                {
                    y += last == null ? 0f : 10f;
                    Paper.WriteFit(list, 12f, y, entry.Label, Paper.Body, Paper.Grey, Side.Left, 170f);
                    y += isLong ? 40f : 0f;
                }
                else if (isLong)
                {
                    y += 10f;
                }

                last = entry.Label;
                y = Paper.WriteLines(list, isLong ? 30f : 196f, y, entry.Text, Paper.Body, entry.IsBad ? Paper.Red : Paper.Ink, isLong ? 450f : 284f);
            }

            Paper.SetHeight(list, y);
        }

        private void DrawTeam()
        {
            Head("TEAM", false);
            RectTransform list = Roll("Team", 1030f, 204f, 486f, 624f);
            float y = 48f;
            foreach (SquadReportLine man in _team)
            {
                bool isBad = man.Status == SquadReportLine.Killed || man.Status == SquadReportLine.Hurt || man.Status == SquadReportLine.StillMissing;
                Writing status = Paper.Write(list, 474f, y, man.Status, Paper.Body, isBad ? Paper.Red : Paper.Ink, Side.Right);
                Writing name = Paper.WriteFit(list, 12f, y, man.Name, Paper.Body, Paper.Ink, Side.Left, 446f - status.Width);
                if (man.Status == SquadReportLine.Killed)
                    Paper.Strike(list, 12f, y, name.Width, Paper.Red);
                Paper.WriteFit(list, 12f, y + 36f, man.Rank + (man.Promoted ? " / PROMOTED" : string.Empty) + (man.WentDown && man.Status != SquadReportLine.Killed ? " / WENT DOWN" : string.Empty),
                    Paper.Body, Paper.Grey, Side.Left, 462f);
                Paper.WriteFit(list, 12f, y + 72f, "KILLS " + man.Kills + "   SHOTS " + man.Shots + "   FIRST AID " + man.Aid, Paper.Body, Paper.Grey, Side.Left, 462f);
                Paper.Rule(list, 10f, y + 94f, 466f);
                y += 140f;
            }

            Paper.SetHeight(list, y - 40f);
        }

        // ---- Words ----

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
                case "Refunded": return "REFUNDED (+" + summary.InsuranceFeePaid + " CR)";
                case "Expired": return "EXPIRED / KIT EXTRACTED";
                case "Forfeited": return "FORFEITED";
                default:
                    return summary.InsuranceRecoveredCount + " OF " + summary.InsuranceEligibleCount + " RECOVERED"
                        + (summary.InsuranceRecoveredCount > 0 ? " / ARRIVES AFTER NEXT RAID OR SIEGE" : string.Empty);
            }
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
            return string.Join(", ", parts.ToArray());
        }

        private static string OutcomeText(RunOutcomeKind outcome)
        {
            switch (outcome)
            {
                case RunOutcomeKind.Extracted: return "EXTRACTED";
                case RunOutcomeKind.KilledInAction: return "DEAD";
                case RunOutcomeKind.Abandoned: return "ABANDONED";
                case RunOutcomeKind.Refunded: return "REFUNDED";
                default: return "UNRESOLVED";
            }
        }

        // ---- What can be done ----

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
            if (Time.unscaledTime - _clickedAt < ClickLock)
                return;
            _clickedAt = Time.unscaledTime;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                SetStatus(ex.Message, false);
                PluginServices.Diagnostics?.LogError("[Debrief] Action failed: " + ex);
            }
        }
    }
}
