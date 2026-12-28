using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Persistence;

namespace DarkwoodExtraction.Plugin.Runtime
{
    /// <summary>Composition root shared by Harmony patches and MonoBehaviours that cannot take constructor arguments.</summary>
    public static class PluginServices
    {
        public static IDiagnosticsService Diagnostics { get; set; }
        public static ContentCatalog Catalog { get; set; }
        public static SlotCampaignStore SlotStore { get; set; }
        public static ICampaignStore CampaignStore { get; set; }
        public static IInventoryBridge InventoryBridge { get; set; }
        public static ITradeService TradeService { get; set; }
        public static IMerchantRotationService MerchantRotation { get; set; }
        public static IHideoutUpgradeService Upgrades { get; set; }
        public static IContractService Contracts { get; set; }
        public static QuestlineService Questlines { get; set; }
        public static RaidInsuranceService Insurance { get; set; }
        public static IGeneratorFuelService GeneratorFuel { get; set; }
        public static IOvenPerkService OvenPerks { get; set; }
        public static ActiveSkillController ActiveSkills { get; set; }
        public static IHideoutActionService HideoutActions { get; set; }
        public static IHideoutProjectionService HideoutProjection { get; set; }
        public static IHideoutFortificationService Fortifications { get; set; }
        public static IHideoutTrapService Traps { get; set; }
        public static DarkwoodExtraction.Plugin.Hideout.HideoutFurnitureService Furniture { get; set; }
        public static HideoutBuildService Building { get; set; }
        public static HideoutStructureService Structure { get; set; }
        public static HideoutUndoService Undo { get; set; }
        public static HideoutDefenseService Defense { get; set; }
        public static DiplomacyService Diplomacy { get; set; }
        public static RoomBlueprintService Rooms { get; set; }
        public static SavedRoomStore SavedRooms { get; set; }
        public static TeamService TeamGear { get; set; }
        internal static DarkwoodExtraction.Plugin.Raid.TeamDirector Team { get; set; }
        internal static DarkwoodExtraction.Plugin.Hideout.HideoutStructureView StructureView { get; set; }
        public static HideoutMessService Mess { get; set; }
        internal static DarkwoodExtraction.Plugin.Hideout.HideoutMessView MessView { get; set; }
        public static IHideoutSiegeDirector SiegeDirector { get; set; }
        public static ILandmarkReservationRegistry Reservations { get; set; }
        public static IEncounterDirector Encounters { get; set; }
        public static IRaidDropService Drops { get; set; }
        public static ISecurePouchService SecurePouch { get; set; }
        public static IVaultService Vaults { get; set; }
        public static ISectorContainment SectorContainment { get; set; }
        public static ILootService LootService { get; set; }
        public static ILastTransmissionService LastTransmission { get; set; }
        public static IExtractionService Extracts { get; set; }
        public static IRaidClock RaidClock { get; set; }
        public static IThreatDirector Threats { get; set; }
        public static IHideoutService Hideout { get; set; }
        public static IInputGate InputGate { get; set; }
        public static IRaidPresentation Presentation { get; set; }
        public static IWorldSession WorldSession { get; set; }
        public static IRaidWorldLayoutService WorldLayout { get; set; }
        public static IRaidSceneSanitizer SceneSanitizer { get; set; }
        public static IFieldCacheService FieldCaches { get; set; }
        public static IRaidCoordinator Coordinator { get; set; }

        public static bool SaveIsolationVerified { get; set; }
        public static string SaveIsolationRoot { get; set; } = string.Empty;
        public static string NativeSaveRoot { get; set; } = string.Empty;
        public static string CampaignSaveRoot { get; set; } = string.Empty;

        /// <summary>True from the start of raid world generation until the raid scene is left.</summary>
        public static bool IsInExtractionRun { get; set; }

        /// <summary>True from the start of a hideout load until the hideout scene is left.</summary>
        public static bool IsInExtractionHideout { get; set; }

        /// <summary>True while defending the hideout against an active base siege (IsInExtractionHideout stays true, IsInExtractionRun stays false).</summary>
        public static bool IsInSiege { get; set; }

        /// <summary>True whenever an extraction-owned scene is live; vanilla respawn must never run there.</summary>
        public static bool SuppressNativeDeathConsequences { get; set; }

        /// <summary>Set when startup was incomplete; extraction refuses to start while this is non-empty.</summary>
        public static string StartupFailure { get; set; } = string.Empty;

        public static string PluginDirectory { get; set; } = string.Empty;

        public static bool IsInExtractionMode
        {
            get { return IsInExtractionRun || IsInExtractionHideout; }
        }

        /// <summary>Clears flags that describe the live scene. Services themselves outlive scenes.</summary>
        public static void ResetPerSceneReferences()
        {
            IsInExtractionRun = false;
            IsInExtractionHideout = false;
            IsInSiege = false;
            SuppressNativeDeathConsequences = false;
        }
    }
}
