using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Turns purchased upgrades and grandfathered entitlements into the capacities and bonuses in force.</summary>
    public static class CapacityPlanResolver
    {
        private const int MaxSecurePouchSlots = 2;

        public static CapacityPlan Resolve(CampaignProfile profile, ContentCatalog catalog)
        {
            var balance = catalog?.Balance ?? new BalanceConfig();
            var plan = new CapacityPlan
            {
                BackpackSlots = balance.PlayerInventoryCapacity,
                HotbarSlots = balance.HotbarCapacity,
                StashSlots = balance.StashCapacity,
                SecurePouchSlots = balance.SecurePouchCapacity,
                WorkbenchLevel = Math.Max(1, profile?.Upgrades?.WorkbenchLevel ?? 1)
            };

            if (catalog?.Upgrades?.Upgrades != null)
            {
                foreach (var definition in catalog.Upgrades.Upgrades)
                {
                    if (definition?.Levels == null)
                        continue;
                    var current = LevelOf(profile?.Upgrades, definition.UpgradeId);
                    foreach (var level in definition.Levels)
                    {
                        if (level != null && level.Level <= current)
                            Apply(plan, level);
                    }
                }
            }

            var legacy = profile?.LegacyEntitlements;
            if (legacy != null)
            {
                plan.BackpackSlots = Math.Max(plan.BackpackSlots, legacy.MinBackpackSlots);
                plan.HotbarSlots = Math.Max(plan.HotbarSlots, legacy.MinHotbarSlots);
                plan.StashSlots = Math.Max(plan.StashSlots, legacy.MinStashSlots);
            }

            // Whatever is already stored must stay reachable, even if upgrades alone would not grant the slot.
            var home = profile?.HomeInventory;
            plan.BackpackSlots = Math.Max(plan.BackpackSlots, RequiredSlots(home?.PlayerInventory));
            plan.HotbarSlots = Math.Max(plan.HotbarSlots, RequiredSlots(home?.Hotbar));
            plan.StashSlots = Math.Max(plan.StashSlots, RequiredSlots(home?.Stash));
            // The pouch is the exception: neither its contents nor old entitlements may ever widen it.
            plan.SecurePouchSlots = Math.Max(1, Math.Min(MaxSecurePouchSlots, plan.SecurePouchSlots));
            return plan;
        }

        /// <summary>The capacity, or more if an item sits in a slot beyond it.</summary>
        public static int RequiredSlots(SerializedInventory inventory)
        {
            var required = Math.Max(0, inventory?.Capacity ?? 0);
            if (inventory?.Slots == null)
                return required;
            foreach (var slot in inventory.Slots)
            {
                if (slot != null && slot.Index >= required && !InventoryOperations.IsEmpty(slot.Item))
                    required = slot.Index + 1;
            }
            return required;
        }

        private static void Apply(CapacityPlan plan, UpgradeLevelCost level)
        {
            plan.BackpackSlots = Math.Max(plan.BackpackSlots, level.BackpackSlots);
            plan.HotbarSlots = Math.Max(plan.HotbarSlots, level.HotbarSlots);
            plan.StashSlots = Math.Max(plan.StashSlots, level.StashSlots);
            plan.SecurePouchSlots = Math.Max(plan.SecurePouchSlots, level.SecurePouchSlots);
            plan.BonusMaxHealth = Math.Max(plan.BonusMaxHealth, level.BonusHealth);
            plan.BonusMaxStamina = Math.Max(plan.BonusMaxStamina, level.BonusStamina);
            plan.WorkbenchLevel = Math.Max(plan.WorkbenchLevel, level.WorkbenchLevel);
            plan.RepairDiscountFraction = Math.Max(plan.RepairDiscountFraction, level.RepairDiscount);
            plan.LastTransmissionLeadSeconds = Math.Max(plan.LastTransmissionLeadSeconds, level.TransmissionLeadSeconds);
            plan.MerchantCallInUnlocked |= level.UnlockCallIn;
            plan.AutoHealInHideout |= level.AutoHealInHideout;
        }

        private static int LevelOf(HideoutUpgradeState upgrades, string upgradeId)
        {
            if (upgrades == null)
                return 0;
            switch ((upgradeId ?? string.Empty).ToLowerInvariant())
            {
                case "pack_rig": return upgrades.PackRigLevel;
                case "field_radio": return upgrades.FieldRadioLevel;
                case "med_station": return upgrades.MedStationLevel;
                case "workbench": return upgrades.WorkbenchLevel;
                case "smuggler_stash": return upgrades.SmugglerStashLevel;
                case "secure_case": return upgrades.SecureCaseLevel;
                default: return 0;
            }
        }
    }
}
