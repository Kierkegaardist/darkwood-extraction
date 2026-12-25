using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Who is at the hideout, who comes next, and radio call-ins, which cost credits and generator fuel. Moving the rotation on after a raid is part
    /// of settling that raid, not of this service.
    /// </summary>
    public sealed class MerchantRotationService : IMerchantRotationService
    {
        private const string DefaultMerchantId = "wolfman";
        private const string DefaultPrefabPath = "Prefabs/Characters/NPC/Wolfman_att";

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;
        private readonly IGeneratorFuelService _fuelService;

        public MerchantRotationService(ICampaignStore store, ContentCatalog catalog)
            : this(store, catalog, new GeneratorFuelService())
        {
        }

        public MerchantRotationService(ICampaignStore store, ContentCatalog catalog, IGeneratorFuelService fuelService)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _fuelService = fuelService ?? throw new ArgumentNullException(nameof(fuelService));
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
            var refusal = CallInRefusal(profile, _catalog, _fuelService, merchantId);
            return refusal != null
                ? ProfileTransaction.Fail(profile, refusal)
                : ProfileTransaction.Commit(_store, profile, ApplyCallIn(profile, _catalog, _fuelService, merchantId), CallInMessage(_catalog, merchantId));
        }

        /// <summary>
        /// Why a call-in is refused, or null if it may go ahead. Shared with <see cref="HideoutActionService"/>, so
        /// that neither way of calling can skip the credits or the generator.
        /// </summary>
        internal static string CallInRefusal(CampaignProfile profile, ContentCatalog catalog, IGeneratorFuelService fuel, string merchantId)
        {
            if (profile == null)
                return "No campaign is loaded.";
            if (profile.ActiveRun != null || profile.ActiveSiege != null)
                return "The radio is silent while a raid or siege is unresolved.";
            if ((profile.Upgrades?.FieldRadioLevel ?? 0) < 2 || !CapacityPlanResolver.Resolve(profile, catalog).MerchantCallInUnlocked)
                return "Radio call-ins need Field Radio Desk level 2.";

            var merchant = catalog.FindMerchant(merchantId);
            if (merchant == null)
                return "Nobody answers on that frequency.";
            if (string.Equals(ResolveActive(profile, catalog).MerchantId, merchant.MerchantId, StringComparison.OrdinalIgnoreCase))
                return $"{merchant.DisplayName} is already here.";

            var credits = CallInCredits(catalog);
            if (profile.Credits < credits)
                return $"Not enough credits: {credits} needed, {profile.Credits} available.";
            return GeneratorFuelService.PowerRefusal(fuel, profile, CallInFuel(profile, fuel));
        }

        /// <summary>A copy of the profile after a permitted call-in: credits and fuel spent, merchant changed.</summary>
        internal static CampaignProfile ApplyCallIn(CampaignProfile profile, ContentCatalog catalog, IGeneratorFuelService fuel, string merchantId)
        {
            var id = catalog.FindMerchant(merchantId).MerchantId;
            var updated = profile.Clone();
            updated.Credits -= CallInCredits(catalog);
            GeneratorFuelService.Spend(updated, CallInFuel(profile, fuel));
            updated.MerchantState.CalledMerchantId = id;
            updated.MerchantState.ActiveMerchantId = id;
            updated.MerchantState.VisitSequence++;
            return updated;
        }

        internal static string CallInMessage(ContentCatalog catalog, string merchantId)
        {
            return $"{catalog.FindMerchant(merchantId).DisplayName} is on the way.";
        }

        internal static int CallInCredits(ContentCatalog catalog)
        {
            return Math.Max(0, catalog.Merchants?.RadioCallInCost ?? 0);
        }

        internal static int CallInFuel(CampaignProfile profile, IGeneratorFuelService fuel)
        {
            return fuel.ResolveFuelCost(profile, GeneratorFuelService.BaseRadioFuelCost);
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
