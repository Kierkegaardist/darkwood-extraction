using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Aggressiveness = global::Aggressiveness;
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using Core = global::Core;
    using CullableObject = global::CullableObject;
    using EventTriggers = global::EventTriggers;
    using GameEvents = global::GameEvents;
    using NPC = global::NPC;
    using Player = global::Player;
    using Waypoint = global::Waypoint;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Fills the sector with patrols and compound defenders at the start of a raid and puts one named boss at a
    /// landmark. Nothing respawns, so every kill and every drop of the day is finite.
    /// </summary>
    public sealed partial class EncounterDirector : IEncounterDirector
    {
        private const int SeedSalt = 0x454E4354;
        private const int HvtKeySeedSalt = 0x4856544B;
        internal const string HvtOwner = "hvt";
        private const float SectorInset = -150f;
        private const float MinPatrolDistanceFromSpawn = 1300f;
        private const float MinGroupSeparation = 1300f;
        private const float RelaxedGroupSeparation = 600f;
        private const float MinHvtDistanceFromSpawn = 1300f;
        private const float MinHvtDistanceRelaxed = 800f;

        /// <summary>Beyond sight range (450-600), but well inside the 1000 a patrol wanders from its post.</summary>
        private const float ClashMinDistance = 650f;
        private const float ClashMaxDistance = 850f;

        internal const string DryMeadowSector = "dry_meadow";
        internal const string OldWoodsSector = "old_woods";
        internal const string SwampSectorId = "swamp";
        private const string ConvoyGroupId = "convoy/0";
        private const int ConvoySize = 3;
        private const string CampFirePrefabPath = "Prefabs/Particles/fire_flamesV2_campFire";
        private const string CampLoopId = "fire_loop_01";
        private static readonly Color CampGlow = new Color(1f, 0.62f, 0.26f, 1f);

        /// <summary>The boss never camps on an exit.</summary>
        private const float MinHvtDistanceFromExtracts = 500f;
        private const int HvtPostsPerLandmark = 3;

        // Compound defenders stand close enough to their landmark to be met on the way in.
        private const float MinPoiPostRadius = 150f;
        private const float MaxPoiPostRadius = 750f;
        private const float MinPoiDistanceFromSpawn = 1100f;
        private const float MinPoiDistanceFromExtracts = 450f;
        private const float MinPoiDistanceFromHvt = 500f;
        private const int PoiPostTries = 12;

        private const float MinOpenGroundRadius = 5000f;
        private const float OpenGroundSpanFactor = 0.65f;
        private const float LargeSectorSpan = 12000f;
        private const int DeepSectorTriesPerRing = 6;
        internal const string DeepSectorName = "DEEP SECTOR";

        /// <summary>Outer radii for the last-resort search, near to far, so small sectors do not waste their attempts.</summary>
        private float[] DeepSectorRings
        {
            get
            {
                float span = _sector.SectorSpan;
                return span > LargeSectorSpan
                    ? new[] { 4000f, 8000f, Mathf.Max(14000f, span) }
                    : new[] { 3000f, 6000f, 14000f };
            }
        }

        /// <summary>Keeps group members from standing inside each other.</summary>
        private const float MinMemberSpacing = 60f;

        /// <summary>Character.init runs a frame after spawning and has to finish before the world grid may hide it.</summary>
        private const float CullingDelaySeconds = 1f;

        /// <summary>Neutral guards warn a player on their turf, then turn hostile once the grace period runs out.</summary>
        private const float TerritorialPollIntervalSeconds = 0.25f;
        private const float TerritorialWarnRadius = 320f;

        /// <summary>This close, a wall in between no longer hides the player.</summary>
        private const float TerritorialInnerRadius = 210f;
        private const float TerritorialLeaveRadius = 400f;
        private const float TerritorialGraceSeconds = 4.0f;
        private const float LastWarningAfter = 0.55f;
        private const float TerritorialToastCooldown = 3.5f;
        internal const int WallLayerMask = 1 << 15;
        private const float MinSummonChaseSpeed = 6f;

        internal static readonly string[] CompassNames =
        {
            "NORTH", "NORTH-EAST", "EAST", "SOUTH-EAST", "SOUTH", "SOUTH-WEST", "WEST", "NORTH-WEST"
        };

        // Patrol routes: a few stops at landmarks and back to the start.
        private const int RouteStops = 3;
        private const int RouteTries = 6;
        private const float MinRouteLeg = 900f;
        private const float MaxRouteLeg = 7000f;
        private const float RouteDistanceFromSpawn = 800f;
        private const float RouteDistanceFromHvt = 600f;

        // Scavengers go from container to container instead.
        private const int ScavengeStops = 8;
        private const int ScavengeTries = 22;
        private const int ContainersPerStop = 4;
        /// <summary>The rest of the sector's containers is always left for the player.</summary>
        private const float ScavengeShare = 0.4f;
        private const int SpotsPerContainer = 8;
        private static readonly float[] SearchSpotRadii = { 55f, 70f, 90f };

        // Haulers carry loads from a field stash to an exit.
        private const string HaulerGroupId = "haulers/0";
        private const int HaulerSeedSalt = 0x4841554C;
        private const int HaulerLoads = 4;
        private const float HaulWorkSeconds = 12f;
        private const float MinHaulDistance = 1500f;
        private const int HaulStartTries = 3;
        private const float MaxHaulLeg = 12000f;

        // Errands: to gunfire, a radio cache or an exit.
        private const int ErrandTries = 4;
        private static readonly float[] ErrandGoalRadii = { 0f, 100f, 180f, 280f };

        private const string CampGroupId = "camp/0";
        private const string HunterGroupId = "hunters/0";
        private const int CampSeedSalt = 0x43414D50;
        private const int HunterCrewSize = 3;
        private const int MaxHunts = 3;
        internal const float HunterDamageShare = 0.5f;
        private const int CampTries = 60;
        /// <summary>Nothing may stand around the fire itself, and as little as possible among the tents.</summary>
        private const float CampCoreRadius = 210f;
        private const float CampClearRadius = 380f;
        private const float OutlineStep = 90f;
        /// <summary>Half the length. Whatever is longer borders the map.</summary>
        private const float OutlineLimit = 2500f;

        /// <summary>A human patrol that gets a route once everyone is placed.</summary>
        private sealed class WalkingGroup
        {
            public GroupSite Site;
            public List<Character> Members;
            public string Label;
            public bool IsConvoy;
        }

        private sealed class GroupSite
        {
            public Vector3 Center;
            public bool IsHuman;
            public string SideId = string.Empty;
            /// <summary>The landmark it guards, or empty.</summary>
            public string LandmarkId = string.Empty;
        }

        private readonly IRaidDropService _drops;
        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Character> _owned = new List<Character>();
        private readonly List<Character> _awaitingCulling = new List<Character>();
        private readonly List<Character> _trackedFactionCharacters = new List<Character>();
        private readonly Dictionary<string, int> _initialFactionStanding = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _provokedFactions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _visitingRivals = new List<string>();
        private readonly Dictionary<string, float> _territorialTimers = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The game time at which each faction may show its next warning toast.</summary>
        private readonly Dictionary<string, float> _territorialToastCooldowns = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warnedFactions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _countedSpawns = new HashSet<string>(StringComparer.Ordinal);

        private readonly List<WalkingGroup> _walkingGroups = new List<WalkingGroup>();
        private readonly HashSet<GroupSite> _clashingSites = new HashSet<GroupSite>();
        /// <summary>The patrols that attack a contested area, and who stands there.</summary>
        private readonly Dictionary<GroupSite, GroupSite> _frontSites = new Dictionary<GroupSite, GroupSite>();
        private readonly PatrolWalker _patrols;
        private readonly WoundedRetreat _wounded = new WoundedRetreat();
        private bool _nightCalled;
        private List<Character> _lastGroup = new List<Character>();
        /// <summary>Mutants of this raid that no patrol is waiting for.</summary>
        private readonly List<List<Character>> _freePacks = new List<List<Character>>();
        private readonly Dictionary<GroupSite, List<Character>> _mutantPatrols = new Dictionary<GroupSite, List<Character>>();
        private List<GroupSite> _sites = new List<GroupSite>();
        private RaidCamp _camp;
        private const float ScoutMarkSpacing = 350f;
        private readonly List<GameObject> _scoutMarks = new List<GameObject>();

        private string _homeFactionId = string.Empty;

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private System.Random _rng;
        private long _sessionId;
        private int _worldSeed;
        private int _nextSpawnNumber;
        private float _cullingTimer;
        private float _territorialPollTimer;
        private GameObject _hvtCamp;
        private AudioObject _hvtCampLoop;
        private bool _hasHvtPosition;
        private Vector3 _hvtPosition;

        /// <summary>Separate from _rng, so the key roll never shifts an encounter. Null once the roll was made.</summary>
        private System.Random _hvtKeyRng;

        public EncounterDirector(IRaidDropService dropService, IDiagnosticsService diagnostics)
        {
            _drops = dropService;
            _diagnostics = diagnostics;
            _patrols = new PatrolWalker(diagnostics);
            _patrols.SetPlanner(PlanErrand);
            HvtIntel = new HvtIntelState();
            CapturedFacts = new CapturedRaidFacts();
        }

        public HvtIntelState HvtIntel { get; private set; }
        public CapturedRaidFacts CapturedFacts { get; private set; }

        /// <summary>True when the raid's boss stands at a reachable post, or when the raid has no boss.</summary>
        public bool HvtPlaced { get; private set; }

        /// <summary>
        /// The landmark the boss lives at, even when another owner holds its reservation. Empty without one.
        /// </summary>
        internal string HvtLandmarkId { get; private set; } = string.Empty;

        /// <summary>The boss's actual post, not its landmark.</summary>
        public bool TryGetHvtPosition(out float x, out float y, out float z)
        {
            x = _hvtPosition.x;
            y = _hvtPosition.y;
            z = _hvtPosition.z;
            return _hasHvtPosition;
        }

        public int ActiveDaytimeCount
        {
            get
            {
                int alive = 0;
                foreach (Character character in _owned)
                {
                    if (character != null && character.alive)
                        alive++;
                }

                return alive;
            }
        }

        public void InitializeForSession(
            long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations)
        {
            Cleanup();
            if (raid == null || sector == null)
                return;

            _sessionId = sessionGenerationId;
            _worldSeed = worldSeed;
            _raid = raid;
            _sector = sector;
            _rng = new System.Random(worldSeed ^ SeedSalt);
            _hvtKeyRng = new System.Random(worldSeed ^ HvtKeySeedSalt);
            InitFactionState(raid, worldSeed);
            InitTerritory();
            CapturedFacts.SectorId = raid.SectorId ?? string.Empty;
            RaidPeople.Begin(PluginServices.Coordinator?.CurrentProfile?.Population, PluginServices.Coordinator?.CurrentProfile?.War, CapturedFacts, worldSeed, ChiefsElsewhere(raid));
            _escort = DiplomacyPolicy.Escort(PluginServices.Coordinator?.CurrentProfile, raid).Select(p => RaidPeople.Reserve(p.Id)).Where(p => p != null).ToList();
            ReserveChief();
            PlanAvengers(worldSeed);
            HvtPlaced = raid.HvtBoss == null || !raid.HvtBoss.Enabled;

            Vector3 spawn;
            if (!RaidWorldUtil.TryGetPlayerPosition(out spawn) || AstarPath.active == null || Singleton<CharacterSpawner>.Instance == null)
            {
                _diagnostics?.RecordCheck("encounters", "initialized", false, "player, pathfinding or character spawner missing");
                return;
            }

            // Nothing here throws. A missing patrol only makes the raid easier; for a missing boss the coordinator
            // decides, by HvtPlaced.
            using (new UnityRandomScope(worldSeed ^ SeedSalt))
            {
                List<GroupSite> sites = new List<GroupSite>();
                _sites = sites;
                try
                {
                    SpawnHvt(spawn, reservations, sites);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: placing the boss failed: " + ex);
                }

                try
                {
                    AdoptResidentBoss();
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: preparing the resident boss failed: " + ex);
                }

                try
                {
                    PlanSites(worldSeed);
                    BuildOutposts(spawn, worldSeed);
                    SpawnPoiDefenders(spawn, sites);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: placing compound defenders failed: " + ex);
                }

                try
                {
                    SpawnPatrols(spawn, sites);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: placing patrols failed: " + ex);
                }

                // Last, so that it never shifts the random stream of the ordinary groups.
                try
                {
                    SpawnConvoy(spawn, sites);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: placing the convoy failed: " + ex);
                }

                try
                {
                    PlanRoutes(spawn);
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogError("Encounters: planning patrol routes failed: " + ex);
                }
            }
        }

        public void Tick(long sessionGenerationId, LightPhase lightPhase, float deltaTime)
        {
            if (_raid == null || sessionGenerationId != _sessionId || deltaTime <= 0f)
                return;

            if (_awaitingCulling.Count > 0)
            {
                _cullingTimer += deltaTime;
                if (_cullingTimer >= CullingDelaySeconds)
                {
                    foreach (Character character in _awaitingCulling)
                        RegisterForCulling(character);
                    _awaitingCulling.Clear();
                }
            }
            else
            {
                _patrols.Tick(deltaTime);
                _camp?.Tick(deltaTime);
                TickOutposts(deltaTime);
            }

            if (lightPhase == LightPhase.Night && !_nightCalled)
            {
                _nightCalled = true;
                List<Vector3> exits = new List<Vector3>();
                if (PluginServices.Extracts != null && PluginServices.Extracts.Points != null)
                {
                    foreach (ExtractionPointInfo point in PluginServices.Extracts.Points)
                        exits.Add(new Vector3(point.WorldX, 0f, point.WorldZ));
                }

                _patrols.BeginNight(exits);
                _baseLife?.BeginNight();
            }

            _wounded.Tick(deltaTime, _trackedFactionCharacters);
            TickOutsiders(deltaTime);
            TickAvengers(deltaTime);
            TickTalk(deltaTime);
            if (_raid.IsBase)
                TickBase(deltaTime);
            else
                TickTerritorialWarnings(deltaTime);
            TickTerritory(deltaTime);
            TickStrangers();
        }

        internal static void ReportGunfire(Vector3 position, float loudness)
        {
            if (PluginServices.IsInExtractionRun)
                (PluginServices.Encounters as EncounterDirector)?._patrols.HearGunfire(position, loudness);
        }

        internal void AddRadioSite(PatrolWalker.RadioSite site)
        {
            _patrols.AddRadioSite(site);
        }

        /// <summary>There and back. The goal is the walkable place it really leads to. Goes on until the plan is ready.</summary>
        private IEnumerator PlanErrand(Vector3 from, Vector3 to, float maxLength, PatrolWalker.ErrandPlan plan)
        {
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            if (sector == null)
                yield break;
            int tries = ErrandTries;
            float y = Core.getYpos(PosType.character, false);
            foreach (float radius in ErrandGoalRadii)
            {
                for (int i = 0; i < (radius > 0f ? 8 : 1) && tries > 0; i++)
                {
                    float angle = i * Mathf.PI / 4f;
                    Vector3 spot = new Vector3(to.x + Mathf.Cos(angle) * radius, y, to.z + Mathf.Sin(angle) * radius);
                    if (!sector.IsPointInSector(spot.x, spot.z, 0f) || !Core.isPointWalkable(spot) || BiomeRaidSector.IsWater(spot))
                        continue;
                    tries--;
                    BiomeRaidSector.WayQuery query = sector.BeginFindPath(from, spot, BiomeRaidSector.UnlockedWayTags);
                    while (!query.Poll())
                        yield return null;
                    if (!query.Found || query.Length > maxLength)
                        continue;
                    plan.Goal = query.Points[query.Points.Count - 1];
                    plan.Route = PatrolRoute.ThereAndBack(query.Points.ConvertAll(point => new KeyValuePair<float, float>(point.x, point.z)));
                    yield break;
                }
            }
        }

        private void TickTerritorialWarnings(float deltaTime)
        {
            _territorialPollTimer += deltaTime;
            if (_territorialPollTimer < TerritorialPollIntervalSeconds)
                return;
            float elapsed = _territorialPollTimer;
            _territorialPollTimer = 0f;

            if (!RaidWorldUtil.IsPlayerAlive() || !RaidWorldUtil.TryGetPlayerPosition(out var playerPos))
                return;

            for (int i = 0; i < FactionStandingPolicy.All.Count; i++)
                TickFactionTerritory(FactionStandingPolicy.All[i], playerPos, elapsed);
        }

        private void TickFactionTerritory(FactionDescriptor faction, Vector3 playerPos, float elapsed)
        {
            string factionId = faction.FactionId;
            if (GetLiveStance(factionId) != FactionStance.Neutral)
            {
                ClearTerritorialWarning(factionId);
                return;
            }

            float closestDistance = float.PositiveInfinity;
            float closestIntrusion = float.PositiveInfinity;
            Vector3 closestGuardPos = Vector3.zero;
            Character closestGuard = null;
            HashSet<string> vouched = GroupsWithFriends(factionId);
            foreach (Character ch in _trackedFactionCharacters)
            {
                if (ch == null || !ch.alive || ch.dying || !ch.gameObject.activeInHierarchy)
                    continue;
                RaidEncounterIdentity id = ch.GetComponent<RaidEncounterIdentity>();
                if (id == null || !IsTerritorial(id.Origin) || !string.Equals(id.FactionId, factionId, StringComparison.OrdinalIgnoreCase) || vouched.Contains(id.EncounterId))
                    continue;

                Vector3 guardPos = ch.transform.position;
                float dist = RaidWorldUtil.FlatDistance(playerPos, guardPos);
                closestDistance = Mathf.Min(closestDistance, dist);
                if (dist > TerritorialWarnRadius || dist >= closestIntrusion)
                    continue;
                if (dist <= TerritorialInnerRadius || !Physics.Linecast(playerPos, guardPos, WallLayerMask))
                {
                    closestIntrusion = dist;
                    closestGuardPos = guardPos;
                    closestGuard = ch;
                }
            }

            if (closestIntrusion <= TerritorialWarnRadius)
            {
                _territorialToastCooldowns.TryGetValue(factionId, out var nextToastAt);
                if (_warnedFactions.Add(factionId) && Time.time >= nextToastAt)
                {
                    _territorialToastCooldowns[factionId] = Time.time + TerritorialToastCooldown;
                    PersonSpeech.Say(closestGuard, PersonSpeech.BackOff);
                }

                _territorialTimers.TryGetValue(factionId, out var intruded);
                if (intruded < TerritorialGraceSeconds * LastWarningAfter && intruded + elapsed >= TerritorialGraceSeconds * LastWarningAfter)
                    PersonSpeech.Say(closestGuard, PersonSpeech.LastWarning);
                intruded += elapsed;
                _territorialTimers[factionId] = intruded;
                // Provoking also clears the warning.
                if (intruded < TerritorialGraceSeconds)
                    return;
                PersonSpeech.Say(closestGuard, PersonSpeech.Attack);
                ProvokeFaction(factionId, "TRESPASSED", closestGuardPos, 900f);
            }
            else if (closestDistance > TerritorialLeaveRadius)
            {
                ClearTerritorialWarning(factionId);
                _territorialToastCooldowns.Remove(factionId);
            }
        }

        /// <summary>A friend of the player's speaks for him: his group lets him stay.</summary>
        private HashSet<string> GroupsWithFriends(string factionId)
        {
            HashSet<string> groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (Character one in _trackedFactionCharacters)
            {
                RaidEncounterIdentity id = one != null && one.alive && !one.dying ? one.GetComponent<RaidEncounterIdentity>() : null;
                if (id != null && id.IsFriend && !id.HasGrudge && !string.IsNullOrEmpty(id.EncounterId) && string.Equals(id.FactionId, factionId, StringComparison.OrdinalIgnoreCase))
                    groups.Add(id.EncounterId);
            }

            return groups;
        }

        /// <summary>Groups that hold a place. Patrols on the open road have no turf to defend.</summary>
        private static bool IsTerritorial(EncounterOrigin origin)
        {
            return origin == EncounterOrigin.PoiDefender || origin == EncounterOrigin.FieldCacheGuard || origin == EncounterOrigin.TransmissionGuard
                || origin == EncounterOrigin.LandmarkEncounter;
        }

        private void ClearTerritorialWarning(string factionId)
        {
            _territorialTimers.Remove(factionId);
            _warnedFactions.Remove(factionId);
        }

        private void ResetTerritorialState()
        {
            _territorialTimers.Clear();
            _territorialToastCooldowns.Clear();
            _warnedFactions.Clear();
            _territorialPollTimer = 0f;
        }

        internal void DescribePatrols(System.Text.StringBuilder text)
        {
            _patrols.Describe(text);
            _camp?.Describe(text);
        }

        public void Cleanup()
        {
            _patrols.Cleanup();
            _wounded.Cleanup();
            CleanupOutsiders();
            CleanupLandmarks();
            RaidPeople.End();
            CleanupTerritory();
            CleanupBase();
            _nightCalled = false;
            _walkingGroups.Clear();
            foreach (GameObject mark in _scoutMarks)
            {
                if (mark == null)
                    continue;
                RaidWorldUtil.RemoveMapPin(mark.GetComponentInChildren<MapElement>());
                UnityEngine.Object.Destroy(mark);
            }

            _scoutMarks.Clear();
            _camp?.Remove();
            RemoveOutposts();
            _camp = null;
            _freePacks.Clear();
            _mutantPatrols.Clear();
            _sites = new List<GroupSite>();
            _clashingSites.Clear();
            _frontSites.Clear();
            _lastGroup = new List<Character>();
            CharacterSpawner spawner = Singleton<CharacterSpawner>.Instance;
            foreach (Character character in _owned)
            {
                if (character == null)
                    continue;
                if (spawner != null)
                    spawner.spawnedCharacters.Remove(character.gameObject);
                UnityEngine.Object.Destroy(character.gameObject);
            }

            _owned.Clear();
            ResetAvengers();
            _awaitingCulling.Clear();
            _trackedFactionCharacters.Clear();
            _initialFactionStanding.Clear();
            _provokedFactions.Clear();
            _visitingRivals.Clear();
            ResetTerritorialState();
            _homeFactionId = string.Empty;
            _countedSpawns.Clear();
            _drops?.Cleanup();
            RemoveHvtCamp();
            ArmedScavConfigurator.Cleanup();
            _raid = null;
            _sector = null;
            _rng = null;
            _hvtKeyRng = null;
            _hasHvtPosition = false;
            _hvtPosition = Vector3.zero;
            _bosses.Clear();
            _sessionId = 0;
            _nextSpawnNumber = 0;
            _cullingTimer = 0f;
            HvtPlaced = false;
            HvtLandmarkId = string.Empty;
            // New objects, so a caller still holding the old facts keeps the finished raid's numbers.
            HvtIntel = new HvtIntelState();
            CapturedFacts = new CapturedRaidFacts();
        }

        /// <summary>Called once per death by the die2 patch. Also covers transmission guards and night pursuers.</summary>
        internal void OnTerminalDeath(RaidEncounterIdentity identity, bool creditedToPlayer)
        {
            if (identity == null || _raid == null || identity.SessionGenerationId != _sessionId || !_countedSpawns.Add(identity.SpawnId))
                return;
            RaidPeople.MarkDead(identity);
            NoteLoss(identity);
            NoteBossDeath(identity);
            // A killing blow never gets as far as the game's own event.
            if (identity.IsResident)
                RouseHerd("death");

            if (identity.IsHvt)
            {
                HvtIntel.Defeated = true;
                HvtIntel.Active = false;
                _diagnostics?.LogInfo("Encounters: " + identity.HvtName + " is dead" + (creditedToPlayer ? "." : ", but not by the player."));
            }

            if (!creditedToPlayer)
            {
                NoteAllyKill(identity);
                return;
            }

            NoteChiefDeath(identity);
            if (identity.IsLeader)
                _leaderBeaten = true;
            CountPlayerKill(identity.CategoryTag);
            NoteAreaKill(identity);
            if (!string.IsNullOrEmpty(identity.BossId))
                CapturedFacts.BossesDefeated.Add(identity.BossId);
            if (identity.IsHvt)
            {
                CapturedFacts.HvtDefeated = true;
                CapturedFacts.HvtName = identity.HvtName;
            }

            // Their dogs are no members.
            if (!string.IsNullOrEmpty(identity.FactionId) && identity.CategoryTag != RaidEncounterIdentity.MutantCategory && !IsPrivateFight(identity))
            {
                var descriptor = FactionStandingPolicy.Find(identity.FactionId);
                if (descriptor != null)
                {
                    CapturedFacts.FactionKills.TryGetValue(descriptor.FactionId, out var prev);
                    CapturedFacts.FactionKills[descriptor.FactionId] = prev + 1;

                    bool wasHostile = IsFactionHostile(descriptor.FactionId);
                    ProvokeFaction(descriptor.FactionId, "MEMBER KILLED", null, 0f, false);
                    var rival = FactionStandingPolicy.Find(FactionStandingPolicy.RivalOf(descriptor.FactionId));
                    bool killedRival = rival != null
                        && CapturedFacts.FactionKills.TryGetValue(rival.FactionId, out var rk) && rk > 0;
                    string bountyHint = rival != null && !killedRival ? "  \u2022  " + rival.ShortName + " BOUNTY ON EXTRACT" : string.Empty;
                    string toast = wasHostile
                        ? descriptor.ShortName + " -1" + bountyHint
                        : descriptor.DisplayName + " HOSTILE (-1)" + bountyHint;
                    PluginServices.Coordinator?.NotifyContractToast(toast);
                }
            }
        }

        public bool IsFactionHostile(string factionId)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (descriptor == null)
                return true;
            return _provokedFactions.Contains(descriptor.FactionId) || GetInitialStanding(descriptor.FactionId) < 0;
        }

        public FactionStance GetLiveStance(string factionId)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (descriptor == null)
                return FactionStance.Hostile;
            return _provokedFactions.Contains(descriptor.FactionId)
                ? FactionStance.Hostile
                : FactionStandingPolicy.GetStance(GetInitialStanding(descriptor.FactionId));
        }

        public void RegisterFactionCharacter(Character character)
        {
            if (character != null && !_trackedFactionCharacters.Contains(character))
                _trackedFactionCharacters.Add(character);
        }

        public IReadOnlyList<Character> GetTrackedFactionCharacters()
        {
            return _trackedFactionCharacters;
        }

        public void ProvokeFaction(string factionId, string reason, Vector3? alertOrigin = null, float alertRadius = 850f)
        {
            ProvokeFaction(factionId, reason, alertOrigin, alertRadius, true);
        }

        private void ProvokeFaction(string factionId, string reason, Vector3? alertOrigin, float alertRadius, bool showToast)
        {
            var descriptor = FactionStandingPolicy.Find(factionId);
            if (descriptor == null)
                return;
            bool newlyProvoked = _provokedFactions.Add(descriptor.FactionId);
            if (newlyProvoked)
                _diagnostics?.LogInfo("Encounters: " + descriptor.ShortName + " hostile, " + reason + ".");
            ClearTerritorialWarning(descriptor.FactionId);
            bool wasPeaceful = GetInitialStanding(descriptor.FactionId) >= 0;
            Transform playerTransform = Player.Instance != null ? Player.Instance.transform : null;
            for (int i = _trackedFactionCharacters.Count - 1; i >= 0; i--)
            {
                Character ch = _trackedFactionCharacters[i];
                if (ch == null)
                {
                    _trackedFactionCharacters.RemoveAt(i);
                    continue;
                }
                RaidEncounterIdentity id = ch.GetComponent<RaidEncounterIdentity>();
                if (id == null || !string.Equals(id.FactionId, descriptor.FactionId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (id.IsFriend)
                    continue;
                bool shouldAlert = alertOrigin.HasValue && ch.gameObject.activeInHierarchy
                    && RaidWorldUtil.FlatDistance(ch.transform.position, alertOrigin.Value) <= alertRadius;
                FactionCombatAdapter.SetHostileToPlayer(ch, shouldAlert, playerTransform);
            }
            if (showToast && newlyProvoked && wasPeaceful)
                PluginServices.Coordinator?.NotifyContractToast(descriptor.DisplayName + " ARE NOW HOSTILE (" + reason + ")");
        }

        private void InitFactionState(RaidDefinition raid, int worldSeed)
        {
            _initialFactionStanding.Clear();
            _provokedFactions.Clear();
            _visitingRivals.Clear();
            ResetTerritorialState();
            _homeFactionId = FactionStandingPolicy.HomeFactionForSector(raid.SectorId, PluginServices.Catalog);

            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            for (int i = 0; i < FactionStandingPolicy.All.Count; i++)
            {
                string id = FactionStandingPolicy.All[i].FactionId;
                _initialFactionStanding[id] = profile?.FactionStanding != null && profile.FactionStanding.Count > 0
                    ? FactionStandingPolicy.GetFieldStanding(profile, id)
                    : FactionStandingPolicy.DefaultStandingFor(id);
            }

            if (raid.RivalFactionIds != null)
            {
                foreach (string rival in raid.RivalFactionIds)
                {
                    var desc = FactionStandingPolicy.Find(rival);
                    if (desc == null || string.Equals(desc.FactionId, _homeFactionId, StringComparison.OrdinalIgnoreCase)
                        || _visitingRivals.Exists(r => string.Equals(r, desc.FactionId, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    _visitingRivals.Add(desc.FactionId);
                }
            }
            if (_visitingRivals.Count > 1)
                RaidWorldUtil.Shuffle(_visitingRivals, new System.Random(worldSeed ^ 0x5249564C));
        }

        private int GetInitialStanding(string factionId)
        {
            return _initialFactionStanding.TryGetValue(factionId, out var standing) ? standing : 0;
        }

        private string PickPatrolFaction(int scavIndex)
        {
            if (string.IsNullOrEmpty(_homeFactionId) || _visitingRivals.Count == 0)
                return _homeFactionId;
            if (scavIndex == 1)
                return _visitingRivals[0];
            if (scavIndex == 3)
                return _visitingRivals.Count > 1 ? _visitingRivals[1] : _visitingRivals[0];
            return _homeFactionId;
        }

        /// <summary>
        /// Rolls once per raid whether the dead boss carried a vault key, and puts it into its salvage pouch. One draw
        /// decides between this sector's key, the next sector's and none, so there is never more than one.
        /// </summary>
        internal void TryDropHvtKey(RaidEncounterIdentity identity)
        {
            if (identity == null || !identity.IsHvt || _raid == null || identity.SessionGenerationId != _sessionId || _hvtKeyRng == null)
                return;

            double roll = _hvtKeyRng.NextDouble();
            _hvtKeyRng = null;
            KeyDropConfig keys = _raid.KeyDrops;
            if (keys == null)
                return;

            float ownChance = Mathf.Max(0f, keys.HvtOwnKeyChance);
            string typeId = roll < ownChance ? keys.OwnSectorKeyTypeId
                : roll < ownChance + Mathf.Max(0f, keys.HvtNextKeyChance) ? keys.NextSectorKeyTypeId
                : string.Empty;
            if (string.IsNullOrEmpty(typeId))
                return;

            EncounterDropService drops = _drops as EncounterDropService;
            if (drops != null && drops.TryAddBonusItemToLastPouch(identity.SpawnId, typeId))
                _diagnostics?.LogInfo("Encounters: " + identity.HvtName + " dropped '" + typeId + "'.");
            else
                _diagnostics?.LogWarning("Encounters: key '" + typeId + "' of " + identity.HvtName + " could not be placed.");
        }

        /// <summary>The part only this boss has, with the rest of what he leaves.</summary>
        internal void DropBossPart(RaidEncounterIdentity identity, Vector3 at)
        {
            if (identity == null || string.IsNullOrEmpty(identity.BossId) || _raid == null || identity.SessionGenerationId != _sessionId)
                return;
            WeaponPart part = BossPartPolicy.Roll(PluginServices.Catalog?.WeaponParts, PluginServices.CampaignStore?.Current, identity.BossId, UnityEngine.Random.value);
            if (part == null || CapturedFacts.BossPartsLeft.Contains(part.PartId))
                return;
            EncounterDropService drops = _drops as EncounterDropService;
            if (drops != null && drops.AddToRemains(_sessionId, identity.SpawnId, new SerializedItem { InstanceId = Guid.NewGuid().ToString("N"), TypeId = part.ItemTypeId, Amount = 1, Durability = -1f, Origin = ItemOrigin.FoundInRaid }, at))
            {
                CapturedFacts.BossPartsLeft.Add(part.PartId);
                _diagnostics?.LogInfo("Encounters: boss '" + identity.BossId + "' left '" + part.PartId + "'.");
            }
            else
                _diagnostics?.LogWarning("Encounters: part '" + part.PartId + "' of boss '" + identity.BossId + "' could not be placed.");
        }

        /// <summary>Credits a native enemy, one without an identity, that the player killed. Counts each only once.</summary>
        internal void OnAmbientPlayerKill(long sessionGenerationId, int instanceId, string categoryTag)
        {
            if (_raid == null || sessionGenerationId != _sessionId || !_countedSpawns.Add("ambient:" + instanceId))
                return;
            CountPlayerKill(categoryTag);
        }

        private void CountPlayerKill(string categoryTag)
        {
            CapturedRaidFacts facts = CapturedFacts;
            facts.PlayerAttributedKills++;
            if (categoryTag == RaidEncounterIdentity.ScavCategory)
                facts.ScavKills++;
            else
                facts.MutantKills++;

            int previous;
            facts.KillsByCategory.TryGetValue(categoryTag, out previous);
            facts.KillsByCategory[categoryTag] = previous + 1;
        }

        // ---- Boss ----

        private void SpawnHvt(Vector3 spawn, ILandmarkReservationRegistry reservations, List<GroupSite> sites)
        {
            HvtBossConfig config = _raid.HvtBoss;
            if (config == null || !config.Enabled || string.IsNullOrEmpty(config.BossPrefab))
                return;

            List<string> landmarks = OrderHvtLandmarks(config, spawn);
            // A landmark of his own first. In a small sector he may share one, since the post keeps clear of every exit.
            foreach (bool shared in new[] { false, true })
            {
                foreach (string landmark in landmarks)
                {
                    float x, y, z;
                    bool reserved = reservations != null && reservations.IsReserved(landmark);
                    if (reserved != shared || !_sector.TryGetLandmarkPosition(landmark, out x, out y, out z))
                        continue;

                    Vector3 landmarkPosition = new Vector3(x, 0f, z);
                    Vector3 post;
                    Character boss;
                    if (!TryFindHvtPost(landmarkPosition, 200f, 900f, spawn, HvtPostsPerLandmark, out post)
                        || !TrySpawnBoss(config, post, out boss))
                        continue;

                    HvtLandmarkId = landmark;
                    if (!shared && reservations != null && !reservations.TryReserve(landmark, HvtOwner))
                        _diagnostics?.LogWarning("Encounters: landmark " + landmark + " could not be reserved for the boss.");
                    FinishHvt(config, boss, post, DescribeLandmark(_sector, landmark, landmarkPosition), landmarkPosition, spawn, sites,
                        landmark + (shared ? " (shared)" : string.Empty));
                    return;
                }
            }

            foreach (float ring in DeepSectorRings)
            {
                Vector3 post;
                Character boss;
                if (!TryFindHvtPost(spawn, MinHvtDistanceRelaxed, ring, spawn, DeepSectorTriesPerRing, out post)
                    || !TrySpawnBoss(config, post, out boss))
                    continue;

                FinishHvt(config, boss, post, DeepSectorName, post, spawn, sites, "open ground");
                return;
            }

            _diagnostics?.RecordCheck("encounters", "hvt_placed", false, "no reachable post at a landmark or in the open");
        }

        /// <summary>A post away from the player and every exit, with a route from the spawn that stays in the sector.</summary>
        private bool TryFindHvtPost(Vector3 around, float minRadius, float maxRadius, Vector3 spawn, int tries, out Vector3 post)
        {
            for (int i = 0; i < tries; i++)
            {
                // Without a single usable spot in 60 attempts, more tries here are a waste of time.
                if (!TryFindSpot(around, minRadius, maxRadius, spawn, MinHvtDistanceRelaxed, null, 0f, 60, out post, MinHvtDistanceFromExtracts))
                    return false;
                float pathLength;
                if (_sector.ValidatePathStaysInSector(spawn.x, spawn.z, post.x, post.z, out pathLength))
                    return true;
            }

            post = Vector3.zero;
            return false;
        }

        private bool TrySpawnBoss(HvtBossConfig config, Vector3 post, out Character boss)
        {
            boss = Spawn(post, config.BossPrefab, "hvt", EncounterOrigin.HvtBoss, config.DropTierId,
                RaidEncounterIdentity.IsHumanPrefab(config.BossPrefab), config.RangedArmed, config.RangedArchetype);
            return boss != null;
        }

        private void FinishHvt(
            HvtBossConfig config, Character boss, Vector3 post, string area, Vector3 areaPosition, Vector3 spawn, List<GroupSite> sites, string placement)
        {
            _hasHvtPosition = true;
            _hvtPosition = post;
            ArmedScavConfigurator.ApplyStatMultipliers(boss, config.HealthMultiplier, config.DamageMultiplier);
            RaidEncounterIdentity identity = boss.GetComponent<RaidEncounterIdentity>();
            identity.IsHvt = true;
            identity.HvtName = config.BossName ?? string.Empty;
            identity.BossId = config.BossId ?? string.Empty;
            NoteBoss(identity, post);
            if (!string.IsNullOrEmpty(config.AllyFactionId))
            {
                FactionCombatAdapter.ConfigureFactionAlly(boss, config.AllyFactionId);
                MakeRenegade(boss, config.AllyFactionId);
                if (RaidEncounterIdentity.IsHumanPrefab(config.BossPrefab))
                    FactionCombatAdapter.DressAs(boss, config.AllyFactionId);
            }

            bool isHuman = RaidEncounterIdentity.IsHumanPrefab(config.BossPrefab);
            sites.Add(new GroupSite { Center = post, IsHuman = isHuman, SideId = isHuman ? "army" : "mutant" });
            PublishIntel(config, area, areaPosition, spawn);
            HvtPlaced = true;

            boss.gameObject.AddComponent<HvtBehaviorController>().Initialize(boss, config, this, _diagnostics);
            BossLook.Apply(boss, config.BossPrefab);
            if (config.Campfire)
                PlaceHvtCamp(post);

            int guards = SpawnHvtGuards(config, post, isHuman);
            _diagnostics?.RecordCheck("encounters", "hvt_placed", true,
                config.BossName + " [" + config.Fight.Label + "] at " + placement + ", guards " + guards + "/" + config.GuardCount);
        }

        /// <summary>Turns a creature the game itself put into the sector into a boss: a name, loot, credit and a rolled fight.</summary>
        private void AdoptResidentBoss()
        {
            HvtBossConfig config = _raid.ResidentBoss;
            if (config == null || !config.Enabled || string.IsNullOrEmpty(config.NativeCharacter))
                return;
            Character boss = null;
            foreach (Character candidate in Resources.FindObjectsOfTypeAll<Character>())
            {
                Vector3 position = candidate.transform.position;
                if (candidate.gameObject.scene.IsValid() && candidate.alive && !candidate.dying
                    && candidate.name.StartsWith(config.NativeCharacter, StringComparison.OrdinalIgnoreCase)
                    && _sector.IsPointInSector(position.x, position.z, 0f))
                {
                    boss = candidate;
                    break;
                }
            }

            if (boss == null)
            {
                _diagnostics?.LogInfo("Encounters: " + config.BossName + " does not live in this sector.");
                return;
            }

            FactionCombatAdapter.AttackOnlyPlayer(boss);
            ArmedScavConfigurator.ApplyStatMultipliers(boss, config.HealthMultiplier, config.DamageMultiplier);
            RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                boss, _sessionId, "resident", "resident/" + config.BossId, EncounterOrigin.HvtBoss, EncounterLootPolicy.AllowSalvageAndCorpse,
                RaidEncounterIdentity.MutantCategory, config.DropTierId);
            identity.BossId = config.BossId ?? string.Empty;
            identity.HvtName = config.BossName ?? string.Empty;
            identity.IsResident = true;
            NoteBoss(identity, boss.transform.position);
            _resident = boss;
            _residentSite = NativeEncounterStripper.Current?.SiteOf(boss.transform);
            boss.gameObject.AddComponent<HvtBehaviorController>().Initialize(boss, config, this, _diagnostics);
            _diagnostics?.RecordCheck("encounters", "resident_boss", true, config.BossName + " [" + config.Fight.Label + "]");
        }

        /// <summary>Brings the helpers of a fight in from out of reach, already after the player.</summary>
        internal int SummonAllies(HvtFightConfig fight)
        {
            return SummonAllies(fight.SummonPrefabs, fight.SummonCount);
        }

        internal int SummonAllies(IList<string> prefabs, int count)
        {
            Vector3 player;
            if (_raid == null || prefabs == null || prefabs.Count == 0
                || !RaidWorldUtil.IsPlayerAlive() || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return 0;

            int spawned = 0;
            for (int i = 0; i < count; i++)
            {
                Vector3 position;
                if (!TryFindSummonSpot(player, out position))
                    continue;
                string prefab = prefabs[i % prefabs.Count];
                bool isHuman = RaidEncounterIdentity.IsHumanPrefab(prefab);
                Character ally = Spawn(position, prefab, "summon", EncounterOrigin.HvtGuard, isHuman ? "scav_drop" : "mutant_drop", isHuman, false, null);
                if (ally == null)
                    continue;
                if (isHuman)
                {
                    FactionCombatAdapter.ConfigureFactionMember(ally, true, _homeFactionId, true);
                    MakeRenegade(ally, _homeFactionId);
                }
                ally.afraidOfGunshots = false;
                // Pigs only stroll by nature.
                ally.chaseSpeed = Mathf.Max(ally.chaseSpeed, MinSummonChaseSpeed);
                ally.attackPlayer();
                spawned++;
            }

            return spawned;
        }

        /// <summary>One of the boss's brood comes out right here.</summary>
        internal void HatchAt(string prefab, Vector3 position)
        {
            if (_raid == null)
                return;
            Character young = Spawn(position, prefab, "summon", EncounterOrigin.HvtGuard, "mutant_drop", false, false, null);
            if (young != null)
                young.attackPlayer();
        }

        private bool TryFindSummonSpot(Vector3 player, out Vector3 spot)
        {
            for (int attempt = 0; attempt < 40; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, 320f, 650f);
                spot = player + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                if (IsUsable(spot, player) && IsClearOfMembers(spot))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        private bool IsSector(string sectorId)
        {
            return string.Equals(_raid.SectorId, sectorId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A campfire marks the captain's post: light, flames and sound only, nothing to loot or bump into.</summary>
        private void PlaceHvtCamp(Vector3 post)
        {
            try
            {
                _hvtCamp = new GameObject("ExtractionHvtCamp");
                _hvtCamp.transform.position = Core.getYPos(post, PosType.objects, false);
                SignalBeacon.Attach(_hvtCamp, CampGlow, 260f, 1.4f, 1.3f, 0.2f);

                GameObject prefab = Resources.Load<GameObject>(CampFirePrefabPath);
                if (prefab != null)
                {
                    GameObject flames = UnityEngine.Object.Instantiate(
                        prefab, _hvtCamp.transform.position, prefab.transform.rotation, _hvtCamp.transform);
                    foreach (Collider collider in flames.GetComponentsInChildren<Collider>(true))
                        collider.enabled = false;
                }

                _hvtCampLoop = RaidWorldUtil.PlayFirstValid(_hvtCamp.transform.position, 0.6f, CampLoopId);
            }
            catch (Exception ex)
            {
                // Only a decoration; the boss is already standing.
                _diagnostics?.LogWarning("Encounters: the boss camp failed: " + ex.Message);
            }
        }

        private void RemoveHvtCamp()
        {
            AudioObject loop = _hvtCampLoop;
            _hvtCampLoop = null;
            try
            {
                // Audio objects are pooled: this one may by now be playing somebody else's sound.
                if (loop != null && loop.audioID == CampLoopId && loop.IsPlaying())
                    loop.Stop(0.4f);
            }
            catch (Exception)
            {
                // The audio pool may already be gone during a scene change.
            }

            if (_hvtCamp != null)
                UnityEngine.Object.Destroy(_hvtCamp);
            _hvtCamp = null;
        }

        private int SpawnHvtGuards(HvtBossConfig config, Vector3 post, bool bossIsHuman)
        {
            if (config.GuardPrefabs == null || config.GuardPrefabs.Count == 0)
                return 0;

            int spawned = 0;
            for (int i = 0; i < config.GuardCount; i++)
            {
                string prefab = config.GuardPrefabs[i % config.GuardPrefabs.Count];
                string dropTier = RaidEncounterIdentity.IsHumanPrefab(prefab) ? "scav_drop" : "mutant_drop";
                Vector3 position;
                if (!TryFindMemberSpot(post, out position))
                    continue;
                Character guard = Spawn(position, prefab, "hvt", EncounterOrigin.HvtGuard, dropTier, bossIsHuman, false, null);
                if (guard == null)
                    continue;
                // Dogs would otherwise run from the first shot.
                guard.afraidOfGunshots = false;
                if (!string.IsNullOrEmpty(config.AllyFactionId))
                    FactionCombatAdapter.ConfigureFactionAlly(guard, config.AllyFactionId);
                if (RaidEncounterIdentity.IsHumanPrefab(prefab))
                {
                    string faction = string.IsNullOrEmpty(config.AllyFactionId) ? _homeFactionId : config.AllyFactionId;
                    FactionCombatAdapter.ConfigureFactionMember(guard, true, faction, true);
                    MakeRenegade(guard, faction);
                }
                spawned++;
            }

            return spawned;
        }

        /// <summary>Preferred landmarks first, then the others. Within each, those far enough from the player come first.</summary>
        private List<string> OrderHvtLandmarks(HvtBossConfig config, Vector3 spawn)
        {
            List<string> preferred = new List<string>();
            if (config.PreferredLandmarks != null)
                preferred.AddRange(config.PreferredLandmarks);
            RaidWorldUtil.Shuffle(preferred, _rng);

            List<string> others = new List<string>(_sector.GetAllLandmarkNames());
            others.Sort(StringComparer.Ordinal);
            RaidWorldUtil.Shuffle(others, _rng);

            List<string> near = new List<string>();
            List<string> ordered = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            preferred.AddRange(others);
            foreach (string landmark in preferred)
            {
                float x, y, z;
                if (string.IsNullOrEmpty(landmark) || !seen.Add(landmark) || !_sector.TryGetLandmarkPosition(landmark, out x, out y, out z))
                    continue;
                if (RaidWorldUtil.FlatDistance(spawn, new Vector3(x, 0f, z)) >= MinHvtDistanceFromSpawn)
                    ordered.Add(landmark);
                else
                    near.Add(landmark);
            }

            ordered.AddRange(near);
            return ordered;
        }

        /// <summary>For the diagnostics.</summary>
        private void PublishIntel(HvtBossConfig config, string area, Vector3 areaPosition, Vector3 spawn)
        {
            int octant = Mathf.RoundToInt(RaidWorldUtil.Bearing(spawn, areaPosition) / 45f) % 8;
            HvtIntel.Active = true;
            HvtIntel.Defeated = false;
            HvtIntel.BossName = (config.BossName ?? string.Empty) + (string.IsNullOrEmpty(config.Fight.Label) ? string.Empty : " [" + config.Fight.Label + "]");
            HvtIntel.ApproximateArea = area;
            HvtIntel.ApproximateBearingDegrees = octant * 45f;
            HvtIntel.CardinalHint = CompassNames[octant];
        }

        internal static string DescribeLandmark(ISectorContainment sector, string landmark, Vector3 landmarkPosition)
        {
            // The sector lists landmarks under their localised names, so match by position to translate the id.
            List<(string Name, float X, float Y, float Z)> named;
            if (sector.TryGetDistantLandmarkPositions(landmarkPosition.x, landmarkPosition.z, 0f, out named))
            {
                foreach ((string Name, float X, float Y, float Z) entry in named)
                {
                    if (!string.IsNullOrEmpty(entry.Name) && RaidWorldUtil.FlatDistance(landmarkPosition, new Vector3(entry.X, 0f, entry.Z)) < 1f)
                        return Humanize(entry.Name);
                }
            }

            return Humanize(landmark);
        }

        /// <summary>"med_musicianHideout_01" becomes "MUSICIAN HIDEOUT". Names that are already readable only change case.</summary>
        private static string Humanize(string name)
        {
            StringBuilder text = new StringBuilder();
            foreach (string part in name.Split(new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int number;
                if (part == "big" || part == "med" || part == "small" || int.TryParse(part, out number))
                    continue;
                if (text.Length > 0)
                    text.Append(' ');
                for (int i = 0; i < part.Length; i++)
                {
                    if (i > 0 && char.IsUpper(part[i]) && char.IsLower(part[i - 1]))
                        text.Append(' ');
                    text.Append(char.ToUpperInvariant(part[i]));
                }
            }

            return text.Length > 0 ? text.ToString() : "UNKNOWN AREA";
        }

        // ---- Compound defenders ----

        /// <summary>Puts each configured group at its own landmark. A landmark missing from this map is skipped.</summary>
        private void SpawnPoiDefenders(Vector3 spawn, List<GroupSite> sites)
        {
            if (_raid.PoiDefenders == null || _raid.PoiDefenders.Count == 0)
                return;

            int groups = 0;
            int defenders = 0;
            List<SiteEncounter> rolled = _sitePlan.FindAll(entry => entry.Kind == SiteEncounterKind.Defenders);
            foreach (SiteEncounter entry in rolled)
            {
                PoiDefenderGroupConfig config = entry.Defenders;
                float x, y, z;
                if (!_sector.TryGetLandmarkPosition(config.LandmarkId, out x, out y, out z))
                {
                    _diagnostics?.LogInfo("Encounters: landmark '" + config.LandmarkId + "' of defenders '" + config.GroupId + "' is not in this sector.");
                    continue;
                }

                RaidCamp outpost = OutpostOf(config);
                Vector3 post = outpost != null ? outpost.Fire : Vector3.zero;
                if (outpost == null && !TryFindPoiPost(new Vector3(x, 0f, z), spawn, out post))
                {
                    _diagnostics?.LogWarning("Encounters: no room for defenders '" + config.GroupId + "' at " + config.LandmarkId + ".");
                    continue;
                }

                bool isHuman = IsScavRole(config.Role);
                string factionId = !isHuman ? string.Empty : config.FactionId.Length > 0 ? config.FactionId : _homeFactionId;
                int spawned = outpost != null ? ManOutpost(outpost, config, entry.Count, factionId) : SpawnGroup(post, config.Prefabs, entry.Count, entry.Count, config.GroupId,
                    EncounterOrigin.PoiDefender, config.DropTierId, isHuman, config.RangedArmed, config.RangedArchetype, factionId);
                NoteSite(entry.Site);
                if (spawned == 0)
                    continue;

                if (!isHuman)
                    _freePacks.Add(_lastGroup);
                sites.Add(new GroupSite { Center = post, IsHuman = isHuman, SideId = isHuman ? (string.IsNullOrEmpty(factionId) ? "army" : factionId) : "mutant", LandmarkId = config.LandmarkId });
                groups++;
                defenders += spawned;
            }

            _diagnostics?.RecordCheck("encounters", "poi_defenders_placed", true,
                groups + "/" + rolled.Count + " rolled compounds of " + _raid.PoiDefenders.Count + ", " + defenders + " defenders");
        }

        private bool TryFindPoiPost(Vector3 landmark, Vector3 spawn, out Vector3 post)
        {
            for (int i = 0; i < PoiPostTries; i++)
            {
                if (!TryFindSpot(landmark, MinPoiPostRadius, MaxPoiPostRadius, spawn, MinPoiDistanceFromSpawn, null, 0f, 60, out post, MinPoiDistanceFromExtracts))
                    return false;
                if (IsClearOfHvt(post, MinPoiDistanceFromHvt))
                    return true;
            }

            post = Vector3.zero;
            return false;
        }

        // ---- What scouts have seen ----

        /// <summary>Marks on the map where everyone stands at the start. Nothing about the boss.</summary>
        internal void ShowScouted(FieldCacheService stashes)
        {
            if (_raid == null || !TripPolicy.IsScouted(PluginServices.Coordinator?.CurrentProfile, _raid.SectorId))
                return;

            // The camp and the stashes first: their guards need no mark of their own.
            if (_camp != null)
                MarkScouted(_camp.Fire, "CAMP", "mini_tent_camp_01");
            for (int i = 0; stashes != null && i < stashes.CacheCount; i++)
            {
                string id, guards;
                Vector3 stash;
                stashes.DescribeCache(i, out id, out stash, out guards);
                MarkScouted(stash, "STASH", null);
            }

            foreach (GroupSite site in _sites)
            {
                if (!_hasHvtPosition || RaidWorldUtil.FlatDistance(site.Center, _hvtPosition) >= 1f)
                    MarkScouted(site.Center, site.IsHuman ? "ARMED MEN" : "MUTANTS", site.IsHuman ? "gridObj_rednecks_2_01" : "gridObj_dogsEating_2_01");
            }

            _diagnostics?.RecordCheck("encounters", "scouted", _scoutMarks.Count > 0, _scoutMarks.Count + " marks");
            PluginServices.Coordinator?.NotifyContractToast("SCOUTED: " + _scoutMarks.Count + " MARKS  \u2022  MAP " + Presentation.ModKeys.NativeTag("Map", "M"));
        }

        private void MarkScouted(Vector3 at, string label, string icon)
        {
            if (_scoutMarks.Exists(other => RaidWorldUtil.FlatDistance(other.transform.position, at) < ScoutMarkSpacing))
                return;
            GameObject mark = new GameObject("ScoutMark");
            mark.transform.position = at;
            _scoutMarks.Add(mark);
            RaidWorldUtil.AddMapPin(mark, label, icon);
        }

        // ---- Patrols ----

        private void SpawnPatrols(Vector3 spawn, List<GroupSite> sites)
        {
            List<DaytimePatrolGroupConfig> configs = new List<DaytimePatrolGroupConfig>();
            if (_raid.DaytimePatrols != null)
            {
                foreach (DaytimePatrolGroupConfig config in _raid.DaytimePatrols)
                {
                    if (config != null && config.MaxCount > 0 && config.Prefabs != null && config.Prefabs.Count > 0)
                        configs.Add(config);
                }
            }

            if (configs.Count == 0 || _raid.MaxDaytimePatrolGroups <= 0)
                return;

            // The boss's surroundings are kept free, but it never serves as the rival of a clash.
            List<GroupSite> patrolSites = new List<GroupSite>();
            HashSet<GroupSite> clashingSites = _clashingSites;
            int clashesPlanned = 0;
            int maxClashes = Math.Max(1, _raid.MaxPlannedClashes);
            int groups = 0;
            int scavIndex = 0;
            // Hunters sent here since the last raid have already dealt with one pack.
            int gone = TripPolicy.IsHunted(PluginServices.Coordinator?.CurrentProfile, _raid.SectorId)
                ? Enumerable.Range(0, _raid.MaxDaytimePatrolGroups).LastOrDefault(i => !IsScavRole(configs[i % configs.Count].Role)) : -1;
            if (gone >= 0 && IsScavRole(configs[gone % configs.Count].Role))
                gone = -1;
            for (int i = 0; i < _raid.MaxDaytimePatrolGroups; i++)
            {
                if (i == gone)
                {
                    _diagnostics?.RecordCheck("encounters", "hunted", true, "without '" + configs[i % configs.Count].GroupId + "'");
                    continue;
                }

                DaytimePatrolGroupConfig config = configs[i % configs.Count];
                bool isHuman = IsScavRole(config.Role);
                string factionId = !isHuman ? string.Empty : config.FactionId.Length > 0 ? config.FactionId : PickPatrolFaction(scavIndex);
                string sideId = isHuman ? (string.IsNullOrEmpty(factionId) ? "army" : factionId) : "mutant";
                Vector3 center = Vector3.zero;
                GroupSite rival = null;
                bool attacks = _frontSites.Count < maxClashes && TryFindFront(config, sites, spawn, isHuman, isHuman && scavIndex > 0, ref factionId, ref sideId, out rival, out center);
                scavIndex += isHuman ? 1 : 0;
                bool clashes = attacks || clashesPlanned < maxClashes
                    // A lone clash may start anywhere next to its rival. Several must stay apart, or they become one brawl.
                    && TryFindRivalSpot(isHuman, sideId, patrolSites, clashingSites, maxClashes > 1 ? sites : null, spawn, out rival, out center);
                if (!clashes && !TryFindPatrolSpot(spawn, sites, out center, config.AreaId))
                {
                    _diagnostics?.LogWarning("Encounters: no room for patrol '" + config.GroupId + "'.");
                    continue;
                }

                if (SpawnPatrolGroup(config, i, center, isHuman, factionId) == 0)
                    continue;
                GroupSite site = new GroupSite { Center = center, IsHuman = isHuman, SideId = sideId };
                sites.Add(site);
                patrolSites.Add(site);
                if (isHuman)
                    AddWalkingGroup(site, factionId);
                else
                    _mutantPatrols[site] = _lastGroup;
                groups++;
                if (clashes)
                {
                    clashingSites.Add(rival);
                    clashingSites.Add(site);
                    if (attacks)
                        _frontSites[site] = rival;
                    else
                        clashesPlanned++;
                }
            }

            _diagnostics?.RecordCheck("encounters", "patrols_placed", groups > 0,
                groups + "/" + _raid.MaxDaytimePatrolGroups + " groups, " + ActiveDaytimeCount + " enemies in total, planned clashes " + clashesPlanned + "/" + maxClashes + ", at fronts " + _frontSites.Count);
        }

        /// <summary>One more armed squad, on days when a convoy passes through.</summary>
        private void SpawnConvoy(Vector3 spawn, List<GroupSite> sites)
        {
            RaidConditionDefinition condition = (PluginServices.Coordinator as RaidCoordinator)?.ActiveCondition;
            if (condition == null || !condition.ExtraArmedConvoy)
                return;

            Vector3 center;
            if (!TryFindPatrolSpot(spawn, sites, out center))
            {
                _diagnostics?.RecordCheck("encounters", "convoy_placed", false, "no room");
                return;
            }

            // Only the gunman can shoot; an armed group goes through the list in order, so it always leads.
            string archetype = IsSector(DryMeadowSector) ? ArmedScavConfigurator.PistolArchetype : ArmedScavConfigurator.ShotgunArchetype;
            int spawned = SpawnGroup(center, new List<string> { ArmedScavConfigurator.GunmanPrefab, "Villager3_plank" }, ConvoySize, ConvoySize, ConvoyGroupId,
                EncounterOrigin.DaytimePatrol, "scav_drop", true, true, archetype, _homeFactionId);
            if (spawned > 0)
            {
                GroupSite site = new GroupSite { Center = center, IsHuman = true, SideId = string.IsNullOrEmpty(_homeFactionId) ? "army" : _homeFactionId };
                sites.Add(site);
                AddWalkingGroup(site, _homeFactionId);
                _walkingGroups[_walkingGroups.Count - 1].IsConvoy = true;
            }

            _diagnostics?.RecordCheck("encounters", "convoy_placed", spawned > 0, spawned + "/" + ConvoySize + " scavs, " + archetype);
        }

        private void AddWalkingGroup(GroupSite site, string factionId)
        {
            FactionDescriptor faction = FactionStandingPolicy.Find(factionId);
            _walkingGroups.Add(new WalkingGroup { Site = site, Members = _lastGroup, Label = faction != null ? faction.ShortName : "OUTLAWS" });
        }

        /// <summary>After all spawning, so that routes never shift where anyone stands.</summary>
        private void PlanRoutes(Vector3 spawn)
        {
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            if (sector == null || _walkingGroups.Count == 0)
                return;

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            List<Vector3> landmarks = new List<Vector3>();
            foreach (string name in _sector.GetAllLandmarkNames())
            {
                float x, y, z;
                if (_sector.TryGetLandmarkPosition(name, out x, out y, out z))
                    landmarks.Add(new Vector3(x, 0f, z));
            }

            List<string> lengths = new List<string>();
            // Small sectors pair every patrol with an enemy. At least half of them walk all the same.
            int mayWait = _walkingGroups.Count / 2;
            int walking = 0;
            int onFoot = 0;
            int scavenging = 0;
            int claimed = 0;
            List<Inventory> containers = (PluginServices.LootService as LootService)?.GetSearchableContainers() ?? new List<Inventory>();
            int searchable = containers.Count;
            _freeContainers = containers;
            int share = Mathf.FloorToInt(searchable * ScavengeShare);
            foreach (WalkingGroup group in _walkingGroups.OrderBy(one => _frontSites.ContainsKey(one.Site) ? 0 : 1).ToList())
            {
                bool waits = mayWait > 0 && _clashingSites.Contains(group.Site);
                // Every other group scavenges, starting with the first one that sets out at once and has something in reach.
                List<PatrolWalker.SearchTarget> targets = null;
                PatrolRoute route = null;
                if (!waits && !group.IsConvoy && (onFoot++ % 2 == 0 || scavenging == 0))
                {
                    targets = new List<PatrolWalker.SearchTarget>();
                    route = PlanScavengeRoute(sector, group.Site.Center, spawn, containers, share - claimed, targets);
                    if (route != null)
                    {
                        scavenging++;
                        claimed += targets.Count;
                    }
                }

                if (route == null)
                {
                    targets = null;
                    GroupSite enemy;
                    route = PlanRoute(sector, group.Site.Center, spawn, new List<Vector3>(landmarks), waits && _frontSites.TryGetValue(group.Site, out enemy) ? enemy.Center : (Vector3?)null);
                }

                if (route == null)
                    continue;
                if (waits)
                    mayWait--;
                else
                    walking++;
                _patrols.Add(group.Label, group.Members, route, waits, new System.Random(_rng.Next()), targets, attacks: waits && _frontSites.ContainsKey(group.Site));
                lengths.Add(Mathf.RoundToInt(route.Length).ToString());
            }

            _diagnostics?.RecordCheck("encounters", "patrol_routes", lengths.Count > 0,
                _patrols.Count + "/" + _walkingGroups.Count + " groups have routes, " + walking + " walk at once, lengths " + string.Join(", ", lengths.ToArray())
                + ", planned in " + watch.ElapsedMilliseconds + " ms");
            _diagnostics?.RecordCheck("encounters", "scavengers", scavenging > 0 || onFoot <= 1,
                scavenging + " groups after " + claimed + "/" + searchable + " containers");
        }

        /// <summary>
        /// One crew per raid, from the faction that guards the stash. Comes after the field stashes, so it has a random
        /// stream of its own.
        /// </summary>
        internal void SpawnHaulers(long sessionGenerationId, Vector3 spawn, int worldSeed, FieldCacheService stashes)
        {
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            FieldCacheConfig config = _raid != null ? _raid.FieldCaches : null;
            if (sessionGenerationId != _sessionId || sector == null || config == null || config.GuardPrefabs == null || config.GuardPrefabs.Count == 0
                || stashes == null || stashes.CacheCount == 0 || PluginServices.Extracts == null || PluginServices.Extracts.Points == null)
                return;

            int nobody = 0;
            Dictionary<string, int> failures = new Dictionary<string, int>();
            _rng = new System.Random(worldSeed ^ HaulerSeedSalt);
            using (new UnityRandomScope(worldSeed ^ HaulerSeedSalt))
            {
                List<int> order = new List<int>();
                for (int i = 0; i < stashes.CacheCount; i++)
                    order.Add(i);
                RaidWorldUtil.Shuffle(order, _rng);
                foreach (int index in order)
                {
                    failures["stashes"] = failures.TryGetValue("stashes", out int seen) ? seen + 1 : 1;
                    string stashId, factionId;
                    Vector3 stash, start = Vector3.zero, exit = Vector3.zero;
                    stashes.DescribeCache(index, out stashId, out stash, out factionId);
                    PatrolRoute route = null;
                    for (int i = 0; i < HaulStartTries && route == null; i++)
                    {
                        if (TryFindSpot(stash, 70f, 220f, spawn, RouteDistanceFromSpawn, null, 0f, 30, out start))
                            route = PlanHaulRoute(sector, start, spawn, failures, out exit);
                    }

                    if (route == null)
                        continue;

                    // The carrier has his hands free; the escort is armed like the men at the stash.
                    if (SpawnGroup(start, new List<string> { ArmedScavConfigurator.GunmanPrefab }, 1, 1, HaulerGroupId, EncounterOrigin.DaytimePatrol,
                        config.GuardDropTierId, true, false, string.Empty, factionId) == 0)
                    {
                        nobody++;
                        continue;
                    }

                    List<Character> crew = _lastGroup;
                    Vector3 beside;
                    if (TryFindMemberSpot(start, out beside) && SpawnGroup(beside, config.GuardPrefabs, 1, 1, HaulerGroupId, EncounterOrigin.DaytimePatrol,
                        config.GuardDropTierId, true, config.GuardsRangedArmed, config.GuardsRangedArchetype, factionId) > 0)
                        crew.AddRange(_lastGroup);
                    int load = 0;
                    FactionDescriptor faction = FactionStandingPolicy.Find(factionId);
                    _patrols.Add(faction != null ? faction.ShortName : "OUTLAWS", crew, route, false, new System.Random(_rng.Next()), null,
                        new PatrolWalker.HaulJob
                        {
                            Shift = new HaulShift(HaulerLoads, HaulWorkSeconds),
                            Stash = stash,
                            Exit = exit,
                            IsStashRaided = () => stashes.IsRaided(stashId),
                            PackLoad = () => PluginServices.LootService.RollRewardManifest(
                                config.LootTierId, null, EncounterDropService.StableHash("haul/" + load++))
                        });
                    _diagnostics?.RecordCheck("encounters", "haulers", true,
                        crew.Count + " men from " + stashId + ", round trip " + Mathf.RoundToInt(route.Length));
                    return;
                }
            }

            // No fault: the faction has lost too many men, or every exit is too far from the stashes of this raid.
            _diagnostics?.RecordCheck("encounters", "haulers", true, nobody > 0 ? "nobody left to send from " + nobody + " stashes" :
                "none this raid, no way from a stash to an exit: " + string.Join(", ", failures.Select(f => f.Key + " x" + f.Value).ToArray()));
        }

        /// <summary>
        /// One camp per raid, and a party that sets out from it after mutants and comes back. After the haulers, with a
        /// random stream of its own.
        /// </summary>
        internal void SpawnCamp(long sessionGenerationId, Vector3 spawn, int worldSeed, FieldCacheService stashes)
        {
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            FieldCacheConfig config = _raid != null ? _raid.FieldCaches : null;
            if (sessionGenerationId != _sessionId || sector == null || config == null || config.GuardPrefabs == null || config.GuardPrefabs.Count == 0)
                return;

            _rng = new System.Random(worldSeed ^ CampSeedSalt);
            using (new UnityRandomScope(worldSeed ^ CampSeedSalt))
            {
                List<GroupSite> sites = new List<GroupSite>(_sites);
                for (int i = 0; stashes != null && i < stashes.CacheCount; i++)
                {
                    string id, guards;
                    Vector3 stash;
                    stashes.DescribeCache(i, out id, out stash, out guards);
                    sites.Add(new GroupSite { Center = stash, IsHuman = true });
                }

                System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                Vector3 fire;
                if (!TryFindCampSite(spawn, sites, out fire))
                {
                    _diagnostics?.RecordCheck("encounters", "camp", false, "no open ground");
                    return;
                }

                string campFactionId = HumanHolderAt(fire);
                FactionDescriptor faction = FactionStandingPolicy.Find(campFactionId);
                string label = faction != null ? faction.ShortName : "OUTLAWS";
                List<Vector3> watchSpots = new List<Vector3>();
                Vector3 watch;
                for (int i = 0; i < 4; i++)
                {
                    if (TryFindSpot(fire, 380f, 560f, spawn, RouteDistanceFromSpawn, null, 0f, 10, out watch))
                        watchSpots.Add(watch);
                }

                _camp = new RaidCamp(label, campFactionId, fire, watchSpots, new System.Random(_rng.Next()));
                _camp.Build(_diagnostics);
                for (int seat = 0; seat < RaidCamp.ResidentSeats; seat++)
                {
                    if (SpawnGroup(_camp.SeatPosition(seat), config.GuardPrefabs, 1, 1, CampGroupId, EncounterOrigin.PoiDefender,
                        config.GuardDropTierId, true, config.GuardsRangedArmed && seat == 0, config.GuardsRangedArchetype, campFactionId) > 0)
                        _camp.AddResident(_lastGroup[0]);
                }

                _diagnostics?.RecordCheck("encounters", "camp", true, label + " at " + fire + ", " + watchSpots.Count + " lookouts, " + clock.ElapsedMilliseconds + " ms");
                SpawnHunters(sector, config, spawn, label, campFactionId);
            }
        }

        private void SpawnHunters(BiomeRaidSector sector, FieldCacheConfig config, Vector3 spawn, string label, string factionId)
        {
            foreach (KeyValuePair<GroupSite, List<Character>> patrol in _mutantPatrols)
            {
                if (!_clashingSites.Contains(patrol.Key))
                    _freePacks.Add(patrol.Value);
            }

            PatrolWalker.HuntJob hunt = new PatrolWalker.HuntJob
            {
                Camp = _camp,
                FindPouch = spawnId => (_drops as EncounterDropService)?.FindPouch(spawnId)
            };
            PatrolRoute route = PlanHuntRoute(sector, _camp.SeatPosition(RaidCamp.ResidentSeats), spawn, hunt.Prey);
            if (route == null)
            {
                _diagnostics?.RecordCheck("encounters", "hunters", true, "none of " + _freePacks.Count + " packs within reach");
                return;
            }

            List<Character> party = new List<Character>();
            for (int i = 0; i < HunterCrewSize; i++)
            {
                if (SpawnGroup(_camp.SeatPosition(RaidCamp.ResidentSeats + i), config.GuardPrefabs, 1, 1, HunterGroupId, EncounterOrigin.DaytimePatrol,
                    config.GuardDropTierId, true, config.GuardsRangedArmed && i == 0, config.GuardsRangedArchetype, factionId) > 0)
                    party.AddRange(_lastGroup);
            }

            if (party.Count == 0)
            {
                // Everyone the faction can send is out here already.
                _diagnostics?.RecordCheck("encounters", "hunters", true, label + " have nobody left to send");
                return;
            }

            foreach (Character hunter in party)
                hunter.GetComponent<RaidEncounterIdentity>().MutantDamageTaken = HunterDamageShare;
            _patrols.Add(label, party, route, false, new System.Random(_rng.Next()), null, null, hunt);
            _diagnostics?.RecordCheck("encounters", "hunters", true,
                party.Count + " men after " + hunt.Prey.Count + " mutants, round trip " + Mathf.RoundToInt(route.Length));
        }

        /// <summary>From pack to pack, the nearest first, and back to the camp. One pack is always left alone.</summary>
        private PatrolRoute PlanHuntRoute(BiomeRaidSector sector, Vector3 start, Vector3 spawn, List<PatrolWalker.Prey> prey)
        {
            List<List<Character>> packs = _freePacks.FindAll(pack => pack.Exists(one => one != null && one.alive));
            int limit = Math.Min(MaxHunts, Math.Max(1, packs.Count - 1));
            List<Vector3> way = new List<Vector3> { start };
            List<int> stops = new List<int> { 0 };
            Vector3 at = start;
            while (packs.Count > 0 && stops.Count <= limit)
            {
                Vector3 from = at;
                packs.Sort((a, b) => RaidWorldUtil.FlatDistance(a[0].transform.position, from).CompareTo(RaidWorldUtil.FlatDistance(b[0].transform.position, from)));
                List<Character> pack = packs[0];
                packs.RemoveAt(0);
                Vector3 stop = Vector3.zero;
                bool found = false;
                for (int i = 0; i < 4 && !found; i++)
                {
                    found = TryFindSpot(pack[0].transform.position, 250f, 500f, spawn, RouteDistanceFromSpawn, null, 0f, 12, out stop)
                        && TryAddLeg(sector, way, from, stop, spawn, 0f, BiomeRaidSector.UnlockedWayTags, MaxHaulLeg);
                }

                if (!found)
                    continue;
                foreach (Character one in pack)
                    prey.Add(new PatrolWalker.Prey { Character = one, Pack = stops.Count });
                stops.Add(way.Count - 1);
                at = stop;
            }

            return stops.Count < 2 ? null : CloseRoute(sector, way, stops, at, start, spawn, BiomeRaidSector.UnlockedWayTags);
        }

        /// <summary>Level ground outdoors, wide enough for the tents.</summary>
        private bool TryFindCampSite(Vector3 spawn, List<GroupSite> sites, out Vector3 fire)
        {
            List<Vector3> obstacles = FindObstacles();
            fire = Vector3.zero;
            int fewest = int.MaxValue;
            for (int i = 0; i < CampTries && fewest > 0; i++)
            {
                Vector3 candidate;
                if (!TryFindPatrolSpot(spawn, sites, out candidate) || !IsClearOfHvt(candidate, MinGroupSeparation)
                    || !IsClearOfExtracts(candidate, MinPoiDistanceFromExtracts)
                    || obstacles.Exists(one => RaidWorldUtil.FlatDistance(one, candidate) < CampCoreRadius) || !IsOpenGround(candidate))
                    continue;
                int count = obstacles.FindAll(one => RaidWorldUtil.FlatDistance(one, candidate) < CampClearRadius).Count;
                if (count >= fewest)
                    continue;
                fewest = count;
                fire = candidate;
            }

            return fewest < int.MaxValue;
        }

        /// <summary>Trees and the like. Darkwood switches off whatever is far from the player, so physics cannot see them.</summary>
        private static List<Vector3> FindObstacles()
        {
            List<Vector3> obstacles = new List<Vector3>();
            foreach (Collider collider in Resources.FindObjectsOfTypeAll<Collider>())
            {
                if (!collider.isTrigger && collider.gameObject.scene.IsValid() && collider.GetComponent<global::Ground>() == null
                    && collider.GetComponentInParent<Character>() == null && collider.GetComponentInParent<Player>() == null)
                    AddOutline(collider, obstacles);
            }

            return obstacles;
        }

        /// <summary>
        /// Its middle, and for a wall or a rock also points along its edges. Colliders that are switched off have no bounds.
        /// </summary>
        private static void AddOutline(Collider collider, List<Vector3> points)
        {
            points.Add(collider.transform.position);
            BoxCollider box = collider as BoxCollider;
            MeshCollider mesh = collider as MeshCollider;
            Bounds body;
            if (box != null)
                body = new Bounds(box.center, box.size);
            else if (mesh != null && mesh.sharedMesh != null)
                body = mesh.sharedMesh.bounds;
            else
                return;
            Transform at = collider.transform;
            Vector3 middle = at.TransformPoint(body.center);
            Vector3[] half = { at.TransformVector(new Vector3(body.extents.x, 0f, 0f)), at.TransformVector(new Vector3(0f, body.extents.y, 0f)), at.TransformVector(new Vector3(0f, 0f, body.extents.z)) };
            // The two sides that lie flat, as seen from above.
            List<Vector3> flat = half.Select(Flatten).OrderByDescending(one => one.magnitude).Take(2).ToList();
            if (flat[0].magnitude < OutlineStep * 0.5f || flat[0].magnitude > OutlineLimit)
                return;
            int along = Mathf.CeilToInt(flat[0].magnitude * 2f / OutlineStep), across = Mathf.CeilToInt(flat[1].magnitude * 2f / OutlineStep);
            for (int i = 0; i <= along; i++)
            {
                for (int k = 0; k <= across; k++)
                {
                    if (i == 0 || i == along || k == 0 || k == across)
                        points.Add(middle + flat[0] * (i * 2f / along - 1f) + (across == 0 ? Vector3.zero : flat[1] * (k * 2f / across - 1f)));
                }
            }
        }

        private static Vector3 Flatten(Vector3 way)
        {
            way.y = 0f;
            return way;
        }

        private static bool IsOpenGround(Vector3 center)
        {
            foreach (float radius in new[] { 0f, 110f, 210f, RaidCamp.Radius })
            {
                for (int i = 0; i < (radius > 0f ? 12 : 1); i++)
                {
                    float angle = i * Mathf.PI / 6f;
                    Vector3 point = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                    if (!Core.isPointWalkable(point) || BiomeRaidSector.IsWater(point) || !Core.canSpawnHere(point) || IsIndoors(point))
                        return false;
                }
            }

            return true;
        }

        private static bool IsIndoors(Vector3 point)
        {
            foreach (RaycastHit hit in Physics.RaycastAll(new Vector3(point.x, 1000f, point.z), Vector3.down, 2000f))
            {
                global::Ground ground = hit.collider.GetComponent<global::Ground>();
                if (ground != null && ground.isInside)
                    return true;
            }

            return false;
        }

        /// <summary>To the nearest exit that is a proper walk away, and back.</summary>
        private PatrolRoute PlanHaulRoute(BiomeRaidSector sector, Vector3 start, Vector3 spawn, Dictionary<string, int> failures, out Vector3 exit)
        {
            List<Vector3> exits = new List<Vector3>();
            foreach (ExtractionPointInfo point in PluginServices.Extracts.Points)
                exits.Add(new Vector3(point.WorldX, 0f, point.WorldZ));
            exits.RemoveAll(point => RaidWorldUtil.FlatDistance(point, start) < MinHaulDistance);
            exits.Sort((a, b) => RaidWorldUtil.FlatDistance(a, start).CompareTo(RaidWorldUtil.FlatDistance(b, start)));
            foreach (Vector3 candidate in exits)
            {
                List<Vector3> way = new List<Vector3> { start };
                Vector3 stop;
                _legFailure = "no room at the exit";
                if (!TryFindSpot(candidate, 100f, 350f, spawn, RouteDistanceFromSpawn, null, 0f, 30, out stop)
                    || !TryAddLeg(sector, way, start, stop, spawn, 0f, BiomeRaidSector.UnlockedWayTags, MaxHaulLeg))
                {
                    failures[_legFailure] = failures.TryGetValue(_legFailure, out int before) ? before + 1 : 1;
                    continue;
                }

                exit = candidate;
                return CloseRoute(sector, way, new List<int> { 0, way.Count - 1 }, stop, start, spawn, BiomeRaidSector.UnlockedWayTags);
            }

            exit = Vector3.zero;
            return null;
        }

        /// <summary>From one cluster of containers to the next. Null when none is within reach.</summary>
        private PatrolRoute PlanScavengeRoute(
            BiomeRaidSector sector, Vector3 start, Vector3 spawn, List<Inventory> containers, int limit, List<PatrolWalker.SearchTarget> targets)
        {
            List<Vector3> way = new List<Vector3> { start };
            List<int> stops = new List<int> { 0 };
            Vector3 at = start;
            int tries = ScavengeTries;
            while (stops.Count <= ScavengeStops && tries-- > 0 && containers.Count > 0 && targets.Count < limit)
            {
                Vector3 from = at;
                containers.Sort((a, b) => RaidWorldUtil.FlatDistance(a.transform.position, from).CompareTo(RaidWorldUtil.FlatDistance(b.transform.position, from)));
                Inventory first = containers[_rng.Next(Math.Min(3, containers.Count))];
                containers.Remove(first);
                List<Vector3> spots = FindSearchSpots(first, spawn);
                int reached = spots.FindIndex(spot => TryAddLeg(sector, way, from, spot, spawn, 0f, BiomeRaidSector.UnlockedWayTags));
                if (reached < 0)
                    continue;

                at = spots[reached];
                stops.Add(way.Count - 1);
                targets.Add(new PatrolWalker.SearchTarget { Container = first, Spots = spots });
                int here = 1;
                for (int i = 0; i < containers.Count && here < ContainersPerStop && targets.Count < limit; i++)
                {
                    Inventory other = containers[i];
                    if (RaidWorldUtil.FlatDistance(other.transform.position, at) > PatrolWalker.SearchRadius)
                        continue;
                    spots = FindSearchSpots(other, spawn);
                    float length;
                    Vector3 stop = at;
                    if (!spots.Exists(spot => sector.TryFindPath(stop, spot, null, out length, BiomeRaidSector.UnlockedWayTags)
                        && length <= PatrolWalker.SearchRadius * 2f))
                        continue;
                    containers.RemoveAt(i--);
                    targets.Add(new PatrolWalker.SearchTarget { Container = other, Spots = spots });
                    here++;
                }
            }

            return targets.Count > 0 ? CloseRoute(sector, way, stops, at, start, spawn, BiomeRaidSector.UnlockedWayTags) : null;
        }

        /// <summary>Walkable places right next to a container, the closest first. Which of them are behind a wall shows only later.</summary>
        private List<Vector3> FindSearchSpots(Inventory container, Vector3 spawn)
        {
            Vector3 center = container.transform.position;
            if (RaidWorldUtil.FlatDistance(center, spawn) < RouteDistanceFromSpawn || !IsClearOfHvt(center, RouteDistanceFromHvt)
                || !IsClearOfExtracts(center, MinPoiDistanceFromExtracts) || !_sector.IsPointInSector(center.x, center.z, 0f))
                return new List<Vector3>();
            return WalkableSpotsAround(center);
        }

        internal static List<Vector3> WalkableSpotsAround(Vector3 center)
        {
            List<Vector3> spots = new List<Vector3>();
            float y = Core.getYpos(PosType.character, false);
            foreach (float radius in SearchSpotRadii)
            {
                for (int i = 0; i < 8 && spots.Count < SpotsPerContainer; i++)
                {
                    float angle = i * Mathf.PI / 4f;
                    Vector3 spot = new Vector3(center.x + Mathf.Cos(angle) * radius, y, center.z + Mathf.Sin(angle) * radius);
                    if (Core.isPointWalkable(spot))
                        spots.Add(spot);
                }
            }

            return spots;
        }

        /// <summary>Null when not even one stop is within reach; the group then roams around its post as before.</summary>
        private PatrolRoute PlanRoute(BiomeRaidSector sector, Vector3 start, Vector3 spawn, List<Vector3> landmarks, Vector3? first = null)
        {
            List<Vector3> way = new List<Vector3> { start };
            List<int> stops = new List<int> { 0 };
            Vector3 at = start;
            int tries = RouteTries;
            if (first.HasValue && TryAddLeg(sector, way, at, first.Value, spawn, 0f))
            {
                stops.Add(way.Count - 1);
                at = first.Value;
            }

            while (stops.Count <= RouteStops && tries-- > 0 && landmarks.Count > 0)
            {
                // One of the nearest, so routes do not cross the whole map at every leg.
                Vector3 from = at;
                landmarks.Sort((a, b) => RaidWorldUtil.FlatDistance(a, from).CompareTo(RaidWorldUtil.FlatDistance(b, from)));
                Vector3 landmark = landmarks[_rng.Next(Math.Min(3, landmarks.Count))];
                landmarks.Remove(landmark);

                Vector3 stop;
                if (!TryFindSpot(landmark, 300f, 1000f, spawn, MinPatrolDistanceFromSpawn, null, 0f, 12, out stop, MinPoiDistanceFromExtracts)
                    || !IsClearOfHvt(stop, MinPatrolDistanceFromSpawn)
                    || !TryAddLeg(sector, way, at, stop, spawn, MinRouteLeg))
                    continue;
                stops.Add(way.Count - 1);
                at = stop;
            }

            return stops.Count < 2 ? null : CloseRoute(sector, way, stops, at, start, spawn, BiomeRaidSector.AnyWayTags);
        }

        private PatrolRoute CloseRoute(BiomeRaidSector sector, List<Vector3> way, List<int> stops, Vector3 at, Vector3 start, Vector3 spawn, int tags)
        {
            if (!TryAddLeg(sector, way, at, start, spawn, 0f, tags))
            {
                // No separate way home: back the way they came, resting at the same places.
                int turn = way.Count - 1;
                for (int i = turn - 1; i > 0; i--)
                {
                    if (stops.Contains(i))
                        stops.Add(way.Count);
                    way.Add(way[i]);
                }
            }

            List<KeyValuePair<float, float>> points = new List<KeyValuePair<float, float>>(way.Count);
            foreach (Vector3 point in way)
                points.Add(new KeyValuePair<float, float>(point.x, point.z));
            return new PatrolRoute(points, stops);
        }

        /// <summary>Why the last leg could not be walked, for the log.</summary>
        private string _legFailure = string.Empty;

        private bool TryAddLeg(BiomeRaidSector sector, List<Vector3> way, Vector3 from, Vector3 to, Vector3 spawn, float minLength,
            int tags = BiomeRaidSector.AnyWayTags, float maxLength = MaxRouteLeg)
        {
            List<Vector3> leg = new List<Vector3>();
            float length;
            if (!sector.TryFindPath(from, to, leg, out length, tags))
            {
                _legFailure = "no path";
                return false;
            }

            if (length < minLength || length > maxLength)
            {
                _legFailure = "length " + Mathf.RoundToInt(length);
                return false;
            }

            foreach (Vector3 point in leg)
            {
                bool nearSpawn = RaidWorldUtil.FlatDistance(point, spawn) < RouteDistanceFromSpawn;
                if (nearSpawn || !IsClearOfHvt(point, RouteDistanceFromHvt))
                {
                    _legFailure = nearSpawn ? "past the player's start" : "past the boss";
                    return false;
                }
            }

            way.AddRange(leg);
            return true;
        }

        private int SpawnPatrolGroup(DaytimePatrolGroupConfig config, int groupIndex, Vector3 center, bool isHuman, string factionId)
        {
            return SpawnGroup(center, config.Prefabs, config.MinCount, config.MaxCount, config.GroupId + "#" + groupIndex,
                EncounterOrigin.DaytimePatrol, config.DropTierId, isHuman, config.RangedArmed, config.RangedArchetype, factionId);
        }

        private int SpawnGroup(
            Vector3 center, List<string> prefabs, int minCount, int maxCount, string encounterId, EncounterOrigin origin,
            string dropTierId, bool isHuman, bool rangedArmed, string rangedArchetype, string factionId = "")
        {
            int min = Math.Max(1, minCount);
            int count = _rng.Next(min, Math.Max(min, maxCount) + 1);
            int spawned = 0;
            _lastGroup = new List<Character>();
            for (int i = 0; i < count; i++)
            {
                // Armed groups go through the list in order: its first entry is the prefab that can shoot.
                int pick = rangedArmed ? i % prefabs.Count : _rng.Next(prefabs.Count);
                Vector3 position = center;
                if (i > 0 && !TryFindMemberSpot(center, out position))
                    continue;
                Character character = Spawn(position, prefabs[pick], encounterId, origin, dropTierId, isHuman, rangedArmed, rangedArchetype, factionId);
                if (character == null)
                    continue;
                _lastGroup.Add(character);
                spawned++;
            }

            return spawned;
        }

        private static bool IsScavRole(string role)
        {
            return string.Equals(role, RaidEncounterIdentity.ScavCategory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Pairs two opposing groups as neighbours so their patrols meet. Prefers rival human factions when present,
        /// falling back to any opposing side (human vs mutant). A group clashes at most once.
        /// </summary>
        private bool TryFindRivalSpot(
            bool isHuman, string sideId, List<GroupSite> patrolSites, HashSet<GroupSite> clashingSites, List<GroupSite> avoid, Vector3 spawn,
            out GroupSite rival, out Vector3 position)
        {
            bool[] preferHumanRivalPasses = isHuman ? new[] { true, false } : new[] { false };
            foreach (bool humanRivalOnly in preferHumanRivalPasses)
            {
                foreach (GroupSite candidate in patrolSites)
                {
                    if (clashingSites.Contains(candidate)
                        || string.Equals(candidate.SideId, sideId, StringComparison.OrdinalIgnoreCase)
                        || (humanRivalOnly && !candidate.IsHuman))
                        continue;
                    List<GroupSite> others = avoid != null ? avoid.FindAll(site => site != candidate) : null;
                    if (TryFindSpot(candidate.Center, ClashMinDistance, ClashMaxDistance, spawn, MinPatrolDistanceFromSpawn, others, MinGroupSeparation, 40, out position))
                    {
                        rival = candidate;
                        return true;
                    }
                }
            }

            rival = null;
            position = Vector3.zero;
            return false;
        }

        /// <summary>
        /// Where two sides fight over the area of this patrol and one of them stands there, the patrol comes for them. When
        /// they are its own men, it belongs to the other side instead, if <paramref name="maySwitch"/>.
        /// </summary>
        private bool TryFindFront(DaytimePatrolGroupConfig config, List<GroupSite> sites, Vector3 spawn, bool isHuman, bool maySwitch,
            ref string factionId, ref string sideId, out GroupSite garrison, out Vector3 position)
        {
            position = Vector3.zero;
            garrison = null;
            RaidAreaConfig area = string.IsNullOrEmpty(config.AreaId) ? null
                : _raid.Territory.Find(one => string.Equals(one.LandmarkId, config.AreaId, StringComparison.OrdinalIgnoreCase));
            if (area == null || !WarPolicy.IsContested(area.Holder, area.Hold, area.Rival))
                return false;
            GroupSite there = sites.Find(site => string.Equals(site.LandmarkId, area.LandmarkId, StringComparison.OrdinalIgnoreCase));
            if (there == null || _clashingSites.Contains(there))
                return false;
            string side = sideId;
            if (string.Equals(there.SideId, side, StringComparison.OrdinalIgnoreCase))
            {
                side = string.Equals(area.Holder, side, StringComparison.OrdinalIgnoreCase) ? area.Rival : area.Holder;
                if (!isHuman || !maySwitch || !FactionStandingPolicy.IsKnownFaction(side))
                    return false;
            }

            if (!TryFindSpot(there.Center, ClashMinDistance, ClashMaxDistance, spawn, MinPatrolDistanceFromSpawn, sites.FindAll(site => site != there), MinGroupSeparation, 40, out position))
                return false;
            if (isHuman)
                factionId = side;
            sideId = side;
            garrison = there;
            return true;
        }

        private bool TryFindPatrolSpot(Vector3 spawn, List<GroupSite> sites, out Vector3 position, string preferredLandmark = "")
        {
            List<string> landmarks = new List<string>(_sector.GetAllLandmarkNames());
            landmarks.Sort(StringComparer.Ordinal);
            RaidWorldUtil.Shuffle(landmarks, _rng);
            if (!string.IsNullOrEmpty(preferredLandmark))
                landmarks.Insert(0, preferredLandmark);
            float openGroundRadius = Mathf.Max(MinOpenGroundRadius, _sector.SectorSpan * OpenGroundSpanFactor);

            foreach (float separation in new[] { MinGroupSeparation, RelaxedGroupSeparation })
            {
                foreach (string landmark in landmarks)
                {
                    float x, y, z;
                    if (_sector.TryGetLandmarkPosition(landmark, out x, out y, out z)
                        && TryFindSpot(new Vector3(x, 0f, z), 500f, 1600f, spawn, MinPatrolDistanceFromSpawn, sites, separation, 12, out position))
                        return true;
                }

                // A sector with few landmarks still has open ground around the player.
                if (TryFindSpot(spawn, MinPatrolDistanceFromSpawn, openGroundRadius, spawn, MinPatrolDistanceFromSpawn, sites, separation, 60, out position))
                    return true;
            }

            position = Vector3.zero;
            return false;
        }

        // ---- Placement ----

        private bool TryFindSpot(
            Vector3 around, float minRadius, float maxRadius, Vector3 spawn, float minSpawnDistance,
            List<GroupSite> avoid, float separation, int attempts, out Vector3 position, float minExtractDistance = 0f)
        {
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, minRadius, maxRadius);
                position = new Vector3(
                    around.x + Mathf.Cos(angle) * radius,
                    Core.getYpos(PosType.character, false),
                    around.z + Mathf.Sin(angle) * radius);

                if (RaidWorldUtil.FlatDistance(position, spawn) >= minSpawnDistance
                    && IsClearOf(position, avoid, separation)
                    && IsClearOfExtracts(position, minExtractDistance)
                    && IsUsable(position, spawn))
                    return true;
            }

            position = Vector3.zero;
            return false;
        }

        private static bool IsClearOf(Vector3 position, List<GroupSite> sites, float separation)
        {
            if (sites == null)
                return true;
            foreach (GroupSite site in sites)
            {
                if (RaidWorldUtil.FlatDistance(position, site.Center) < separation)
                    return false;
            }

            return true;
        }

        private static bool IsClearOfExtracts(Vector3 position, float minDistance)
        {
            if (minDistance <= 0f || PluginServices.Extracts == null || PluginServices.Extracts.Points == null)
                return true;
            foreach (ExtractionPointInfo point in PluginServices.Extracts.Points)
            {
                if (RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)) < minDistance)
                    return false;
            }

            return true;
        }

        private bool IsClearOfHvt(Vector3 position, float minDistance)
        {
            return !_hasHvtPosition || RaidWorldUtil.FlatDistance(position, _hvtPosition) >= minDistance;
        }

        /// <summary>Core chunks only, unless the group belongs to a place in the border skirts: anyone else would be stranded there.</summary>
        private bool IsUsable(Vector3 position, Vector3 reachableFrom, bool inBorder = false)
        {
            return (inBorder || _sector.IsPointInCoreSector(position.x, position.z, SectorInset))
                && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SectorInset)
                && Core.isPointWalkable(position)
                && !BiomeRaidSector.IsWater(position)
                && Core.canSpawnHere(position)
                && Core.canWalkFromTo(position, reachableFrom);
        }

        /// <summary>A free spot 80 to 200 from the group's centre. False when there is none; the member is then left out.</summary>
        private bool TryFindMemberSpot(Vector3 center, out Vector3 spot, bool inBorder = false)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, 80f, 200f);
                spot = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                if (IsUsable(spot, center, inBorder) && IsClearOfMembers(spot))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        /// <summary>Characters spawned this frame are not in the physics scene yet, so canSpawnHere cannot see them.</summary>
        private bool IsClearOfMembers(Vector3 spot)
        {
            foreach (Character character in _owned)
            {
                if (character != null && RaidWorldUtil.FlatDistance(spot, character.transform.position) < MinMemberSpacing)
                    return false;
            }

            return true;
        }

        private Character Spawn(
            Vector3 position, string prefabName, string encounterId, EncounterOrigin origin, string dropTierId, bool groupIsHuman, bool rangedArmed,
            string rangedArchetype, string factionId = "", Person given = null, bool leads = false)
        {
            // Only the carrier needs his hands free.
            Person person = given;
            if (given != null)
                prefabName = given.Model;
            else if (!RaidPeople.TryCast(factionId, ref prefabName, encounterId == HaulerGroupId && !rangedArmed && prefabName == ArmedScavConfigurator.GunmanPrefab, out person))
                return null;
            string spawnId = "day/" + encounterId + "/" + _nextSpawnNumber++;
            int level = leads ? ArmsPolicy.Officer : ArmsLevel(origin, encounterId);
            int seed = EncounterDropService.StableHash(person != null ? person.Id : _sessionId + spawnId);
            string melee = rangedArmed || encounterId == BaseGroupPrefix + "prisoner" ? null : MeleeFor(prefabName, level, seed);
            Character character = SpawnStationed(Player.Instance.gameObject, position, melee != null ? ArmedScavConfigurator.GunmanPrefab : prefabName, _diagnostics);
            if (character == null)
                return null;

            _owned.Add(character);
            _awaitingCulling.Add(character);
            if (!string.IsNullOrEmpty(factionId))
            {
                FactionCombatAdapter.ConfigureFactionMember(character, RaidEncounterIdentity.IsHumanPrefab(prefabName), factionId, IsFactionHostile(factionId));
                RegisterFactionCharacter(character);
            }
            else
            {
                FactionCombatAdapter.ConfigureGroupMember(character, RaidEncounterIdentity.IsHumanPrefab(prefabName), groupIsHuman);
            }
            if (rangedArmed)
                GunmanCover.Arm(character, _diagnostics, rangedArchetype, level, seed, factionId);
            else if (melee != null)
                MeleeArms.Arm(character, melee, ArmedScavConfigurator.PartsFor(melee, level, factionId, seed));

            RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                character, _sessionId, encounterId, spawnId, origin, EncounterLootPolicy.AllowSalvageAndCorpse,
                RaidEncounterIdentity.CategoryForPrefab(prefabName), dropTierId, factionId);
            RaidPeople.Enlist(character, identity, person);
            return character;
        }

        /// <summary>What a man with a melee weapon has instead of the one of his model, or null.</summary>
        private static string MeleeFor(string prefabName, int level, int seed)
        {
            EnemyMelee other = ArmsPolicy.MeleeOf(prefabName) == null ? null : ArmsPolicy.PickMelee(PluginServices.Catalog?.Arms, level, new System.Random(seed));
            return other != null && MeleeArms.Knows(other.TypeId) ? other.TypeId : null;
        }

        /// <summary>How good a weapon a man in this place has.</summary>
        internal int ArmsLevel(EncounterOrigin origin, string encounterId)
        {
            if (origin == EncounterOrigin.HvtBoss)
                return ArmsPolicy.Boss;
            if (origin == EncounterOrigin.HvtGuard || encounterId == BaseGroupPrefix + "chief")
                return ArmsPolicy.Officer;
            return ArmsPolicy.LevelOf(_raid != null ? _raid.ThreatTier : 0);
        }

        /// <summary>
        /// Spawns a character that holds its ground around a position until the player comes. Null when it fails.
        /// </summary>
        internal static Character SpawnStationed(GameObject reference, Vector3 position, string prefabName, IDiagnosticsService diagnostics)
        {
            try
            {
                float distance = Mathf.Max(1f, RaidWorldUtil.FlatDistance(reference.transform.position, position));
                // With a non-zero offset Darkwood spawns at offset * distance in world space, not relative to the target.
                Character character = Singleton<CharacterSpawner>.Instance.spawnCharacterAround(
                    reference, position / distance, distance, prefabName, false, false, false, false);
                if (character == null)
                    return null;

                // Character.checkStuff removes "temporary" characters more than 3500 from the player,
                // which is most of the sector.
                character.temporarySpawned = false;
                ReleaseStoryCharacter(character);
                // The spawner copies the waypoints of the player's location; without any, a character roams its own post.
                character.setWaypoints(new List<Waypoint>());
                character.noWaypoints = true;
                character.noWaypointsCanBeInLocation = true;
                return character;
            }
            catch (Exception ex)
            {
                diagnostics?.LogWarning("Encounters: spawning '" + prefabName + "' failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// The Wolfman comes as a trader who stands still and keeps the peace. Without that part he is an ordinary
        /// fighter, and his death is no story event.
        /// </summary>
        private static void ReleaseStoryCharacter(Character character)
        {
            NPC npc = character.GetComponent<NPC>();
            if (npc == null)
                return;
            // At once: Character.init reads them in the next frame.
            UnityEngine.Object.DestroyImmediate(npc);
            character.npc = null;
            foreach (EventTriggers triggers in character.GetComponentsInChildren<EventTriggers>(true))
                UnityEngine.Object.DestroyImmediate(triggers);
            foreach (GameEvents events in character.GetComponentsInChildren<GameEvents>(true))
                UnityEngine.Object.DestroyImmediate(events);
            character.aggressiveness = Aggressiveness.attackOnSight;
            character.idleAniWhenNeutral = string.Empty;
            character.ignoreMe = false;
            character.dontMove = false;
            character.usesCustomWaypoints = false;
        }

        /// <summary>
        /// Hands the character to the world grid like Darkwood's own roaming characters. It sleeps until the player is
        /// near, so clashes are not over before anyone can see them.
        /// </summary>
        private void RegisterForCulling(Character character)
        {
            WorldGrid grid = Singleton<WorldGrid>.Instance;
            if (character == null || !character.alive || grid == null)
                return;
            try
            {
                grid.registerToNode(character.gameObject, WorldGrid.Cullable.Type.moveable);
                CullableObject cullable = character.GetComponent<CullableObject>();
                if (cullable != null && cullable.node != null && !cullable.node.entered)
                {
                    character.gameObject.SetActive(false);
                }
                else if (cullable != null)
                {
                    // Its OnEnable came too early to learn that this one moves between the cells of the grid.
                    cullable.enabled = false;
                    cullable.enabled = true;
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Encounters: culling setup for " + character.name + " failed: " + ex.Message);
            }
        }
    }
}
