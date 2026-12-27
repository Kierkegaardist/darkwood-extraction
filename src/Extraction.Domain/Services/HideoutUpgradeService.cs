using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Buys permanent hideout upgrades and hands back items that had no room. Each action is one atomic write.</summary>
    public sealed class HideoutUpgradeService : IHideoutUpgradeService
    {
        private const string RaidMessage = "The hideout is closed while a raid is unresolved.";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public HideoutUpgradeService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public IReadOnlyList<HideoutUpgradeDefinition> GetDefinitions()
        {
            return (_catalog.Upgrades?.Upgrades ?? new List<HideoutUpgradeDefinition>()).Where(u => u != null).ToList();
        }

        public int GetCurrentLevel(CampaignProfile profile, string upgradeId)
        {
            TryAccessLevel(profile?.Upgrades ?? new HideoutUpgradeState(), upgradeId, null, out var level);
            return Math.Max(level, _catalog.FindUpgrade(upgradeId)?.MinLevel ?? 0);
        }

        public CapacityPlan ResolveCapacityPlan(CampaignProfile profile)
        {
            return CapacityPlanResolver.Resolve(profile, _catalog);
        }

        public bool CanUpgrade(CampaignProfile profile, string upgradeId, out string reason)
        {
            return CanUpgrade(profile, upgradeId, out reason, out _);
        }

        public TradeResult PurchaseUpgrade(string upgradeId)
        {
            var profile = _store.Current;
            if (!ProfileTransaction.CanBegin(profile, RaidMessage, out var blocked))
                return blocked;
            if (!CanUpgrade(profile, upgradeId, out var reason, out var cost))
                return ProfileTransaction.Fail(profile, reason);

            var updated = profile.Clone();
            updated.Credits -= Math.Max(0, cost.Credits);
            foreach (var material in Materials(cost))
            {
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, material.Key, material.Value, _catalog))
                    return ProfileTransaction.Fail(profile, "The materials are no longer there.");
            }
            TryAccessLevel(updated.Upgrades, upgradeId, cost.Level, out _);

            var key = HideoutBuildPolicy.UpgradeKey(upgradeId);
            if (cost.Level == 1 && (_catalog.Furniture?.Pieces.Exists(p => HideoutBuildPolicy.IsUpgrade(p) && string.Equals(p.UpgradeId, upgradeId, StringComparison.OrdinalIgnoreCase)) ?? false)
                && !updated.Hideout.StartersGiven.Contains(key))
                updated.Hideout.StartersGiven.Add(key);

            var plan = ResolveCapacityPlan(updated);
            var home = updated.HomeInventory;
            // Only ever grown: shrinking could cut off slots that hold items.
            home.Stash.Capacity = Math.Max(home.Stash.Capacity, plan.StashSlots);
            home.PlayerInventory.Capacity = Math.Max(home.PlayerInventory.Capacity, plan.BackpackSlots);
            home.Hotbar.Capacity = Math.Max(home.Hotbar.Capacity, plan.HotbarSlots);
            updated.SecurePouch.Capacity = Math.Max(updated.SecurePouch.Capacity, plan.SecurePouchSlots);

            return ProfileTransaction.Commit(_store, profile, updated,
                $"{_catalog.FindUpgrade(upgradeId).DisplayName} upgraded to level {cost.Level}.");
        }

        public TradeResult ClaimOverflowItems()
        {
            var profile = _store.Current;
            if (!ProfileTransaction.CanBegin(profile, RaidMessage, out var blocked))
                return blocked;

            var updated = profile.Clone();
            var waiting = updated.OverflowItems.Where(i => !InventoryOperations.IsEmpty(i)).ToList();
            var total = InventoryOperations.CountItems(waiting);
            if (total == 0)
                return ProfileTransaction.Fail(profile, "There are no items waiting to be claimed.");

            var home = updated.HomeInventory;
            foreach (var item in waiting)
                ProfileTransaction.Place(item, _catalog, home.Stash, home.PlayerInventory, home.Hotbar);
            updated.OverflowItems = waiting.Where(i => i.Amount > 0).ToList();

            var remaining = InventoryOperations.CountItems(updated.OverflowItems);
            return remaining == total
                ? ProfileTransaction.Fail(profile, $"There is no free slot. Moved 0, {remaining} still waiting.")
                : ProfileTransaction.Commit(_store, profile, updated, $"Moved {total - remaining}, {remaining} still waiting.");
        }

        private bool CanUpgrade(CampaignProfile profile, string upgradeId, out string reason, out UpgradeLevelCost cost)
        {
            cost = null;
            var definition = _catalog.FindUpgrade(upgradeId);
            if (profile == null)
            {
                reason = "No campaign is loaded.";
                return false;
            }
            if (definition == null || !TryAccessLevel(new HideoutUpgradeState(), upgradeId, null, out _))
            {
                reason = "Unknown upgrade.";
                return false;
            }

            var level = GetCurrentLevel(profile, upgradeId);
            if (level >= definition.MaxLevel)
            {
                reason = "Already at the highest level.";
                return false;
            }
            var next = definition.Levels?.FirstOrDefault(l => l != null && l.Level == level + 1);
            if (next == null)
            {
                reason = $"Level {level + 1} is not available.";
                return false;
            }
            if (profile.Credits < next.Credits)
            {
                reason = $"Not enough credits: {next.Credits} needed, {profile.Credits} available.";
                return false;
            }

            var missing = Materials(next)
                .Select(m => new { m.Key, Needed = m.Value, Owned = ProfileTransaction.CountOwned(profile.HomeInventory, m.Key, _catalog) })
                .Where(m => m.Owned < m.Needed)
                .Select(m => $"{_catalog.FindItem(m.Key)?.DisplayName ?? m.Key} {m.Owned}/{m.Needed}")
                .ToArray();
            if (missing.Length > 0)
            {
                reason = "Missing materials: " + string.Join(", ", missing) + ".";
                return false;
            }

            cost = next;
            reason = string.Empty;
            return true;
        }

        /// <summary>Material totals by type, so that a type listed twice is not checked against the same items twice.</summary>
        private static List<KeyValuePair<string, int>> Materials(UpgradeLevelCost cost)
        {
            return (cost.Materials ?? new List<RecipeIngredientSpec>())
                .Where(m => m != null && m.Amount > 0)
                .GroupBy(m => m.TypeId ?? string.Empty, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Amount)))
                .ToList();
        }

        /// <summary>Reads the level behind an upgrade id, after writing <paramref name="newLevel"/> if given. False for unknown ids.</summary>
        private static bool TryAccessLevel(HideoutUpgradeState state, string upgradeId, int? newLevel, out int level)
        {
            switch (upgradeId?.ToLowerInvariant())
            {
                case "pack_rig":
                    level = state.PackRigLevel = newLevel ?? state.PackRigLevel;
                    return true;
                case "field_radio":
                    level = state.FieldRadioLevel = newLevel ?? state.FieldRadioLevel;
                    return true;
                case "med_station":
                    level = state.MedStationLevel = newLevel ?? state.MedStationLevel;
                    return true;
                case "workbench":
                    level = state.WorkbenchLevel = newLevel ?? state.WorkbenchLevel;
                    return true;
                case "smuggler_stash":
                    level = state.SmugglerStashLevel = newLevel ?? state.SmugglerStashLevel;
                    return true;
                case "secure_case":
                    level = state.SecureCaseLevel = newLevel ?? state.SecureCaseLevel;
                    return true;
                default:
                    level = 0;
                    return false;
            }
        }
    }
}
