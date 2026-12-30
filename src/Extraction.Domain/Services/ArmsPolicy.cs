using System;
using System.Collections.Generic;
using System.Linq;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>content/arms.json: what the men the player meets shoot with. His own men have team.json.</summary>
    public sealed class ArmsConfig
    {
        public int Version { get; set; } = 1;
        /// <summary>How often someone has a gun of the next level.</summary>
        public float BetterChance { get; set; }
        // What is left of the weapon in a dead man's body.
        public int MaxAmmo { get; set; } = 1;
        public float MinDurability { get; set; } = 0.1f;
        public float MaxDurability { get; set; } = 0.35f;
        public List<EnemyGun> Guns { get; set; } = new List<EnemyGun>();
        /// <summary>Weapons for the plain villager. Board, torch and pitchfork have men of their own in the game.</summary>
        public List<EnemyMelee> Melee { get; set; } = new List<EnemyMelee>();
        public List<ArmsLevel> Levels { get; set; } = new List<ArmsLevel>();
        public ArmsLevel Boss { get; set; } = new ArmsLevel();
        public ArmsPartsConfig Parts { get; set; } = new ArmsPartsConfig();
    }

    public sealed class EnemyGun
    {
        public string TypeId { get; set; } = string.Empty;
        /// <summary>Per bullet, or per pellet.</summary>
        public int Damage { get; set; }
        public int Range { get; set; }
        public int MinRange { get; set; }
        /// <summary>Degrees.</summary>
        public float Spread { get; set; }
        /// <summary>Seconds.</summary>
        public float Recover { get; set; }
        public float Interval { get; set; }
        /// <summary>Rounds per attack.</summary>
        public int Burst { get; set; } = 1;
        public bool Shotgun { get; set; }
    }

    public sealed class EnemyMelee
    {
        public string TypeId { get; set; } = string.Empty;
        public int Damage { get; set; }
        public int Reach { get; set; }
        /// <summary>Seconds after a blow.</summary>
        public float Recover { get; set; }
        /// <summary>Longer than an arm.</summary>
        public bool Long { get; set; }
    }

    public sealed class ArmsLevel
    {
        /// <summary>For a man without a gun. An empty type leaves him what his model holds.</summary>
        public List<ArmsChoice> Melee { get; set; } = new List<ArmsChoice>();
        public List<ArmsChoice> Pistol { get; set; } = new List<ArmsChoice>();
        public List<ArmsChoice> Shotgun { get; set; } = new List<ArmsChoice>();
    }

    public sealed class ArmsChoice
    {
        public string TypeId { get; set; } = string.Empty;
        public int Weight { get; set; } = 1;
    }

    /// <summary>The higher a man stands, and the worse the sector, the better his gun.</summary>
    public static partial class ArmsPolicy
    {
        /// <summary>From this threat tier on, everybody is a level better armed.</summary>
        public const int HardTier = 3;
        /// <summary>Chiefs, leaders and the guards of the best places.</summary>
        public const int Officer = 2;
        public const int Boss = 3;

        public static int LevelOf(int threatTier)
        {
            return threatTier >= HardTier ? 1 : 0;
        }

        /// <summary>Null without a config: he keeps the plain gun.</summary>
        /// <param name="shotgun">The two kinds of gunmen; whoever is no shotgunner may also have a rifle.</param>
        public static EnemyGun Pick(ArmsConfig config, bool shotgun, int level, Random rng)
        {
            if (config == null || config.Levels.Count == 0)
                return null;
            var last = config.Levels.Count - 1;
            if (level < last && rng.NextDouble() < config.BetterChance)
                level++;
            var place = level >= Boss ? config.Boss : config.Levels[Math.Max(0, Math.Min(level, last))];
            return Find(config, Draw(shotgun ? place.Shotgun : place.Pistol, rng));
        }

        /// <summary>Null: he keeps what his model holds.</summary>
        public static EnemyMelee PickMelee(ArmsConfig config, int level, Random rng)
        {
            if (config == null || config.Levels.Count == 0)
                return null;
            return FindMelee(config, Draw(config.Levels[Math.Max(0, Math.Min(level, config.Levels.Count - 1))].Melee, rng));
        }

        private static string Draw(List<ArmsChoice> choices, Random rng)
        {
            var roll = rng.Next(Math.Max(1, choices.Sum(c => c.Weight)));
            foreach (var choice in choices)
            {
                roll -= choice.Weight;
                if (roll < 0)
                    return choice.TypeId;
            }

            return null;
        }

        public static EnemyMelee FindMelee(ArmsConfig config, string typeId)
        {
            return config?.Melee.Find(m => string.Equals(m.TypeId, typeId, StringComparison.OrdinalIgnoreCase));
        }

        public static EnemyGun Find(ArmsConfig config, string typeId)
        {
            return config?.Guns.Find(g => string.Equals(g.TypeId, typeId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>What a man of this model fights with when he has no gun. Null for bare hands.</summary>
        public static string MeleeOf(string model)
        {
            // The longer names first: they all begin like the gunman's.
            foreach (var pair in new[]
            {
                new[] { PeopleRoster.PitchforkModel, "pitchfork" }, new[] { PeopleRoster.TorchModel, "torch" }, new[] { PeopleRoster.PlankModel, "plank_nails" }
            })
            {
                if (model != null && model.StartsWith(pair[0], StringComparison.OrdinalIgnoreCase))
                    return pair[1];
            }

            return null;
        }
    }
}
