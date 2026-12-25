using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Contracts
{
    public interface ICampaignStore
    {
        string CampaignDirectory { get; }
        bool RecoveredFromBackup { get; }
        string LastError { get; }

        CampaignProfile LoadOrCreate(ContentCatalog catalog);
        CampaignProfile Current { get; }

        CampaignProfile SaveHomeInventory(HomeInventorySnapshot snapshot, long expectedRevision);
        CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, long expectedRevision);
        CampaignProfile CommitRaidActive(string runId, long expectedRevision);
        CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision);
        CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report);
        CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision);
        CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport);
    }

    public interface IRaidCoordinator
    {
        long SessionGenerationId { get; }
        SessionPhase Phase { get; }
        LightPhase LightPhase { get; }
        ExtractionPhase ExtractionPhase { get; }
        PlayerPhase PlayerPhase { get; }
        CampaignProfile CurrentProfile { get; }
        RaidDefinition ActiveRaid { get; }
        RaidSummaryReport PendingSummary { get; }
        string LastError { get; }
        bool SaveIsolationVerified { get; }
        bool SettlementRetryPending { get; }

        event Action<SessionPhase> OnPhaseChanged;

        void EnterExtractionMode();
        void ReturnToHideoutFromSummary();
        void RequestDeploy(string sectorId);
        void RequestClaimRecoveryKit();
        void RequestAbandonActiveRaid(string reason);
        void CommitHideoutInventoryIfStable();
        void RetryPendingSettlement();

        void NotifyWorldSessionReady(long sessionGenerationId);
        void NotifyWorldSessionFailed(long sessionGenerationId, string reason);
        void NotifyExtractionCompleted(long sessionGenerationId, string extractPointName);
        void NotifyPlayerDying(long sessionGenerationId);
        void NotifyPlayerDeathReadyToSettle(long sessionGenerationId);
        void NotifyLightPhaseChanged(long sessionGenerationId, LightPhase phase);
        void NotifyLastTransmissionLooted(long sessionGenerationId);
        void HandleInteraction(InteractionKind kind, string targetId, long sessionGenerationId);
        bool IsSessionCurrent(long sessionGenerationId);
    }

    public interface IWorldSession
    {
        long CurrentGenerationId { get; }
        bool UsingFallbackHideout { get; }
        float LastHideoutLoadSeconds { get; }
        float LastRaidLoadSeconds { get; }

        void LoadHideout(long generationId, Action onReady, Action<string> onFailed);
        void LoadRaid(long generationId, RaidDefinition raid, int worldSeed, Action onReady, Action<string> onFailed);
        void ReturnToMainMenu(Action onComplete);
    }

    public interface IInventoryBridge
    {
        bool IsInventoryStateStable(out string reason);
        bool ResolveCursorHeldItem();
        HomeInventorySnapshot CaptureHomeInventory();
        LoadoutSnapshot CaptureRaidLoadout();
        void ApplyHomeInventory(HomeInventorySnapshot snapshot);
        void ApplyRaidLoadout(LoadoutSnapshot loadout);
        void ClearPlayerInventory();
        int GetStashSlotCount();
        bool BindHideoutStashInventory();
        bool OpenHideoutStash();
        void EnsureLiveInventoryTracking();
    }

    public interface IExtractionService
    {
        ExtractionPhase Phase { get; }
        string ActivePointName { get; }
        float Progress01 { get; }
        float RemainingSeconds { get; }
        IReadOnlyList<ExtractionPointInfo> Points { get; }

        bool SetupExtractsForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, out string error);
        void TryStartExtraction(long sessionGenerationId, string extractId);
        void CancelExtraction(string reason);
        void Tick(long sessionGenerationId, float deltaTime);
        void Cleanup();
    }

    public interface IRaidClock
    {
        float ElapsedSeconds { get; }
        float RemainingDaylightSeconds { get; }
        float ElapsedNightSeconds { get; }
        LightPhase CurrentLightPhase { get; }

        void StartRaidClock(long sessionGenerationId, RaidDefinition raid);
        void Tick(long sessionGenerationId, float deltaTime);
        void OnNativeRefreshTime(int nativeCurrentTime, int nativeNightTime);
        void Stop();
    }

    public interface IThreatDirector
    {
        int ActivePursuerCount { get; }
        void InitializeForSession(long sessionGenerationId, RaidDefinition raid, ISectorContainment sector);
        void Tick(long sessionGenerationId, LightPhase lightPhase, float elapsedNightSeconds, float deltaTime);
        void Cleanup();
    }

    public interface ILootService
    {
        void InitializeForSession(long sessionGenerationId, int worldSeed);
        void PopulateContainer(object inventoryRandomComponent);
        void PopulateCacheInventory(object inventoryComponent, string tierId, int seedOffset);
        void Cleanup();
    }

    public interface ILastTransmissionService
    {
        TransmissionState State { get; }
        void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, IExtractionService extracts, ILootService loot);
        void Tick(long sessionGenerationId, float elapsedRaidSeconds, float deltaTime);
        void OnCacheInteracted(long sessionGenerationId, string targetId);
        void Cleanup();
    }

    public interface ISectorContainment
    {
        SectorOccupancy Occupancy { get; }
        float GraceRemainingSeconds { get; }
        bool IsInitialized { get; }
        int AcceptedChunkCount { get; }

        bool InitializeForSession(long sessionGenerationId, RaidDefinition raid, out string error);
        bool TryPickSpawnPoint(int seed, out float x, out float y, out float z);
        bool IsPointInSector(float x, float z, float margin = 0f);
        bool ValidatePathStaysInSector(float fromX, float fromZ, float toX, float toZ, out float pathLength);
        bool TryGetDistantLandmarkPositions(float refX, float refZ, float minDistance, out List<(string Name, float X, float Y, float Z)> landmarks);
        void Tick(long sessionGenerationId, float deltaTime);
        void Cleanup();
    }

    public interface ITradeService
    {
        IReadOnlyList<TraderOfferEntry> GetVisibleOffers();
        int GetSellPrice(SerializedItem item);
        int GetBuyPrice(TraderOfferEntry offer);
        TradeResult BuyOffer(string typeId, int quantity);
        TradeResult SellItemInstance(string instanceId, int quantity);
        RecoveryEligibilityResult CheckRecoveryEligibility();
        TradeResult ClaimRecoveryKit();
        string ResolveDisplayName(string typeId);
    }

    public interface IInputGate
    {
        bool IsModalActive { get; }
        string CurrentOwner { get; }
        IDisposable AcquireModalLease(string owner);
        bool ShouldSuppressNativeInput();
        void ResetForSceneChange();
    }

    public interface IHideoutService
    {
        bool IsHideoutReady { get; }
        void InitializeHideout(long sessionGenerationId);
        void Cleanup();
    }

    public interface IRaidPresentation
    {
        void ShowMainMenuOverlay(bool saveIsolationOk, string statusNote);
        void HideMainMenuOverlay();
        void ShowDeployBriefing(CampaignProfile profile, RaidDefinition raid, RecoveryEligibilityResult recovery);
        void HideDeployBriefing();
        void ShowQuartermaster();
        void HideQuartermaster();
        void UpdateRaidHud(RaidHudSnapshot snapshot);
        void HideRaidHud();
        void ShowDebrief(RaidSummaryReport summary, bool retryRequired, string errorMessage);
        void HideDebrief();
        void SetInteractionPrompt(string text);
        void HideAllSessionOverlays();
    }

    public interface IDiagnosticsService
    {
        void LogInfo(string message);
        void LogWarning(string message);
        void LogError(string message);
        void RecordTiming(string stage, float seconds);
        void RecordCheck(string stage, string checkName, bool passed, string detail);
        IReadOnlyList<string> GetRecentLines(int maxLines);
        IReadOnlyDictionary<string, float> GetTimings();
    }
}
