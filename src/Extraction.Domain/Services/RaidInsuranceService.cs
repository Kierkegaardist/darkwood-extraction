using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public sealed class InsuranceClaimResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int PlacedInStash { get; set; }
        public int SentToOverflow { get; set; }
    }

    /// <summary>Hands out what the insurer brought back.</summary>
    public sealed class RaidInsuranceService
    {
        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public RaidInsuranceService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>
        /// Moves everything that has arrived into the stash, and what does not fit into the overflow, in one write.
        /// </summary>
        /// <param name="currentHome">The live inventory; the saved one is used when it is null.</param>
        public InsuranceClaimResult ClaimMatured(HomeInventorySnapshot currentHome)
        {
            var profile = _store.Current;
            if (profile == null)
                return Fail("No campaign is loaded.");
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return Fail("Insured gear waits until the raid or siege is resolved.");
            if (!RaidInsurancePolicy.HasMaturedDeliveries(profile))
                return Fail("No insured gear has arrived.");

            var updated = profile.Clone();
            if (currentHome != null)
                updated.HomeInventory = QuestlineService.CopyHome(profile, currentHome, _catalog);
            var arrived = RaidInsurancePolicy.MaturedItems(updated).ToList();
            updated.InsuranceDeliveries.RemoveAll(RaidInsurancePolicy.IsMatured);

            var ids = new HashSet<string>(InventoryOperations.EnumerateOwned(updated).Concat(InventoryOperations.EnumerateReserved(updated))
                .Select(i => i.InstanceId ?? string.Empty), StringComparer.Ordinal);
            var result = new InsuranceClaimResult { Success = true };
            foreach (var item in arrived)
            {
                if (string.IsNullOrEmpty(item.InstanceId) || !ids.Add(item.InstanceId))
                {
                    item.InstanceId = Guid.NewGuid().ToString("N");
                    ids.Add(item.InstanceId);
                }
                var amount = item.Amount;
                var left = ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash);
                if (left > 0)
                    updated.OverflowItems.Add(item);
                result.PlacedInStash += amount - left;
                result.SentToOverflow += left;
            }
            RecoveryKitPolicy.ClearConsumedKit(updated);

            result.Message = $"Insured gear returned: {result.PlacedInStash} in the stash"
                + (result.SentToOverflow > 0 ? $", {result.SentToOverflow} in the overflow." : ".");
            var saved = ProfileTransaction.Commit(_store, profile, updated, result.Message);
            return saved.Success ? result : Fail(saved.Message);
        }

        private static InsuranceClaimResult Fail(string message)
        {
            return new InsuranceClaimResult { Message = message };
        }
    }
}
