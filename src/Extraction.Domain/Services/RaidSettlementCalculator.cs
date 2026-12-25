using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class RaidSettlementCalculator
    {
        /// <summary>
        /// Settles the active run and returns the updated copy of the profile. A run already in the history is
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
                return profile.Clone();
            }

            var run = profile.ActiveRun;
            if (run == null || !string.Equals(run.RunId, runId, StringComparison.Ordinal))
                throw new InvalidRunTransitionException($"Run '{runId}' is not the active run.");
            if (run.CapturedOutcome == RunOutcomeKind.None)
                throw new InvalidRunTransitionException($"Run '{runId}' has no captured outcome.");

            var updated = profile.Clone();
            updated.ActiveRun = null;
            report = new RaidSummaryReport
            {
                RunId = run.RunId,
                SectorDisplayName = SectorName(run.SectorId, catalog),
                Outcome = run.CapturedOutcome,
                SurvivalSeconds = run.SurvivalSeconds,
                ReachedNightfall = run.ReachedNightfall,
                LootedLastTransmission = run.LootedLastTransmission,
                ExtractionPointName = run.ExtractionPointName ?? string.Empty,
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
                    var backpackCapacity = Math.Max(updated.HomeInventory.PlayerInventory.Capacity, run.DeployedLoadout?.PlayerInventory?.Capacity ?? 0);
                    var hotbarCapacity = Math.Max(updated.HomeInventory.Hotbar.Capacity, run.DeployedLoadout?.Hotbar?.Capacity ?? 0);
                    updated.HomeInventory = InventoryOperations.RestoreLoadout(updated.HomeInventory, survivors);
                    InventoryOperations.MoveOverflowToStash(updated.HomeInventory, backpackCapacity, hotbarCapacity);
                    updated.TotalExtractions++;
                    standing = catalog.Trader.StandingPerExtraction
                        + (run.LootedLastTransmission ? catalog.Trader.StandingBonusLastTransmission : 0)
                        + (run.ReachedNightfall ? catalog.Trader.StandingBonusNightExtraction : 0);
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
                    updated.HomeInventory = InventoryOperations.RestoreLoadout(updated.HomeInventory, run.DeployedLoadout);
                    break;

                default:
                    throw new InvalidRunTransitionException($"Unknown outcome {run.CapturedOutcome}.");
            }

            // Issued items left in the stash are not touched, and keep their kit active so it cannot be claimed twice.
            if (run.CapturedOutcome != RunOutcomeKind.Refunded)
            {
                updated.ActiveRecoveryKitId = InventoryOperations.EnumerateItems(updated.HomeInventory)
                    .FirstOrDefault(InventoryOperations.IsIssued)?.IssuedKitId ?? string.Empty;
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
                ReachedNightfall = run.ReachedNightfall,
                LootedLastTransmission = run.LootedLastTransmission,
                ExtractionPointName = run.ExtractionPointName ?? string.Empty,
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
                EstimatedHaulValue = record.EstimatedHaulValue,
                LostKitValue = record.LostKitValue,
                StandingDelta = record.StandingDelta
            };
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
