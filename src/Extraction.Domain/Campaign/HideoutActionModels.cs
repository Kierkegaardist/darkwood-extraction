using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;

namespace DarkwoodExtraction.Domain.Campaign
{
    public enum HideoutActionKind
    {
        None = 0,
        ToggleGenerator = 1,
        RefuelGenerator = 2,
        RadioCallIn = 3,
        PoweredCraft = 4,
        PoweredRepair = 5,
        PrepareEmergencyTreatment = 6,
        CookEssenceBatch = 7,
        UnlockPerk = 8,
        BarricadeFixture = 9,
        RebuildDoor = 10,
        RepairFixture = 11,
        DismantleFortification = 12,
        PlaceTrap = 13,
        DisarmTrap = 14,
        PoweredWeaponUpgrade = 15,
        SortStash = 16,
        SaveLoadoutPreset = 17,
        EquipLoadoutPreset = 18,
        SawLogs = 19,
        PurgeSkills = 20,
        CookAllEssence = 21
    }

    public sealed class TrapPlacementRequest
    {
        public DarkwoodExtraction.Domain.Raids.NativeItemReference Source { get; set; }
        public float WorldX { get; set; }
        public float WorldY { get; set; }
        public float WorldZ { get; set; }
        public float RotationY { get; set; }
    }

    public enum HideoutPerkBranch
    {
        Survivor = 0,
        Scavenger = 1,
        Engineer = 2,
        Combat = 3,
        Command = 4
    }

    public sealed class HideoutPerkDefinition
    {
        public string SkillId { get; set; } = string.Empty;
        public string BranchId { get; set; } = string.Empty;
        public HideoutPerkBranch Branch { get; set; }
        public string BranchDisplayName { get; set; } = string.Empty;
        public int Rank { get; set; }
        public int Tier { get; set; } = 1;
        public int Column { get; set; } = 1;
        public int Row { get; set; }
        public List<string> PrerequisiteIds { get; set; } = new List<string>();
        public string IconSpriteName { get; set; } = string.Empty;
        public string ShortTag { get; set; } = string.Empty;
        public string ActiveHotkey { get; set; } = string.Empty;
        public bool IsCapstone { get; set; }
        public string LegacyBranchId { get; set; } = string.Empty;
        public int LegacyRank { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int CookedEssenceCost { get; set; }
        public bool ActiveInM4A { get; set; } = true;
        public string FutureNote { get; set; } = string.Empty;
    }

    public sealed class HideoutPerkModifiers
    {
        public static HideoutPerkModifiers Default => new HideoutPerkModifiers();

        // Legacy & core modifiers
        public float BonusMaxStamina { get; set; }
        public float StaminaRegenMultiplier { get; set; } = 1f;
        public float EmergencyTriggerHealthFraction { get; set; } = 0.35f;
        public float EmergencyHealFraction { get; set; } = 0.50f;
        public float VaultUnlockDurationDeltaSeconds { get; set; }
        public float ExtractionDurationDeltaSeconds { get; set; }
        public float LastTransmissionLeadBonusSeconds { get; set; }
        public float FuelCostMultiplier { get; set; } = 1f;
        public int BonusGeneratorCapacity { get; set; }
        public float BarricadeHpMultiplier { get; set; } = 1f;
        public float SiegeFuelDrainMultiplier { get; set; } = 1f;
        public bool EmergencyCuresAndRestoresStamina { get; set; }
        /// <summary>Added to the high-value container weight of the loot table.</summary>
        public int BonusHighValueContainerWeight { get; set; }
        /// <summary>The share of its maximum that every standing barricade regains after a siege victory.</summary>
        public float PostSiegeBarricadeRepairFraction { get; set; }

        // Body
        public float BonusMaxHealth { get; set; }
        public float IncomingDamageMultiplier { get; set; } = 1f;
        public float SprintDrainMultiplier { get; set; } = 1f;
        public float RunSpeedMultiplier { get; set; } = 1f;
        public float WalkSpeedMultiplier { get; set; } = 1f;
        public float DodgeStaminaMultiplier { get; set; } = 1f;
        public float BleedDamageMultiplier { get; set; } = 1f;
        public float BonusPoisonResistance { get; set; }
        public float HealthRegenMultiplier { get; set; } = 1f;
        public float AcidBloodReflectDamage { get; set; }
        public bool ActiveAdrenalineUnlocked { get; set; }

        // Combat
        public float MeleeDamageMultiplier { get; set; } = 1f;
        public float MeleeStaminaMultiplier { get; set; } = 1f;
        public float FirearmDamageMultiplier { get; set; } = 1f;
        public float HandlingMultiplier { get; set; } = 1f;
        public float RecoilMultiplier { get; set; } = 1f;
        public float DurabilityDrainMultiplier { get; set; } = 1f;
        public float MutantDamageMultiplier { get; set; } = 1f;
        public float HumanDamageMultiplier { get; set; } = 1f;
        public float MeleeKillStaminaRestore { get; set; }
        public bool ActiveScreamUnlocked { get; set; }

        // Scavenger
        public float FovBonusFraction { get; set; }
        public bool VigilantInventoryVision { get; set; }
        public bool FarsightUnlocked { get; set; }
        public float PouchChannelMultiplier { get; set; } = 1f;
        public float ElectricityDrainMultiplier { get; set; } = 1f;
        public int BonusNightRawEssence { get; set; }
        public int BonusCookBatchSize { get; set; }
        public int BonusCookEssenceOutput { get; set; }
        public bool ActiveThirdEyeUnlocked { get; set; }

        // Engineer
        public float BonusRepairDiscountFraction { get; set; }
        public float InsuranceFeeMultiplier { get; set; } = 1f;
        public int BonusInsuranceRecoveryPercent { get; set; }
        public float HeatGainMultiplier { get; set; } = 1f;
        public float SecurityDeviceFuelMultiplier { get; set; } = 1f;
        public float SecurityDeviceRangeMultiplier { get; set; } = 1f;
        public float TrapWinderTimeMultiplier { get; set; } = 1f;
        public int BonusShockWireDamage { get; set; }
        public float MothLightHealingPerSecond { get; set; }

        // Command
        public float SquadHealthMultiplier { get; set; } = 1f;
        public float SquadDamageMultiplier { get; set; } = 1f;
        public float SquadSpreadMultiplier { get; set; } = 1f;
        public float SquadFireIntervalMultiplier { get; set; } = 1f;
        public int BonusSquadBagStacks { get; set; }
        public float SquadSearchSpeedMultiplier { get; set; } = 1f;
        public float BonusSquadDownSeconds { get; set; }
        public float SquadHealingMultiplier { get; set; } = 1f;
        public int BonusTrainingExperience { get; set; }
        public int BonusRaidExperiencePerMan { get; set; }
        public int BonusTripFinds { get; set; }
        public float TripRiskMultiplier { get; set; } = 1f;
        public int BonusFarmYield { get; set; }
        public int BonusMealHealthPercent { get; set; }
        public int BonusWoundRecoveryRaids { get; set; }
        public int BonusHomeScavengeFinds { get; set; }
        public int BonusGuardHeatRelief { get; set; }
        public int BonusAwayRepairs { get; set; }
    }

    public sealed class HideoutMaterialDelta
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; }
        public float DurabilityFraction { get; set; } = 1f;
        public float NativeDurabilityDelta { get; set; }
    }

    public sealed class HideoutActionQuote
    {
        public long CampaignRevision { get; set; }
        public HideoutActionKind Action { get; set; }
        public bool Allowed { get; set; }
        public int BaseFuelCost { get; set; }
        public int ResolvedFuelCost { get; set; }
        public int CreditsCost { get; set; }
        public int EssenceCost { get; set; }
        public int FuelDelta { get; set; }
        public int EssenceOutput { get; set; }
        public int BatchCount { get; set; }
        public List<HideoutMaterialDelta> MaterialDeltas { get; set; } = new List<HideoutMaterialDelta>();
        public List<RecipeOutputSpec> Outputs { get; set; } = new List<RecipeOutputSpec>();
        public string RefusalReason { get; set; } = string.Empty;
    }

    public sealed class HideoutActionResult
    {
        public bool Success { get; set; }
        public HideoutActionKind Action { get; set; }
        public long CommittedRevision { get; set; }
        public int FuelDelta { get; set; }
        public int NewFuelUnits { get; set; }
        public bool GeneratorOn { get; set; }
        public int CreditsDelta { get; set; }
        public int NewCredits { get; set; }
        public bool RequiresInventoryRefresh { get; set; }
        public bool RequiresMerchantRefresh { get; set; }
        public bool RequiresHideoutProjectionRefresh { get; set; }
        public string Feedback { get; set; } = string.Empty;

        public static HideoutActionResult Ok(
            HideoutActionKind action,
            long committedRevision,
            int fuelDelta,
            int newFuelUnits,
            bool generatorOn,
            string feedback,
            int creditsDelta = 0,
            int newCredits = 0,
            bool requiresInventoryRefresh = false,
            bool requiresMerchantRefresh = false,
            bool requiresHideoutProjectionRefresh = true)
        {
            return new HideoutActionResult
            {
                Success = true,
                Action = action,
                CommittedRevision = committedRevision,
                FuelDelta = fuelDelta,
                NewFuelUnits = newFuelUnits,
                GeneratorOn = generatorOn,
                CreditsDelta = creditsDelta,
                NewCredits = newCredits,
                RequiresInventoryRefresh = requiresInventoryRefresh,
                RequiresMerchantRefresh = requiresMerchantRefresh,
                RequiresHideoutProjectionRefresh = requiresHideoutProjectionRefresh,
                Feedback = feedback ?? string.Empty
            };
        }

        public static HideoutActionResult Fail(
            HideoutActionKind action,
            string feedback,
            long currentRevision = 0,
            int currentFuelUnits = 0,
            bool generatorOn = false,
            int currentCredits = 0)
        {
            return new HideoutActionResult
            {
                Success = false,
                Action = action,
                CommittedRevision = currentRevision,
                NewFuelUnits = currentFuelUnits,
                GeneratorOn = generatorOn,
                NewCredits = currentCredits,
                Feedback = feedback ?? string.Empty
            };
        }
    }

    public sealed class LoadoutPresetMissingItem
    {
        public string TypeId { get; set; } = string.Empty;
        public int Wanted { get; set; }
        public int Found { get; set; }
    }

    public sealed class LoadoutEquipQuote
    {
        public bool Allowed { get; set; }
        public string RefusalReason { get; set; } = string.Empty;
        public List<LoadoutPresetMissingItem> Missing { get; set; } = new List<LoadoutPresetMissingItem>();
    }

    public sealed class StashSortResult
    {
        public bool Changed { get; set; }
        public int StacksBefore { get; set; }
        public int StacksAfter { get; set; }
        public SerializedInventory Stash { get; set; }
    }

    public sealed class PoweredRecipeSpec
    {
        public string OutputTypeId { get; set; } = string.Empty;
        public int OutputAmount { get; set; } = 1;
        public int InitialAmmo { get; set; }
        public int RecipeIndex { get; set; }
        public int WorkbenchLevel { get; set; }
        public bool RequiresWorkbench { get; set; } = true;
        public List<RecipeIngredientSpec> Ingredients { get; set; } = new List<RecipeIngredientSpec>();
        public List<RecipeOutputSpec> SecondaryOutputs { get; set; } = new List<RecipeOutputSpec>();
    }

    public sealed class PoweredWeaponUpgradeSpec
    {
        public DarkwoodExtraction.Domain.Raids.NativeItemReference Target { get; set; }
        public string UpgradeId { get; set; } = string.Empty;
        public string UpgradeDisplayName { get; set; } = string.Empty;
        public List<RecipeIngredientSpec> Ingredients { get; set; } = new List<RecipeIngredientSpec>();
    }

    public sealed class RepairRequirementEntry
    {
        public string TypeId { get; set; } = string.Empty;
        public int Amount { get; set; }
        public float DurabilityFraction { get; set; }

        public RepairRequirementEntry Clone()
        {
            return new RepairRequirementEntry
            {
                TypeId = TypeId ?? string.Empty,
                Amount = Amount,
                DurabilityFraction = DurabilityFraction
            };
        }
    }

    public sealed class RepairQuote
    {
        public long CampaignRevision { get; set; }
        public string TargetContainerKind { get; set; } = string.Empty;
        public int TargetSlotIndex { get; set; } = -1;
        public string TargetInstanceId { get; set; } = string.Empty;
        public string TargetTypeId { get; set; } = string.Empty;
        public float TargetMaxDurability { get; set; }
        public bool InHideout { get; set; }
        public int WorkbenchLevel { get; set; }
        public float DiscountFraction { get; set; }
        public List<RepairRequirementEntry> OriginalRequirements { get; set; } = new List<RepairRequirementEntry>();
        public List<RepairRequirementEntry> EffectiveRequirements { get; set; } = new List<RepairRequirementEntry>();
        public bool DiscountReducesCost { get; set; }
        public bool UsesGeneratorPower { get; set; }
        public int BaseFuelCost { get; set; }
        public int ResolvedFuelCost { get; set; }
        public bool CanExecute { get; set; }
        public string RefusalReason { get; set; } = string.Empty;
    }
}
