using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// Pure rules of the hideout generator: how much fuel it holds, what a powered action costs, and what a
    /// gasoline can is worth. Nothing here changes a profile.
    /// </summary>
    public sealed class GeneratorFuelService : IGeneratorFuelService
    {
        public const int BaseRadioFuelCost = 8;
        public const int BaseTier2CraftFuelCost = 3;
        public const int BaseTier3CraftFuelCost = 6;
        public const int BaseRepairFuelCost = 4;
        public const int BaseWeaponUpgradeFuelCost = 4;
        public const int BaseEmergencyTreatmentFuelCost = 5;
        public const int BaseOvenCookFuelCost = 10;
        public const int BaseSawLogFuelCost = 4;
        public const float DurabilityPerFuelUnit = 2f;
        public const float GasolineNominalDurability = 200f;

        public int GetMaxFuelCapacity(CampaignProfile profile)
        {
            return HideoutState.BaseGeneratorCapacity + OvenPerkService.GetBonusGeneratorCapacity(profile?.Hideout);
        }

        public int GetCurrentFuelUnits(CampaignProfile profile)
        {
            return Math.Max(0, profile?.Hideout?.GeneratorFuelUnits ?? 0);
        }

        public bool IsGeneratorOn(CampaignProfile profile)
        {
            return (profile?.Hideout?.GeneratorOn ?? false) && GetCurrentFuelUnits(profile) > 0;
        }

        public bool IsPowerAvailable(CampaignProfile profile, int requiredFuelUnits)
        {
            return IsGeneratorOn(profile) && GetCurrentFuelUnits(profile) >= Math.Max(0, requiredFuelUnits);
        }

        public int ResolveFuelCost(CampaignProfile profile, int baseFuelCost)
        {
            if (baseFuelCost <= 0)
                return 0;
            var mult = new OvenPerkService().ResolveModifiers(profile).FuelCostMultiplier;
            return mult < 0.999f
                ? Math.Max(1, (int)Math.Ceiling(Math.Round(baseFuelCost * (double)mult, 4)))
                : baseFuelCost;
        }

        /// <summary>Whole fuel units in a can, never rounded up. A negative durability means a full can.</summary>
        public int CalculateFuelFromGasolineDurability(float nativeDurability)
        {
            if (nativeDurability < 0f)
                nativeDurability = GasolineNominalDurability;
            if (!(nativeDurability > 0f)) // also true for NaN
                return 0;
            return (int)Math.Floor(Math.Min(GasolineNominalDurability, nativeDurability) / DurabilityPerFuelUnit);
        }

        public HideoutActionQuote QuoteRefuel(CampaignProfile profile, float nativeDurability)
        {
            var available = CalculateFuelFromGasolineDurability(nativeDurability);
            var headroom = Math.Max(0, GetMaxFuelCapacity(profile) - GetCurrentFuelUnits(profile));
            var transfer = profile == null ? 0 : Math.Min(available, headroom);
            return new HideoutActionQuote
            {
                CampaignRevision = profile?.CampaignRevision ?? 0,
                Action = HideoutActionKind.RefuelGenerator,
                Allowed = transfer > 0,
                FuelDelta = transfer,
                RefusalReason = transfer > 0 ? string.Empty
                    : profile == null ? "No campaign is loaded."
                    : headroom == 0 ? "The generator tank is full."
                    : "The gasoline can is empty."
            };
        }

        /// <summary>
        /// Why an action costing <paramref name="fuelCost"/> cannot be powered right now, or null if it can. All
        /// services word it the same way.
        /// </summary>
        internal static string PowerRefusal(IGeneratorFuelService fuel, CampaignProfile profile, int fuelCost)
        {
            if (!fuel.IsGeneratorOn(profile))
                return "The generator is off.";
            return fuel.IsPowerAvailable(profile, fuelCost)
                ? null
                : $"Not enough generator fuel: {fuelCost} needed, {fuel.GetCurrentFuelUnits(profile)} available.";
        }

        /// <summary>Burns fuel in a profile copy. An empty tank switches the generator off.</summary>
        internal static void Spend(CampaignProfile updated, int fuelCost)
        {
            var hideout = updated.Hideout;
            hideout.GeneratorFuelUnits = Math.Max(0, hideout.GeneratorFuelUnits - Math.Max(0, fuelCost));
            if (hideout.GeneratorFuelUnits == 0)
                hideout.GeneratorOn = false;
        }

        private static int EngineerRank(CampaignProfile profile)
        {
            return OvenPerkService.RankOf(profile, OvenPerkService.EngineerBranchId);
        }
    }
}
