using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Every boss has one part that nobody can make or sell.</summary>
    public static class BossPartPolicy
    {
        public const double Chance = 0.25;

        public static WeaponPart Of(WeaponPartsConfig config, string bossId)
        {
            return string.IsNullOrEmpty(bossId) ? null : config?.Parts?.FirstOrDefault(p => p != null && string.Equals(p.BossId, bossId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The part he leaves, or null. Sure until the player has come home from a raid in which he left it.</summary>
        public static WeaponPart Roll(WeaponPartsConfig config, CampaignProfile profile, string bossId, double roll)
        {
            var part = Of(config, bossId);
            return part != null && (profile?.Hideout?.BossPartsLeft?.Contains(part.PartId) != true || roll < Chance) ? part : null;
        }

        public static void Record(CampaignProfile profile, IEnumerable<string> partIds)
        {
            foreach (var id in (partIds ?? Enumerable.Empty<string>()).Where(id => !string.IsNullOrEmpty(id) && !profile.Hideout.BossPartsLeft.Contains(id)))
                profile.Hideout.BossPartsLeft.Add(id);
        }
    }
}
