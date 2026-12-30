using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>One group of attackers.</summary>
    public sealed class SiegeWave
    {
        public float StartsAt { get; set; }
        /// <summary>Prefabs, or <see cref="SiegePlanner.Hulk"/>.</summary>
        public List<string> Units { get; } = new List<string>();
        /// <summary>From how many sides of the house. 0 for all of them.</summary>
        public int Sides { get; set; }
        /// <summary>Nothing announces it but the player's own alarm.</summary>
        public bool Silent { get; set; }
        /// <summary>The first unit leads the attack.</summary>
        public bool HasLeader { get; set; }
        /// <summary>Mutants that belong to nobody and fight both sides.</summary>
        public bool Intruders { get; set; }
        /// <summary>What is heard shortly before: <see cref="SiegePlanner.CueDogs"/> and so on. Empty for nothing.</summary>
        public string Cue { get; set; } = string.Empty;
    }

    /// <summary>How one siege goes.</summary>
    public sealed class SiegePlan
    {
        public string Id { get; set; } = string.Empty;
        public List<SiegeWave> Waves { get; } = new List<SiegeWave>();
        /// <summary>Of the health of the men.</summary>
        public float Toughness { get; set; } = 1f;
        /// <summary>On top of how many may be there at once.</summary>
        public int ExtraActive { get; set; }
        /// <summary>When the lights go out for <see cref="SiegePlanner.PowerCutSeconds"/>.</summary>
        public List<float> PowerCuts { get; } = new List<float>();
        /// <summary>The men go for barricades before they go for the player.</summary>
        public bool Wreckers { get; set; }
        /// <summary>So long gunmen stay outside and shoot at whoever shows himself.</summary>
        public float GunsHoldSeconds { get; set; }
    }

    /// <summary>
    /// Decides who attacks the hideout, and how. Every faction and the mutants have several plans; none comes back
    /// before the others have had their turn. The seed decides the details.
    /// </summary>
    public static class SiegePlanner
    {
        public const string Breacher = "Villager3_plank";
        public const string Gunman = "Villager";
        public const string Pitchfork = "VillagerPitchfork";
        public const string Torch = "VillagerTorch";
        public const string PackDog = "Dog";
        public const string Hound = "DogMutated";
        public const string RedChomper = "ChomperRed";
        public const string BlackChomper = "ChomperBlack";
        public const string Spider = "Spider01";
        public const string Swamper = "Swamper1";
        public const string Burster = "Kamikaze";
        /// <summary>A black chomper, but larger.</summary>
        public const string Hulk = "HULK";

        public const string CueDogs = "dogs";
        public const string CueChompers = "chompers";
        public const string CueSwampers = "swampers";
        public const string CueSpiders = "spiders";

        public const float PowerCutSeconds = 7f;
        /// <summary>Later than this not all of them could still arrive, least of all with an alarm that holds them up.</summary>
        public const float LastStartMen = 74f;
        public const float LastStartSwarm = 80f;
        private const float SmallestGap = 9f;
        private const int LongestHistory = 40;
        private const double IntruderChance = 0.2;

        private static readonly string[] Swarm = { "mixed", "dog_pack", "chompers", "hulk", "vermin", "swamp", "late" };
        // The first of each is the plainest: it is how that faction attacks for the first time.
        private static readonly Dictionary<string, string[]> Men = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["wolfman"] = new[] { "flank", "dogs_first", "big_pack", "rush" },
            ["trader"] = new[] { "pincer", "covering_fire", "all_armed", "probe" },
            ["piotrek"] = new[] { "steady", "power_cuts", "wreckers", "slab" },
            ["the_three"] = new[] { "surround", "silent", "beasts", "trickle" }
        };
        private static readonly string[] Nobody = { "pincer", "probe" };

        private static readonly Dictionary<string, float> Costs = new Dictionary<string, float>
        {
            [Breacher] = 1.1f, [Gunman] = 1.5f, [Pitchfork] = 1f, [Torch] = 1f, [PackDog] = 0.6f, [Hound] = 0.85f,
            [RedChomper] = 1.8f, [BlackChomper] = 2.6f, [Spider] = 0.4f, [Swamper] = 1.4f, [Burster] = 1.2f, [Hulk] = 5f
        };

        public static IReadOnlyList<string> PlansOf(SiegeKind kind, string factionId)
        {
            return kind == SiegeKind.NightfallSwarm ? Swarm : Men.TryGetValue(factionId ?? string.Empty, out var plans) ? plans : Nobody;
        }

        public static bool IsMan(string unit)
        {
            return unit == Breacher || unit == Gunman || unit == Pitchfork || unit == Torch;
        }

        /// <summary>What a siege is worth in all, so that many weak attackers stand against few strong ones.</summary>
        public static float CostOf(SiegePlan plan)
        {
            return plan.Waves.Where(w => !w.Intruders).SelectMany(w => w.Units).Sum(u => Costs[u] * (IsMan(u) ? plan.Toughness : 1f));
        }

        /// <summary>
        /// Mutants never stay away for good: one attack in four is theirs even when a faction is after the player, and
        /// the fourth in any case after three by men. Without such an enemy it is one in two. Never two in a row by
        /// mutants while a faction is after him.
        /// </summary>
        public static bool IsSwarm(CampaignProfile profile, int seed, bool isHunted)
        {
            var last = (profile?.CompletedSieges ?? new List<CompletedSiegeRecord>()).Where(s => s != null).Reverse().Take(3).ToList();
            if (last.Count == 3 && last.All(s => s.Kind == SiegeKind.ScavengerRaid))
                return true;
            if (!isHunted)
                return seed % 2 != 0;
            return (last.Count == 0 || last[0].Kind != SiegeKind.NightfallSwarm) && (seed >> 5 & 3) == 0;
        }

        /// <summary>Which plan it is this time. All plans of an attacker come before one of them comes again.</summary>
        public static string Choose(CampaignProfile profile, SiegeKind kind, string factionId, string announcedFactionId, int seed)
        {
            var plans = PlansOf(kind, factionId);
            var past = profile?.CompletedSieges ?? new List<CompletedSiegeRecord>();
            // The history is cut off at some point; from there on it can no longer be counted.
            if (past.Count >= LongestHistory)
                return plans[new Random(seed).Next(plans.Count)];
            var before = past.Count(s => s != null && s.Kind == kind
                && (kind == SiegeKind.NightfallSwarm || string.Equals(s.AttackerFactionId ?? string.Empty, announcedFactionId ?? string.Empty, StringComparison.OrdinalIgnoreCase)));
            var salt = HideoutFortificationCatalog.ComputeFnv1a((profile?.CreatedUtc.Ticks ?? 0) + "/" + (kind == SiegeKind.NightfallSwarm ? "swarm" : factionId));
            var order = Order(plans, salt, before / plans.Count);
            return order[before % plans.Count];
        }

        private static List<string> Order(IReadOnlyList<string> plans, int salt, int round)
        {
            var order = Shuffled(plans, salt, round);
            if (round == 0)
            {
                order.Remove(plans[0]);
                order.Insert(0, plans[0]);
            }
            else if (order[0] == Order(plans, salt, round - 1).Last())
            {
                order.Reverse();
            }
            return order;
        }

        private static List<string> Shuffled(IReadOnlyList<string> plans, int salt, int round)
        {
            var rng = new Random(unchecked(salt + round * 7919));
            return plans.OrderBy(_ => rng.Next()).ToList();
        }

        /// <param name="isFirst">The very first siege of a campaign is a little smaller and has no surprises.</param>
        public static SiegePlan Build(string id, SiegeKind kind, int tier, bool isFirst, Random rng)
        {
            tier = Math.Max(1, Math.Min(3, tier));
            var plan = new SiegePlan { Id = id };
            var size = kind == SiegeKind.NightfallSwarm ? 3f + 5f * tier : 5f + 4.5f * tier;
            size *= isFirst ? 0.9f : 0.92f + 0.2f * (float)rng.NextDouble();
            // Pairs of unit and weight, first the tier from which on it comes.
            var raiders = new[] { Of(Breacher, 2), Of(Pitchfork, 3), Of(Torch, 3), Of(Gunman, tier) };

            switch (id)
            {
                // ---- the Pack
                case "flank":
                    Wave(3, .2f, raiders, 1).Units.Add(PackDog);
                    Wave(25, .25f, raiders, 1).Units.Add(PackDog);
                    Wave(50, .25f, raiders, 1).Units.Add(PackDog);
                    Wave(72, .25f, raiders, 1);
                    break;
                case "dogs_first":
                    Wave(6, .25f, new[] { Of(PackDog, 1) }, 2, CueDogs);
                    Wave(24, .3f, raiders, 1);
                    Wave(52, .2f, new[] { Of(PackDog, 1) }, 1, CueDogs);
                    Wave(66, .25f, raiders, 1);
                    break;
                case "big_pack":
                    Wave(6, .25f, new[] { Of(PackDog, 1) }, 1, CueDogs);
                    Wave(28, .3f, new[] { Of(PackDog, 5), Of(Torch, 1) }, 2, CueDogs);
                    Wave(52, .25f, new[] { Of(PackDog, 4), Of(Pitchfork, 1) }, 3, CueDogs);
                    Wave(72, .2f, raiders, 1);
                    plan.ExtraActive = 2;
                    break;
                case "rush":
                    size *= tier > 2 ? 0.8f : 0.7f;
                    Wave(5, .33f, new[] { Of(Breacher, 3), Of(Pitchfork, 2), Of(Torch, 2) }, 1);
                    Wave(38, .32f, raiders, 1);
                    Wave(64, .3f, raiders, 1);
                    break;
                // ---- the Couriers
                case "pincer":
                    Wave(3, .25f, raiders, 2);
                    Wave(20, .25f, raiders, 2);
                    Wave(44, .25f, raiders, 2);
                    Wave(66, .25f, raiders, 2);
                    break;
                case "covering_fire":
                    Wave(3, .25f, new[] { Of(Gunman, 1) }, 1);
                    Wave(14, .25f, new[] { Of(Breacher, 2), Of(Pitchfork, 1) }, 1);
                    Wave(42, .2f, new[] { Of(Gunman, 1) }, 1);
                    Wave(54, .3f, raiders, 1);
                    plan.GunsHoldSeconds = 28f;
                    break;
                case "all_armed":
                    Wave(4, .3f, new[] { Of(Gunman, 1) }, 2);
                    Wave(34, .3f, new[] { Of(Gunman, 1) }, 2);
                    Wave(66, .4f, new[] { Of(Gunman, 1) }, 2);
                    break;
                case "probe":
                    Wave(3, .1f, raiders, 1);
                    Wave(16, .1f, raiders, 1);
                    Wave(30, .15f, raiders, 1);
                    Wave(46, .2f, raiders, 1);
                    Wave(68, .45f, raiders, 2);
                    break;
                // ---- the Salvagers
                case "steady":
                    size *= 0.9f;
                    Wave(3, .25f, raiders, 1);
                    Wave(26, .25f, raiders, 1);
                    Wave(50, .25f, raiders, 1);
                    Wave(72, .25f, raiders, 1);
                    plan.Toughness = 1.2f;
                    break;
                case "power_cuts":
                    Wave(3, .2f, raiders, 1);
                    var dark = Wave(27, .3f, raiders, 2);
                    Wave(50, .2f, raiders, 1);
                    var last = Wave(70, .3f, raiders, 2);
                    plan.PowerCuts.Add(dark.StartsAt + 5f);
                    if (tier > 1)
                        plan.PowerCuts.Add(last.StartsAt + 5f);
                    plan.Toughness = 1.1f;
                    break;
                case "wreckers":
                    Wave(3, .3f, new[] { Of(Breacher, 1) }, 0);
                    Wave(28, .25f, new[] { Of(Breacher, 2), Of(Torch, 1) }, 2);
                    Wave(50, .2f, raiders, 1);
                    Wave(70, .25f, raiders, 1);
                    plan.Wreckers = true;
                    plan.Toughness = 1.15f;
                    break;
                case "slab":
                    size *= 0.65f;
                    Wave(8, .4f, new[] { Of(Breacher, 3), Of(Pitchfork, 1) }, 1);
                    Wave(56, .6f, raiders, 1);
                    plan.Toughness = 1.5f;
                    break;
                // ---- the Swampfolk
                case "surround":
                    size *= 0.9f;
                    Wave(5, .3f, raiders, 0);
                    Wave(36, .35f, raiders, 0);
                    Wave(66, .35f, raiders, 0);
                    break;
                case "silent":
                    size *= 0.9f;
                    Wave(9, .25f, raiders, 1);
                    Wave(27, .25f, raiders, 2);
                    Wave(44, .2f, raiders, 1);
                    Wave(64, .3f, raiders, 0);
                    foreach (var wave in plan.Waves)
                        wave.Silent = true;
                    break;
                case "beasts":
                    Wave(3, .2f, raiders, 0);
                    Wave(24, .3f, tier > 1 ? new[] { Of(Swamper, 2), Of(Burster, 1), Of(Spider, 2) } : new[] { Of(Spider, 3), Of(Swamper, 1) }, 1, CueSwampers);
                    Wave(48, .2f, raiders, 0);
                    Wave(68, .3f, new[] { Of(Pitchfork, 2), Of(Torch, 2), Of(Swamper, 1) }, 0, CueSwampers);
                    break;
                case "trickle":
                    for (var i = 0; i < 6; i++)
                        Wave(3 + 13 * i, i == 5 ? .2f : .16f, raiders, 1);
                    break;
                // ---- mutants
                case "dog_pack":
                    Wave(5, .3f, new[] { Of(Hound, 1) }, 1, CueDogs);
                    Wave(26, .2f, new[] { Of(Hound, 1) }, 2, CueDogs);
                    Wave(48, .2f, new[] { Of(Hound, 1) }, 0, CueDogs);
                    Wave(72, .3f, new[] { Of(Hound, 4), Of(PackDog, 1) }, 0, CueDogs);
                    plan.ExtraActive = 2;
                    break;
                case "chompers":
                    Wave(5, .3f, new[] { Of(RedChomper, 1) }, 1, CueChompers);
                    Wave(38, .3f, new[] { Of(RedChomper, 3), Of(BlackChomper, tier - 1) }, 2, CueChompers);
                    Wave(70, .4f, new[] { Of(RedChomper, 2), Of(BlackChomper, tier) }, 0, CueChompers);
                    break;
                case "hulk":
                    size = Math.Max(4f, size - Costs[Hulk]);
                    Wave(4, .2f, new[] { Of(Hound, 1) }, 0, CueDogs);
                    Wave(26, .25f, new[] { Of(Hound, 2), Of(Spider, 1) }, 0);
                    var big = Wave(46, .25f, new[] { Of(Spider, 1), Of(Hound, 1) }, 1, CueChompers);
                    big.Units.Insert(0, Hulk);
                    Wave(74, .3f, new[] { Of(Hound, 2), Of(RedChomper, 1) }, 0);
                    break;
                case "vermin":
                    for (var i = 0; i < 5; i++)
                        Wave(4 + 17 * i, .22f, new[] { Of(Spider, 4), Of(Hound, 1) }, 0, i % 2 == 0 ? CueSpiders : string.Empty);
                    plan.ExtraActive = 4;
                    break;
                case "swamp":
                    Wave(5, .3f, new[] { Of(Swamper, 1), Of(Spider, 1) }, 1, CueSwampers);
                    Wave(36, .3f, new[] { Of(Swamper, 2), Of(Burster, tier) }, 2, CueSwampers);
                    Wave(68, .4f, new[] { Of(Swamper, 3), Of(Burster, 1), Of(RedChomper, 1) }, 0, CueSwampers);
                    break;
                case "late":
                    size *= 0.85f;
                    Wave(6, .1f, new[] { Of(Hound, 1), Of(Spider, 1) }, 1);
                    Wave(30, .25f, new[] { Of(Hound, 2), Of(RedChomper, 1) }, 1);
                    Wave(62, .55f, new[] { Of(Hound, 4), Of(RedChomper, 3), Of(BlackChomper, tier - 1) }, 0, CueChompers);
                    plan.ExtraActive = 2;
                    break;
                default: // "mixed"
                    Wave(3, .2f, new[] { Of(Hound, 1) }, 0);
                    Wave(28, .25f, new[] { Of(Hound, 2), Of(RedChomper, 1) }, 0);
                    Wave(55, .25f, new[] { Of(Hound, 2), Of(RedChomper, 2), Of(BlackChomper, tier - 1) }, 0);
                    Wave(78, .3f, new[] { Of(Hound, 1), Of(RedChomper, 2), Of(BlackChomper, tier - 1) }, 0);
                    break;
            }

            if (!isFirst)
                Jitter();
            if (kind == SiegeKind.NightfallSwarm)
                return plan;

            var final = plan.Waves[plan.Waves.Count - 1];
            var leader = final.Units.FindIndex(u => u == (id == "all_armed" || id == "covering_fire" || id == "pincer" ? Gunman : Breacher));
            if (leader < 0)
                leader = final.Units.FindIndex(IsMan);
            var first = leader < 0 ? Breacher : final.Units[leader];
            if (leader >= 0)
                final.Units.RemoveAt(leader);
            final.Units.Insert(0, first);
            final.HasLeader = true;

            if (!isFirst && tier > 1 && id != "beasts" && rng.NextDouble() < IntruderChance)
            {
                var intruders = new SiegeWave { StartsAt = 34f + 10f * (float)rng.NextDouble(), Sides = 1, Intruders = true, Cue = CueChompers };
                Fill(intruders.Units, 1.5f + tier, new[] { Of(RedChomper, 2), Of(Hound, 2) }, rng);
                plan.Waves.Insert(plan.Waves.FindIndex(w => w.StartsAt > intruders.StartsAt), intruders);
            }
            return plan;

            SiegeWave Wave(float at, float share, KeyValuePair<string, int>[] mix, int sides, string cue = "")
            {
                var wave = new SiegeWave { StartsAt = at, Sides = sides, Cue = cue };
                Fill(wave.Units, size * share, mix, rng);
                plan.Waves.Add(wave);
                return wave;
            }

            void Jitter()
            {
                for (var i = 0; i < plan.Waves.Count; i++)
                {
                    var wave = plan.Waves[i];
                    var from = i == 0 ? 3f : plan.Waves[i - 1].StartsAt + SmallestGap;
                    var at = Math.Min(kind == SiegeKind.NightfallSwarm ? LastStartSwarm : LastStartMen, Math.Max(from, wave.StartsAt + 8f * (float)rng.NextDouble() - 4f));
                    for (var c = 0; c < plan.PowerCuts.Count; c++)
                    {
                        if (Math.Abs(plan.PowerCuts[c] - wave.StartsAt - 5f) < 0.01f)
                            plan.PowerCuts[c] = at + 5f;
                    }
                    wave.StartsAt = at;
                }
            }
        }

        private static KeyValuePair<string, int> Of(string unit, int weight)
        {
            return new KeyValuePair<string, int>(unit, weight);
        }

        private static void Fill(List<string> units, float worth, KeyValuePair<string, int>[] mix, Random rng)
        {
            var left = worth;
            while (true)
            {
                // Up to half a unit too much, so that small waves are not always the cheapest ones.
                var fitting = mix.Where(m => m.Value > 0 && Costs[m.Key] * 0.5f <= left).ToList();
                if (fitting.Count == 0)
                    break;
                var pick = rng.Next(fitting.Sum(m => m.Value));
                var unit = fitting.First(m => (pick -= m.Value) < 0).Key;
                units.Add(unit);
                left -= Costs[unit];
            }
            if (units.Count == 0)
                units.Add(mix.Where(m => m.Value > 0).OrderBy(m => Costs[m.Key]).First().Key);
        }
    }
}
