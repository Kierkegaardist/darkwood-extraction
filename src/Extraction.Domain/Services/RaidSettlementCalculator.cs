using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class RaidSettlementCalculator
    {
        private const int StandingBonusHvt = 1;

        /// <summary>
        /// Settles the active run and returns the updated copy of the profile: inventory, contracts, standing,
        /// merchant rotation and history all change together or not at all. A run already in the history is
        /// returned unchanged together with its recorded summary, so calling this twice is harmless.
        /// </summary>
        public static CampaignProfile Settle(CampaignProfile profile, string runId, ContentCatalog catalog, out RaidSummaryReport report)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var record = FindRecord(profile, runId);
            if (record != null)
            {
                report = ReportFromRecord(record, catalog);
                // Only the latest run still says who is visiting now.
                if (record.Outcome != RunOutcomeKind.Refunded && ReferenceEquals(record, profile.CompletedRuns[profile.CompletedRuns.Count - 1]))
                    report.NextMerchantName = MerchantName(profile.MerchantState?.ActiveMerchantId, catalog);
                return profile.Clone();
            }

            var run = profile.ActiveRun;
            if (run == null || !string.Equals(run.RunId, runId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Run '{runId}' is not the active run.");
            if (run.CapturedOutcome == RunOutcomeKind.None)
                throw new InvalidRunTransitionException($"Run '{runId}' has no captured outcome.");

            var updated = profile.Clone();
            updated.ActiveRun = null;
            var facts = ResolveFacts(run);
            report = new RaidSummaryReport
            {
                RunId = run.RunId,
                SectorDisplayName = SectorName(run.SectorId, catalog),
                Outcome = run.CapturedOutcome,
                SurvivalSeconds = run.SurvivalSeconds,
                ReachedNightfall = facts.NightfallReached,
                LootedLastTransmission = facts.LastTransmissionIntercepted,
                ExtractionPointName = run.ExtractionPointName ?? string.Empty,
                ExtractionKind = facts.ExtractionKind,
                PlayerKills = facts.PlayerAttributedKills,
                ScavKills = facts.ScavKills,
                MutantKills = facts.MutantKills,
                HvtDefeated = facts.HvtDefeated,
                HvtName = facts.HvtName,
                Notes = run.FailureReason ?? string.Empty
            };

            var standing = 0;
            switch (run.CapturedOutcome)
            {
                case RunOutcomeKind.Extracted:
                    var survivors = RecoveryKitPolicy.ReclaimIssuedItems(run.CapturedInventory, out var reclaimed);
                    report.ReclaimedIssuedCount = reclaimed;
                    report.RecoveredItems = Lines(InventoryOperations.EnumerateItems(survivors), catalog);
                    report.EstimatedHaulValue = report.RecoveredItems.Sum(l => l.EstimatedValue);
                    foreach (var item in InventoryOperations.EnumerateItems(survivors))
                    {
                        // Once home, raid loot is ordinary property and may stack with bought items.
                        if (item.Origin == ItemOrigin.FoundInRaid)
                            item.Origin = ItemOrigin.Standard;
                    }
                    BringHome(updated, survivors, catalog);
                    updated.TotalExtractions++;
                    standing = catalog.Trader.StandingPerExtraction
                        + (facts.LastTransmissionIntercepted ? catalog.Trader.StandingBonusLastTransmission : 0)
                        + (facts.NightfallReached ? catalog.Trader.StandingBonusNightExtraction : 0)
                        + (facts.HvtDefeated ? StandingBonusHvt : 0);
                    break;

                case RunOutcomeKind.KilledInAction:
                case RunOutcomeKind.Abandoned:
                    var lost = RecoveryKitPolicy.ReclaimIssuedItems(run.DeployedLoadout, out var reclaimedLost);
                    report.ReclaimedIssuedCount = reclaimedLost;
                    report.LostItems = Lines(InventoryOperations.EnumerateItems(lost), catalog);
                    report.LostKitValue = report.LostItems.Sum(l => l.EstimatedValue);
                    if (run.CapturedOutcome == RunOutcomeKind.KilledInAction)
                    {
                        updated.TotalDeaths++;
                    }
                    else
                    {
                        updated.TotalAbandons++;
                        standing = -(int)Math.Round(Math.Abs(catalog.Balance.AbandonStandingPenalty));
                    }
                    break;

                case RunOutcomeKind.Refunded:
                    BringHome(updated, run.DeployedLoadout, catalog);
                    break;

                default:
                    throw new InvalidRunTransitionException($"Unknown outcome {run.CapturedOutcome}.");
            }

            // A refunded run never happened: no contract progress, and the same merchant stays.
            if (run.CapturedOutcome != RunOutcomeKind.Refunded)
            {
                // Issued items left at home are not touched, and keep their kit active so it cannot be claimed twice.
                updated.ActiveRecoveryKitId = InventoryOperations.EnumerateItems(updated.HomeInventory)
                    .Concat(updated.OverflowItems)
                    .FirstOrDefault(InventoryOperations.IsIssued)?.IssuedKitId ?? string.Empty;
                AdvanceContracts(updated, facts, run.CapturedOutcome, catalog, report.ContractUpdates);
                // Abandoning must not double as a free way to swap the merchant.
                if (run.CapturedOutcome != RunOutcomeKind.Abandoned)
                    AdvanceMerchant(updated.MerchantState, catalog);
                report.NextMerchantName = MerchantName(updated.MerchantState.ActiveMerchantId, catalog);
            }

            updated.Standing = Math.Max(0, profile.Standing + standing);
            report.StandingDelta = updated.Standing - profile.Standing;

            updated.CompletedRuns.Add(new CompletedRunRecord
            {
                RunId = run.RunId,
                SectorId = run.SectorId,
                Outcome = run.CapturedOutcome,
                SurvivalSeconds = run.SurvivalSeconds,
                EstimatedHaulValue = report.EstimatedHaulValue,
                LostKitValue = report.LostKitValue,
                StandingDelta = report.StandingDelta,
                RecoveredItemCount = report.RecoveredItems.Sum(l => l.Amount),
                LostItemCount = report.LostItems.Sum(l => l.Amount),
                ReachedNightfall = report.ReachedNightfall,
                LootedLastTransmission = report.LootedLastTransmission,
                ExtractionPointName = report.ExtractionPointName,
                ExtractionKind = report.ExtractionKind,
                PlayerKills = report.PlayerKills,
                ScavKills = report.ScavKills,
                MutantKills = report.MutantKills,
                HvtDefeated = report.HvtDefeated,
                HvtName = report.HvtName,
                CompletedUtc = DateTime.UtcNow
            });
            // At least the latest run must stay: it is what makes a repeated settlement recognisable.
            var excess = updated.CompletedRuns.Count - Math.Max(1, catalog.Balance.MaxCompletedRunHistory);
            if (excess > 0)
                updated.CompletedRuns.RemoveRange(0, excess);
            return updated;
        }

        public static CompletedRunRecord FindRecord(CampaignProfile profile, string runId)
        {
            return string.IsNullOrEmpty(runId)
                ? null
                : profile?.CompletedRuns?.LastOrDefault(r => string.Equals(r?.RunId, runId, StringComparison.Ordinal));
        }

        /// <summary>Rebuilds a summary from history. Item lines are not kept there, only totals.</summary>
        public static RaidSummaryReport ReportFromRecord(CompletedRunRecord record, ContentCatalog catalog)
        {
            return new RaidSummaryReport
            {
                RunId = record.RunId,
                SectorDisplayName = SectorName(record.SectorId, catalog),
                Outcome = record.Outcome,
                SurvivalSeconds = record.SurvivalSeconds,
                ReachedNightfall = record.ReachedNightfall,
                LootedLastTransmission = record.LootedLastTransmission,
                ExtractionPointName = record.ExtractionPointName,
                ExtractionKind = record.ExtractionKind ?? string.Empty,
                PlayerKills = record.PlayerKills,
                ScavKills = record.ScavKills,
                MutantKills = record.MutantKills,
                HvtDefeated = record.HvtDefeated,
                HvtName = record.HvtName ?? string.Empty,
                EstimatedHaulValue = record.EstimatedHaulValue,
                LostKitValue = record.LostKitValue,
                StandingDelta = record.StandingDelta
            };
        }

        /// <summary>The captured facts, completed from the ledger for runs that were captured without them.</summary>
        private static CapturedRaidFacts ResolveFacts(ActiveRunLedger run)
        {
            var facts = run.CapturedFacts?.Clone() ?? new CapturedRaidFacts();
            if (string.IsNullOrEmpty(facts.SectorId))
                facts.SectorId = run.SectorId ?? string.Empty;
            facts.NightfallReached |= run.ReachedNightfall;
            facts.LastTransmissionIntercepted |= run.LootedLastTransmission;
            return facts;
        }

        /// <summary>
        /// Puts a loadout back on the player within the capacities the campaign is entitled to. What does not fit
        /// goes to a free backpack slot, then to the stash, then to the overflow list. Growing the stash instead
        /// would hand out the extra slot for good.
        /// </summary>
        private static void BringHome(CampaignProfile profile, LoadoutSnapshot loadout, ContentCatalog catalog)
        {
            var plan = CapacityPlanResolver.Resolve(profile, catalog);
            var home = InventoryOperations.RestoreLoadout(profile.HomeInventory, loadout);
            home.PlayerInventory.Capacity = Math.Max(home.PlayerInventory.Capacity, plan.BackpackSlots);
            home.Hotbar.Capacity = Math.Max(home.Hotbar.Capacity, plan.HotbarSlots);
            home.Stash.Capacity = Math.Max(home.Stash.Capacity, plan.StashSlots);
            InventoryOperations.MoveOverflowToStash(home, plan.BackpackSlots, plan.HotbarSlots);

            profile.OverflowItems.AddRange(home.Stash.Slots.Where(s => s.Index >= plan.StashSlots).Select(s => s.Item));
            home.Stash.Slots.RemoveAll(s => s.Index >= plan.StashSlots);
            home.Stash.Capacity = plan.StashSlots;
            profile.HomeInventory = home;
        }

        private static void AdvanceContracts(CampaignProfile profile, CapturedRaidFacts facts, RunOutcomeKind outcome, ContentCatalog catalog, List<string> updates)
        {
            foreach (var entry in profile.Contracts.ActiveContracts)
            {
                var definition = catalog.FindContract(entry.ContractId);
                if (definition == null || entry.Completed || entry.Claimed)
                    continue;
                var gain = ContractGain(definition, facts, outcome == RunOutcomeKind.Extracted);
                if (gain <= 0)
                    continue;

                var target = Math.Max(1, entry.Target > 0 ? entry.Target : definition.TargetCount);
                entry.Target = target;
                entry.Progress = (int)Math.Min(target, (long)Math.Max(0, entry.Progress) + gain);
                entry.Completed = entry.Progress >= target;
                updates.Add($"{definition.Title}: {entry.Progress}/{target}" + (entry.Completed ? " - COMPLETE" : string.Empty));
            }
        }

        private static int ContractGain(ContractDefinition definition, CapturedRaidFacts facts, bool extracted)
        {
            switch (definition.Kind)
            {
                case ContractObjectiveKind.ExtractSector:
                    return extracted && (string.IsNullOrEmpty(definition.SectorId)
                        || string.Equals(definition.SectorId, facts.SectorId, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
                case ContractObjectiveKind.ExtractNightfall:
                    return extracted && facts.NightfallReached ? 1 : 0;
            }

            // Deeds done during the raid count after a failed raid only if the contract says so.
            if (!extracted && !definition.PersistProgressOnDeath)
                return 0;
            switch (definition.Kind)
            {
                case ContractObjectiveKind.EliminateAny: return facts.PlayerAttributedKills;
                case ContractObjectiveKind.EliminateScavs: return facts.ScavKills;
                case ContractObjectiveKind.EliminateMutants: return facts.MutantKills;
                case ContractObjectiveKind.EliminateHvt: return facts.HvtDefeated ? 1 : 0;
                case ContractObjectiveKind.LootLastTransmission: return facts.LastTransmissionIntercepted ? 1 : 0;
                default: return 0; // deliveries are turned in at the hideout
            }
        }

        private static void AdvanceMerchant(MerchantState state, ContentCatalog catalog)
        {
            state.CalledMerchantId = string.Empty;
            state.VisitSequence++;
            var order = catalog.Merchants?.RotationOrder;
            if (order == null || order.Count == 0)
                return;
            // The stored index may be out of range if the rotation got shorter since.
            state.RotationIndex = (Math.Max(0, state.RotationIndex) % order.Count + 1) % order.Count;
            state.ActiveMerchantId = order[state.RotationIndex];
        }

        private static string MerchantName(string merchantId, ContentCatalog catalog)
        {
            var name = catalog?.FindMerchant(merchantId)?.DisplayName;
            return string.IsNullOrEmpty(name) ? merchantId ?? string.Empty : name;
        }

        private static List<SummaryItemLine> Lines(IEnumerable<SerializedItem> items, ContentCatalog catalog)
        {
            return items.Select(item => new SummaryItemLine
            {
                TypeId = item.TypeId,
                DisplayName = catalog.FindItem(item.TypeId)?.DisplayName ?? item.TypeId,
                Amount = item.Amount,
                Ammo = item.Ammo,
                Durability = item.Durability,
                EstimatedValue = EconomyCalculator.GetStackSellValue(item, catalog),
                Origin = item.Origin
            }).ToList();
        }

        private static string SectorName(string sectorId, ContentCatalog catalog)
        {
            return catalog?.FindRaid(sectorId)?.DisplayName ?? sectorId ?? string.Empty;
        }
    }
}
