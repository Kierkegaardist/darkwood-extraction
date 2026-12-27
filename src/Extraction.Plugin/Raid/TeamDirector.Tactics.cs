using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;

    /// <summary>How the men who follow spread out around the player.</summary>
    internal enum SquadShape
    {
        Close,
        Line,
        Ahead,
        Circle
    }

    /// <summary>Formations, cover for the wounded, and room for whoever has to load.</summary>
    internal sealed partial class TeamDirector
    {
        // Sideways and forward, in the direction the player walks.
        private static readonly Vector2[] LinePlaces =
        {
            new Vector2(-120f, 0f), new Vector2(120f, 0f), new Vector2(-240f, 0f),
            new Vector2(240f, 0f), new Vector2(-360f, 0f), new Vector2(360f, 0f)
        };
        private static readonly Vector2[] AheadPlaces =
        {
            new Vector2(-90f, 180f), new Vector2(90f, 180f), new Vector2(0f, 270f),
            new Vector2(-180f, 100f), new Vector2(180f, 100f), new Vector2(0f, 360f)
        };
        private const float CircleRadius = 150f;
        /// <summary>Whoever has a place beside or ahead of the player hurries to keep it.</summary>
        private const float ShapeRunDistance = 140f;

        private const float CoverPauseSeconds = 2.5f;
        /// <summary>An order comes before cover.</summary>
        private const float OrderedSeconds = 8f;
        private const float CoverExtraSeconds = 5f;
        private static readonly float[] CoverDistances = { 90f, 160f, 240f, 330f };
        private const int CoverDirections = 16;
        private const float CoverReach = 20f;
        private const float CoverNear = 60f;
        private const float CoverSettleSeconds = 0.5f;
        private const float CoverMargin = 30f;
        private const float BodyRadius = 28f;
        private const float CornerShare = 0.7f;
        private static readonly float[] CornerTurns = { 30f, -30f, 50f, -50f };

        private const float StepBackDistance = 260f;
        private const float StepBackLength = 170f;
        private const float StepBackPauseSeconds = 0.3f;
        private static readonly float[] StepBackTurns = { 0f, 30f, -30f, 60f, -60f };
        private const float MinStepSeconds = 0.4f;
        private const float MaxStepSeconds = 1.3f;

        /// <summary>What Darkwood's people cannot see through, except other people.</summary>
        private const int CoverMask = 1 | 1 << 14 | 1 << 15 | 1 << 24;

        private readonly List<Character> _threats = new List<Character>();

        private const float LeadSeconds = 0.8f;
        private const float MaxPace = 260f;
        private Vector3 _pace;
        private Vector3 _playerBefore;

        /// <summary>How fast the player moves, and where to. A sudden jump is no walk.</summary>
        private void Measure(Vector3 player, float elapsed)
        {
            Vector3 way = player - _playerBefore;
            way.y = 0f;
            _playerBefore = player;
            Vector3 pace = way / Mathf.Max(elapsed, 0.01f);
            _pace = pace.magnitude > MaxPace * 2f ? Vector3.zero : Vector3.Lerp(_pace, Vector3.ClampMagnitude(pace, MaxPace), 0.5f);
            if (_pace.magnitude < 15f)
                _pace = Vector3.zero;
        }

        public SquadShape Shape { get; private set; }

        public void NextShape()
        {
            Shape = (SquadShape)(((int)Shape + 1) % 4);
            foreach (TeamMate mate in _mates)
            {
                if (mate != null && mate.Order == MateOrder.Follow)
                    mate.Settled = false;
            }
        }

        private float RunsFrom
        {
            get { return Shape == SquadShape.Close ? RunDistance : ShapeRunDistance; }
        }

        private Vector2 PlaceOf(int index)
        {
            switch (Shape)
            {
                case SquadShape.Line: return LinePlaces[index % LinePlaces.Length];
                case SquadShape.Ahead: return AheadPlaces[index % AheadPlaces.Length];
                case SquadShape.Circle:
                    float angle = (index + 0.5f) / Mathf.Max(1, _mates.Count) * Mathf.PI * 2f;
                    return new Vector2(Mathf.Sin(angle), Mathf.Cos(angle)) * CircleRadius;
                default: return Formation[index % Formation.Length];
            }
        }

        /// <summary>A wounded man with a bandage goes where no enemy sees him, and dresses the wound there.</summary>
        private bool TryTakeCover(TeamMate mate)
        {
            if (Time.time < mate.NextCoverAt || !mate.HasBandage || mate.Order == MateOrder.Attack || mate.Character.attacking)
                return false;
            mate.NextCoverAt = Time.time + CoverPauseSeconds;
            Vector3 here = mate.transform.position;
            FindThreats(here);
            // Nobody hides from someone who runs after him.
            if (_threats.Count == 0 || _threats.Exists(one => !one.hasRangedAttack && one.target != null && TeamMate.Of(one.target) == mate))
                return false;
            Vector3 best = Vector3.zero;
            float bestDistance = float.PositiveInfinity;
            if (IsHidden(here))
                best = here;
            foreach (float distance in CoverDistances)
            {
                for (int i = 0; i < CoverDirections && best != here; i++)
                {
                    float angle = i * Mathf.PI * 2f / CoverDirections;
                    Vector3 spot = here + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * distance;
                    // Rather away from them than past them.
                    float cost = distance - RaidWorldUtil.FlatDistance(spot, _threats[0].transform.position) * 0.3f;
                    if (cost >= bestDistance || !Core.isPointWalkable(spot) || !IsHidden(spot) || _home && !IsInside(spot))
                        continue;
                    Vector3 before;
                    if (!FindWay(here, spot, out before) || !IsHidden(Vector3.MoveTowards(spot, before, CoverMargin)))
                        continue;
                    bestDistance = cost;
                    best = spot;
                }

                if (best != Vector3.zero)
                    break;
            }

            if (best == Vector3.zero)
                return false;
            Vector3 enemy = _threats[0].transform.position;
            BreakOff(mate);
            mate.EscapeTo = best;
            mate.EscapeView = enemy - best;
            mate.BreakOffUntil = Time.time + BandageSeconds * RaidPeople.BandageTime(mate.Identity) + CoverExtraSeconds;
            return true;
        }

        /// <summary>Whoever is after the player or his men, the closest first.</summary>
        private void FindThreats(Vector3 here)
        {
            _threats.Clear();
            int count = Physics.OverlapSphereNonAlloc(here, HelpDistance, Nearby, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = Nearby[i] != null ? Nearby[i].GetComponent<Character>() : null;
                if (one != null && one.alive && !one.dying && one.npc == null && TeamMate.Of(one) == null && TeamMate.IsOwnSide(one.target) && !_threats.Contains(one))
                    _threats.Add(one);
            }

            _threats.Sort((a, b) => RaidWorldUtil.FlatDistance(here, a.transform.position).CompareTo(RaidWorldUtil.FlatDistance(here, b.transform.position)));
        }

        /// <summary>He sits behind cover, but an enemy has come around it.</summary>
        private bool IsFound(TeamMate mate)
        {
            if (!mate.Settled || Time.time < mate.NextCoverAt)
                return false;
            FindThreats(mate.transform.position);
            return _threats.Count > 0 && !IsHidden(mate.transform.position);
        }

        /// <summary>He gets there around one corner at the most. Before is where the last stretch begins.</summary>
        private static bool FindWay(Vector3 here, Vector3 spot, out Vector3 before)
        {
            before = here;
            if (IsStraightWay(here, spot))
                return true;
            Vector3 way = spot - here;
            foreach (float turn in CornerTurns)
            {
                before = here + Quaternion.Euler(0f, turn, 0f) * way * CornerShare;
                if (Core.isPointWalkable(before) && IsStraightWay(here, before) && IsStraightWay(before, spot))
                    return true;
            }

            return false;
        }

        /// <summary>There is room for him all the way.</summary>
        private static bool IsStraightWay(Vector3 from, Vector3 to)
        {
            Vector3 way = to - from;
            return !Physics.SphereCast(from, BodyRadius, way, out _, way.magnitude, CoverMask, QueryTriggerInteraction.Ignore);
        }

        private bool IsHidden(Vector3 spot)
        {
            return _threats.TrueForAll(one => Physics.Linecast(one.transform.position, spot, CoverMask, QueryTriggerInteraction.Ignore));
        }

        /// <summary>A gunman uses the time until his next shot to get away from someone who comes at him.</summary>
        private bool StepsBack(TeamMate mate, float distance, bool clear)
        {
            if (Time.time < mate.BackUntil)
                return true;
            if (!clear || !mate.HasLoadedGun || mate.Character.attacking || mate.Order == MateOrder.Hold || Time.time < mate.NextStepBackAt || distance > StepBackDistance)
                return false;
            float left = mate.LastShotAt + mate.Weapon.Interval - Time.time;
            Character enemy = mate.Character.target.GetComponent<Character>();
            if (left < MinStepSeconds || enemy == null || enemy.hasRangedAttack || enemy.behaviour != Character.Behaviour.chasingTarget)
                return false;
            Vector3 here = mate.transform.position;
            Vector3 away = here - enemy.transform.position;
            away.y = 0f;
            foreach (float turn in StepBackTurns)
            {
                Vector3 way = Quaternion.Euler(0f, turn, 0f) * away.normalized;
                Vector3 spot = here + way * StepBackLength;
                if (!Core.isPointWalkable(spot) || !IsStraightWay(here, spot) || _home && !IsInside(spot))
                    continue;
                mate.BackWay = way;
                mate.BackUntil = Time.time + Mathf.Min(left, MaxStepSeconds);
                mate.NextStepBackAt = mate.BackUntil + StepBackPauseSeconds;
                return true;
            }

            return false;
        }
    }
}
