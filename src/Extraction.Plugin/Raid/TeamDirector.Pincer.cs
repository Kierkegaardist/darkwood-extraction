using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;

    /// <summary>
    /// Fire that keeps a gunman behind his cover, and the way around him for the others. Suppressing costs rounds, so
    /// nobody does it without an order.
    /// </summary>
    internal sealed partial class TeamDirector
    {
        private const int KeptRounds = 3;
        private const float CoverDepth = 130f;
        private const float FlankSeconds = 16f;
        private const float FlankGunDistance = 230f;
        private const float FlankMeleeDistance = 160f;
        private const float FlankRadius = 380f;
        private const float FlankPassReach = 90f;
        private const float FlankMoved = 200f;
        private const float FlankApart = 45f;
        /// <summary>Per leg of the way around.</summary>
        private const float FlankLeg = 55f;
        private static readonly float[] FlankAngles = { 100f, -100f, 125f, -125f, 80f, -80f, 150f, -150f, 180f };

        /// <summary>One man keeps the enemy down, the others go around him from both sides.</summary>
        internal void OrderPincer(Character victim)
        {
            if (victim == null || !victim.alive)
                return;
            List<TeamMate> men = Ordered().ToList();
            TeamMate gunner = men.Where(CanSuppress).OrderByDescending(one => HasLane(one, victim.transform)).ThenByDescending(one => one.Rounds).FirstOrDefault();
            // He goes first, for the others keep out of his line of fire.
            foreach (TeamMate mate in men.OrderByDescending(one => one == gunner))
            {
                AttackWith with = mate == gunner ? AttackWith.Suppress : AttackWith.Flank;
                if (Planning)
                {
                    AddStep(mate, new PlannedStep { Kind = StepKind.Attack, Victim = victim, With = with, Point = victim.transform.position });
                    continue;
                }

                DropPlan(mate);
                mate.NextCoverAt = Time.time + OrderedSeconds;
                Attack(mate, victim, with);
            }
        }

        internal static bool CanSuppress(TeamMate mate)
        {
            return mate.HasLoadedGun && mate.Rounds > KeptRounds;
        }

        /// <summary>He fires at the cover of the enemy, whether he sees him or not.</summary>
        internal static bool Suppresses(TeamMate mate)
        {
            return mate.Order == MateOrder.Attack && mate.With == AttackWith.Suppress && mate.AimsGun && mate.Victim != null && mate.Character.target == mate.Victim.transform;
        }

        /// <summary>His bullets get as far as what the enemy hides behind.</summary>
        internal static bool HasLane(TeamMate mate, Transform target)
        {
            Vector3 here = mate.transform.position;
            Vector3 way = Flat(target.position - here);
            float distance = way.magnitude;
            if (mate.Weapon == null || distance >= mate.Weapon.Range)
                return false;
            RaycastHit hit;
            return !Physics.Raycast(here, way, out hit, distance, CoverMask, QueryTriggerInteraction.Ignore) || distance - hit.distance < CoverDepth;
        }

        /// <summary>False when he fights like any other time.</summary>
        private static bool TickSuppress(TeamMate mate, float distance)
        {
            if (!Suppresses(mate))
                return false;
            if (!CanSuppress(mate))
            {
                mate.With = AttackWith.Rules;
                mate.Say("LOW AMMO", ReportSeconds);
                return false;
            }

            mate.PeekFoe = null;
            bool lane = HasLane(mate, mate.Victim.transform) && distance > mate.Weapon.MinRange;
            mate.Character.dontMoveTemporary = lane;
            if (lane)
                mate.Watches = mate.Victim.transform;
            return true;
        }

        /// <summary>He runs around the enemy, out of the way of those who keep him busy, and attacks from the side.</summary>
        private static bool TryFlank(TeamMate mate, Character victim)
        {
            Vector3 enemy = victim.transform.position;
            Vector3 here = mate.transform.position;
            Vector3 front = here;
            TeamMate gunner = TeamMate.All.FirstOrDefault(one => one != mate && one.IsUp && one.Victim == victim && one.Order == MateOrder.Attack && one.With == AttackWith.Suppress);
            if (gunner != null)
                front = gunner.transform.position;
            else if (victim.target != null)
                front = victim.target.position;
            float frontAngle = AngleOf(front - enemy);
            float mine = AngleOf(here - enemy);
            float reach = mate.HasLoadedGun ? Mathf.Min(FlankGunDistance, mate.Weapon.Range * 0.8f) : FlankMeleeDistance;
            float bestCost = float.PositiveInfinity;
            float goal = 0f;
            Vector3 best = Vector3.zero;
            foreach (float turn in FlankAngles)
            {
                float angle = frontAngle + turn;
                Vector3 spot = enemy + Along(angle) * reach;
                if (TeamMate.All.Any(one => one != mate && one.Flank.Count > 0 && one.Victim == victim
                        && Mathf.Abs(Mathf.DeltaAngle(angle, AngleOf(one.Flank[one.Flank.Count - 1] - enemy))) < FlankApart))
                    continue;
                float cost = Mathf.Abs(Mathf.DeltaAngle(mine, angle)) + Mathf.Abs(Mathf.Abs(turn) - 110f) * 0.5f;
                if (cost >= bestCost || !Core.isPointWalkable(spot) || CoverSpots.IsBlocked(spot, enemy))
                    continue;
                bestCost = cost;
                best = spot;
                goal = angle;
            }

            if (best == Vector3.zero)
                return false;
            BreakOff(mate);
            float round = Mathf.DeltaAngle(mine, goal);
            int legs = Mathf.CeilToInt(Mathf.Abs(round) / FlankLeg);
            float radius = Mathf.Max(FlankRadius, Mathf.Min(RaidWorldUtil.FlatDistance(here, enemy), FlankRadius * 1.4f));
            for (int i = 1; i < legs; i++)
            {
                Vector3 pass = enemy + Along(mine + round * i / legs) * radius;
                if (!Core.isPointWalkable(pass))
                    pass = Core.getWalkablePointAround(pass);
                if (pass != Vector3.zero && RaidWorldUtil.FlatDistance(pass, enemy) > reach)
                    mate.Flank.Add(pass);
            }

            mate.Flank.Add(best);
            mate.FlanksFrom = enemy;
            mate.EscapeTo = mate.Flank[0];
            mate.EscapeView = enemy - best;
            mate.BreakOffUntil = Time.time + FlankSeconds;
            return true;
        }

        private static void TickFlank(TeamMate mate)
        {
            if (mate.Flank.Count == 0)
                return;
            bool gone = mate.Victim == null || !mate.Victim.alive || mate.Victim.dying || mate.Order != MateOrder.Attack;
            if (!gone && mate.BreakOffUntil > Time.time && RaidWorldUtil.FlatDistance(mate.Victim.transform.position, mate.FlanksFrom) < FlankMoved)
            {
                float left = RaidWorldUtil.FlatDistance(mate.transform.position, mate.Flank[0]);
                if (left > (mate.Flank.Count > 1 ? FlankPassReach : ArriveReach))
                    return;
                mate.Flank.RemoveAt(0);
                if (mate.Flank.Count > 0)
                {
                    mate.EscapeTo = mate.Flank[0];
                    mate.Settled = false;
                    return;
                }

                mate.Say("IN POSITION", ReportSeconds);
            }

            EndBreakOff(mate);
        }

        private static float AngleOf(Vector3 way)
        {
            return Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg;
        }

        private static Vector3 Along(float angle)
        {
            return new Vector3(Mathf.Sin(angle * Mathf.Deg2Rad), 0f, Mathf.Cos(angle * Mathf.Deg2Rad));
        }
    }
}
