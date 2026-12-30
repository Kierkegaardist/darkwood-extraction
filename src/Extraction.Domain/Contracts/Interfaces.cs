using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;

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
        CampaignProfile PrepareDeployment(HomeInventorySnapshot currentHome, string sectorId, int worldSeed, DeploymentOptions options, long expectedRevision);
        CampaignProfile CommitRaidActive(string runId, long expectedRevision);
        CampaignProfile CaptureOutcome(string runId, RunOutcomeKind outcome, LoadoutSnapshot survivingInventory, float survivalSeconds, bool reachedNightfall, bool lootedLastTransmission, string extractionPointName, string failureReason, long expectedRevision);
        CampaignProfile CaptureOutcome(RunOutcomeCapture capture, long expectedRevision);
        CheckpointBurnResult BurnSecurePouchFloor(string runId, string instanceId, long expectedRevision);
        CampaignProfile RetryPendingCheckpointMirror();
        CampaignProfile TransferHomeAndSecurePouch(HomeInventorySnapshot currentHome, Func<HomeInventorySnapshot, SerializedInventory, bool> transferMutator, long expectedRevision);
        CampaignProfile CommitSettlement(string runId, ContentCatalog catalog, long expectedRevision, out RaidSummaryReport report);
        CampaignProfile ApplyProfileMutation(Func<CampaignProfile, CampaignProfile> mutator, long expectedRevision);
        CampaignProfile RecoverInterruptedRun(ContentCatalog catalog, out RaidSummaryReport recoveryReport);

        CampaignProfile PrepareSiege(HomeInventorySnapshot currentHome, long expectedRevision);
        CampaignProfile CommitSiegeActive(string siegeId, long expectedRevision);
        CampaignProfile CheckpointSiege(string siegeId, List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, long expectedRevision, Dictionary<string, int> barricades = null, List<PersonFate> people = null, List<HideoutMessRecord> mess = null);
        CampaignProfile CaptureSiegeOutcome(SiegeOutcomeCapture capture, long expectedRevision);
        CampaignProfile CommitSiegeSettlement(string siegeId, ContentCatalog catalog, long expectedRevision, out SiegeSummaryReport report);
        CampaignProfile RecoverInterruptedSiege(ContentCatalog catalog, out SiegeSummaryReport recoveryReport);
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
        string SelectedSectorId { get; }
        RaidSummaryReport PendingSummary { get; }
        SiegeSummaryReport PendingSiegeSummary { get; }
        string LastError { get; }
        bool SaveIsolationVerified { get; }
        bool SettlementRetryPending { get; }

        event Action<SessionPhase> OnPhaseChanged;

        void EnterExtractionMode();
        void EnterExtractionMode(int slotId);
        void ReturnToHideoutFromSummary();
        void SelectSector(string sectorId);
        void RequestDeploy(string sectorId);
        /// <param name="options">Null deploys without insurance.</param>
        void RequestDeploy(string sectorId, DeploymentOptions options);
        void RequestClaimRecoveryKit();
        void RequestCallMerchant(string merchantId);
        void RequestPurchaseUpgrade(string upgradeId);
        void RequestTurnInContract(string contractInstanceId);
        void RequestRerollContract(string contractInstanceId);
        void RequestClaimOverflow();
        /// <summary>Never returns null.</summary>
        QuestClaimResult RequestClaimQuestStep(string merchantId, string stepId);
        /// <summary>Never returns null.</summary>
        InsuranceClaimResult RequestClaimInsurance();
        void RequestAbandonActiveRaid(string reason);
        void CommitHideoutInventoryIfStable();
        void RetryPendingSettlement();

        void NotifyWorldSessionReady(long sessionGenerationId);
        void NotifyWorldSessionFailed(long sessionGenerationId, string reason);
        void NotifyExtractionCompleted(long sessionGenerationId, string extractPointName);
        void NotifyPlayerDying(long sessionGenerationId);
        void NotifyPlayerDamaged(long sessionGenerationId);
        void NotifyPlayerDeathReadyToSettle(long sessionGenerationId);
        void NotifyLightPhaseChanged(long sessionGenerationId, LightPhase phase);
        void NotifyLastTransmissionLooted(long sessionGenerationId, string cacheId);
        void NotifyEnemyKilled(long sessionGenerationId);
        void NotifyVaultUnlocked(long sessionGenerationId, string vaultId, string vaultName);
        void NotifyFieldCacheLooted(long sessionGenerationId, string cacheId);
        void NotifyContractToast(string text);
        void RequestOpenSecurePouch();
        void RequestHideoutPouchDeposit(NativeItemReference source);
        void RequestHideoutPouchWithdraw(int pouchSlotIndex);
        void RequestOpenGenerator();
        void RequestOpenOven();
        void RequestOpenSaw();
        /// <summary>False if refused; LastError says why. The message is what was agreed.</summary>
        bool RequestRadio(RadioAction action, string subject, string sectorId, string landmarkId, out string message);
        void RequestOpenMedStation();
        void RequestSetGeneratorPower(bool turnOn);
        void RequestRefuelGenerator(NativeItemReference source);
        void RequestPrepareEmergencyTreatment();
        void RequestCookEssenceBatch();
        void RequestCookAllEssence();
        /// <summary>Saws wood logs into boards. Zero saws as many as possible.</summary>
        HideoutActionResult RequestSawLogs(int logCount);
        void RequestUnlockPerk(string branchId, int rank);
        void RequestUnlockSkill(string skillId);
        void RequestPurgeSkills();
        void RequestStartSiege();
        void RequestAbandonActiveSiege(string reason);
        void NotifySiegeVictory(long sessionGenerationId);
        void RequestCheckpointSiege(List<HideoutFortificationRecord> fortifications, List<HideoutTrapRecord> traps, int fuelConsumed, float survivalSeconds, int enemiesDefeated, Dictionary<string, int> barricades = null, List<PersonFate> people = null, List<HideoutMessRecord> mess = null);
        void RequestRepairFixture(string fixtureId);
        HideoutActionResult RequestSortStash();
        HideoutActionResult RequestSaveLoadoutPreset(int slot, string name);
        /// <summary>Read-only: never saves and never changes <see cref="LastError"/>.</summary>
        LoadoutEquipQuote QuoteEquipLoadoutPreset(int slot);
        HideoutActionResult RequestEquipLoadoutPreset(int slot, bool allowPartial);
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
        IDisposable BeginCompletionScope(InventoryCompletionKind kind);
        void RefreshCraftingAndRepairUi();
        bool ResolveCursorHeldItem();
        SerializedItem PeekHeldItem(out NativeItemReference reference);
        void ClearHeldItem();
        HomeInventorySnapshot CaptureHomeInventory();
        LoadoutSnapshot CaptureRaidLoadout();
        void ApplyHomeInventory(HomeInventorySnapshot snapshot);
        void ApplyRaidLoadout(LoadoutSnapshot loadout);
        void ClearPlayerInventory();
        int GetStashSlotCount();
        string GetContainerDisplayLabel(string containerKind);
        bool BindHideoutStashInventory();
        bool OpenHideoutStash();
        void EnsureLiveInventoryTracking();
        void RegisterLivePouchInstanceIds(IEnumerable<string> instanceIds);
        IReadOnlyList<NativeItemReference> ListCarryableItems(bool includeStash);
        bool TryFindEmptyCarrySlot(bool includeStash, out string containerKind, out int slotIndex);
        bool TryRemoveFullStack(NativeItemReference reference, out SerializedItem removed, out string error);
        bool TryMaterializeItemToSlot(string containerKind, int slotIndex, SerializedItem item, out string error);
    }

    public interface IExtractionService
    {
        ExtractionPhase Phase { get; }
        string ActivePointName { get; }
        ExtractionPointKind ActivePointKind { get; }
        string ActiveShortcutItem { get; }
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

    public interface IEncounterDirector
    {
        HvtIntelState HvtIntel { get; }
        CapturedRaidFacts CapturedFacts { get; }
        int ActiveDaytimeCount { get; }

        void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations);
        bool TryGetHvtPosition(out float x, out float y, out float z);
        void Tick(long sessionGenerationId, LightPhase lightPhase, float deltaTime);
        void Cleanup();
    }

    public interface IRaidDropService
    {
        bool SpawnSalvagePouch(long sessionGenerationId, string spawnId, string tierId, float worldX, float worldY, float worldZ);
        void Cleanup();
    }

    public interface ILandmarkReservationRegistry
    {
        bool TryReserve(string landmarkName, string owner);
        bool IsReserved(string landmarkName);
        void AddExclusion(float x, float z, float radius, string owner);
        bool IsExcluded(float x, float z, string ignoreOwner = null);
        void Clear();
    }

    public interface ILootService
    {
        void InitializeForSession(long sessionGenerationId, int worldSeed);
        void ConfigureForSector(RaidDefinition raid);
        void PopulateContainer(object inventoryRandomComponent);
        void PopulateCacheInventory(object inventoryComponent, string tierId, int seedOffset);
        List<SerializedItem> RollRewardManifest(string tierId, IReadOnlyList<VaultGuaranteedDropSpec> guaranteedItems, int seedOffset);
        /// <summary>Whether this enemy leaves anything, and whether it is in the body instead of a backpack.</summary>
        bool RollEnemyDrop(string tierId, int seedOffset, out bool inBody);
        /// <summary>Whether a backpack dropped at night holds the extra item.</summary>
        bool RollNightBonus(int seedOffset);
        LootPopulationResult MaterializeManifest(object inventoryComponent, IReadOnlyList<SerializedItem> manifest);
        void Cleanup();
    }

    public interface ILastTransmissionService
    {
        /// <summary>The first drop.</summary>
        TransmissionState State { get; }

        /// <summary>Every drop of this raid in order, including those that have not been announced yet.</summary>
        IReadOnlyList<TransmissionState> GetAllStates();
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
        float SectorSpan { get; }
        RaidDefinition ActiveRaid { get; }

        bool InitializeForSession(long sessionGenerationId, RaidDefinition raid, out string error);
        bool TryPickSpawnPoint(int seed, out float x, out float y, out float z);
        bool IsPointInSector(float x, float z, float margin = 0f);
        bool IsPointInCoreSector(float x, float z, float margin = 0f);
        bool ValidatePathStaysInSector(float fromX, float fromZ, float toX, float toZ, out float pathLength);
        bool TryGetDistantLandmarkPositions(float refX, float refZ, float minDistance, out List<(string Name, float X, float Y, float Z)> landmarks);
        IReadOnlyList<string> GetAllLandmarkNames();
        bool TryGetLandmarkPosition(string landmarkName, out float x, out float y, out float z);
        void Tick(long sessionGenerationId, float deltaTime);
        void Cleanup();
    }

    public interface ITradeService
    {
        IReadOnlyList<TraderOfferEntry> GetVisibleOffers();
        MerchantProfileConfig GetActiveMerchant();
        int GetSellPrice(SerializedItem item);
        int GetSellPriceForMerchant(SerializedItem item, MerchantProfileConfig merchant);
        int GetBuyPrice(TraderOfferEntry offer);
        TradeResult BuyOffer(string typeId, int quantity);
        TradeResult SellItemInstance(string instanceId, int quantity);
        RecoveryEligibilityResult CheckRecoveryEligibility();
        TradeResult ClaimRecoveryKit();
        string ResolveDisplayName(string typeId);
    }

    public interface IMerchantRotationService
    {
        MerchantProfileConfig GetActiveMerchant(CampaignProfile profile);
        MerchantProfileConfig GetNextMerchant(CampaignProfile profile);
        TradeResult CallMerchant(string merchantId);
    }

    public interface IHideoutUpgradeService
    {
        IReadOnlyList<HideoutUpgradeDefinition> GetDefinitions();
        int GetCurrentLevel(CampaignProfile profile, string upgradeId);
        CapacityPlan ResolveCapacityPlan(CampaignProfile profile);
        bool CanUpgrade(CampaignProfile profile, string upgradeId, out string reason);
        TradeResult PurchaseUpgrade(string upgradeId);
        TradeResult ClaimOverflowItems();
    }

    public interface IContractService
    {
        IReadOnlyList<ContractProgressEntry> GetActiveContracts(CampaignProfile profile);
        void EnsureContractsPopulated(CampaignProfile profile);
        bool CanTurnIn(CampaignProfile profile, ContractProgressEntry entry, out string reason);
        TradeResult TurnInContract(string contractInstanceId);
        TradeResult RerollContract(string contractInstanceId);
    }

    public interface IInputGate
    {
        bool IsModalActive { get; }
        string CurrentOwner { get; }
        ModalInputPolicy ActivePolicy { get; }
        bool IsCombatVulnerableActive { get; }
        IDisposable AcquireModalLease(string owner);
        IDisposable AcquireModalLease(string owner, ModalInputPolicy policy);
        bool ShouldSuppressNativeInput();
        void ResetForSceneChange();
    }

    public interface IHideoutService
    {
        bool IsHideoutReady { get; }
        void InitializeHideout(long sessionGenerationId);
        void RefreshActiveMerchant();
        void ApplyHideoutStatsProjection();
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
        void ShowSecurePouch();
        void ShowGenerator();
        void HideGenerator();
        void ShowOven();
        void HideOven();
        void ShowSaw(CampaignProfile profile);
        void HideSaw();
        void UpdateRaidHud(RaidHudSnapshot snapshot);
        void HideRaidHud();
        void ShowDebrief(RaidSummaryReport summary, bool retryRequired, string errorMessage);
        void HideDebrief();
        void UpdateSiegeHud(SiegeHudSnapshot snapshot);
        void HideSiegeHud();
        void ShowSiegeDebrief(SiegeSummaryReport summary, bool retryRequired, string errorMessage);
        void HideSiegeDebrief();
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

    public interface ISecurePouchService
    {
        SerializedInventory CurrentSnapshot { get; }
        int Capacity { get; }
        bool IsFrozen { get; }

        void InitializeForHideout(CampaignProfile profile);
        void InitializeForRaid(long sessionGenerationId, SerializedInventory deployedPouch, int capacity);
        bool CanStore(SerializedItem item, NativeItemReference nativeMeta, out string reason);
        TradeResult HideoutDeposit(NativeItemReference source);
        TradeResult HideoutWithdraw(int pouchSlotIndex);
        bool TryRaidDeposit(long sessionGenerationId, NativeItemReference source, out string error);
        /// <summary>Puts away what is on the cursor, wherever it came from.</summary>
        bool TryRaidDepositHeld(long sessionGenerationId, out string error);
        bool TryRaidWithdraw(long sessionGenerationId, int pouchSlotIndex, out string error);
        bool TryFindKeyInPouch(string keyTypeId, out int slotIndex, out SerializedItem keyItem);
        bool TryConsumePouchedKey(long sessionGenerationId, string runId, string keyTypeId, out string error);
        SerializedInventory FreezeForSettlement(long sessionGenerationId);
        void Cleanup();
    }

    public interface IVaultService
    {
        VaultHudState HudState { get; }
        bool IsVaultInventory(object inventoryComponent);
        bool IsVaultLocked(object inventoryComponent);
        bool IsUnlockChannelActive { get; }

        void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations, ILootService loot);
        void OnVaultInteracted(long sessionGenerationId, string targetId);
        void CancelUnlockChannel(string reason);
        void OnPlayerDamaged(long sessionGenerationId);
        void Tick(long sessionGenerationId, float deltaTime);
        void Cleanup();
    }

    public interface IGeneratorFuelService
    {
        int GetMaxFuelCapacity(CampaignProfile profile);
        int GetCurrentFuelUnits(CampaignProfile profile);
        bool IsGeneratorOn(CampaignProfile profile);
        bool IsPowerAvailable(CampaignProfile profile, int requiredFuelUnits);
        int ResolveFuelCost(CampaignProfile profile, int baseFuelCost);
        int CalculateFuelFromGasolineDurability(float nativeDurability);
        HideoutActionQuote QuoteRefuel(CampaignProfile profile, float nativeDurability);
    }

    public interface IOvenPerkService
    {
        IReadOnlyList<HideoutPerkDefinition> GetAllPerks();
        IReadOnlyList<HideoutPerkDefinition> GetAllSkills();
        HideoutPerkDefinition FindSkill(string skillId);
        int GetPerkRank(CampaignProfile profile, string branchId);
        bool IsSkillUnlocked(CampaignProfile profile, string skillId);
        HashSet<string> GetUnlockedSkillIds(CampaignProfile profile);
        int GetUnlockedSkillCount(CampaignProfile profile);
        int GetTotalSpentEssence(CampaignProfile profile);
        HideoutPerkModifiers ResolveModifiers(CampaignProfile profile);
        int GetMaxCookBatch(CampaignProfile profile);
        int GetCookBatchCount(CampaignProfile profile);
        bool CanUnlockPerk(CampaignProfile profile, string branchId, int rank, out string reason);
        bool CanUnlockSkill(CampaignProfile profile, string skillId, out string reason);
        IReadOnlyList<string> SummarizeActiveModifiers(HideoutPerkModifiers modifiers);
    }

    public interface IHideoutActionService
    {
        HideoutActionQuote QuoteToggleGenerator(CampaignProfile profile, bool turnOn);
        HideoutActionQuote QuoteRefuelGenerator(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference source);
        HideoutActionQuote QuoteRadioCallIn(CampaignProfile profile, string merchantId);
        HideoutActionQuote QuotePoweredCraft(CampaignProfile profile, HomeInventorySnapshot currentHome, PoweredRecipeSpec recipe);
        RepairQuote QuoteRepair(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference target, IReadOnlyList<RepairRequirementEntry> originalRequirements, float targetMaxDurability, bool inHideout);
        HideoutActionQuote QuotePrepareEmergencyTreatment(CampaignProfile profile);
        HideoutActionQuote QuoteCookEssenceBatch(CampaignProfile profile);
        HideoutActionQuote QuoteCookEssenceBatch(CampaignProfile profile, HomeInventorySnapshot currentHome);
        HideoutActionQuote QuoteCookAllEssence(CampaignProfile profile, HomeInventorySnapshot currentHome);
        HideoutActionQuote QuoteSawLogs(CampaignProfile profile, HomeInventorySnapshot currentHome, int logCount);
        HideoutActionQuote QuoteUnlockPerk(CampaignProfile profile, string branchId, int rank);
        HideoutActionQuote QuoteUnlockSkill(CampaignProfile profile, string skillId);
        HideoutActionQuote QuotePurgeSkills(CampaignProfile profile);
        HideoutActionQuote QuoteBarricadeFixture(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionQuote QuoteRebuildDoor(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionQuote QuoteRepairFixture(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionQuote QuoteDismantleFortification(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionQuote QuotePlaceTrap(CampaignProfile profile, HomeInventorySnapshot currentHome, TrapPlacementRequest request);
        HideoutActionQuote QuoteDisarmTrap(CampaignProfile profile, HomeInventorySnapshot currentHome, string trapId);
        HideoutActionQuote QuoteFitWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string partId);
        HideoutActionQuote QuoteRemoveWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, string slot);
        HideoutActionQuote QuoteMakeWeaponPart(CampaignProfile profile, HomeInventorySnapshot currentHome, string partId);
        HideoutActionQuote QuoteCleanWeapon(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon);

        HideoutActionQuote QuoteStripWeapon(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference weapon, out float partChance);

        HideoutActionResult SetGeneratorPower(bool turnOn);
        HideoutActionResult RefuelGenerator(HomeInventorySnapshot currentHome, NativeItemReference source);
        HideoutActionResult CallMerchant(string merchantId);
        HideoutActionResult ExecutePoweredCraft(HomeInventorySnapshot currentHome, PoweredRecipeSpec recipe);
        HideoutActionResult ExecutePoweredRepair(HomeInventorySnapshot currentHome, RepairQuote quote);
        HideoutActionResult PrepareEmergencyTreatment();
        HideoutActionResult CookEssenceBatch();
        HideoutActionResult CookEssenceBatch(HomeInventorySnapshot currentHome);
        HideoutActionResult CookAllEssence(HomeInventorySnapshot currentHome);
        HideoutActionResult SawLogs(HomeInventorySnapshot currentHome, int logCount);
        HideoutActionResult UnlockPerk(string branchId, int rank);
        HideoutActionResult UnlockSkill(string skillId);
        HideoutActionResult PurgeSkills();
        HideoutActionResult BarricadeFixture(HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionResult RebuildDoor(HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionResult RepairFixture(HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionResult DismantleFortification(HomeInventorySnapshot currentHome, string fixtureId);
        HideoutActionResult PlaceTrap(HomeInventorySnapshot currentHome, TrapPlacementRequest request);
        HideoutActionResult DisarmTrap(HomeInventorySnapshot currentHome, string trapId);
        HideoutActionResult FitWeaponPart(HomeInventorySnapshot currentHome, NativeItemReference weapon, string partId);
        HideoutActionResult RemoveWeaponPart(HomeInventorySnapshot currentHome, NativeItemReference weapon, string slot);
        HideoutActionResult MakeWeaponPart(HomeInventorySnapshot currentHome, string partId);
        HideoutActionResult CleanWeapon(HomeInventorySnapshot currentHome, NativeItemReference weapon);

        HideoutActionResult StripWeapon(HomeInventorySnapshot currentHome, NativeItemReference weapon, double roll);

        HideoutActionResult SortStash(HomeInventorySnapshot currentHome);
        HideoutActionResult SaveLoadoutPreset(HomeInventorySnapshot currentHome, int slot, string name);
        LoadoutEquipQuote QuoteEquipPreset(CampaignProfile profile, HomeInventorySnapshot currentHome, int slot);
        HideoutActionResult EquipLoadoutPreset(HomeInventorySnapshot currentHome, int slot, bool allowPartial);
    }

    public interface IHideoutProjectionService
    {
        bool IsStandaloneLayout { get; }
        bool IsGeneratorFixtureBound { get; }
        bool IsOvenFixtureBound { get; }
        bool IsSawFixtureBound { get; }
        int ActiveUpgradePropCount { get; }

        void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, float anchorX, float anchorY, float anchorZ);
        void RefreshAll(CampaignProfile profile);
        void RefreshGeneratorVisuals(CampaignProfile profile);
        void RefreshMerchantCamp(string merchantId);
        void Cleanup();
    }

    /// <summary>Doubles as the banner priority. The gap at 2 belongs to the siege director's wave banners.</summary>
    public static class SiegeAlertSeverity
    {
        public const int UnderAttack = 1;
        public const int BarricadeDown = 3;
        public const int Breach = 4;
    }

    public interface IHideoutFortificationService
    {
        int BoundFixtureCount { get; }
        int FortifiedPerimeterCount { get; }
        int TotalPerimeterCount { get; }

        void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, CampaignProfile profile);
        void ApplyState(CampaignProfile profile);
        string ResolveFixtureId(object fixtureComponent);
        void ResetFixtureBuildProgress(object fixtureComponent);
        List<HideoutFortificationRecord> SnapshotCurrentState(CampaignProfile profile);
        void ResetSiegeAlertBaseline();
        /// <param name="severity">One of <see cref="SiegeAlertSeverity"/>, or 0 without an alert.</param>
        bool PollSiegeAlerts(out string bannerText, out int severity);
        void Cleanup();
    }

    public interface IHideoutTrapService
    {
        int ActiveTrapCount { get; }

        void InitializeForHideout(long sessionGenerationId, bool isStandaloneHideout, CampaignProfile profile);
        void SetSiegeArmed(bool armed);
        bool IsTrackedTrap(object itemOrTransform);
        string ResolveTrapId(object itemOrTransform);
        void SpawnPlacedTrap(HideoutTrapRecord record, bool armed);
        void RemoveTrapObject(string trapId);
        void RecordTrapTriggered(object triggerComponent);
        List<HideoutTrapRecord> SnapshotCurrentState();
        void Cleanup();
    }

    public interface IHideoutSiegeDirector
    {
        bool IsSiegeActive { get; }
        int ActiveHostileCount { get; }
        int EnemiesDefeated { get; }
        int FuelConsumed { get; }
        float ElapsedSeconds { get; }
        float TotalDurationSeconds { get; }
        SiegeHudSnapshot HudSnapshot { get; }

        bool StartSiege(long sessionGenerationId, ActiveSiegeLedger ledger, CampaignProfile profile, out string error);
        bool OwnsHostile(object characterComponent);
        void NotifyHostileDefeated(object characterComponent);
        void Tick(long sessionGenerationId, float deltaTime);
        void StopForVictory();
        void StopAndCleanup();
    }

    public interface IRaidWorldLayoutService
    {
        bool TryPrepareCustomWorldGeneration(object worldGenerator, RaidDefinition raid, int worldSeed);
        void Cleanup();
    }

    public interface IRaidSceneSanitizer
    {
        void UnsealApprovedLocations(RaidDefinition raid);
        void SanitizeRaidWorld(long sessionGenerationId, RaidDefinition raid, ISectorContainment sector, int worldSeed);
        void Cleanup();
    }

    public interface IFieldCacheService
    {
        int ActiveCacheCount { get; }
        void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations, ILootService loot);
        void OnCacheInteracted(long sessionGenerationId, string targetId);
        void Tick(long sessionGenerationId, float deltaTime);
        void Cleanup();
    }
}
