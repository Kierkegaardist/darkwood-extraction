using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Economy
{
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
        public int MaxStack { get; set; } = 1;
        public bool Sellable { get; set; } = true;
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
        public int WorkbenchLevel { get; set; }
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
        public List<LootEntryConfig> Entries { get; set; } = new List<LootEntryConfig>();
    }

    public sealed class LootTableConfig
    {
        public int Version { get; set; } = 1;
        public int StandardContainerWeight { get; set; } = 75;
        public int HighValueContainerWeight { get; set; } = 25;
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

    public sealed class BalanceConfig
    {
        public int Version { get; set; } = 1;
        public int StarterCredits { get; set; } = 250;
        public int MinimumViableKitCost { get; set; } = 100;
        public int StashCapacity { get; set; } = 54;
        public int PlayerInventoryCapacity { get; set; } = 12;
        public int HotbarCapacity { get; set; } = 6;
        public int MaxCompletedRunHistory { get; set; } = 50;
        public float SectorBoundaryGraceSeconds { get; set; } = 8f;
        public float SectorDamagePerSecond { get; set; } = 6f;
        public float SectorDamageEscalationPerSecond { get; set; } = 1.5f;
        public float DeathSettlementDelaySeconds { get; set; } = 1.5f;
        public float AbandonStandingPenalty { get; set; }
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
