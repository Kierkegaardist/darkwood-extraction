using System;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;

    /// <summary>Pairs of spots for a gunman: one behind a tree, a rock or a corner, and one beside it that he can fire from.</summary>
    internal static class CoverSpots
    {
        internal const float MinDistance = 170f;
        internal const float BodyRadius = 28f;
        /// <summary>What stops a bullet.</summary>
        internal const int Mask = 1 | 1 << 14 | 1 << 15 | 1 << 24;
        private const int Directions = 16;
        private static readonly float[] Rings = { 0f, 40f, 80f, 120f, 160f, 200f };
        private static readonly float[] Sides = { 35f, -35f, 55f, -55f, 75f, -75f, 95f, -95f };

        /// <summary>From the one spot he can fire, and the other one beside it is hidden.</summary>
        internal static bool IsGood(Vector3 enemy, Vector3 hidden, Vector3 open, float range)
        {
            float distance = RaidWorldUtil.FlatDistance(enemy, open);
            return distance < range * 0.9f && distance > MinDistance * 0.8f && IsBlocked(enemy, hidden) && !IsBlocked(enemy, open);
        }

        internal static bool IsBlocked(Vector3 from, Vector3 to)
        {
            return Physics.Linecast(from, to, Mask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>There is room for him all the way.</summary>
        internal static bool IsStraightWay(Vector3 from, Vector3 to)
        {
            Vector3 way = to - from;
            return !Physics.SphereCast(from, BodyRadius, way, out _, way.magnitude, Mask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>The closest pair of such spots among those that are allowed.</summary>
        internal static bool TryFind(Vector3 here, Vector3 enemy, float range, Func<Vector3, bool> isAllowed, out Vector3 bestHidden, out Vector3 bestOpen)
        {
            bestHidden = bestOpen = here;
            float bestCost = float.PositiveInfinity;
            foreach (float ring in Rings)
            {
                int count = ring <= 0f ? 1 : Directions;
                for (int i = 0; i < count; i++)
                {
                    float angle = i * Mathf.PI * 2f / count;
                    Vector3 hidden = here + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * ring;
                    if (!Core.isPointWalkable(hidden) || !IsBlocked(enemy, hidden) || !isAllowed(hidden))
                        continue;
                    Vector3 side = Quaternion.Euler(0f, 90f, 0f) * (enemy - hidden);
                    side.y = 0f;
                    side.Normalize();
                    foreach (float step in Sides)
                    {
                        Vector3 open = hidden + side * step;
                        // The shorter the walk into the open, and the farther from the enemy, the better.
                        float cost = ring + Mathf.Abs(step) * 1.5f - RaidWorldUtil.FlatDistance(enemy, hidden) * 0.3f;
                        if (cost >= bestCost || !Core.isPointWalkable(open) || !IsGood(enemy, hidden, open, range) || !IsStraightWay(open, hidden)
                            || !IsStraightWay(here, hidden) && !IsStraightWay(here, open)
                            // A pocket between roots has no path back out.
                            || Core.isPointWalkable(here) && !Core.canWalkFromTo(here, hidden))
                            continue;
                        bestCost = cost;
                        bestHidden = hidden;
                        bestOpen = open;
                    }
                }

                // Rather close by than a little better.
                if (bestCost < float.PositiveInfinity)
                    return true;
            }

            return false;
        }
    }
}
