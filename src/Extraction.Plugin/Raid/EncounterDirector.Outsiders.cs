using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using Inventory = global::Inventory;
    using Player = global::Player;
    using PosType = global::PosType;
    using Waypoint = global::Waypoint;

    /// <summary>
    /// People without a faction: some search containers, one may lie wounded, one may be under attack. Whoever is
    /// helped by the player remembers it, and so does whoever is shot at.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        private const string OutsiderGroupId = "outsider";
        private const int OutsiderSeedSalt = 0x4F555453;
        private const int OutsiderGroups = 2;
        private const int OutsiderContainers = 10;
        private const float OutsiderPairChance = 0.35f;
        private const float WoundedOutsiderChance = 0.7f;
        private const float HuntedOutsiderChance = 0.7f;
        private const float WoundedHealth = 0.3f;
        private const float HelpedHealth = 0.8f;
        private const float HuntedDamageShare = 0.35f;
        private const float HuntedMinDistance = 260f;
        private const float HuntedMaxDistance = 400f;
        private const float OutsiderTickSeconds = 0.25f;
        private const string OutsiderDropTier = "scav_drop";
        private static readonly string[] BandageTypes = { "bandages", "bandages_alcohol" };

        /// <summary>Someone the player can help. He walks on once he is safe.</summary>
        private sealed class Encounter
        {
            public Character Man;
            public RaidEncounterIdentity Identity;
            public PatrolRoute Route;
            /// <summary>Null unless he is under attack.</summary>
            public List<Character> Attackers;
            public bool PlayerHelped;
            /// <summary>Null unless he lies wounded.</summary>
            public GameObject Proxy;
            public Waypoint Spot;
            public bool Settled;
            public bool Lying;
        }

        private readonly List<Encounter> _encounters = new List<Encounter>();
        private List<Inventory> _freeContainers = new List<Inventory>();
        private float _outsiderTimer;

        /// <summary>After everyone else, with a random stream of its own.</summary>
        internal void SpawnOutsiders(long sessionGenerationId, Vector3 spawn, int worldSeed, FieldCacheService stashes)
        {
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            if (sessionGenerationId != _sessionId || sector == null || _raid == null)
                return;

            _rng = new System.Random(worldSeed ^ OutsiderSeedSalt);
            using (new UnityRandomScope(worldSeed ^ OutsiderSeedSalt))
            {
                // Nothing is placed after them, so they may extend the list itself.
                List<GroupSite> sites = _sites;
                for (int i = 0; stashes != null && i < stashes.CacheCount; i++)
                {
                    string id, guards;
                    Vector3 stash;
                    stashes.DescribeCache(i, out id, out stash, out guards);
                    sites.Add(new GroupSite { Center = stash, IsHuman = true });
                }

                if (_camp != null)
                    sites.Add(new GroupSite { Center = _camp.Fire, IsHuman = true });

                int searching = 0;
                for (int i = 0; i < OutsiderGroups; i++)
                    searching += SpawnSearchers(sector, spawn, sites, i, i == 0 && _rng.NextDouble() < OutsiderPairChance ? 2 : 1);
                bool wounded = _rng.NextDouble() < WoundedOutsiderChance && SpawnWounded(sector, spawn, sites);
                bool hunted = _rng.NextDouble() < HuntedOutsiderChance && SpawnHunted(sector, spawn, sites);
                _diagnostics?.RecordCheck("encounters", "outsiders", true,
                    searching + " searching, " + (wounded ? 1 : 0) + " wounded, " + (hunted ? 1 : 0) + " under attack");
            }
        }

        private const float LostGuardChance = 0.7f;

        /// <summary>Somewhere away from everyone else, where mutants may have gathered.</summary>
        internal bool TryFindLostPlace(Vector3 spawn, string personId, out Vector3 at)
        {
            at = Vector3.zero;
            if (!(_sector is BiomeRaidSector) || _raid == null || _rng == null || !TryFindPatrolSpot(spawn, _sites, out at))
                return false;
            _sites.Add(new GroupSite { Center = at, IsHuman = true });
            DaytimePatrolGroupConfig pack = _raid.DaytimePatrols?.Find(
                config => config != null && !IsScavRole(config.Role) && config.Prefabs != null && config.Prefabs.Count > 0);
            Vector3 lair;
            if (pack != null && _rng.NextDouble() < LostGuardChance
                && TryFindSpot(at, HuntedMinDistance, HuntedMaxDistance, spawn, MinPatrolDistanceFromSpawn, null, 0f, 40, out lair))
                SpawnGroup(lair, pack.Prefabs, 1, 2, "lost/" + personId, EncounterOrigin.DaytimePatrol, pack.DropTierId, false, false, string.Empty);
            return true;
        }

        /// <summary>As everyone else who is not with the player.</summary>
        internal void SleepWhileFar(Character character)
        {
            _awaitingCulling.Add(character);
        }

        private int SpawnSearchers(BiomeRaidSector sector, Vector3 spawn, List<GroupSite> sites, int index, int count)
        {
            Vector3 center;
            if (!TryFindPatrolSpot(spawn, sites, out center))
                return 0;
            List<PatrolWalker.SearchTarget> targets = new List<PatrolWalker.SearchTarget>();
            _freeContainers.RemoveAll(container => container == null);
            PatrolRoute route = PlanScavengeRoute(sector, center, spawn, _freeContainers, OutsiderContainers, targets) ?? PlanOutsiderWalk(sector, center, spawn);
            if (route == null)
                return 0;

            List<Character> men = new List<Character>();
            for (int i = 0; i < count; i++)
            {
                Vector3 spot = center;
                Character man = i > 0 && !TryFindMemberSpot(center, out spot) ? null : SpawnOutsider(spot, OutsiderGroupId + "/" + index, false);
                if (man != null)
                    men.Add(man);
            }

            if (men.Count == 0)
                return 0;
            sites.Add(new GroupSite { Center = center, IsHuman = true });
            _patrols.Add("OUTSIDERS", men, route, false, new System.Random(_rng.Next()), targets, null, null, true);
            return men.Count;
        }

        private bool SpawnWounded(BiomeRaidSector sector, Vector3 spawn, List<GroupSite> sites)
        {
            Vector3 at;
            if (!TryFindPatrolSpot(spawn, sites, out at))
                return false;
            Character man = SpawnOutsider(at, OutsiderGroupId + "/wounded", true);
            if (man == null)
                return false;

            sites.Add(new GroupSite { Center = at, IsHuman = true });
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            man.health = man.maxHealth * WoundedHealth;
            identity.Wounded = true;
            RaidPeople.MarkWounded(identity);
            GameObject proxy = new GameObject("ExtractionWoundedOutsider");
            proxy.transform.position = Core.getYPos(at, PosType.objects, false);
            RaidWorldUtil.MakeInteractable(proxy, identity.Person.Name, InteractionKind.WoundedOutsider, identity.SpawnId, _sessionId, "GIVE BANDAGE");
            _encounters.Add(new Encounter
            {
                Man = man,
                Identity = identity,
                Route = PlanOutsiderWalk(sector, at, spawn),
                Proxy = proxy,
                Spot = PatrolWalker.GiveWaypoint(man, at, 1f)
            });
            return true;
        }

        private bool SpawnHunted(BiomeRaidSector sector, Vector3 spawn, List<GroupSite> sites)
        {
            DaytimePatrolGroupConfig pack = _raid.DaytimePatrols?.Find(
                config => config != null && !IsScavRole(config.Role) && config.Prefabs != null && config.Prefabs.Count > 0);
            Vector3 at, lair;
            if (pack == null || !TryFindPatrolSpot(spawn, sites, out at)
                || !TryFindSpot(at, HuntedMinDistance, HuntedMaxDistance, spawn, MinPatrolDistanceFromSpawn, null, 0f, 40, out lair))
                return false;
            Character man = SpawnOutsider(at, OutsiderGroupId + "/hunted", false);
            if (man == null)
                return false;

            sites.Add(new GroupSite { Center = at, IsHuman = true });
            RaidEncounterIdentity identity = man.GetComponent<RaidEncounterIdentity>();
            identity.MutantDamageTaken = HuntedDamageShare;
            SpawnGroup(lair, pack.Prefabs, 1, 2, OutsiderGroupId + "/attackers", EncounterOrigin.DaytimePatrol, pack.DropTierId, false, false, string.Empty);
            _encounters.Add(new Encounter { Man = man, Identity = identity, Route = PlanOutsiderWalk(sector, at, spawn), Attackers = _lastGroup });
            return _lastGroup.Count > 0;
        }

        private PatrolRoute PlanOutsiderWalk(BiomeRaidSector sector, Vector3 start, Vector3 spawn)
        {
            List<Vector3> landmarks = new List<Vector3>();
            foreach (string name in _sector.GetAllLandmarkNames())
            {
                float x, y, z;
                if (_sector.TryGetLandmarkPosition(name, out x, out y, out z))
                    landmarks.Add(new Vector3(x, 0f, z));
            }

            return PlanRoute(sector, start, spawn, landmarks);
        }

        private Character SpawnOutsider(Vector3 position, string encounterId, bool wounded)
        {
            Person person = RaidPeople.TakeOutsider(wounded);
            if (person == null)
                return null;
            Character character = SpawnStationed(Player.Instance.gameObject, position, person.Model, _diagnostics);
            if (character == null)
                return null;

            _owned.Add(character);
            _awaitingCulling.Add(character);
            FactionCombatAdapter.ConfigureOutsider(character);
            RegisterFactionCharacter(character);
            if (PeopleRoster.IsGunman(person.Model))
                GunmanCover.Arm(character, _diagnostics, ArmedScavConfigurator.PistolArchetype);
            RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                character, _sessionId, encounterId, "day/" + encounterId + "/" + _nextSpawnNumber++, EncounterOrigin.DaytimePatrol,
                EncounterLootPolicy.AllowSalvageAndCorpse, RaidEncounterIdentity.ScavCategory, OutsiderDropTier);
            RaidPeople.Enlist(character, identity, person);
            return character;
        }

        private void TickOutsiders(float deltaTime)
        {
            _outsiderTimer += deltaTime;
            if (_encounters.Count == 0 || _outsiderTimer < OutsiderTickSeconds || _awaitingCulling.Count > 0)
                return;
            _outsiderTimer = 0f;
            for (int i = _encounters.Count - 1; i >= 0; i--)
            {
                Encounter one = _encounters[i];
                if (one.Man == null || !one.Man.alive || one.Man.dying)
                {
                    Release(one);
                    _encounters.RemoveAt(i);
                }
                else if (one.Attackers != null ? IsRescued(one) : IsBackOnHisFeet(one))
                {
                    Release(one);
                    _encounters.RemoveAt(i);
                    WalkOn(one);
                }
            }
        }

        private bool IsRescued(Encounter one)
        {
            for (int i = one.Attackers.Count - 1; i >= 0; i--)
            {
                Character attacker = one.Attackers[i];
                RaidEncounterIdentity identity = attacker != null ? attacker.GetComponent<RaidEncounterIdentity>() : null;
                one.PlayerHelped |= identity != null && !float.IsNegativeInfinity(identity.LastPlayerHitTime);
                if (attacker == null || !attacker.alive || attacker.dying)
                    one.Attackers.RemoveAt(i);
            }

            foreach (Character attacker in one.Attackers)
            {
                // It has been after him all along; he only turns on it when it comes.
                if (attacker.target == null && attacker.gameObject.activeInHierarchy && one.Man.gameObject.activeInHierarchy
                    && RaidWorldUtil.FlatDistance(attacker.transform.position, one.Man.transform.position) < HuntedMaxDistance * 2f)
                    attacker.attackCharacter(one.Man.transform);
            }

            if (one.Attackers.Count > 0)
                return false;
            if (one.PlayerHelped && !one.Identity.HitByPlayer)
                Help(one, "SAVED");
            return true;
        }

        /// <summary>He stays where he is until someone bandages him, or until he had to run and did it himself.</summary>
        private static bool IsBackOnHisFeet(Encounter one)
        {
            if (one.Identity.Helped || one.Man.health > one.Man.maxHealth * GroupReactions.FallBackShare)
                return true;
            Vector3 here = one.Man.transform.position;
            if (one.Proxy != null)
            {
                one.Proxy.transform.position = new Vector3(here.x, one.Proxy.transform.position.y, here.z);
                one.Proxy.SetActive(!one.Identity.HitByPlayer && one.Man.gameObject.activeInHierarchy);
            }

            if (one.Identity.HitByPlayer || one.Man.target != null || one.Man.gettingHit || one.Man.behaviour == Character.Behaviour.escaping)
                GetUp(one);
            else if (one.Man.gameObject.activeInHierarchy)
                LieDown(one);
            return false;
        }

        /// <summary>The last picture of his death is the only one of a man on the ground.</summary>
        private static void LieDown(Encounter one)
        {
            tk2dSpriteAnimator animator = one.Man.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator != null ? animator.GetClipByName("Death1") : null;
            if (clip == null || clip.Empty)
            {
                if (one.Spot != null)
                    PatrolWalker.StandAt(one.Man, one.Spot, one.Spot.transform.position, one.Man.transform.up, ref one.Settled);
                return;
            }

            one.Lying = true;
            one.Man.playingCustomAni = true;
            int last = clip.frames.Length - 1;
            if (animator.CurrentClip == clip && animator.Paused && animator.CurrentFrame == last)
                return;
            animator.Play(clip);
            animator.SetFrame(last, false);
            animator.Pause();
        }

        private static void GetUp(Encounter one)
        {
            if (!one.Lying || one.Man == null)
                return;
            one.Lying = false;
            one.Man.playingCustomAni = false;
            tk2dSpriteAnimator animator = one.Man.GetComponent<tk2dSpriteAnimator>();
            animator.Resume();
            animator.Play("Idle");
        }

        private static void Release(Encounter one)
        {
            if (one.Man != null && one.Man.alive && !one.Man.dying)
                GetUp(one);
            if (one.Proxy != null)
                UnityEngine.Object.Destroy(one.Proxy);
            if (one.Spot != null)
                UnityEngine.Object.Destroy(one.Spot.gameObject);
            one.Proxy = null;
            one.Spot = null;
        }

        private void WalkOn(Encounter one)
        {
            // Whoever the player helped does not die to the next mutant round the corner.
            one.Identity.MutantDamageTaken = one.Identity.Helped ? HuntedDamageShare : 1f;
            if (one.Route != null)
                _patrols.Add("OUTSIDERS", new List<Character> { one.Man }, one.Route, false, new System.Random(), null, null, null, true);
        }

        private void Help(Encounter one, string how)
        {
            RaidPeople.MarkHelped(one.Identity);
            one.Man.health = Mathf.Max(one.Man.health, one.Man.maxHealth * HelpedHealth);
            one.Identity.Wounded = false;
            FactionCombatAdapter.SetPeaceful(one.Man);
            // Nothing is after him any more.
            if (one.Man.behaviour == Character.Behaviour.escaping)
                one.Man.setBehaviour(Character.Behaviour.idle);
            Vector3 at = one.Man.transform.position;
            bool gift = _drops != null && _drops.SpawnSalvagePouch(_sessionId, one.Identity.SpawnId + "/gift", OutsiderDropTier, at.x, at.y, at.z);
            PluginServices.Coordinator?.NotifyContractToast(one.Identity.Person.Name + " " + how + (gift ? "  \u2022  +1 POUCH" : string.Empty));
        }

        internal void OnOutsiderInteracted(long sessionGenerationId, string targetId)
        {
            Encounter one = _encounters.Find(candidate => candidate.Proxy != null && candidate.Identity.SpawnId == targetId);
            Player player = Player.Instance;
            if (sessionGenerationId != _sessionId || one == null || player == null || !one.Man.alive || one.Identity.HitByPlayer || one.Identity.Helped)
                return;

            bool paid = false;
            foreach (string type in BandageTypes)
                paid = paid || player.Inventory.removeItemAmountFromPlayer(type, 1, false) > 0;
            if (!paid)
            {
                PluginServices.Coordinator?.NotifyContractToast("NEEDS 1 BANDAGE");
                return;
            }

            Help(one, "BANDAGED");
        }

        // ---- Recruits ----

        private const float RecruitTickSeconds = 0.5f;
        private readonly Dictionary<Character, ExtractionInteractable> _recruitPrompts = new Dictionary<Character, ExtractionInteractable>();
        private float _recruitTimer;

        /// <summary>Every outsider on his feet who has nothing against the player can be asked to join.</summary>
        private void TickRecruits(float deltaTime)
        {
            _recruitTimer += deltaTime;
            if (_recruitTimer < RecruitTickSeconds || PluginServices.Team == null)
                return;
            _recruitTimer = 0f;
            foreach (Character character in _trackedFactionCharacters)
            {
                RaidEncounterIdentity identity = character != null ? character.GetComponent<RaidEncounterIdentity>() : null;
                if (identity == null || !identity.IsOutsider)
                    continue;
                bool willing = character.alive && !character.dying && !identity.Wounded && character.target == null
                    && GetLiveStance(identity) != FactionStance.Hostile
                    && !_encounters.Exists(one => one.Man == character && (one.Attackers != null || one.Lying));
                ExtractionInteractable prompt;
                _recruitPrompts.TryGetValue(character, out prompt);
                if (willing && prompt == null)
                {
                    // On him, so that it goes where he goes and sleeps when he does.
                    GameObject proxy = new GameObject("ExtractionRecruit");
                    proxy.transform.SetParent(character.transform, false);
                    proxy.transform.position = Core.getYPos(character.transform.position, PosType.objects, false);
                    prompt = RaidWorldUtil.MakeInteractable(proxy, identity.Person.Name, InteractionKind.Recruit, identity.SpawnId, _sessionId, string.Empty);
                    _recruitPrompts[character] = prompt;
                }

                if (prompt == null)
                    continue;
                if (prompt.gameObject.activeSelf != willing)
                    prompt.gameObject.SetActive(willing);
                if (willing)
                    prompt.PromptText = PluginServices.Team.RecruitPrompt(identity);
            }
        }

        internal void OnRecruitInteracted(long sessionGenerationId, string targetId)
        {
            Character character = _trackedFactionCharacters.Find(one => one != null && one.GetComponent<RaidEncounterIdentity>()?.SpawnId == targetId);
            if (sessionGenerationId != _sessionId || character == null || !character.alive || character.dying || PluginServices.Team == null)
                return;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            string refusal = PluginServices.Team.FindRecruitRefusal(identity);
            if (refusal.Length > 0)
            {
                PluginServices.Coordinator?.NotifyContractToast(refusal);
                return;
            }

            ExtractionInteractable prompt;
            if (_recruitPrompts.TryGetValue(character, out prompt) && prompt != null)
                UnityEngine.Object.Destroy(prompt.gameObject);
            _recruitPrompts.Remove(character);
            _patrols.Release(character);
            Encounter encounter = _encounters.Find(one => one.Man == character);
            if (encounter != null)
            {
                Release(encounter);
                _encounters.Remove(encounter);
            }

            _trackedFactionCharacters.Remove(character);
            _awaitingCulling.Remove(character);
            StayAwake(character);
            PluginServices.Team.Adopt(character, identity);
        }

        /// <summary>The world grid no longer puts him to sleep out of the player's sight.</summary>
        private static void StayAwake(Character character)
        {
            global::CullableObject cullable = character.GetComponent<global::CullableObject>();
            if (cullable == null)
                return;
            if (cullable.node != null)
                cullable.node.removeCullable(character.gameObject);
            cullable.clear();
            cullable.registerToNodeOnStart = false;
            cullable.enabled = false;
            character.gameObject.SetActive(true);
        }

        /// <summary>Any outsider who is after the player right now.</summary>
        internal bool HasHostileOutsiders()
        {
            return _trackedFactionCharacters.Exists(one => one != null && one.alive && one.attacksFaction(global::Faction.player)
                && one.GetComponent<RaidEncounterIdentity>()?.IsOutsider == true);
        }

        internal bool IsHostileFaction(string factionId)
        {
            return IsFactionHostile(factionId);
        }

        private void CleanupOutsiders()
        {
            _recruitPrompts.Clear();
            _recruitTimer = 0f;
            foreach (Encounter one in _encounters)
                Release(one);
            _encounters.Clear();
            _freeContainers = new List<Inventory>();
            _outsiderTimer = 0f;
        }

        // ---- Everyone with a name ----

        /// <summary>What this one man thinks of the player.</summary>
        internal FactionStance GetLiveStance(RaidEncounterIdentity identity)
        {
            if (identity.IsOutsider)
                return identity.HitByPlayer || identity.HasGrudge ? FactionStance.Hostile : identity.IsFriend ? FactionStance.Friendly : FactionStance.Neutral;
            if (identity.HasGrudge || identity.IsRenegade)
                return FactionStance.Hostile;
            return identity.IsFriend ? FactionStance.Friendly : GetLiveStance(identity.FactionId);
        }

        /// <summary>He came after the player on his own account, so his faction takes no offence.</summary>
        private bool IsPrivateFight(RaidEncounterIdentity identity)
        {
            return identity.IsRenegade || (identity.HasGrudge && !IsFactionHostile(identity.FactionId));
        }

        internal void OnHitByPlayer(Character victim, RaidEncounterIdentity identity)
        {
            bool first = !identity.HitByPlayer;
            RaidPeople.MarkHitByPlayer(identity);
            if (!string.IsNullOrEmpty(identity.FactionId))
            {
                if (!IsPrivateFight(identity))
                    ProvokeFaction(identity.FactionId, "ATTACKED", victim.transform.position, 850f);
                return;
            }

            if (!identity.IsOutsider)
                return;
            foreach (Character other in _trackedFactionCharacters)
            {
                RaidEncounterIdentity companion = other != null ? other.GetComponent<RaidEncounterIdentity>() : null;
                if (companion != null && companion.IsOutsider && companion.EncounterId == identity.EncounterId)
                    FactionCombatAdapter.SetHostileToPlayer(other, true, Player.Instance != null ? Player.Instance.transform : null);
            }

            if (first && !identity.HasGrudge)
                PluginServices.Coordinator?.NotifyContractToast(identity.Person.Name + " HOSTILE (ATTACKED)");
        }
    }
}
