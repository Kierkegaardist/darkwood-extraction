using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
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

        public IReadOnlyList<TraderOfferEntry> GetVisibleOffers()
        {
            var standing = _store.Current?.Standing ?? 0;
            return _catalog.Trader.Offers
                .Where(o => o != null && o.MinStanding <= standing && _catalog.FindItem(o.TypeId) != null)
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
                return Fail(profile, "The quartermaster does not offer that at your standing.");

            var cost = (long)EconomyCalculator.GetBuyPrice(offer, _catalog) * quantity;
            if (cost > profile.Credits)
                return Fail(profile, $"Not enough credits: {cost} needed, {profile.Credits} available.");

            var updated = profile.Clone();
            var item = EconomyCalculator.CreateOfferedItem(offer, quantity);
            item.Amount = InventoryOperations.AddItem(updated.HomeInventory.Stash, item, _catalog);
            item.Amount = InventoryOperations.AddItem(updated.HomeInventory.PlayerInventory, item, _catalog);
            if (item.Amount > 0)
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

            var unit = EconomyCalculator.GetUnitSellValue(item, _catalog);
            if (unit <= 0)
                return Fail(profile, "The quartermaster has no use for that.");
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
            blocked = profile == null ? TradeResult.Fail("No campaign is loaded.")
                : profile.ActiveRun != null ? Fail(profile, "Trading is closed while a raid is unresolved.")
                : null;
            return blocked == null;
        }

        private TradeResult Commit(CampaignProfile before, CampaignProfile updated, string message)
        {
            try
            {
                var saved = _store.ApplyProfileMutation(_ => updated, before.CampaignRevision);
                return TradeResult.Ok(saved.Credits - before.Credits, saved.Credits, saved.CampaignRevision, message);
            }
            catch (RevisionConflictException)
            {
                return Fail(_store.Current, "The campaign changed during the trade. Try again.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Fail(before, "The trade could not be saved: " + ex.Message);
            }
        }

        private static TradeResult Fail(CampaignProfile profile, string message)
        {
            return TradeResult.Fail(message, profile.Credits, profile.CampaignRevision);
        }

        private string DisplayName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }
    }
}
