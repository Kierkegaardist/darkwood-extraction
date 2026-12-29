using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Trading rules on top of the campaign store. Every trade is one atomic profile write or no change.</summary>
    public sealed class TradeServiceCore
    {
        public const int MaxBundlesPerPurchase = 99;

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public TradeServiceCore(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>Whoever is at the hideout now. Never null: without merchants it is the trader of traders.json.</summary>
        public MerchantProfileConfig GetActiveMerchant()
        {
            return MerchantRotationService.ResolveActive(_store.Current, _catalog);
        }

        /// <summary>What the present merchant pays for one unit, which is what <see cref="SellItemInstance"/> credits.</summary>
        public int GetSellPrice(SerializedItem item)
        {
            return EconomyCalculator.GetSellPriceForMerchant(item, GetActiveMerchant(), _catalog);
        }

        /// <summary>What the present merchant charges for one bundle, including the discount for a trusted customer.</summary>
        public int GetBuyPrice(TraderOfferEntry offer)
        {
            var profile = _store.Current;
            return EconomyCalculator.GetMarketPrice(offer, GetActiveMerchant().MerchantId, profile?.MerchantState?.VisitSequence ?? 0, ActiveMerchantTrust(profile), _catalog);
        }

        public IReadOnlyList<TraderOfferEntry> GetVisibleOffers()
        {
            var profile = _store.Current;
            var trust = ActiveMerchantTrust(profile);
            return (GetActiveMerchant().Offers ?? new List<TraderOfferEntry>())
                .Where(o => o != null && (o.MinStanding <= 0 || o.MinStanding <= trust) && _catalog.FindItem(o.TypeId) != null
                    && (string.IsNullOrEmpty(o.RequiredFlag) || ContractProgressEvaluator.IsFlagUnlocked(profile, o.RequiredFlag)))
                .ToList();
        }

        public TradeResult BuyOffer(string typeId, int quantity)
        {
            var profile = _store.Current;
            if (!CanTrade(profile, out var blocked))
                return blocked;
            if (quantity < 1 || quantity > MaxBundlesPerPurchase)
                return Fail(profile, $"Quantity must be between 1 and {MaxBundlesPerPurchase}.");

            var offer = GetVisibleOffers().FirstOrDefault(o => string.Equals(o.TypeId, typeId, StringComparison.Ordinal));
            if (offer == null)
                return Fail(profile, $"{GetActiveMerchant().DisplayName} does not offer that at your trust.");

            var cost = (long)GetBuyPrice(offer) * quantity;
            if (cost > profile.Credits)
                return Fail(profile, $"Not enough credits: {cost} needed, {profile.Credits} available.");

            var updated = profile.Clone();
            var item = EconomyCalculator.CreateOfferedItem(offer, quantity);
            if (ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash, updated.HomeInventory.PlayerInventory) > 0)
                return Fail(profile, "There is no room in the stash or backpack.");

            updated.Credits -= (int)cost;
            return Commit(profile, updated, $"Bought {DisplayName(typeId)}.");
        }

        public TradeResult SellItemInstance(string instanceId, int quantity)
        {
            var profile = _store.Current;
            if (!CanTrade(profile, out var blocked))
                return blocked;

            var item = InventoryOperations.FindByInstanceId(profile.HomeInventory, instanceId);
            if (item == null)
                return Fail(profile, "That item is no longer there.");
            if (quantity < 1 || quantity > item.Amount)
                return Fail(profile, $"Quantity must be between 1 and {item.Amount}.");
            if (InventoryOperations.IsIssued(item))
                return Fail(profile, "Issued recovery gear cannot be sold.");

            var unit = GetSellPrice(item);
            if (unit <= 0)
                return Fail(profile, $"{GetActiveMerchant().DisplayName} has no use for that.");
            var income = (long)unit * quantity;
            if (income > int.MaxValue - (long)profile.Credits)
                return Fail(profile, "You cannot carry any more credits.");

            var updated = profile.Clone();
            if (!InventoryOperations.RemoveByInstanceId(updated.HomeInventory, instanceId, quantity))
                return Fail(profile, "That item is no longer there.");
            updated.Credits += (int)income;
            return Commit(profile, updated, $"Sold {DisplayName(item.TypeId)}.");
        }

        public RecoveryEligibilityResult CheckRecoveryEligibility()
        {
            var profile = _store.Current;
            return profile == null
                ? new RecoveryEligibilityResult { Threshold = _catalog.Balance.MinimumViableKitCost, Reason = "No campaign is loaded." }
                : RecoveryKitPolicy.Evaluate(profile, _catalog);
        }

        public TradeResult ClaimRecoveryKit()
        {
            var profile = _store.Current;
            if (!CanTrade(profile, out var blocked))
                return blocked;
            try
            {
                return Commit(profile, RecoveryKitPolicy.IssueKit(profile, _catalog), "Recovery kit issued.");
            }
            catch (InvalidOperationException ex)
            {
                return Fail(profile, ex.Message);
            }
        }

        private static bool CanTrade(CampaignProfile profile, out TradeResult blocked)
        {
            return ProfileTransaction.CanBegin(profile, "Trading is closed while a raid is unresolved.", out blocked);
        }

        private TradeResult Commit(CampaignProfile before, CampaignProfile updated, string message)
        {
            return ProfileTransaction.Commit(_store, before, updated, message);
        }

        private static TradeResult Fail(CampaignProfile profile, string message)
        {
            return ProfileTransaction.Fail(profile, message);
        }

        private int ActiveMerchantTrust(CampaignProfile profile)
        {
            var merchant = MerchantRotationService.ResolveActive(profile, _catalog);
            return MerchantTrustPolicy.GetTrust(profile, merchant?.MerchantId);
        }

        private string DisplayName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }
    }

    /// <summary>What the hideout services share: one atomic write per action, and moving items in and out of a profile copy.</summary>
    internal static class ProfileTransaction
    {
        public static bool CanBegin(CampaignProfile profile, string raidMessage, out TradeResult blocked)
        {
            blocked = profile == null ? TradeResult.Fail("No campaign is loaded.")
                : profile.ActiveRun != null ? Fail(profile, raidMessage)
                : null;
            return blocked == null;
        }

        /// <summary>Replaces <paramref name="before"/> with <paramref name="updated"/>, unless the campaign changed meanwhile.</summary>
        public static TradeResult Commit(ICampaignStore store, CampaignProfile before, CampaignProfile updated, string message)
        {
            try
            {
                var saved = store.ApplyProfileMutation(_ => updated, before.CampaignRevision);
                return TradeResult.Ok(saved.Credits - before.Credits, saved.Credits, saved.CampaignRevision, message);
            }
            catch (RevisionConflictException)
            {
                return Fail(store.Current, "The campaign changed in the meantime. Try again.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Fail(before, "The change could not be saved: " + ex.Message);
            }
        }

        public static TradeResult Fail(CampaignProfile profile, string message)
        {
            return TradeResult.Fail(message, profile?.Credits ?? 0, profile?.CampaignRevision ?? 0);
        }

        /// <summary>
        /// Units of an item that may be handed over: everything at home except issued gear and recipes, and, when a
        /// catalog is given, except nearly empty gasoline cans.
        /// </summary>
        public static int CountOwned(HomeInventorySnapshot home, string typeId, ContentCatalog catalog = null)
        {
            return Inventories(home).Sum(i => CountOwnedIn(i, typeId, catalog));
        }

        /// <summary>The same as <see cref="CountOwned"/> for a single inventory.</summary>
        public static int CountOwnedIn(SerializedInventory inventory, string typeId, ContentCatalog catalog)
        {
            return InventoryOperations.EnumerateItems(inventory).Where(i => IsOwned(i, typeId, catalog)).Sum(i => i.Amount);
        }

        /// <summary>Takes units from the stash, then furniture, backpack, hotbar. False, changing nothing, when there are too few.</summary>
        public static bool TakeOwned(HomeInventorySnapshot home, string typeId, int amount, ContentCatalog catalog = null)
        {
            return TakeAcross(Inventories(home).ToList(), typeId, amount, catalog);
        }

        /// <summary>The same as <see cref="CountOwned"/> for stash and furniture only.</summary>
        public static int CountOwnedInStorage(HomeInventorySnapshot home, string typeId, ContentCatalog catalog)
        {
            return InventoryOperations.EnumerateStorageInventories(home).Sum(i => CountOwnedIn(i, typeId, catalog));
        }

        /// <summary>The same as <see cref="TakeOwned"/> for stash, then furniture.</summary>
        public static bool TakeOwnedFromStorage(HomeInventorySnapshot home, string typeId, int amount, ContentCatalog catalog)
        {
            return TakeAcross(InventoryOperations.EnumerateStorageInventories(home).ToList(), typeId, amount, catalog);
        }

        /// <summary>One unit as it is, with its wear, or null.</summary>
        public static SerializedItem TakeOne(HomeInventorySnapshot home, string typeId, ContentCatalog catalog)
        {
            foreach (var inventory in Inventories(home))
            {
                var slot = inventory?.Slots.Find(s => IsOwned(s?.Item, typeId, catalog));
                if (slot == null)
                    continue;
                var one = slot.Item.Clone();
                one.Amount = 1;
                one.InstanceId = Guid.NewGuid().ToString("N");
                if (--slot.Item.Amount == 0)
                    inventory.Slots.Remove(slot);
                return one;
            }
            return null;
        }

        private static bool TakeAcross(List<SerializedInventory> inventories, string typeId, int amount, ContentCatalog catalog)
        {
            if (inventories.Sum(i => CountOwnedIn(i, typeId, catalog)) < amount)
                return false;
            foreach (var inventory in inventories)
            {
                var taken = Math.Min(amount, CountOwnedIn(inventory, typeId, catalog));
                TakeOwnedFrom(inventory, typeId, taken, catalog);
                amount -= taken;
            }
            return true;
        }

        /// <summary>Takes units from a single inventory. False, changing nothing, when there are too few.</summary>
        public static bool TakeOwnedFrom(SerializedInventory inventory, string typeId, int amount, ContentCatalog catalog)
        {
            if (CountOwnedIn(inventory, typeId, catalog) < amount)
                return false;
            if (amount <= 0)
                return true;
            foreach (var slot in inventory.Slots.Where(s => IsOwned(s?.Item, typeId, catalog)).ToList())
            {
                var taken = Math.Min(amount, slot.Item.Amount);
                slot.Item.Amount -= taken;
                amount -= taken;
                if (slot.Item.Amount == 0)
                    inventory.Slots.Remove(slot);
                if (amount == 0)
                    break;
            }
            return true;
        }

        /// <summary>
        /// Puts the item into the first inventories with room, and leaves in <paramref name="item"/> what did not
        /// fit anywhere. Returns that amount.
        /// </summary>
        public static int Place(SerializedItem item, ContentCatalog catalog, params SerializedInventory[] inventories)
        {
            foreach (var inventory in inventories)
            {
                var left = InventoryOperations.AddItem(inventory, item, catalog);
                if (left == item.Amount)
                    continue;
                item.Amount = left;
                item.InstanceId = Guid.NewGuid().ToString("N"); // the part already placed keeps the old id
            }
            return item.Amount;
        }

        private static IEnumerable<SerializedInventory> Inventories(HomeInventorySnapshot home)
        {
            return InventoryOperations.EnumerateAllInventories(home);
        }

        private static bool IsOwned(SerializedItem item, string typeId, ContentCatalog catalog)
        {
            return !InventoryOperations.IsEmpty(item)
                && !InventoryOperations.IsIssued(item)
                && !item.IsRecipe
                && string.Equals(item.TypeId, typeId, StringComparison.Ordinal)
                && !IsNearlyEmpty(item, catalog?.FindItem(item.TypeId));
        }

        /// <summary>A gasoline can below half. A negative durability means full.</summary>
        private static bool IsNearlyEmpty(SerializedItem item, ItemCatalogEntry entry)
        {
            return entry != null
                && !entry.IgnoreDurabilityInValue
                && entry.NominalDurability > 0f
                && string.Equals(entry.TypeId, "gasoline", StringComparison.OrdinalIgnoreCase)
                && item.Durability >= 0f
                && item.Durability < entry.NominalDurability * 0.5f;
        }
    }
}
