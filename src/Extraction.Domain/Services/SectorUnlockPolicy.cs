using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>The one rule for when a sector may be entered. Every threshold the sector sets must be met.</summary>
    public static class SectorUnlockPolicy
    {
        public static bool IsUnlocked(CampaignProfile profile, RaidDefinition raid)
        {
            if (raid == null)
                return false;
            if (!ContractProgressEvaluator.AreRequiredFlagsMet(profile, raid.UnlockRequiredFlags))
                return false;
            if (raid.UnlockMinStanding <= 0 && raid.UnlockMinExtractions <= 0)
                return true;
            return profile != null
                && profile.Standing >= raid.UnlockMinStanding
                && profile.TotalExtractions >= raid.UnlockMinExtractions;
        }

        /// <summary>For example "REQUIRES STANDING 3 AND 2 EXTRACTIONS AND CHAPTER2 SWAMP KEY". Empty for a sector that is always open.</summary>
        public static string FormatRequirement(RaidDefinition raid)
        {
            var parts = new List<string>();
            if (raid != null && raid.UnlockMinStanding > 0)
                parts.Add("STANDING " + raid.UnlockMinStanding);
            if (raid != null && raid.UnlockMinExtractions > 0)
                parts.Add(raid.UnlockMinExtractions + " EXTRACTIONS");
            foreach (var flag in raid?.UnlockRequiredFlags ?? new List<string>())
            {
                if (!string.IsNullOrEmpty(flag))
                    parts.Add(flag.Replace('_', ' ').ToUpperInvariant());
            }
            return parts.Count == 0 ? string.Empty : "REQUIRES " + string.Join(" AND ", parts);
        }
    }
}
