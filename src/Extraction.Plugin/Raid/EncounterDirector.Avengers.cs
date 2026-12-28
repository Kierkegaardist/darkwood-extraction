using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>Men with a grudge who follow the player's tracks. See GrudgePolicy.</summary>
    public sealed partial class EncounterDirector
    {
        private const string AvengerGroupId = "avengers/0";
        private const int AvengerSeedSalt = 0x47525544;
        private const float AvengersFirst = 150f;
        private const float AvengersLast = 480f;
        private const float AvengerNear = 1000f;
        private const float AvengerFar = 1700f;
        private const float AvengerSpeed = 2.6f;
        private const float AvengerPoll = 0.5f;
        /// <summary>They read his tracks: they learn where he was, not where he is.</summary>
        private const float TracksEvery = 14f;
        private const float TracksOff = 160f;
        /// <summary>Without a sight of him for so long they go home.</summary>
        private const float AvengerPatience = 210f;
        private const float AvengerRetry = 20f;

        private sealed class Avenger
        {
            public Character Character;
            public Waypoint Waypoint;
            public bool Settled;
            public Vector3 Home;
            public Vector3 Goal;
        }

        private readonly List<Avenger> _avengers = new List<Avenger>();
        private List<Person> _avengersToCome = new List<Person>();
        private System.Random _avengerRng;
        private Vector3 _arrival;
        private float _avengersIn;
        private float _avengerPoll;
        private float _tracksIn;
        private float _unseenFor;

        /// <summary>Before anyone has a place: in their home sector all of them would have one. They are missing there instead.</summary>
        private void PlanAvengers(int worldSeed)
        {
            ResetAvengers();
            if (_raid == null || _raid.IsBase)
                return;
            RaidWorldUtil.TryGetPlayerPosition(out _arrival);
            _avengerRng = new System.Random(worldSeed ^ AvengerSeedSalt);
            _avengersToCome = GrudgePolicy.Pick(PluginServices.Coordinator?.CurrentProfile, _avengerRng, p => RaidPeople.IsFree(p.Id))
                .Select(p => RaidPeople.Reserve(p.Id)).Where(p => p != null).ToList();
            _avengersIn = RaidWorldUtil.Range(_avengerRng, AvengersFirst, AvengersLast);
            if (_avengersToCome.Count > 0)
                _diagnostics?.RecordCheck("encounters", "avengers", true, _avengersToCome.Count + " of " + _avengersToCome[0].FactionId + " in " + Mathf.RoundToInt(_avengersIn) + " s");
        }

        private void ResetAvengers()
        {
            foreach (Avenger one in _avengers)
            {
                if (one.Waypoint != null)
                    UnityEngine.Object.Destroy(one.Waypoint.gameObject);
            }

            _avengers.Clear();
            _avengersToCome = new List<Person>();
            _avengerPoll = _tracksIn = _unseenFor = 0f;
        }

        private void TickAvengers(float deltaTime)
        {
            if (_avengersToCome.Count == 0 && _avengers.Count == 0)
                return;
            _avengersIn -= deltaTime;
            _avengerPoll += deltaTime;
            Vector3 player;
            if (_avengerPoll < AvengerPoll || !RaidWorldUtil.IsPlayerAlive() || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            float elapsed = _avengerPoll;
            _avengerPoll = 0f;
            if (_avengersToCome.Count > 0)
            {
                if (_avengersIn <= 0f && !SendAvengers(player))
                    _avengersIn = AvengerRetry;
                return;
            }

            LeadAvengers(player, elapsed);
        }

        private bool SendAvengers(Vector3 player)
        {
            Vector3 start, goal;
            float length = 0f;
            // From inside a house without a way out, the place where he came from counts as outside.
            if ((!TryFindSpot(player, AvengerNear, AvengerFar, player, AvengerNear, null, 0f, 40, out start)
                    && !TryFindSpot(player, AvengerNear, AvengerFar, _arrival, AvengerNear, null, 0f, 40, out start))
                || !TryFindTracks(start, player, out goal, out length) || length > AvengerFar * 1.6f)
                return false;
            foreach (Person person in _avengersToCome)
            {
                Vector3 spot;
                if (_avengers.Count == 0 || !TeamDirector.TryFindPlaceNear(start, 40f, 160f, out spot))
                    spot = start;
                Character man = Spawn(spot, person.Model, AvengerGroupId, EncounterOrigin.DaytimePatrol, "scav_drop", true, PeopleRoster.IsGunman(person.Model), null, person.FactionId, person);
                if (man == null)
                    continue;
                _awaitingCulling.Remove(man);
                StayAwake(man);
                man.canOpenDoor = man.canAttackDoor = true;
                man.seekerType = Character.SeekerType.attackBarricades;
                man.initSeekerType();
                _avengers.Add(new Avenger { Character = man, Waypoint = PatrolWalker.GiveWaypoint(man, spot, AvengerSpeed), Home = start, Goal = spot });
            }

            _diagnostics?.RecordCheck("encounters", "avengers sent", _avengers.Count > 0, _avengers.Count + "/" + _avengersToCome.Count + ", way " + Mathf.RoundToInt(length));
            _avengersToCome.Clear();
            _tracksIn = _unseenFor = 0f;
            return true;
        }

        /// <summary>Somewhere near the player. Behind a locked door they cannot get at him, and wait around the house.</summary>
        private bool TryFindTracks(Vector3 from, Vector3 player, out Vector3 spot, out float length)
        {
            if (!TeamDirector.TryFindPlaceNear(player, 0f, TracksOff, out spot))
                spot = player;
            Vector3 near = spot;
            length = 0f;
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            if (sector == null || sector.TryFindPath(from, spot, null, out length, BiomeRaidSector.ForcedWayTags))
                return true;
            for (int i = 0; i < 6; i++)
            {
                if (TryFindSpot(player, 200f, 560f, from, 0f, null, 0f, 6, out spot)
                    && sector.TryFindPath(from, spot, null, out length, BiomeRaidSector.ForcedWayTags))
                    return true;
            }

            spot = near;
            return false;
        }

        private void LeadAvengers(Vector3 player, float elapsed)
        {
            bool fights = _avengers.Exists(a => a.Character != null && a.Character.target != null && a.Character.target == Player.Instance.transform);
            _unseenFor = fights ? 0f : _unseenFor + elapsed;
            bool leaves = _unseenFor > AvengerPatience;
            _tracksIn -= elapsed;
            bool tracks = _tracksIn <= 0f;
            if (tracks)
                _tracksIn = TracksEvery;
            for (int i = _avengers.Count - 1; i >= 0; i--)
            {
                Avenger one = _avengers[i];
                Character man = one.Character;
                bool dead = man == null || !man.alive || man.dying;
                bool gone = !dead && leaves && RaidWorldUtil.FlatDistance(man.transform.position, player) > AvengerNear;
                if (dead || gone)
                {
                    if (gone)
                    {
                        _trackedFactionCharacters.Remove(man);
                        _owned.Remove(man);
                        PatrolWalker.Despawn(man);
                    }

                    if (one.Waypoint != null)
                        UnityEngine.Object.Destroy(one.Waypoint.gameObject);
                    _avengers.RemoveAt(i);
                    continue;
                }

                if (one.Waypoint == null || PatrolWalker.IsEngaged(man))
                {
                    one.Settled = false;
                    continue;
                }

                if (leaves)
                {
                    one.Settled &= one.Goal == one.Home;
                    one.Goal = one.Home;
                }
                else if (tracks)
                {
                    float length;
                    TryFindTracks(man.transform.position, player, out one.Goal, out length);
                    one.Settled = false;
                }

                PatrolWalker.StandAt(man, one.Waypoint, one.Goal, one.Goal - man.transform.position, ref one.Settled);
            }
        }
    }
}
