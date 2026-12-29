using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using PosType = global::PosType;

    /// <summary>
    /// Random groups at the sector's places, instead of the game's fixed enemies. Also makes sure that nobody human
    /// walks about without a faction.
    /// </summary>
    public sealed partial class EncounterDirector
    {
        private const string LandmarkGroupPrefix = "landmark/";
        private const int LandmarkSeedSalt = 0x4C4D5350;
        private const float LandmarkDistanceFromSpawn = 900f;
        private const float LandmarkDistanceFromResidents = 300f;
        private const float LandmarkSeparation = 350f;
        private const float LandmarkFallbackRadius = 600f;
        private const int LandmarkTries = 60;
        private const double ContainerAnchorShare = 0.35;
        private const double OldSlotShare = 0.05;
        private const int SleeperViewDistance = 150;
        /// <summary>Whoever has no identity this long after waking up will not get one.</summary>
        private const float StrangerGraceSeconds = 1.5f;
        private const string SleepClip = "Sleeping";
        private const string WakeClip = "Wakeup";

        private struct Stranger
        {
            public Character Character;
            public float Since;
        }

        private static readonly List<Stranger> Strangers = new List<Stranger>();
        private List<SiteEncounter> _sitePlan = new List<SiteEncounter>();
        /// <summary>Groups that were put at a site on purpose, even if they stand just outside its bounds.</summary>
        private readonly Dictionary<Character, EncounterSite> _placedAt = new Dictionary<Character, EncounterSite>();
        private Character _resident;
        /// <summary>Looked up while it is still at home: a character that chases someone leaves its location.</summary>
        private NativeEncounterStripper.Site _residentSite;
        private readonly HashSet<string> _rousedBy = new HashSet<string>(StringComparer.Ordinal);

        // ---- The plan ----

        /// <summary>After the boss is placed, before anyone else is.</summary>
        private void PlanSites(int worldSeed)
        {
            List<EncounterSite> sites = new List<EncounterSite>();
            NativeEncounterStripper stripper = NativeEncounterStripper.Current;
            if (stripper != null)
            {
                foreach (NativeEncounterStripper.Site site in stripper.Sites)
                {
                    site.Info.HasHvt = _hasHvtPosition && HvtLandmarkId.Length > 0 && site.Info.Is(HvtLandmarkId);
                    sites.Add(site.Info);
                }
            }
            else
            {
                // A sector as the game made it: only the configured defenders.
                foreach (string id in (_raid.PoiDefenders ?? new List<PoiDefenderGroupConfig>()).Where(g => g != null).Select(g => g.LandmarkId).Distinct())
                {
                    EncounterSite site = new EncounterSite { HasHvt = string.Equals(id, HvtLandmarkId, StringComparison.OrdinalIgnoreCase) };
                    site.Ids.Add(id);
                    sites.Add(site);
                }
            }

            _sitePlan = LandmarkEncounterPolicy.Plan(_raid, PluginServices.Catalog?.Raids?.NativeEncounters, worldSeed, sites);
            _diagnostics?.RecordCheck("encounters", "landmark_plan", true, "seed " + worldSeed + "; "
                + string.Join(", ", Enum.GetValues(typeof(SiteEncounterKind)).Cast<SiteEncounterKind>()
                    .Select(kind => kind + " " + _sitePlan.Count(entry => entry.Kind == kind)).ToArray())
                + "; " + string.Join(", ", _sitePlan.Where(entry => entry.Kind != SiteEncounterKind.Empty).Select(Describe).ToArray()));
        }

        private static string Describe(SiteEncounter entry)
        {
            string id = entry.Site.Id + "=";
            switch (entry.Kind)
            {
                case SiteEncounterKind.Native: return id + "native x" + entry.Site.NativeCount;
                case SiteEncounterKind.Defenders: return id + entry.Defenders.GroupId + " x" + entry.Count;
                case SiteEncounterKind.Landmark: return id + entry.Group.GroupId + " x" + entry.Count + " " + entry.Posture;
                default: return id + entry.Kind;
            }
        }

        // ---- Spawning ----

        /// <summary>After everyone else, with a random stream of its own. Scouts do not mark them.</summary>
        internal void SpawnLandmarks(long sessionGenerationId, Vector3 spawn)
        {
            NativeEncounterStripper stripper = NativeEncounterStripper.Current;
            if (sessionGenerationId != _sessionId || _raid == null || stripper == null)
                return;

            List<GroupSite> avoid = new List<GroupSite>(_sites);
            int groups = 0, enemies = 0;
            List<string> placed = new List<string>();
            List<string> failed = new List<string>();
            foreach (SiteEncounter entry in _sitePlan.Where(entry => entry.Kind == SiteEncounterKind.Landmark))
            {
                NativeEncounterStripper.Site site = stripper.Sites.Find(one => one.Info == entry.Site);
                _rng = new System.Random(entry.Seed ^ LandmarkSeedSalt);
                using (new UnityRandomScope(entry.Seed ^ LandmarkSeedSalt))
                {
                    try
                    {
                        Vector3 post;
                        int spawned = site != null && TryFindLandmarkPost(site, spawn, avoid, out post)
                            ? SpawnLandmarkGroup(entry, site, post, placed.Count) : 0;
                        if (spawned == 0)
                        {
                            failed.Add(entry.Site.Id);
                            continue;
                        }

                        NoteSite(entry.Site);
                        Vector3 at = _lastGroup[0].transform.position;
                        avoid.Add(new GroupSite { Center = at, IsHuman = LandmarkEncounterPolicy.IsHumanRole(entry.Group.Role) });
                        placed.Add(entry.Site.Id + "=" + entry.Group.GroupId + " x" + spawned + " " + entry.Posture
                            + " at " + Mathf.RoundToInt(at.x) + "," + Mathf.RoundToInt(at.z));
                        groups++;
                        enemies += spawned;
                    }
                    catch (Exception ex)
                    {
                        _diagnostics?.LogWarning("Encounters: the group for " + entry.Site.Id + " failed: " + ex.Message);
                    }
                }
            }

            _diagnostics?.RecordCheck("encounters", "landmarks_placed", true, groups + " groups, " + enemies + " enemies; "
                + string.Join(", ", placed.ToArray()) + (failed.Count > 0 ? "; no room at " + string.Join(", ", failed.ToArray()) : string.Empty));
        }

        private int SpawnLandmarkGroup(SiteEncounter entry, NativeEncounterStripper.Site site, Vector3 post, int index)
        {
            LandmarkGroupConfig config = entry.Group;
            string encounterId = LandmarkGroupPrefix + index + "/" + config.GroupId;
            bool isOutsider = LandmarkEncounterPolicy.IsOutsiderRole(config.Role);
            bool isHuman = LandmarkEncounterPolicy.IsHumanRole(config.Role);
            _lastGroup = new List<Character>();
            for (int i = 0; i < entry.Count; i++)
            {
                Vector3 position = post;
                if (i > 0 && (!TryFindMemberSpot(post, out position, site.IsBorder) || !IsClearOfResidents(site, position)))
                    continue;
                int pick = isOutsider ? 0 : config.RangedArmed ? i % config.Prefabs.Count : _rng.Next(config.Prefabs.Count);
                Character character = isOutsider
                    ? SpawnOutsider(position, encounterId, false)
                    : Spawn(position, config.Prefabs[pick], encounterId, EncounterOrigin.LandmarkEncounter, config.DropTierId, isHuman, config.RangedArmed,
                        config.RangedArchetype, isHuman ? HumanHolderAt(position) : string.Empty);
                if (character == null)
                    continue;
                _lastGroup.Add(character);
                Pose(character, position, entry.Posture);
            }

            return _lastGroup.Count;
        }

        /// <summary>By default they roam around their post.</summary>
        private static void Pose(Character character, Vector3 position, LandmarkPosture posture)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            bool canSleep = animator != null && animator.Library != null && animator.Library.GetClipByName(SleepClip) != null
                // Without this one Darkwood never gets it up again.
                && animator.Library.GetClipByName(WakeClip) != null;
            if (posture == LandmarkPosture.Sleeping && canSleep)
            {
                // Character.init, a frame from now, lays it down.
                character.sleeping = true;
                character.sleepViewDistance = Mathf.Max(character.sleepViewDistance, SleeperViewDistance);
            }
            else if (posture != LandmarkPosture.Roaming)
            {
                PatrolWalker.GiveWaypoint(character, position, character.idleWalkSpeed);
            }
        }

        /// <summary>Anywhere at the place, often next to something worth opening, and rarely where the game had its own.</summary>
        private bool TryFindLandmarkPost(NativeEncounterStripper.Site site, Vector3 spawn, List<GroupSite> avoid, out Vector3 post)
        {
            float y = Core.getYpos(PosType.character, false);
            for (int i = 0; i < LandmarkTries; i++)
            {
                double roll = _rng.NextDouble();
                if (roll < OldSlotShare && site.Slots.Count > 0)
                {
                    post = site.Slots[_rng.Next(site.Slots.Count)];
                }
                else if (roll < OldSlotShare + ContainerAnchorShare && site.Containers.Count > 0)
                {
                    List<Vector3> spots = WalkableSpotsAround(site.Containers[_rng.Next(site.Containers.Count)]);
                    if (spots.Count == 0)
                        continue;
                    post = spots[_rng.Next(spots.Count)];
                }
                else if (site.Areas.Count > 0)
                {
                    SectorRect area = site.Areas[_rng.Next(site.Areas.Count)];
                    post = new Vector3(RaidWorldUtil.Range(_rng, area.MinX, area.MaxX), y, RaidWorldUtil.Range(_rng, area.MinZ, area.MaxZ));
                }
                else
                {
                    float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                    float radius = RaidWorldUtil.Range(_rng, 0f, LandmarkFallbackRadius);
                    post = site.Center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                }

                post.y = y;
                if (RaidWorldUtil.FlatDistance(post, spawn) >= LandmarkDistanceFromSpawn
                    && IsClearOf(post, avoid, LandmarkSeparation)
                    && IsClearOfExtracts(post, MinPoiDistanceFromExtracts)
                    && IsClearOfHvt(post, MinPoiDistanceFromHvt)
                    && IsClearOfResidents(site, post)
                    && IsClearOfMembers(post)
                    && IsUsable(post, spawn, site.IsBorder))
                    return true;
            }

            post = Vector3.zero;
            return false;
        }

        private static bool IsClearOfResidents(NativeEncounterStripper.Site site, Vector3 spot)
        {
            return site.Residents.TrueForAll(one => one == null || RaidWorldUtil.FlatDistance(one.transform.position, spot) >= LandmarkDistanceFromResidents);
        }

        // ---- Nobody without a side ----

        /// <summary>
        /// Someone of a boss's crew: he wears his faction's colors and is marked as one of them, but he is always after the
        /// player, and his faction does not miss him.
        /// </summary>
        private void MakeRenegade(Character character, string factionId)
        {
            FactionDescriptor faction = FactionStandingPolicy.Find(factionId);
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            if (faction == null || identity == null)
                return;
            identity.FactionId = faction.FactionId;
            identity.IsRenegade = true;
            RegisterFactionCharacter(character);
        }

        /// <summary>From Character.Awake: someone the game itself has brought into the raid.</summary>
        internal static void NoteStranger(Character character)
        {
            if (NativeEncounterStripper.Current != null && NativeEncounterStripper.IsHuman(character))
                Strangers.Add(new Stranger { Character = character, Since = Time.time });
        }

        private void TickStrangers()
        {
            for (int i = Strangers.Count - 1; i >= 0; i--)
            {
                Character character = Strangers[i].Character;
                if (character != null && Time.time - Strangers[i].Since < StrangerGraceSeconds)
                    continue;
                Strangers.RemoveAt(i);
                if (character == null || !IsUnmarkedHuman(character))
                    continue;
                _diagnostics?.RecordCheck("encounters", "late_unmarked_human", false, "removed " + DescribeStranger(character));
                RemoveStranger(character);
            }
        }

        /// <summary>Once everyone is placed: every living human must belong to a faction or be an outsider. Others are removed.</summary>
        internal void CheckForStrangers(long sessionGenerationId)
        {
            if (sessionGenerationId != _sessionId || _sector == null)
                return;
            List<Character> strangers = Resources.FindObjectsOfTypeAll<Character>().Where(one => one != null && one.gameObject.scene.IsValid()
                && _sector.IsPointInSector(one.transform.position.x, one.transform.position.z, 0f) && IsUnmarkedHuman(one)
                && NativeEncounterStripper.Current?.IsRemoved(one) != true).ToList();
            string names = string.Join(", ", strangers.Select(DescribeStranger).ToArray());
            foreach (Character stranger in strangers)
                RemoveStranger(stranger);
            _diagnostics?.RecordCheck("encounters", "unmarked_humans", strangers.Count == 0,
                strangers.Count + (strangers.Count > 0 ? " removed: " + names : string.Empty));
        }

        private static bool IsUnmarkedHuman(Character character)
        {
            if (!character.alive || character.dying || character.npc != null || character.GetComponent<global::NPC>() != null
                || character.isNightTrader || TeamMate.Of(character) != null || !NativeEncounterStripper.IsHuman(character))
                return false;
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            return identity == null || (!identity.IsOutsider && !identity.IsTeammate && !FactionStandingPolicy.IsKnownFaction(identity.FactionId));
        }

        private static string DescribeStranger(Character character)
        {
            NativeEncounterStripper.Site site = NativeEncounterStripper.Current?.SiteOf(character.transform);
            RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
            return character.name + " at " + (site != null ? site.Info.Id : "open ground") + (identity != null ? " (" + identity.EncounterId + ")" : string.Empty);
        }

        private static void RemoveStranger(Character character)
        {
            global::CharacterSpawner spawner = Singleton<global::CharacterSpawner>.Instance;
            if (spawner != null)
                spawner.spawnedCharacters.Remove(character.gameObject);
            character.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(character.gameObject);
        }

        private void CleanupLandmarks()
        {
            _sitePlan = new List<SiteEncounter>();
            Strangers.Clear();
            _placedAt.Clear();
            _resident = null;
            _residentSite = null;
            _rousedBy.Clear();
        }

        // ---- What stands where ----

        private void NoteSite(EncounterSite site)
        {
            foreach (Character character in _lastGroup)
                _placedAt[character] = site;
        }

        /// <summary>After deployment, next to the plan: everyone who really is at a site, whoever put him there.</summary>
        internal void LogOccupiedSites(long sessionGenerationId)
        {
            NativeEncounterStripper stripper = NativeEncounterStripper.Current;
            if (sessionGenerationId != _sessionId || _sector == null || stripper == null)
                return;
            Dictionary<EncounterSite, List<string>> found = new Dictionary<EncounterSite, List<string>>();
            foreach (Character character in Resources.FindObjectsOfTypeAll<Character>())
            {
                if (character == null || !character.gameObject.scene.IsValid() || !character.alive || character.dying || character.dummy || character.fakeCharacter
                    || character.npc != null || character.GetComponent<global::NPC>() != null || TeamMate.Of(character) != null || stripper.IsRemoved(character))
                    continue;
                RaidEncounterIdentity identity = character.GetComponent<RaidEncounterIdentity>();
                NativeEncounterStripper.Site native = stripper.SiteOf(character.transform);
                bool isResident = native != null && native.Residents.Contains(character);
                if (identity == null && !isResident && character.faction == global::Faction.animalPassive)
                    continue;
                EncounterSite site;
                if (!_placedAt.TryGetValue(character, out site))
                {
                    if (identity != null && !identity.IsResident && identity.EncounterId != EncounterPatches.BansheeBroodId
                        && (identity.Origin == EncounterOrigin.HvtBoss || identity.Origin == EncounterOrigin.HvtGuard))
                        site = _sitePlan.Find(entry => entry.Kind == SiteEncounterKind.Hvt)?.Site;
                    site = site ?? (native ?? stripper.SiteAt(character.transform.position))?.Info;
                }

                if (site == null)
                    continue;
                List<string> sources;
                if (!found.TryGetValue(site, out sources))
                    found[site] = sources = new List<string>();
                sources.Add(isResident ? "resident" : native != null ? "native" : identity == null ? "ambient"
                    : identity.IsOutsider && identity.Origin == EncounterOrigin.DaytimePatrol && !_placedAt.ContainsKey(character) ? "Outsider" : identity.Origin.ToString());
            }

            _diagnostics?.RecordCheck("encounters", "sites_occupied", true, LandmarkEncounterPolicy.DescribeOccupancy(_sitePlan, found));
        }

        // ---- The Sow's pigs ----

        /// <summary>
        /// The pigs at the resident boss's place go for the player, as they do in the game when he hits it himself. The
        /// game's own event is left alone: it also sets a story flag.
        /// </summary>
        internal void RouseHerd(string cause)
        {
            if (_residentSite == null || !RaidWorldUtil.IsPlayerAlive() || !_rousedBy.Add(cause))
                return;
            int roused = 0;
            foreach (Character pig in _residentSite.Residents)
            {
                if (pig == null || pig == _resident || !pig.alive || pig.dying
                    || (pig.aggressiveness == global::Aggressiveness.attackOnSight && pig.behaviour == Character.Behaviour.chasingTarget))
                    continue;
                pig.aggressive = true;
                pig.aggressiveness = global::Aggressiveness.attackOnSight;
                pig.ignoreMe = false;
                // The others come once the world grid wakes them and they see him.
                if (pig.gameObject.activeInHierarchy)
                    pig.attackPlayer();
                roused++;
            }

            _diagnostics?.RecordCheck("encounters", "herd_roused", true, cause + ", " + roused + " pigs");
        }
    }
}
