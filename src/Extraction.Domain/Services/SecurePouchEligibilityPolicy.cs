using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Enforces the locked Milestone 3 secure pouch rule: no firearms, no melee weapons (including torch,
    /// which Darkwood classifies as melee), no issued recovery gear, no recipes, and no unknown items.
    /// </summary>
    public static class SecurePouchEligibilityPolicy
    {
        private static readonly HashSet<string> AllowedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "key", "medical", "valuable", "ammo", "utility", "material", "light"
        };

        public static bool CanStore(SerializedItem item, ContentCatalog catalog, out string reason)
        {
            return CanStore(item, catalog, null, out reason);
        }

        public static bool CanStore(SerializedItem item, ContentCatalog catalog, NativeItemReference nativeMeta, out string reason)
        {
            if (InventoryOperations.IsEmpty(item))
            {
                reason = "Item is empty.";
                return false;
            }
            if (item.IsRecipe)
            {
                reason = "Recipes cannot be stored in the secure pouch.";
                return false;
            }
            if (InventoryOperations.IsIssued(item) || !string.IsNullOrEmpty(item.IssuedKitId))
            {
                reason = "Issued recovery gear cannot be stored in the secure pouch.";
                return false;
            }
            if (nativeMeta != null)
            {
                if (nativeMeta.NativeIsFirearm)
                {
                    reason = "Firearms cannot be stored in the secure pouch.";
                    return false;
                }
                if (nativeMeta.NativeIsMelee)
                {
                    reason = "Melee weapons cannot be stored in the secure pouch.";
                    return false;
                }
                if (nativeMeta.NativeIsRecipe || nativeMeta.NativeIsWorkbenchUpgrade)
                {
                    reason = "This item cannot be stored in the secure pouch.";
                    return false;
                }
            }

            var entry = catalog?.FindItem(item.TypeId);
            if (entry == null)
            {
                reason = "Unknown items cannot be stored in the secure pouch.";
                return false;
            }
            if (entry.IsMeleeWeapon || string.Equals(entry.TypeId, "torch", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Melee weapons cannot be stored in the secure pouch.";
                return false;
            }
            if (string.IsNullOrEmpty(entry.Category) || !AllowedCategories.Contains(entry.Category))
            {
                reason = "Firearms, melee weapons, and restricted gear cannot be stored in the secure pouch.";
                return false;
            }

            reason = string.Empty;
            return true;
        }
    }
}
