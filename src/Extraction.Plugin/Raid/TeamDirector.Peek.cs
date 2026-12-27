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
        private const float PeekNear = 12f;
        private const float PeekLeash = 190f;

        /// <summary>True while he fights from cover, and does not move on his own.</summary>
        private bool TryPeek(TeamMate mate, Character foe, float distance)
        {
            if (!_raid || !mate.AimsGun || foe == null || !foe.hasRangedAttack || mate.Order == MateOrder.Go || mate.PostId != null || distance < CoverSpots.MinDistance)
            {
                mate.PeekFoe = null;
                return false;
            }

            if (Time.time < mate.BackUntil)
                return mate.PeekFoe != null;
            Vector3 here = mate.transform.position;
            if (mate.PeekFoe != foe || Time.time >= mate.NextPeekCheckAt && !CoverSpots.IsGood(foe.transform.position, mate.PeekIn, mate.PeekOut, mate.Weapon.Range))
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
            // The time he keeps down is not held against the place.
            if (mate.IsDucking)
                mate.PeekSince = Time.time;
            bool loads = mate.IsDucking || Time.time < mate.LastShotAt + mate.Weapon.Interval - PeekLeadSeconds;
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

        /// <summary>The closest pair of such spots, not farther from the player or his post than he may go.</summary>
        private bool TryFindCover(TeamMate mate, Character foe, Vector3 here)
        {
            Vector3? home = null;
            if (mate.Order == MateOrder.Hold)
                home = mate.Spot;
            if (!CoverSpots.TryFind(here, foe.transform.position, mate.Weapon.Range,
                hidden => (!home.HasValue || RaidWorldUtil.FlatDistance(home.Value, hidden) <= PeekLeash) && !IsTakenCover(mate, hidden), out Vector3 inside, out Vector3 open))
                return false;
            mate.PeekIn = inside;
            mate.PeekOut = open;
            return true;
        }

        private bool IsTakenCover(TeamMate mate, Vector3 spot)
        {
            return _mates.Exists(one => one != null && one != mate && one.IsUp && (one.PeekFoe != null && RaidWorldUtil.FlatDistance(one.PeekIn, spot) < BodyRadius * 2f
                || RaidWorldUtil.FlatDistance(one.transform.position, spot) < BodyRadius * 2f));
        }
    }
}
