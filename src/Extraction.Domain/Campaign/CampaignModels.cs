using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Campaign
{
    public enum RunLedgerStatus
    {
        Prepared = 0,
        Active = 1,
        OutcomeCaptured = 2,
        Committed = 3
    }

    public enum RunOutcomeKind
    {
        None = 0,
        Extracted = 1,
        KilledInAction = 2,
        Abandoned = 3,
        Refunded = 4
    }

    public sealed class ActiveRunLedger
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorId { get; set; } = "silent_forest";
        public RunLedgerStatus Status { get; set; } = RunLedgerStatus.Prepared;
        public int WorldSeed { get; set; }
        public LoadoutSnapshot DeployedLoadout { get; set; } = new LoadoutSnapshot();
        public RunOutcomeKind CapturedOutcome { get; set; } = RunOutcomeKind.None;
        public LoadoutSnapshot CapturedInventory { get; set; }
        public float SurvivalSeconds { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public string FailureReason { get; set; } = string.Empty;
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        public ActiveRunLedger Clone()
        {
            return new ActiveRunLedger
            {
                RunId = RunId,
                SectorId = SectorId,
                Status = Status,
                WorldSeed = WorldSeed,
                DeployedLoadout = DeployedLoadout?.Clone() ?? new LoadoutSnapshot(),
                CapturedOutcome = CapturedOutcome,
                CapturedInventory = CapturedInventory?.Clone(),
                SurvivalSeconds = SurvivalSeconds,
                ReachedNightfall = ReachedNightfall,
                LootedLastTransmission = LootedLastTransmission,
                ExtractionPointName = ExtractionPointName,
                FailureReason = FailureReason,
                StartedUtc = StartedUtc,
                UpdatedUtc = UpdatedUtc
            };
        }
    }

    public sealed class CompletedRunRecord
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorId { get; set; } = string.Empty;
        public RunOutcomeKind Outcome { get; set; }
        public float SurvivalSeconds { get; set; }
        public int EstimatedHaulValue { get; set; }
        public int LostKitValue { get; set; }
        public int StandingDelta { get; set; }
        public int RecoveredItemCount { get; set; }
        public int LostItemCount { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public DateTime CompletedUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class RaidSummaryReport
    {
        public string RunId { get; set; } = string.Empty;
        public string SectorDisplayName { get; set; } = "SILENT FOREST";
        public RunOutcomeKind Outcome { get; set; }
        public float SurvivalSeconds { get; set; }
        public bool ReachedNightfall { get; set; }
        public bool LootedLastTransmission { get; set; }
        public string ExtractionPointName { get; set; } = string.Empty;
        public int EstimatedHaulValue { get; set; }
        public int LostKitValue { get; set; }
        public int StandingDelta { get; set; }
        public int ReclaimedIssuedCount { get; set; }
        public List<SummaryItemLine> RecoveredItems { get; set; } = new List<SummaryItemLine>();
        public List<SummaryItemLine> LostItems { get; set; } = new List<SummaryItemLine>();
        public string Notes { get; set; } = string.Empty;
    }

    public sealed class SummaryItemLine
    {
        public string TypeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int Amount { get; set; }
        public int Ammo { get; set; }
        public float Durability { get; set; }
        public int EstimatedValue { get; set; }
        public ItemOrigin Origin { get; set; }
    }

    public sealed class CampaignProfile
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public long CampaignRevision { get; set; }
        public int Credits { get; set; }
        public int Standing { get; set; }
        public HomeInventorySnapshot HomeInventory { get; set; } = new HomeInventorySnapshot();
        public ActiveRunLedger ActiveRun { get; set; }
        public List<CompletedRunRecord> CompletedRuns { get; set; } = new List<CompletedRunRecord>();
        public string ActiveRecoveryKitId { get; set; } = string.Empty;
        public int TotalExtractions { get; set; }
        public int TotalDeaths { get; set; }
        public int TotalAbandons { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        public CampaignProfile Clone()
        {
            var copy = new CampaignProfile
            {
                SchemaVersion = SchemaVersion,
                CampaignRevision = CampaignRevision,
                Credits = Credits,
                Standing = Standing,
                HomeInventory = HomeInventory?.Clone() ?? new HomeInventorySnapshot(),
                ActiveRun = ActiveRun?.Clone(),
                CompletedRuns = new List<CompletedRunRecord>(),
                ActiveRecoveryKitId = ActiveRecoveryKitId,
                TotalExtractions = TotalExtractions,
                TotalDeaths = TotalDeaths,
                TotalAbandons = TotalAbandons,
                CreatedUtc = CreatedUtc,
                UpdatedUtc = UpdatedUtc
            };

            if (CompletedRuns != null)
            {
                foreach (var run in CompletedRuns)
                {
                    if (run == null) continue;
                    copy.CompletedRuns.Add(new CompletedRunRecord
                    {
                        RunId = run.RunId,
                        SectorId = run.SectorId,
                        Outcome = run.Outcome,
                        SurvivalSeconds = run.SurvivalSeconds,
                        EstimatedHaulValue = run.EstimatedHaulValue,
                        LostKitValue = run.LostKitValue,
                        StandingDelta = run.StandingDelta,
                        RecoveredItemCount = run.RecoveredItemCount,
                        LostItemCount = run.LostItemCount,
                        ReachedNightfall = run.ReachedNightfall,
                        LootedLastTransmission = run.LootedLastTransmission,
                        ExtractionPointName = run.ExtractionPointName,
                        CompletedUtc = run.CompletedUtc
                    });
                }
            }

            return copy;
        }
    }

    public sealed class RevisionConflictException : Exception
    {
        public long ExpectedRevision { get; }
        public long ActualRevision { get; }

        public RevisionConflictException(long expectedRevision, long actualRevision)
            : base($"Campaign revision conflict: expected {expectedRevision}, actual {actualRevision}.")
        {
            ExpectedRevision = expectedRevision;
            ActualRevision = actualRevision;
        }
    }

    public sealed class InvalidRunTransitionException : Exception
    {
        public InvalidRunTransitionException(string message) : base(message) { }
    }
}
