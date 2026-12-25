using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Who is at the hideout, who comes next, and paid radio call-ins. Moving the rotation on after a raid is part
    /// of settling that raid, not of this service.
    /// </summary>
    public sealed class MerchantRotationService : IMerchantRotationService
    {
        private const string DefaultMerchantId = "wolfman";
        private const string DefaultPrefabPath = "Prefabs/Characters/NPC/Wolfman_att";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;

        public MerchantRotationService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public MerchantProfileConfig GetActiveMerchant(CampaignProfile profile)
        {
            return ResolveActive(profile, _catalog);
        }

        public MerchantProfileConfig GetNextMerchant(CampaignProfile profile)
        {
            return InRotation(_catalog, (profile?.MerchantState?.RotationIndex ?? 0) + 1L) ?? Fallback(_catalog);
        }

        public TradeResult CallMerchant(string merchantId)
        {
            var profile = _store.Current;
            if (!ProfileTransaction.CanBegin(profile, "The radio is silent while a raid is unresolved.", out var blocked))
                return blocked;
            if (!CapacityPlanResolver.Resolve(profile, _catalog).MerchantCallInUnlocked)
                return ProfileTransaction.Fail(profile, "Radio call-ins need Field Radio Desk level 2.");

            var merchant = _catalog.FindMerchant(merchantId);
            if (merchant == null)
                return ProfileTransaction.Fail(profile, "Nobody answers on that frequency.");
            if (string.Equals(GetActiveMerchant(profile).MerchantId, merchant.MerchantId, StringComparison.OrdinalIgnoreCase))
                return ProfileTransaction.Fail(profile, $"{merchant.DisplayName} is already here.");

            var cost = Math.Max(0, _catalog.Merchants.RadioCallInCost);
            if (profile.Credits < cost)
                return ProfileTransaction.Fail(profile, $"Not enough credits: {cost} needed, {profile.Credits} available.");

            var updated = profile.Clone();
            updated.Credits -= cost;
            updated.MerchantState.CalledMerchantId = merchant.MerchantId;
            updated.MerchantState.ActiveMerchantId = merchant.MerchantId;
            updated.MerchantState.VisitSequence++;
            return ProfileTransaction.Commit(_store, profile, updated, $"{merchant.DisplayName} is on the way.");
        }

        internal static MerchantProfileConfig ResolveActive(CampaignProfile profile, ContentCatalog catalog)
        {
            var state = profile?.MerchantState;
            return catalog.FindMerchant(state?.CalledMerchantId)
                ?? catalog.FindMerchant(state?.ActiveMerchantId)
                ?? InRotation(catalog, state?.RotationIndex ?? 0)
                ?? Fallback(catalog);
        }

        private static MerchantProfileConfig InRotation(ContentCatalog catalog, long index)
        {
            var order = catalog.Merchants?.RotationOrder;
            if (order == null || order.Count == 0)
                return null;
            var wrapped = (int)((index % order.Count + order.Count) % order.Count);
            return catalog.FindMerchant(order[wrapped]);
        }

        /// <summary>The first merchant or, in content without merchants, the trader of traders.json. Never null.</summary>
        private static MerchantProfileConfig Fallback(ContentCatalog catalog)
        {
            var first = catalog.Merchants?.Merchants?.FirstOrDefault(m => m != null);
            if (first != null)
                return first;
            var trader = catalog.Trader ?? new TraderCatalogConfig();
            return new MerchantProfileConfig
            {
                MerchantId = string.IsNullOrEmpty(trader.ActiveMerchantId) ? DefaultMerchantId : trader.ActiveMerchantId,
                DisplayName = trader.TraderName,
                PrefabPath = DefaultPrefabPath,
                SpecialtySellMultiplier = 1f,
                Offers = trader.Offers
            };
        }
    }
}
