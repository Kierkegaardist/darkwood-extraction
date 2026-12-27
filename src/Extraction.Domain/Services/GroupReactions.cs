using System;
using System.Collections.Generic;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>The rules by which groups react to what happens in a raid. Where and how they walk is the plugin's business.</summary>
    public static class GroupReactions
    {
        public const float HearingRange = 3000f;
        /// <summary>Closer than this the game's own AI has already heard it.</summary>
        public const float MinHearingRange = 500f;
        public const int MaxResponders = 2;
        public const float FallBackShare = 0.45f;
        public const float BandagedShare = 0.7f;

        /// <summary>Which groups go and look, the nearest first. A group with an infinite distance cannot go.</summary>
        /// <param name="alreadyThere">Groups that are fighting at that place. They count as responders.</param>
        public static List<int> PickResponders(IReadOnlyList<float> distances, int alreadyThere)
        {
            var picked = new List<int>();
            for (int i = 0; distances != null && i < distances.Count; i++)
            {
                if (distances[i] >= MinHearingRange && distances[i] <= HearingRange)
                    picked.Add(i);
            }

            picked.Sort((a, b) => distances[a] != distances[b] ? distances[a].CompareTo(distances[b]) : a.CompareTo(b));
            int slots = Math.Max(0, MaxResponders - Math.Max(0, alreadyThere));
            if (picked.Count > slots)
                picked.RemoveRange(slots, picked.Count - slots);
            return picked;
        }

        public static bool FallsBack(float health, float maxHealth)
        {
            return health > 0f && maxHealth > 0f && health <= maxHealth * FallBackShare;
        }

        /// <summary>
        /// The side that loses its next man in a fight nobody watches: each side is hit as often as it has enemies.
        /// </summary>
        /// <param name="roll">0 up to 1.</param>
        /// <returns>Index of the side, or -1 when fewer than two sides are left.</returns>
        public static int PickLoser(IReadOnlyList<int> strengths, double roll)
        {
            int total = 0;
            int sides = 0;
            for (int i = 0; strengths != null && i < strengths.Count; i++)
            {
                total += Math.Max(0, strengths[i]);
                sides += strengths[i] > 0 ? 1 : 0;
            }

            if (sides < 2)
                return -1;
            double left = roll * total * (sides - 1);
            int last = -1;
            for (int i = 0; i < strengths.Count; i++)
            {
                if (strengths[i] <= 0)
                    continue;
                last = i;
                left -= total - strengths[i];
                if (left < 0d)
                    return i;
            }

            return last;
        }
    }
}
