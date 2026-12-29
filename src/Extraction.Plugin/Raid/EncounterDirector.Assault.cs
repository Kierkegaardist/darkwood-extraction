using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Waypoint = global::Waypoint;

    /// <summary>
    /// The attack on a base that its faction has called the player for: real men of the rival gather outside a gate and
    /// go for the chief. When most of them are dead, the rest leave, and the base is held.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        private const string AssaultGroupId = "assault";
        private const string MeleeAttacker = "VillagerPitchfork";
        private const int MinAttackers = 10;
        private const int MaxAttackers = 11;
        /// <summary>Counted from the moment the player comes in, or after a while without him.</summary>
        private const float AssaultWarning = 35f;
        private const float LatestAssault = 150f;
        private const float AssaultPoll = 0.5f;
        private const float AssaultSpeed = 3.5f;
        private const float GatherDistance = 650f;
        private const float GatherReach = 260f;
        /// <summary>Those who storm wait for the player's word, so they wait where no guard can shoot at them.</summary>
        private const float StormGatherDistance = 950f;
        private const float OutOfRange = 700f;
        private const int GatherTries = 6;
        private const float FarFromPlayer = 700f;
        /// <summary>Between two groups, so that they do not end up at the same gate.</summary>
        private const float GroupsApart = 1400f;
        /// <summary>Who has not moved for so long, with nobody near to fight, is caught on something.</summary>
        private const float StuckAfter = 6f;
        private const float StuckReach = 50f;
        private const float FightReach = 600f;
        private const float FarAhead = 200f;
        /// <summary>Whoever is this far away is no reason to stop.</summary>
        private const float ForgetReach = 800f;
        /// <summary>So near the chief they go for him, seen or not.</summary>
        private const float ChiefReach = 450f;
        /// <summary>With this share of its men left a base is lost, whether the chief lives or not.</summary>
        private const float LostShare = 0.5f;
        /// <summary>With this share of them left they give up.</summary>
        private const float BreakShare = 0.3f;
        private const float LeaderToughness = 1.6f;
        /// <summary>Only who comes this near draws him away while he waits.</summary>
        private const float LeaderReach = 330f;
        /// <summary>He stays outside until no more than this share of them is left.</summary>
        private const float LeaderShare = 0.6f;
        // When the player attacks a base together with a faction:
        private const float StormMeetAfter = 3f;
        /// <summary>They set out by themselves if he gives no order for so long.</summary>
        private const float LatestStorm = 240f;
        /// <summary>They may have set out by themselves just before the order.</summary>
        private const float LaunchPause = 1.5f;
        private const int FewerStormers = 3;
        private const float StormedShare = 0.25f;
        /// <summary>So long they stay in a base they have taken.</summary>
        private const float StormStay = 90f;

        private sealed class Attacker
        {
            public Character Character;
            public Waypoint Waypoint;
            public bool Settled;
            /// <summary>Keeps no line and goes for whoever is nearest.</summary>
            public bool IsDog;
            /// <summary>Where his group gathered, and where he goes when it is over.</summary>
            public Vector3 Home;
            public Vector3 Gate;
            /// <summary>Where he was when the player told them to hold.</summary>
            public Vector3 HoldAt;
            public Vector3 Mark;
            public float StillFor;
        }

        private readonly List<Attacker> _attackers = new List<Attacker>();
        /// <summary>If the player kills him, the others give up. Their own fight with the base they fight on without him.</summary>
        private Character _assaultLeader;
        private bool _hadLeader;
        private bool _leaderBeaten;
        /// <summary>The job: to defend this base, or to storm it.</summary>
        private RadioCall _defence;
        private bool _storms;
        /// <summary>They have set out. Before that they wait for the player, and the base knows nothing of them.</summary>
        private bool _launched;
        /// <summary>The player has told them to stay where they are.</summary>
        private bool _held;
        private float _launchedAt;
        private float _leaveAt;
        private float _assaultClock;
        private float _assaultAt;
        private float _assaultPoll;
        /// <summary>Below zero while they are being put down.</summary>
        private int _assaultSize;
        private int _assaultMen;
        private int _assaultSpawned;
        private int _defenders;
        private bool _assaultOver;
        private bool _baseLost;
        private readonly List<Vector3> _gatherAt = new List<Vector3>();
        /// <summary>The gate next to each of those places.</summary>
        private readonly Dictionary<Vector3, Vector3> _gateOf = new Dictionary<Vector3, Vector3>();

        private string AttackerId
        {
            get { return _storms ? _defence.FactionId : _defence.Enemy; }
        }

        private bool Stays
        {
            get { return _storms && _baseLost && _assaultClock < _leaveAt; }
        }

        /// <summary>For the display: how many are still in the fight, or null when there is no attack.</summary>
        internal string AssaultText
        {
            get
            {
                if (_defence == null || _assaultAt <= 0f)
                    return null;
                string enemy = WarPolicy.NameOf(AttackerId);
                if (_storms && _assaultOver)
                    return !_baseLost ? "ATTACK FAILED" : "BASE TAKEN" + (Stays ? ": " + enemy + " LEAVE IN " + Mathf.CeilToInt(_leaveAt - _assaultClock) + "s" : string.Empty);
                if (_storms && !_launched)
                {
                    Vector3 here = Player.Instance != null ? Player.Instance.transform.position : Vector3.zero;
                    Vector3 meet = _gatherAt.OrderBy(g => RaidWorldUtil.FlatDistance(g, here)).FirstOrDefault();
                    return enemy + " WAIT " + CompassOf(meet - here) + ": " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(meet, here) / 20f) + "m" + (UiInput.ControllerMode ? string.Empty : AllyKey + "ATTACK");
                }
                if (_storms)
                    return enemy + (_held ? " HOLD: " : " ATTACK: ") + _attackers.Count + "/" + _assaultSize + AllyKey + (_held ? "ATTACK" : "HOLD");
                return _assaultOver ? _baseLost ? "BASE LOST" : "BASE HELD" : _assaultSize <= 0 ? enemy + " ATTACK: " + Mathf.CeilToInt(Mathf.Max(0f, _assaultAt - _assaultClock)) + "s"
                    : enemy + " ATTACK: " + _attackers.Count + "/" + _assaultSize
                    + (_assaultLeader != null && Player.Instance != null ? ", LEADER " + CompassOf(_assaultLeader.transform.position - Player.Instance.transform.position) : string.Empty);
            }
        }

        private static string AllyKey
        {
            get { return "  [" + SquadInput.WheelLabel + "] "; }
        }

        /// <summary>What the men who storm a base with the player do on his next order, or null when there are none.</summary>
        internal string AllyOrder
        {
            get { return !_storms || _assaultSize <= 0 || _assaultOver ? null : _launched && !_held ? "HOLD" : "ATTACK"; }
        }

        internal string AllyName
        {
            get { return _defence == null ? string.Empty : WarPolicy.NameOf(AttackerId); }
        }

        /// <summary>Sends off the men who storm a base with the player, then stops them and sends them on in turn.</summary>
        internal void ToggleAllies()
        {
            if (!_storms || _assaultSize <= 0 || _assaultOver)
                return;
            if (!_launched)
                LaunchStorm();
            else if (Time.time - _launchedAt > LaunchPause)
                HoldAllies(!_held);
        }

        private void HoldAllies(bool hold)
        {
            if (_held == hold)
                return;
            _held = hold;
            foreach (Attacker one in _attackers.Where(a => a.Character != null))
            {
                one.HoldAt = one.Character.transform.position;
                one.Settled = false;
            }
        }

        /// <summary>Animals that come by are no reason to set out.</summary>
        private static bool IsDefender(Transform target)
        {
            RaidEncounterIdentity identity = target != null ? target.GetComponentInParent<RaidEncounterIdentity>() : null;
            return identity != null && identity.Origin == EncounterOrigin.BaseResident;
        }

        /// <summary>A guard in sight at the wall is no reason to attack before the player says so. One who comes close or shoots is.</summary>
        private static bool IsDrawnIn(Character man)
        {
            return IsDefender(man.target) && (man.health < man.maxHealth * 0.95f || RaidWorldUtil.FlatDistance(man.target.position, man.transform.position) < LeaderReach);
        }

        private void LaunchStorm()
        {
            _launched = true;
            _launchedAt = Time.time;
            _defenders = _baseLife != null ? _baseLife.Living : 0;
            ProvokeFaction(_baseFactionId, "ATTACK", null, 0f, false);
            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(AttackerId) + " ATTACK\n" + (_hadChief ? "KILL THE CHIEF" : "NO CHIEF: KILL " + Mathf.CeilToInt(_defenders * (1f - StormedShare)) + " MEN"));
        }

        private bool IsAlly(RaidEncounterIdentity identity)
        {
            return _defence != null && identity != null && identity.Person != null && !identity.IsTeammate && !identity.HitByPlayer
                && string.Equals(identity.FactionId, _defence.FactionId, StringComparison.OrdinalIgnoreCase)
                && (_storms ? identity.EncounterId == AssaultGroupId : identity.Origin == EncounterOrigin.BaseResident);
        }

        private void NoteAllyKill(RaidEncounterIdentity victim)
        {
            if (_assaultSize <= 0 || !IsAlly(victim.LastAttacker))
                return;
            PersonFate fate = RaidPeople.FateOf(victim.LastAttacker);
            if (fate != null)
                fate.Kills++;
        }

        /// <summary>The battle is won. Whoever came through it on the player's side has fought beside him.</summary>
        private void NoteComrades()
        {
            IEnumerable<RaidEncounterIdentity> men = _storms ? _attackers.Where(a => a.Character != null && a.Character.alive && !a.Character.dying).Select(a => a.Character.GetComponent<RaidEncounterIdentity>())
                : _baseLife != null ? _baseLife.Survivors : Enumerable.Empty<RaidEncounterIdentity>();
            foreach (PersonFate fate in men.Where(IsAlly).Select(RaidPeople.FateOf).Where(f => f != null).ToList())
                fate.FoughtBeside = true;
        }

        /// <summary>In a battle over a base the men take what the others drop. Only whom the player or his team kills leaves something for him.</summary>
        internal bool IsBattleDead(RaidEncounterIdentity identity)
        {
            return _defence != null && _assaultSize > 0 && _launched && !identity.IsChief && (identity.EncounterId == AssaultGroupId || identity.Origin == EncounterOrigin.BaseResident);
        }

        private void PrepareAssault()
        {
            _defence = PluginServices.Coordinator?.CurrentProfile?.War?.Calls.Find(c => c.Accepted && (c.Kind == RadioCallKind.Defend || c.Kind == RadioCallKind.Storm) && c.Done < c.Amount
                && string.Equals(c.SectorId, _raid.SectorId, StringComparison.OrdinalIgnoreCase));
            _assaultClock = 0f;
            _assaultAt = 0f;
            _assaultSize = 0;
            _assaultOver = false;
            _baseLost = false;
            _assaultLeader = null;
            _hadLeader = false;
            _leaderBeaten = false;
            _storms = _defence != null && _defence.Kind == RadioCallKind.Storm;
            _launched = !_storms;
            _held = false;
            _leaveAt = 0f;
        }

        private void TickAssault(float deltaTime)
        {
            if (_defence == null)
                return;
            _assaultClock += deltaTime;
            if (_assaultSize < 0)
            {
                SpawnAttacker();
                return;
            }

            _assaultPoll += deltaTime;
            if (_assaultPoll < AssaultPoll)
                return;
            _assaultPoll = 0f;
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            if (_storms && _assaultSize == 0)
            {
                if (_assaultClock < StormMeetAfter)
                    return;
                ChooseGates(player);
                StartAssault(player);
                return;
            }

            if (_storms && !_launched)
            {
                Attacker drawn = _attackers.FirstOrDefault(a => a.Character != null && IsDrawnIn(a.Character));
                if (drawn != null)
                {
                    _diagnostics?.LogInfo("Base: the storm sets out early, health " + drawn.Character.health + "/" + drawn.Character.maxHealth + ", " + drawn.Character.target.name + " at "
                        + drawn.Character.target.position + ", " + Mathf.RoundToInt(RaidWorldUtil.FlatDistance(drawn.Character.target.position, drawn.Character.transform.position)) + " away.");
                }
                if (drawn != null || _assaultClock > _assaultAt + LatestStorm)
                    LaunchStorm();
            }

            if (_assaultAt <= 0f)
            {
                if (_assaultClock < LatestAssault && FactionCompound.Current?.Area.Contains(player.x, player.z, 0f) != true)
                    return;
                _assaultAt = _assaultClock + AssaultWarning;
                PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(AttackerId) + " APPROACHING: " + Mathf.RoundToInt(AssaultWarning) + "s\n"
                    + AssaultStyle.Of(AttackerId).Text + ChooseGates(player));
                return;
            }

            if (_assaultClock < _assaultAt)
                return;
            if (_assaultSize == 0)
                StartAssault(player);
            else
                LeadAssault(player);
        }

        /// <summary>Returns where they come from, for the display. The base gathers there.</summary>
        private string ChooseGates(Vector3 player)
        {
            FactionCompound compound = FactionCompound.Current;
            AssaultStyle style = AssaultStyle.Of(AttackerId);
            _gatherAt.Clear();
            var held = new List<Vector3>();
            // One of the gates or several, but not where the player stands.
            List<Vector3> gates = compound.Plan.Posts.Where(p => p.Kind == CompoundPost.Gate).Select(p => compound.At(p.X, p.Z)).ToList();
            foreach (Vector3 gate in gates.OrderByDescending(g => (_storms ? -RaidWorldUtil.FlatDistance(g, player) : Mathf.Min(FarFromPlayer * 2f, RaidWorldUtil.FlatDistance(g, player))) + RaidWorldUtil.Range(_rng, 0f, 600f)))
            {
                Vector3 outwards = gate - compound.Center;
                outwards.y = 0f;
                Vector3 spot;
                if (_gatherAt.All(g => RaidWorldUtil.FlatDistance(g, gate) >= GroupsApart) && TryFindGatherPlace(gate + outwards.normalized * (_storms ? StormGatherDistance : GatherDistance), gate, out spot) && RaidWorldUtil.FlatDistance(spot, player) >= FarFromPlayer)
                {
                    _gatherAt.Add(spot);
                    _gateOf[spot] = gate;
                    held.Add(gate);
                    if (_gatherAt.Count == style.Groups)
                        break;
                }
            }

            if (!_storms)
                _baseLife?.Muster(held);
            return held.Count == 0 ? string.Empty : ", FROM " + string.Join(" + ", held.Select(g => CompassOf(g - compound.Center)).Distinct().ToArray());
        }

        private static string CompassOf(Vector3 way)
        {
            return Mathf.Abs(way.x) > Mathf.Abs(way.z) ? (way.x > 0f ? "EAST" : "WEST") : way.z > 0f ? "NORTH" : "SOUTH";
        }

        private void StartAssault(Vector3 player)
        {
            AssaultStyle style = AssaultStyle.Of(AttackerId);
            // Nobody appears in front of the player, who may have gone there meanwhile.
            if (_gatherAt.RemoveAll(g => RaidWorldUtil.FlatDistance(g, player) < FarFromPlayer) > 0 && _gatherAt.Count == 0)
                ChooseGates(player);
            // And the leader, who waits outside.
            int wanted = _rng.Next(MinAttackers, MaxAttackers + 1) - style.FewerMen + 1 - (_storms ? FewerStormers : 0);
            _assaultMen = wanted;
            _assaultSpawned = 0;
            _assaultSize = -1;
            // Whoever stands by the base has them all against him.
            if (_gatherAt.Count > 0 && !_storms)
                ProvokeFaction(AttackerId, "ATTACK", null, 0f, false);
        }

        /// <summary>One in a frame: all of them at once would be a jolt.</summary>
        private void SpawnAttacker()
        {
            AssaultStyle style = AssaultStyle.Of(AttackerId);
            if (_gatherAt.Count == 0 || _assaultSpawned >= _assaultMen + style.Dogs)
            {
                FinishAssaultStart(style);
                return;
            }

            int i = _assaultSpawned++;
            Vector3 spot, home = _gatherAt[i % _gatherAt.Count];
            if (!TryFindGatherPlace(home, home, out spot))
                spot = home;
            bool dog = i >= _assaultMen, gun = !dog && i % style.GunEvery == 0;
            Character man = Spawn(spot, dog ? DogPrefab : gun ? ArmedScavConfigurator.GunmanPrefab : MeleeAttacker, AssaultGroupId, EncounterOrigin.DaytimePatrol,
                dog ? "mutant_drop" : "scav_drop", true, gun, null, AttackerId, null, i == 0 && !_hadLeader);
            // A faction may have no more men, but still its dogs.
            if (man == null)
                return;
            // With nobody else left, one of the gunmen came for a man with a melee weapon.
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            if (!dog && !gun && PeopleRoster.IsGunman(identity?.Person?.Model))
                GunmanCover.Arm(man, _diagnostics, null, ArmsLevel(EncounterOrigin.DaytimePatrol, AssaultGroupId), EncounterDropService.StableHash(identity.Person.Id));
            bool leads = !dog && !_hadLeader && identity != null;
            float toughness = dog ? 1f : style.Toughness * (leads ? LeaderToughness : 1f);
            if (toughness > 1f)
                ArmedScavConfigurator.ApplyStatMultipliers(man, toughness, 1f);
            if (leads)
            {
                identity.IsLeader = true;
                _assaultLeader = man;
                _hadLeader = true;
            }
            man.canOpenDoor = !dog;
            // Or he runs to where he last saw somebody and stays there.
            man.relentlessPursuit = true;
            _awaitingCulling.Remove(man);
            StayAwake(man);
            _attackers.Add(new Attacker { Character = man, Waypoint = PatrolWalker.GiveWaypoint(man, spot, AssaultSpeed), IsDog = dog, Home = home, Gate = _gateOf[home] });
        }

        private void FinishAssaultStart(AssaultStyle style)
        {
            _assaultSize = _attackers.Count;
            _defenders = _baseLife != null ? _baseLife.Living : 0;
            _diagnostics?.RecordCheck("base", "assault", _assaultSize > 0, _assaultSize + "/" + (_assaultMen + style.Dogs) + " of " + AttackerId + ", "
                + style.Dogs + " dogs, " + (_baseLife != null ? _baseLife.Mustered : 0) + " wait, at " + string.Join(" ", _gatherAt.Select(g => (g - FactionCompound.Current.Center).ToString()).ToArray()));
            if (_assaultSize == 0 && _storms)
            {
                _defence = null;
            }
            else if (_assaultSize == 0)
            {
                HoldBase();
            }
            else if (_storms)
            {
                _assaultAt = _assaultClock;
                PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(AttackerId) + ": " + _assaultSize + " WAIT OUTSIDE\n" + "[" + SquadInput.WheelLabel + "] ATTACK / HOLD");
            }
        }

        /// <summary>Open ground with a way to the goal that is no great detour.</summary>
        private bool TryFindGatherPlace(Vector3 near, Vector3 goal, out Vector3 spot)
        {
            for (int i = 0; i < (_storms ? 2 : 1) * GatherTries; i++)
            {
                float length = 0f;
                if (TeamDirector.TryFindPlaceNear(near, 0f, GatherReach, out spot)
                    // Better a bad place than none.
                    && (!_storms || i >= GatherTries || IsOutOfRange(spot))
                    && _sector.ValidatePathStaysInSector(spot.x, spot.z, goal.x, goal.z, out length) && length < RaidWorldUtil.FlatDistance(spot, goal) * 1.6f + 100f)
                    return true;
            }

            spot = near;
            return false;
        }

        private bool IsOutOfRange(Vector3 spot)
        {
            return _baseLife == null || _baseLife.Survivors.All(man => man == null || RaidWorldUtil.FlatDistance(man.transform.position, spot) > OutOfRange);
        }

        private void LeadAssault(Vector3 player)
        {
            for (int i = _attackers.Count - 1; i >= 0; i--)
            {
                Attacker one = _attackers[i];
                bool gone = _assaultOver && !Stays && one.Character != null && (one.IsDog || RaidWorldUtil.FlatDistance(one.Character.transform.position, one.Home) < GatherReach)
                    && RaidWorldUtil.FlatDistance(one.Character.transform.position, player) > FarFromPlayer;
                if (one.Character != null && one.Character.alive && !one.Character.dying && !gone)
                    continue;
                if (gone)
                {
                    _trackedFactionCharacters.Remove(one.Character);
                    _owned.Remove(one.Character);
                    PatrolWalker.Despawn(one.Character);
                }
                if (one.Waypoint != null)
                    UnityEngine.Object.Destroy(one.Waypoint.gameObject);
                _attackers.RemoveAt(i);
            }

            if (_assaultLeader != null && (!_assaultLeader.alive || _assaultLeader.dying))
                _assaultLeader = null;
            if (!_assaultOver && _leaderBeaten)
                HoldBase(true);
            if (!_assaultOver && _attackers.Count <= Mathf.FloorToInt(_assaultSize * BreakShare))
                HoldBase();
            if (!_assaultOver && ((_hadChief && (_chief == null || !_chief.alive || _chief.dying)) || (_baseLife != null && _launched && _baseLife.Living < _defenders * (_storms ? StormedShare : LostShare))))
                LoseBase();
            Character chief = _chief != null && _chief.alive && !_chief.dying ? _chief : null;
            if (!_assaultOver && _launched)
                _baseLife?.Warn(_attackers.Select(a => a.Character.transform.position));
            foreach (Attacker one in _attackers)
            {
                bool waits = !_assaultOver && (!_launched || _held || (one.Character == _assaultLeader && _attackers.Count > _assaultSize * LeaderShare));
                Vector3 rest = _held && !_assaultOver ? one.HoldAt : one.Home;
                Character victim = _assaultOver || waits ? null : chief ?? _baseLife?.NextVictim(one.Character.transform.position);
                Vector3 goal = (_assaultOver && !Stays) || waits ? rest : victim != null ? victim.transform.position : _baseCenter;
                if (one.Character == _assaultLeader || (_storms && !_assaultOver))
                    one.Character.relentlessPursuit = !waits;
                if (_assaultOver)
                {
                    one.Character.relentlessPursuit = false;
                    // The player is always worth a fight.
                    if (_baseLost && !Stays && one.Character.target != null && !TeamMate.IsOwnSide(one.Character.target))
                        BaseLife.BreakOff(one.Character);
                }
                if (one.IsDog && !_assaultOver && !waits)
                {
                    Character prey = one.Character.target == null ? _baseLife?.Nearest(one.Character.transform.position) : null;
                    if (prey != null)
                        one.Character.attackCharacter(prey.transform);
                    FreeStuck(one, goal, player);
                    continue;
                }

                Transform foe = one.Character.target;
                if (foe != null && !one.Character.attacking && RaidWorldUtil.FlatDistance(foe.position, waits ? rest : one.Character.transform.position) > (waits ? LeaderReach : ForgetReach))
                {
                    one.Character.target = null;
                    one.Character.superTarget = null;
                    one.Character.setBehaviour(Character.Behaviour.idle);
                    one.Settled = false;
                }

                if (!_assaultOver && !waits && one.Character.target == null && !one.Character.attacking && victim != null
                    && victim.gameObject.activeInHierarchy && RaidWorldUtil.FlatDistance(one.Character.transform.position, goal) < ChiefReach)
                    one.Character.attackCharacter(victim.transform);
                FreeStuck(one, goal, player);
                if (one.Waypoint == null || PatrolWalker.IsEngaged(one.Character))
                {
                    one.Settled = false;
                    continue;
                }

                if (RaidWorldUtil.FlatDistance(one.Waypoint.transform.position, goal) > GatherReach)
                    one.Settled = false;
                PatrolWalker.StandAt(one.Character, one.Waypoint, goal, goal - one.Character.transform.position, ref one.Settled);
            }
        }

        /// <summary>Unseen by the player, he is put next to one who got well ahead, or else at the gate.</summary>
        private void FreeStuck(Attacker one, Vector3 goal, Vector3 player)
        {
            Vector3 here = one.Character.transform.position;
            Transform target = one.Character.target;
            bool fights = target != null && RaidWorldUtil.FlatDistance(target.position, here) < FightReach;
            if (fights || RaidWorldUtil.FlatDistance(here, one.Mark) > StuckReach || RaidWorldUtil.FlatDistance(here, goal) < GatherReach)
            {
                one.Mark = here;
                one.StillFor = 0f;
                return;
            }

            one.StillFor += AssaultPoll;
            if (one.StillFor < StuckAfter || RaidWorldUtil.FlatDistance(here, player) < FarFromPlayer)
                return;
            one.StillFor = 0f;
            Attacker ahead = _attackers.Where(a => a != one && a.StillFor < 1f && RaidWorldUtil.FlatDistance(a.Character.transform.position, goal) < RaidWorldUtil.FlatDistance(here, goal) - FarAhead
                    && RaidWorldUtil.FlatDistance(a.Character.transform.position, player) > FarFromPlayer)
                .OrderBy(a => RaidWorldUtil.FlatDistance(a.Character.transform.position, here)).FirstOrDefault();
            Vector3 spot;
            if (!TeamDirector.TryFindPlaceNear(ahead != null ? ahead.Character.transform.position : one.Gate, 50f, GatherReach, out spot) || RaidWorldUtil.FlatDistance(spot, player) < FarFromPlayer)
                return;
            one.Character.teleport(spot);
            one.Settled = false;
            _diagnostics?.LogInfo("Base: " + one.Character.name + " was stuck at " + here + " and goes on from " + spot + ".");
        }

        /// <summary>They have what they came for and leave.</summary>
        private void LoseBase()
        {
            _assaultOver = true;
            _baseLost = true;
            _assaultLeader = null;
            CapturedFacts.BaseLost = true;
            if (_storms)
            {
                NoteComrades();
                _leaveAt = _assaultClock + StormStay;
                PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(_baseFactionId) + " BASE TAKEN" + (_armory != null && (_chief == null || !_chief.alive || _chief.dying) ? ", ARMORY OPEN" : string.Empty)
                    + (_defence.Credits > 0 ? "\n+" + _defence.Credits + " CR ON EXTRACT" : string.Empty));
                return;
            }

            _baseLife?.StandDown();
            PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(_baseFactionId) + " BASE LOST\nJOB FAILED");
        }

        private void HoldBase(bool leaderKilled = false)
        {
            _assaultOver = true;
            _assaultLeader = null;
            CapturedFacts.BaseDefended = true;
            CapturedFacts.AssaultLeaderKilled = leaderKilled;
            if (_storms)
            {
                PluginServices.Coordinator?.NotifyContractToast(WarPolicy.NameOf(AttackerId) + " ATTACK FAILED\nJOB FAILED");
                return;
            }

            NoteComrades();
            PluginServices.Coordinator?.NotifyContractToast((leaderKilled ? "LEADER KILLED: " : string.Empty) + WarPolicy.NameOf(_baseFactionId) + " BASE HELD\n+" + _defence.Credits + " CR ON EXTRACT");
        }

        private void CleanupAssault()
        {
            foreach (Attacker one in _attackers)
            {
                if (one.Waypoint != null)
                    UnityEngine.Object.Destroy(one.Waypoint.gameObject);
            }

            _attackers.Clear();
            _assaultLeader = null;
            _hadLeader = false;
            _defence = null;
            _gatherAt.Clear();
            _gateOf.Clear();
        }
    }
}
