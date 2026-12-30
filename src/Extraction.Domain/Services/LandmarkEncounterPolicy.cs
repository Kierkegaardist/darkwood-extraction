using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public enum LandmarkPosture
    {
        Roaming,
        Standing,
        Sleeping
    }

    public enum SiteEncounterKind
    {
        /// <summary>Nobody.</summary>
        Empty,
        /// <summary>The game's own creatures stayed.</summary>
        Native,
        /// <summary>The group the config names for this landmark.</summary>
        Defenders,
        /// <summary>A group from the sector's pool.</summary>
        Landmark,
        /// <summary>The raid's boss lives here, so nobody else does.</summary>
        Hvt
    }

    /// <summary>One place of the raid as it was found.</summary>
    public sealed class EncounterSite
    {
        /// <summary>A border place has two: its scene and the location inside.</summary>
        public List<string> Ids { get; } = new List<string>();
        public string Id { get { return Ids.Count > 0 ? Ids[0] : string.Empty; } }
        public EncounterSiteClass Class { get; set; }
        /// <summary>Its own creatures were left in.</summary>
        public bool KeptNative { get; set; }
        public int NativeCount { get; set; }
        /// <summary>Only scenery: the game never had anyone there and there is nothing to find.</summary>
        public bool IsScenery { get; set; }
        public bool HasHvt { get; set; }

        public bool Is(string id) => Ids.Contains(id ?? string.Empty, StringComparer.OrdinalIgnoreCase);
    }

    public sealed class SiteEncounter
    {
        public EncounterSite Site { get; set; }
        public SiteEncounterKind Kind { get; set; }
        /// <summary>For Defenders.</summary>
        public PoiDefenderGroupConfig Defenders { get; set; }
        /// <summary>For Landmark.</summary>
        public LandmarkGroupConfig Group { get; set; }
        public int Count { get; set; }
        public LandmarkPosture Posture { get; set; }
        /// <summary>For the group's own random stream.</summary>
        public int Seed { get; set; }
    }

    /// <summary>
    /// Who is at which place in a raid. Native creatures, configured defenders and random groups share one roll per
    /// site, so that together they still leave many places empty.
    /// </summary>
    public static class LandmarkEncounterPolicy
    {
        public const string OutsiderRole = "outsider";
        public const string ScavRole = "scav";
        private const int SeedSalt = 0x4C4D454E;
        /// <summary>For an occupied place that has defenders of its own: the chance that it is them.</summary>
        private const double DefenderShare = 0.6;

        public static bool IsHumanRole(string role)
        {
            return string.Equals(role, ScavRole, StringComparison.OrdinalIgnoreCase) || IsOutsiderRole(role);
        }

        public static bool IsOutsiderRole(string role)
        {
            return string.Equals(role, OutsiderRole, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>One entry per site, in the order given.</summary>
        public static List<SiteEncounter> Plan(RaidDefinition raid, NativeEncountersConfig native, int worldSeed, IList<EncounterSite> sites)
        {
            var plan = (sites ?? new List<EncounterSite>()).Select(s => new SiteEncounter { Site = s }).ToList();
            var config = raid?.LandmarkEncounters ?? new LandmarkEncounterConfig { Enabled = false };
            var rng = new Random(worldSeed ^ SeedSalt);
            var order = plan.OrderBy(_ => rng.Next()).ToList();
            var used = new Dictionary<LandmarkGroupConfig, int>();
            var enemies = 0;

            // A kept native place stands apart: one den of 26 dogs would otherwise empty the whole sector.
            foreach (var entry in order)
            {
                // Every site takes the same number of draws, so that one site's roll never depends on another's.
                entry.Seed = rng.Next();
                var site = entry.Site;
                if (site.HasHvt)
                    entry.Kind = SiteEncounterKind.Hvt;
                else if (site.KeptNative && site.Class == EncounterSiteClass.Sometimes)
                    entry.Kind = SiteEncounterKind.Native;
            }

            var open = order.Where(e => e.Kind == SiteEncounterKind.Empty).ToList();
            foreach (var entry in open)
            {
                var own = new Random(entry.Seed);
                if (own.NextDouble() < Presence(raid, config, native, entry.Site))
                    Fill(entry, own);
            }

            // A raid that came out too quiet gets more, at places picked at random and never beyond the usual share.
            var candidates = open.Where(e => !e.Site.IsScenery).ToList();
            var most = (int)(candidates.Count * Math.Min(native?.MaxOccupancy ?? 0f, 0.5f));
            foreach (var entry in candidates.Where(e => e.Kind == SiteEncounterKind.Empty && e.Site.Class == EncounterSiteClass.Ordinary))
            {
                if (enemies >= config.MinEnemies || candidates.Count(e => e.Kind != SiteEncounterKind.Empty) >= most)
                    break;
                Fill(entry, new Random(entry.Seed ^ SeedSalt));
            }

            return plan;

            void Fill(SiteEncounter entry, Random own)
            {
                var defenders = DefendersOf(raid, entry.Site);
                if (defenders.Count > 0 && (!config.Enabled || defenders.Any(d => d.IsFront) || own.NextDouble() < DefenderShare))
                {
                    var chosen = defenders[own.Next(defenders.Count)];
                    var size = Count(own, chosen.MinCount, chosen.MaxCount);
                    if (enemies + size > config.MaxEnemies && config.Enabled)
                        return;
                    entry.Kind = SiteEncounterKind.Defenders;
                    entry.Defenders = chosen;
                    entry.Count = size;
                    enemies += size;
                    return;
                }

                if (!config.Enabled)
                    return;
                var choices = (config.Groups ?? new List<LandmarkGroupConfig>()).Where(g => g != null && g.Weight > 0
                    && (entry.Site.Class != EncounterSiteClass.Boss || g.NearBoss)
                    && (g.MaxGroups <= 0 || !used.TryGetValue(g, out var times) || times < g.MaxGroups)
                    && enemies + Math.Max(1, g.MinCount) <= config.MaxEnemies).ToList();
                if (choices.Count == 0)
                    return;
                var roll = own.Next(choices.Sum(g => g.Weight));
                var group = choices.First(g => (roll -= g.Weight) < 0);
                used.TryGetValue(group, out var before);
                used[group] = before + 1;
                entry.Kind = SiteEncounterKind.Landmark;
                entry.Group = group;
                entry.Count = Math.Min(Count(own, group.MinCount, group.MaxCount), config.MaxEnemies - enemies);
                entry.Posture = PostureOf(group, own);
                enemies += entry.Count;
            }

            LandmarkPosture PostureOf(LandmarkGroupConfig group, Random own)
            {
                var roll = own.NextDouble();
                if (roll < config.StandingShare)
                    return LandmarkPosture.Standing;
                return roll < config.StandingShare + config.SleepingShare && !IsHumanRole(group.Role) ? LandmarkPosture.Sleeping : LandmarkPosture.Roaming;
            }
        }

        /// <summary>The planned and the real state of every site that is not empty in both, for the log.</summary>
        public static string DescribeOccupancy(IList<SiteEncounter> plan, IDictionary<EncounterSite, List<string>> found)
        {
            var occupied = plan.Count(e => found.TryGetValue(e.Site, out var who) && who.Count > 0);
            var lines = plan.Select(e =>
            {
                found.TryGetValue(e.Site, out var who);
                var real = who == null || who.Count == 0 ? "none"
                    : string.Join("+", who.GroupBy(w => w).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key + " " + g.Count()));
                return e.Kind == SiteEncounterKind.Empty && real == "none" ? null : $"{e.Site.Id}[{e.Kind}]={real}";
            }).Where(line => line != null);
            return $"occupied {occupied}/{plan.Count}, planned {plan.Count(e => e.Kind != SiteEncounterKind.Empty)}; {string.Join(", ", lines)}";
        }

        /// <summary>The chance that somebody was put there, given that the game's own creatures are gone.</summary>
        private static double Presence(RaidDefinition raid, LandmarkEncounterConfig config, NativeEncountersConfig native, EncounterSite site)
        {
            var defenders = DefendersOf(raid, site);
            var chance = defenders.Count > 0 ? defenders.Max(d => d.PresenceChance)
                : !config.Enabled ? 0f : site.IsScenery ? config.SceneryPresenceChance : config.PresenceChance;
            if (site.Class != EncounterSiteClass.Sometimes || native == null)
                return chance;
            // Whoever stayed counts towards the share of raids in which the place is taken.
            return native.KeepNativeChance >= native.MaxOccupancy ? 0.0
                : Math.Min(chance, (native.MaxOccupancy - native.KeepNativeChance) / (1.0 - native.KeepNativeChance));
        }

        private static List<PoiDefenderGroupConfig> DefendersOf(RaidDefinition raid, EncounterSite site)
        {
            return site.Class == EncounterSiteClass.Boss ? new List<PoiDefenderGroupConfig>()
                : (raid?.PoiDefenders ?? new List<PoiDefenderGroupConfig>())
                    .Where(d => d != null && d.MaxCount > 0 && d.Prefabs?.Count > 0 && site.Is(d.LandmarkId)).ToList();
        }

        private static int Count(Random rng, int min, int max)
        {
            var least = Math.Max(1, min);
            return rng.Next(least, Math.Max(least, max) + 1);
        }
    }
}
