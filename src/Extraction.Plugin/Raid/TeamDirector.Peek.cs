using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;

    /// <summary>Against someone who shoots back a gunman fires from behind cover: he steps out, fires, and steps back in to load.</summary>
    internal sealed partial class TeamDirector
    {
        private const float PeekSearchSeconds = 2f;
        private const float PeekPauseSeconds = 4f;
        private const float PeekCheckSeconds = 0.8f;
        /// <summary>Out there without a shot for so long: this is no good place.</summary>
        private const float PeekIdleSeconds = 4f;
        private const float PeekLeadSeconds = 0.45f;
        private const float PeekMinDistance = 170f;
        private const float PeekNear = 12f;
        private const float PeekLeash = 190f;
        private static readonly float[] PeekRings = { 0f, 40f, 80f, 120f, 160f, 200f };
        private static readonly float[] PeekSides = { 35f, -35f, 55f, -55f, 75f, -75f, 95f, -95f };
        private const int PeekDirections = 16;

        /// <summary>True while he fights from cover, and does not move on his own.</summary>
        private bool TryPeek(TeamMate mate, Character foe, float distance)
        {
            if (!_raid || !mate.AimsGun || foe == null || !foe.hasRangedAttack || mate.Order == MateOrder.Go || mate.PostId != null || distance < PeekMinDistance)
            {
                mate.PeekFoe = null;
                return false;
            }

            if (Time.time < mate.BackUntil)
                return mate.PeekFoe != null;
            Vector3 here = mate.transform.position;
            if (mate.PeekFoe != foe || Time.time >= mate.NextPeekCheckAt && !IsGoodCover(foe, mate.PeekIn, mate.PeekOut, mate.Weapon.Range))
            {
                mate.PeekFoe = null;
                if (Time.time < mate.NextPeekAt || mate.Character.attacking)
                    return false;
                mate.NextPeekAt = Time.time + PeekSearchSeconds;
                if (!TryFindCover(mate, foe, here))
                    return false;
                mate.PeekFoe = foe;
                mate.PeekSince = Time.time;
            }

            if (Time.time >= mate.NextPeekCheckAt)
                mate.NextPeekCheckAt = Time.time + PeekCheckSeconds;
            if (mate.Character.attacking)
                return true;
            bool loads = Time.time < mate.LastShotAt + mate.Weapon.Interval - PeekLeadSeconds;
            Vector3 to = loads ? mate.PeekIn : mate.PeekOut;
            Vector3 way = to - here;
            way.y = 0f;
            if (way.magnitude > PeekNear)
            {
                if (!IsStraightWay(here, to))
                {
                    Vector3 other = loads ? mate.PeekOut : mate.PeekIn;
                    way = other - here;
                    way.y = 0f;
                }

                if (way.magnitude <= PeekNear || !IsStraightWay(here, here + way))
                {
                    GiveUpCover(mate);
                    return false;
                }

                mate.BackWay = way.normalized;
                mate.BackUntil = Time.time + way.magnitude / TeamMate.BackSpeed;
                return true;
            }

            if (!loads && Time.time - Mathf.Max(mate.LastShotAt, mate.PeekSince) > PeekIdleSeconds + mate.Weapon.Interval)
            {
                GiveUpCover(mate);
                return false;
            }

            return true;
        }

        private static void GiveUpCover(TeamMate mate)
        {
            mate.PeekFoe = null;
            mate.NextPeekAt = Time.time + PeekPauseSeconds;
        }

        /// <summary>From the one spot he can fire, and the other one beside it is hidden.</summary>
        private static bool IsGoodCover(Character foe, Vector3 hidden, Vector3 open, float range)
        {
            Vector3 enemy = foe.transform.position;
            float distance = RaidWorldUtil.FlatDistance(enemy, open);
            return distance < range * 0.9f && distance > PeekMinDistance * 0.8f && IsBlocked(enemy, hidden) && !IsBlocked(enemy, open);
        }

        private static bool IsBlocked(Vector3 from, Vector3 to)
        {
            return Physics.Linecast(from, to, CoverMask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>The closest pair of such spots, not farther from the player or his post than he may go.</summary>
        private bool TryFindCover(TeamMate mate, Character foe, Vector3 here)
        {
            Vector3 enemy = foe.transform.position;
            Vector3? home = null;
            if (mate.Order == MateOrder.Hold)
                home = mate.Spot;
            float bestCost = float.PositiveInfinity;
            foreach (float ring in PeekRings)
            {
                int count = ring <= 0f ? 1 : PeekDirections;
                for (int i = 0; i < count; i++)
                {
                    float angle = i * Mathf.PI * 2f / count;
                    Vector3 hidden = here + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * ring;
                    if (home.HasValue && RaidWorldUtil.FlatDistance(home.Value, hidden) > PeekLeash || !Core.isPointWalkable(hidden) || !IsBlocked(enemy, hidden) || IsTakenCover(mate, hidden))
                        continue;
                    Vector3 side = Quaternion.Euler(0f, 90f, 0f) * (enemy - hidden);
                    side.y = 0f;
                    side.Normalize();
                    foreach (float step in PeekSides)
                    {
                        Vector3 open = hidden + side * step;
                        // The shorter the walk into the open, and the farther from the enemy, the better.
                        float cost = ring + Mathf.Abs(step) * 1.5f - RaidWorldUtil.FlatDistance(enemy, hidden) * 0.3f;
                        if (cost >= bestCost || !Core.isPointWalkable(open) || !IsGoodCover(foe, hidden, open, mate.Weapon.Range) || !IsStraightWay(open, hidden)
                            || !IsStraightWay(here, hidden) && !IsStraightWay(here, open))
                            continue;
                        bestCost = cost;
                        mate.PeekIn = hidden;
                        mate.PeekOut = open;
                    }
                }

                // Rather close by than a little better.
                if (bestCost < float.PositiveInfinity)
                    return true;
            }

            return false;
        }

        private bool IsTakenCover(TeamMate mate, Vector3 spot)
        {
            return _mates.Exists(one => one != null && one != mate && one.IsUp && (one.PeekFoe != null && RaidWorldUtil.FlatDistance(one.PeekIn, spot) < BodyRadius * 2f
                || RaidWorldUtil.FlatDistance(one.transform.position, spot) < BodyRadius * 2f));
        }
    }
}
