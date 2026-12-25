using System.Collections.Generic;
using DarkwoodExtraction.Domain.Economy;

namespace DarkwoodExtraction.Domain.Raids
{
    public enum SessionPhase
    {
        MainMenu = 0,
        LoadingHideout = 1,
        Hideout = 2,
        PreparingDeployment = 3,
        GeneratingRaid = 4,
        InRaid = 5,
        SettlingRaid = 6,
        RaidSummary = 7
    }

    public enum LightPhase
    {
        Day = 0,
        Twilight = 1,
        Night = 2
    }

    public enum ExtractionPhase
    {
        Idle = 0,
        Signalling = 1,
        Completed = 2
    }

    public enum PlayerPhase
    {
        Alive = 0,
        Dying = 1,
        Dead = 2
    }

    public enum SectorOccupancy
    {
        Inside = 0,
        BoundaryGrace = 1,
        Outside = 2,
        Returning = 3
    }

    public enum InteractionKind
    {
        None = 0,
        DeployMap = 1,
        StashTrunk = 2,
        QuartermasterHatch = 3,
        ExtractionRadio = 4,
        LastTransmissionCache = 5
    }

    public sealed class NightfallWaveConfig
    {
        public float TriggerSecondsAfterNight { get; set; }
        public List<string> EnemyPrefabs { get; set; } = new List<string>();
        public int SpawnCount { get; set; } = 1;
        public float MinSpawnDistance { get; set; } = 700f;
        public float MaxSpawnDistance { get; set; } = 1100f;
        public bool RelentlessPursuit { get; set; } = true;
    }

    public sealed class RaidDefinition
    {
        public string SectorId { get; set; } = "silent_forest";
        public string DisplayName { get; set; } = "SILENT FOREST";
        public string Description { get; set; } = string.Empty;
        public string BiomeTypeName { get; set; } = "forest";
        public int ExpectedChunkCount { get; set; } = 4;
        public float DaylightDurationSeconds { get; set; } = 660f;
        public float TwilightWarningSeconds { get; set; } = 300f;
        public float AmberWarningSeconds { get; set; } = 150f;
        public float FinalWarningSeconds { get; set; } = 60f;
        public int RequiredExtractionCount { get; set; } = 2;
        public float ExtractionDurationSeconds { get; set; } = 10f;
        public float ExtractionZoneRadius { get; set; } = 180f;
        public float ExtractionAlertRadius { get; set; } = 1400f;
        public float MinExtractDistanceFromSpawn { get; set; } = 1800f;
        public float MinExtractSeparation { get; set; } = 1800f;
        public int NativeDayStartMinute { get; set; } = 480;
        public int NativeNightMinute { get; set; } = 1200;
        public float LastTransmissionTriggerElapsedSeconds { get; set; } = 330f;
        public string LastTransmissionLootTierId { get; set; } = "transmission_cache";
        public List<string> LastTransmissionGuards { get; set; } = new List<string> { "DogMutated", "ChomperRed" };
        public int MaxActivePursuers { get; set; } = 5;
        public float RecurringPursuitIntervalSeconds { get; set; } = 60f;
        public List<NightfallWaveConfig> NightfallWaves { get; set; } = new List<NightfallWaveConfig>();
    }

    public sealed class RaidsCatalogConfig
    {
        public int Version { get; set; } = 1;
        public List<RaidDefinition> Raids { get; set; } = new List<RaidDefinition>();
    }

    public sealed class ExtractionPointInfo
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldY { get; set; }
        public float WorldZ { get; set; }
        public float DistanceFromPlayer { get; set; }
        public float BearingDegrees { get; set; }
        public bool IsActiveSignal { get; set; }
        public bool PlayerInsideZone { get; set; }
    }

    public sealed class TransmissionState
    {
        public bool Triggered { get; set; }
        public bool Looted { get; set; }
        public string LandmarkName { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldZ { get; set; }
        public float DistanceFromPlayer { get; set; }
        public float BearingDegrees { get; set; }
        public float BannerRemainingSeconds { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class RaidHudSnapshot
    {
        public string SectorDisplayName { get; set; } = "SILENT FOREST";
        public float RemainingDaylightSeconds { get; set; }
        public float ElapsedNightSeconds { get; set; }
        public float TotalElapsedSeconds { get; set; }
        public LightPhase LightPhase { get; set; }
        public ExtractionPhase ExtractionPhase { get; set; }
        public PlayerPhase PlayerPhase { get; set; }
        public SectorOccupancy SectorOccupancy { get; set; }
        public float BoundaryGraceRemainingSeconds { get; set; }
        public float ExtractionProgress01 { get; set; }
        public float ExtractionRemainingSeconds { get; set; }
        public string ActiveExtractionName { get; set; } = string.Empty;
        public bool PlayerInActiveExtractZone { get; set; }
        public string WarningBannerText { get; set; } = string.Empty;
        public float WarningBannerRemainingSeconds { get; set; }
        public List<ExtractionPointInfo> Extracts { get; set; } = new List<ExtractionPointInfo>();
        public TransmissionState LastTransmission { get; set; } = new TransmissionState();
    }

    public sealed class ContentCatalog
    {
        public ItemCatalogConfig Items { get; set; } = new ItemCatalogConfig();
        public TraderCatalogConfig Trader { get; set; } = new TraderCatalogConfig();
        public RecipesWhitelistConfig Recipes { get; set; } = new RecipesWhitelistConfig();
        public LootTableConfig Loot { get; set; } = new LootTableConfig();
        public RaidsCatalogConfig Raids { get; set; } = new RaidsCatalogConfig();
        public BalanceConfig Balance { get; set; } = new BalanceConfig();

        private Dictionary<string, ItemCatalogEntry> _itemIndex;

        public void RebuildIndexes()
        {
            _itemIndex = new Dictionary<string, ItemCatalogEntry>(System.StringComparer.Ordinal);
            if (Items?.Items != null)
            {
                foreach (var item in Items.Items)
                {
                    if (!string.IsNullOrEmpty(item?.TypeId))
                        _itemIndex[item.TypeId] = item;
                }
            }
        }

        public ItemCatalogEntry FindItem(string typeId)
        {
            if (string.IsNullOrEmpty(typeId))
                return null;
            if (_itemIndex == null)
                RebuildIndexes();
            return _itemIndex.TryGetValue(typeId, out var entry) ? entry : null;
        }

        public RaidDefinition FindRaid(string sectorId)
        {
            if (Raids?.Raids == null)
                return null;
            foreach (var r in Raids.Raids)
            {
                if (string.Equals(r?.SectorId, sectorId, System.StringComparison.OrdinalIgnoreCase))
                    return r;
            }
            return Raids.Raids.Count > 0 ? Raids.Raids[0] : null;
        }
    }
}
