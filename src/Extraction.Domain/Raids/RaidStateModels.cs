using System;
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
        RaidSummary = 7,
        PreparingSiege = 8,
        InSiege = 9,
        SettlingSiege = 10,
        SiegeSummary = 11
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

    public enum ExtractionPointKind
    {
        StandardRadio = 0,
        ConditionalShortcut = 1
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
        HideoutStash = 2,
        QuartermasterHatch = 3,
        ExtractionRadio = 4,
        LastTransmissionCache = 5,
        ShortcutExtract = 6,
        EnemySalvagePouch = 7,
        LockedVault = 8,
        HideoutGenerator = 9,
        HideoutOven = 10,
        HideoutFieldRadio = 11,
        HideoutMedStation = 12,
        HideoutSecureBox = 13,
        FieldStashCache = 14,
        HideoutSaw = 15,
        Trophy = 16,
        Barricade = 17,
        WoundedOutsider = 18,
        Bed = 19,
        Talk = 20,
        Teammate = 21,
        Farm = 22,
        Stove = 23,
        Seat = 24,
        BaseMerchant = 25,
        BaseArmory = 26,
        BasePrisoner = 27,
        Outpost = 28,
        HideoutWeaponBench = 29
    }

    public enum InventoryCompletionKind
    {
        None = 0,
        Crafting = 1,
        Repairing = 2,
        Constructing = 3,
        PlacingTrap = 4,
        DisarmingTrap = 5,
        Upgrading = 6
    }

    public sealed class SiegeHudSnapshot
    {
        public bool Active { get; set; }
        public DarkwoodExtraction.Domain.Campaign.SiegeKind Kind { get; set; }
        public string AttackerFactionId { get; set; } = string.Empty;
        public int ThreatTier { get; set; } = 1;
        public float RemainingSeconds { get; set; }
        public float TotalDurationSeconds { get; set; }
        public int ActiveHostiles { get; set; }
        public int EnemiesDefeated { get; set; }
        public int WaveIndex { get; set; }
        public int TotalWaves { get; set; }
        public bool GeneratorOn { get; set; }
        public int RemainingFuelUnits { get; set; }
        public string WarningBannerText { get; set; } = string.Empty;
        public float WarningBannerRemainingSeconds { get; set; }
    }

    public enum ModalInputPolicy
    {
        Exclusive = 0,
        CombatVulnerable = 1
    }

    public enum VaultLifecycleState
    {
        NotPresent = 0,
        Locked = 1,
        Unlocking = 2,
        PaidPendingMaterialization = 3,
        Unlocked = 4
    }

    public sealed class NightfallWaveConfig
    {
        public float TriggerSecondsAfterNight { get; set; }
        public List<string> EnemyPrefabs { get; set; } = new List<string>();
        public int SpawnCount { get; set; } = 1;
        public float MinSpawnDistance { get; set; } = 700f;
        public float MaxSpawnDistance { get; set; } = 1100f;
        public bool RelentlessPursuit { get; set; } = true;

        public NightfallWaveConfig Clone()
        {
            var copy = (NightfallWaveConfig)MemberwiseClone();
            copy.EnemyPrefabs = CloneList.Values(EnemyPrefabs);
            return copy;
        }
    }

    public sealed class ShortcutExtractConfig
    {
        public bool Enabled { get; set; } = true;
        public string DisplayName { get; set; } = "FLARE EVAC BEACON";
        public float DurationSeconds { get; set; } = 5f;
        public float AlertRadiusMultiplier { get; set; } = 1.6f;
        public List<string> AcceptedConsumables { get; set; } = new List<string>();
        public float MaxDistanceFromLandmark { get; set; } = 900f;

        public ShortcutExtractConfig Clone()
        {
            var copy = (ShortcutExtractConfig)MemberwiseClone();
            copy.AcceptedConsumables = CloneList.Values(AcceptedConsumables);
            return copy;
        }
    }

    public sealed class DaytimePatrolGroupConfig
    {
        public string GroupId { get; set; } = string.Empty;
        public string Role { get; set; } = "mutant";
        public List<string> Prefabs { get; set; } = new List<string>();
        public int MinCount { get; set; } = 1;
        public int MaxCount { get; set; } = 2;
        public bool RangedArmed { get; set; }
        public string RangedArchetype { get; set; } = "pistol";
        public string DropTierId { get; set; } = "mutant_drop";
        /// <summary>Set by the war: whose men they are, and the landmark they start near.</summary>
        public string FactionId { get; set; } = string.Empty;
        public string AreaId { get; set; } = string.Empty;

        public DaytimePatrolGroupConfig Clone()
        {
            var copy = (DaytimePatrolGroupConfig)MemberwiseClone();
            copy.Prefabs = CloneList.Values(Prefabs);
            return copy;
        }
    }

    /// <summary>One way a boss can fight. A raid rolls one, so the same boss is not the same fight every time.</summary>
    public sealed class HvtFightConfig
    {
        /// <summary>Wakes the boss's allies when it hunts the player.</summary>
        public const string CallPack = "call_pack";
        /// <summary>Draws the mutants of the area.</summary>
        public const string CallSwamp = "call_swamp";
        /// <summary>Faster, with more leaps, below half health.</summary>
        public const string Enrage = "enrage";
        /// <summary>Stops at a distance and fires bursts. Only for bosses with a shooting animation.</summary>
        public const string Rifle = "rifle";
        public static readonly string[] AllBehaviors = { CallPack, CallSwamp, Enrage, Rifle };

        /// <summary>Shown behind the boss's name.</summary>
        public string Label { get; set; } = string.Empty;
        public int Weight { get; set; } = 1;
        /// <summary>On top of the boss's own multipliers.</summary>
        public float HealthMultiplier { get; set; } = 1f;
        public float DamageMultiplier { get; set; } = 1f;
        public float SpeedMultiplier { get; set; } = 1f;
        /// <summary>Null keeps the boss's own guards, count or weapon.</summary>
        public List<string> GuardPrefabs { get; set; }
        public int? GuardCount { get; set; }
        public string RangedArchetype { get; set; }
        public List<string> Behaviors { get; set; } = new List<string>();
        /// <summary>Joins the fight when the boss drops below each of these shares of its health.</summary>
        public List<float> SummonAtHealth { get; set; } = new List<float>();
        public List<string> SummonPrefabs { get; set; } = new List<string>();
        public int SummonCount { get; set; }

        public bool Has(string behavior) => Behaviors != null && Behaviors.Contains(behavior);

        public HvtFightConfig Clone()
        {
            var copy = (HvtFightConfig)MemberwiseClone();
            copy.GuardPrefabs = GuardPrefabs == null ? null : CloneList.Values(GuardPrefabs);
            copy.Behaviors = CloneList.Values(Behaviors);
            copy.SummonAtHealth = CloneList.Values(SummonAtHealth);
            copy.SummonPrefabs = CloneList.Values(SummonPrefabs);
            return copy;
        }
    }

    public sealed class HvtBossConfig
    {
        /// <summary>Hangs back behind its dogs, howls for new ones, and charges in a straight line.</summary>
        public const string PackTrait = "pack_leader";
        /// <summary>Bear traps, and fire for whoever hides.</summary>
        public const string TrapsTrait = "trapper";
        /// <summary>Vanishes and comes from behind; faster when the player bleeds.</summary>
        public const string AmbushTrait = "ambusher";
        /// <summary>A squeal that robs the breath, and ground that bursts.</summary>
        public const string FilthTrait = "filth";
        /// <summary>Circles while it is watched, and shrieks for another.</summary>
        public const string StalkTrait = "stalker";
        /// <summary>Goes under the ground and comes up beneath the player.</summary>
        public const string BurrowTrait = "burrower";
        /// <summary>Lays eggs and changes places with its brood.</summary>
        public const string BroodTrait = "brood_mother";
        public static readonly string[] AllTraits = { PackTrait, TrapsTrait, AmbushTrait, FilthTrait, StalkTrait, BurrowTrait, BroodTrait };

        /// <summary>What its trophy is unlocked by. Empty for the sector's own boss, which goes by the sector.</summary>
        public string BossId { get; set; } = string.Empty;
        /// <summary>The chance of this boss against the sector's others.</summary>
        public int Weight { get; set; } = 1;
        /// <summary>The boss is one that the game itself put into the world under this name. It stays where it is.</summary>
        public string NativeCharacter { get; set; } = string.Empty;
        /// <summary>The boss and its guards leave this faction alone, and the other way round.</summary>
        public string AllyFactionId { get; set; } = string.Empty;
        public bool Campfire { get; set; }
        /// <summary>What this boss does in every fight, and no other boss.</summary>
        public List<string> Traits { get; set; } = new List<string>();
        public List<HvtFightConfig> Fights { get; set; } = new List<HvtFightConfig>();
        /// <summary>The fight this raid rolled. Set by HvtRosterPolicy.</summary>
        public HvtFightConfig Fight { get; set; } = new HvtFightConfig();
        public bool Enabled { get; set; } = true;
        public string BossName { get; set; } = "SECTOR COMMANDER";
        public string BossPrefab { get; set; } = "Villager";
        public bool RangedArmed { get; set; }
        public string RangedArchetype { get; set; } = "pistol";
        public float HealthMultiplier { get; set; } = 2.0f;
        public float DamageMultiplier { get; set; } = 1.25f;
        public List<string> GuardPrefabs { get; set; } = new List<string>();
        public int GuardCount { get; set; } = 2;
        public string DropTierId { get; set; } = "hvt_jackpot";
        public List<string> PreferredLandmarks { get; set; } = new List<string>();

        public HvtBossConfig Clone()
        {
            var copy = (HvtBossConfig)MemberwiseClone();
            copy.GuardPrefabs = CloneList.Values(GuardPrefabs);
            copy.PreferredLandmarks = CloneList.Values(PreferredLandmarks);
            copy.Traits = CloneList.Values(Traits);
            copy.Fights = CloneList.Deep(Fights, x => x.Clone());
            copy.Fight = Fight?.Clone() ?? new HvtFightConfig();
            return copy;
        }
    }

    public sealed class RaidGridObjectConfig
    {
        public string PresetName { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;

        public RaidGridObjectConfig Clone() => (RaidGridObjectConfig)MemberwiseClone();
    }

    public sealed class RaidAmbientCharacterConfig
    {
        public string PrefabName { get; set; } = string.Empty;
        public int TotalAcrossSector { get; set; }

        public RaidAmbientCharacterConfig Clone() => (RaidAmbientCharacterConfig)MemberwiseClone();
    }

    public sealed class RaidBorderVariantConfig
    {
        public List<string> South { get; set; } = new List<string>();
        public List<string> West { get; set; } = new List<string>();
        public List<string> North { get; set; } = new List<string>();
        public List<string> East { get; set; } = new List<string>();

        public RaidBorderVariantConfig Clone()
        {
            var copy = (RaidBorderVariantConfig)MemberwiseClone();
            copy.South = CloneList.Values(South);
            copy.West = CloneList.Values(West);
            copy.North = CloneList.Values(North);
            copy.East = CloneList.Values(East);
            return copy;
        }
    }

    public sealed class RaidMapLayoutConfig
    {
        public bool Enabled { get; set; }
        public int GridSide { get; set; } = 7;
        public int PlayableColMin { get; set; } = 2;
        public int PlayableColMax { get; set; } = 4;
        public int PlayableRowMin { get; set; } = 2;
        public int PlayableRowMax { get; set; } = 4;
        public bool UnsealPlayerBaseLocations { get; set; }
        public List<string> UnsealLocationIds { get; set; } = new List<string>();
        public List<string> MajorLocationPool { get; set; } = new List<string>();
        public List<string> StripNativeGridObjects { get; set; } = new List<string>();
        public List<RaidGridObjectConfig> GridObjects { get; set; } = new List<RaidGridObjectConfig>();
        public List<RaidAmbientCharacterConfig> AmbientCharacters { get; set; } = new List<RaidAmbientCharacterConfig>();
        public List<RaidBorderVariantConfig> BorderVariants { get; set; } = new List<RaidBorderVariantConfig>();
        public float BorderSkirtExtraMargin { get; set; } = 200f;

        public RaidMapLayoutConfig Clone()
        {
            var copy = (RaidMapLayoutConfig)MemberwiseClone();
            copy.UnsealLocationIds = CloneList.Values(UnsealLocationIds);
            copy.MajorLocationPool = CloneList.Values(MajorLocationPool);
            copy.StripNativeGridObjects = CloneList.Values(StripNativeGridObjects);
            copy.GridObjects = CloneList.Deep(GridObjects, x => x.Clone());
            copy.AmbientCharacters = CloneList.Deep(AmbientCharacters, x => x.Clone());
            copy.BorderVariants = CloneList.Deep(BorderVariants, x => x.Clone());
            return copy;
        }
    }

    public sealed class PoiDefenderGroupConfig
    {
        public string GroupId { get; set; } = string.Empty;
        public string LandmarkId { get; set; } = string.Empty;
        public string Role { get; set; } = "mutant";
        public List<string> Prefabs { get; set; } = new List<string>();
        public int MinCount { get; set; } = 1;
        public int MaxCount { get; set; } = 2;
        public bool RangedArmed { get; set; }
        public string RangedArchetype { get; set; } = "pistol";
        public string DropTierId { get; set; } = "mutant_drop";
        /// <summary>The share of raids in which anyone at all is at the landmark.</summary>
        public float PresenceChance { get; set; } = 0.5f;
        /// <summary>Two sides fight over the place. Nobody else is put there. Set by the war, never in the files.</summary>
        public bool IsFront { get; set; }
        /// <summary>Set by the war: whose men they are. Empty for the sector's faction.</summary>
        public string FactionId { get; set; } = string.Empty;

        public PoiDefenderGroupConfig Clone()
        {
            var copy = (PoiDefenderGroupConfig)MemberwiseClone();
            copy.Prefabs = CloneList.Values(Prefabs);
            return copy;
        }
    }

    /// <summary>A kind of group that may turn up at any place of a sector.</summary>
    public sealed class LandmarkGroupConfig
    {
        public string GroupId { get; set; } = string.Empty;
        /// <summary>"mutant", "scav" for the sector's faction, or "outsider".</summary>
        public string Role { get; set; } = "mutant";
        public List<string> Prefabs { get; set; } = new List<string>();
        public int MinCount { get; set; } = 1;
        public int MaxCount { get; set; } = 2;
        public int Weight { get; set; } = 1;
        /// <summary>Per raid. Zero for no limit.</summary>
        public int MaxGroups { get; set; }
        /// <summary>May also stand in a boss area, whose own creatures leave it alone.</summary>
        public bool NearBoss { get; set; }
        public bool RangedArmed { get; set; }
        public string RangedArchetype { get; set; } = "pistol";
        public string DropTierId { get; set; } = string.Empty;

        public LandmarkGroupConfig Clone()
        {
            var copy = (LandmarkGroupConfig)MemberwiseClone();
            copy.Prefabs = CloneList.Values(Prefabs);
            return copy;
        }
    }

    /// <summary>Random groups in place of the enemies the game always puts at the same spots.</summary>
    public sealed class LandmarkEncounterConfig
    {
        public bool Enabled { get; set; }
        public float PresenceChance { get; set; } = 0.45f;
        /// <summary>For places that never had anyone and hold no containers.</summary>
        public float SceneryPresenceChance { get; set; } = 0.12f;
        public int MinEnemies { get; set; }
        public int MaxEnemies { get; set; } = 20;
        public float SleepingShare { get; set; } = 0.25f;
        public float StandingShare { get; set; } = 0.25f;
        public List<LandmarkGroupConfig> Groups { get; set; } = new List<LandmarkGroupConfig>();

        public LandmarkEncounterConfig Clone()
        {
            var copy = (LandmarkEncounterConfig)MemberwiseClone();
            copy.Groups = CloneList.Deep(Groups, x => x.Clone());
            return copy;
        }
    }

    /// <summary>Which places keep the enemies the game itself puts there. Everywhere else they are removed.</summary>
    public sealed class NativeEncountersConfig
    {
        public List<string> BossSites { get; set; } = new List<string>();
        public List<string> SometimesSites { get; set; } = new List<string>();
        public float KeepNativeChance { get; set; } = 0.4f;
        /// <summary>The largest share of raids in which a "sometimes" site may be taken, by whomever.</summary>
        public float MaxOccupancy { get; set; } = 0.62f;

        public NativeEncountersConfig Clone()
        {
            var copy = (NativeEncountersConfig)MemberwiseClone();
            copy.BossSites = CloneList.Values(BossSites);
            copy.SometimesSites = CloneList.Values(SometimesSites);
            return copy;
        }
    }

    public sealed class FieldCacheConfig
    {
        public bool Enabled { get; set; }
        public int Count { get; set; }
        public string LootTierId { get; set; } = string.Empty;
        public string GuardRole { get; set; } = "scav";
        public List<string> GuardPrefabs { get; set; } = new List<string>();
        public int MinGuards { get; set; } = 1;
        public int MaxGuards { get; set; } = 2;
        public bool GuardsRangedArmed { get; set; }
        public string GuardsRangedArchetype { get; set; } = "pistol";
        public string GuardDropTierId { get; set; } = "scav_drop";

        public FieldCacheConfig Clone()
        {
            var copy = (FieldCacheConfig)MemberwiseClone();
            copy.GuardPrefabs = CloneList.Values(GuardPrefabs);
            return copy;
        }
    }

    /// <summary>The ground around one landmark that is always in the sector. In a running raid, as the war left it.</summary>
    public sealed class RaidAreaConfig
    {
        public string LandmarkId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>At first a faction, "mutants" or empty for nobody.</summary>
        public string Holder { get; set; } = string.Empty;
        public int Hold { get; set; } = 60;
        /// <summary>Never changes hands.</summary>
        public bool IsBase { get; set; }
        /// <summary>Only in a running raid.</summary>
        public string Rival { get; set; } = string.Empty;
        /// <summary>Only in a running raid: from whom it was just taken.</summary>
        public string TakenFrom { get; set; } = string.Empty;
        /// <summary>Only in a running raid: whose outpost the player has just burned.</summary>
        public string Burned { get; set; } = string.Empty;
        /// <summary>Only in a running raid: a fight between raids has left its traces.</summary>
        public bool Fought { get; set; }
        /// <summary>Only in a running raid: who lies there.</summary>
        public List<DarkwoodExtraction.Domain.Campaign.FallenMan> Fallen { get; set; } = new List<DarkwoodExtraction.Domain.Campaign.FallenMan>();

        public RaidAreaConfig Clone()
        {
            var copy = (RaidAreaConfig)MemberwiseClone();
            copy.Fallen = (Fallen ?? new List<DarkwoodExtraction.Domain.Campaign.FallenMan>()).FindAll(f => f != null).ConvertAll(f => f.Clone());
            return copy;
        }
    }

    public sealed class RaidDefinition
    {
        public string SectorId { get; set; } = "silent_forest";
        public string DisplayName { get; set; } = "SILENT FOREST";
        public string Description { get; set; } = string.Empty;
        public string BiomeTypeName { get; set; } = "forest";
        public int ExpectedChunkCount { get; set; } = 4;
        public int ThreatTier { get; set; } = 2;
        public string LootTierLabel { get; set; } = "STANDARD";
        public int UnlockMinStanding { get; set; }
        public int UnlockMinExtractions { get; set; }
        public List<string> UnlockRequiredFlags { get; set; } = new List<string>();
        /// <summary>A faction's base: a small map of its own, for visits and for raids on it.</summary>
        public bool IsBase { get; set; }
        /// <summary>What the locked crate of a base holds.</summary>
        public string BaseArmoryTierId { get; set; } = string.Empty;
        /// <summary>The buildings of a base. Never changed, so that copies share it.</summary>
        public CompoundConfig Compound { get; set; }
        /// <summary>The key used up by deploying here. Empty means that none is needed.</summary>
        public string EntryKeyTypeId { get; set; } = string.Empty;
        public string HomeFactionId { get; set; } = string.Empty;
        public List<string> RivalFactionIds { get; set; } = new List<string>();
        public VaultDefinitionConfig Vault { get; set; } = new VaultDefinitionConfig();
        public KeyDropConfig KeyDrops { get; set; } = new KeyDropConfig();
        public string StandardLootTierId { get; set; } = "forest_standard";
        public string HighValueLootTierId { get; set; } = "forest_high_value";
        public List<string> SealedTransitionLocations { get; set; } = new List<string>();
        public RaidMapLayoutConfig MapLayout { get; set; }
        public List<string> HotZoneLandmarks { get; set; } = new List<string>();
        public int HotZoneHighValueWeight { get; set; } = 55;
        public int OutskirtsHighValueWeight { get; set; } = 20;
        public float HotZoneKeyChanceMultiplier { get; set; } = 1.5f;
        public int MaxPlannedClashes { get; set; } = 1;
        public List<PoiDefenderGroupConfig> PoiDefenders { get; set; } = new List<PoiDefenderGroupConfig>();
        public LandmarkEncounterConfig LandmarkEncounters { get; set; } = new LandmarkEncounterConfig();
        /// <summary>What the factions fight over.</summary>
        public List<RaidAreaConfig> Territory { get; set; } = new List<RaidAreaConfig>();
        public FieldCacheConfig FieldCaches { get; set; } = new FieldCacheConfig();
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
        public int NativeNightMinute { get; set; } = 1080;
        public float LastTransmissionTriggerElapsedSeconds { get; set; } = 330f;
        public string LastTransmissionLootTierId { get; set; } = "transmission_cache";
        public List<string> LastTransmissionGuards { get; set; } = new List<string> { "DogMutated", "ChomperRed" };
        public ShortcutExtractConfig ShortcutExtract { get; set; } = new ShortcutExtractConfig();
        public int MaxDaytimePatrolGroups { get; set; } = 4;
        public List<DaytimePatrolGroupConfig> DaytimePatrols { get; set; } = new List<DaytimePatrolGroupConfig>();
        /// <summary>The sector's own boss. In a running raid, the one that was rolled.</summary>
        public HvtBossConfig HvtBoss { get; set; } = new HvtBossConfig();
        /// <summary>Bosses that may take the place of the sector's own.</summary>
        public List<HvtBossConfig> OtherHvtBosses { get; set; } = new List<HvtBossConfig>();
        /// <summary>A second boss that always lives at the same place. No target for contracts. Null without one.</summary>
        public HvtBossConfig ResidentBoss { get; set; }
        public int MaxActivePursuers { get; set; } = 5;
        public float RecurringPursuitIntervalSeconds { get; set; } = 60f;
        public List<NightfallWaveConfig> NightfallWaves { get; set; } = new List<NightfallWaveConfig>();

        /// <summary>A fully independent copy, so that a raid can be adjusted without changing the catalog.</summary>
        public RaidDefinition Clone()
        {
            var copy = (RaidDefinition)MemberwiseClone();
            copy.UnlockRequiredFlags = CloneList.Values(UnlockRequiredFlags);
            copy.RivalFactionIds = CloneList.Values(RivalFactionIds);
            copy.Vault = Vault?.Clone();
            copy.KeyDrops = KeyDrops?.Clone();
            copy.SealedTransitionLocations = CloneList.Values(SealedTransitionLocations);
            copy.MapLayout = MapLayout?.Clone();
            copy.HotZoneLandmarks = CloneList.Values(HotZoneLandmarks);
            copy.PoiDefenders = CloneList.Deep(PoiDefenders, x => x.Clone());
            copy.LandmarkEncounters = LandmarkEncounters?.Clone();
            copy.Territory = CloneList.Deep(Territory, x => x.Clone());
            copy.FieldCaches = FieldCaches?.Clone();
            copy.LastTransmissionGuards = CloneList.Values(LastTransmissionGuards);
            copy.ShortcutExtract = ShortcutExtract?.Clone();
            copy.DaytimePatrols = CloneList.Deep(DaytimePatrols, x => x.Clone());
            copy.HvtBoss = HvtBoss?.Clone();
            copy.OtherHvtBosses = CloneList.Deep(OtherHvtBosses, x => x.Clone());
            copy.ResidentBoss = ResidentBoss?.Clone();
            copy.NightfallWaves = CloneList.Deep(NightfallWaves, x => x.Clone());
            return copy;
        }
    }

    public sealed class RaidsCatalogConfig
    {
        public int Version { get; set; } = 2;
        public NativeEncountersConfig NativeEncounters { get; set; } = new NativeEncountersConfig();
        public List<RaidDefinition> Raids { get; set; } = new List<RaidDefinition>();
    }

    public sealed class ExtractionPointInfo
    {
        public string Id { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public ExtractionPointKind Kind { get; set; } = ExtractionPointKind.StandardRadio;
        public bool RequiresConsumable { get; set; }
        public string RequirementSummary { get; set; } = string.Empty;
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
        /// <summary>By the player.</summary>
        public bool Looted { get; set; }
        /// <summary>A group got there first. Empty while it is untouched.</summary>
        public string TakenBy { get; set; } = string.Empty;
        public string LandmarkName { get; set; } = string.Empty;
        public float WorldX { get; set; }
        public float WorldZ { get; set; }
        public float DistanceFromPlayer { get; set; }
        public float BearingDegrees { get; set; }
        public float BannerRemainingSeconds { get; set; }
        public float SecondsUntilTrigger { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class HvtIntelState
    {
        public bool Active { get; set; }
        public bool Defeated { get; set; }
        public string BossName { get; set; } = string.Empty;
        public string ApproximateArea { get; set; } = string.Empty;
        public float ApproximateBearingDegrees { get; set; }
        public string CardinalHint { get; set; } = string.Empty;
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
        public string ContractToastText { get; set; } = string.Empty;
        public float ContractToastRemainingSeconds { get; set; }
        public int SessionKills { get; set; }
        public bool ShortcutAvailable { get; set; }
        public HvtIntelState HvtIntel { get; set; } = new HvtIntelState();
        public VaultHudState Vault { get; set; } = new VaultHudState();
        public bool EmergencyTreatmentReady { get; set; }
        public bool EmergencyTreatmentTriggered { get; set; }
        public bool BoundaryDamageActive { get; set; }
        public List<ExtractionPointInfo> Extracts { get; set; } = new List<ExtractionPointInfo>();
        public TransmissionState LastTransmission { get; set; } = new TransmissionState();
        public List<TransmissionState> Transmissions { get; set; } = new List<TransmissionState>();
        public string ActiveConditionName { get; set; } = string.Empty;
    }

    public sealed class VaultHudState
    {
        public bool Present { get; set; }
        public VaultLifecycleState State { get; set; }
        public string VaultId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string KeyTypeId { get; set; } = string.Empty;
        public string KeyDisplayName { get; set; } = string.Empty;
        public string ApproximateArea { get; set; } = string.Empty;
        public string CardinalHint { get; set; } = string.Empty;
        public float ApproximateBearingDegrees { get; set; }
        public float UnlockProgress01 { get; set; }
        public float UnlockRemainingSeconds { get; set; }
        public bool PlayerHasKey { get; set; }
        public bool KeyInSecurePouch { get; set; }
    }

    public sealed class NativeItemReference
    {
        public string ContainerKind { get; set; } = string.Empty;
        public int SlotIndex { get; set; }
        public string InstanceId { get; set; } = string.Empty;
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; }
        public bool IsActiveOrEquipped { get; set; }
        public bool NativeIsFirearm { get; set; }
        public bool NativeIsMelee { get; set; }
        public bool NativeIsRecipe { get; set; }
        public bool NativeIsWorkbenchUpgrade { get; set; }
    }

    public sealed class LootPopulationResult
    {
        public int PlacedCount { get; set; }
        public int RejectedCount { get; set; }
        public bool Success { get { return PlacedCount > 0 && RejectedCount == 0; } }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class ContentCatalog
    {
        public ItemCatalogConfig Items { get; set; } = new ItemCatalogConfig();
        public TraderCatalogConfig Trader { get; set; } = new TraderCatalogConfig();
        public MerchantsCatalogConfig Merchants { get; set; } = new MerchantsCatalogConfig();
        public UpgradesCatalogConfig Upgrades { get; set; } = new UpgradesCatalogConfig();
        public ContractsCatalogConfig Contracts { get; set; } = new ContractsCatalogConfig();
        public QuestlinesCatalogConfig Questlines { get; set; } = new QuestlinesCatalogConfig();
        public RecipesWhitelistConfig Recipes { get; set; } = new RecipesWhitelistConfig();
        public LootTableConfig Loot { get; set; } = new LootTableConfig();
        public RaidsCatalogConfig Raids { get; set; } = new RaidsCatalogConfig();
        /// <summary>One small map for each faction. Not among the sectors, so nothing that goes through those meets them.</summary>
        public RaidsCatalogConfig Bases { get; set; } = new RaidsCatalogConfig();
        public BalanceConfig Balance { get; set; } = new BalanceConfig();
        public DarkwoodExtraction.Domain.Services.HideoutVisualsConfig HideoutVisuals { get; set; } = new DarkwoodExtraction.Domain.Services.HideoutVisualsConfig();
        public DarkwoodExtraction.Domain.Services.FurnitureCatalogConfig Furniture { get; set; } = new DarkwoodExtraction.Domain.Services.FurnitureCatalogConfig();
        public DarkwoodExtraction.Domain.Services.MessConfig Mess { get; set; } = new DarkwoodExtraction.Domain.Services.MessConfig();
        /// <summary>Null without weapon_parts.json: nothing can be fitted.</summary>
        public DarkwoodExtraction.Domain.Services.WeaponPartsConfig WeaponParts { get; set; }
        /// <summary>Null without arms.json: every gunman has the plain pistol or shotgun.</summary>
        public DarkwoodExtraction.Domain.Services.ArmsConfig Arms { get; set; }
        public DarkwoodExtraction.Domain.Services.TeamConfig Team { get; set; } = new DarkwoodExtraction.Domain.Services.TeamConfig();

        private Dictionary<string, ItemCatalogEntry> _itemIndex;
        private Dictionary<string, MerchantProfileConfig> _merchantIndex;
        private Dictionary<string, HideoutUpgradeDefinition> _upgradeIndex;
        private Dictionary<string, ContractDefinition> _contractIndex;

        public void RebuildIndexes()
        {
            if (Team != null)
                Team.Catalog = this;
            _itemIndex = new Dictionary<string, ItemCatalogEntry>(StringComparer.Ordinal);
            if (Items?.Items != null)
            {
                foreach (var item in Items.Items)
                {
                    if (!string.IsNullOrEmpty(item?.TypeId))
                        _itemIndex[item.TypeId] = item;
                }
            }

            _merchantIndex = new Dictionary<string, MerchantProfileConfig>(StringComparer.OrdinalIgnoreCase);
            if (Merchants?.Merchants != null)
            {
                foreach (var m in Merchants.Merchants)
                {
                    if (!string.IsNullOrEmpty(m?.MerchantId))
                        _merchantIndex[m.MerchantId] = m;
                }
            }

            _upgradeIndex = new Dictionary<string, HideoutUpgradeDefinition>(StringComparer.OrdinalIgnoreCase);
            if (Upgrades?.Upgrades != null)
            {
                foreach (var u in Upgrades.Upgrades)
                {
                    if (!string.IsNullOrEmpty(u?.UpgradeId))
                        _upgradeIndex[u.UpgradeId] = u;
                }
            }

            _contractIndex = new Dictionary<string, ContractDefinition>(StringComparer.OrdinalIgnoreCase);
            if (Contracts?.Contracts != null)
            {
                foreach (var c in Contracts.Contracts)
                {
                    if (!string.IsNullOrEmpty(c?.ContractId))
                        _contractIndex[c.ContractId] = c;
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

        public MerchantProfileConfig FindMerchant(string merchantId)
        {
            if (string.IsNullOrEmpty(merchantId))
                return null;
            if (_merchantIndex == null)
                RebuildIndexes();
            return _merchantIndex.TryGetValue(merchantId, out var entry) ? entry : null;
        }

        public HideoutUpgradeDefinition FindUpgrade(string upgradeId)
        {
            if (string.IsNullOrEmpty(upgradeId))
                return null;
            if (_upgradeIndex == null)
                RebuildIndexes();
            return _upgradeIndex.TryGetValue(upgradeId, out var entry) ? entry : null;
        }

        public ContractDefinition FindContract(string contractId)
        {
            if (string.IsNullOrEmpty(contractId))
                return null;
            if (_contractIndex == null)
                RebuildIndexes();
            return _contractIndex.TryGetValue(contractId, out var entry) ? entry : null;
        }

        /// <summary>Null for an ordinary sector.</summary>
        public RaidDefinition FindBase(string sectorId)
        {
            return Bases?.Raids?.Find(b => b != null && string.Equals(b.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));
        }

        public RaidDefinition FindBaseOf(string factionId)
        {
            return Bases?.Raids?.Find(b => b != null && string.Equals(b.HomeFactionId, factionId, StringComparison.OrdinalIgnoreCase));
        }

        public RaidDefinition FindRaid(string sectorId)
        {
            var own = FindBase(sectorId);
            if (own != null)
                return own;
            if (Raids?.Raids == null)
                return null;
            foreach (var r in Raids.Raids)
            {
                if (string.Equals(r?.SectorId, sectorId, StringComparison.OrdinalIgnoreCase))
                    return r;
            }
            return Raids.Raids.Count > 0 ? Raids.Raids[0] : null;
        }
    }
}
