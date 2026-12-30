using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Bosses the player has killed and got home from. Each boss unlocks its trophy.</summary>
    public static class HideoutTrophyPolicy
    {
        /// <summary>Kills by boss. A sector's own boss goes by the sector. Campaigns from before the count existed are read from their run history.</summary>
        public static Dictionary<string, int> Kills(CampaignProfile profile)
        {
            var kills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var counted = profile?.Hideout?.BossKills;
            if (counted != null)
            {
                foreach (var entry in counted.Where(e => !string.IsNullOrEmpty(e.Key) && e.Value > 0))
                    kills[entry.Key] = (kills.TryGetValue(entry.Key, out var same) ? same : 0) + entry.Value;
                return kills;
            }
            foreach (var run in profile?.CompletedRuns ?? new List<CompletedRunRecord>())
            {
                if (run != null && run.HvtDefeated && run.Outcome == RunOutcomeKind.Extracted)
                    Add(kills, run.SectorId);
            }
            return kills;
        }

        /// <summary>Call it before the run joins the history, or its kill would count twice.</summary>
        public static void RecordExtraction(CampaignProfile profile, string sectorId, CapturedRaidFacts facts)
        {
            var kills = Kills(profile);
            if (facts?.BossesDefeated?.Count > 0)
            {
                foreach (var bossId in facts.BossesDefeated)
                    Add(kills, bossId);
            }
            // A raid that was captured before bosses had ids.
            else if (facts?.HvtDefeated == true)
                Add(kills, sectorId);
            profile.Hideout.BossKills = kills;
            BossPartPolicy.Record(profile, facts?.BossPartsLeft);
        }

        public static int KillsFor(CampaignProfile profile, FurnitureDefinition trophy)
        {
            return Kills(profile).TryGetValue(trophy?.BossId ?? string.Empty, out var count) ? count : 0;
        }

        public static string BossName(ContentCatalog catalog, FurnitureDefinition trophy)
        {
            var name = (catalog?.Raids?.Raids ?? new List<RaidDefinition>()).Where(r => r != null)
                .SelectMany(raid => HvtRosterPolicy.All(raid).Select(boss => new { Id = HvtRosterPolicy.IdOf(raid, boss), boss.BossName }))
                .FirstOrDefault(b => string.Equals(b.Id, trophy?.BossId, StringComparison.OrdinalIgnoreCase))?.BossName;
            return string.IsNullOrWhiteSpace(name) ? "SECTOR BOSS" : name;
        }

        private static void Add(Dictionary<string, int> kills, string bossId)
        {
            if (string.IsNullOrEmpty(bossId))
                return;
            kills.TryGetValue(bossId, out var count);
            kills[bossId] = count == int.MaxValue ? count : count + 1;
        }
    }
}
