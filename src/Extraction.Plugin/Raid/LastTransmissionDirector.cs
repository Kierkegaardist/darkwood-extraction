using System;
using System.Collections.Generic;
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
    using Inventory = global::Inventory;
    using MapElement = global::MapElement;
    using Player = global::Player;

    /// <summary>Mid-raid temptation: a guarded high-value crate, placed far from the exits on purpose.</summary>
    public sealed class LastTransmissionDirector : ILastTransmissionService
    {
        private const string CratePrefabPath = "Prefabs/Loot_Containers/_Locations/LootContainer_MetalCrate_big_2A";
        private const string CacheTargetId = "last_transmission_cache";
        private const float BannerSeconds = 10f;
        private const float MinGuardDistanceFromPlayer = 900f;
        private const string ReservationOwner = "last_transmission";
        private const string HvtOwner = "hvt";
        private const int KeySeedSalt = 0x4C544B59;

        /// <summary>However good the radio is, the player has to spend some time in the sector first.</summary>
        private const float EarliestTriggerSeconds = 60f;

        private const float RetryDelaySeconds = 5f;
        private const int RetriesBeforeClearings = 3;
        private const int MaxCacheFailures = 5;

        // Last resort when no landmark works: open ground, still well away from the player and the exits.
        private const string ClearingName = "UNMARKED CLEARING";
        private const float SpawnInset = -120f;
        private const float MinClearingDistanceFromPlayer = 900f;
        private const float MinSearchRadius = 5000f;
        private const float DefaultSectorSpan = 6000f;
        private const float SearchRadiusSpanFactor = 0.65f;
        private const float MinClearingDistanceFromExtracts = 450f;
        private const int ClearingAttempts = 200;
        private const int ClearingCandidates = 8;
        private const float MinGuardSpacing = 60f;

        // Preferred distance from the player first; closer landmarks only when nothing further works.
        private static readonly float[] MinLandmarkDistances = { 2200f, 1500f, 900f };

        private sealed class Landmark
        {
            public string Name;
            public string Id;
            public Vector3 Position;
            public float Score;

            /// <summary>Open ground rather than a landmark; it has no id to reserve.</summary>
            public bool IsClearing;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Queue<Landmark> _candidates = new Queue<Landmark>();
        private readonly List<Character> _guards = new List<Character>();

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private IExtractionService _extracts;
        private ILootService _loot;
        private System.Random _rng;
        private long _sessionId;
        private int _worldSeed;
        private float _triggerAtSeconds;
        private bool _candidatesBuilt;
        private int _retryCount;
        private float _nextRetryAt;
        private int _cacheFailures;
        private bool _finished;
        private GameObject _cache;
        private Vector3 _cachePosition;
        private Inventory _cacheInventory;
        private MapElement _pin;

        public LastTransmissionDirector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
            State = new TransmissionState();
        }

        public TransmissionState State { get; private set; }

        /// <summary>How far from the player the cache search looks. Grows with the sector.</summary>
        private float MaxSearchRadius
        {
            get { return Mathf.Max(MinSearchRadius, (_sector != null ? _sector.SectorSpan : DefaultSectorSpan) * SearchRadiusSpanFactor); }
        }

        public void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, IExtractionService extracts, ILootService loot)
        {
            Cleanup();
            _sessionId = sessionGenerationId;
            _raid = raid;
            _worldSeed = worldSeed;
            _sector = sector;
            _extracts = extracts;
            _loot = loot;
            _rng = new System.Random(worldSeed ^ 0x6C617374);
            _triggerAtSeconds = raid != null ? ResolveTriggerSeconds(raid) : float.PositiveInfinity;
        }

        /// <summary>The Field Radio upgrade picks up the signal earlier.</summary>
        private float ResolveTriggerSeconds(RaidDefinition raid)
        {
            float lead = 0f;
            try
            {
                IRaidCoordinator coordinator = PluginServices.Coordinator;
                if (coordinator != null && coordinator.CurrentProfile != null)
                {
                    lead = Mathf.Max(0f, CapacityPlanResolver.Resolve(coordinator.CurrentProfile, PluginServices.Catalog).LastTransmissionLeadSeconds);
                    float perkLead = PluginServices.OvenPerks?.ResolveModifiers(coordinator.CurrentProfile).LastTransmissionLeadBonusSeconds ?? 0f;
                    lead += Mathf.Max(0f, perkLead);
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Last Transmission: reading the radio upgrade failed: " + ex.Message);
            }

            return Mathf.Max(EarliestTriggerSeconds, raid.LastTransmissionTriggerElapsedSeconds - lead);
        }

        public void Tick(long sessionGenerationId, float elapsedRaidSeconds, float deltaTime)
        {
            if (sessionGenerationId != _sessionId || _raid == null)
                return;

            if (State.Triggered)
            {
                State.BannerRemainingSeconds = Mathf.Max(0f, State.BannerRemainingSeconds - deltaTime);
                UpdateNavigation();
                return;
            }

            if (_finished || elapsedRaidSeconds < _triggerAtSeconds || elapsedRaidSeconds < _nextRetryAt || !RaidWorldUtil.IsPlayerAlive())
                return;

            // Paths are measured from the player, so from outside the sector every landmark would be rejected.
            Vector3 position;
            if (_sector != null && RaidWorldUtil.TryGetPlayerPosition(out position) && !_sector.IsPointInSector(position.x, position.z))
                return;

            if (!_candidatesBuilt)
            {
                BuildCandidates();
                _candidatesBuilt = true;
            }

            if (_candidates.Count == 0)
            {
                // The player may be next to the only free landmark. Try again from wherever they are then.
                _retryCount++;
                _nextRetryAt = elapsedRaidSeconds + RetryDelaySeconds;
                _candidatesBuilt = false;
                if (_retryCount == 1 || _retryCount == RetriesBeforeClearings + 1)
                    _diagnostics?.RecordCheck("last_transmission", "cache_placed", false,
                        "no reachable spot yet, attempt " + _retryCount + "; retrying every " + (int)RetryDelaySeconds + "s");
                return;
            }

            // Each candidate needs an A* query, so test one per tick to avoid a visible hitch.
            TryPlaceAt(_candidates.Dequeue());
        }

        public void OnCacheInteracted(long sessionGenerationId, string targetId)
        {
            if (sessionGenerationId != _sessionId || !State.Triggered || !string.Equals(targetId, CacheTargetId, StringComparison.Ordinal))
                return;

            Player player = Player.Instance;
            if (player == null || !RaidWorldUtil.IsPlayerAlive())
                return;

            Inventory inventory = _cache != null ? _cache.GetComponent<Inventory>() : null;
            if (inventory == null)
            {
                _diagnostics?.LogError("Last Transmission: the cache has no Inventory to open.");
                return;
            }

            _cacheInventory = inventory;
            if (inventory.open)
                return;

            // Same sequence as Item.openInventory.
            try
            {
                player.initiateOpenCloseInventory(inventory);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Last Transmission: opening the cache failed: " + ex.Message);
                // Inventory.show sets this first; left on, it would block every later attempt.
                inventory.open = false;
                return;
            }

            if (!inventory.open)
                return;

            if (!State.Looted)
            {
                State.Looted = true;
                _diagnostics?.LogInfo("Last Transmission: cache opened.");
                if (PluginServices.Coordinator != null)
                    PluginServices.Coordinator.NotifyLastTransmissionLooted(sessionGenerationId);
            }

            _cacheInventory.RefreshingItems = true;
            RaidWorldUtil.PlayFirstValid(_cachePosition, 1f, "open_drawer");
            player.deselectObject(true);
        }

        public void Cleanup()
        {
            RaidWorldUtil.RemoveMapPin(_pin);
            if (_cache != null)
                UnityEngine.Object.Destroy(_cache);
            foreach (Character guard in _guards)
            {
                if (guard != null)
                    UnityEngine.Object.Destroy(guard.gameObject);
            }

            _guards.Clear();
            _pin = null;
            _cache = null;
            _cacheInventory = null;
            _cachePosition = Vector3.zero;
            _triggerAtSeconds = 0f;
            _candidates.Clear();
            _candidatesBuilt = false;
            _retryCount = 0;
            _nextRetryAt = 0f;
            _cacheFailures = 0;
            _finished = false;
            _raid = null;
            _sector = null;
            _extracts = null;
            _loot = null;
            _rng = null;
            _sessionId = 0;
            State = new TransmissionState();
        }

        private void BuildCandidates()
        {
            Vector3 player;
            if (_sector == null || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            Dictionary<Vector3, string> ids = MapLandmarkIds();
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            string bossLandmark = encounters != null ? encounters.HvtLandmarkId : string.Empty;
            List<Landmark> shared = new List<Landmark>();
            HashSet<Vector3> seen = new HashSet<Vector3>();
            foreach (float minDistance in MinLandmarkDistances)
            {
                List<(string Name, float X, float Y, float Z)> found;
                if (!_sector.TryGetDistantLandmarkPositions(player.x, player.z, minDistance, out found))
                    continue;

                List<Landmark> tier = new List<Landmark>();
                foreach ((string Name, float X, float Y, float Z) entry in found)
                {
                    Vector3 position = new Vector3(entry.X, entry.Y, entry.Z);
                    if (!seen.Add(position) || IsExcluded(position))
                        continue;

                    string id;
                    if (!ids.TryGetValue(position, out id))
                        id = entry.Name;
                    Landmark landmark = new Landmark { Name = entry.Name, Id = id, Position = position, Score = Inconvenience(position, player) };
                    // The boss can live at a landmark that is reserved for the shortcut exit.
                    if (bossLandmark.Length > 0 && string.Equals(id, bossLandmark, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (reservations == null || !reservations.IsReserved(id))
                        tier.Add(landmark);
                    // Reserving again only succeeds for the current owner, so this asks whether the boss holds it.
                    else if (!reservations.TryReserve(id, HvtOwner))
                        shared.Add(landmark);
                }

                tier.Sort((a, b) => b.Score.CompareTo(a.Score));
                foreach (Landmark landmark in tier)
                    _candidates.Enqueue(landmark);
            }

            // In a small sector, sharing with the shortcut exit beats having no cache. The boss's landmark stays off limits.
            foreach (Landmark landmark in shared)
                _candidates.Enqueue(landmark);

            if (_retryCount >= RetriesBeforeClearings)
                AddClearings(player);
        }

        private void AddClearings(Vector3 player)
        {
            int added = 0;
            float maxRadius = MaxSearchRadius;
            for (int attempt = 0; attempt < ClearingAttempts && added < ClearingCandidates; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, MinClearingDistanceFromPlayer, maxRadius);
                Vector3 position = new Vector3(player.x + Mathf.Cos(angle) * radius, 0f, player.z + Mathf.Sin(angle) * radius);
                if (!IsClearingAllowed(position, player) || !Core.isPointWalkable(position) || !Core.canSpawnHere(position))
                    continue;

                _candidates.Enqueue(new Landmark { Name = ClearingName, Id = string.Empty, Position = position, IsClearing = true });
                added++;
            }
        }

        private bool IsClearingAllowed(Vector3 position, Vector3 player)
        {
            return RaidWorldUtil.FlatDistance(position, player) >= MinClearingDistanceFromPlayer
                && _sector.IsPointInCoreSector(position.x, position.z, SpawnInset)
                && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SpawnInset)
                && NearestExtractDistance(position) >= MinClearingDistanceFromExtracts
                && !IsExcluded(position);
        }

        /// <summary>True on ground another system keeps for itself, such as the surroundings of the vault.</summary>
        private static bool IsExcluded(Vector3 position)
        {
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            return reservations != null && reservations.IsExcluded(position.x, position.z, ReservationOwner);
        }

        /// <summary>The sector lists landmarks by localised name, but reservations use their ids. Positions link the two.</summary>
        private Dictionary<Vector3, string> MapLandmarkIds()
        {
            Dictionary<Vector3, string> ids = new Dictionary<Vector3, string>();
            foreach (string id in _sector.GetAllLandmarkNames())
            {
                float x, y, z;
                if (_sector.TryGetLandmarkPosition(id, out x, out y, out z))
                    ids[new Vector3(x, y, z)] = id;
            }

            return ids;
        }

        /// <summary>Higher when the nearest exit is far from the cache; distance from the player counts less.</summary>
        private float Inconvenience(Vector3 position, Vector3 player)
        {
            float nearestExtract = NearestExtractDistance(position);
            if (float.IsInfinity(nearestExtract))
                nearestExtract = 0f;
            return nearestExtract + Mathf.Min(RaidWorldUtil.FlatDistance(position, player), MaxSearchRadius) * 0.4f;
        }

        /// <summary>Infinite when the raid has no exits.</summary>
        private float NearestExtractDistance(Vector3 position)
        {
            float nearest = float.PositiveInfinity;
            if (_extracts != null)
            {
                foreach (ExtractionPointInfo point in _extracts.Points)
                    nearest = Mathf.Min(nearest, RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)));
            }

            return nearest;
        }

        private void TryPlaceAt(Landmark landmark)
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            Vector3 position;
            using (new UnityRandomScope(_worldSeed ^ _candidates.Count ^ (_retryCount << 8)))
                position = Core.getWalkablePointAround(new Vector3(landmark.Position.x, 0f, landmark.Position.z));

            float pathLength;
            if (position == Vector3.zero
                // A landmark can sit in a border skirt; the cache never does.
                || !_sector.IsPointInCoreSector(position.x, position.z)
                || !RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z)
                // Snapping to walkable ground can move the spot, also into an exclusion.
                || IsExcluded(position)
                || (landmark.IsClearing && !IsClearingAllowed(position, player))
                || !_sector.ValidatePathStaysInSector(player.x, player.z, position.x, position.z, out pathLength))
                return;

            try
            {
                SpawnCache(position);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Last Transmission: placing the cache failed: " + ex.Message);
                RaidWorldUtil.RemoveMapPin(_pin);
                _pin = null;
                if (_cache != null)
                    UnityEngine.Object.Destroy(_cache);
                _cache = null;
                _cacheInventory = null;
                // A broken prefab or loot table fails everywhere; do not log that error for the rest of the raid.
                if (++_cacheFailures >= MaxCacheFailures)
                {
                    _finished = true;
                    _diagnostics?.RecordCheck("last_transmission", "cache_placed", false, "creating the cache keeps failing");
                }

                return;
            }

            if (!landmark.IsClearing)
                PluginServices.Reservations?.TryReserve(landmark.Id, ReservationOwner);
            State.Triggered = true;
            State.LandmarkName = landmark.Name;
            State.WorldX = _cachePosition.x;
            State.WorldZ = _cachePosition.z;
            State.BannerRemainingSeconds = BannerSeconds;
            State.Message = "RADIO INTERCEPT: CACHE SIGNAL AT " + landmark.Name.ToUpperInvariant();
            UpdateNavigation();

            int guards = SpawnGuards(player);
            RaidWorldUtil.PlayFirstValid(player, 0.5f, "radio_message_01_end");
            _diagnostics?.RecordCheck("last_transmission", "cache_placed", true,
                landmark.Name + ", path " + (int)pathLength + ", guards " + guards);
        }

        private void SpawnCache(Vector3 position)
        {
            _cachePosition = Core.getYPos(position, PosType.objects, false);
            bool usedFallback;
            _cache = RaidWorldUtil.SpawnPrefab(CratePrefabPath, _cachePosition, "LastTransmissionCache", new Vector3(90f, 60f, 60f), out usedFallback);
            if (usedFallback)
                _diagnostics?.LogWarning("Last Transmission: crate prefab missing, using a placeholder.");

            _cacheInventory = _cache.GetComponent<Inventory>();
            if (_cacheInventory == null)
            {
                _cacheInventory = _cache.AddComponent<Inventory>();
                _cacheInventory.invType = Inventory.InvType.itemInv;
            }

            _cacheInventory.removeWhenEmpty = false;

            // The loot service stops the prefab's own roll once it has something to replace it with.
            if (_loot != null)
                _loot.PopulateCacheInventory(_cacheInventory, _raid.LastTransmissionLootTierId, unchecked(_worldSeed + 777));
            TryAddKey();

            RaidWorldUtil.MakeInteractable(_cache, "TRANSMISSION CACHE", InteractionKind.LastTransmissionCache, CacheTargetId, _sessionId, "OPEN TRANSMISSION CACHE");
            SignalBeacon.Attach(_cache, new Color(0.86f, 0.48f, 0.16f, 1f), 480f, 1.4f, 3.2f, 0.7f);
            _pin = RaidWorldUtil.AddMapPin(_cache, "TRANSMISSION CACHE");
        }

        /// <summary>
        /// Rolls for this sector's vault key on its own random stream, on top of the ordinary cache loot. The stream
        /// starts over on every placement attempt, so a retry gives the same answer.
        /// </summary>
        private void TryAddKey()
        {
            KeyDropConfig keys = _raid.KeyDrops;
            if (keys == null || string.IsNullOrEmpty(keys.OwnSectorKeyTypeId)
                || new System.Random(_worldSeed ^ KeySeedSalt).NextDouble() >= keys.LastTransmissionOwnKeyChance)
                return;

            try
            {
                if (LootService.TryPlaceSingleItem(_cacheInventory, keys.OwnSectorKeyTypeId, true))
                    _diagnostics?.LogInfo("Last Transmission: the cache holds '" + keys.OwnSectorKeyTypeId + "'.");
                else
                    _diagnostics?.LogWarning("Last Transmission: key '" + keys.OwnSectorKeyTypeId + "' could not be placed.");
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Last Transmission: adding the key failed: " + ex.Message);
            }
        }

        private int SpawnGuards(Vector3 player)
        {
            CharacterSpawner spawner = CharacterSpawner.Instance;
            List<string> types = _raid.LastTransmissionGuards;
            if (spawner == null || types == null || types.Count == 0)
                return 0;

            int wanted = Math.Min(types.Count, 1 + _rng.Next(2));
            // Mixed guards (a dog and a villager) would attack each other, so they all join one side.
            bool groupIsHuman = false;
            for (int i = 0; i < wanted; i++)
                groupIsHuman |= RaidEncounterIdentity.IsHumanPrefab(types[i]);

            int spawned = 0;
            for (int i = 0; i < wanted; i++)
            {
                Vector3 position;
                if (!TryFindGuardPosition(player, out position))
                    continue;

                Character guard = EncounterDirector.SpawnStationed(_cache, position, types[i], _diagnostics);
                if (guard == null)
                    continue;

                _guards.Add(guard);
                bool isHuman = RaidEncounterIdentity.IsHumanPrefab(types[i]);
                FactionCombatAdapter.ConfigureGroupMember(guard, isHuman, groupIsHuman);
                RaidEncounterIdentity.Attach(
                    guard, _sessionId, CacheTargetId, "transmission/" + i, EncounterOrigin.TransmissionGuard,
                    EncounterLootPolicy.AllowSalvageAndCorpse, RaidEncounterIdentity.CategoryForPrefab(types[i]),
                    isHuman ? "scav_drop" : "mutant_drop");
                spawned++;
            }

            return spawned;
        }

        /// <summary>Guards spawned this frame are not in the physics scene yet, so canSpawnHere cannot see them.</summary>
        private bool IsClearOfGuards(Vector3 position)
        {
            foreach (Character guard in _guards)
            {
                if (guard != null && RaidWorldUtil.FlatDistance(position, guard.transform.position) < MinGuardSpacing)
                    return false;
            }

            return true;
        }

        /// <summary>At least 180 from the crate. False when there is no such spot; the guard is then left out.</summary>
        private bool TryFindGuardPosition(Vector3 player, out Vector3 position)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                float angle = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(_rng, 180f, 450f);
                position = new Vector3(
                    _cachePosition.x + Mathf.Cos(angle) * radius,
                    Core.getYpos(PosType.character, false),
                    _cachePosition.z + Mathf.Sin(angle) * radius);

                if (RaidWorldUtil.FlatDistance(position, player) >= MinGuardDistanceFromPlayer
                    && _sector.IsPointInCoreSector(position.x, position.z, SpawnInset)
                    && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z)
                    && IsClearOfGuards(position)
                    && Core.isPointWalkable(position)
                    && Core.canSpawnHere(position)
                    && Core.canWalkFromTo(position, _cachePosition))
                    return true;
            }

            position = Vector3.zero;
            return false;
        }

        private void UpdateNavigation()
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            State.DistanceFromPlayer = RaidWorldUtil.FlatDistance(player, _cachePosition);
            State.BearingDegrees = RaidWorldUtil.Bearing(player, _cachePosition);
        }
    }
}
