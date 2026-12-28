using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Men with a score to settle sometimes come looking for the player during a raid.</summary>
    public static class GrudgePolicy
    {
        public const int MaxAvengers = 3;
        private const double BaseChance = 0.15;
        private const double ChancePerMan = 0.07;
        private const double MostChance = 0.6;

        /// <summary>With so many enemies about, before the raid's own luck.</summary>
        public static double Chance(int enemies)
        {
            return enemies <= 0 ? 0 : Math.Min(MostChance, BaseChance + ChancePerMan * enemies);
        }

        /// <summary>
        /// Who sets out this time, all of one faction, or nobody. A truce and membership keep a faction's men at home;
        /// its chief and the wounded never go, nor does anyone who is not free: he has a place in the raid already.
        /// </summary>
        public static List<Person> Pick(CampaignProfile profile, Random rng, Predicate<Person> isFree = null)
        {
            var groups = new List<List<Person>>();
            foreach (var faction in FactionStandingPolicy.All)
            {
                if (profile?.War != null && (DiplomacyPolicy.HasTruce(profile.War, faction.FactionId) || DiplomacyPolicy.IsMember(profile.War, faction.FactionId)))
                    continue;
                PeopleRoster.Known(profile, faction.FactionId, out _, out var enemies);
                BasePolicy.Residents(profile, faction.FactionId, out var chief);
                enemies.RemoveAll(p => p.WoundedFor > 0 || p == chief || (isFree != null && !isFree(p)) || DiplomacyPolicy.IsHeld(profile?.War, p.Id));
                if (enemies.Count > 0)
                    groups.Add(enemies);
            }

            var all = groups.Sum(g => g.Count);
            // The odds themselves differ from raid to raid.
            if (all == 0 || rng.NextDouble() >= Chance(all) * (0.7 + 0.6 * rng.NextDouble()))
                return new List<Person>();
            var one = rng.Next(all);
            var group = groups.First(g => (one -= g.Count) < 0);
            return group.OrderBy(_ => rng.Next()).Take(1 + rng.Next(MaxAvengers)).ToList();
        }
    }
}
