using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class RecoveryKitPolicy
    {
        public static RecoveryEligibilityResult Evaluate(CampaignProfile profile, ContentCatalog catalog)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var overflowValue = (profile.OverflowItems ?? new List<SerializedItem>())
                .Sum(i => (long)EconomyCalculator.GetStackSellValue(i, catalog));
            var totalLiquidatable = (long)EconomyCalculator.ComputeLiquidatableValue(profile.HomeInventory, catalog) + overflowValue;

            var result = new RecoveryEligibilityResult
            {
                AvailableCredits = profile.Credits,
                LiquidatableValue = (int)Math.Min(int.MaxValue, totalLiquidatable),
                Threshold = catalog.Balance.MinimumViableKitCost,
                HasActiveRecoveryKit = HasIssuedItems(profile)
            };

            if (profile.ActiveRun != null)
                result.Reason = "A raid is still in progress.";
            else if (result.HasActiveRecoveryKit)
                result.Reason = "A recovery kit is already issued. Deploy with it before requesting another.";
            else if ((long)result.AvailableCredits + result.LiquidatableValue >= result.Threshold)
                result.Reason = $"Credits plus sellable gear ({(long)result.AvailableCredits + result.LiquidatableValue}) must be below {result.Threshold}.";
            else
            {
                result.Eligible = true;
                result.Reason = "Eligible for an emergency recovery kit.";
            }
            return result;
        }

        /// <summary>
        /// The items decide, not the recorded id: a kit whose every piece was used up no longer counts. During a
        /// run the kit may be in the ledger instead of at home, so there the id is enough.
        /// </summary>
        private static bool HasIssuedItems(CampaignProfile profile)
        {
            var kitId = profile.ActiveRecoveryKitId;
            if (profile.ActiveRun != null && !string.IsNullOrEmpty(kitId))
                return true;
            var allItems = InventoryOperations.EnumerateItems(profile.HomeInventory)
                .Concat(profile.OverflowItems ?? Enumerable.Empty<SerializedItem>());
            return allItems.Any(i => i != null && (InventoryOperations.IsIssued(i)
                || (!string.IsNullOrEmpty(kitId) && string.Equals(i.IssuedKitId, kitId, StringComparison.Ordinal))));
        }

        /// <summary>Forgets a kit that has no items left. Changes the given profile.</summary>
        public static void ClearConsumedKit(CampaignProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (!HasIssuedItems(profile))
                profile.ActiveRecoveryKitId = string.Empty;
        }

        /// <summary>Returns a copy of the profile carrying a freshly issued kit. The argument is not modified.</summary>
        public static CampaignProfile IssueKit(CampaignProfile profile, ContentCatalog catalog)
        {
            var eligibility = Evaluate(profile, catalog);
            if (!eligibility.Eligible)
                throw new InvalidOperationException(eligibility.Reason);

            var updated = profile.Clone();
            var home = updated.HomeInventory;
            var kitId = Guid.NewGuid().ToString("N");
            foreach (var spec in catalog.Balance.RecoveryKit)
            {
                var item = InventoryOperations.CreateFromSpec(spec, catalog, ItemOrigin.IssuedRecovery, kitId);
                var first = spec.PutInHotbar ? home.Hotbar : home.PlayerInventory;
                var second = spec.PutInHotbar ? home.PlayerInventory : home.Hotbar;

                item.Amount = InventoryOperations.AddItem(first, item, catalog, spec.PreferredSlot);
                item.Amount = InventoryOperations.AddItem(second, item, catalog);
                item.Amount = InventoryOperations.AddItem(home.Stash, item, catalog);
                if (item.Amount > 0)
                    throw new InvalidOperationException("There is no free slot for the recovery kit.");
            }
            updated.ActiveRecoveryKitId = kitId;
            return updated;
        }

        /// <summary>Returns a copy of the loadout without issued items. The count is in units, not stacks.</summary>
        public static LoadoutSnapshot ReclaimIssuedItems(LoadoutSnapshot loadout, out int reclaimedCount)
        {
            var result = loadout?.Clone() ?? new LoadoutSnapshot();
            reclaimedCount = Strip(result.PlayerInventory) + Strip(result.Hotbar);
            return result;
        }

        private static int Strip(SerializedInventory inventory)
        {
            var issued = (inventory.Slots ?? new List<SerializedSlot>()).Where(s => InventoryOperations.IsIssued(s?.Item)).ToList();
            foreach (var slot in issued)
                inventory.Slots.Remove(slot);
            return InventoryOperations.CountItems(issued.Select(s => s.Item));
        }
    }
}
