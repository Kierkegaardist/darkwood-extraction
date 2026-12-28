using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>On a raid the men report the enemies they see, watch them, and join in when the player strikes first.</summary>
    internal sealed partial class TeamDirector
    {
        private const float LookSeconds = 0.4f;
        private const float SightDistance = 800f;
        private const float ScoutSight = 1.5f;
        private const float NightSight = 0.6f;
        /// <summary>Closer than this he notices them behind his back too.</summary>
        private const float HearDistance = 320f;
        private const float HearRunningDistance = 600f;
        private const float SightAngle = 80f;
        private const float SightedSeconds = 2f;
        /// <summary>Whoever was out of sight for this long is reported again.</summary>
        private const float ForgottenSeconds = 25f;
        private const float ReportSeconds = 3f;
        private const float ReportPauseSeconds = 4f;
        private const float OpenedSeconds = 12f;
        private const float OpenedReach = 400f;
        private const float UnitsPerMetre = 20f;
        private static readonly string[] Directions = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        private static readonly Collider[] InView = new Collider[128];

        /// <summary>When each enemy was last seen by one of the men.</summary>
        private readonly Dictionary<Character, float> _sighted = new Dictionary<Character, float>();
        /// <summary>Those the player has struck, and their friends nearby. Until when.</summary>
        private readonly Dictionary<Character, float> _opened = new Dictionary<Character, float>();
        private readonly List<Character> _news = new List<Character>();
        private float _nextLookAt;
        private float _nextReportAt;

        private void ForgetSights()
        {
            _sighted.Clear();
            _opened.Clear();
            _news.Clear();
            _nextLookAt = 0f;
            _nextReportAt = 0f;
            _playerShotAt = float.NegativeInfinity;
        }

        private bool IsSighted(Character one)
        {
            float at;
            return one != null && one.alive && !one.dying && _sighted.TryGetValue(one, out at) && Time.time - at < SightedSeconds;
        }

        private bool IsOpened(Character one)
        {
            float until;
            return _opened.Count > 0 && _opened.TryGetValue(one, out until) && Time.time < until;
        }

        private void LookOut(Vector3 player)
        {
            if (!_raid || Time.time < _nextLookAt)
                return;
            _nextLookAt = Time.time + LookSeconds;
            foreach (Character gone in _sighted.Keys.Concat(_opened.Keys).Where(one => one == null || !one.alive).ToList())
            {
                _sighted.Remove(gone);
                _opened.Remove(gone);
            }

            KeepOpen();
            _news.RemoveAll(one => !IsSighted(one));
            TeamMate caller = null;
            float share = PluginServices.Coordinator != null && PluginServices.Coordinator.LightPhase == LightPhase.Night ? NightSight : 1f;
            foreach (TeamMate mate in _mates)
            {
                if (mate == null || !mate.IsUp || mate.Down || mate.Lying || !mate.gameObject.activeInHierarchy)
                    continue;
                if (Look(mate, SightDistance * share * (mate.Person.Has(PeopleRoster.Scout) ? ScoutSight : 1f)) && caller == null)
                    caller = mate;
            }

            if (caller == null || _news.Count == 0 || Time.time < _nextReportAt)
                return;
            _nextReportAt = Time.time + ReportPauseSeconds;
            Vector3 nearest = _news.Select(one => one.transform.position).OrderBy(at => RaidWorldUtil.FlatDistance(at, player)).First();
            caller.Say(Directions[Mathf.RoundToInt(Mathf.Repeat(RaidWorldUtil.Bearing(player, nearest), 360f) / 45f) % 8] + "  " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(player, nearest) / UnitsPerMetre) + "m"
                + (_news.Count > 1 ? "  x" + _news.Count : string.Empty), ReportSeconds);
            _news.Clear();
        }

        /// <summary>True when he has seen someone who has to be reported.</summary>
        private bool Look(TeamMate mate, float reach)
        {
            Vector3 here = mate.transform.position;
            Vector3 view = Facing(mate.Character);
            bool news = false;
            int count = Physics.OverlapSphereNonAlloc(here, reach, InView, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = InView[i] != null ? InView[i].GetComponent<Character>() : null;
                if (one == null || !one.alive || one.dying || one.npc != null || one.invisible || TeamMate.Of(one) != null
                    || !(TeamMate.IsOwnSide(one.target) || FactionCombatAdapter.IsEnemy(mate.Character, one)) || LeaveAlone(one))
                    continue;
                Vector3 way = one.transform.position - here;
                way.y = 0f;
                bool runsAtUs = one.behaviour == Character.Behaviour.chasingTarget && TeamMate.IsOwnSide(one.target);
                if (way.magnitude > (runsAtUs ? HearRunningDistance : HearDistance) && Vector3.Angle(way, view) > SightAngle
                    || Physics.Linecast(here, one.transform.position, CoverMask, QueryTriggerInteraction.Ignore))
                    continue;
                float before;
                bool known = _sighted.TryGetValue(one, out before) && Time.time - before < ForgottenSeconds;
                _sighted[one] = Time.time;
                if (known)
                {
                    news |= _news.Contains(one);
                    continue;
                }

                _news.Add(one);
                news = true;
            }

            return news;
        }

        /// <summary>Whoever stands still turns to the nearest enemy that has been reported.</summary>
        private Vector3 Watch(TeamMate mate, Vector3 view)
        {
            Vector3 here = mate.transform.position;
            Character best = null;
            float bestDistance = SightDistance;
            foreach (Character one in _sighted.Keys)
            {
                float distance = one != null ? RaidWorldUtil.FlatDistance(here, one.transform.position) : float.PositiveInfinity;
                if (distance >= bestDistance || !IsSighted(one))
                    continue;
                bestDistance = distance;
                best = one;
            }

            return best != null ? best.transform.position - here : LookAbout(mate, view);
        }

        /// <summary>From now on whoever returns fire takes part, before the enemy strikes back.</summary>
        public void OnPlayerHit(Character victim)
        {
            if (!_raid && !_siege || _mates.Count == 0 || victim == null || victim.npc != null || TeamMate.Of(victim) != null || LeaveAlone(victim))
                return;
            float until = Time.time + OpenedSeconds;
            _opened[victim] = until;
            int count = Physics.OverlapSphereNonAlloc(victim.transform.position, OpenedReach, InView, CharacterMask);
            for (int i = 0; i < count; i++)
            {
                Character one = InView[i] != null ? InView[i].GetComponent<Character>() : null;
                if (one != null && one.alive && one.npc == null && one.faction == victim.faction && TeamMate.Of(one) == null)
                    _opened[one] = until;
            }
        }

        /// <summary>Whether an enemy on the screen needs a mark: only when the player does not see him himself.</summary>
        internal static bool IsHiddenFromPlayer(Character one)
        {
            Player player = Player.Instance;
            return player != null && !player.isInSight(one.transform, true);
        }
    }
}
