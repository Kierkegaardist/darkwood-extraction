using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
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
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using Light2D = global::Light2D;
    using Player = global::Player;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Spawns exploratory field stashes guarded by stationed defenders across core raid chunks. They have no map pin
    /// and no compass marker on purpose: only exploring finds them.
    /// </summary>
    public sealed class FieldCacheService : IFieldCacheService
    {
        private const string PrimaryCratePrefab = "Prefabs/Loot_Containers/_Locations/LootContainer_WoodenCrate_1A";
        private const string FallbackCratePrefab = "Prefabs/Loot_Containers/_Locations/LootContainer_MetalCrate_1A";
        private const string LampPrefabPath = "Prefabs/FX/candle_light";
        private const string CacheIdPrefix = "field_cache_";
        private const int SeedSalt = 0x46434143;
        private const int LootSeedOffset = 0x4643;

        private const float SectorInset = -150f;
        private const float MinSpawnDistance = 1400f;
        private const float MinExtractDistance = 600f;
        private const float MinHvtDistance = 600f;
        private const float MinCacheSeparation = 2200f;
        private const float ExclusionRadius = 250f;
        private const float CrateClearRadius = 35f;
        private const int AttemptsPerChunk = 40;

        private const float MinGuardOffset = 80f;
        private const float MaxGuardOffset = 220f;
        private const float MinGuardSpacing = 60f;
        private const int GuardSpotAttempts = 24;

        /// <summary>Character.init runs a frame after spawning and has to finish before the world grid may hide it.</summary>
        private const float CullingDelaySeconds = 1f;

        private static readonly Color WarmLamp = new Color(1f, 0.78f, 0.42f, 1f);

        private sealed class FieldCache
        {
            public string Id;
            public GameObject Crate;
            public Inventory Inventory;
            public Vector3 Position;
            public string GuardFactionId = string.Empty;
            public readonly List<Character> Guards = new List<Character>();
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<FieldCache> _caches = new List<FieldCache>();
        private readonly HashSet<string> _lootedCacheIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Character> _guards = new List<Character>();
        private readonly List<Character> _awaitingCulling = new List<Character>();

        private long _sessionId;
        private float _cullingTimer;

        public FieldCacheService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public int ActiveCacheCount { get; private set; }

        /// <summary>Never throws: a raid with fewer stashes, or none, is still a complete raid.</summary>
        public void InitializeForSession(
            long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector,
            ILandmarkReservationRegistry reservations, ILootService loot)
        {
            Cleanup();
            if (raid?.FieldCaches == null || !raid.FieldCaches.Enabled || raid.FieldCaches.Count <= 0
                || sector == null || loot == null || AstarPath.active == null)
                return;

            _sessionId = sessionGenerationId;
            FieldCacheConfig config = raid.FieldCaches;
            try
            {
                PlaceCaches(raid, worldSeed, sector, reservations, loot);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Field caches: placement failed: " + ex);
            }

            ActiveCacheCount = _caches.Count;
            if (_caches.Count < config.Count)
                _diagnostics?.LogWarning("Field caches: only " + _caches.Count + " of " + config.Count + " could be placed.");
            _diagnostics?.RecordCheck("field_caches", "placed", _caches.Count > 0,
                _caches.Count + "/" + config.Count + " stashes, " + _guards.Count + " guards");
        }

        public void OnCacheInteracted(long sessionGenerationId, string targetId)
        {
            if (sessionGenerationId != _sessionId)
                return;

            FieldCache cache = _caches.Find(c => string.Equals(c.Id, targetId, StringComparison.Ordinal));
            Player player = Player.Instance;
            if (cache == null || player == null || !RaidWorldUtil.IsPlayerAlive())
                return;

            Inventory inventory = cache.Inventory;
            if (inventory == null)
            {
                _diagnostics?.LogError("Field caches: " + targetId + " has no Inventory to open.");
                return;
            }

            if (inventory.open)
                return;

            // Same sequence as Item.openInventory.
            try
            {
                player.initiateOpenCloseInventory(inventory);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Field caches: opening " + targetId + " failed: " + ex.Message);
                // Inventory.show sets this first; left on, it would block every later attempt.
                inventory.open = false;
                return;
            }

            if (!inventory.open)
                return;
            RaidWorldUtil.Caption(inventory, "CACHE");

            if (!string.IsNullOrEmpty(cache.GuardFactionId))
            {
                EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
                if (encounters != null
                    && encounters.GetLiveStance(cache.GuardFactionId) == FactionStance.Neutral
                    && cache.Guards.Exists(g => g != null && g.alive && !g.dying))
                    encounters.ProvokeFaction(cache.GuardFactionId, "STASH RAIDED", cache.Position, 900f);
            }

            inventory.RefreshingItems = true;
            RaidWorldUtil.PlayFirstValid(cache.Position, 1f, "open_drawer");
            player.deselectObject(true);
            if (_lootedCacheIds.Add(targetId))
                PluginServices.Coordinator?.NotifyFieldCacheLooted(sessionGenerationId, targetId);
        }

        internal int CacheCount
        {
            get { return _caches.Count; }
        }

        internal void DescribeCache(int index, out string id, out Vector3 position, out string guardFactionId)
        {
            FieldCache cache = _caches[index];
            id = cache.Id;
            position = cache.Position;
            guardFactionId = cache.GuardFactionId;
        }

        /// <summary>The player has opened it.</summary>
        internal bool IsRaided(string cacheId)
        {
            return _lootedCacheIds.Contains(cacheId);
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (sessionGenerationId != _sessionId || deltaTime <= 0f || _awaitingCulling.Count == 0)
                return;

            _cullingTimer += deltaTime;
            if (_cullingTimer < CullingDelaySeconds)
                return;

            foreach (Character guard in _awaitingCulling)
                RegisterForCulling(guard);
            _awaitingCulling.Clear();
        }

        public void Cleanup()
        {
            foreach (FieldCache cache in _caches)
            {
                if (cache.Crate != null)
                    UnityEngine.Object.Destroy(cache.Crate);
            }

            CharacterSpawner spawner = CharacterSpawner.Instance;
            foreach (Character guard in _guards)
            {
                if (guard == null)
                    continue;
                if (spawner != null)
                    spawner.spawnedCharacters.Remove(guard.gameObject);
                UnityEngine.Object.Destroy(guard.gameObject);
            }

            _caches.Clear();
            _lootedCacheIds.Clear();
            _guards.Clear();
            _awaitingCulling.Clear();
            _cullingTimer = 0f;
            _sessionId = 0;
            ActiveCacheCount = 0;
        }

        // ---- Placement ----

        private void PlaceCaches(
            RaidDefinition raid, int worldSeed, ISectorContainment sector, ILandmarkReservationRegistry reservations, ILootService loot)
        {
            Vector3 spawn;
            if (!RaidWorldUtil.TryGetPlayerPosition(out spawn))
            {
                _diagnostics?.LogWarning("Field caches: there is no player to measure distances from.");
                return;
            }

            string error;
            SectorLayout layout = SectorLayout.Capture(raid, out error);
            if (layout == null)
            {
                _diagnostics?.LogWarning("Field caches: " + error);
                return;
            }

            int seed = worldSeed ^ SeedSalt;
            System.Random rng = new System.Random(seed);
            List<int> unusedChunks = new List<int>();
            for (int i = 0; i < layout.Chunks.Count; i++)
                unusedChunks.Add(i);
            RaidWorldUtil.Shuffle(unusedChunks, rng);
            List<int> usedChunks = new List<int>();
            string homeFaction = FactionStandingPolicy.HomeFactionForSector(raid.SectorId, PluginServices.Catalog);
            List<string> rivals = new List<string>();
            if (raid.RivalFactionIds != null)
            {
                foreach (string rival in raid.RivalFactionIds)
                {
                    var desc = FactionStandingPolicy.Find(rival);
                    if (desc != null && !string.Equals(desc.FactionId, homeFaction, StringComparison.OrdinalIgnoreCase)
                        && !rivals.Exists(r => string.Equals(r, desc.FactionId, StringComparison.OrdinalIgnoreCase)))
                        rivals.Add(desc.FactionId);
                }
            }

            for (int i = 0; i < raid.FieldCaches.Count; i++)
            {
                string cacheId = CacheIdPrefix + i;
                string cacheFaction = (i >= 2 && rivals.Count > 0)
                    ? rivals[(int)(unchecked((uint)(seed + i - 2)) % (uint)rivals.Count)]
                    : homeFaction;
                using (new UnityRandomScope(unchecked(seed + i * 97)))
                {
                    // A chunk of its own first; sharing one only when no free chunk has room.
                    List<int> order = new List<int>(unusedChunks);
                    order.AddRange(usedChunks);

                    Vector3 position;
                    int chunk;
                    if (!TryFindCachePosition(layout, order, rng, sector, reservations, spawn, cacheId, out position, out chunk))
                        continue;

                    FieldCache cache = SpawnCache(raid.FieldCaches, cacheId, position, loot, unchecked(LootSeedOffset + i * 131));
                    if (cache == null)
                        continue;

                    _caches.Add(cache);
                    if (unusedChunks.Remove(chunk))
                        usedChunks.Add(chunk);
                    reservations?.AddExclusion(position.x, position.z, ExclusionRadius, cacheId);
                    // Only an extra stash belongs to someone from elsewhere.
                    string holder = i < 2 ? (PluginServices.Encounters as EncounterDirector)?.HumanHolderAt(position) : null;
                    SpawnGuards(raid.FieldCaches, cache, string.IsNullOrEmpty(holder) ? cacheFaction : holder, rng, sector);
                }
            }
        }

        private bool TryFindCachePosition(
            SectorLayout layout, List<int> chunkOrder, System.Random rng, ISectorContainment sector,
            ILandmarkReservationRegistry reservations, Vector3 spawn, string owner, out Vector3 position, out int chunk)
        {
            foreach (int index in chunkOrder)
            {
                for (int attempt = 0; attempt < AttemptsPerChunk; attempt++)
                {
                    SectorRect rect = layout.Chunks[index];
                    position = attempt % 2 == 0
                        ? layout.RandomInteriorPoint(rng, rect)
                        : layout.RandomEdgePoint(rng, rect, rng.Next(4));
                    float pathLength;
                    if (IsAllowed(position, sector, reservations, spawn, owner)
                        && Core.isPointWalkable(position)
                        && Core.canSpawnHere(position, CrateClearRadius, false)
                        // The most expensive test, so it comes last.
                        && sector.ValidatePathStaysInSector(spawn.x, spawn.z, position.x, position.z, out pathLength))
                    {
                        chunk = index;
                        return true;
                    }
                }
            }

            position = Vector3.zero;
            chunk = -1;
            return false;
        }

        private bool IsAllowed(
            Vector3 position, ISectorContainment sector, ILandmarkReservationRegistry reservations, Vector3 spawn, string owner)
        {
            if (!sector.IsPointInCoreSector(position.x, position.z, SectorInset)
                || !RaidWorldUtil.IsValidSpawnPosition(sector, position.x, position.z, SectorInset)
                || RaidWorldUtil.FlatDistance(position, spawn) < MinSpawnDistance
                || (reservations != null && reservations.IsExcluded(position.x, position.z, owner)))
                return false;

            foreach (FieldCache cache in _caches)
            {
                if (RaidWorldUtil.FlatDistance(position, cache.Position) < MinCacheSeparation)
                    return false;
            }

            if (PluginServices.Extracts != null && PluginServices.Extracts.Points != null)
            {
                foreach (ExtractionPointInfo point in PluginServices.Extracts.Points)
                {
                    if (RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)) < MinExtractDistance)
                        return false;
                }
            }

            float x, y, z;
            return PluginServices.Encounters == null || !PluginServices.Encounters.TryGetHvtPosition(out x, out y, out z)
                || RaidWorldUtil.FlatDistance(position, new Vector3(x, 0f, z)) >= MinHvtDistance;
        }

        // ---- Crate ----

        /// <summary>Null when no usable crate could be made; nothing is left behind then.</summary>
        private FieldCache SpawnCache(FieldCacheConfig config, string cacheId, Vector3 position, ILootService loot, int lootSeedOffset)
        {
            GameObject crate = null;
            try
            {
                Vector3 cratePosition = Core.getYPos(position, PosType.objects, false);
                Inventory inventory;
                crate = SpawnCrate(PrimaryCratePrefab, cratePosition, out inventory)
                    ?? SpawnCrate(FallbackCratePrefab, cratePosition, out inventory);
                if (crate == null)
                {
                    _diagnostics?.LogError("Field caches: no crate prefab with an Inventory was found.");
                    return null;
                }

                // The prefab rolls its own loot one frame after spawning; stop that before filling it.
                foreach (InventoryRandom native in crate.GetComponentsInChildren<InventoryRandom>(true))
                {
                    native.disabled = true;
                    native.spawnedItems = true;
                }

                inventory.removeWhenEmpty = false;
                loot.PopulateCacheInventory(inventory, config.LootTierId, lootSeedOffset);
                if (inventory.getAllItems().Count == 0)
                {
                    _diagnostics?.LogError("Field caches: " + cacheId + " stayed empty and was removed.");
                    Discard(crate);
                    return null;
                }

                AttachLamp(crate);
                RaidWorldUtil.MakeInteractable(
                    crate, "SUPPLY STASH", InteractionKind.FieldStashCache, cacheId, _sessionId, "SEARCH SUPPLY STASH");
                return new FieldCache { Id = cacheId, Crate = crate, Inventory = inventory, Position = cratePosition };
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Field caches: creating " + cacheId + " failed: " + ex.Message);
                Discard(crate);
                return null;
            }
        }

        /// <summary>Null when the prefab is missing or is not a container.</summary>
        private static GameObject SpawnCrate(string prefabPath, Vector3 position, out Inventory inventory)
        {
            bool usedFallback;
            GameObject crate = RaidWorldUtil.SpawnPrefab(prefabPath, position, "FieldCache", new Vector3(60f, 60f, 60f), out usedFallback);
            inventory = crate != null && !usedFallback ? crate.GetComponent<Inventory>() : null;
            if (inventory != null)
                return crate;

            Discard(crate);
            return null;
        }

        private static void Discard(GameObject crate)
        {
            if (crate == null)
                return;
            // Destroy only takes effect at the end of the frame.
            crate.SetActive(false);
            UnityEngine.Object.Destroy(crate);
        }

        private void AttachLamp(GameObject crate)
        {
            try
            {
                GameObject prefab = Resources.Load<GameObject>(LampPrefabPath);
                if (prefab == null)
                {
                    _diagnostics?.LogWarning("Field caches: " + LampPrefabPath + " is missing.");
                    return;
                }

                GameObject lamp = UnityEngine.Object.Instantiate(prefab, crate.transform.position, prefab.transform.rotation, crate.transform);
                lamp.name = "ExtractionFieldCacheLamp";
                // Keeps the prefab's own alpha, which is its brightness.
                foreach (Light2D light in lamp.GetComponentsInChildren<Light2D>(true))
                    light.LightColor = new Color(WarmLamp.r, WarmLamp.g, WarmLamp.b, light.LightColor.a);
            }
            catch (Exception ex)
            {
                // Only a decoration.
                _diagnostics?.LogWarning("Field caches: the lamp failed: " + ex.Message);
            }
        }

        // ---- Guards ----

        private void SpawnGuards(FieldCacheConfig config, FieldCache cache, string cacheFaction, System.Random rng, ISectorContainment sector)
        {
            try
            {
                List<string> prefabs = config.GuardPrefabs;
                if (prefabs == null || prefabs.Count == 0 || CharacterSpawner.Instance == null)
                    return;

                int min = Math.Max(0, config.MinGuards);
                int count = rng.Next(min, Math.Max(min, config.MaxGuards) + 1);
                List<string> picks = new List<string>();
                // Mixed guards would attack each other, so they all join one side.
                bool groupIsHuman = false;
                for (int i = 0; i < count; i++)
                {
                    // Armed groups go through the list in order: its first entry is the prefab that can shoot.
                    string prefab = prefabs[config.GuardsRangedArmed ? i % prefabs.Count : rng.Next(prefabs.Count)];
                    picks.Add(prefab);
                    groupIsHuman |= RaidEncounterIdentity.IsHumanPrefab(prefab);
                }

                string assignedFaction = groupIsHuman ? (cacheFaction ?? string.Empty) : string.Empty;
                if (!string.IsNullOrEmpty(assignedFaction))
                    cache.GuardFactionId = assignedFaction;

                for (int i = 0; i < picks.Count; i++)
                {
                    Vector3 spot;
                    if (TryFindGuardSpot(cache.Position, rng, sector, out spot))
                        SpawnGuard(config, cache, i, picks[i], groupIsHuman, assignedFaction, spot);
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Field caches: guarding " + cache.Id + " failed: " + ex.Message);
            }
        }

        private void SpawnGuard(FieldCacheConfig config, FieldCache cache, int index, string prefab, bool groupIsHuman, string factionId, Vector3 spot)
        {
            Person person;
            if (!RaidPeople.TryCast(factionId, ref prefab, false, out person))
                return;
            Character guard = EncounterDirector.SpawnStationed(Player.Instance.gameObject, spot, prefab, _diagnostics);
            if (guard == null)
                return;

            _guards.Add(guard);
            cache.Guards.Add(guard);
            _awaitingCulling.Add(guard);
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            if (!string.IsNullOrEmpty(factionId))
            {
                FactionCombatAdapter.ConfigureFactionMember(guard, RaidEncounterIdentity.IsHumanPrefab(prefab), factionId, encounters != null && encounters.IsFactionHostile(factionId));
                encounters?.RegisterFactionCharacter(guard);
            }
            else
            {
                FactionCombatAdapter.ConfigureGroupMember(guard, RaidEncounterIdentity.IsHumanPrefab(prefab), groupIsHuman);
            }
            if (config.GuardsRangedArmed)
                GunmanCover.Arm(guard, _diagnostics, config.GuardsRangedArchetype,
                    encounters != null ? encounters.ArmsLevel(EncounterOrigin.FieldCacheGuard, string.Empty) : 0, EncounterDropService.StableHash(cache.Id + "/" + index));
            var identity = RaidEncounterIdentity.Attach(
                guard, _sessionId, cache.Id, cache.Id + "/" + index, EncounterOrigin.FieldCacheGuard,
                EncounterLootPolicy.AllowSalvageAndCorpse, RaidEncounterIdentity.CategoryForPrefab(prefab), config.GuardDropTierId, factionId);
            if (!string.IsNullOrEmpty(factionId))
                identity.GuardedCacheId = cache.Id;
            RaidPeople.Enlist(guard, identity, person);
        }

        /// <summary>False when there is no free spot around the crate; the guard is then left out.</summary>
        private bool TryFindGuardSpot(Vector3 center, System.Random rng, ISectorContainment sector, out Vector3 spot)
        {
            for (int attempt = 0; attempt < GuardSpotAttempts; attempt++)
            {
                float angle = RaidWorldUtil.Range(rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(rng, MinGuardOffset, MaxGuardOffset);
                spot = new Vector3(
                    center.x + Mathf.Cos(angle) * radius,
                    Core.getYpos(PosType.character, false),
                    center.z + Mathf.Sin(angle) * radius);
                if (RaidWorldUtil.IsValidSpawnPosition(sector, spot.x, spot.z, SectorInset)
                    && IsClearOfGuards(spot)
                    && Core.isPointWalkable(spot)
                    && Core.canSpawnHere(spot)
                    && Core.canWalkFromTo(spot, center))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        /// <summary>Guards spawned this frame are not in the physics scene yet, so canSpawnHere cannot see them.</summary>
        private bool IsClearOfGuards(Vector3 spot)
        {
            foreach (Character guard in _guards)
            {
                if (guard != null && RaidWorldUtil.FlatDistance(spot, guard.transform.position) < MinGuardSpacing)
                    return false;
            }

            return true;
        }

        /// <summary>The guard sleeps until the player is near, like the encounter director's characters.</summary>
        private void RegisterForCulling(Character guard)
        {
            WorldGrid grid = WorldGrid.Instance;
            if (guard == null || !guard.alive || grid == null)
                return;
            try
            {
                grid.registerToNode(guard.gameObject, WorldGrid.Cullable.Type.moveable);
                CullableObject cullable = guard.GetComponent<CullableObject>();
                if (cullable != null && cullable.node != null && !cullable.node.entered)
                    guard.gameObject.SetActive(false);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Field caches: culling setup for " + guard.name + " failed: " + ex.Message);
            }
        }
    }
}
