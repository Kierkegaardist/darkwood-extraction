using System;
using System.Collections.Generic;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using Core = global::Core;
    using CullableObject = global::CullableObject;
    using Player = global::Player;
    using Waypoint = global::Waypoint;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Fills the sector with patrols and compound defenders at the start of a raid and puts one named boss at a
    /// landmark. Nothing respawns, so every kill and every drop of the day is finite.
    /// </summary>
    public sealed class EncounterDirector : IEncounterDirector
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
        private const string SilentForestSector = "silent_forest";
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

        internal static readonly string[] CompassNames =
        {
            "NORTH", "NORTH-EAST", "EAST", "SOUTH-EAST", "SOUTH", "SOUTH-WEST", "WEST", "NORTH-WEST"
        };

        private sealed class GroupSite
        {
            public Vector3 Center;
            public bool IsHuman;
            public string SideId = string.Empty;
        }

        private readonly IRaidDropService _drops;
        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Character> _owned = new List<Character>();
        private readonly List<Character> _awaitingCulling = new List<Character>();
        private readonly List<Character> _trackedFactionCharacters = new List<Character>();
        private readonly Dictionary<string, int> _initialFactionStanding = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _provokedFactions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _visitingRivals = new List<string>();
        private readonly HashSet<string> _countedSpawns = new HashSet<string>(StringComparer.Ordinal);

        private string _homeFactionId = string.Empty;

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private System.Random _rng;
        private long _sessionId;
        private int _nextSpawnNumber;
        private float _cullingTimer;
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

        /// <summary>The boss's actual post, not its landmark. For placement only; the player is never told.</summary>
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
            _raid = raid;
            _sector = sector;
            _rng = new System.Random(worldSeed ^ SeedSalt);
            _hvtKeyRng = new System.Random(worldSeed ^ HvtKeySeedSalt);
            InitFactionState(raid, worldSeed);
            CapturedFacts.SectorId = raid.SectorId ?? string.Empty;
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
            }
        }

        public void Tick(long sessionGenerationId, LightPhase lightPhase, float deltaTime)
        {
            if (_raid == null || sessionGenerationId != _sessionId || deltaTime <= 0f || _awaitingCulling.Count == 0)
                return;

            _cullingTimer += deltaTime;
            if (_cullingTimer < CullingDelaySeconds)
                return;

            foreach (Character character in _awaitingCulling)
                RegisterForCulling(character);
            _awaitingCulling.Clear();
        }

        public void Cleanup()
        {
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
            _awaitingCulling.Clear();
            _trackedFactionCharacters.Clear();
            _initialFactionStanding.Clear();
            _provokedFactions.Clear();
            _visitingRivals.Clear();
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

            if (identity.IsHvt)
            {
                HvtIntel.Defeated = true;
                HvtIntel.Active = false;
                _diagnostics?.LogInfo("Encounters: " + identity.HvtName + " is dead" + (creditedToPlayer ? "." : ", but not by the player."));
            }

            if (!creditedToPlayer)
                return;

            CountPlayerKill(identity.CategoryTag);
            if (identity.IsHvt)
            {
                CapturedFacts.HvtDefeated = true;
                CapturedFacts.HvtName = identity.HvtName;
            }

            if (!string.IsNullOrEmpty(identity.FactionId))
            {
                var descriptor = FactionStandingPolicy.Find(identity.FactionId);
                if (descriptor != null)
                {
                    CapturedFacts.FactionKills.TryGetValue(descriptor.FactionId, out var prev);
                    CapturedFacts.FactionKills[descriptor.FactionId] = prev + 1;

                    bool wasHostile = IsFactionHostile(descriptor.FactionId);
                    ProvokeFaction(descriptor.FactionId, "MEMBER KILLED", null, 0f, false);
                    var merchantName = PluginServices.Catalog?.FindMerchant(descriptor.MerchantId)?.DisplayName ?? descriptor.ShortName;
                    string toast = wasHostile
                        ? merchantName.ToUpperInvariant() + " STANDING -1 (" + descriptor.ShortName + " KILLED)"
                        : descriptor.DisplayName + " HOSTILE \u2022 " + merchantName.ToUpperInvariant() + " STANDING -1";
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
            _homeFactionId = FactionStandingPolicy.HomeFactionForSector(raid.SectorId, PluginServices.Catalog);

            CampaignProfile profile = PluginServices.Coordinator?.CurrentProfile;
            for (int i = 0; i < FactionStandingPolicy.All.Count; i++)
            {
                string id = FactionStandingPolicy.All[i].FactionId;
                _initialFactionStanding[id] = FactionStandingPolicy.GetStanding(profile, id);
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

            bool isHuman = RaidEncounterIdentity.IsHumanPrefab(config.BossPrefab);
            sites.Add(new GroupSite { Center = post, IsHuman = isHuman, SideId = isHuman ? "army" : "mutant" });
            PublishIntel(config, area, areaPosition, spawn);
            HvtPlaced = true;

            boss.gameObject.AddComponent<HvtBehaviorController>().Initialize(boss, _raid.SectorId);
            if (IsSector(SilentForestSector))
                PlaceHvtCamp(post);

            int guards = SpawnHvtGuards(config, post, isHuman);
            _diagnostics?.RecordCheck("encounters", "hvt_placed", true,
                config.BossName + " at " + placement + ", guards " + guards + "/" + config.GuardCount);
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
                // The Packmaster's dogs would otherwise run from the first shot.
                if (IsSector(DryMeadowSector))
                    guard.afraidOfGunshots = false;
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

        /// <summary>Deliberately vague: an area name and one of eight directions, never a position or a pin.</summary>
        private void PublishIntel(HvtBossConfig config, string area, Vector3 areaPosition, Vector3 spawn)
        {
            int octant = Mathf.RoundToInt(RaidWorldUtil.Bearing(spawn, areaPosition) / 45f) % 8;
            HvtIntel.Active = true;
            HvtIntel.Defeated = false;
            HvtIntel.BossName = config.BossName ?? string.Empty;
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
            foreach (PoiDefenderGroupConfig config in _raid.PoiDefenders)
            {
                if (config == null || string.IsNullOrEmpty(config.LandmarkId) || config.MaxCount <= 0
                    || config.Prefabs == null || config.Prefabs.Count == 0)
                    continue;

                float x, y, z;
                if (!_sector.TryGetLandmarkPosition(config.LandmarkId, out x, out y, out z))
                {
                    _diagnostics?.LogInfo("Encounters: landmark '" + config.LandmarkId + "' of defenders '" + config.GroupId + "' is not in this sector.");
                    continue;
                }

                Vector3 post;
                if (!TryFindPoiPost(new Vector3(x, 0f, z), spawn, out post))
                {
                    _diagnostics?.LogWarning("Encounters: no room for defenders '" + config.GroupId + "' at " + config.LandmarkId + ".");
                    continue;
                }

                bool isHuman = IsScavRole(config.Role);
                string factionId = isHuman ? _homeFactionId : string.Empty;
                int spawned = SpawnGroup(post, config.Prefabs, config.MinCount, config.MaxCount, config.GroupId,
                    EncounterOrigin.PoiDefender, config.DropTierId, isHuman, config.RangedArmed, config.RangedArchetype, factionId);
                if (spawned == 0)
                    continue;

                sites.Add(new GroupSite { Center = post, IsHuman = isHuman, SideId = isHuman ? (string.IsNullOrEmpty(factionId) ? "army" : factionId) : "mutant" });
                groups++;
                defenders += spawned;
            }

            _diagnostics?.RecordCheck("encounters", "poi_defenders_placed", true,
                groups + "/" + _raid.PoiDefenders.Count + " compounds, " + defenders + " defenders");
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
            HashSet<GroupSite> clashingSites = new HashSet<GroupSite>();
            int clashesPlanned = 0;
            int maxClashes = Math.Max(1, _raid.MaxPlannedClashes);
            int groups = 0;
            int scavIndex = 0;
            for (int i = 0; i < _raid.MaxDaytimePatrolGroups; i++)
            {
                DaytimePatrolGroupConfig config = configs[i % configs.Count];
                bool isHuman = IsScavRole(config.Role);
                string factionId = isHuman ? PickPatrolFaction(scavIndex++) : string.Empty;
                string sideId = isHuman ? (string.IsNullOrEmpty(factionId) ? "army" : factionId) : "mutant";
                Vector3 center = Vector3.zero;
                GroupSite rival = null;
                bool clashes = clashesPlanned < maxClashes
                    // A lone clash may start anywhere next to its rival. Several must stay apart, or they become one brawl.
                    && TryFindRivalSpot(isHuman, sideId, patrolSites, clashingSites, maxClashes > 1 ? sites : null, spawn, out rival, out center);
                if (!clashes && !TryFindPatrolSpot(spawn, sites, out center))
                {
                    _diagnostics?.LogWarning("Encounters: no room for patrol '" + config.GroupId + "'.");
                    continue;
                }

                if (SpawnPatrolGroup(config, i, center, isHuman, factionId) == 0)
                    continue;
                GroupSite site = new GroupSite { Center = center, IsHuman = isHuman, SideId = sideId };
                sites.Add(site);
                patrolSites.Add(site);
                groups++;
                if (clashes)
                {
                    clashingSites.Add(rival);
                    clashingSites.Add(site);
                    clashesPlanned++;
                }
            }

            _diagnostics?.RecordCheck("encounters", "patrols_placed", groups > 0,
                groups + "/" + _raid.MaxDaytimePatrolGroups + " groups, " + ActiveDaytimeCount + " enemies in total, planned clashes " + clashesPlanned + "/" + maxClashes);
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

            // Only Redneck02 can shoot; an armed group goes through the list in order, so it always leads.
            string archetype = IsSector(DryMeadowSector) ? ArmedScavConfigurator.PistolArchetype : ArmedScavConfigurator.ShotgunArchetype;
            int spawned = SpawnGroup(center, new List<string> { "Redneck02", "Redneck" }, ConvoySize, ConvoySize, ConvoyGroupId,
                EncounterOrigin.DaytimePatrol, "scav_drop", true, true, archetype, _homeFactionId);
            if (spawned > 0)
                sites.Add(new GroupSite { Center = center, IsHuman = true, SideId = string.IsNullOrEmpty(_homeFactionId) ? "army" : _homeFactionId });
            _diagnostics?.RecordCheck("encounters", "convoy_placed", spawned > 0, spawned + "/" + ConvoySize + " scavs, " + archetype);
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
            for (int i = 0; i < count; i++)
            {
                // Armed groups go through the list in order: its first entry is the prefab that can shoot.
                int pick = rangedArmed ? i % prefabs.Count : _rng.Next(prefabs.Count);
                Vector3 position = center;
                if (i > 0 && !TryFindMemberSpot(center, out position))
                    continue;
                if (Spawn(position, prefabs[pick], encounterId, origin, dropTierId, isHuman, rangedArmed, rangedArchetype, factionId) != null)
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

        private bool TryFindPatrolSpot(Vector3 spawn, List<GroupSite> sites, out Vector3 position)
        {
            List<string> landmarks = new List<string>(_sector.GetAllLandmarkNames());
            landmarks.Sort(StringComparer.Ordinal);
            RaidWorldUtil.Shuffle(landmarks, _rng);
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

        /// <summary>Core chunks only: in the narrow border skirts a group would be stranded.</summary>
        private bool IsUsable(Vector3 position, Vector3 reachableFrom)
        {
            return _sector.IsPointInCoreSector(position.x, position.z, SectorInset)
                && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SectorInset)
                && Core.isPointWalkable(position)
                && Core.canSpawnHere(position)
                && Core.canWalkFromTo(position, reachableFrom);
        }

        /// <summary>A free spot 80 to 200 from the group's centre. False when there is none; the member is then left out.</summary>
        private bool TryFindMemberSpot(Vector3 center, out Vector3 spot)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, 80f, 200f);
                spot = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                if (IsUsable(spot, center) && IsClearOfMembers(spot))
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
            string rangedArchetype, string factionId = "")
        {
            Character character = SpawnStationed(Player.Instance.gameObject, position, prefabName, _diagnostics);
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
                ArmedScavConfigurator.TryArm(character, _diagnostics, rangedArchetype);

            string spawnId = "day/" + encounterId + "/" + _nextSpawnNumber++;
            RaidEncounterIdentity.Attach(
                character, _sessionId, encounterId, spawnId, origin, EncounterLootPolicy.AllowSalvageAndCorpse,
                RaidEncounterIdentity.CategoryForPrefab(prefabName), dropTierId, factionId);
            return character;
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
                    character.gameObject.SetActive(false);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Encounters: culling setup for " + character.name + " failed: " + ex.Message);
            }
        }
    }

    /// <summary>What sets one sector's boss apart in a fight. Sleeps with the boss while the world grid hides him.</summary>
    internal sealed class HvtBehaviorController : MonoBehaviour
    {
        private const float HowlIntervalSeconds = 15f;
        private const float HowlRadius = 1200f;
        private const float SwampCallIntervalSeconds = 15f;
        private const float SwampCallRadius = 1200f;
        private const float EnrageHealthFraction = 0.5f;
        private const float EnragedChaseSpeed = 13f;
        private const float EnragedLeapInterval = 3f;
        private const string LeapAttackName = "skok";

        private Character _boss;
        private bool _callsPack;
        private bool _enrages;
        private bool _callsSwamp;
        private float _nextHowlTime;
        private float _nextSwampCallTime;

        public void Initialize(Character boss, string sectorId)
        {
            _boss = boss;
            _callsPack = string.Equals(sectorId, EncounterDirector.DryMeadowSector, StringComparison.OrdinalIgnoreCase);
            _enrages = string.Equals(sectorId, EncounterDirector.OldWoodsSector, StringComparison.OrdinalIgnoreCase);
            _callsSwamp = string.Equals(sectorId, EncounterDirector.SwampSectorId, StringComparison.OrdinalIgnoreCase);
            enabled = _callsPack || _enrages || _callsSwamp;
        }

        private void Update()
        {
            if (_boss == null || !_boss.alive || _boss.dying)
                return;
            if (_callsPack && Time.time >= _nextHowlTime && IsHuntingPlayer())
            {
                _nextHowlTime = Time.time + HowlIntervalSeconds;
                CallPack();
            }

            if (_callsSwamp && Time.time >= _nextSwampCallTime && IsHuntingPlayer())
            {
                _nextSwampCallTime = Time.time + SwampCallIntervalSeconds;
                CallSwamp();
            }

            // Health is still 0 until Character.init has run.
            if (_enrages && _boss.Health > 0f && _boss.Health <= _boss.maxHealth * EnrageHealthFraction)
            {
                _enrages = false;
                Enrage();
            }
        }

        private bool IsHuntingPlayer()
        {
            return _boss.target != null && _boss.target.GetComponent<Player>() != null;
        }

        private void CallPack()
        {
            RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "dog_howl");
            AlertAllies(HowlRadius, true);
        }

        /// <summary>Draws the swamp's mutants to the player. Unlike the howl, it leaves sleeping ones asleep.</summary>
        private void CallSwamp()
        {
            RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "swamper_aggressive", "swamper_prepare");
            AlertAllies(SwampCallRadius, false);
        }

        private void AlertAllies(float radius, bool isAggressiveAction)
        {
            // Finds active characters only; the ones the world grid put to sleep are too far away anyway.
            foreach (Character ally in FindObjectsOfType<Character>())
            {
                if (ally != _boss && ally.alive && !ally.dying && ally.faction == _boss.faction
                    && RaidWorldUtil.FlatDistance(ally.transform.position, _boss.transform.position) <= radius)
                    ally.beAlerted(_boss.target, isAggressiveAction);
            }
        }

        private void Enrage()
        {
            RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "chomper_crackScream");
            _boss.chaseSpeed = Mathf.Max(_boss.chaseSpeed, EnragedChaseSpeed);

            // A copy with the same order, so no list shared with other chompers changes.
            List<Character.Attack> attacks = ArmedScavConfigurator.CloneAttacks(_boss);
            foreach (Character.Attack attack in attacks)
            {
                if (string.Equals(attack.name, LeapAttackName, StringComparison.OrdinalIgnoreCase))
                    attack.attackInterval = Mathf.Min(attack.attackInterval, EnragedLeapInterval);
            }

            _boss.attacks = attacks;
        }
    }
}
