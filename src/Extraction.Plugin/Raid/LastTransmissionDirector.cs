using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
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
    using Waypoint = global::Waypoint;

    /// <summary>Mid-raid temptation: a guarded high-value crate, placed far from the exits on purpose.</summary>
    public sealed class LastTransmissionDirector : ILastTransmissionService
    {
        private const string CratePrefabPath = "Prefabs/Loot_Containers/_Locations/LootContainer_MetalCrate_big_2A";
        private const string CacheTargetId = "last_transmission_cache";
        private const float BannerSeconds = 10f;
        private const float MinGuardDistanceFromPlayer = 900f;

        // Preferred distance from the player first; closer landmarks only when nothing further works.
        private static readonly float[] MinLandmarkDistances = { 2200f, 1500f, 900f };

        private sealed class Landmark
        {
            public string Name;
            public Vector3 Position;
            public float Score;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly Queue<Landmark> _candidates = new Queue<Landmark>();

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private IExtractionService _extracts;
        private ILootService _loot;
        private System.Random _rng;
        private long _sessionId;
        private int _worldSeed;
        private bool _candidatesBuilt;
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

            if (_finished || elapsedRaidSeconds < _raid.LastTransmissionTriggerElapsedSeconds || !RaidWorldUtil.IsPlayerAlive())
                return;

            // Paths are measured from the player, so from outside the sector every landmark would be rejected for good.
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
                _finished = true;
                _diagnostics?.RecordCheck("last_transmission", "cache_placed", false, "no reachable landmark");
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

            _pin = null;
            _cache = null;
            _cacheInventory = null;
            _cachePosition = Vector3.zero;
            _candidates.Clear();
            _candidatesBuilt = false;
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
                    if (seen.Add(position))
                        tier.Add(new Landmark { Name = entry.Name, Position = position, Score = Inconvenience(position, player) });
                }

                tier.Sort((a, b) => b.Score.CompareTo(a.Score));
                foreach (Landmark landmark in tier)
                    _candidates.Enqueue(landmark);
            }
        }

        /// <summary>Higher when the nearest exit is far from the cache; distance from the player counts less.</summary>
        private float Inconvenience(Vector3 position, Vector3 player)
        {
            float nearestExtract = float.PositiveInfinity;
            if (_extracts != null)
            {
                foreach (ExtractionPointInfo point in _extracts.Points)
                    nearestExtract = Mathf.Min(nearestExtract, RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)));
            }

            if (float.IsInfinity(nearestExtract))
                nearestExtract = 0f;
            return nearestExtract + Mathf.Min(RaidWorldUtil.FlatDistance(position, player), 5000f) * 0.4f;
        }

        private void TryPlaceAt(Landmark landmark)
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            Vector3 position;
            using (new UnityRandomScope(_worldSeed ^ _candidates.Count))
                position = Core.getWalkablePointAround(new Vector3(landmark.Position.x, 0f, landmark.Position.z));

            float pathLength;
            if (position == Vector3.zero
                || !_sector.IsPointInSector(position.x, position.z)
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
                return;
            }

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

            RaidWorldUtil.MakeInteractable(_cache, "TRANSMISSION CACHE", InteractionKind.LastTransmissionCache, CacheTargetId, _sessionId, "OPEN TRANSMISSION CACHE");
            SignalBeacon.Attach(_cache, new Color(0.86f, 0.48f, 0.16f, 1f), 480f, 1.4f, 3.2f, 0.7f);
            _pin = RaidWorldUtil.AddMapPin(_cache, "TRANSMISSION CACHE");
        }

        private int SpawnGuards(Vector3 player)
        {
            CharacterSpawner spawner = CharacterSpawner.Instance;
            List<string> types = _raid.LastTransmissionGuards;
            if (spawner == null || types == null || types.Count == 0)
                return 0;

            int wanted = Math.Min(types.Count, 1 + _rng.Next(2));
            int spawned = 0;
            for (int i = 0; i < wanted; i++)
            {
                Vector3 position;
                if (!TryFindGuardPosition(player, out position))
                    continue;

                try
                {
                    float distance = Mathf.Max(1f, RaidWorldUtil.FlatDistance(_cachePosition, position));
                    // With a non-zero offset Darkwood spawns at offset * distance in world space, not relative to the target.
                    Character guard = spawner.spawnCharacterAround(_cache, position / distance, distance, types[i], false, false, false, false);
                    if (guard == null)
                        continue;

                    // The spawner copies the waypoints of the player's location, which would walk the guard off its post.
                    guard.setWaypoints(new List<Waypoint>());
                    guard.noWaypoints = true;
                    spawned++;
                }
                catch (Exception ex)
                {
                    _diagnostics?.LogWarning("Last Transmission: guard '" + types[i] + "' failed to spawn: " + ex.Message);
                }
            }

            return spawned;
        }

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
                    && _sector.IsPointInSector(position.x, position.z)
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
