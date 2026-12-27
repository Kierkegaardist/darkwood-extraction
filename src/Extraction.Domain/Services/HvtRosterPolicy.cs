using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Who the boss of a raid is, and how it fights this time.</summary>
    public static class HvtRosterPolicy
    {
        private const int SeedSalt = 0x5B0555;

        /// <summary>The bosses that may hold the sector: its own first.</summary>
        public static IEnumerable<HvtBossConfig> Candidates(RaidDefinition raid)
        {
            return new[] { raid?.HvtBoss }.Concat(raid?.OtherHvtBosses ?? new List<HvtBossConfig>()).Where(b => b != null && b.Enabled);
        }

        /// <summary>Every boss that can be met in the sector.</summary>
        public static IEnumerable<HvtBossConfig> All(RaidDefinition raid)
        {
            return Candidates(raid).Concat(new[] { raid?.ResidentBoss }.Where(b => b != null && b.Enabled));
        }

        public static string IdOf(RaidDefinition raid, HvtBossConfig boss)
        {
            return string.IsNullOrEmpty(boss?.BossId) ? raid?.SectorId ?? string.Empty : boss.BossId;
        }

        /// <summary>Rolls the raid's boss and the fights into the given raid, which must be a copy of the catalog's.</summary>
        public static void Roll(RaidDefinition raid, int worldSeed)
        {
            if (raid == null)
                return;
            var rng = new Random(worldSeed ^ SeedSalt);
            var boss = Pick(Candidates(raid).ToList(), b => b.Weight, rng);
            if (boss != null)
                raid.HvtBoss = Resolve(raid, boss, rng);
            if (raid.ResidentBoss != null)
                raid.ResidentBoss = Resolve(raid, raid.ResidentBoss, rng);
        }

        private static HvtBossConfig Resolve(RaidDefinition raid, HvtBossConfig boss, Random rng)
        {
            var resolved = boss.Clone();
            resolved.BossId = IdOf(raid, boss);
            var fight = Pick(boss.Fights ?? new List<HvtFightConfig>(), f => f.Weight, rng)?.Clone() ?? new HvtFightConfig();
            resolved.Fight = fight;
            resolved.HealthMultiplier *= fight.HealthMultiplier;
            resolved.DamageMultiplier *= fight.DamageMultiplier;
            if (fight.GuardPrefabs != null)
                resolved.GuardPrefabs = fight.GuardPrefabs;
            if (fight.GuardCount.HasValue)
                resolved.GuardCount = fight.GuardCount.Value;
            if (!string.IsNullOrEmpty(fight.RangedArchetype))
                resolved.RangedArchetype = fight.RangedArchetype;
            return resolved;
        }

        private static T Pick<T>(IList<T> choices, Func<T, int> weight, Random rng) where T : class
        {
            var total = choices.Sum(c => Math.Max(0, weight(c)));
            if (total == 0)
                return choices.FirstOrDefault();
            var roll = rng.Next(total);
            foreach (var choice in choices)
            {
                roll -= Math.Max(0, weight(choice));
                if (roll < 0)
                    return choice;
            }
            return choices.Last();
        }
    }
}
