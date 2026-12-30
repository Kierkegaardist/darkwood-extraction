using System;
using System.Collections.Generic;
using System.Linq;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>In arms.json: how often the weapon of a man has parts, and which.</summary>
    public sealed class ArmsPartsConfig
    {
        /// <summary>By level, the boss last.</summary>
        public List<float> Chances { get; set; } = new List<float>();
        /// <summary>How often there is another one.</summary>
        public float SecondChance { get; set; }
        /// <summary>How often a part is one of his side's, if one of them fits.</summary>
        public float LineShare { get; set; }
        /// <summary>By faction. What nobody can make is only found here.</summary>
        public Dictionary<string, List<string>> Lines { get; set; } = new Dictionary<string, List<string>>();
    }

    /// <summary>What fitted parts are worth in the hands of others.</summary>
    public struct MansParts
    {
        /// <summary>What a man makes of recoil and of the time to aim or reload. The player feels all of it.</summary>
        private const double Practice = 0.5;
        private const float MostZoom = 1.25f;

        public float Damage, Spread, Pace, Range, Reach, Swing;

        public static MansParts Of(string typeId, IReadOnlyCollection<WeaponPart> parts, int nativeClip)
        {
            float All(Func<WeaponPart, float> value) => WeaponPartPolicy.Factor(parts, value);
            var clip = nativeClip > 0 ? WeaponPartPolicy.ClipOf(typeId, parts, nativeClip) / (float)nativeClip : 1f;
            return new MansParts
            {
                Damage = All(p => p.Damage),
                Spread = All(p => p.Spread) * (float)Math.Pow(All(p => p.Recoil), Practice),
                Pace = All(p => p.Rate) * (float)Math.Pow(All(p => p.Handling) * All(p => p.Reload) * clip, Practice),
                Range = Math.Min(MostZoom, All(p => p.Zoom)),
                Reach = All(p => p.Reach),
                Swing = All(p => p.Swing)
            };
        }

        /// <summary>Nobody shoots from where it does next to nothing.</summary>
        public static int RangeOf(int range, int least, float factor, IEnumerable<WeaponPart> parts)
        {
            var far = parts.Where(p => p.FullDamageTo > 0f).Select(p => (p.FullDamageTo + p.LeastDamageFrom) / 2f).DefaultIfEmpty(float.MaxValue).Min();
            return Math.Max(least + 60, (int)Math.Min(range * factor, far));
        }
    }

    public static partial class ArmsPolicy
    {
        private const float LeastLeft = 0.3f;

        /// <summary>The parts on the weapon of a man, as they are kept on it. Mostly none.</summary>
        public static List<string> PickParts(ArmsConfig arms, WeaponPartsConfig config, string typeId, int level, string factionId, Random rng)
        {
            var picked = new List<string>();
            var rules = arms?.Parts;
            if (rules == null || rules.Chances.Count == 0 || rng.NextDouble() >= rules.Chances[Math.Max(0, Math.Min(level, rules.Chances.Count - 1))])
                return picked;
            rules.Lines.TryGetValue(factionId ?? string.Empty, out var line);
            var taken = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < 2; i++)
            {
                if (i == 1 && rng.NextDouble() >= rules.SecondChance)
                    break;
                // Nobody walks about with an oil rag that is not lit, and nobody but the player uses a light.
                var fitting = (config?.Parts ?? new List<WeaponPart>()).Where(p => p != null && p.Burn <= 0f && p.Light <= 0 && !p.IsBoss && !taken.Contains(p.Slot) && WeaponPartPolicy.Fits(p, typeId)).ToList();
                var own = fitting.Where(p => line != null && line.Contains(p.PartId)).ToList();
                var pool = own.Count > 0 && rng.NextDouble() < rules.LineShare ? own : fitting.Where(p => p.Permanent || p.Materials.Count > 0).ToList();
                if (pool.Count == 0)
                    break;
                var part = DrawPart(pool, rng);
                taken.Add(part.Slot);
                picked.Add(WeaponPartPolicy.UpgradeIdOf(part, part.Shots <= 0 ? 0 : Math.Max(1, (int)(part.Shots * (LeastLeft + (1f - LeastLeft) * rng.NextDouble())))));
            }

            return picked;
        }

        /// <summary>The harder to make, the rarer.</summary>
        private static WeaponPart DrawPart(List<WeaponPart> pool, Random rng)
        {
            var roll = rng.Next(pool.Sum(WeightOf));
            foreach (var part in pool)
            {
                roll -= WeightOf(part);
                if (roll < 0)
                    return part;
            }

            return pool[pool.Count - 1];
        }

        private static int WeightOf(WeaponPart part)
        {
            return part.Level >= 3 ? 1 : part.Level == 2 ? 2 : 3;
        }

        /// <summary>The gun with these parts on it.</summary>
        public static EnemyGun With(EnemyGun gun, List<WeaponPart> parts, int nativeClip)
        {
            if (gun == null || parts == null || parts.Count == 0)
                return gun;
            var change = MansParts.Of(gun.TypeId, parts, nativeClip);
            return new EnemyGun
            {
                TypeId = gun.TypeId, Burst = gun.Burst, Shotgun = gun.Shotgun, MinRange = gun.MinRange,
                Damage = Math.Max(1, (int)Math.Round(gun.Damage * change.Damage)),
                Range = MansParts.RangeOf(gun.Range, gun.MinRange, change.Range, parts),
                Spread = gun.Spread * change.Spread, Recover = gun.Recover / change.Pace, Interval = gun.Interval / change.Pace
            };
        }

        public static EnemyMelee With(EnemyMelee melee, List<WeaponPart> parts)
        {
            if (melee == null || parts == null || parts.Count == 0)
                return melee;
            var change = MansParts.Of(melee.TypeId, parts, 0);
            return new EnemyMelee
            {
                TypeId = melee.TypeId, Long = melee.Long, Damage = Math.Max(1, (int)Math.Round(melee.Damage * change.Damage)),
                Reach = (int)Math.Round(melee.Reach * change.Reach), Recover = melee.Recover / change.Swing
            };
        }
    }
}
