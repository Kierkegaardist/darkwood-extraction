using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using Waypoint = global::Waypoint;

    /// <summary>
    /// What the men of a base do all day: guard, work, eat, train, sit at the fire, sleep. Once somebody fights there,
    /// everybody wakes up; some go after the intruder, the others stay with their chief.
    /// </summary>
    internal sealed class BaseLife
    {
        private const float TickSeconds = 0.25f;
        private const float CalmSeconds = 8f;
        private const float AtPost = 60f;
        private const float WalkSpeed = 2f;
        private const float RunSpeed = 3.5f;
        private const float MaxWalkSeconds = 150f;
        private const float MinStaySeconds = 25f;
        private const float MaxStaySeconds = 80f;
        private const float GateStay = 3f;
        private const float SleepStay = 5f;
        private const float BedChance = 0.08f;
        private const float PillowOffset = 43f;
        /// <summary>From the middle of a bed to its foot, where he gets up.</summary>
        private const float BedFoot = 105f;
        /// <summary>A sleeper hears somebody this close after a while, sooner if he runs.</summary>
        private const float SleeperHears = 95f;
        private const float SleeperPatience = 5f;
        private const float MinWakeSeconds = 2f;
        private const float MaxWakeSeconds = 18f;
        private const float AlarmSeconds = 60f;
        private const float AnimalReach = 900f;
        /// <summary>So far behind the gate they wait for an attack they know of, and so near they let it come.</summary>
        private const float MusterDepth = 380f;
        private const float MusterReach = 170f;
        private const float MusterUntil = 750f;
        private const float MusterSeconds = 75f;
        private const float MusterShare = 0.55f;
        /// <summary>Whoever stayed where he was joins in when they are this close to him.</summary>
        private const float JoinReach = 800f;
        private const float SearchReach = 260f;
        /// <summary>They meet this far from an intruder and go for him together, after this long at the latest.</summary>
        private const float RallyDistance = 700f;
        private const float RallySeconds = 14f;
        private const int RallyMen = 5;
        /// <summary>The next ones come when so few of the last are left.</summary>
        private const int WaveLeft = 1;
        private const float WavePause = 12f;
        private const float WaveShare = 0.5f;
        private const int Bodyguards = 2;
        private const float GuardDistance = 90f;
        /// <summary>Two men at each gate have posts there. These come on top, from the inside.</summary>
        private const int MenPerGate = 2;
        private const float GateDepth = 130f;
        private const float GateSpread = 90f;
        /// <summary>Posts this close to each other are at the same gate.</summary>
        internal const float GateWidth = 900f;
        private const float GuardReach = 650f;
        private const float BreakOffReach = 160f;
        /// <summary>At night most of the men who do not stand guard are in bed.</summary>
        private const float NightBedChance = 0.8f;
        private const float BedtimeSeconds = 75f;
        private const float FireChance = 0.6f;
        private const float LanternRange = 330f;
        private const float FirstGatherMin = 40f;
        private const float GatherMin = 240f;
        private const float GatherMax = 400f;
        private const float GatherSeconds = 120f;
        private const float GatherShare = 0.8f;
        private const float NearReach = 450f;
        private const float TableSeat = 195f;
        private const float DeskSeat = 100f;
        private const int CellChoices = 5;
        private const int WindowTag = 4;
        private const int WindowPenalty = 60000;
        private const string LyingClip = "Death1";

        internal sealed class Place
        {
            public CompoundPost Post;
            public Vector3 Spot;
            public Vector3 View;
            public bool Taken;
            /// <summary>Next to it, or null.</summary>
            public FactionCompound.Seat Seat;
            /// <summary>Only taken when everybody comes together.</summary>
            public bool ForMany;

            public bool IsBed
            {
                get { return Post.Kind == CompoundPost.Bed; }
            }
        }

        private sealed class Man
        {
            public Character Character;
            public RaidEncounterIdentity Identity;
            public Waypoint Waypoint;
            public Place Place;
            public bool IsChief;
            public bool IsGuard;
            public bool IsWounded;
            public bool Asleep;
            public bool Sits;
            /// <summary>He walks around the furniture of his own home without moving it.</summary>
            public bool Careful;
            /// <summary>To the tables or the chapel, however far away the player is.</summary>
            public bool Called;
            public bool Settled;
            public bool Hunts;
            /// <summary>One of those who stay with the chief, on either side of him.</summary>
            public int Guards;
            /// <summary>Taken off the world grid, which stops everybody far from the player.</summary>
            public bool Roused;
            public bool WasBlind;
            public float Disturbed;
            public float WakesIn = -1f;
            public float CalmFor = CalmSeconds;
            public float TimeLeft;
            public float WalkingFor;
            public Vector3 SearchSpot;
            /// <summary>The gate he helps to hold, while the attack is still on its way.</summary>
            public Vector3 Muster;
            /// <summary>Nobody gets out here as long as he stands.</summary>
            public Vector3 Gate;
        }

        private readonly List<Man> _men = new List<Man>();
        private readonly List<Place> _places = new List<Place>();
        private readonly List<Collider> _loose;
        private readonly System.Random _rng;
        private readonly Action<Character> _rouse;
        private readonly Action<Character> _rest;
        private readonly string _gathering;
        private float _gatherIn;
        private float _gatherFor;
        private float _timer;
        private float _alarm;
        private Vector3 _alarmAt;
        private readonly List<Vector3> _threats = new List<Vector3>();
        private Vector3 _center;
        private float _musterFor;
        private float _waveIn;
        private bool _rallying;
        private bool _loud;
        private bool _night;

        internal BaseLife(FactionCompound compound, System.Random rng, Action<Character> rouse, Action<Character> rest)
        {
            _rng = rng;
            _loose = compound.Loose;
            _center = compound.Center;
            _rouse = rouse;
            _rest = rest;
            foreach (CompoundPost post in compound.Plan.Posts)
            {
                if (post.Kind == CompoundPost.Merchant || post.Kind == CompoundPost.Armory || post.Kind == CompoundPost.Dog)
                    continue;
                Vector3 view = Quaternion.Euler(0f, post.Yaw, 0f) * Vector3.forward;
                Vector3 spot = compound.At(post.X, post.Z);
                if (post.Kind == CompoundPost.Bed)
                {
                    spot += view * BedFoot;
                    view = -view;
                }

                _places.Add(new Place { Post = post, Spot = spot, View = view });
            }

            // Tables and prayer first, then whoever works next to a chair.
            foreach (Place place in _places.OrderBy(p => p.Post.Kind != CompoundPost.Mess && p.Post.Kind != CompoundPost.Pray))
            {
                string kind = place.Post.Kind;
                bool meal = kind == CompoundPost.Mess || kind == CompoundPost.Pray;
                if (place.IsBed || kind == CompoundPost.Gate || kind == CompoundPost.Train)
                    continue;
                FactionCompound.Seat seat = compound.Seats.Where(s => !s.Taken && RaidWorldUtil.FlatDistance(s.At, place.Spot) < (meal ? TableSeat : DeskSeat))
                    .OrderBy(s => RaidWorldUtil.FlatDistance(s.At, place.Spot)).FirstOrDefault();
                if (seat == null)
                    continue;
                seat.Taken = true;
                place.Seat = seat;
            }

            // Where they all come together: the chapel, or the tables. Its other seats are for that alone.
            _gathering = _places.Exists(p => p.Post.Kind == CompoundPost.Pray) ? CompoundPost.Pray : CompoundPost.Mess;
            foreach (Place model in _places.FindAll(p => p.Post.Kind == _gathering))
            {
                foreach (FactionCompound.Seat seat in compound.Seats.Where(s => !s.Taken && RaidWorldUtil.FlatDistance(s.At, model.Spot) < TableSeat))
                {
                    seat.Taken = true;
                    _places.Add(new Place { Post = model.Post, Spot = model.Spot, View = model.View, Seat = seat, ForMany = true });
                }
            }

            _gatherIn = RaidWorldUtil.Range(_rng, FirstGatherMin, GatherMax);
        }

        internal int Sitting
        {
            get { return _men.Count(man => man.Sits); }
        }

        internal int Asleep
        {
            get { return _men.Count(man => man.Asleep); }
        }

        /// <summary>Everybody finishes what he is doing. The guards get lanterns, which also give them away.</summary>
        internal void BeginNight()
        {
            if (_night)
                return;
            _night = true;
            foreach (Man man in _men)
            {
                if (man.IsGuard)
                    GiveLantern(man);
                else if (!man.Asleep)
                    man.TimeLeft = Mathf.Min(man.TimeLeft, RaidWorldUtil.Range(_rng, 0f, BedtimeSeconds));
            }
        }

        private static void GiveLantern(Man man)
        {
            if (man.Character == null)
                return;
            var lantern = new GameObject("DWX_Lantern");
            lantern.transform.SetParent(man.Character.transform, false);
            lantern.transform.position = Core.getYPos(man.Character.transform.position, PosType.objects, false);
            SignalBeacon.Attach(lantern, new Color(1f, 0.7f, 0.36f), LanternRange, 0.9f, 1.1f, 0.08f);
        }

        internal bool Alarmed
        {
            get { return _alarm > 0f; }
        }

        /// <summary>Of a kind, or any where something can be done. Null if all are taken.</summary>
        internal Place Claim(string kind, bool chief, bool bed, Vector3? from = null)
        {
            string wanted = bed ? CompoundPost.Bed : kind;
            List<Place> free = _places.FindAll(p => !p.Taken && (!p.ForMany || (Gathers && wanted == _gathering)) && (wanted != null ? p.Post.Kind == wanted
                : !p.IsBed && p.Post.Kind != CompoundPost.Gate && p.Post.Kind != CompoundPost.Chief));
            if (free.Count == 0 && kind == CompoundPost.Gate)
                free = _places.FindAll(p => !p.Taken && !p.ForMany && !p.IsBed && p.Post.Kind != CompoundPost.Chief);
            if (free.Count == 0)
                return null;
            Place place = from.HasValue ? DrawNear(free, from.Value) : free[_rng.Next(free.Count)];
            place.Taken = true;
            return place;
        }

        /// <summary>Nobody crosses the whole base for every little thing, only now and then.</summary>
        private Place DrawNear(List<Place> free, Vector3 from)
        {
            List<float> weights = free.ConvertAll(p =>
            {
                float share = 1f + RaidWorldUtil.FlatDistance(p.Spot, from) / NearReach;
                return 1f / (share * share);
            });
            float roll = RaidWorldUtil.Range(_rng, 0f, weights.Sum());
            for (int i = 0; i < free.Count; i++)
            {
                if ((roll -= weights[i]) < 0f)
                    return free[i];
            }

            return free[free.Count - 1];
        }

        /// <summary>Under a roof and far from the gates, for somebody who is not to get out. Null if there is no such place.</summary>
        internal Place ClaimCell(FactionCompound compound)
        {
            HideoutPlanGrid grid = compound.Plan.ToGrid();
            List<Place> gates = _places.FindAll(p => p.Post.Kind == CompoundPost.Gate);
            List<Place> rooms = _places.Where(p => !p.Taken && !p.ForMany && !p.IsBed && p.Post.Kind != CompoundPost.Gate && p.Post.Kind != CompoundPost.Chief && p.Post.Kind != CompoundPost.Radio
                    && grid.HasFloor(Mathf.FloorToInt(p.Post.X / HideoutPlanGrid.CellSize), Mathf.FloorToInt(p.Post.Z / HideoutPlanGrid.CellSize)))
                .OrderByDescending(p => gates.Count == 0 ? 0f : gates.Min(g => RaidWorldUtil.FlatDistance(g.Spot, p.Spot))).Take(CellChoices).ToList();
            if (rooms.Count == 0)
                return null;
            Place cell = rooms[_rng.Next(rooms.Count)];
            cell.Taken = true;
            return cell;
        }

        internal void Leave(Place place)
        {
            place.Taken = false;
        }

        internal void Add(Character character, Place place, bool chief, bool guard, bool sleeps, bool wounded)
        {
            // They live here: doors are for opening, and windows are no way out.
            character.canAttackDoor = false;
            character.canOpenDoor = true;
            Seeker seeker = character.GetComponent<Seeker>();
            if (seeker != null)
                seeker.tagPenalties[WindowTag] = WindowPenalty;
            var man = new Man
            {
                Character = character,
                Identity = character.GetComponent<RaidEncounterIdentity>(),
                Place = place,
                IsChief = chief,
                IsGuard = guard,
                IsWounded = wounded,
                WasBlind = character.blind,
                Waypoint = PatrolWalker.GiveWaypoint(character, place.Spot, WalkSpeed),
                TimeLeft = Stay(place, guard) * RaidWorldUtil.Range(_rng, 0.1f, 1f)
            };
            _men.Add(man);
            if (sleeps)
                LieDown(man);
        }

        private float Stay(Place place, bool guard)
        {
            return RaidWorldUtil.Range(_rng, MinStaySeconds, MaxStaySeconds) * (guard ? GateStay : place.IsBed ? SleepStay : 1f);
        }

        internal void Tick(float deltaTime, bool hostile)
        {
            _timer += deltaTime;
            if (_timer < TickSeconds)
                return;
            float elapsed = _timer;
            _timer = 0f;
            if (Alarmed && _alarm <= elapsed && _loud && _threats.Count == 0)
                Call(_alarmAt, PersonSpeech.Lost);
            _alarm = Mathf.Max(0f, _alarm - elapsed);
            _musterFor = Mathf.Max(0f, _musterFor - elapsed);
            if (_alarm <= 0f)
            {
                _threats.Clear();
                foreach (Man man in _men)
                    man.Gate = Vector3.zero;
            }

            Gather(elapsed);
            LeadWaves(elapsed);
            Vector3 player;
            bool seen = RaidWorldUtil.TryGetPlayerPosition(out player);
            for (int i = _men.Count - 1; i >= 0; i--)
            {
                Man man = _men[i];
                if (man.Character == null || !man.Character.alive || man.Character.dying)
                {
                    StandUp(man, false);
                    if (man.Character != null)
                        man.Character.playingCustomAni = false;
                    Dismiss(man);
                    _men.RemoveAt(i);
                    continue;
                }

                if (man.Called && (Alarmed || _night || man.Sits || (man.Roused && man.Place.Post.Kind != _gathering)))
                    man.Called = false;
                if (man.Roused && !Alarmed && !man.Called && !PatrolWalker.IsEngaged(man.Character))
                {
                    man.Roused = false;
                    man.Settled = false;
                    _rest(man.Character);
                }

                if (!man.Character.gameObject.activeInHierarchy)
                {
                    man.Settled = false;
                    // The game forgets it about whoever is switched off.
                    man.Careful = false;
                    StandUp(man, true);
                    if (man.Asleep && man.WakesIn >= 0f)
                        man.WakesIn = Mathf.Max(0f, man.WakesIn - elapsed);
                    if (man.Asleep && man.WakesIn == 0f)
                        GetUp(man);
                    if (Alarmed && (man.Hunts || (man.Guards != 0 && _loud)) && !man.Asleep)
                        Rouse(man);
                    else if (man.Called && !man.Asleep && (man.TimeLeft -= elapsed) <= 0f)
                    {
                        MoveOn(man);
                        if (man.Place.Post.Kind == _gathering)
                            Rouse(man);
                        else
                            man.Called = false;
                    }
                    else if (_night && !Minds(man) && !man.IsGuard && !man.Asleep)
                        GoUnseen(man, elapsed);
                    continue;
                }

                if (man.Asleep)
                {
                    Sleep(man, elapsed, seen ? RaidWorldUtil.FlatDistance(player, man.Character.transform.position) : float.MaxValue);
                    continue;
                }

                TreadCarefully(man, !Minds(man) && man.Character.target == null);
                if (PatrolWalker.IsEngaged(man.Character))
                {
                    StandUp(man, true);
                    man.CalmFor = 0f;
                    man.Settled = false;
                    if (man.Character.target != null && !man.Identity.Wounded && (hostile || !TeamMate.IsOwnSide(man.Character.target)))
                        Raise(man.Character.target.position, !IsBeast(man.Character.target));
                    continue;
                }

                man.CalmFor += elapsed;
                if (man.Waypoint != null && !man.Character.playingCustomAni && (Minds(man) || man.CalmFor >= CalmSeconds))
                    Lead(man, elapsed);
            }
        }

        internal bool Gathers
        {
            get { return _gatherFor > 0f; }
        }

        /// <summary>By day, now and then, most of them go to eat or to pray. The rest of the base is emptier meanwhile.</summary>
        private void Gather(float elapsed)
        {
            if (_night || Alarmed)
            {
                _gatherFor = 0f;
                return;
            }

            _gatherFor = Mathf.Max(0f, _gatherFor - elapsed);
            _gatherIn -= elapsed;
            if (_gatherIn > 0f)
                return;
            _gatherIn = RaidWorldUtil.Range(_rng, GatherMin, GatherMax);
            _gatherFor = GatherSeconds;
            Vector3 player;
            if (RaidWorldUtil.TryGetPlayerPosition(out player))
                Call(player, _gathering == CompoundPost.Pray ? PersonSpeech.Prayer : PersonSpeech.Food);
            foreach (Man man in _men)
            {
                man.Called = !man.Asleep && !man.IsGuard && !man.IsWounded && _rng.NextDouble() < GatherShare;
                if (man.Called)
                    man.TimeLeft = Mathf.Min(man.TimeLeft, RaidWorldUtil.Range(_rng, 0f, GatherSeconds * 0.15f));
            }
        }

        /// <summary>Enemies are there, whether anybody sees them yet or not.</summary>
        internal void Warn(IEnumerable<Vector3> enemies)
        {
            _threats.Clear();
            _threats.AddRange(enemies);
            if (_threats.Count == 0)
                return;
            Raise(_threats[0], true, PersonSpeech.Attack);
            foreach (Man man in _men)
            {
                if (!man.Hunts && !man.IsChief && !man.IsWounded && !man.Asleep && RaidWorldUtil.FlatDistance(ThreatTo(man), man.Character.transform.position) < JoinReach)
                {
                    man.Hunts = true;
                    Release(man);
                }

                if (man.Muster != Vector3.zero && (_musterFor <= 0f || man.Character.target != null || RaidWorldUtil.FlatDistance(ThreatTo(man), man.Muster) < MusterUntil))
                    Release(man);
            }
        }

        /// <summary>The chief is dead: his guards want revenge, and at every gate some wait for whoever did it.</summary>
        internal void CloseGates(List<Vector3> gates, Vector3 intruder)
        {
            Raise(intruder, true, string.Empty);
            Call(intruder, PersonSpeech.ChiefDead, true);
            foreach (Man man in _men)
            {
                man.Hunts |= man.Guards != 0;
                man.Guards = 0;
            }

            foreach (Vector3 gate in gates)
            {
                Vector3 inwards = _center - gate;
                inwards.y = 0f;
                Vector3 spot = gate + inwards.normalized * GateDepth;
                int more = MenPerGate;
                foreach (Man man in _men.Where(m => m.Gate == Vector3.zero && !m.IsChief && !m.IsWounded && !m.Asleep && m.Character.target == null)
                    .OrderBy(m => RaidWorldUtil.FlatDistance(m.Character.transform.position, gate)).ToList())
                {
                    bool own = man.IsGuard && RaidWorldUtil.FlatDistance(man.Place.Spot, gate) < GateWidth;
                    if (!own && (man.IsGuard || more-- <= 0))
                        continue;
                    Release(man);
                    man.Hunts = true;
                    man.Gate = spot;
                }
            }
        }

        /// <summary>An attack is on its way to these gates: whoever can fight waits for it there, and nobody goes out alone.</summary>
        internal void Muster(List<Vector3> gates)
        {
            if (gates.Count == 0)
                return;
            _threats.Clear();
            Raise(gates[0], true, PersonSpeech.ToTheGates);
            _rallying = false;
            _musterFor = MusterSeconds;
            var perGate = new int[gates.Count];
            int called = Mathf.RoundToInt(_men.Count(m => !m.IsChief && !m.IsWounded) * MusterShare);
            // Those who are near come, the others keep an eye on the rest of the base.
            foreach (Man man in _men.OrderBy(m => gates.Min(g => RaidWorldUtil.FlatDistance(g, m.Character.transform.position))))
            {
                man.Muster = Vector3.zero;
                if (man.Asleep && man.WakesIn > MinWakeSeconds)
                    man.WakesIn = RaidWorldUtil.Range(_rng, 0f, MinWakeSeconds * 2f);
                man.Hunts = MayHunt(man) && called > 0;
                if (!man.Hunts)
                    continue;
                called--;
                // To the nearest gate, unless the other one has far fewer men.
                int most = perGate.Min() + 2;
                int at = Enumerable.Range(0, gates.Count).Where(i => perGate[i] < most).OrderBy(i => RaidWorldUtil.FlatDistance(gates[i], man.Character.transform.position)).First();
                perGate[at]++;
                Vector3 gate = gates[at];
                Vector3 inwards = _center - gate;
                inwards.y = 0f;
                man.Muster = gate + inwards.normalized * MusterDepth;
                man.SearchSpot = Vector3.zero;
                man.Settled = false;
                man.WalkingFor = 0f;
            }
        }

        /// <summary>It is over, and nobody runs after them.</summary>
        internal void StandDown()
        {
            _alarm = 0f;
            _musterFor = 0f;
            _threats.Clear();
            foreach (Man man in _men)
            {
                man.Hunts = false;
                man.Gate = Vector3.zero;
                Release(man);
                if (man.Character != null && !man.Asleep)
                    BreakOff(man.Character);
            }
        }

        /// <summary>He lets go of whoever he is after, unless that one is right in front of him.</summary>
        internal static void BreakOff(Character character)
        {
            if (character.target == null || character.attacking || RaidWorldUtil.FlatDistance(character.target.position, character.transform.position) < BreakOffReach)
                return;
            character.target = null;
            character.superTarget = null;
            character.setBehaviour(Character.Behaviour.idle);
        }

        private static void Release(Man man)
        {
            man.Muster = Vector3.zero;
            man.SearchSpot = Vector3.zero;
            man.Settled = false;
        }

        private Vector3 ThreatTo(Man man)
        {
            Vector3 nearest = _alarmAt;
            float least = float.MaxValue;
            foreach (Vector3 threat in _threats)
            {
                float away = RaidWorldUtil.FlatDistance(threat, man.Character.transform.position);
                if (away >= least)
                    continue;
                least = away;
                nearest = threat;
            }

            return nearest;
        }

        /// <summary>Of those who are up and about. Null if there is nobody.</summary>
        internal Character Nearest(Vector3 at)
        {
            return _men.Where(m => m.Character != null && m.Character.alive && !m.Character.dying && !m.Asleep && m.Character.gameObject.activeInHierarchy)
                .Select(m => m.Character).OrderBy(c => RaidWorldUtil.FlatDistance(c.transform.position, at)).FirstOrDefault();
        }

        /// <summary>Whom an attacker goes for when there is no chief: sleepers and wounded too, or the fight never ends.</summary>
        internal Character NextVictim(Vector3 at)
        {
            return _men.Where(m => m.Character != null && m.Character.alive && !m.Character.dying).Select(m => m.Character)
                .OrderBy(c => c.gameObject.activeInHierarchy ? 0 : 1).ThenBy(c => RaidWorldUtil.FlatDistance(c.transform.position, at)).FirstOrDefault();
        }

        internal int Living
        {
            get { return _men.Count(m => m.Character != null && m.Character.alive && !m.Character.dying); }
        }

        internal IEnumerable<RaidEncounterIdentity> Survivors
        {
            get { return _men.Where(m => m.Character != null && m.Character.alive && !m.Character.dying).Select(m => m.Identity); }
        }

        internal int Mustered
        {
            get { return _men.Count(m => m.Muster != Vector3.zero && RaidWorldUtil.FlatDistance(m.Character.transform.position, m.Muster) < MusterReach * 2f); }
        }

        private static bool IsBeast(Transform target)
        {
            Character other = target.GetComponentInParent<Character>();
            return other != null && !TeamMate.IsOwnSide(other) && !RaidEncounterIdentity.IsHumanPrefab(other.name);
        }

        /// <summary>Whoever sees an enemy calls the others. For an animal nobody gets out of bed.</summary>
        private void Raise(Vector3 at, bool loud, string call = PersonSpeech.Intruder)
        {
            if (!Alarmed)
                _loud = false;
            bool wakes = loud && !_loud;
            _loud |= loud;
            bool first = !Alarmed;
            _alarm = AlarmSeconds;
            _alarmAt = at;
            if ((first || wakes) && _loud)
            {
                PickBodyguards();
                Call(at, call);
            }

            foreach (Man man in _men)
            {
                if (wakes && man.Asleep && man.WakesIn < 0f)
                    man.WakesIn = RaidWorldUtil.Range(_rng, MinWakeSeconds, MaxWakeSeconds);
                if (!first && !wakes)
                    continue;
                man.Settled = false;
                man.WalkingFor = 0f;
                // The guards of the gates and half of the others look for him. An animal is for those who are close.
                man.Hunts = MayHunt(man) && (!_loud ? !man.IsGuard && !man.Asleep && RaidWorldUtil.FlatDistance(man.Character.transform.position, at) < AnimalReach
                    : man.IsGuard || _rng.Next(2) == 0);
                man.SearchSpot = Vector3.zero;
            }

            if ((first || wakes) && _loud && _threats.Count == 0)
                Rally();
        }

        /// <summary>Against an intruder. An attack that was announced is met at the gates instead.</summary>
        private void LeadWaves(float elapsed)
        {
            if (!Alarmed || !_loud || _threats.Count > 0 || (_musterFor > 0f && !_rallying))
            {
                _rallying = false;
                return;
            }

            if (_rallying)
            {
                List<Man> coming = _men.FindAll(m => m.Muster != Vector3.zero);
                // After whoever has called out the alarm.
                if (_gatherCall && coming.Count > 1 && Time.time >= _callAt)
                {
                    _gatherCall = false;
                    Call(coming[0].Muster, PersonSpeech.Gather);
                }

                int there = coming.Count(m => RaidWorldUtil.FlatDistance(m.Character.transform.position, m.Muster) < MusterReach * 2f);
                if (_musterFor > 0f && there < Mathf.Min(RallyMen, coming.Count))
                    return;
                _rallying = false;
                _waveIn = WavePause;
                if (coming.Count > 1)
                    Call(_alarmAt, PersonSpeech.Charge);
                foreach (Man man in coming)
                    Release(man);
                return;
            }

            _waveIn -= elapsed;
            if (_waveIn > 0f || _men.Count(m => m.Hunts && !m.IsWounded && m.Gate == Vector3.zero) > WaveLeft)
                return;
            List<Man> next = _men.FindAll(m => !m.Hunts && !m.Asleep && MayHunt(m));
            if (next.Count == 0)
                return;
            foreach (Man man in next.OrderBy(m => RaidWorldUtil.FlatDistance(m.Character.transform.position, _alarmAt)).Take(Mathf.Max(3, Mathf.CeilToInt(next.Count * WaveShare))))
                man.Hunts = true;
            Rally();
        }

        private void Rally()
        {
            Vector3 way = _center - _alarmAt;
            way.y = 0f;
            Vector3 spot = _alarmAt + Vector3.ClampMagnitude(way, RallyDistance);
            _rallying = true;
            _musterFor = RallySeconds;
            _gatherCall = false;
            foreach (Man man in _men)
            {
                // Whoever is close to him already fights.
                if (!man.Hunts || man.Gate != Vector3.zero || man.Character.target != null || RaidWorldUtil.FlatDistance(man.Character.transform.position, _alarmAt) < RallyDistance)
                    continue;
                Release(man);
                man.WalkingFor = 0f;
                man.Muster = spot;
                _gatherCall = true;
            }
        }

        private const float EarShot = 750f;
        private const float CallPause = 2.5f;
        private float _callAt;
        private bool _gatherCall;

        /// <summary>From the nearest man who is awake, if the player is close enough to hear him. One at a time.</summary>
        internal void Call(Vector3 near, string text, bool always = false)
        {
            Vector3 player;
            if (string.IsNullOrEmpty(text) || !always && Time.time < _callAt || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            Man man = _men.Where(m => m.Character != null && m.Character.alive && !m.Character.dying && !m.Asleep && !m.IsWounded && m.Character.gameObject.activeInHierarchy
                    && RaidWorldUtil.FlatDistance(m.Character.transform.position, player) < EarShot)
                .OrderBy(m => RaidWorldUtil.FlatDistance(m.Character.transform.position, near)).FirstOrDefault();
            if (man == null)
                return;
            _callAt = Time.time + CallPause;
            PersonSpeech.Say(man.Character, text);
        }

        private bool MayHunt(Man man)
        {
            return !man.IsChief && !man.IsWounded && man.Guards == 0;
        }

        /// <summary>The nearest who are up. Whoever falls is not replaced.</summary>
        private void PickBodyguards()
        {
            foreach (Man man in _men)
                man.Guards = 0;
            Man chief = _men.Find(m => m.IsChief);
            if (chief == null)
                return;
            int side = 1;
            foreach (Man man in _men.Where(m => !m.IsChief && !m.IsWounded && !m.IsGuard)
                .OrderBy(m => m.Asleep).ThenBy(m => RaidWorldUtil.FlatDistance(m.Character.transform.position, chief.Character.transform.position)).Take(Bodyguards))
            {
                man.Guards = side;
                side = -side;
            }
        }

        /// <summary>Between him and the danger, and at whoever he fights.</summary>
        private bool GuardChief(Man man, ref Vector3 spot)
        {
            Man chief = _men.Find(m => m.IsChief);
            if (chief == null)
                return false;
            Rouse(man);
            Vector3 at = chief.Character.transform.position, way = _alarmAt - at;
            Transform foe = chief.Character.target;
            if (foe != null && man.Character.target == null && RaidWorldUtil.FlatDistance(foe.position, man.Character.transform.position) < GuardReach)
            {
                man.Character.attackCharacter(foe);
                return true;
            }

            way.y = 0f;
            way.Normalize();
            Vector3 wanted = at + (way + new Vector3(way.z, 0f, -way.x) * man.Guards).normalized * GuardDistance;
            if (man.SearchSpot == Vector3.zero || RaidWorldUtil.FlatDistance(man.SearchSpot, at) > GuardDistance * 2f)
            {
                man.SearchSpot = Core.isPointWalkable(wanted) ? wanted : at;
                man.Settled = false;
            }

            spot = man.SearchSpot;
            return true;
        }

        /// <summary>Nobody but those who hunt it cares about an animal.</summary>
        private bool Minds(Man man)
        {
            return Alarmed && (_loud || man.Hunts);
        }

        private void Rouse(Man man)
        {
            if (man.Roused)
                return;
            man.Roused = true;
            _rouse(man.Character);
        }

        private void Lead(Man man, float elapsed)
        {
            Vector3 spot = man.Place.Spot, view = man.Place.View;
            bool alarmed = Minds(man), hunting = alarmed && man.Hunts, guarding = alarmed && !hunting;
            man.Character.idleWalkSpeed = alarmed ? RunSpeed : WalkSpeed;
            if (hunting)
            {
                Rouse(man);
                if (man.Muster != Vector3.zero && _musterFor <= 0f)
                    Release(man);
                bool holds = man.Gate != Vector3.zero, waits = holds || man.Muster != Vector3.zero;
                Vector3 threat = ThreatTo(man), around = holds ? man.Gate : waits ? man.Muster : threat;
                if (man.SearchSpot == Vector3.zero || (!waits && (RaidWorldUtil.FlatDistance(man.SearchSpot, threat) > SearchReach * 1.5f
                    || RaidWorldUtil.FlatDistance(man.Character.transform.position, man.SearchSpot) <= AtPost)))
                {
                    man.SearchSpot = Around(around, holds ? GateSpread : waits ? MusterReach : SearchReach);
                    man.Settled = false;
                }

                spot = man.SearchSpot;
                view = threat - spot;
            }
            else if (guarding)
            {
                if (man.Guards != 0 && _loud)
                    GuardChief(man, ref spot);
                view = _alarmAt - spot;
            }

            if (man.Sits && (alarmed || man.TimeLeft <= 0f || !man.Place.Seat.InPlace))
                StandUp(man, true);
            bool there = man.Sits || RaidWorldUtil.FlatDistance(man.Character.transform.position, spot) <= AtPost;
            man.WalkingFor = there ? 0f : man.WalkingFor + elapsed;
            if (!alarmed && there)
            {
                man.TimeLeft -= elapsed;
                if (man.Place.IsBed && man.TimeLeft > 0f)
                {
                    LieDown(man);
                    return;
                }

                if (man.TimeLeft > 0f && man.Place.Seat != null && man.Place.Seat.InPlace)
                {
                    SitDown(man);
                    return;
                }
            }

            if (man.WalkingFor > MaxWalkSeconds || (!alarmed && man.TimeLeft <= 0f))
            {
                man.WalkingFor = 0f;
                man.Settled = false;
                man.SearchSpot = Vector3.zero;
                if (!alarmed)
                    MoveOn(man);
                return;
            }

            PatrolWalker.StandAt(man.Character, man.Waypoint, spot, view, ref man.Settled);
        }

        private Vector3 Around(Vector3 center, float reach)
        {
            for (int i = 0; i < 12; i++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f), away = RaidWorldUtil.Range(_rng, 0f, reach);
                Vector3 spot = center + new Vector3(Mathf.Cos(angle) * away, 0f, Mathf.Sin(angle) * away);
                if (Core.isPointWalkable(spot))
                    return spot;
            }

            return center;
        }

        /// <summary>The world grid has stopped him, but he goes to bed all the same.</summary>
        private void GoUnseen(Man man, float elapsed)
        {
            man.TimeLeft -= elapsed;
            if (man.TimeLeft > 0f)
                return;
            Place before = man.Place;
            MoveOn(man);
            if (man.Place == before)
                return;
            Vector3 spot = man.Place.Spot;
            _rouse(man.Character);
            man.Character.transform.position = new Vector3(spot.x, man.Character.transform.position.y, spot.z);
            if (man.Place.IsBed)
                LieDown(man);
            _rest(man.Character);
        }

        /// <summary>The free bed next to where he works, or null.</summary>
        private Place NearestBed(Vector3 from)
        {
            Place bed = _places.Where(p => !p.Taken && p.IsBed).OrderBy(p => RaidWorldUtil.FlatDistance(p.Spot, from)).FirstOrDefault();
            if (bed != null)
                bed.Taken = true;
            return bed;
        }

        /// <summary>To something else, unless every other place is taken.</summary>
        private void MoveOn(Man man)
        {
            // He gets up from the seat of the old place.
            StandUp(man, true);
            Place next;
            if (_night && !man.IsGuard)
            {
                bool tired = man.IsWounded || man.IsChief || _rng.NextDouble() < NightBedChance;
                if (tired && man.Place.IsBed)
                    next = null;
                else if (tired)
                    next = NearestBed(man.Place.Spot);
                else
                    next = (_rng.NextDouble() < FireChance ? Claim(CompoundPost.Fire, false, false, man.Place.Spot) : null) ?? Claim(null, false, false, man.Place.Spot);
            }
            else if (Gathers && !man.IsGuard && !man.IsWounded && man.Place.Post.Kind != _gathering && (next = Claim(_gathering, false, false, man.Place.Spot)) != null)
            {
                // Everybody leaves at about the same time.
                Leave(man.Place);
                man.Place = next;
                man.TimeLeft = GatherSeconds * RaidWorldUtil.Range(_rng, 0.8f, 1.2f);
                return;
            }
            else if (man.IsChief)
                next = Claim(man.Place.Post.Kind != CompoundPost.Chief ? CompoundPost.Chief : _rng.Next(2) == 0 ? CompoundPost.Radio : null, true, false, man.Place.Spot);
            else if (man.IsGuard)
                // With a man at every gate he stays where he is.
                next = _places.Exists(p => !p.Taken && p.Post.Kind == CompoundPost.Gate) ? Claim(CompoundPost.Gate, false, false) : null;
            else
                next = Claim(null, false, !man.Place.IsBed && (man.IsWounded || _rng.NextDouble() < BedChance), man.Place.Spot);
            if (next != null)
            {
                Leave(man.Place);
                man.Place = next;
            }

            man.TimeLeft = Stay(man.Place, man.IsGuard);
        }

        /// <summary>In a hurry he runs into everything, like anybody else.</summary>
        private void TreadCarefully(Man man, bool careful)
        {
            if (man.Careful == careful)
                return;
            man.Careful = careful;
            Collider body = man.Character.GetComponent<Collider>();
            if (body == null)
                return;
            foreach (Collider piece in _loose)
            {
                if (piece != null)
                    Physics.IgnoreCollision(body, piece, careful);
            }
        }

        // ---- seats ----

        /// <summary>He is on it, and turned to the table. From above nobody looks different when he sits.</summary>
        private static void SitDown(Man man)
        {
            Character character = man.Character;
            FactionCompound.Seat seat = man.Place.Seat;
            Vector3 view = seat.View == Vector3.zero ? man.Place.View : seat.View;
            float yaw = Mathf.Atan2(view.x, view.z) * Mathf.Rad2Deg;
            if (!man.Sits)
            {
                man.Sits = true;
                man.Settled = true;
                SetSolid(character, false);
                man.Waypoint.transform.position = seat.At;
                man.Waypoint.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                character.transform.position = new Vector3(seat.At.x, character.transform.position.y, seat.At.z);
            }

            // He never walked up to the seat itself, so the game does not know that he has arrived.
            if (character.behaviour == Character.Behaviour.walking)
                character.setBehaviour(Character.Behaviour.idle);
            character.transform.rotation = Quaternion.Euler(90f, yaw, 0f);
            if (character.AIpath != null)
            {
                character.AIpath.hasCustomRotation = true;
                character.AIpath.customRotation = Quaternion.Euler(90f, yaw, 0f);
            }
        }

        private void StandUp(Man man, bool aside)
        {
            if (!man.Sits)
                return;
            man.Sits = false;
            man.Settled = false;
            if (man.Character == null)
                return;
            Vector3 spot = man.Place.Spot;
            if (aside)
                man.Character.transform.position = new Vector3(spot.x, man.Character.transform.position.y, spot.z);
            SetSolid(man.Character, true);
            StepSoftly(man);
        }

        /// <summary>With a body again he is a stranger to the furniture around him.</summary>
        private void StepSoftly(Man man)
        {
            man.Careful = false;
            TreadCarefully(man, !Minds(man) && man.Character.target == null);
        }

        private static void SetSolid(Character character, bool solid)
        {
            Collider body = character.GetComponent<Collider>();
            if (body != null)
                body.isTrigger = !solid;
            Rigidbody rigid = character.GetComponent<Rigidbody>();
            if (rigid != null)
                rigid.isKinematic = !solid;
        }

        // ---- beds ----

        private static void LieDown(Man man)
        {
            Character character = man.Character;
            man.Asleep = true;
            man.WakesIn = -1f;
            man.Disturbed = 0f;
            man.Settled = false;
            character.blind = true;
        }

        private void Sleep(Man man, float elapsed, float playerAway)
        {
            Character character = man.Character;
            Show(man);
            man.TimeLeft -= elapsed;
            if (man.WakesIn >= 0f)
                man.WakesIn = Mathf.Max(0f, man.WakesIn - elapsed);
            else if (playerAway < SleeperHears)
                man.Disturbed += elapsed * (global::Player.Instance.running ? 4f : 1f);
            else
                man.Disturbed = Mathf.Max(0f, man.Disturbed - elapsed * 0.5f);
            if (_night && man.TimeLeft <= 0f && (man.IsChief || _rng.NextDouble() < NightBedChance))
                man.TimeLeft = Stay(man.Place, false);
            if (man.WakesIn == 0f || man.TimeLeft <= 0f || man.Disturbed >= SleeperPatience || man.Identity.HitByPlayer || character.gettingHit || character.target != null
                || character.behaviour == Character.Behaviour.listening)
                GetUp(man);
        }

        /// <summary>The last picture of a man's death is the only one of him on his back.</summary>
        private static void Show(Man man)
        {
            Character character = man.Character;
            Collider body = character.GetComponent<Collider>();
            if (body != null)
                body.isTrigger = true;
            Rigidbody rigid = character.GetComponent<Rigidbody>();
            if (rigid != null)
                rigid.isKinematic = true;
            Quaternion lying = Quaternion.Euler(90f, man.Place.Post.Yaw + 90f, 0f);
            Vector3 middle = man.Place.Spot + man.Place.View * BedFoot;
            character.transform.rotation = lying;
            character.transform.position = new Vector3(middle.x, character.transform.position.y, middle.z) - lying * Vector3.right * PillowOffset;
            character.playingCustomAni = true;
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator != null ? animator.GetClipByName(LyingClip) : null;
            if (clip == null || clip.Empty)
                return;
            int last = clip.frames.Length - 1;
            if (animator.CurrentClip == clip && animator.Paused && animator.CurrentFrame == last)
                return;
            animator.Play(clip);
            animator.SetFrame(last, false);
            animator.Pause();
        }

        private void GetUp(Man man)
        {
            Character character = man.Character;
            man.Asleep = false;
            man.Settled = false;
            man.CalmFor = CalmSeconds;
            man.TimeLeft = 0f;
            character.blind = man.WasBlind;
            character.playingCustomAni = false;
            Vector3 spot = man.Place.Spot;
            character.transform.position = new Vector3(spot.x, character.transform.position.y, spot.z);
            Collider body = character.GetComponent<Collider>();
            if (body != null)
                body.isTrigger = false;
            Rigidbody rigid = character.GetComponent<Rigidbody>();
            if (rigid != null)
                rigid.isKinematic = false;
            StepSoftly(man);
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            if (animator != null)
            {
                animator.Resume();
                animator.Play("Idle");
            }
        }

        private static void Dismiss(Man man)
        {
            man.Place.Taken = false;
            if (man.Waypoint != null)
                UnityEngine.Object.Destroy(man.Waypoint.gameObject);
            man.Waypoint = null;
        }

        internal void ClearWound(Character character)
        {
            Man man = _men.Find(one => one.Character == character);
            if (man != null)
                man.IsWounded = false;
        }

        internal void Release()
        {
            foreach (Man man in _men)
                Dismiss(man);
            _men.Clear();
        }
    }
}
