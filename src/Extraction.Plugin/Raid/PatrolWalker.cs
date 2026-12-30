using System;
using System.Collections.Generic;
using System.Text;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using CullableObject = global::CullableObject;
    using Inventory = global::Inventory;
    using Waypoint = global::Waypoint;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Walks human patrols from landmark to landmark. Near the player the game's own AI does the walking: each man
    /// follows a waypoint that is moved along the route. Darkwood puts everyone else to sleep, so sleeping men are
    /// set down along the same route instead. It consists of real paths, so nobody ends up inside a wall.
    /// </summary>
    internal sealed partial class PatrolWalker
    {
        private const string WaypointPrefab = "Waypoints/Waypoint";
        private const float TickSeconds = 0.25f;
        /// <summary>Sleeping men move less often: each step looks up the world grid.</summary>
        private const float SleepTickSeconds = 1f;
        private const float WalkSpeed = 2.5f;
        /// <summary>World units per second of one unit of walking speed.</summary>
        private const float UnitsPerSpeed = 50f;
        /// <summary>As on the compass strip.</summary>
        private const float UnitsPerMeter = 20f;
        private const float MinRestSeconds = 12f;
        private const float MaxRestSeconds = 30f;
        private const float FileSpacing = 80f;
        private const float LookAhead = 400f;
        private const float RefreshDistance = 200f;
        private const float WaitRadius = 150f;
        private const float RestScatter = 90f;
        private const float WalkScatter = 20f;
        private const float ArrivalRadius = 90f;
        private const float MaxOffRoute = 250f;
        private const float SearchBack = 300f;
        private const float SearchAhead = 700f;
        /// <summary>A shorter nap is only the edge of the awake area; moving him then would tear him out of a fight.</summary>
        private const float DeepSleepSeconds = 4f;
        private const float StragglerDistance = 500f;
        private const float MaxWaitSeconds = 10f;
        private const float StuckSeconds = 15f;
        private const float StuckDistance = 60f;
        /// <summary>How long a group stays put after a fight before it moves on.</summary>
        private const float CalmSeconds = 8f;
        /// <summary>Nobody is set down where the player could see him appear, whatever the screen and the zoom.</summary>
        private const float MinAppearDistance = 1000f;
        private const float AppearMargin = 150f;

        // Scavengers empty the containers around each stop.
        private const float MinScavengerRestSeconds = 25f;
        private const float MaxScavengerRestSeconds = 50f;
        private const float MinSearchSeconds = 14f;
        private const float MaxSearchSeconds = 22f;
        /// <summary>From a stop to a container that belongs to it.</summary>
        internal const float SearchRadius = 450f;
        private const float SearchReach = 45f;
        private const float MaxApproachSeconds = 20f;
        private const int MaxStacksPerMan = 8;
        private const float DrawerSoundDistance = 700f;

        // Haulers walk between a stash and an exit.
        private const float MinHaulRestSeconds = 20f;
        private const float MaxHaulRestSeconds = 30f;
        private const float LoadedWalkSpeed = 2f;
        private const float HaulReach = 250f;
        private const float GripReach = 25f;
        /// <summary>This close to the stop he sets the barrow down.</summary>
        private const float ParkReach = 60f;
        private const float MaxFetchSeconds = 20f;

        /// <summary>At a stop, a man who walks without getting anywhere gives up after this long.</summary>
        private const float MaxPushSeconds = 1.5f;
        /// <summary>From this far off they go after their prey, and this close they attack.</summary>
        private const float HuntReach = 900f;
        private const float StrikeReach = 380f;
        private const float MaxChaseSeconds = 45f;
        private const float FarHuntSeconds = 10f;
        /// <summary>Prey rarely dies on the route itself.</summary>
        private const float HuntSearchRadius = 900f;
        private const float StandReach = 45f;
        private const float SidestepSeconds = 1.5f;
        private const float SidestepDistance = 120f;
        private const float MinStep = 4f;

        private sealed class Member
        {
            public Character Character;
            public Waypoint Waypoint;
            public float Offset;
            public float AsleepFor;
            public bool Settled;
            public SearchTarget Target;
            public Vector3 LastPosition;
            /// <summary>How long he has been walking on the spot, against furniture or one of the others.</summary>
            public float PushingFor;
            /// <summary>Left of a step around something in his way.</summary>
            public float SidestepFor;
            public bool SidestepLeft;
        }

        /// <summary>A container and the walkable places around it.</summary>
        internal sealed class SearchTarget
        {
            public Inventory Container;
            public List<Vector3> Spots;
            /// <summary>This close to the container itself will do as well. For one that is not on the walking map.</summary>
            public float Reach;
            internal Vector3 Spot;
            internal bool Taken;
            /// <summary>The spot was chosen with the walls in place.</summary>
            internal bool SpotIsOpen;
            internal float SearchLeft;
            internal float ApproachLeft;
        }

        private sealed class Group
        {
            public string Label;
            public PatrolMarch March;
            public readonly List<Member> Members = new List<Member>();
            /// <summary>Placed next to an enemy group. It roams its post as before until that fight is over.</summary>
            public bool AwaitsClash;
            /// <summary>Its way leads to that enemy group, and it sets out once the player is near enough to see it.</summary>
            public bool Attacks;
            public bool Fought;
            public float CalmFor;
            public float WaitedFor;
            public float StuckFor;
            public float StuckMark;
            public string State = string.Empty;
            /// <summary>Still to be emptied. Null for a plain patrol.</summary>
            public List<SearchTarget> Targets;
            /// <summary>Null for anyone but haulers. Their first man carries.</summary>
            public HaulJob Haul;
            /// <summary>They mind their own business: no gunfire, no radio cache.</summary>
            public bool Outsiders;
            public float WalkSpeed = PatrolWalker.WalkSpeed;
            public HaulBarrow Barrow;
            /// <summary>Null for anyone but hunters.</summary>
            public HuntJob Hunt;
            /// <summary>How long the first man has been on his way back to the parked barrow.</summary>
            public float FetchingFor;
            /// <summary>Null while they follow their usual route.</summary>
            public Errand Errand;
            public bool Engaged;
            public float GunfireCooldown;
            public int LeaveTries;
            /// <summary>A way for them is being looked for.</summary>
            public bool Planning;
        }

        internal sealed class HaulJob
        {
            public HaulShift Shift;
            public Vector3 Stash;
            public Vector3 Exit;
            public Func<List<SerializedItem>> PackLoad;
            public Func<bool> IsStashRaided;
        }

        internal sealed class Prey
        {
            public Character Character;
            public int Pack;
            internal float ChasedFor;
        }

        internal sealed class HuntJob
        {
            public readonly List<Prey> Prey = new List<Prey>();
            /// <summary>Where they set out from and return to.</summary>
            public RaidCamp Camp;
            /// <summary>What a dead animal left behind, by its spawn id.</summary>
            public Func<string, Inventory> FindPouch;
            internal Prey Mark;
            internal float FarHuntFor;
        }

        private readonly List<Group> _groups = new List<Group>();
        /// <summary>Killed far from the player. They fall as soon as they would wake up.</summary>
        private readonly List<Fallen> _fallen = new List<Fallen>();
        private readonly IDiagnosticsService _diagnostics;
        private float _timer;
        private float _sleepTimer;
        private System.Random _rng = new System.Random();
        /// <summary>Barrows without a crew stay where they are until the raid ends.</summary>
        private readonly List<HaulBarrow> _leftBarrows = new List<HaulBarrow>();

        public PatrolWalker(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public int Count
        {
            get { return _groups.Count; }
        }

        public void Add(string label, List<Character> characters, PatrolRoute route, bool awaitsClash, System.Random rng, List<SearchTarget> targets = null,
            HaulJob haul = null, HuntJob hunt = null, bool outsiders = false, bool attacks = false)
        {
            bool scavenges = targets != null && targets.Count > 0;
            float minRest = haul != null ? MinHaulRestSeconds : scavenges ? MinScavengerRestSeconds : MinRestSeconds;
            float maxRest = haul != null ? MaxHaulRestSeconds : scavenges ? MaxScavengerRestSeconds : MaxRestSeconds;
            _rng = rng;
            Group group = new Group
            {
                Label = label,
                AwaitsClash = awaitsClash,
                Attacks = attacks,
                Targets = scavenges ? targets : hunt != null ? new List<SearchTarget>() : null,
                Hunt = hunt,
                March = new PatrolMarch(route, rng, minRest, maxRest),
                Haul = haul,
                Outsiders = outsiders
            };
            foreach (Character character in characters)
            {
                if (character == null)
                    continue;
                Member member = new Member { Character = character, Offset = group.Members.Count * FileSpacing };
                group.Members.Add(member);
                if (!awaitsClash)
                    TakeOver(group, member);
            }

            if (group.Members.Count == 0)
                return;
            _groups.Add(group);
            if (haul != null && haul.Shift.Loaded)
                TakeLoad(group);
        }

        public void Tick(float deltaTime)
        {
            TickPlanning();
            _timer += deltaTime;
            _sleepTimer += deltaTime;
            if ((_groups.Count == 0 && _fallen.Count == 0) || _timer < TickSeconds)
                return;
            float elapsed = _timer;
            _timer = 0f;
            bool moveSleepers = _sleepTimer >= SleepTickSeconds;
            if (moveSleepers)
                _sleepTimer = 0f;

            TickFallen();
            TickReactions(elapsed);
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (!TickGroup(_groups[i], elapsed, moveSleepers, player))
                        Remove(i);
                }
                catch (Exception ex)
                {
                    // They stay where they are, like patrols without a route.
                    _diagnostics?.LogError("Patrols: " + _groups[i].Label + " stopped walking: " + ex);
                    Remove(i);
                }
            }
        }

        public void Cleanup()
        {
            for (int i = _groups.Count - 1; i >= 0; i--)
                Remove(i);
            foreach (HaulBarrow barrow in _leftBarrows)
            {
                if (barrow != null)
                    UnityEngine.Object.Destroy(barrow.gameObject);
            }

            _leftBarrows.Clear();
            _fallen.Clear();
            ResetReactions();
            _timer = 0f;
            _sleepTimer = 0f;
        }

        /// <summary>For the F9 overlay.</summary>
        public void Describe(StringBuilder text)
        {
            Vector3 player;
            if (_groups.Count == 0 || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            foreach (Group group in _groups)
            {
                if (group.Members.Count == 0)
                    continue;
                Vector3 at = LeaderPosition(group);
                int compass = Mathf.RoundToInt(RaidWorldUtil.Bearing(player, at) / 45f) % 8;
                text.Append(group.Hunt != null ? "Hunters " : group.Outsiders ? "Outsiders " : group.Haul != null ? "Haulers " : group.Targets != null ? "Scavengers " : "Patrol ").Append(group.Label).Append(" x").Append(group.Members.Count).Append("   ").Append(group.State);
                if (group.Hunt != null)
                    text.Append("   CARRIED ").Append(CountCarried(group)).Append("   PREY LEFT ").Append(group.Hunt.Prey.Count);
                else if (group.Targets != null)
                    text.Append("   CARRIED ").Append(CountCarried(group)).Append("   CONTAINERS LEFT ").Append(group.Targets.Count);
                if (group.Haul != null)
                    text.Append("   CARRIED ").Append(CountCarried(group)).Append("   LOADS LEFT ").Append(group.Haul.Shift.LoadsLeft);
                text
                    .Append("   ").Append(Mathf.RoundToInt(RaidWorldUtil.FlatDistance(player, at) / UnitsPerMeter)).Append('m')
                    .Append(' ').AppendLine(EncounterDirector.CompassNames[compass]);
            }
        }

        private static Vector3 LeaderPosition(Group group)
        {
            Character leader = group.Members[0].Character;
            return leader != null ? leader.transform.position : PointAt(group, group.March.Progress);
        }

        private void Remove(int index)
        {
            foreach (Member member in _groups[index].Members)
                Dismiss(member);
            AbandonBarrow(_groups[index]);
            _groups.RemoveAt(index);
        }

        private static int CountCarried(Group group)
        {
            int count = 0;
            foreach (Member member in group.Members)
            {
                RaidEncounterIdentity identity = member.Character != null ? member.Character.GetComponent<RaidEncounterIdentity>() : null;
                if (identity != null)
                    count += identity.Carried.Count;
            }

            return count;
        }

        /// <summary>He goes his own way from now on. The others carry on without him.</summary>
        internal void Release(Character character)
        {
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                Member member = _groups[i].Members.Find(one => one.Character == character);
                if (member == null)
                    continue;
                Dismiss(member);
                _groups[i].Members.Remove(member);
                if (_groups[i].Members.Count == 0)
                    Remove(i);
            }
        }

        private static void Dismiss(Member member)
        {
            // Someone else may finish what he was searching.
            if (member.Target != null)
                member.Target.Taken = false;
            member.Target = null;
            if (member.Waypoint != null)
                UnityEngine.Object.Destroy(member.Waypoint.gameObject);
            member.Waypoint = null;
        }

        /// <summary>False once nobody is left.</summary>
        private bool TickGroup(Group group, float elapsed, bool moveSleepers, Vector3 player)
        {
            for (int i = group.Members.Count - 1; i >= 0; i--)
            {
                Character character = group.Members[i].Character;
                if (character != null && character.alive && !character.dying)
                    continue;
                Dismiss(group.Members[i]);
                if (i == 0 && group.Haul != null)
                    LoseLoad(group);
                group.Members.RemoveAt(i);
                group.Fought = true;
            }

            if (group.Members.Count == 0)
                return false;

            Member awake = null;
            bool engaged = false;
            for (int i = 0; i < group.Members.Count; i++)
            {
                Member member = group.Members[i];
                member.Offset = i * FileSpacing;
                if (!member.Character.gameObject.activeInHierarchy)
                {
                    member.AsleepFor += elapsed;
                    member.Settled = false;
                    member.PushingFor = 0f;
                    continue;
                }

                // They walked on while he slept. He would run all the way back to an old enemy.
                if (member.AsleepFor >= DeepSleepSeconds && member.Waypoint != null)
                    Forget(member);
                member.AsleepFor = 0f;
                Vector3 position = member.Character.transform.position;
                bool pushing = member.Character.behaviour == Character.Behaviour.walking
                    && RaidWorldUtil.FlatDistance(position, member.LastPosition) < MinStep;
                member.PushingFor = pushing ? member.PushingFor + elapsed : 0f;
                if (member.SidestepFor > 0f)
                {
                    member.SidestepFor -= elapsed;
                    if (member.SidestepFor <= 0f)
                        member.Settled = false;
                }

                member.LastPosition = position;
                if (awake == null)
                    awake = member;
                engaged |= IsEngaged(member.Character);
            }

            group.Engaged = engaged;
            if (engaged)
            {
                ParkBarrow(group);
                group.Fought = true;
                group.CalmFor = 0f;
                group.StuckFor = 0f;
                group.State = "FIGHTING";
                return true;
            }

            group.CalmFor += elapsed;
            if (group.AwaitsClash)
            {
                group.State = "AT POST";
                if (!(group.Attacks && !group.Fought && awake != null) && (!group.Fought || group.CalmFor < CalmSeconds))
                    return true;
                group.AwaitsClash = false;
                foreach (Member member in group.Members)
                    TakeOver(group, member);
            }

            PatrolMarch march = group.March;
            bool rested = march.IsResting;
            // On an errand, the time after a fight does not count, or they would leave as soon as they have won.
            if (group.Errand == null || group.CalmFor >= CalmSeconds)
                march.Rest(elapsed);
            if (rested && !march.IsResting)
            {
                Unsettle(group);
                PackCleared(group);
            }

            bool fetching = group.CalmFor >= CalmSeconds && TickBarrow(group, elapsed);
            string errand = group.CalmFor >= CalmSeconds ? TickErrand(group, awake, elapsed, player) : null;
            if (group.Members.Count == 0)
                return false;
            // It may have ended or cost them a man just now.
            march = group.March;
            awake = group.Members.Find(member => member.Character.gameObject.activeInHierarchy);
            bool usual = group.CalmFor >= CalmSeconds && group.Errand == null;
            string hauling = usual ? TickHaul(group, elapsed) : null;
            string hunting = usual ? TickHunt(group, awake, elapsed) : null;
            bool searching = group.CalmFor >= CalmSeconds && TickSearch(group, awake, elapsed, player);
            if (awake == null)
            {
                group.StuckFor = 0f;
                if (!march.IsResting)
                    march.AdvanceTo(march.Progress + group.WalkSpeed * UnitsPerSpeed * elapsed);
            }
            else if (fetching)
            {
                group.StuckFor = 0f;
            }
            else if (!march.IsResting && group.CalmFor >= CalmSeconds)
            {
                Follow(group, awake, elapsed);
            }

            group.State = errand ?? hauling ?? hunting ?? (fetching ? "FETCHING BARROW" : searching ? "SEARCHING" : march.IsResting ? "RESTING" : awake != null ? "WALKING" : "WALKING (FAR)");
            if (moveSleepers)
            {
                foreach (Member member in group.Members)
                {
                    if (member.AsleepFor >= DeepSleepSeconds)
                        SetDown(group, member, player);
                }
            }

            // Those who are awake wait for each other and catch their breath after a fight.
            if (group.CalmFor >= CalmSeconds)
            {
                foreach (Member member in group.Members)
                {
                    if (member.Character.gameObject.activeInHierarchy)
                        Lead(group, member);
                }
            }

            return true;
        }

        /// <summary>What they are doing at the stash or the exit; null when they are just walking or resting.</summary>
        private string TickHaul(Group group, float elapsed)
        {
            HaulJob haul = group.Haul;
            if (haul == null)
                return null;
            Vector3 stop = PointAt(group, group.March.Progress);
            Vector3 carrier = group.Members[0].Character.transform.position;
            bool atStash = RaidWorldUtil.FlatDistance(stop, haul.Stash) < RaidWorldUtil.FlatDistance(stop, haul.Exit);
            // He wheels the barrow all the way up before they start.
            bool inPlace = RaidWorldUtil.FlatDistance(carrier, stop) <= HaulReach
                && (group.Barrow == null || group.Barrow.IsParked || !group.Members[0].Character.gameObject.activeInHierarchy);
            switch (haul.Shift.Tick(group.March.IsResting, atStash, inPlace, haul.IsStashRaided(), elapsed))
            {
                case HaulStep.Working:
                    group.March.StayAtLeast(3f);
                    return atStash ? "LOADING" : "UNLOADING";
                case HaulStep.PickedUp:
                    TakeLoad(group);
                    break;
                case HaulStep.DroppedOff:
                    RaidEncounterIdentity identity = group.Members[0].Character.GetComponent<RaidEncounterIdentity>();
                    if (identity != null)
                        identity.Carried.Clear();
                    if (group.Barrow != null)
                        group.Barrow.ShowLoad(false);
                    SetSpeed(group, WalkSpeed);
                    _diagnostics?.LogInfo("Haulers: " + group.Label + " delivered a load, " + haul.Shift.LoadsLeft + " left.");
                    break;
            }

            return null;
        }

        private void TakeLoad(Group group)
        {
            Member carrier = group.Members[0];
            RaidEncounterIdentity identity = carrier.Character.GetComponent<RaidEncounterIdentity>();
            if (identity == null)
                return;
            List<SerializedItem> load = group.Haul.PackLoad();
            identity.Carried.AddRange(load);
            if (group.Barrow == null)
                group.Barrow = HaulBarrow.Create(carrier.Character);
            if (group.Barrow != null)
                group.Barrow.ShowLoad(true);
            SetSpeed(group, LoadedWalkSpeed);
            _diagnostics?.LogInfo("Haulers: " + group.Label + " picked up " + load.Count + " stacks, " + group.Haul.Shift.LoadsLeft + " loads left.");
        }

        /// <summary>The next man takes over the empty barrow.</summary>
        private static void LoseLoad(Group group)
        {
            ParkBarrow(group);
            if (group.Barrow != null)
                group.Barrow.ShowLoad(false);
            group.Haul.Shift.LoseLoad();
            SetSpeed(group, WalkSpeed);
        }

        private static void SetSpeed(Group group, float speed)
        {
            group.WalkSpeed = speed;
            foreach (Member member in group.Members)
            {
                if (member.Character != null)
                    member.Character.idleWalkSpeed = speed;
            }
        }

        /// <summary>Parks the barrow at a stop and takes it up again. True while the first man is on his way back to it.</summary>
        private bool TickBarrow(Group group, float elapsed)
        {
            if (group.Barrow == null)
                return false;
            Member carrier = group.Members[0];
            if (!carrier.Character.gameObject.activeInHierarchy)
            {
                if (group.Barrow.IsParked)
                    group.Barrow.Take(carrier.Character);
                return false;
            }

            if (group.March.IsResting)
            {
                float distance = RaidWorldUtil.FlatDistance(carrier.Character.transform.position, PointAt(group, group.March.Progress));
                if (distance <= ParkReach || (distance <= HaulReach && carrier.Character.behaviour == Character.Behaviour.idle))
                    ParkBarrow(group);
                return false;
            }

            if (!group.Barrow.IsParked)
                return false;
            group.FetchingFor += elapsed;
            if (RaidWorldUtil.FlatDistance(carrier.Character.transform.position, group.Barrow.GripPosition) <= GripReach)
            {
                group.Barrow.Take(carrier.Character);
                carrier.Settled = false;
                return false;
            }

            if (group.FetchingFor < MaxFetchSeconds)
                return true;
            // Out of reach. He goes on with what he has on him, and there is a new one at the stash.
            AbandonBarrow(group);
            carrier.Settled = false;
            return false;
        }

        private static void ParkBarrow(Group group)
        {
            if (group.Barrow == null || group.Barrow.IsParked)
                return;
            group.Barrow.Park();
            group.FetchingFor = 0f;
            foreach (Member member in group.Members)
                member.Settled = false;
        }

        private void AbandonBarrow(Group group)
        {
            if (group.Barrow == null)
                return;
            if (!group.Barrow.IsParked)
                group.Barrow.Park();
            _leftBarrows.Add(group.Barrow);
            group.Barrow = null;
        }

        private static void LeadToBarrow(Group group, Member member)
        {
            Character character = member.Character;
            if (member.Settled && character.behaviour != Character.Behaviour.idle)
                return;
            Vector3 grip = group.Barrow.GripPosition;
            Transform waypoint = member.Waypoint.transform;
            waypoint.position = new Vector3(grip.x, character.transform.position.y, grip.z);
            waypoint.rotation = Quaternion.Euler(0f, group.Barrow.Yaw, 0f);
            member.Waypoint.size = 0f;
            member.Waypoint.alignToMyPosAndRot = true;
            member.Settled = true;
            character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
        }

        /// <summary>Shares out the containers around the stop. True while someone is searching; the group stays that long.</summary>
        private bool TickSearch(Group group, Member leader, float elapsed, Vector3 player)
        {
            List<SearchTarget> targets = group.Errand != null ? group.Errand.Targets : group.Targets;
            if (targets == null || !group.March.IsResting)
                return false;
            bool anyoneAwake = leader != null;
            Vector3 stop = SearchCenter(group, leader);
            bool searching = false;
            float radius = group.Hunt != null && group.Errand == null ? HuntSearchRadius : SearchRadius;
            foreach (Member member in group.Members)
            {
                bool awake = member.Character.gameObject.activeInHierarchy;
                RaidEncounterIdentity identity = member.Character.GetComponent<RaidEncounterIdentity>();
                if (identity == null)
                    continue;
                // While some of them are awake, only those search: the others are still on their way.
                // A sleeping man who could not be set down at the stop is not there either.
                if (!awake && (anyoneAwake || RaidWorldUtil.FlatDistance(member.Character.transform.position, stop) > radius))
                {
                    Release(member);
                    continue;
                }

                if (member.Target == null && identity.Carried.Count < CarryLimit(identity))
                    Claim(targets, member, stop, radius, awake);
                if (member.Target == null)
                    continue;
                searching = true;
                // Claimed while asleep, and now the player is close enough to see him walk up to it.
                if (awake && !member.Target.SpotIsOpen)
                {
                    member.Settled = false;
                    if (!ChooseOpenSpot(member.Target, stop))
                    {
                        targets.Remove(member.Target);
                        Release(member);
                        continue;
                    }
                }

                if (!Search(member, awake, elapsed))
                    continue;

                SearchTarget target = member.Target;
                targets.Remove(target);
                Release(member);
                if (target.SearchLeft > 0f || !IsStillThere(target))
                    continue;
                int taken = LootService.TakeItems(target.Container, identity.Carried, CarryLimit(identity) - identity.Carried.Count);
                _diagnostics?.LogInfo("Scavengers: " + group.Label + " took " + taken + " stacks from '" + target.Container.name + "' at " + target.Container.transform.position
                    + (awake ? "." : " (far)."));
                if (taken > 0 && group.Errand != null)
                    group.Errand.Site.OnTaken(group.Label);
                if (awake && RaidWorldUtil.FlatDistance(target.Spot, player) < DrawerSoundDistance)
                    AudioController.Play("open_drawer", target.Container.transform);
            }

            if (searching)
                group.March.StayAtLeast(3f);
            return searching;
        }

        /// <summary>
        /// They leave a place. What stood empty there was emptied by them, so some of it is in their bags, on top of
        /// what they have been seen to take.
        /// </summary>
        private void PackCleared(Group group)
        {
            LootService loot = PluginServices.LootService as LootService;
            if (loot == null || group.Haul != null || group.Errand != null || BagWithRoom(group) == null)
                return;
            int places;
            List<SerializedItem> found = loot.TakeCleared(PointAt(group, group.March.Progress), SearchRadius, out places);
            int stacks = PackInto(group, found);
            if (places > 0)
                _diagnostics?.LogInfo("Scavengers: " + group.Label + " left a place with " + places + " emptied containers, " + stacks + "/" + found.Count + " stacks in their bags.");
        }

        private static int PackInto(Group group, List<SerializedItem> items)
        {
            int stacks = 0;
            foreach (SerializedItem item in items)
            {
                RaidEncounterIdentity bag = BagWithRoom(group);
                if (bag == null)
                    break;
                bag.Carried.Add(item);
                stacks++;
            }

            return stacks;
        }

        /// <summary>The man with the least on him. Null when all are full, and for animals.</summary>
        private static RaidEncounterIdentity BagWithRoom(Group group)
        {
            RaidEncounterIdentity bag = null;
            foreach (Member member in group.Members)
            {
                RaidEncounterIdentity one = member.Character != null ? member.Character.GetComponent<RaidEncounterIdentity>() : null;
                if (one != null && one.CategoryTag == RaidEncounterIdentity.ScavCategory && one.Carried.Count < CarryLimit(one)
                    && (bag == null || one.Carried.Count < bag.Carried.Count))
                    bag = one;
            }

            return bag;
        }

        /// <summary>True when he is done with it, whether he got anything or gave up.</summary>
        private static bool Search(Member member, bool awake, float elapsed)
        {
            SearchTarget target = member.Target;
            if (!IsStillThere(target))
                return true;
            if (awake && !IsAtTarget(member))
            {
                target.ApproachLeft -= elapsed;
                return target.ApproachLeft <= 0f;
            }

            target.SearchLeft -= elapsed;
            return target.SearchLeft <= 0f;
        }

        private static bool IsAtTarget(Member member)
        {
            Vector3 here = member.Character.transform.position;
            return RaidWorldUtil.FlatDistance(here, member.Target.Spot) <= SearchReach
                || RaidWorldUtil.FlatDistance(here, member.Target.Container.transform.position) <= member.Target.Reach;
        }

        /// <summary>False once the player has been at it.</summary>
        private static bool IsStillThere(SearchTarget target)
        {
            if (target.Container == null || target.Container.open)
                return false;
            global::Item item = target.Container.GetComponent<global::Item>();
            return item == null || !item.searched;
        }

        private void Claim(List<SearchTarget> targets, Member member, Vector3 stop, float radius, bool awake)
        {
            for (int i = targets.Count - 1; i >= 0; i--)
            {
                SearchTarget target = targets[i];
                if (target.Taken)
                    continue;
                if (!IsStillThere(target))
                {
                    targets.RemoveAt(i);
                    continue;
                }

                if (RaidWorldUtil.FlatDistance(target.Container.transform.position, stop) > radius + SearchReach * 2f)
                    continue;
                // The walls of a building only exist while it is awake.
                target.Spot = target.Spots[0];
                target.SpotIsOpen = false;
                if (awake && !ChooseOpenSpot(target, stop))
                {
                    targets.RemoveAt(i);
                    continue;
                }

                target.Taken = true;
                target.SearchLeft = RaidWorldUtil.Range(_rng, MinSearchSeconds, MaxSearchSeconds);
                target.ApproachLeft = MaxApproachSeconds;
                member.Target = target;
                member.Settled = false;
                return;
            }
        }

        /// <summary>The place nearest to the stop that is on the container's own side of the wall.</summary>
        private static bool ChooseOpenSpot(SearchTarget target, Vector3 stop)
        {
            float best = float.PositiveInfinity;
            foreach (Vector3 candidate in target.Spots)
            {
                Vector3 container = target.Container.transform.position;
                float distance = RaidWorldUtil.FlatDistance(candidate, stop);
                if (distance >= best || Physics.Linecast(candidate, new Vector3(container.x, candidate.y, container.z),
                    EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore))
                    continue;
                best = distance;
                target.Spot = candidate;
                target.SpotIsOpen = true;
            }

            return target.SpotIsOpen;
        }

        private static void Release(Member member)
        {
            if (member.Target == null)
                return;
            member.Target.Taken = false;
            member.Target = null;
            member.Settled = false;
        }

        /// <summary>He is as close as he gets, so this is where he stands.</summary>
        private static void StayHere(Member member)
        {
            Vector3 here = member.Character.transform.position;
            if (member.Target != null)
            {
                // Farther away the approach runs out of time, and he leaves the container alone.
                if (!IsAtTarget(member))
                    return;
                member.PushingFor = 0f;
                member.Target.Spot = here;
                member.Settled = false;
                return;
            }

            member.PushingFor = 0f;
            member.Waypoint.transform.position = here;
            member.Waypoint.alignToMyPosAndRot = false;
            member.Waypoint.size = 0f;
            member.Settled = true;
            member.Character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
        }

        /// <summary>Up to the container, facing it.</summary>
        private static void LeadToContainer(Member member)
        {
            Character character = member.Character;
            Vector3 spot = member.Target.Spot;
            if (member.Settled && (character.behaviour != Character.Behaviour.idle
                || RaidWorldUtil.FlatDistance(character.transform.position, spot) <= SearchReach))
                return;
            Vector3 container = member.Target.Container.transform.position;
            Transform waypoint = member.Waypoint.transform;
            waypoint.position = spot;
            waypoint.rotation = Quaternion.Euler(0f, Mathf.Atan2(container.x - spot.x, container.z - spot.z) * Mathf.Rad2Deg, 0f);
            member.Waypoint.size = 0f;
            member.Waypoint.alignToMyPosAndRot = true;
            member.Settled = true;
            character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
        }

        /// <summary>Reads the progress off the first man awake.</summary>
        private void Follow(Group group, Member awake, float elapsed)
        {
            PatrolMarch march = group.March;
            Vector3 at = awake.Character.transform.position;
            float own = march.Progress - awake.Offset;
            float off;
            float reached = march.Route.Nearest(at.x, at.z, own - SearchBack, own + SearchAhead, out off) + awake.Offset;

            if (IsStrungOut(group) && group.WaitedFor < MaxWaitSeconds)
            {
                group.WaitedFor += elapsed;
            }
            else if (off <= MaxOffRoute)
            {
                if (!IsStrungOut(group))
                    group.WaitedFor = 0f;
                if (march.AdvanceTo(reached, ArrivalRadius))
                    Unsettle(group);
            }

            if (Mathf.Abs(march.Progress - group.StuckMark) >= StuckDistance || march.IsResting)
            {
                group.StuckMark = march.Progress;
                group.StuckFor = 0f;
                return;
            }

            group.StuckFor += elapsed;
            if (group.StuckFor < StuckSeconds)
                return;
            _diagnostics?.LogInfo("Patrols: " + group.Label + " is stuck at " + at + " and turns back.");
            march.TurnBack();
            group.StuckMark = march.Progress;
            group.StuckFor = 0f;
            Unsettle(group);
        }

        private static bool IsStrungOut(Group group)
        {
            foreach (Member member in group.Members)
            {
                if (member.Character.gameObject.activeInHierarchy
                    && RaidWorldUtil.FlatDistance(member.Character.transform.position, PointAt(group, group.March.Progress - member.Offset)) > StragglerDistance)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Hunters leave the route for prey they come across and strip what they killed. Null when there is nothing to do.
        /// </summary>
        private string TickHunt(Group group, Member awake, float elapsed)
        {
            HuntJob hunt = group.Hunt;
            if (hunt == null)
                return null;
            PatrolMarch march = group.March;
            Vector3 at = PointAt(group, march.Progress);
            Collect(group, SearchCenter(group, awake));

            Prey mark = null;
            float best = HuntReach;
            // What they killed comes first.
            if (awake != null && group.Targets.Count == 0)
            {
                foreach (Prey prey in hunt.Prey)
                {
                    float distance = RaidWorldUtil.FlatDistance(prey.Character.transform.position, awake.Character.transform.position);
                    if (distance >= best || prey.ChasedFor >= MaxChaseSeconds || !prey.Character.gameObject.activeInHierarchy)
                        continue;
                    best = distance;
                    mark = prey;
                }
            }

            if (mark != hunt.Mark)
                Unsettle(group);
            hunt.Mark = mark;
            if (mark != null)
            {
                mark.ChasedFor += elapsed;
                march.Halt(3f);
                return "HUNTING";
            }

            if (awake == null && march.IsResting && HuntFar(group, at, elapsed))
                return "HUNTING (FAR)";
            // Nothing left to hunt: the camp is where they stay.
            if (march.IsResting && IsAtCamp(group) && !hunt.Prey.Exists(prey => prey.ChasedFor < MaxChaseSeconds))
            {
                march.StayAtLeast(3f);
                return "AT CAMP";
            }

            return null;
        }

        /// <summary>Hunters end up far from their route, so for them it is where they are.</summary>
        private static Vector3 SearchCenter(Group group, Member awake)
        {
            return group.Hunt != null && group.Errand == null && awake != null ? awake.Character.transform.position : PointAt(group, group.March.Progress);
        }

        /// <summary>Takes the dead off the list, and puts what they left on the list of things to pick up.</summary>
        private static void Collect(Group group, Vector3 at)
        {
            List<Prey> list = group.Hunt.Prey;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Character character = list[i].Character;
                if (character != null && character.alive && !character.dying)
                    continue;
                list.RemoveAt(i);
                RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
                // The player's own kills are not theirs.
                if (identity == null || identity.LastAttackerIsPlayer)
                    continue;
                Inventory pouch = group.Hunt.FindPouch(identity.SpawnId);
                if (pouch == null || RaidWorldUtil.FlatDistance(pouch.transform.position, at) > HuntSearchRadius)
                    continue;
                List<Vector3> spots = EncounterDirector.WalkableSpotsAround(pouch.transform.position);
                if (spots.Count == 0)
                    continue;
                group.Targets.Add(new SearchTarget { Container = pouch, Spots = spots });
                group.March.Halt(3f);
            }
        }

        /// <summary>Everyone is asleep, hunters and prey: the hunt is decided by the clock.</summary>
        private bool HuntFar(Group group, Vector3 at, float elapsed)
        {
            HuntJob hunt = group.Hunt;
            Prey near = hunt.Prey.Find(prey => RaidWorldUtil.FlatDistance(prey.Character.transform.position, at) <= HuntReach);
            if (near == null || hunt.Prey.Exists(prey => prey.Pack == near.Pack && prey.Character.gameObject.activeInHierarchy))
            {
                hunt.FarHuntFor = 0f;
                return false;
            }

            group.March.StayAtLeast(3f);
            hunt.FarHuntFor += elapsed;
            if (hunt.FarHuntFor < FarHuntSeconds)
                return true;
            hunt.FarHuntFor = 0f;
            int stacks = 0;
            foreach (Prey prey in hunt.Prey.FindAll(prey => prey.Pack == near.Pack))
            {
                hunt.Prey.Remove(prey);
                stacks += KillFar(prey.Character, group);
            }

            _diagnostics?.LogInfo("Hunters: " + group.Label + " killed a pack at " + at + " (far) and took " + stacks + " stacks.");
            return true;
        }

        private void TickFallen()
        {
            for (int i = _fallen.Count - 1; i >= 0; i--)
            {
                Character character = _fallen[i].Character;
                bool dropsPouch = _fallen[i].DropsPouch;
                if (character != null && character.alive && !character.gameObject.activeInHierarchy)
                    continue;
                _fallen.RemoveAt(i);
                if (character == null || !character.alive)
                    continue;
                try
                {
                    // Nothing is left on him when the winners have searched him.
                    character.searched = !dropsPouch;
                    character.die2(true);
                    RaidEncounterIdentity identity = dropsPouch ? character.GetComponent<RaidEncounterIdentity>() : null;
                    if (identity != null)
                        EncounterPatches.Settle(character, identity);
                    else
                        EncounterPatches.WidenHuman(character);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogWarning("Hunters: a body could not be laid out: " + ex.Message);
                }
            }
        }

        private static bool IsAtCamp(Group group)
        {
            RaidCamp camp = group.Hunt.Camp;
            return camp != null && RaidWorldUtil.FlatDistance(PointAt(group, group.March.Progress), camp.Fire) <= RaidCamp.Radius;
        }

        /// <summary>After the prey, or to his place at the fire. False when he just walks along.</summary>
        private static bool LeadHunter(Group group, Member member)
        {
            HuntJob hunt = group.Hunt;
            if (group.Errand != null)
                return false;
            Character character = member.Character;
            if (hunt.Mark == null)
            {
                if (!group.March.IsResting || !IsAtCamp(group))
                    return false;
                Vector3 seat = hunt.Camp.SeatPosition(RaidCamp.ResidentSeats + group.Members.IndexOf(member));
                StandAt(character, member.Waypoint, seat, hunt.Camp.Fire - seat, ref member.Settled);
                return true;
            }

            Vector3 prey = hunt.Mark.Character.transform.position;
            Vector3 here = character.transform.position;
            if (RaidWorldUtil.FlatDistance(here, prey) <= StrikeReach
                && !Physics.Linecast(here, new Vector3(prey.x, here.y, prey.z), EncounterDirector.WallLayerMask, QueryTriggerInteraction.Ignore))
            {
                member.Settled = false;
                character.attackCharacter(hunt.Mark.Character.transform);
                return true;
            }

            if (member.Settled && character.behaviour != Character.Behaviour.idle
                && RaidWorldUtil.FlatDistance(member.Waypoint.transform.position, prey) < WaitRadius)
                return true;
            member.Waypoint.transform.position = new Vector3(prey.x, here.y, prey.z);
            member.Waypoint.alignToMyPosAndRot = false;
            member.Waypoint.size = WalkScatter;
            member.Settled = true;
            character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
            return true;
        }

        /// <summary>Sends him to an exact place, where he looks along the given direction.</summary>
        internal static void StandAt(Character character, Waypoint waypoint, Vector3 spot, Vector3 view, ref bool settled)
        {
            float yaw = Mathf.Atan2(view.x, view.z) * Mathf.Rad2Deg;
            bool there = RaidWorldUtil.FlatDistance(character.transform.position, spot) <= StandReach;
            // The game turns him only when he arrives, and he may have been standing there from the start.
            if (there && character.AIpath != null)
            {
                character.AIpath.hasCustomRotation = true;
                character.AIpath.customRotation = Quaternion.Euler(90f, yaw, 0f);
            }

            if (settled && (character.behaviour != Character.Behaviour.idle || there))
                return;
            waypoint.transform.position = spot;
            waypoint.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            waypoint.size = 0f;
            waypoint.alignToMyPosAndRot = true;
            settled = true;
            character.gotoNextWaypoint(waypoint, Character.Behaviour.walking, true);
        }

        /// <summary>Not everything in the way is on the game's map. True when he had to go around something.</summary>
        private static bool Sidestep(Member member)
        {
            if (member.PushingFor < MaxPushSeconds)
                return false;
            Vector3 here = member.Character.transform.position;
            // He has arrived and marks time until the others come.
            if (RaidWorldUtil.FlatDistance(member.Waypoint.transform.position, here) < WaitRadius)
                return false;
            Vector3 way = member.Waypoint.transform.position - here;
            way.y = 0f;
            way.Normalize();
            Vector3 side = new Vector3(way.z, 0f, -way.x) * (member.SidestepLeft ? -1f : 1f);
            member.SidestepLeft = !member.SidestepLeft;
            member.PushingFor = 0f;
            member.SidestepFor = SidestepSeconds;
            member.Waypoint.transform.position = here + (side - way * 0.3f) * SidestepDistance;
            member.Waypoint.alignToMyPosAndRot = false;
            member.Waypoint.size = 0f;
            member.Settled = true;
            member.Character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
            return true;
        }

        /// <summary>Gives the game's AI the next piece of the way.</summary>
        private static void Lead(Group group, Member member)
        {
            PatrolMarch march = group.March;
            Character character = member.Character;
            if (member.Waypoint == null || character.playingCustomAni)
                return;
            if (!march.IsResting && (member.SidestepFor > 0f || Sidestep(member)))
                return;
            bool carrier = group.Barrow != null && member == group.Members[0];
            if (group.Barrow != null && group.Barrow.IsParked && (carrier || !march.IsResting))
            {
                // He stays at the grips. The others wait where they are.
                if (carrier)
                    LeadToBarrow(group, member);
                return;
            }

            if (march.IsResting && member.PushingFor >= MaxPushSeconds)
                StayHere(member);
            if (member.Target != null)
            {
                if (member.Target.Container != null)
                    LeadToContainer(member);
                return;
            }

            if (group.Hunt != null && LeadHunter(group, member))
                return;

            // At a rest the game itself keeps sending them back to the waypoint, so they mill around.
            if (march.IsResting && member.Settled)
                return;
            bool idle = character.behaviour == Character.Behaviour.idle;
            if (member.Settled && !idle
                && RaidWorldUtil.FlatDistance(character.transform.position, member.Waypoint.transform.position) > RefreshDistance)
                return;

            float goal = march.IsResting ? march.Progress : Mathf.Min(march.Progress + LookAhead, march.NextStop) - member.Offset;
            Vector3 point = PointAt(group, goal);
            // Same goal as before: he is on his way, or stands there and waits for the others.
            if (member.Settled && RaidWorldUtil.FlatDistance(point, member.Waypoint.transform.position) < 1f
                && (!idle || RaidWorldUtil.FlatDistance(character.transform.position, point) < WaitRadius))
                return;
            member.Waypoint.transform.position = point;
            member.Waypoint.alignToMyPosAndRot = false;
            member.Waypoint.size = carrier ? 0f : march.IsResting ? RestScatter : WalkScatter;
            member.Settled = true;
            character.gotoNextWaypoint(member.Waypoint, Character.Behaviour.walking, true);
        }

        /// <summary>Puts a sleeping man on his place in the file. Wakes him if that part of the world is awake.</summary>
        private static void SetDown(Group group, Member member, Vector3 player)
        {
            CullableObject cullable = member.Character.GetComponent<CullableObject>();
            WorldGrid grid = Singleton<WorldGrid>.Instance;
            if (cullable == null || cullable.node == null || grid == null)
                return;
            Vector3 point = PointAt(group, group.March.Progress - member.Offset);
            WorldGrid.Node node = grid.inVicinityOfNode(point, cullable.node) ? cullable.node : grid.getNode(point);
            if (node == null || (node.entered && RaidWorldUtil.FlatDistance(point, player) < AppearDistance()))
                return;

            GameObject body = member.Character.gameObject;
            WorldGrid.Cullable entry = cullable.node.getCullable(body);
            if (entry == null)
                return;
            body.transform.position = point;
            if (node != cullable.node)
            {
                cullable.node.removeCullable(body);
                node.cullables.Add(entry);
                cullable.node = node;
            }

            if (!node.entered)
                return;
            entry.show();
            // Whatever he was after when he fell asleep is long gone.
            member.Character.returnToCurrentWaypoint(true);
        }

        private static void Forget(Member member)
        {
            member.Character.target = null;
            member.Character.superTarget = null;
            member.Character.returnToCurrentWaypoint(true);
            member.Settled = false;
        }

        private static float AppearDistance()
        {
            global::Controller controller = Singleton<global::Controller>.Instance;
            float zoom = controller != null ? controller.cameraZoom : 1f;
            if (zoom <= 0f)
                return MinAppearDistance;
            float halfDiagonal = Mathf.Sqrt((float)Screen.width * Screen.width + (float)Screen.height * Screen.height) * 0.5f;
            return Mathf.Max(MinAppearDistance, halfDiagonal / zoom + AppearMargin);
        }

        /// <summary>Replaces the random strolling around the spawn point with this group's waypoint.</summary>
        private static void TakeOver(Group group, Member member)
        {
            member.Waypoint = GiveWaypoint(member.Character, PointAt(group, group.March.Progress - member.Offset), group.WalkSpeed);
        }

        /// <summary>Null when it fails; he then roams around his post as before.</summary>
        internal static Waypoint GiveWaypoint(Character character, Vector3 position, float speed)
        {
            GameObject holder = Core.AddPrefab(WaypointPrefab, position, Quaternion.identity, Core.WaypointsHolder);
            Waypoint waypoint = holder != null ? holder.GetComponent<Waypoint>() : null;
            if (waypoint == null)
                return null;
            character.noWaypoints = false;
            // Else he would start searching any house he happens to stand in.
            character.usesCustomWaypoints = true;
            character.setWaypoints(new List<Waypoint> { waypoint });
            character.idleWalkSpeed = speed;
            return waypoint;
        }

        private static void Unsettle(Group group)
        {
            foreach (Member member in group.Members)
                member.Settled = false;
        }

        private static int CarryLimit(RaidEncounterIdentity identity)
        {
            return MaxStacksPerMan + RaidPeople.ExtraStacks(identity);
        }

        internal static bool IsEngaged(Character character)
        {
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            return character.target != null || (identity != null && identity.Wounded)
                || (character.behaviour != Character.Behaviour.idle && character.behaviour != Character.Behaviour.walking);
        }

        private static Vector3 PointAt(Group group, float distance)
        {
            float x, z;
            group.March.Route.PointAt(distance, out x, out z);
            return new Vector3(x, Core.getYpos(global::PosType.character, false), z);
        }
    }
}
