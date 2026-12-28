using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>What is still missing, for example "RENOWN 1/3, EXTRACTIONS 0/2, THE TRADER QUEST: THE WAY SOUTH". Empty for an open sector.</summary>
        public static string FormatRequirement(CampaignProfile profile, RaidDefinition raid, ContentCatalog catalog)
        {
            var parts = new List<string>();
            if (raid != null && raid.UnlockMinStanding > (profile?.Standing ?? 0))
                parts.Add("RENOWN " + (profile?.Standing ?? 0) + "/" + raid.UnlockMinStanding);
            if (raid != null && raid.UnlockMinExtractions > (profile?.TotalExtractions ?? 0))
                parts.Add("EXTRACTIONS " + (profile?.TotalExtractions ?? 0) + "/" + raid.UnlockMinExtractions);
            foreach (var flag in raid?.UnlockRequiredFlags ?? new List<string>())
            {
                if (!string.IsNullOrEmpty(flag) && !ContractProgressEvaluator.AreRequiredFlagsMet(profile, new[] { flag }))
                    parts.Add(SourceOf(flag, catalog));
            }
            return string.Join(", ", parts);
        }

        /// <summary>The quest or contract that grants the flag.</summary>
        private static string SourceOf(string flag, ContentCatalog catalog)
        {
            foreach (var line in ContractProgressEvaluator.Questlines(catalog))
            {
                var quest = line.Steps?.FirstOrDefault(step => string.Equals(step?.Contract?.GrantsFlag, flag, StringComparison.OrdinalIgnoreCase))?.Contract;
                if (quest != null)
                    return ((catalog.FindMerchant(line.MerchantId)?.DisplayName + " QUEST: ").TrimStart() + quest.Title).ToUpperInvariant();
            }
            return flag.Replace('_', ' ').ToUpperInvariant();
        }
    }
}
