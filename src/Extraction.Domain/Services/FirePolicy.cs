using System;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Whom a man fights without being told.</summary>
    public enum FireRule
    {
        /// <summary>Every enemy he notices.</summary>
        Free,
        /// <summary>Whoever attacks the player or one of his men, or has been attacked by the player.</summary>
        Return,
        /// <summary>Nobody until the player attacks someone or orders it. In reach of an attacker he defends himself.</summary>
        Hold
    }

    /// <summary>On whom a man may spend rounds. The others get his melee weapon.</summary>
    [Flags]
    public enum GunTargets
    {
        None = 0,
        Gunmen = 1,
        Men = 2,
        Mutants = 4,
        Animals = 8
    }

    /// <summary>Pure rules for who is shot, who is struck, and which weapon a man has in his hands.</summary>
    public static class FirePolicy
    {
        public const GunTargets DefaultTargets = GunTargets.Gunmen | GunTargets.Men | GunTargets.Mutants;
        public const GunTargets AllTargets = DefaultTargets | GunTargets.Animals;
        /// <summary>In the order in which they are shown.</summary>
        public static readonly GunTargets[] Kinds = { GunTargets.Gunmen, GunTargets.Men, GunTargets.Mutants, GunTargets.Animals };
        /// <summary>Closer than this a man with both weapons strikes.</summary>
        public const float MeleeDistance = 100f;
        /// <summary>From here on he takes the gun again.</summary>
        public const float GunDistance = 190f;
        /// <summary>Without a melee weapon he fires at any attacker this close, before he uses his fists.</summary>
        public const float LastResortDistance = 170f;

        private static readonly string[] Animals = { "Dog", "Deer", "Rabbit", "Raven", "Chicken" };

        /// <param name="prefab">The game's name for him, with or without "(Clone)".</param>
        public static GunTargets KindOf(string prefab, bool human, bool hasGun)
        {
            if (human)
                return hasGun ? GunTargets.Gunmen : GunTargets.Men;
            var name = (prefab ?? string.Empty).Replace("(Clone)", string.Empty).Trim();
            name = name.Substring(name.LastIndexOf('/') + 1);
            // The sow and the like are mutants.
            return Array.Exists(Animals, a => name.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                || string.Equals(name, "Pig", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "Wolf", StringComparison.OrdinalIgnoreCase)
                ? GunTargets.Animals : GunTargets.Mutants;
        }

        public static string LabelOf(GunTargets kind)
        {
            return kind == GunTargets.Gunmen ? "GUNMEN" : kind == GunTargets.Men ? "MELEE MEN" : kind == GunTargets.Mutants ? "MUTANTS" : kind == GunTargets.Animals ? "ANIMALS" : "NOBODY";
        }

        public static string LabelOf(FireRule rule)
        {
            return rule == FireRule.Free ? "FREE FIRE" : rule == FireRule.Return ? "RETURN FIRE" : "HOLD FIRE";
        }

        /// <summary>Whether a man fights someone nobody has ordered him to attack.</summary>
        /// <param name="attacksUs">He is after the player or one of the men.</param>
        /// <param name="opened">The player has attacked him.</param>
        /// <param name="inReach">He can strike the man.</param>
        public static bool MayFight(FireRule rule, bool attacksUs, bool opened, bool inReach)
        {
            return rule == FireRule.Free || opened || attacksUs && (rule == FireRule.Return || inReach);
        }

        /// <summary>Whether he fires at someone, or strikes. Only for a man with a loaded gun.</summary>
        /// <param name="ordered">The player told him to shoot at this one.</param>
        /// <param name="lastResort">He may fire at anyone while he is badly hurt.</param>
        public static bool UsesGun(GunTargets allowed, GunTargets kind, bool ordered, bool gunInHand, bool hasMelee, bool lastResort, bool hurt, float distance)
        {
            var may = ordered || (allowed & kind) != 0 || lastResort && hurt || lastResort && !hasMelee && distance < LastResortDistance;
            return may && (!hasMelee || distance > (gunInHand ? MeleeDistance : GunDistance));
        }
    }
}
