using System;
using System.Collections;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CullableObject = global::CullableObject;
    using Inventory = global::Inventory;

    /// <summary>
    /// What makes a group leave its route: gunfire, a radio cache, nightfall. An errand is a route of its own, there and
    /// back; the usual one waits meanwhile.
    /// </summary>
    internal sealed partial class PatrolWalker
    {
        private const float HurrySpeed = 3.5f;
        private const float MinErrandDistance = 200f;
        private const float MaxInvestigateLength = 5000f;
        private const float MaxErrandLength = 24000f;
        private const float MinLookSeconds = 15f;
        private const float MaxLookSeconds = 25f;
        /// <summary>A burst is one noise.</summary>
        private const float GunfireSeconds = 4f;
        private const float GunfireCooldownSeconds = 45f;
        private const float FollowNoiseSeconds = 8f;
        private const float NewNoiseDistance = 600f;
        private const float FightRadius = 1000f;

        private const int MaxContenders = 2;
        private const float ContestDelaySeconds = 15f;
        private const int MaxContestTries = 4;
        /// <summary>A man on his own stays away from a guarded cache.</summary>
        private const int MinContenderMen = 2;
        private const int MaxContestWaves = 3;
        private const float NextWaveSeconds = 45f;
        /// <summary>They wait for others before they open it. The player's chance to get there in time.</summary>
        private const float HoldSeconds = 75f;
        private const float GuardSeconds = 120f;
        private const float ContestRadius = 900f;
        private const float CacheReach = 120f;
        private const float MaxClearSeconds = 40f;
        private const float FarFightSeconds = 5f;
        /// <summary>From here on everyone at the cache sleeps.</summary>
        private const float FarFightDistance = 2000f;

        private const int MaxLeaveTries = 8;

        /// <summary>Runs over as many frames as the way takes, then the plan has a route or none.</summary>
        internal delegate IEnumerator ErrandPlanner(Vector3 from, Vector3 to, float maxLength, ErrandPlan plan);

        internal sealed class ErrandPlan
        {
            public PatrolRoute Route;
            public Vector3 Goal;
        }

        private enum ErrandKind
        {
            Investigate,
            Contest,
            Leave,
            /// <summary>Back to the usual route from wherever the last errand ended.</summary>
            Return
        }

        private sealed class Errand
        {
            public ErrandKind Kind;
            public Vector3 Goal;
            public PatrolMarch Home;
            public RadioSite Site;
            public List<SearchTarget> Targets;
            public float HoldFor;
            public float ClearFor;
            public float Age;
            public bool Reached;
        }

        internal sealed class RadioSite
        {
            public Vector3 Position;
            public Inventory Cache;
            public List<Character> Guards;
            public string GuardFactionId = string.Empty;
            public Func<bool> IsLooted;
            public Func<bool> IsTaken;
            public Action<string> OnInbound;
            public Action<string> OnTaken;
            internal float Delay = ContestDelaySeconds;
            internal int Tries;
            internal int Waves;
            internal bool Sent;
            internal float FightFor;
            internal int FightFrame;
        }

        private sealed class Fallen
        {
            public Character Character;
            /// <summary>Nobody took what he had on him.</summary>
            public bool DropsPouch;
        }

        private readonly List<RadioSite> _radioSites = new List<RadioSite>();
        private ErrandPlanner _plan;
        private List<Vector3> _exits;
        private bool _heard;
        private Vector3 _noise;
        private float _loudness = 1f;
        private float _gunfireTimer;
        /// <summary>Decisions that wait for a way, one step per frame.</summary>
        private readonly List<IEnumerator> _planning = new List<IEnumerator>();
        private IEnumerator _contest;

        internal void SetPlanner(ErrandPlanner plan)
        {
            _plan = plan;
        }

        /// <summary>Loudness 1 is an ordinary shot. Half as loud is heard half as far.</summary>
        internal void HearGunfire(Vector3 position, float loudness)
        {
            if (_groups.Count == 0 || _exits != null || _gunfireTimer > 0f || _heard)
                return;
            _heard = true;
            _noise = position;
            _loudness = Mathf.Max(0.05f, loudness);
        }

        internal void AddRadioSite(RadioSite site)
        {
            _radioSites.Add(site);
        }

        /// <summary>Everyone still walking about makes for an exit.</summary>
        internal void BeginNight(List<Vector3> exits)
        {
            if (_exits == null)
                _exits = exits;
        }

        private void ResetReactions()
        {
            _radioSites.Clear();
            _exits = null;
            _heard = false;
            _gunfireTimer = 0f;
            _planning.Clear();
            _contest = null;
        }

        private void TickPlanning()
        {
            for (int i = _planning.Count - 1; i >= 0; i--)
            {
                if (!_planning[i].MoveNext())
                    _planning.RemoveAt(i);
            }

            if (_contest != null && !_contest.MoveNext())
                _contest = null;
        }

        private void TickReactions(float elapsed)
        {
            _gunfireTimer -= elapsed;
            foreach (Group group in _groups)
                group.GunfireCooldown -= elapsed;
            if (_plan == null)
                return;
            if (_heard)
            {
                _heard = false;
                _gunfireTimer = GunfireSeconds * Mathf.Min(1f, _loudness);
                RespondToGunfire(_noise);
                return;
            }

            if (_exits != null)
            {
                SendNextHome();
                return;
            }

            foreach (RadioSite site in _radioSites)
            {
                site.Delay -= elapsed;
                // Those who went are dead or gone, and it is still there.
                if (site.Sent && site.Waves > 0 && site.Waves < MaxContestWaves && !site.IsLooted() && !site.IsTaken()
                    && !_groups.Exists(group => group.Errand != null && group.Errand.Site == site))
                {
                    site.Sent = false;
                    site.Tries = 0;
                    site.Delay = NextWaveSeconds;
                }

                if (site.Sent || site.Delay > 0f || _contest != null)
                    continue;
                _contest = SendContenders(site);
                return;
            }
        }

        // ---- Gunfire ----

        private void RespondToGunfire(Vector3 noise)
        {
            List<float> distances = new List<float>();
            int fighting = 0;
            foreach (Group group in _groups)
            {
                if (group.Members.Count == 0)
                {
                    distances.Add(float.PositiveInfinity);
                    continue;
                }

                float distance = RaidWorldUtil.FlatDistance(LeaderPosition(group), noise);
                if (group.Engaged && distance <= FightRadius)
                    fighting++;
                distances.Add(MayInvestigate(group, noise) ? distance / _loudness : float.PositiveInfinity);
            }

            foreach (int index in GroupReactions.PickResponders(distances, fighting))
            {
                Group group = _groups[index];
                string away = Mathf.RoundToInt(distances[index]) + " away.";
                _planning.Add(StartErrand(group, ErrandKind.Investigate, noise, MaxInvestigateLength, started =>
                {
                    if (!started)
                        return;
                    group.GunfireCooldown = GunfireCooldownSeconds;
                    _diagnostics?.LogInfo("Patrols: " + group.Label + " heard gunfire " + away);
                }));
            }
        }

        /// <summary>Haulers mind their load, and whoever fights has other worries.</summary>
        private static bool MayInvestigate(Group group, Vector3 noise)
        {
            if (group.Haul != null || group.Outsiders || group.AwaitsClash || group.Engaged || group.Planning)
                return false;
            Errand errand = group.Errand;
            if (errand != null && errand.Kind == ErrandKind.Investigate)
                return errand.Age >= FollowNoiseSeconds && RaidWorldUtil.FlatDistance(errand.Goal, noise) >= NewNoiseDistance;
            return group.GunfireCooldown <= 0f && (errand == null || errand.Kind == ErrandKind.Return);
        }

        // ---- Radio cache ----

        private IEnumerator SendContenders(RadioSite site)
        {
            site.Delay = ContestDelaySeconds;
            site.Sent = ++site.Tries >= MaxContestTries;
            if (site.Cache == null || site.IsLooted())
            {
                site.Sent = true;
                yield break;
            }

            List<Group> near = _groups.FindAll(group => group.Members.Count >= MinContenderMen && group.Haul == null && !group.Outsiders && !group.AwaitsClash && !group.Engaged
                && !group.Planning && (group.Errand == null || group.Errand.Kind != ErrandKind.Contest));
            near.Sort((a, b) => RaidWorldUtil.FlatDistance(LeaderPosition(a), site.Position)
                .CompareTo(RaidWorldUtil.FlatDistance(LeaderPosition(b), site.Position)));
            List<string> sides = new List<string>();
            List<string> labels = new List<string>();
            foreach (Group group in near)
            {
                // The search for the others' way took a while.
                if (group.Members.Count < MinContenderMen || group.Members.Exists(member => member.Character == null) || _exits != null)
                    continue;
                string side = SideOf(group);
                if (sides.Contains(side))
                    continue;
                bool goes = false;
                IEnumerator start = StartErrand(group, ErrandKind.Contest, site.Position, MaxErrandLength, started => goes = started);
                while (start.MoveNext())
                    yield return null;
                if (!goes)
                    continue;
                group.Errand.Site = site;
                foreach (Member member in group.Members)
                {
                    RaidEncounterIdentity identity = member.Character != null ? member.Character.GetComponent<RaidEncounterIdentity>() : null;
                    if (identity != null)
                        identity.MutantDamageTaken = Mathf.Min(identity.MutantDamageTaken, EncounterDirector.HunterDamageShare);
                }

                sides.Add(side);
                labels.Add(group.Label);
                if (sides.Count >= MaxContenders)
                    break;
            }

            if (sides.Count == 0)
                yield break;
            site.Sent = true;
            site.Waves++;
            _diagnostics?.LogInfo("Radio cache: " + string.Join(", ", labels.ToArray()) + " on the way.");
            site.OnInbound(string.Join(", ", labels.ToArray()));
        }

        private static string SideOf(Group group)
        {
            return SideOf(group.Members[0].Character);
        }

        /// <summary>By the faction the game itself fights by, so that animals and outlaws have one too.</summary>
        private static string SideOf(Character character)
        {
            return character != null ? ((int)character.faction).ToString() : string.Empty;
        }

        private string TickContest(Group group, Member awake, float elapsed, Vector3 player)
        {
            Errand errand = group.Errand;
            RadioSite site = errand.Site;
            bool looted = errand.Targets != null && errand.Targets.Count == 0;
            if (looted || site.Cache == null || site.IsLooted())
                return "LEAVING CACHE";

            string side = SideOf(group);
            List<Character> enemies = EnemiesAt(site, side);
            if (enemies.Count > 0)
            {
                if (awake == null)
                {
                    group.March.StayAtLeast(4f);
                    if (RaidWorldUtil.FlatDistance(player, site.Position) < FarFightDistance)
                        return "HOLDING CACHE";
                    FightFar(site, elapsed);
                    return "FIGHTING (FAR)";
                }

                enemies.RemoveAll(enemy => !enemy.gameObject.activeInHierarchy);
                if (enemies.Count > 0 && errand.ClearFor < MaxClearSeconds)
                {
                    errand.ClearFor += elapsed;
                    group.March.StayAtLeast(4f);
                    foreach (Member member in group.Members)
                    {
                        if (!member.Character.gameObject.activeInHierarchy || member.Character.playingCustomAni)
                            continue;
                        Vector3 here = member.Character.transform.position;
                        enemies.Sort((a, b) => RaidWorldUtil.FlatDistance(a.transform.position, here).CompareTo(RaidWorldUtil.FlatDistance(b.transform.position, here)));
                        member.Settled = false;
                        member.Character.attackCharacter(enemies[0].transform);
                    }

                    return "CLEARING CACHE";
                }
            }

            errand.HoldFor += elapsed;
            // Their own people guard it: they stand by them, and nobody breaks it open.
            if (site.GuardFactionId.Length > 0 && site.Guards.Exists(guard => IsStanding(guard) && SideOf(guard) == side))
            {
                if (errand.HoldFor < GuardSeconds)
                    group.March.StayAtLeast(4f);
                return "GUARDING CACHE";
            }

            group.March.StayAtLeast(4f);
            if (errand.HoldFor < HoldSeconds)
                return "HOLDING CACHE";
            if (errand.Targets == null)
            {
                errand.Targets = new List<SearchTarget>();
                List<Vector3> spots = EncounterDirector.WalkableSpotsAround(site.Position);
                if (spots.Count > 0)
                    errand.Targets.Add(new SearchTarget { Container = site.Cache, Spots = spots, Reach = CacheReach });
            }

            return "LOOTING CACHE";
        }

        private static bool IsStanding(Character character)
        {
            return character != null && character.alive && !character.dying;
        }

        private List<Character> EnemiesAt(RadioSite site, string side)
        {
            List<Character> enemies = site.Guards.FindAll(guard => IsStanding(guard) && !IsFallen(guard) && SideOf(guard) != side
                && RaidWorldUtil.FlatDistance(guard.transform.position, site.Position) <= ContestRadius);
            foreach (Group other in ContendersAt(site))
            {
                if (SideOf(other) == side)
                    continue;
                foreach (Member member in other.Members)
                {
                    if (IsStanding(member.Character))
                        enemies.Add(member.Character);
                }
            }

            return enemies;
        }

        /// <summary>The groups that have arrived.</summary>
        private List<Group> ContendersAt(RadioSite site)
        {
            return _groups.FindAll(group => group.Members.Count > 0 && group.Errand != null && group.Errand.Site == site
                && RaidWorldUtil.FlatDistance(LeaderPosition(group), site.Position) <= ContestRadius);
        }

        /// <summary>Nobody is there to see it: one man falls every few seconds until one side is left.</summary>
        private void FightFar(RadioSite site, float elapsed)
        {
            // Every group at the cache asks for this.
            if (site.FightFrame == Time.frameCount)
                return;
            site.FightFrame = Time.frameCount;
            site.FightFor += elapsed;
            if (site.FightFor < FarFightSeconds)
                return;
            site.FightFor = 0f;

            List<Group> groups = ContendersAt(site);
            List<string> sides = new List<string>();
            List<List<Character>> men = new List<List<Character>>();
            Action<Character> enlist = character =>
            {
                if (!IsStanding(character) || IsFallen(character))
                    return;
                string side = SideOf(character);
                if (!sides.Contains(side))
                {
                    sides.Add(side);
                    men.Add(new List<Character>());
                }

                men[sides.IndexOf(side)].Add(character);
            };
            foreach (Group group in groups)
            {
                foreach (Member member in group.Members)
                    enlist(member.Character);
            }

            site.Guards.ForEach(enlist);
            int loser = GroupReactions.PickLoser(men.ConvertAll(side => side.Count), _rng.NextDouble());
            if (loser < 0)
                return;
            Character victim = men[loser][men[loser].Count - 1];
            KillFar(victim, groups.Find(group => SideOf(group) != sides[loser]));
            foreach (Group group in groups)
            {
                Member dead = group.Members.Find(member => member.Character == victim);
                if (dead == null)
                    continue;
                Dismiss(dead);
                group.Members.Remove(dead);
            }

            _diagnostics?.LogInfo("Radio cache: " + victim.name + " fell (far).");
        }

        private bool IsFallen(Character character)
        {
            return _fallen.Exists(one => one.Character == character);
        }

        /// <summary>He falls once he would wake up. The winners already have his things; without any, they lie beside him.</summary>
        private int KillFar(Character victim, Group winners)
        {
            RaidEncounterIdentity identity = victim.GetComponent<RaidEncounterIdentity>();
            if (identity == null || identity.TerminalProcessed)
                return 0;
            identity.TerminalProcessed = true;
            // The raid may end before anyone comes near his body.
            RaidPeople.MarkDead(identity);
            (PluginServices.Encounters as EncounterDirector)?.NoteLoss(identity);
            identity.RemoveNativeLoot();
            _fallen.Add(new Fallen { Character = victim, DropsPouch = winners == null });
            if (winners == null)
                return 0;
            int seedOffset = EncounterDropService.StableHash(identity.SpawnId);
            List<SerializedItem> loot = PluginServices.LootService.RollEnemyDrop(identity.DropTierId, seedOffset, out _)
                ? PluginServices.LootService.RollRewardManifest(identity.DropTierId, null, seedOffset)
                : new List<SerializedItem>();
            loot.AddRange(OwnWeapon.Take(victim, identity));
            loot.AddRange(identity.Carried);
            identity.Carried.Clear();
            return PackInto(winners, loot);
        }

        // ---- Nightfall ----

        /// <summary>One group at a time: each needs a way across the sector.</summary>
        private void SendNextHome()
        {
            if (_planning.Count > 0 || _contest != null)
                return;
            foreach (Group group in _groups)
            {
                if (group.Members.Count == 0 || group.Engaged || group.LeaveTries >= MaxLeaveTries || _exits.Count == 0
                    || (group.Errand != null && group.Errand.Kind == ErrandKind.Leave))
                    continue;
                if (group.AwaitsClash)
                {
                    group.AwaitsClash = false;
                    foreach (Member member in group.Members)
                        TakeOver(group, member);
                }

                Vector3 here = LeaderPosition(group);
                List<Vector3> exits = new List<Vector3>(_exits);
                exits.Sort((a, b) => RaidWorldUtil.FlatDistance(a, here).CompareTo(RaidWorldUtil.FlatDistance(b, here)));
                Vector3 exit = exits[group.LeaveTries++ % exits.Count];
                Group leaving = group;
                _planning.Add(StartErrand(leaving, ErrandKind.Leave, exit, MaxErrandLength, started =>
                {
                    if (started)
                        _diagnostics?.LogInfo("Patrols: " + leaving.Label + " head for the exit at " + exit + ".");
                    else if (leaving.Engaged)
                        leaving.LeaveTries--;
                }));
                return;
            }
        }

        /// <summary>They are gone as soon as nobody can see them go.</summary>
        private string TickExit(Group group, Vector3 player)
        {
            group.March.StayAtLeast(5f);
            for (int i = group.Members.Count - 1; i >= 0; i--)
            {
                Character character = group.Members[i].Character;
                if (character.gameObject.activeInHierarchy
                    && RaidWorldUtil.FlatDistance(character.transform.position, player) < AppearDistance())
                    continue;
                // The barrow goes with its man.
                if (i == 0 && group.Barrow != null)
                {
                    UnityEngine.Object.Destroy(group.Barrow.gameObject);
                    group.Barrow = null;
                }

                Dismiss(group.Members[i]);
                group.Members.RemoveAt(i);
                Despawn(character);
            }

            if (group.Members.Count == 0)
                _diagnostics?.LogInfo("Patrols: " + group.Label + " left the sector.");
            return "AT EXIT";
        }

        internal static void Despawn(Character character)
        {
            GameObject body = character.gameObject;
            CullableObject cullable = character.GetComponent<CullableObject>();
            if (cullable != null && cullable.node != null)
                cullable.node.removeCullable(body);
            if (Singleton<global::CharacterSpawner>.Instance != null)
                Singleton<global::CharacterSpawner>.Instance.spawnedCharacters.Remove(body);
            UnityEngine.Object.Destroy(body);
        }

        // ---- Errands ----

        /// <summary>They go on with what they do until their way is found. Says at the end whether they set out.</summary>
        private IEnumerator StartErrand(Group group, ErrandKind kind, Vector3 to, float maxLength, Action<bool> done)
        {
            while (group.Planning)
                yield return null;
            if (_plan == null || (kind == ErrandKind.Return && group.Errand != null))
            {
                done(false);
                yield break;
            }

            Member awake = group.Members.Find(member => member.Character != null && member.Character.gameObject.activeInHierarchy);
            Vector3 from = awake != null ? awake.Character.transform.position : PointAt(group, group.March.Progress);
            ErrandPlan plan = new ErrandPlan();
            IEnumerator search = _plan(from, to, maxLength, plan);
            group.Planning = true;
            while (search.MoveNext())
                yield return null;
            group.Planning = false;
            // Meanwhile a fight may have begun, or the last of them died.
            if (plan.Route == null || (kind != ErrandKind.Leave && RaidWorldUtil.FlatDistance(from, plan.Goal) < MinErrandDistance)
                || group.Members.Count == 0 || group.Engaged)
            {
                done(false);
                yield break;
            }

            group.Errand = new Errand { Kind = kind, Goal = plan.Goal, Home = group.Errand != null ? group.Errand.Home : group.March };
            bool looks = kind == ErrandKind.Investigate;
            SwitchMarch(group, new PatrolMarch(plan.Route, _rng, looks ? MinLookSeconds : 5f, looks ? MaxLookSeconds : 6f));
            if (kind != ErrandKind.Return && group.Haul == null)
                SetSpeed(group, HurrySpeed);
            done(true);
        }

        private static void SwitchMarch(Group group, PatrolMarch march)
        {
            foreach (Member member in group.Members)
                Release(member);
            if (group.Hunt != null)
                group.Hunt.Mark = null;
            group.March = march;
            group.StuckFor = 0f;
            group.StuckMark = march.Progress;
            group.WaitedFor = 0f;
            Unsettle(group);
        }

        /// <summary>Back to the usual route, on foot if it is far.</summary>
        private void EndErrand(Group group)
        {
            Errand errand = group.Errand;
            Vector3 from = PointAt(group, group.March.Progress);
            group.Errand = null;
            SwitchMarch(group, errand.Home);
            SetSpeed(group, group.Haul != null && group.Haul.Shift.Loaded ? LoadedWalkSpeed : WalkSpeed);
            if (errand.Kind == ErrandKind.Return)
                return;
            Vector3 home = PointAt(group, group.March.Progress);
            if (RaidWorldUtil.FlatDistance(from, home) > MaxOffRoute)
                _planning.Add(StartErrand(group, ErrandKind.Return, home, MaxErrandLength, started => { }));
        }

        /// <summary>What they are doing, or null without an errand.</summary>
        private string TickErrand(Group group, Member awake, float elapsed, Vector3 player)
        {
            Errand errand = group.Errand;
            if (errand == null)
                return null;
            errand.Age += elapsed;
            if (!group.March.IsResting)
            {
                if (errand.Reached)
                    return "RETURNING";
                switch (errand.Kind)
                {
                    case ErrandKind.Investigate:
                        return "TO GUNFIRE";
                    case ErrandKind.Contest:
                        return "TO RADIO CACHE";
                    case ErrandKind.Leave:
                        return "TO EXIT";
                    default:
                        return "RETURNING";
                }
            }

            // The other stop is where they set out, and stuck groups turn back too.
            if (RaidWorldUtil.FlatDistance(PointAt(group, group.March.Progress), errand.Goal) > ArrivalRadius || errand.Kind == ErrandKind.Return)
            {
                EndErrand(group);
                return "RETURNING";
            }

            errand.Reached = true;
            if (errand.Kind == ErrandKind.Contest)
                return TickContest(group, awake, elapsed, player);
            return errand.Kind == ErrandKind.Leave ? TickExit(group, player) : "LOOKING AROUND";
        }
    }
}
