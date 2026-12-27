using System;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Rounds that change hands on a raid or in a siege.</summary>
    public static class TeamSharing
    {
        /// <summary>Below this a man takes rounds from the others.</summary>
        public const int LowRounds = 5;
        /// <summary>Nobody walks over for less.</summary>
        private const int MinRounds = 3;
        /// <summary>What the player hands over at once, or one magazine.</summary>
        private const int HandfulRounds = 6;

        /// <summary>
        /// How many items of ammo one man gives another, so that he keeps at least as many rounds as the other then has.
        /// Magazines are opened for it, so for guns that use them an item is a round.
        /// </summary>
        public static int ItemsToShare(TeamWeapon from, int fromRounds, TeamWeapon to, int toRounds)
        {
            if (from == null || to == null || !from.IsGun || toRounds >= LowRounds || !string.Equals(from.AmmoTypeId, to.AmmoTypeId, StringComparison.OrdinalIgnoreCase))
                return 0;
            int given = PerItem(from), taken = PerItem(to), items = 0;
            while (fromRounds - (items + 1) * given >= toRounds + (items + 1) * taken && toRounds + (items + 1) * taken <= to.MaxRounds)
                items++;
            return items * taken >= MinRounds ? items : 0;
        }

        /// <summary>How many items the player hands over at once. 0 when he has enough.</summary>
        /// <param name="owned">What the player has of them.</param>
        public static int Handful(TeamWeapon to, int toRounds, int owned)
        {
            if (to == null || !to.IsGun || owned <= 0)
                return 0;
            int per = PerItem(to);
            int items = (HandfulRounds + per - 1) / per;
            if (toRounds >= items * per * 2)
                return 0;
            return Math.Max(0, Math.Min(Math.Min(items, owned), (to.MaxRounds - toRounds) / per));
        }

        public static int PerItem(TeamWeapon weapon)
        {
            return weapon.UsesMagazines ? 1 : Math.Max(1, weapon.RoundsPerItem);
        }
    }
}
