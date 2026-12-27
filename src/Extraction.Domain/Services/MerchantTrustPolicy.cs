using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// How far each merchant trusts the player. Trust comes from contracts, quests and siege victories, and alone
    /// decides shop tiers and discounts. What happens between factions in the field never touches it.
    /// </summary>
    public static class MerchantTrustPolicy
    {
        public const int MinTrust = 0;
        public const int MaxTrust = 100;
        public const int TrustedDiscountThreshold = 4;
        public const double TrustedBuyDiscountMultiplier = 0.90;

        public static bool IsKnownMerchant(string merchantId)
        {
            return CanonicalId(merchantId).Length > 0;
        }

        /// <summary>The merchant's id as it is saved, or an empty string if the merchant is unknown.</summary>
        public static string CanonicalId(string merchantId)
        {
            return FactionStandingPolicy.Find(merchantId)?.FactionId ?? string.Empty;
        }

        public static int GetTrust(CampaignProfile profile, string merchantId)
        {
            var id = CanonicalId(merchantId);
            if (id.Length == 0 || profile?.MerchantTrust == null)
                return MinTrust;
            if (profile.MerchantTrust.TryGetValue(id, out var value))
                return Clamp(value);
            // The dictionary may have been replaced by one that is case-sensitive.
            foreach (var kv in profile.MerchantTrust)
            {
                if (string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase))
                    return Clamp(kv.Value);
            }
            return MinTrust;
        }

        public static bool IsTrusted(CampaignProfile profile, string merchantId)
        {
            return GetTrust(profile, merchantId) >= TrustedDiscountThreshold;
        }

        /// <summary>Drops unknown merchants, clamps the rest, and gives every missing one the default trust.</summary>
        public static void EnsureInitialized(CampaignProfile profile, int defaultTrust = 0)
        {
            if (profile == null)
                return;
            var normalized = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (profile.MerchantTrust != null)
            {
                foreach (var kv in profile.MerchantTrust)
                {
                    var id = CanonicalId(kv.Key);
                    if (id.Length > 0 && !normalized.ContainsKey(id))
                        normalized[id] = Clamp(kv.Value);
                }
            }
            var initial = Clamp(defaultTrust);
            foreach (var faction in FactionStandingPolicy.All)
            {
                if (!normalized.ContainsKey(faction.FactionId))
                    normalized[faction.FactionId] = initial;
            }
            profile.MerchantTrust = normalized;
        }

        /// <summary>Adjusts a known merchant's trust, clamped to [MinTrust, MaxTrust], and returns the applied delta.</summary>
        public static int Adjust(CampaignProfile profile, string merchantId, int delta)
        {
            var id = CanonicalId(merchantId);
            if (profile == null || id.Length == 0 || delta == 0)
                return 0;
            EnsureInitialized(profile);
            var before = profile.MerchantTrust[id];
            var after = Clamp((long)before + delta);
            profile.MerchantTrust[id] = after;
            return after - before;
        }

        public static int Clamp(long value)
        {
            return (int)Math.Max(MinTrust, Math.Min(MaxTrust, value));
        }
    }
}
