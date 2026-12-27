using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public sealed class InsuranceQuote
    {
        public bool Enabled { get; set; }
        public int EligibleCount { get; set; }
        public int Fee { get; set; }
        public int RecoveryPercent { get; set; }
        public int MaturesAfterOperations { get; set; }
        public HashSet<string> EligibleInstanceIds { get; set; } = new HashSet<string>();
        public string RefusalReason { get; set; } = string.Empty;
    }

    /// <summary>What can be insured, what it costs, and what comes back after a death.</summary>
    public static class RaidInsurancePolicy
    {
        public const string StatusRefunded = "Refunded";
        public const string StatusExpired = "Expired";
        public const string StatusForfeited = "Forfeited";
        public const string StatusRecovered = "Recovered";
        public const string StatusNothingRecovered = "NothingRecovered";

        private static readonly HashSet<string> InsurableGear = new HashSet<string>(StringComparer.Ordinal)
        {
            "torch", "flashlight", "flashlight_02", "lantern", "beartrap", "chainTrap", "armor_light"
        };

        /// <summary>For everything carried in the hotbar and backpack. The secure pouch survives a death anyway.</summary>
        public static InsuranceQuote Quote(HomeInventorySnapshot home, ContentCatalog catalog, CampaignProfile profile = null)
        {
            var config = catalog?.Balance?.Insurance;
            if (config == null || !config.Enabled)
                return new InsuranceQuote { RefusalReason = "Raid insurance is not available." };

            var mods = profile != null ? new OvenPerkService().ResolveModifiers(profile) : HideoutPerkModifiers.Default;
            var quote = new InsuranceQuote
            {
                Enabled = true,
                RecoveryPercent = mods.BonusInsuranceRecoveryPercent > 0
                    ? Math.Min(95, Percent(config.RecoveryPercent) + mods.BonusInsuranceRecoveryPercent)
                    : Percent(config.RecoveryPercent),
                MaturesAfterOperations = Math.Max(0, config.MaturesAfterOperations),
                EligibleInstanceIds = new HashSet<string>(StringComparer.Ordinal)
            };
            var value = 0.0;
            foreach (var item in InventoryOperations.EnumerateItems(home?.Hotbar).Concat(InventoryOperations.EnumerateItems(home?.PlayerInventory)))
            {
                if (!IsEligible(item, catalog))
                    continue;
                quote.EligibleCount++;
                if (!string.IsNullOrEmpty(item.InstanceId))
                    quote.EligibleInstanceIds.Add(item.InstanceId);
                var entry = catalog.FindItem(item.TypeId);
                // A negative durability is the "full" sentinel. Loaded rounds are neither charged for nor returned.
                var condition = item.Durability < 0f || entry.NominalDurability <= 0f ? 1.0
                    : Math.Min(1.0, item.Durability / (double)entry.NominalDurability);
                value += Math.Max(0, entry.BaseBuyPrice) * condition;
            }

            if (quote.EligibleCount == 0)
            {
                quote.RefusalReason = "Nothing you carry can be insured.";
                return quote;
            }
            // Rounded first, so that a float error never costs an extra credit.
            var rawFee = Math.Ceiling(Math.Round(value * Math.Max(0, config.FeePercent) / 100.0, 3));
            var baseFee = Math.Max(Math.Max(0, config.MinimumFee), rawFee);
            var scaledFee = mods.InsuranceFeeMultiplier < 0.999f
                ? Math.Max(baseFee > 0 ? 1 : 0, Math.Ceiling(Math.Round(baseFee * (double)mods.InsuranceFeeMultiplier, 3)))
                : baseFee;
            quote.Fee = (int)Math.Min(int.MaxValue, scaledFee);
            return quote;
        }

        /// <summary>
        /// Single pieces of lasting equipment only. Anything cheap that stacks or is used up would water down the
        /// draw for the gear that matters, or be insured just to be consumed.
        /// </summary>
        public static bool IsEligible(SerializedItem item, ContentCatalog catalog)
        {
            if (item == null || item.Amount != 1 || InventoryOperations.IsIssued(item) || item.IsRecipe || !string.IsNullOrEmpty(item.RecipeFor))
                return false;
            var entry = catalog?.FindItem(item.TypeId);
            return entry != null && entry.MaxStack == 1
                && (string.Equals(entry.Category, "firearm", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.Category, "melee", StringComparison.OrdinalIgnoreCase)
                    || InsurableGear.Contains(entry.TypeId));
        }

        public static bool HasMaturedDeliveries(CampaignProfile profile)
        {
            return CountMaturedItems(profile) > 0;
        }

        /// <summary>In units, like every other item count.</summary>
        public static int CountMaturedItems(CampaignProfile profile)
        {
            return InventoryOperations.CountItems(MaturedItems(profile));
        }

        internal static bool IsMatured(InsuranceDelivery delivery)
        {
            return delivery != null && delivery.RemainingOperations <= 0;
        }

        internal static IEnumerable<SerializedItem> MaturedItems(CampaignProfile profile)
        {
            return (profile?.InsuranceDeliveries ?? new List<InsuranceDelivery>())
                .Where(d => IsMatured(d) && d.Items != null)
                .SelectMany(d => d.Items)
                .Where(i => !InventoryOperations.IsEmpty(i));
        }

        /// <summary>
        /// Charges the fee and returns the terms for the ledger, or null when no insurance was asked for. Throws,
        /// changing nothing, when it cannot be sold. The home must be the exact inventory about to be deployed.
        /// </summary>
        public static RaidInsuranceLedger Underwrite(CampaignProfile profile, HomeInventorySnapshot home, DeploymentOptions options, ContentCatalog catalog)
        {
            if (options?.Insure != true)
                return null;
            var quote = Quote(home, catalog, profile);
            if (!quote.Enabled || quote.EligibleCount == 0)
                throw new InvalidOperationException(quote.RefusalReason);
            if (options.QuotedInsuranceFee > 0 && quote.Fee > options.QuotedInsuranceFee)
                throw new InvalidOperationException($"The insurance fee is now {quote.Fee}, not {options.QuotedInsuranceFee}. Check it and deploy again.");
            if (profile.Credits < quote.Fee)
                throw new InvalidOperationException($"Not enough credits for insurance: {quote.Fee} needed, {profile.Credits} available.");
            profile.Credits -= quote.Fee;
            return new RaidInsuranceLedger
            {
                FeePaid = quote.Fee,
                InsuredInstanceIds = quote.EligibleInstanceIds.OrderBy(id => id, StringComparer.Ordinal).ToList(),
                RecoveryPercent = quote.RecoveryPercent,
                MaturesAfterOperations = quote.MaturesAfterOperations
            };
        }

        /// <summary>One raid or siege has been finished. Must come before any delivery of its own is added.</summary>
        internal static void Tick(CampaignProfile profile)
        {
            foreach (var delivery in profile.InsuranceDeliveries)
                delivery.RemainingOperations = Math.Max(0, delivery.RemainingOperations - 1);
        }

        /// <summary>
        /// What the insurer finds of the lost items. The run id alone decides, ids of the returned copies included,
        /// so that settling the same run again after a crash gives exactly the same.
        /// </summary>
        internal static List<SerializedItem> Recover(string runId, RaidInsuranceLedger insurance, IEnumerable<SerializedItem> lost, IEnumerable<SerializedItem> returned)
        {
            var insured = new HashSet<string>(insurance.InsuredInstanceIds ?? new List<string>(), StringComparer.Ordinal);
            insured.ExceptWith(returned.Select(i => i.InstanceId ?? string.Empty));
            var candidates = lost.Where(i => !InventoryOperations.IsIssued(i) && insured.Remove(i.InstanceId ?? string.Empty)).ToList();

            // Whole hundredths, so there is no rounding: the rest is the chance, in percent, of one more item.
            var share = (long)Percent(insurance.RecoveryPercent) * candidates.Count;
            var count = (int)(share / 100) + (Hash(runId + "#extra") % 100 < share % 100 ? 1 : 0);
            return candidates
                .OrderBy(i => Hash(runId + ":" + i.InstanceId))
                .ThenBy(i => i.InstanceId, StringComparer.Ordinal)
                .Take(count)
                .Select(i =>
                {
                    var copy = i.Clone();
                    copy.InstanceId = DeriveId(runId + ":" + i.InstanceId);
                    copy.Ammo = 0;
                    copy.Origin = ItemOrigin.Standard;
                    copy.IssuedKitId = string.Empty;
                    copy.ShouldBeActive = false;
                    return copy;
                })
                .ToList();
        }

        private static int Percent(int value) => Math.Max(0, Math.Min(100, value));

        /// <summary>FNV-1a hardly moves the high bits for ids that differ only at the end; the mixing spreads them.</summary>
        private static uint Hash(string value)
        {
            unchecked
            {
                var hash = (uint)HideoutFortificationCatalog.ComputeFnv1a(value);
                hash ^= hash >> 16;
                hash *= 0x85ebca6b;
                hash ^= hash >> 13;
                hash *= 0xc2b2ae35;
                return hash ^ (hash >> 16);
            }
        }

        /// <summary>Looks like any other instance id, but is always the same for the same input.</summary>
        private static string DeriveId(string value)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = new byte[16];
                Array.Copy(sha.ComputeHash(Encoding.UTF8.GetBytes(value)), bytes, bytes.Length);
                return new Guid(bytes).ToString("N");
            }
        }
    }
}
