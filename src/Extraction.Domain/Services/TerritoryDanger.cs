using System;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>How dangerous an area of a sector is for the player, from 1 to 5. For the map and the notice on entering it.</summary>
    public static class TerritoryDanger
    {
        public const int Lowest = 1;
        public const int Highest = 5;

        private static readonly string[] Names = { "LOW", "GUARDED", "HIGH", "SEVERE", "EXTREME" };

        public static string NameOf(int level)
        {
            return Names[Math.Max(Lowest, Math.Min(Highest, level)) - 1];
        }

        /// <param name="threatTier">Of the sector, 1 to 4.</param>
        /// <param name="holder">Who the holder is to the player right now. Of no meaning for mutants and nobody.</param>
        public static int Of(RaidAreaConfig area, int threatTier, FactionStance holder, bool night)
        {
            if (area == null)
                return Lowest;
            // Two sectors share a step, so that the area itself weighs more than the sector.
            var level = Lowest + Math.Max(0, Math.Min(4, threatTier) - 1) / 2;
            if (FactionStandingPolicy.IsKnownFaction(area.Holder))
            {
                if (holder == FactionStance.Hostile)
                    level += area.IsBase ? 3 : area.Hold >= WarPolicy.FirmHold ? 2 : 1;
                else if (holder == FactionStance.Friendly)
                    level--;
            }
            else if (!string.IsNullOrEmpty(area.Holder))
            {
                level += area.Hold >= WarPolicy.FirmHold ? 2 : 1;
            }

            if (WarPolicy.IsContested(area.Holder, area.Hold, area.Rival))
                level++;
            if (night)
                level++;
            return Math.Max(Lowest, Math.Min(Highest, level));
        }
    }
}
