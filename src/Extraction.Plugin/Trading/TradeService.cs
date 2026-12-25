using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;

namespace DarkwoodExtraction.Plugin.Trading
{
    /// <summary>Wraps the trading rules with "save what the player holds now" before and "show the result" after.</summary>
    public sealed class TradeService : ITradeService
    {
        private readonly ICampaignStore _store;
        private readonly IInventoryBridge _inventoryBridge;
        private readonly ContentCatalog _catalog;
        private readonly IDiagnosticsService _diagnostics;
        private readonly TradeServiceCore _core;

        public TradeService(ICampaignStore store, IInventoryBridge inventoryBridge, ContentCatalog catalog, IDiagnosticsService diagnostics)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _inventoryBridge = inventoryBridge ?? throw new ArgumentNullException(nameof(inventoryBridge));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _core = new TradeServiceCore(store, catalog);
        }

        public IReadOnlyList<TraderOfferEntry> GetVisibleOffers() => _core.GetVisibleOffers();

        public MerchantProfileConfig GetActiveMerchant() => _core.GetActiveMerchant();

        /// <summary>The price the present merchant pays, so that what is shown is what a sale credits.</summary>
        public int GetSellPrice(SerializedItem item) => _core.GetSellPrice(item);

        public int GetSellPriceForMerchant(SerializedItem item, MerchantProfileConfig merchant)
            => EconomyCalculator.GetSellPriceForMerchant(item, merchant, _catalog);

        public int GetBuyPrice(TraderOfferEntry offer) => EconomyCalculator.GetBuyPrice(offer, _catalog);

        public TradeResult BuyOffer(string typeId, int quantity) => Trade(() => _core.BuyOffer(typeId, quantity));

        public TradeResult SellItemInstance(string instanceId, int quantity) => Trade(() => _core.SellItemInstance(instanceId, quantity));

        public RecoveryEligibilityResult CheckRecoveryEligibility() => _core.CheckRecoveryEligibility();

        public TradeResult ClaimRecoveryKit() => Trade(_core.ClaimRecoveryKit);

        public string ResolveDisplayName(string typeId)
        {
            if (string.IsNullOrEmpty(typeId))
                return string.Empty;
            return Translate(() => Language.Get(typeId + "_name", "Items"), typeId + "_name") // where the game keeps item names
                ?? Translate(() => Language.Get(typeId), typeId)
                ?? _catalog.FindItem(typeId)?.DisplayName
                ?? typeId;
        }

        /// <summary>Language.Get echoes the key when there is no translation.</summary>
        private static string Translate(Func<string> lookup, string key)
        {
            try
            {
                var text = lookup();
                return string.IsNullOrWhiteSpace(text) || text == key ? null : text;
            }
            catch (Exception)
            {
                return null; // language files are not loaded; the catalog name will do
            }
        }

        private TradeResult Trade(Func<TradeResult> trade)
        {
            var live = PluginServices.IsInExtractionHideout;
            if (live && !TrySaveLiveInventory(out var reason))
                return TradeResult.Fail(reason, _store.Current?.Credits ?? 0, _store.Current?.CampaignRevision ?? 0);

            var result = trade();
            if (!live || !result.Success)
                return result;

            // The trade is saved either way. After a failure the bridge refuses captures, so the stale live copy
            // cannot overwrite it, and tries again when the stash is opened or the next trade starts.
            if (!TryShowCommitted("first attempt") && !TryShowCommitted("retry"))
                result.Message += " Warning: the trade is saved, but your inventory could not be refreshed. Close and reopen the stash before moving items.";
            return result;
        }

        private bool TryShowCommitted(string attempt)
        {
            try
            {
                _inventoryBridge.ApplyHomeInventory(_store.Current.HomeInventory);
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError($"[Trade] Saved, but the hideout inventory could not be refreshed ({attempt}): {ex}");
                return false;
            }
        }

        private bool TrySaveLiveInventory(out string reason)
        {
            try
            {
                (_inventoryBridge as DarkwoodInventoryBridge)?.RetryFailedHomeApply();
                if (!_inventoryBridge.ResolveCursorHeldItem())
                {
                    reason = "Put down the item you are holding first.";
                    return false;
                }
                if (!_inventoryBridge.IsInventoryStateStable(out reason))
                {
                    reason = "Inventory is busy: " + reason;
                    return false;
                }
                if (_store.Current == null)
                {
                    reason = "No campaign is loaded.";
                    return false;
                }
                _store.SaveHomeInventory(_inventoryBridge.CaptureHomeInventory(), _store.Current.CampaignRevision);
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Trade] Live inventory could not be saved: " + ex);
                reason = "Your inventory could not be saved: " + ex.Message;
                return false;
            }
        }
    }
}
