using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using Pathfinding;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Biome = global::Biome;
    using Core = global::Core;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using Language = global::Language;
    using Location = global::Location;
    using Player = global::Player;
    using PlayerSpawn = global::PlayerSpawn;
    using WorldChunk = global::WorldChunk;
    using WorldGenerator = global::WorldGenerator;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Keeps a raid inside the Silent Forest ("forest" biome) chunks. Chunk bounds are cached once per session,
    /// so every containment test afterwards is plain rectangle arithmetic.
    /// </summary>
    public sealed class SilentForestSector : ISectorContainment
    {
        private const float DefaultChunkSize = 6000f;
        private const float SeamTolerance = 1f;
        private const float SampleInterval = 0.2f;
        private const int SamplesToConfirm = 2;
        private const float ReentryInset = 60f;
        private const float SafeInset = 250f;
        private const float FarOutsideDistance = 1500f;
        private const float DamageInterval = 0.5f;
        private const float ReturningSettleSeconds = 1.5f;
        private const float RedirectCooldownSeconds = 5f;
        private const float ForbiddenLocationMargin = 200f;

        /// <summary>
        /// How far a path may end from its goal. Kept well below the extraction zone radius, so a validated
        /// route always reaches the zone.
        /// </summary>
        internal const float PathEndTolerance = 85f;

        /// <summary>Darkwood tags window openings 4; Core.isPointWalkable rejects them, so paths must too.</summary>
        private const int WindowNodeTag = 4;

        internal struct SectorRect
        {
            public float MinX;
            public float MaxX;
            public float MinZ;
            public float MaxZ;

            public float CenterX { get { return (MinX + MaxX) * 0.5f; } }
            public float CenterZ { get { return (MinZ + MaxZ) * 0.5f; } }

            public bool Contains(float x, float z, float margin)
            {
                return x >= MinX - margin && x <= MaxX + margin && z >= MinZ - margin && z <= MaxZ + margin;
            }

            public float DistanceTo(float x, float z)
            {
                float dx = Mathf.Max(Mathf.Max(MinX - x, x - MaxX), 0f);
                float dz = Mathf.Max(Mathf.Max(MinZ - z, z - MaxZ), 0f);
                return Mathf.Sqrt(dx * dx + dz * dz);
            }
        }

        private sealed class SectorLocation
        {
            public string Name;
            public Vector3 Position;
            public SectorRect Bounds;
            public bool HasBounds;
            public bool Forbidden;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<SectorRect> _chunks = new List<SectorRect>();
        private readonly List<SectorLocation> _locations = new List<SectorLocation>();
        private readonly List<Vector3> _anchors = new List<Vector3>();
        private readonly List<GameEvent> _disabledEvents = new List<GameEvent>();

        private long _sessionId;
        private float _sampleTimer;
        private float _damageTimer;
        private float _outsideElapsed;
        private float _returningElapsed;
        private float _redirectCooldown;
        private int _insideStreak;
        private int _outsideStreak;
        private bool _hasSafePoint;

        public SilentForestSector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public SectorOccupancy Occupancy { get; private set; }
        public float GraceRemainingSeconds { get; private set; }
        public bool IsInitialized { get; private set; }
        public int AcceptedChunkCount { get; private set; }

        /// <summary>Most recent position comfortably inside the sector; the redirect target.</summary>
        public Vector3 LastSafePoint { get; private set; }

        internal IReadOnlyList<SectorRect> Chunks { get { return _chunks; } }
        internal bool HasSpawnPoint { get; private set; }
        internal Vector3 SpawnPoint { get; private set; }

        private static float GraceSeconds
        {
            get
            {
                ContentCatalog catalog = PluginServices.Catalog;
                return catalog != null && catalog.Balance != null ? catalog.Balance.SectorBoundaryGraceSeconds : 8f;
            }
        }

        public bool InitializeForSession(long sessionGenerationId, RaidDefinition raid, out string error)
        {
            Cleanup();
            error = null;

            WorldGenerator generator = WorldGenerator.Instance;
            if (generator == null)
            {
                error = "No WorldGenerator in the scene; the Silent Forest cannot be located.";
                return false;
            }

            List<WorldChunk> chunks;
            try
            {
                chunks = generator.getChunksOfBiome(Biome.Type.forest);
            }
            catch (Exception ex)
            {
                error = "Reading forest chunks failed: " + ex.Message;
                return false;
            }

            float chunkSize = generator.chunkSize > 0f ? generator.chunkSize : DefaultChunkSize;
            foreach (WorldChunk chunk in chunks)
            {
                if (chunk != null)
                    _chunks.Add(BuildChunkRect(chunk, chunkSize));
            }

            if (_chunks.Count < 2)
            {
                error = "Silent Forest needs at least 2 forest chunks, but this world has " + _chunks.Count + ".";
                _chunks.Clear();
                return false;
            }

            if (raid != null && raid.ExpectedChunkCount > 0 && raid.ExpectedChunkCount != _chunks.Count)
                _diagnostics?.LogWarning("Silent Forest: expected " + raid.ExpectedChunkCount + " chunks, found " + _chunks.Count + ".");

            CacheLocations(generator, chunks);
            DisableWorldExits();
            BuildAnchors();

            _sessionId = sessionGenerationId;
            AcceptedChunkCount = _chunks.Count;
            GraceRemainingSeconds = GraceSeconds;
            Occupancy = SectorOccupancy.Inside;
            IsInitialized = true;

            _diagnostics?.RecordCheck("sector", "forest_chunks", true,
                _chunks.Count + " chunks, " + _locations.Count + " locations, " + _anchors.Count + " walkable anchors, " + _disabledEvents.Count + " exits sealed");
            return true;
        }

        public bool TryPickSpawnPoint(int seed, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (_chunks.Count == 0)
                return false;

            System.Random rng = new System.Random(seed);
            Vector3 point;
            bool found = false;
            using (new UnityRandomScope(seed))
            {
                // Perimeter first, then anywhere in the sector.
                point = Vector3.zero;
                for (int attempt = 0; attempt < 160 && !found; attempt++)
                {
                    bool perimeter = attempt < 100;
                    Vector3 candidate;
                    if (perimeter)
                    {
                        if (!TryRandomPerimeterPoint(rng, out candidate))
                            continue;
                    }
                    else
                    {
                        candidate = RandomInteriorPoint(rng, _chunks[rng.Next(_chunks.Count)]);
                    }

                    found = TrySnapToWalkable(candidate, attempt < 130, out point);
                }
            }

            if (!found)
            {
                PlayerSpawn nativeSpawn = WorldGenerator.Instance != null
                    ? WorldGenerator.Instance.getRandomPlayerSpawn(Biome.Type.forest)
                    : null;
                if (nativeSpawn == null || !IsPointInSector(nativeSpawn.transform.position.x, nativeSpawn.transform.position.z))
                {
                    _diagnostics?.LogError("Silent Forest: no walkable spawn point found for seed " + seed + ".");
                    return false;
                }

                point = nativeSpawn.transform.position;
                _diagnostics?.LogWarning("Silent Forest: using a native forest respawn point as the raid spawn.");
            }

            x = point.x;
            y = Core.getYpos(PosType.player, false);
            z = point.z;
            SpawnPoint = new Vector3(x, y, z);
            HasSpawnPoint = true;
            LastSafePoint = SpawnPoint;
            _hasSafePoint = true;
            return true;
        }

        public bool IsPointInSector(float x, float z, float margin = 0f)
        {
            if (margin >= 0f)
                return ContainsAny(x, z, margin + SeamTolerance);

            // Insetting each chunk on its own would turn shared seams into "outside", so probe around the point.
            if (!ContainsAny(x, z, SeamTolerance))
                return false;
            float r = -margin;
            float d = r * 0.7071f;
            return ContainsAny(x + r, z, SeamTolerance) && ContainsAny(x - r, z, SeamTolerance)
                && ContainsAny(x, z + r, SeamTolerance) && ContainsAny(x, z - r, SeamTolerance)
                && ContainsAny(x + d, z + d, SeamTolerance) && ContainsAny(x + d, z - d, SeamTolerance)
                && ContainsAny(x - d, z + d, SeamTolerance) && ContainsAny(x - d, z - d, SeamTolerance);
        }

        public bool ValidatePathStaysInSector(float fromX, float fromZ, float toX, float toZ, out float pathLength)
        {
            pathLength = 0f;
            if (AstarPath.active == null || _chunks.Count == 0)
                return false;

            Vector3 from = new Vector3(fromX, 0f, fromZ);
            Vector3 to = new Vector3(toX, 0f, toZ);
            ABPath path = null;
            try
            {
                if (!Core.canWalkFromTo(from, to))
                    return false;

                path = ABPath.Construct(from, to, null);
                // Our own claim keeps the pooled path alive after AstarPath releases it.
                path.Claim(this);
                path.enabledTags = ~(1 << WindowNodeTag);
                AstarPath.StartPath(path, true);
                // This A* version has no Path.BlockUntilCalculated; WaitForPath is its synchronous equivalent.
                AstarPath.WaitForPath(path);

                if (path.error || path.vectorPath == null || path.vectorPath.Count <= 1)
                    return false;

                // An unreachable goal can snap to a neighbouring node; reject paths that end somewhere else.
                Vector3 end = path.vectorPath[path.vectorPath.Count - 1];
                if (RaidWorldUtil.FlatDistance(end, to) > PathEndTolerance)
                    return false;

                // Same boundary as the runtime containment, so following the route never starts the grace timer.
                foreach (Vector3 waypoint in path.vectorPath)
                {
                    if (!IsPointInSector(waypoint.x, waypoint.z, 0f))
                        return false;
                }

                pathLength = path.GetTotalLength();
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Silent Forest: path check failed: " + ex.Message);
                return false;
            }
            finally
            {
                if (path != null && path.IsDone())
                    path.Release(this);
            }
        }

        public bool TryGetDistantLandmarkPositions(float refX, float refZ, float minDistance, out List<(string Name, float X, float Y, float Z)> landmarks)
        {
            landmarks = new List<(string Name, float X, float Y, float Z)>();
            Vector3 reference = new Vector3(refX, 0f, refZ);
            foreach (SectorLocation location in _locations)
            {
                if (!location.Forbidden && RaidWorldUtil.FlatDistance(reference, location.Position) >= minDistance)
                    landmarks.Add((location.Name, location.Position.x, location.Position.y, location.Position.z));
            }

            return landmarks.Count > 0;
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (!IsInitialized || sessionGenerationId != _sessionId || deltaTime <= 0f)
                return;
            if (Singleton<Dreams>.Instance != null && Singleton<Dreams>.Instance.dreaming)
                return;

            Vector3 position;
            if (!RaidWorldUtil.IsPlayerAlive() || !RaidWorldUtil.TryGetPlayerPosition(out position))
                return;

            _redirectCooldown = Mathf.Max(0f, _redirectCooldown - deltaTime);
            _sampleTimer += deltaTime;
            if (_sampleTimer >= SampleInterval)
            {
                _sampleTimer = 0f;
                Sample(position);
            }

            switch (Occupancy)
            {
                case SectorOccupancy.Inside:
                    // Refill gradually so stepping in and out does not reset the countdown.
                    GraceRemainingSeconds = Mathf.Min(GraceSeconds, GraceRemainingSeconds + deltaTime);
                    break;

                case SectorOccupancy.BoundaryGrace:
                    GraceRemainingSeconds = Mathf.Max(0f, GraceRemainingSeconds - deltaTime);
                    if (GraceRemainingSeconds <= 0f)
                        EnterOutside();
                    break;

                case SectorOccupancy.Outside:
                    TickOutside(position, deltaTime);
                    break;

                case SectorOccupancy.Returning:
                    _returningElapsed += deltaTime;
                    if (_returningElapsed >= ReturningSettleSeconds)
                        Occupancy = SectorOccupancy.Inside;
                    break;
            }
        }

        public void Cleanup()
        {
            foreach (GameEvent gameEvent in _disabledEvents)
            {
                if (gameEvent != null)
                    gameEvent.disabled = false;
            }

            _disabledEvents.Clear();
            _chunks.Clear();
            _locations.Clear();
            _anchors.Clear();
            _sessionId = 0;
            _sampleTimer = 0f;
            _damageTimer = 0f;
            _outsideElapsed = 0f;
            _returningElapsed = 0f;
            _redirectCooldown = 0f;
            _insideStreak = 0;
            _outsideStreak = 0;
            _hasSafePoint = false;
            LastSafePoint = Vector3.zero;
            SpawnPoint = Vector3.zero;
            HasSpawnPoint = false;
            Occupancy = SectorOccupancy.Inside;
            GraceRemainingSeconds = 0f;
            AcceptedChunkCount = 0;
            IsInitialized = false;
        }

        // ---- Shared with ExtractionService and LastTransmissionDirector ----

        /// <summary>True inside the player base or an underground location, with a margin.</summary>
        internal bool IsInForbiddenLocation(float x, float z)
        {
            foreach (SectorLocation location in _locations)
            {
                if (location.Forbidden && location.HasBounds && location.Bounds.Contains(x, z, ForbiddenLocationMargin))
                    return true;
            }

            return false;
        }

        internal bool IsInAnyLocation(float x, float z)
        {
            foreach (SectorLocation location in _locations)
            {
                if (location.HasBounds && location.Bounds.Contains(x, z, 0f))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Snaps to a walkable node near the point. Call inside a <see cref="UnityRandomScope"/>.
        /// Darkwood deactivates distant locations, so its physics checks miss far-off buildings;
        /// the cached location bounds and the pathfinding graph cover that gap.
        /// </summary>
        internal bool TrySnapToWalkable(Vector3 candidate, bool avoidLocations, out Vector3 point)
        {
            point = Vector3.zero;
            if (AstarPath.active == null)
                return false;

            Vector3 snapped = Core.getWalkablePointAround(new Vector3(candidate.x, 0f, candidate.z));
            if (snapped == Vector3.zero)
                return false;
            if (!IsPointInSector(snapped.x, snapped.z, -120f) || IsInForbiddenLocation(snapped.x, snapped.z))
                return false;
            if (avoidLocations && IsInAnyLocation(snapped.x, snapped.z))
                return false;
            if (!Core.isPointWalkable(snapped) || !Core.canSpawnHere(snapped) || !IsConnectedToSector(snapped))
                return false;

            point = snapped;
            return true;
        }

        internal Vector3 RandomInteriorPoint(System.Random rng, SectorRect rect)
        {
            return new Vector3(
                RaidWorldUtil.Range(rng, rect.MinX + 400f, rect.MaxX - 400f),
                0f,
                RaidWorldUtil.Range(rng, rect.MinZ + 400f, rect.MaxZ - 400f));
        }

        /// <summary>A point near one of the four sides of a chunk. side: 0 west, 1 east, 2 south, 3 north.</summary>
        internal Vector3 RandomEdgePoint(System.Random rng, SectorRect rect, int side)
        {
            float inset = RaidWorldUtil.Range(rng, 350f, 1100f);
            float alongX = RaidWorldUtil.Range(rng, rect.MinX + 500f, rect.MaxX - 500f);
            float alongZ = RaidWorldUtil.Range(rng, rect.MinZ + 500f, rect.MaxZ - 500f);
            switch (side)
            {
                case 0: return new Vector3(rect.MinX + inset, 0f, alongZ);
                case 1: return new Vector3(rect.MaxX - inset, 0f, alongZ);
                case 2: return new Vector3(alongX, 0f, rect.MinZ + inset);
                default: return new Vector3(alongX, 0f, rect.MaxZ - inset);
            }
        }

        // ---- Setup ----

        private static SectorRect BuildChunkRect(WorldChunk chunk, float chunkSize)
        {
            Vector3 center = chunk.transform.position;
            Vector3 half = new Vector3(chunkSize * 0.5f, 0f, chunkSize * 0.5f);

            // WorldChunk carries a BoxCollider; bounds are empty while it is disabled, hence the size check.
            BoxCollider box = chunk.GetComponent<BoxCollider>();
            if (box != null && box.bounds.size.x > 1000f && box.bounds.size.z > 1000f)
            {
                center = box.bounds.center;
                half = box.bounds.extents;
            }

            return new SectorRect
            {
                MinX = center.x - half.x,
                MaxX = center.x + half.x,
                MinZ = center.z - half.z,
                MaxZ = center.z + half.z
            };
        }

        private void CacheLocations(WorldGenerator generator, List<WorldChunk> chunks)
        {
            HashSet<Location> seen = new HashSet<Location>();
            foreach (WorldChunk chunk in chunks)
            {
                if (chunk != null)
                    CacheLocation(chunk.location, seen);
            }

            if (generator.locations != null)
            {
                foreach (Location location in generator.locations)
                    CacheLocation(location, seen);
            }
        }

        private void CacheLocation(Location location, HashSet<Location> seen)
        {
            if (location == null || location.isSubLocation || location.isOutsideLocation || !seen.Add(location))
                return;

            Vector3 position = location.transform.position;
            if (!IsPointInSector(position.x, position.z))
                return;

            SectorLocation entry = new SectorLocation
            {
                Name = GetLandmarkName(location),
                Position = position,
                Forbidden = location.playerBase || location.isUnderground
            };

            Collider collider = location.GetComponent<Collider>();
            if (collider != null && collider.bounds.size.x > 1f && collider.bounds.size.z > 1f)
            {
                Bounds bounds = collider.bounds;
                entry.HasBounds = true;
                entry.Bounds = new SectorRect { MinX = bounds.min.x, MaxX = bounds.max.x, MinZ = bounds.min.z, MaxZ = bounds.max.z };
            }
            else if (entry.Forbidden)
            {
                // Still keep clear of it when its collider is off.
                entry.HasBounds = true;
                entry.Bounds = new SectorRect { MinX = position.x - 700f, MaxX = position.x + 700f, MinZ = position.z - 700f, MaxZ = position.z + 700f };
            }

            _locations.Add(entry);
        }

        private static string GetLandmarkName(Location location)
        {
            string key = Core.getTrueLocationName(location.name);
            try
            {
                if (Language.HasKey(key, "UI"))
                    return Language.Get(key, "UI");
            }
            catch (Exception)
            {
                // Localisation not loaded; fall through to the readable form of the asset name.
            }

            List<string> words = new List<string>();
            foreach (string part in key.Split('_'))
            {
                int number;
                if (part.Length == 0 || part == "big" || part == "med" || part == "small" || int.TryParse(part, out number))
                    continue;
                words.Add(part);
            }

            return words.Count > 0 ? string.Join(" ", words.ToArray()) : "forest landmark";
        }

        /// <summary>
        /// Every way out of the forest (cellar doors, ladders, dream triggers, map transitions) is a GameEvent
        /// of one of these types, so disabling the events seals them without touching the objects themselves.
        /// </summary>
        private void DisableWorldExits()
        {
            foreach (GameEvents group in Resources.FindObjectsOfTypeAll<GameEvents>())
            {
                if (group == null || group.events == null || !group.gameObject.scene.IsValid())
                    continue;
                Vector3 position = group.transform.position;
                if (!IsPointInSector(position.x, position.z, 300f))
                    continue;

                foreach (GameEvent gameEvent in group.events)
                {
                    if (gameEvent == null || gameEvent.disabled)
                        continue;
                    if (gameEvent.type == GameEvent.Type.transportToOutsideLocation
                        || gameEvent.type == GameEvent.Type.transportPlayerToObject
                        || gameEvent.type == GameEvent.Type.returnToWorld
                        || gameEvent.type == GameEvent.Type.startDream)
                    {
                        gameEvent.disabled = true;
                        _disabledEvents.Add(gameEvent);
                    }
                }
            }
        }

        /// <summary>One walkable reference point per chunk, used to reject candidates in sealed-off pockets.</summary>
        private void BuildAnchors()
        {
            if (AstarPath.active == null)
                return;

            using (new UnityRandomScope(7919))
            {
                foreach (SectorRect rect in _chunks)
                {
                    Vector3 anchor = Core.getWalkablePointAround(new Vector3(rect.CenterX, 0f, rect.CenterZ));
                    if (anchor != Vector3.zero)
                        _anchors.Add(anchor);
                }
            }
        }

        private bool IsConnectedToSector(Vector3 point)
        {
            if (_anchors.Count == 0)
                return true;

            int reachable = 0;
            foreach (Vector3 anchor in _anchors)
            {
                if (Core.canWalkFromTo(point, anchor))
                    reachable++;
            }

            return reachable * 2 >= _anchors.Count;
        }

        private bool TryRandomPerimeterPoint(System.Random rng, out Vector3 point)
        {
            SectorRect rect = _chunks[rng.Next(_chunks.Count)];
            int side = rng.Next(4);
            point = RandomEdgePoint(rng, rect, side);

            // Only sides that face out of the sector count as perimeter.
            float probeX = rect.CenterX;
            float probeZ = rect.CenterZ;
            if (side == 0) probeX = rect.MinX - 200f;
            else if (side == 1) probeX = rect.MaxX + 200f;
            else if (side == 2) probeZ = rect.MinZ - 200f;
            else probeZ = rect.MaxZ + 200f;
            return !ContainsAny(probeX, probeZ, 0f);
        }

        private bool ContainsAny(float x, float z, float margin)
        {
            for (int i = 0; i < _chunks.Count; i++)
            {
                if (_chunks[i].Contains(x, z, margin))
                    return true;
            }

            return false;
        }

        private float DistanceOutside(float x, float z)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < _chunks.Count; i++)
                best = Mathf.Min(best, _chunks[i].DistanceTo(x, z));
            return best;
        }

        // ---- Runtime containment ----

        private void Sample(Vector3 position)
        {
            // While out of bounds the player has to come clearly back in, not just touch the line.
            float margin = Occupancy == SectorOccupancy.Inside ? 0f : -ReentryInset;
            if (IsPointInSector(position.x, position.z, margin))
            {
                _insideStreak++;
                _outsideStreak = 0;
            }
            else if (!IsPointInSector(position.x, position.z))
            {
                _outsideStreak++;
                _insideStreak = 0;
            }

            if (Occupancy != SectorOccupancy.Outside && IsPointInSector(position.x, position.z, -SafeInset))
            {
                LastSafePoint = position;
                _hasSafePoint = true;
            }

            bool confirmedInside = _insideStreak >= SamplesToConfirm;
            bool confirmedOutside = _outsideStreak >= SamplesToConfirm;
            switch (Occupancy)
            {
                case SectorOccupancy.Inside:
                    if (confirmedOutside)
                    {
                        Occupancy = SectorOccupancy.BoundaryGrace;
                        RaidWorldUtil.Say("I should turn back.");
                    }
                    break;

                case SectorOccupancy.BoundaryGrace:
                    if (confirmedInside)
                        Occupancy = SectorOccupancy.Inside;
                    break;

                case SectorOccupancy.Outside:
                    if (confirmedInside)
                    {
                        Occupancy = SectorOccupancy.Returning;
                        _returningElapsed = 0f;
                    }
                    break;

                case SectorOccupancy.Returning:
                    if (confirmedOutside)
                        EnterOutside();
                    break;
            }
        }

        private void EnterOutside()
        {
            Occupancy = SectorOccupancy.Outside;
            _outsideElapsed = 0f;
            _damageTimer = 0f;
            _diagnostics?.LogInfo("Silent Forest: player left the sector.");
        }

        private void TickOutside(Vector3 position, float deltaTime)
        {
            _outsideElapsed += deltaTime;
            if (DistanceOutside(position.x, position.z) > FarOutsideDistance && _redirectCooldown <= 0f)
                RedirectToSafety();

            _damageTimer += deltaTime;
            if (_damageTimer < DamageInterval)
                return;

            float elapsed = _damageTimer;
            _damageTimer = 0f;

            ContentCatalog catalog = PluginServices.Catalog;
            float baseDamage = 6f;
            float escalation = 1.5f;
            if (catalog != null && catalog.Balance != null)
            {
                baseDamage = catalog.Balance.SectorDamagePerSecond;
                escalation = catalog.Balance.SectorDamageEscalationPerSecond;
            }

            Player player = Player.Instance;
            if (player == null || !player.alive || player.dying)
                return;

            // normalHit false: environmental damage skips armour wear, blood splats and action interrupts.
            player.getHit((baseDamage + _outsideElapsed * escalation) * elapsed, null, false, false, false, false, true, false, true);
        }

        private void RedirectToSafety()
        {
            _redirectCooldown = RedirectCooldownSeconds;
            Player player = Player.Instance;
            if (player == null || !_hasSafePoint)
                return;

            try
            {
                OutsideLocations outside = Singleton<OutsideLocations>.Instance;
                if (outside != null && outside.playerInOutsideLocation)
                {
                    // On another world grid a plain teleport would leave culling on the wrong grid.
                    if (!outside.loading && !outside.returningToWorld)
                        outside.returnToWorld();
                    return;
                }

                player.teleportTo(LastSafePoint, player.transform.rotation);
                if (WorldGrid.Instance != null)
                    WorldGrid.Instance.refreshPosition(LastSafePoint, true, true);
                _diagnostics?.LogWarning("Silent Forest: player was far outside the sector and was returned to the last safe point.");
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Silent Forest: redirect failed: " + ex.Message);
            }
        }
    }
}
