using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>What is different about a sector today. The defaults change nothing.</summary>
    public sealed class RaidConditionDefinition
    {
        public string ConditionId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string ShortTag { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public float DaylightMultiplier { get; set; } = 1f;
        public int OverrideDayStartMinute { get; set; } = -1;
        public int HighValueWeightBonus { get; set; }
        public float KeyChanceMultiplier { get; set; } = 1f;
        public int ExtraFieldCaches { get; set; }
        public bool DoubleTransmission { get; set; }
        public bool ExtraArmedConvoy { get; set; }
        public bool DoubleNightSalvage { get; set; }
        public int ExtractCreditBonus { get; set; }
        public int ExtractEssenceBonus { get; set; }
        public bool EssenceBonusRequiresNight { get; set; }
        public bool CreditBonusRequiresNight { get; set; }
        public int HeatBonus { get; set; }
    }

    /// <summary>
    /// Decides the condition of each sector. It follows from the campaign, its condition epoch and the sector alone,
    /// so the briefing and the deployment always agree. The epoch only advances when a raid or siege is settled.
    /// </summary>
    public static class RaidConditionService
    {
        public const string ClearId = "clear";
        public const string DenseFogId = "dense_fog";
        public const string StormId = "storm";
        public const string EarlyDuskId = "early_dusk";
        public const string ArmedConvoyId = "armed_convoy";
        public const string DoubleTransmissionId = "double_transmission";

        private const string IntroSectorId = "dry_meadow";
        private const int ClearWeight = 30;
        private const int OtherWeight = 14;
        private const int MaxHighValueWeight = 95;

        /// <summary>In the order of the roll, clear first.</summary>
        public static IReadOnlyList<RaidConditionDefinition> AllConditions { get; } = Array.AsReadOnly(new[]
        {
            new RaidConditionDefinition
            {
                ConditionId = ClearId,
                DisplayName = "CLEAR SKIES",
                ShortTag = "CLEAR",
                Summary = "Nothing unusual reported."
            },
            new RaidConditionDefinition
            {
                ConditionId = DenseFogId,
                DisplayName = "DENSE FOG",
                ShortTag = "FOG",
                Summary = "Better loot and key odds. +100 CR on extract.",
                HighValueWeightBonus = 12,
                KeyChanceMultiplier = 1.5f,
                ExtractCreditBonus = 100
            },
            new RaidConditionDefinition
            {
                ConditionId = StormId,
                DisplayName = "HEAVY STORM",
                ShortTag = "STORM",
                Summary = "Better loot. +1 essence and +10 heat on extract.",
                HighValueWeightBonus = 10,
                ExtractEssenceBonus = 1,
                HeatBonus = 10
            },
            new RaidConditionDefinition
            {
                ConditionId = EarlyDuskId,
                DisplayName = "EARLY DUSK",
                ShortTag = "DUSK",
                Summary = "35% less daylight. Night: double salvage, +150 CR, +1 essence.",
                DaylightMultiplier = 0.65f,
                OverrideDayStartMinute = 850,
                DoubleNightSalvage = true,
                ExtractEssenceBonus = 1,
                EssenceBonusRequiresNight = true,
                ExtractCreditBonus = 150,
                CreditBonusRequiresNight = true
            },
            new RaidConditionDefinition
            {
                ConditionId = ArmedConvoyId,
                DisplayName = "ARMED CONVOY",
                ShortTag = "CONVOY",
                Summary = "Armed convoy, one extra cache. +150 CR and +10 heat on extract.",
                ExtraArmedConvoy = true,
                ExtraFieldCaches = 1,
                ExtractCreditBonus = 150,
                HeatBonus = 10
            },
            new RaidConditionDefinition
            {
                ConditionId = DoubleTransmissionId,
                DisplayName = "SIGNAL SURGE",
                ShortTag = "2x RADIO",
                Summary = "Two transmissions to intercept. +100 CR on extract.",
                DoubleTransmission = true,
                ExtractCreditBonus = 100
            }
        });

        /// <summary>Clear for an id that is missing or unknown, as in runs from before there were conditions.</summary>
        public static RaidConditionDefinition Find(string conditionId)
        {
            return AllConditions.FirstOrDefault(c => string.Equals(c.ConditionId, conditionId, StringComparison.OrdinalIgnoreCase)) ?? AllConditions[0];
        }

        public static RaidConditionDefinition RollForSector(CampaignProfile profile, string sectorId)
        {
            // The first raid of a campaign is always an ordinary one.
            if (profile == null || (profile.ConditionEpoch == 0 && string.Equals(sectorId, IntroSectorId, StringComparison.OrdinalIgnoreCase)))
                return AllConditions[0];

            var roll = (int)(Hash(profile.CreatedUtc.Ticks.ToString(CultureInfo.InvariantCulture)
                + "|" + profile.ConditionEpoch.ToString(CultureInfo.InvariantCulture)
                + "|" + (sectorId ?? string.Empty).ToLowerInvariant()) % 100);
            return roll < ClearWeight ? AllConditions[0] : AllConditions[1 + (roll - ClearWeight) / OtherWeight];
        }

        /// <summary>The raid as it plays under the condition. Always a copy: the given raid is never changed.</summary>
        public static RaidDefinition ApplyToRaid(RaidDefinition baseRaid, RaidConditionDefinition condition)
        {
            if (baseRaid == null)
                return null;
            var derived = baseRaid.Clone();
            if (condition == null || condition.ConditionId == ClearId)
                return derived;

            if (condition.DaylightMultiplier != 1f)
            {
                var factor = Math.Max(0f, condition.DaylightMultiplier);
                derived.DaylightDurationSeconds = Math.Max(1f, derived.DaylightDurationSeconds * factor);
                derived.TwilightWarningSeconds = Clamp(derived.TwilightWarningSeconds * factor, derived.DaylightDurationSeconds);
                derived.AmberWarningSeconds = Clamp(derived.AmberWarningSeconds * factor, derived.TwilightWarningSeconds);
                derived.FinalWarningSeconds = Clamp(derived.FinalWarningSeconds * factor, derived.AmberWarningSeconds);
            }
            if (condition.OverrideDayStartMinute >= 0)
                derived.NativeDayStartMinute = condition.OverrideDayStartMinute;

            if (condition.HighValueWeightBonus != 0)
            {
                derived.HotZoneHighValueWeight = Weight(derived.HotZoneHighValueWeight + condition.HighValueWeightBonus);
                derived.OutskirtsHighValueWeight = Weight(derived.OutskirtsHighValueWeight + condition.HighValueWeightBonus);
            }

            var keys = derived.KeyDrops;
            if (keys != null && condition.KeyChanceMultiplier != 1f)
            {
                // Both HVT chances share one roll, so together they may not exceed 1. The sector's own key goes first.
                keys.HvtOwnKeyChance = Clamp(keys.HvtOwnKeyChance * condition.KeyChanceMultiplier, 1f);
                keys.HvtNextKeyChance = Clamp(keys.HvtNextKeyChance * condition.KeyChanceMultiplier, 1f - keys.HvtOwnKeyChance);
                keys.LastTransmissionOwnKeyChance = Clamp(keys.LastTransmissionOwnKeyChance * condition.KeyChanceMultiplier, 1f);
                keys.HighValueContainerOwnKeyChance = Clamp(keys.HighValueContainerOwnKeyChance * condition.KeyChanceMultiplier, 1f);
            }

            if (condition.ExtraFieldCaches > 0 && derived.FieldCaches != null && derived.FieldCaches.Enabled)
                derived.FieldCaches.Count += condition.ExtraFieldCaches;
            return derived;
        }

        private static float Clamp(float value, float max) => Math.Max(0f, Math.Min(max, value));

        private static int Weight(int value) => Math.Max(0, Math.Min(MaxHighValueWeight, value));

        /// <summary>FNV-1a hardly moves the high bits for inputs that differ only at the end; the mixing spreads them.</summary>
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
    }
}
