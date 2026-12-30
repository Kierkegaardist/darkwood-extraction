using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Economy
{
    /// <summary>For cloning configuration: a missing list stays missing, and every other one becomes independent.</summary>
    internal static class CloneList
    {
        public static List<T> Values<T>(List<T> source)
        {
            return source == null ? null : new List<T>(source);
        }

        public static List<T> Deep<T>(List<T> source, Func<T, T> clone) where T : class
        {
            return source?.ConvertAll(x => x == null ? null : clone(x));
        }
    }

    public sealed class ItemCatalogEntry
    {
        public string TypeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public int BaseBuyPrice { get; set; }
        public int BaseSellPrice { get; set; }
        public bool HasAmmo { get; set; }
        public int MaxAmmo { get; set; }
        public int AmmoValueEach { get; set; }
        public float NominalDurability { get; set; } = 100f;
        public bool IgnoreDurabilityInValue { get; set; }
        public bool IsMeleeWeapon { get; set; }
        public int MaxStack { get; set; } = 1;
        public bool Sellable { get; set; } = true;
        public int EssenceValue { get; set; }
        /// <summary>For a magazine: its rounds, and what they are when it is opened.</summary>
        public int MagazineRounds { get; set; }
        public string LooseTypeId { get; set; } = string.Empty;
    }

    public sealed class ItemCatalogConfig
    {
        public int Version { get; set; } = 1;
        public List<ItemCatalogEntry> Items { get; set; } = new List<ItemCatalogEntry>();
    }

    public sealed class TraderOfferEntry
    {
        public string TypeId { get; set; } = string.Empty;
        public int MinStanding { get; set; }
        public int BuyPriceOverride { get; set; }
        public int BundleAmount { get; set; } = 1;
        public int InitialAmmo { get; set; }
        public float InitialDurability { get; set; } = -1f;
        public string Note { get; set; } = string.Empty;
        /// <summary>The offer is only for campaigns with this unlock flag. Empty means no condition.</summary>
        public string RequiredFlag { get; set; } = string.Empty;
    }

    public sealed class TraderCatalogConfig
    {
        public int Version { get; set; } = 1;
        public string TraderName { get; set; } = "THE WOLFMAN";
        public string ActiveMerchantId { get; set; } = "wolfman";
        public string RotationNote { get; set; } = "ROTATING MERCHANT — ACTIVE: THE WOLFMAN";
        public float DefaultSellMultiplier { get; set; } = 1.0f;
        public int StandingPerExtraction { get; set; } = 1;
        public int StandingBonusLastTransmission { get; set; } = 1;
        public int StandingBonusNightExtraction { get; set; } = 1;
        public List<TraderOfferEntry> Offers { get; set; } = new List<TraderOfferEntry>();
    }

    public sealed class MerchantProfileConfig
    {
        public string MerchantId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string PrefabPath { get; set; } = string.Empty;
        public string RoleTag { get; set; } = string.Empty;
        public string Greeting { get; set; } = string.Empty;
        public List<string> SpecialtyCategories { get; set; } = new List<string>();
        public float SpecialtySellMultiplier { get; set; } = 1.15f;
        public List<TraderOfferEntry> Offers { get; set; } = new List<TraderOfferEntry>();
    }

    public sealed class MerchantsCatalogConfig
    {
        public int Version { get; set; } = 1;
        public int RadioCallInCost { get; set; } = 150;
        public List<string> RotationOrder { get; set; } = new List<string>();
        public List<MerchantProfileConfig> Merchants { get; set; } = new List<MerchantProfileConfig>();
    }

    public sealed class UpgradeLevelCost
    {
        public int Level { get; set; }
        public int Credits { get; set; }
        public string Description { get; set; } = string.Empty;
        public List<RecipeIngredientSpec> Materials { get; set; } = new List<RecipeIngredientSpec>();
        public int BackpackSlots { get; set; }
        public int HotbarSlots { get; set; }
        public int StashSlots { get; set; }
        public int SecurePouchSlots { get; set; }
        public float BonusHealth { get; set; }
        public float BonusStamina { get; set; }
        public int WorkbenchLevel { get; set; }
        public float RepairDiscount { get; set; }
        public float TransmissionLeadSeconds { get; set; }
        public bool UnlockCallIn { get; set; }
        public bool AutoHealInHideout { get; set; }
    }

    public sealed class HideoutUpgradeDefinition
    {
        public string UpgradeId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public int MinLevel { get; set; }
        public int MaxLevel { get; set; } = 3;
        public List<UpgradeLevelCost> Levels { get; set; } = new List<UpgradeLevelCost>();
    }

    public sealed class UpgradesCatalogConfig
    {
        public int Version { get; set; } = 1;
        public List<HideoutUpgradeDefinition> Upgrades { get; set; } = new List<HideoutUpgradeDefinition>();
    }

    public enum ContractObjectiveKind
    {
        DeliverItems = 0,
        ExtractSector = 1,
        EliminateAny = 2,
        EliminateScavs = 3,
        EliminateMutants = 4,
        EliminateHvt = 5,
        LootLastTransmission = 6,
        ExtractNightfall = 7,
        OpenVault = 8,
        ExtractShortcut = 9,
        LootFieldCache = 10,
        SurviveSiege = 11,
        SurviveSiegePowered = 12
    }

    public sealed class ContractDefinition
    {
        public string ContractId { get; set; } = string.Empty;
        public string IssuerMerchantId { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public ContractObjectiveKind Kind { get; set; }
        public string SectorId { get; set; } = string.Empty;
        public string TargetItemTypeId { get; set; } = string.Empty;
        public int TargetCount { get; set; } = 1;
        public int MinStanding { get; set; }
        public int RewardCredits { get; set; }
        public int RewardStanding { get; set; }
        public string BonusItemTypeId { get; set; } = string.Empty;
        public int BonusItemAmount { get; set; }
        public bool PersistProgressOnDeath { get; set; } = true;
        public bool OneTime { get; set; }
        public string GrantsFlag { get; set; } = string.Empty;
        public List<string> RequiredFlags { get; set; } = new List<string>();
    }

    public sealed class VaultGuaranteedDropSpec
    {
        public string TypeId { get; set; } = string.Empty;
        public int MinAmount { get; set; } = 1;
        public int MaxAmount { get; set; } = 1;
        public int MinAmmo { get; set; }
        public int MaxAmmo { get; set; }
        public float MinDurabilityFraction { get; set; } = 0.75f;
        public float MaxDurabilityFraction { get; set; } = 1.0f;

        public VaultGuaranteedDropSpec Clone() => (VaultGuaranteedDropSpec)MemberwiseClone();
    }

    public sealed class VaultDefinitionConfig
    {
        public bool Enabled { get; set; }
        public string VaultId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string KeyTypeId { get; set; } = string.Empty;
        public string LootTierId { get; set; } = string.Empty;
        public float UnlockChannelSeconds { get; set; } = 3.0f;
        public float UnlockAlertRadius { get; set; } = 900f;
        public List<string> PreferredLandmarks { get; set; } = new List<string>();
        public List<VaultGuaranteedDropSpec> GuaranteedItems { get; set; } = new List<VaultGuaranteedDropSpec>();

        public VaultDefinitionConfig Clone()
        {
            var copy = (VaultDefinitionConfig)MemberwiseClone();
            copy.PreferredLandmarks = CloneList.Values(PreferredLandmarks);
            copy.GuaranteedItems = CloneList.Deep(GuaranteedItems, x => x.Clone());
            return copy;
        }
    }

    public sealed class KeyDropConfig
    {
        public string OwnSectorKeyTypeId { get; set; } = string.Empty;
        public string NextSectorKeyTypeId { get; set; } = string.Empty;
        public float HvtOwnKeyChance { get; set; } = 0.35f;
        public float HvtNextKeyChance { get; set; } = 0.10f;
        public float LastTransmissionOwnKeyChance { get; set; } = 0.20f;
        public float HighValueContainerOwnKeyChance { get; set; } = 0.005f;
        public int MaxContainerKeysPerRaid { get; set; } = 1;

        public KeyDropConfig Clone() => (KeyDropConfig)MemberwiseClone();
    }

    public sealed class ContractsCatalogConfig
    {
        public int Version { get; set; } = 1;
        public int MaxActiveContracts { get; set; } = 3;
        public int RerollCost { get; set; } = 50;
        public List<ContractDefinition> Contracts { get; set; } = new List<ContractDefinition>();
    }

    /// <summary>One step of a questline: a contract with an essence reward on top.</summary>
    public sealed class QuestlineStepDefinition
    {
        public ContractDefinition Contract { get; set; } = new ContractDefinition();
        public int RewardRawEssence { get; set; }
    }

    public sealed class QuestlineDefinition
    {
        public string MerchantId { get; set; } = string.Empty;
        public List<QuestlineStepDefinition> Steps { get; set; } = new List<QuestlineStepDefinition>();
    }

    public sealed class QuestlinesCatalogConfig
    {
        public int Version { get; set; } = 1;
        public List<QuestlineDefinition> Questlines { get; set; } = new List<QuestlineDefinition>();
    }

    public sealed class RecipeIngredientSpec
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
        public float DurabilityFraction { get; set; } = 1.0f;
    }

    public sealed class RecipeOutputSpec
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
        public int InitialAmmo { get; set; }
    }

    public sealed class RecipeWhitelistEntry
    {
        public string OutputTypeId { get; set; } = string.Empty;
        public int OutputAmount { get; set; } = 1;
        public int InitialAmmo { get; set; }
        public bool RequiresWorkbench { get; set; }
        public int WorkbenchLevel { get; set; } = 1;
        public bool ExplicitlyApprovedProgressionReward { get; set; }
        public List<RecipeIngredientSpec> Ingredients { get; set; } = new List<RecipeIngredientSpec>();
        public List<RecipeOutputSpec> SecondaryOutputs { get; set; } = new List<RecipeOutputSpec>();
    }

    public sealed class RecipesWhitelistConfig
    {
        public int Version { get; set; } = 1;
        public int PinnedWorkbenchLevel { get; set; } = 2;
        public bool AllowNativeRepair { get; set; } = true;
        public List<RecipeWhitelistEntry> Recipes { get; set; } = new List<RecipeWhitelistEntry>();
    }

    public sealed class LootEntryConfig
    {
        public string TypeId { get; set; } = string.Empty;
        public int Weight { get; set; } = 1;
        public int MinAmount { get; set; } = 1;
        public int MaxAmount { get; set; } = 1;
        public int MinAmmo { get; set; }
        public int MaxAmmo { get; set; }
        public float MinDurabilityFraction { get; set; } = 0.6f;
        public float MaxDurabilityFraction { get; set; } = 1.0f;
    }

    public sealed class LootTierConfig
    {
        public string TierId { get; set; } = string.Empty;
        public int MinRolls { get; set; } = 1;
        public int MaxRolls { get; set; } = 3;
        /// <summary>Chance of each further stack after MinRolls, up to MaxRolls. At 0 every number between the two is as likely.</summary>
        public float ExtraRollChance { get; set; }
        /// <summary>Enemies only: how often one leaves anything at all. Bosses always do.</summary>
        public float DropChance { get; set; } = 1f;
        /// <summary>Enemies only: the loot is in the body, without a backpack.</summary>
        public bool InBody { get; set; }
        public List<LootEntryConfig> Entries { get; set; } = new List<LootEntryConfig>();
    }

    /// <summary>Containers that hold what they are made for.</summary>
    public sealed class ContainerKindConfig
    {
        /// <summary>Darkwood's own name for them, the same in every language.</summary>
        public string ObjectName { get; set; } = string.Empty;
        public string TierId { get; set; } = string.Empty;
        public float EmptyChance { get; set; }
    }

    public sealed class LootTableConfig
    {
        public int Version { get; set; } = 1;
        public int StandardContainerWeight { get; set; } = 75;
        public int HighValueContainerWeight { get; set; } = 25;
        /// <summary>Share of the containers in the world that hold nothing.</summary>
        public float ContainerEmptyChance { get; set; } = 0.35f;
        /// <summary>How far one raid's own chance may lie from the configured one, either way.</summary>
        public float ContainerEmptyRaidSpread { get; set; } = 0.1f;
        /// <summary>How far one place's own chance may lie from the raid's, either way.</summary>
        public float ContainerEmptyPlaceSpread { get; set; } = 0.15f;
        /// <summary>Share of the places nobody has searched yet.</summary>
        public float RichPlaceChance { get; set; }
        /// <summary>Chance that a container is empty in such a place.</summary>
        public float RichPlaceEmptyChance { get; set; } = 0.25f;
        /// <summary>Overrides ContainerEmptyChance by sector id.</summary>
        public Dictionary<string, float> ContainerEmptyChanceBySector { get; set; } = new Dictionary<string, float>();
        public List<ContainerKindConfig> ContainerKinds { get; set; } = new List<ContainerKindConfig>();
        /// <summary>What an empty container may hold after all: building material, by sector id.</summary>
        public string SalvageTierId { get; set; } = string.Empty;
        public Dictionary<string, float> SalvageChanceBySector { get; set; } = new Dictionary<string, float>();
        /// <summary>
        /// Chance that a group which rests at a place has taken something out of a container that stands empty there.
        /// </summary>
        public float ClearedContainerLootChance { get; set; } = 0.5f;
        /// <summary>Share of the native loose items that is replaced. The rest is removed.</summary>
        public float LooseItemKeepChance { get; set; } = 0.5f;
        /// <summary>How far one raid's own enemy drop chance may lie from the tier's, either way.</summary>
        public float EnemyDropRaidSpread { get; set; } = 0.08f;
        /// <summary>Chance of one high-value item in a backpack dropped at night. Bosses always have it.</summary>
        public float NightBonusChance { get; set; } = 0.3f;
        public List<LootTierConfig> Tiers { get; set; } = new List<LootTierConfig>();
    }

    public sealed class StarterItemSpec
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; } = 1;
        public int Ammo { get; set; }
        public float DurabilityFraction { get; set; } = 1.0f;
        public bool PutInHotbar { get; set; }
        public int PreferredSlot { get; set; } = -1;
    }

    public sealed class InsuranceConfig
    {
        public bool Enabled { get; set; } = true;
        public int FeePercent { get; set; } = 15;
        public int MinimumFee { get; set; } = 40;
        public int RecoveryPercent { get; set; } = 65;
        public int MaturesAfterOperations { get; set; } = 1;
    }

    public sealed class BalanceConfig
    {
        public int Version { get; set; } = 2;
        public int StarterCredits { get; set; } = 400;
        public int MinimumViableKitCost { get; set; } = 150;
        public int StashCapacity { get; set; } = 44;
        public int PlayerInventoryCapacity { get; set; } = 12;
        public int HotbarCapacity { get; set; } = 3;
        public int SecurePouchCapacity { get; set; } = 1;
        public int MaxCompletedRunHistory { get; set; } = 50;
        public float SectorBoundaryGraceSeconds { get; set; } = 8f;
        public float SectorDamagePerSecond { get; set; } = 6f;
        public float SectorDamageEscalationPerSecond { get; set; } = 1.5f;
        public float DeathSettlementDelaySeconds { get; set; } = 1.5f;
        public float AbandonStandingPenalty { get; set; }
        public InsuranceConfig Insurance { get; set; } = new InsuranceConfig();
        public List<StarterItemSpec> StarterLoadout { get; set; } = new List<StarterItemSpec>();
        public List<StarterItemSpec> StarterStash { get; set; } = new List<StarterItemSpec>();
        public List<StarterItemSpec> RecoveryKit { get; set; } = new List<StarterItemSpec>();
    }

    public sealed class TradeResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int CreditsDelta { get; set; }
        public int NewCredits { get; set; }
        public long NewCampaignRevision { get; set; }

        public static TradeResult Ok(int creditsDelta, int newCredits, long newRevision, string message)
        {
            return new TradeResult
            {
                Success = true,
                CreditsDelta = creditsDelta,
                NewCredits = newCredits,
                NewCampaignRevision = newRevision,
                Message = message
            };
        }

        public static TradeResult Fail(string message, int currentCredits = 0, long currentRevision = 0)
        {
            return new TradeResult
            {
                Success = false,
                Message = message,
                NewCredits = currentCredits,
                NewCampaignRevision = currentRevision
            };
        }
    }

    public sealed class RecoveryEligibilityResult
    {
        public bool Eligible { get; set; }
        public int AvailableCredits { get; set; }
        public int LiquidatableValue { get; set; }
        public int CombinedLiquidity => AvailableCredits + LiquidatableValue;
        public int Threshold { get; set; }
        public bool HasActiveRecoveryKit { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public sealed class EconomyValidationIssue
    {
        public string Rule { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public float NetProfit { get; set; }

        public override string ToString() => $"[{Rule}] {Detail} (net: {NetProfit:+0.##;-0.##;0})";
    }
}
