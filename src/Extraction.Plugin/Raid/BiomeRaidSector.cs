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
    using EventTrigger = global::EventTrigger;
    using EventTriggers = global::EventTriggers;
    using GameEvent = global::GameEvent;
    using GameEvents = global::GameEvents;
    using Language = global::Language;
    using Location = global::Location;
    using Player = global::Player;
    using PlayerSpawn = global::PlayerSpawn;
    using WorldChunk = global::WorldChunk;
    using WorldGenerator = global::WorldGenerator;
    using WorldGrid = global::WorldGrid;

    /// <summary>One chunk or location footprint on the ground plane.</summary>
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

    /// <summary>A named place in the sector.</summary>
    internal sealed class SectorLocation
    {
        /// <summary>The asset name, such as "big_farm_02". raids.json refers to locations by it.</summary>
        public string Id;

        /// <summary>
        /// The Location's own asset name. It differs from <see cref="Id"/> only in border skirts, where the border
        /// scene ("border_main_trainWreck_01") wraps a Location of another name ("big_trainWreck_01").
        /// </summary>
        public string NativeId;

        /// <summary>Localised name for messages.</summary>
        public string DisplayName;

        /// <summary>
        /// Where to go to visit the place. For a sealed location this is a walkable spot outside its footprint.
        /// </summary>
        public Vector3 Position;

        public Location Source;
        public SectorRect Bounds;
        public bool HasBounds;

        /// <summary>The player base or an underground area: no landmark at all.</summary>
        public bool Hidden;

        /// <summary>Listed in RaidDefinition.SealedTransitionLocations: a landmark whose interior stays free of spawns.</summary>
        public bool Sealed;

        public bool IsLandmark { get { return !Hidden && Reachable; } }
        public bool Reachable = true;
    }

    /// <summary>
    /// Read-only geometry of one raid sector: its chunks, its locations and where things may be placed. It is taken
    /// from the generated world, so any service can build its own from the active raid definition.
    /// </summary>
    internal sealed class SectorLayout
    {
        private const float DefaultChunkSize = 6000f;
        private const float SeamTolerance = 1f;
        private const float ForbiddenLocationMargin = 200f;
        private const float KeptClearMargin = 150f;
        private const float MissingHiddenColliderExtent = 700f;
        private const float MissingSealedColliderExtent = 400f;
        private const int ApproachAngles = 16;

        /// <summary>
        /// Extra room kept around sealed and hidden footprints whenever something is placed. Player movement and
        /// transition sealing use the plain footprints.
        /// </summary>
        internal const float PlacementBuffer = 60f;

        /// <summary>
        /// How far a path may end from its goal. Kept well below the extraction zone radius, so a validated
        /// route always reaches the zone.
        /// </summary>
        internal const float PathEndTolerance = 85f;

        private const string BorderScenePrefix = "border_";
        private const string MainBorderScenePrefix = "border_main_";

        /// <summary>Just inside the pathfinding graph, which ends at 18300.</summary>
        private const float WorldLimit = 18200f;

        /// <summary>
        /// Border scenes whose content continues past the outer edge of the 3000-deep skirt, with the least room each
        /// one needs there. Rooms of the wolfman hideout reach about 580 past the edge.
        /// </summary>
        private static readonly Dictionary<string, float> DeepBorderScenes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            { "border_main_wolfmanHideout_01", 800f },
            { "border_main_road_01", 400f },
            { "border_main_cottageTrailer_01", 0f }
        };

        /// <summary>Core chunks only.</summary>
        private readonly List<SectorRect> _chunks = new List<SectorRect>();

        /// <summary>Core chunks, plus the border skirts when the raid uses a custom map layout.</summary>
        private readonly List<SectorRect> _walkableChunks = new List<SectorRect>();
        private bool _hasBorderSkirts;
        private readonly List<SectorLocation> _locations = new List<SectorLocation>();
        private readonly List<Vector3> _anchors = new List<Vector3>();

        private SectorLayout()
        {
        }

        /// <summary>Core chunks; spawns, exits and other objectives belong here.</summary>
        internal IReadOnlyList<SectorRect> Chunks { get { return _chunks; } }

        /// <summary>Everywhere the player may go.</summary>
        internal IReadOnlyList<SectorRect> WalkableChunks { get { return _walkableChunks; } }
        internal IReadOnlyList<SectorLocation> Locations { get { return _locations; } }
        /// <summary>Nothing is placed here for now.</summary>
        internal SectorRect? KeptClear;
        internal int AnchorCount { get { return _anchors.Count; } }
        internal Biome.Type BiomeType { get; private set; }

        /// <summary>False when raids.json names a biome this mod does not know; the type is then "forest".</summary>
        internal static bool TryParseBiome(string biomeTypeName, out Biome.Type type)
        {
            switch ((biomeTypeName ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "meadow": type = Biome.Type.meadow; return true;
                case "forest": type = Biome.Type.forest; return true;
                case "forest_mutated": type = Biome.Type.forest_mutated; return true;
                case "swamp": type = Biome.Type.swamp; return true;
                default: type = Biome.Type.forest; return false;
            }
        }

        /// <summary>Reads the sector from the loaded world. Returns null and an error when it is unusable.</summary>
        internal static SectorLayout Capture(RaidDefinition raid, out string error)
        {
            error = null;
            WorldGenerator generator = WorldGenerator.Instance;
            if (generator == null || raid == null)
            {
                error = "No WorldGenerator or raid definition; the sector cannot be located.";
                return null;
            }

            Biome.Type type;
            TryParseBiome(raid.BiomeTypeName, out type);
            SectorLayout layout = new SectorLayout { BiomeType = type };

            List<WorldChunk> chunks;
            try
            {
                chunks = generator.getChunksOfBiome(type);
            }
            catch (Exception ex)
            {
                error = "Reading " + type + " chunks failed: " + ex.Message;
                return null;
            }

            float chunkSize = generator.chunkSize > 0f ? generator.chunkSize : DefaultChunkSize;
            foreach (WorldChunk chunk in chunks)
            {
                if (chunk != null)
                    layout._chunks.Add(BuildChunkRect(chunk, chunkSize));
            }

            int least = raid.IsBase ? 1 : 2;
            if (layout._chunks.Count < least)
            {
                error = raid.DisplayName + " needs at least " + least + " " + type + " chunks, but this world has " + layout._chunks.Count + ".";
                return null;
            }

            layout._walkableChunks.AddRange(layout._chunks);
            if (raid.MapLayout != null && raid.MapLayout.Enabled)
                layout.AddBorderSkirts(generator, raid.MapLayout.BorderSkirtExtraMargin);

            layout.CacheLocations(generator, chunks, raid);
            layout.BuildAnchors();
            layout.MoveSealedLandmarksOutside();
            if (raid.IsBase && FactionCompound.Current != null)
                layout.KeptClear = FactionCompound.Current.Area;
            return layout;
        }

        /// <summary>Inside the walkable sector: core chunks and border skirts.</summary>
        internal bool Contains(float x, float z, float margin = 0f)
        {
            return Contains(_walkableChunks, x, z, margin);
        }

        /// <summary>Inside the core chunks, without the border skirts.</summary>
        internal bool ContainsCore(float x, float z, float margin = 0f)
        {
            return Contains(_chunks, x, z, margin);
        }

        /// <summary>Strictly inside a core chunk or border skirt, without the seam tolerance.</summary>
        internal bool IsInAnyChunk(float x, float z)
        {
            return ContainsAny(_walkableChunks, x, z, 0f);
        }

        /// <summary>Strictly inside a core chunk, without the seam tolerance.</summary>
        internal bool IsInAnyCoreChunk(float x, float z)
        {
            return ContainsAny(_chunks, x, z, 0f);
        }

        /// <summary>
        /// True where nothing may be placed: in or near the player base and underground areas, and inside the
        /// footprint of sealed transition locations. The surroundings of the latter stay in play.
        /// <paramref name="extraMargin"/> widens every footprint.
        /// </summary>
        internal bool IsInForbiddenLocation(float x, float z, float extraMargin = 0f)
        {
            if (KeptClear.HasValue && KeptClear.Value.Contains(x, z, KeptClearMargin + extraMargin))
                return true;
            foreach (SectorLocation location in _locations)
            {
                if ((location.Hidden || location.Sealed) && location.HasBounds
                    && location.Bounds.Contains(x, z, (location.Hidden ? ForbiddenLocationMargin : 0f) + extraMargin))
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
        /// the cached location bounds and the pathfinding graph cover that gap. Core chunks only.
        /// </summary>
        internal bool TrySnapToWalkable(Vector3 candidate, bool avoidLocations, out Vector3 point)
        {
            return TrySnapToWalkable(candidate, avoidLocations, true, out point);
        }

        private bool TrySnapToWalkable(Vector3 candidate, bool avoidLocations, bool coreOnly, out Vector3 point)
        {
            point = Vector3.zero;
            if (AstarPath.active == null)
                return false;

            Vector3 snapped = Core.getWalkablePointAround(new Vector3(candidate.x, 0f, candidate.z));
            if (snapped == Vector3.zero)
                return false;
            if (!Contains(coreOnly ? _chunks : _walkableChunks, snapped.x, snapped.z, -120f) || IsInForbiddenLocation(snapped.x, snapped.z, PlacementBuffer))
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

        internal float DistanceOutside(float x, float z)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < _walkableChunks.Count; i++)
                best = Mathf.Min(best, _walkableChunks[i].DistanceTo(x, z));
            return best;
        }

        /// <summary>Finds a landmark by asset name, or by its localised name.</summary>
        internal SectorLocation FindLandmark(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            string id = CleanName(name);
            foreach (SectorLocation location in _locations)
            {
                if (location.IsLandmark
                    && (string.Equals(location.Id, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(location.NativeId, id, StringComparison.OrdinalIgnoreCase)))
                    return location;
            }

            foreach (SectorLocation location in _locations)
            {
                if (location.IsLandmark && string.Equals(location.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                    return location;
            }

            return null;
        }

        // ---- Capture ----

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

        /// <summary>
        /// The half-chunk strips WorldGenerator.createWorldChunk lays around the biome: 6000x3000, 3000x6000 or, at
        /// corners, 3000x3000. Border scenes stand on them.
        /// </summary>
        private void AddBorderSkirts(WorldGenerator generator, float extraMargin)
        {
            if (generator.worldChunks == null)
                return;

            List<KeyValuePair<Vector3, float>> deepSpots = FindDeepBorderSpots(generator, Mathf.Max(0f, extraMargin));
            foreach (WorldChunk chunk in generator.worldChunks)
            {
                if (chunk == null || !chunk.isBorderChunk || chunk.biome == null || chunk.biome.type != BiomeType)
                    continue;

                // Without a readable size the strip is left out; a guessed full chunk would reach past the border.
                SectorRect rect;
                if (!TryGetBoxRect(chunk.GetComponent<BoxCollider>(), out rect))
                    continue;

                float extra = 0f;
                foreach (KeyValuePair<Vector3, float> spot in deepSpots)
                {
                    if (rect.Contains(spot.Key.x, spot.Key.z, SeamTolerance))
                        extra = Mathf.Max(extra, spot.Value);
                }

                _walkableChunks.Add(ClampToWorld(ExtendAwayFromCore(rect, extra)));
                _hasBorderSkirts = true;
            }
        }

        /// <summary>
        /// Points inside the strips that hold deep border scenes, each with the extra depth it needs. A border scene's
        /// root sits at the centre of its grid cell, which is the middle of the strip's outer edge.
        /// </summary>
        private static List<KeyValuePair<Vector3, float>> FindDeepBorderSpots(WorldGenerator generator, float extraMargin)
        {
            List<KeyValuePair<Vector3, float>> spots = new List<KeyValuePair<Vector3, float>>();
            if (generator.locations == null)
                return spots;

            foreach (Location location in generator.locations)
            {
                if (location == null)
                    continue;
                string sceneId;
                float needed;
                Transform root = FindBorderScene(location.transform, out sceneId);
                if (root != null && DeepBorderScenes.TryGetValue(sceneId, out needed))
                    spots.Add(new KeyValuePair<Vector3, float>(root.position, Mathf.Max(extraMargin, needed)));
            }

            return spots;
        }

        /// <summary>The "border_*" scene root an object belongs to, or null. Works on inactive objects.</summary>
        internal static Transform FindBorderScene(Transform transform, out string sceneId)
        {
            for (Transform current = transform; current != null; current = current.parent)
            {
                string id = CleanName(current.name);
                if (id.StartsWith(BorderScenePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    sceneId = id;
                    return current;
                }
            }

            sceneId = string.Empty;
            return null;
        }

        private SectorRect ExtendAwayFromCore(SectorRect rect, float extra)
        {
            if (extra <= 0f)
                return rect;

            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            foreach (SectorRect core in _chunks)
            {
                minX = Mathf.Min(minX, core.MinX);
                maxX = Mathf.Max(maxX, core.MaxX);
                minZ = Mathf.Min(minZ, core.MinZ);
                maxZ = Mathf.Max(maxZ, core.MaxZ);
            }

            if (rect.CenterX < minX) rect.MinX -= extra;
            else if (rect.CenterX > maxX) rect.MaxX += extra;
            if (rect.CenterZ < minZ) rect.MinZ -= extra;
            else if (rect.CenterZ > maxZ) rect.MaxZ += extra;
            return rect;
        }

        private static SectorRect ClampToWorld(SectorRect rect)
        {
            rect.MinX = Mathf.Clamp(rect.MinX, -WorldLimit, WorldLimit);
            rect.MaxX = Mathf.Clamp(rect.MaxX, -WorldLimit, WorldLimit);
            rect.MinZ = Mathf.Clamp(rect.MinZ, -WorldLimit, WorldLimit);
            rect.MaxZ = Mathf.Clamp(rect.MaxZ, -WorldLimit, WorldLimit);
            return rect;
        }

        private void CacheLocations(WorldGenerator generator, List<WorldChunk> chunks, RaidDefinition raid)
        {
            HashSet<string> sealedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (raid.SealedTransitionLocations != null)
            {
                foreach (string name in raid.SealedTransitionLocations)
                {
                    if (!string.IsNullOrEmpty(name))
                        sealedIds.Add(CleanName(name));
                }
            }

            HashSet<Location> seen = new HashSet<Location>();
            foreach (WorldChunk chunk in chunks)
            {
                if (chunk != null)
                    CacheLocation(chunk.location, seen, sealedIds);
            }

            if (generator.locations != null)
            {
                foreach (Location location in generator.locations)
                    CacheLocation(location, seen, sealedIds);
            }
        }

        private void CacheLocation(Location location, HashSet<Location> seen, HashSet<string> sealedIds)
        {
            if (location == null || location.isOutsideLocation || !seen.Add(location))
                return;

            string id = CleanName(location.name);
            // Surface churches and bunker entrances are not flagged isUnderground, hence the explicit list.
            bool isSealed = sealedIds.Contains(id);
            if (location.isSubLocation && !isSealed && !location.playerBase)
                return;

            Vector3 position = location.transform.position;
            SectorRect footprint;
            bool hasFootprint = TryGetFootprint(location, out footprint);

            string sceneId = string.Empty;
            bool isBorderLocation = _hasBorderSkirts && FindBorderScene(location.transform, out sceneId) != null;
            // Some of these have their pivot on the outer edge of the skirt, far from the buildings.
            if (isBorderLocation && hasFootprint)
                position = new Vector3(footprint.CenterX, position.y, footprint.CenterZ);
            if (!Contains(position.x, position.z))
                return;

            SectorLocation entry = new SectorLocation
            {
                Id = isBorderLocation ? sceneId : id,
                NativeId = id,
                DisplayName = isBorderLocation ? GetBorderDisplayName(id, sceneId) : GetDisplayName(id),
                Position = position,
                Source = location,
                Hidden = location.playerBase || location.isUnderground,
                Sealed = isSealed
            };

            entry.HasBounds = hasFootprint;
            entry.Bounds = footprint;
            if (!entry.HasBounds && (entry.Hidden || entry.Sealed))
            {
                // Still keep clear of it when it has no usable collider.
                float extent = entry.Hidden ? MissingHiddenColliderExtent : MissingSealedColliderExtent;
                entry.HasBounds = true;
                entry.Bounds = new SectorRect
                {
                    MinX = position.x - extent,
                    MaxX = position.x + extent,
                    MinZ = position.z - extent,
                    MaxZ = position.z + extent
                };
            }

            _locations.Add(entry);
        }

        internal static bool TryGetFootprint(Location location, out SectorRect rect)
        {
            rect = new SectorRect();
            Collider collider = location.GetComponent<Collider>();
            if (collider == null)
                return false;

            // A disabled or inactive collider reports empty bounds; a box's own shape is still readable.
            Bounds bounds = collider.bounds;
            return TryGetRect(bounds, out rect) || TryGetBoxRect(collider as BoxCollider, out rect);
        }

        /// <summary>The world footprint from the box's own centre and size, so it also works on disabled colliders.</summary>
        private static bool TryGetBoxRect(BoxCollider box, out SectorRect rect)
        {
            rect = new SectorRect();
            if (box == null)
                return false;

            Vector3 half = box.size * 0.5f;
            Bounds bounds = new Bounds(box.transform.TransformPoint(box.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
            {
                bounds.Encapsulate(box.transform.TransformPoint(box.center + new Vector3(
                    (corner & 1) == 0 ? -half.x : half.x,
                    (corner & 2) == 0 ? -half.y : half.y,
                    (corner & 4) == 0 ? -half.z : half.z)));
            }

            return TryGetRect(bounds, out rect);
        }

        private static bool TryGetRect(Bounds bounds, out SectorRect rect)
        {
            rect = new SectorRect { MinX = bounds.min.x, MaxX = bounds.max.x, MinZ = bounds.min.z, MaxZ = bounds.max.z };
            return bounds.size.x > 1f && bounds.size.z > 1f;
        }

        internal static string CleanName(string name)
        {
            return Core.getTrueLocationName(name.Replace("(Clone)", string.Empty).Trim());
        }

        /// <summary>The native name of either the Location or its border scene, else the readable part of the scene name.</summary>
        private static string GetBorderDisplayName(string nativeId, string sceneId)
        {
            string localised;
            if (TryLocalise(nativeId, out localised) || TryLocalise(sceneId, out localised))
                return localised;
            foreach (string prefix in new[] { MainBorderScenePrefix, BorderScenePrefix })
            {
                if (sceneId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return GetDisplayName(sceneId.Substring(prefix.Length));
            }

            return GetDisplayName(sceneId);
        }

        private static bool TryLocalise(string id, out string text)
        {
            text = null;
            try
            {
                if (Language.HasKey(id, "UI"))
                    text = Language.Get(id, "UI");
            }
            catch (Exception)
            {
                // Localisation not loaded; callers use the readable form of the asset name.
            }

            return text != null;
        }

        private static string GetDisplayName(string id)
        {
            string localised;
            if (TryLocalise(id, out localised))
                return localised;

            List<string> words = new List<string>();
            foreach (string part in id.Split('_'))
            {
                int number;
                if (part.Length == 0 || part == "big" || part == "med" || part == "small" || int.TryParse(part, out number))
                    continue;
                words.Add(part);
            }

            return words.Count > 0 ? string.Join(" ", words.ToArray()) : "sector landmark";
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

        /// <summary>
        /// Whoever places something "at" a sealed landmark should land on its approach, never inside. A sealed
        /// landmark without a usable approach is not offered as a landmark.
        /// </summary>
        private void MoveSealedLandmarksOutside()
        {
            using (new UnityRandomScope(104729))
            {
                foreach (SectorLocation location in _locations)
                {
                    if (!location.Sealed || location.Hidden)
                        continue;

                    Vector3 approach;
                    location.Reachable = TryFindApproach(location.Bounds, out approach);
                    if (location.Reachable)
                        location.Position = approach;
                }
            }
        }

        private bool TryFindApproach(SectorRect bounds, out Vector3 approach)
        {
            float halfX = (bounds.MaxX - bounds.MinX) * 0.5f;
            float halfZ = (bounds.MaxZ - bounds.MinZ) * 0.5f;
            foreach (float gap in new[] { 150f, 300f, 500f })
            {
                for (int i = 0; i < ApproachAngles; i++)
                {
                    float angle = Mathf.PI * 2f * i / ApproachAngles;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);
                    // Distance from the centre to the rectangle's edge in this direction.
                    float edge = Mathf.Min(halfX / Mathf.Max(Mathf.Abs(cos), 0.001f), halfZ / Mathf.Max(Mathf.Abs(sin), 0.001f));
                    Vector3 probe = new Vector3(bounds.CenterX + cos * (edge + gap), 0f, bounds.CenterZ + sin * (edge + gap));
                    if (TrySnapToWalkable(probe, false, false, out approach))
                        return true;
                }
            }

            approach = Vector3.zero;
            return false;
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

        private static bool Contains(List<SectorRect> rects, float x, float z, float margin)
        {
            if (margin >= 0f)
                return ContainsAny(rects, x, z, margin + SeamTolerance);

            // Insetting each chunk on its own would turn shared seams into "outside", so probe around the point.
            if (!ContainsAny(rects, x, z, SeamTolerance))
                return false;
            float r = -margin;
            float d = r * 0.7071f;
            return ContainsAny(rects, x + r, z, SeamTolerance) && ContainsAny(rects, x - r, z, SeamTolerance)
                && ContainsAny(rects, x, z + r, SeamTolerance) && ContainsAny(rects, x, z - r, SeamTolerance)
                && ContainsAny(rects, x + d, z + d, SeamTolerance) && ContainsAny(rects, x + d, z - d, SeamTolerance)
                && ContainsAny(rects, x - d, z + d, SeamTolerance) && ContainsAny(rects, x - d, z - d, SeamTolerance);
        }

        private static bool ContainsAny(List<SectorRect> rects, float x, float z, float margin)
        {
            for (int i = 0; i < rects.Count; i++)
            {
                if (rects[i].Contains(x, z, margin))
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Keeps a raid inside the chunks of its biome (Dry Meadow, Silent Forest or Old Woods) and, on custom map layouts,
    /// the border skirts around them. Chunk bounds are cached
    /// once per session, so every containment test afterwards is plain rectangle arithmetic.
    /// </summary>
    public sealed class BiomeRaidSector : ISectorContainment
    {
        private const float SampleInterval = 0.2f;
        private const int SamplesToConfirm = 2;
        private const float ReentryInset = 60f;
        private const float SafeInset = 250f;
        private const float FarOutsideDistance = 1500f;
        private const float DamageInterval = 0.5f;
        private const float ReturningSettleSeconds = 1.5f;
        private const float RedirectCooldownSeconds = 5f;

        /// <summary>Darkwood tags window openings 4; Core.isPointWalkable rejects them, so paths must too.</summary>
        private const int WindowNodeTag = 4;

        private const int WaterNodeTag = 2;

        /// <summary>
        /// Asks the walking map. Darkwood's own spawn check looks for the surface of the pond, which is switched off
        /// far from the player.
        /// </summary>
        internal static bool IsWater(Vector3 position)
        {
            Pathfinding.GraphNode node = AstarPath.active != null
                ? AstarPath.active.GetNearest(position, Singleton<Controller>.Instance.pathNoneConstraint).node : null;
            return node != null && node.Tag == WaterNodeTag;
        }

        internal const int AnyWayTags = ~(1 << WindowNodeTag);

        /// <summary>Open ground and doors that open. No water, windows, barricades, traps, fire or locked doors.</summary>
        internal const int UnlockedWayTags = (1 << 0) | (1 << 1) | (1 << 3) | (1 << 7);

        /// <summary>The same for those who break barricades.</summary>
        internal const int ForcedWayTags = UnlockedWayTags | (1 << 5);

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<GameEvent> _disabledEvents = new List<GameEvent>();
        private readonly List<EventTrigger> _disabledTriggers = new List<EventTrigger>();

        private SectorLayout _layout;
        private string _label = "Sector";
        private long _sessionId;
        private float _sampleTimer;
        private float _damageTimer;
        private float _outsideElapsed;
        private float _returningElapsed;
        private float _redirectCooldown;
        private int _insideStreak;
        private int _outsideStreak;
        private bool _hasSafePoint;

        public BiomeRaidSector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public SectorOccupancy Occupancy { get; private set; }
        public float GraceRemainingSeconds { get; private set; }
        public bool IsInitialized { get; private set; }
        public int AcceptedChunkCount { get; private set; }
        public float SectorSpan
        {
            get
            {
                if (_layout == null || _layout.Chunks.Count == 0)
                    return 6000f;
                float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
                float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
                for (int i = 0; i < _layout.Chunks.Count; i++)
                {
                    SectorRect r = _layout.Chunks[i];
                    if (r.MinX < minX) minX = r.MinX;
                    if (r.MaxX > maxX) maxX = r.MaxX;
                    if (r.MinZ < minZ) minZ = r.MinZ;
                    if (r.MaxZ > maxZ) maxZ = r.MaxZ;
                }
                return Mathf.Max(maxX - minX, maxZ - minZ);
            }
        }
        public RaidDefinition ActiveRaid { get; private set; }

        /// <summary>
        /// True while being out of bounds actually hurts. Occupancy stays Outside until the player is well past the
        /// line, but damage already pauses once they have stepped back across it.
        /// </summary>
        public bool IsBoundaryDamageActive
        {
            get
            {
                Vector3 position;
                return IsInitialized && Occupancy == SectorOccupancy.Outside
                    && RaidWorldUtil.TryGetPlayerPosition(out position)
                    && !IsPointInSector(position.x, position.z, 0f);
            }
        }

        /// <summary>Most recent position comfortably inside the sector; the redirect target.</summary>
        public Vector3 LastSafePoint { get; private set; }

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
            if (raid == null)
            {
                error = "Sector setup needs a raid definition.";
                return false;
            }

            _label = raid.DisplayName;
            Biome.Type biome;
            if (!SectorLayout.TryParseBiome(raid.BiomeTypeName, out biome))
                _diagnostics?.LogWarning(_label + ": unknown biome '" + raid.BiomeTypeName + "', using " + biome + ".");

            _layout = SectorLayout.Capture(raid, out error);
            if (_layout == null)
                return false;

            int chunkCount = _layout.Chunks.Count;
            if (raid.ExpectedChunkCount > 0 && raid.ExpectedChunkCount != chunkCount)
                _diagnostics?.LogWarning(_label + ": expected " + raid.ExpectedChunkCount + " chunks, found " + chunkCount + ".");
            foreach (SectorLocation location in _layout.Locations)
            {
                if (!location.Reachable)
                    _diagnostics?.LogWarning(_label + ": no walkable approach to sealed location " + location.Id + "; it is not used as a landmark.");
            }

            SealTransitions();

            _sessionId = sessionGenerationId;
            ActiveRaid = raid;
            AcceptedChunkCount = chunkCount;
            GraceRemainingSeconds = GraceSeconds;
            Occupancy = SectorOccupancy.Inside;
            IsInitialized = true;

            _diagnostics?.RecordCheck("sector", biome + "_chunks", true,
                chunkCount + " chunks, " + (_layout.WalkableChunks.Count - chunkCount) + " border skirts, " + _layout.Locations.Count + " locations, " + _layout.AnchorCount + " walkable anchors, "
                + _disabledEvents.Count + " exits and " + _disabledTriggers.Count + " entrance triggers sealed");
            return true;
        }

        internal IReadOnlyList<SectorRect> Chunks
        {
            get { return _layout != null ? _layout.Chunks : new List<SectorRect>(); }
        }

        internal int LocationsIn(SectorRect chunk)
        {
            int count = 0;
            foreach (SectorLocation location in _layout.Locations)
            {
                if (chunk.Contains(location.Position.x, location.Position.z, 0f))
                    count++;
            }

            return count;
        }

        /// <summary>Until it is lifted with null, neither the player nor an exit nor a patrol is put there.</summary>
        internal void KeepClear(SectorRect? area)
        {
            if (_layout != null)
                _layout.KeptClear = area;
        }

        public bool TryPickSpawnPoint(int seed, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (_layout == null)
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
                        candidate = _layout.RandomInteriorPoint(rng, _layout.Chunks[rng.Next(_layout.Chunks.Count)]);
                    }

                    found = _layout.TrySnapToWalkable(candidate, attempt < 130, out point);
                }
            }

            if (!found)
            {
                PlayerSpawn nativeSpawn = WorldGenerator.Instance != null
                    ? WorldGenerator.Instance.getRandomPlayerSpawn(_layout.BiomeType)
                    : null;
                if (nativeSpawn == null || !IsPointInCoreSector(nativeSpawn.transform.position.x, nativeSpawn.transform.position.z)
                    || _layout.IsInForbiddenLocation(nativeSpawn.transform.position.x, nativeSpawn.transform.position.z))
                {
                    _diagnostics?.LogError(_label + ": no walkable spawn point found for seed " + seed + ".");
                    return false;
                }

                point = nativeSpawn.transform.position;
                _diagnostics?.LogWarning(_label + ": using a native respawn point as the raid spawn.");
            }

            x = point.x;
            y = Core.getYpos(PosType.player, false);
            z = point.z;
            LastSafePoint = new Vector3(x, y, z);
            _hasSafePoint = true;
            return true;
        }

        public bool IsPointInSector(float x, float z, float margin = 0f)
        {
            return _layout != null && _layout.Contains(x, z, margin);
        }

        /// <summary>Like <see cref="IsPointInSector"/>, but without the border skirts.</summary>
        public bool IsPointInCoreSector(float x, float z, float margin = 0f)
        {
            return _layout != null && _layout.ContainsCore(x, z, margin);
        }

        /// <summary>In the sector and clear of every sealed or hidden location. The one test for placing things.</summary>
        public bool IsPointValidSpawn(float x, float z, float margin = 0f)
        {
            return IsInitialized && _layout != null && _layout.Contains(x, z, margin)
                && !_layout.IsInForbiddenLocation(x, z, SectorLayout.PlacementBuffer);
        }

        public bool ValidatePathStaysInSector(float fromX, float fromZ, float toX, float toZ, out float pathLength)
        {
            return TryFindPath(new Vector3(fromX, 0f, fromZ), new Vector3(toX, 0f, toZ), null, out pathLength);
        }

        /// <summary>
        /// A walk that is looked for while the game goes on: a long one takes the path threads a tenth of a second.
        /// Ask Poll every frame until it is true.
        /// </summary>
        internal sealed class WayQuery
        {
            private readonly BiomeRaidSector _sector;
            private readonly Vector3 _to;
            private ABPath _path;

            internal readonly List<Vector3> Points = new List<Vector3>();
            internal float Length { get; private set; }
            internal bool Found { get; private set; }

            internal WayQuery(BiomeRaidSector sector, Vector3 from, Vector3 to, int tags)
            {
                _sector = sector;
                _to = to;
                if (AstarPath.active == null || sector._layout == null)
                    return;
                try
                {
                    if (!Core.canWalkFromTo(from, to))
                        return;
                    ABPath path = ABPath.Construct(from, to, null);
                    path.Claim(this);
                    path.enabledTags = tags;
                    _path = path;
                    AstarPath.StartPath(path, true);
                }
                catch (Exception ex)
                {
                    _path = null;
                    sector._diagnostics?.LogWarning(sector._label + ": path check failed: " + ex.Message);
                }
            }

            internal bool Poll()
            {
                if (_path == null)
                    return true;
                // Only a returned path is out of the hands of the path threads.
                if (AstarPath.active != null && _path.GetState() < PathState.Returned)
                    return false;
                ABPath path = _path;
                _path = null;
                if (path.GetState() < PathState.Returned)
                    return true;
                float length;
                Found = _sector.Accepts(path, _to, Points, out length);
                Length = length;
                path.Release(this);
                return true;
            }
        }

        internal WayQuery BeginFindPath(Vector3 from, Vector3 to, int tags = AnyWayTags)
        {
            return new WayQuery(this, from, to, tags);
        }

        private bool Accepts(ABPath path, Vector3 to, List<Vector3> points, out float pathLength)
        {
            pathLength = 0f;
            if (path.error || path.vectorPath == null || path.vectorPath.Count <= 1)
                return false;

            // An unreachable goal can snap to a neighbouring node; reject paths that end somewhere else.
            Vector3 end = path.vectorPath[path.vectorPath.Count - 1];
            if (RaidWorldUtil.FlatDistance(end, to) > SectorLayout.PathEndTolerance)
                return false;

            // Same boundary as the runtime containment, so following the route never starts the grace timer.
            foreach (Vector3 waypoint in path.vectorPath)
            {
                if (!IsPointInSector(waypoint.x, waypoint.z, 0f))
                    return false;
            }

            pathLength = path.GetTotalLength();
            points?.AddRange(path.vectorPath);
            return true;
        }

        /// <summary>
        /// The walk between two points, if it never leaves the sector. Its points are added to the list. The game stands
        /// still until it is found: for the loading screen and short ways only, see <see cref="BeginFindPath"/>.
        /// </summary>
        internal bool TryFindPath(Vector3 from, Vector3 to, List<Vector3> points, out float pathLength, int tags = AnyWayTags)
        {
            pathLength = 0f;
            if (AstarPath.active == null || _layout == null)
                return false;

            ABPath path = null;
            try
            {
                if (!Core.canWalkFromTo(from, to))
                    return false;

                path = ABPath.Construct(from, to, null);
                // Our own claim keeps the pooled path alive after AstarPath releases it.
                path.Claim(this);
                path.enabledTags = tags;
                AstarPath.StartPath(path, true);
                // This A* version has no Path.BlockUntilCalculated; WaitForPath is its synchronous equivalent.
                AstarPath.WaitForPath(path);
                return Accepts(path, to, points, out pathLength);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning(_label + ": path check failed: " + ex.Message);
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
            if (_layout == null)
                return false;

            Vector3 reference = new Vector3(refX, 0f, refZ);
            foreach (SectorLocation location in _layout.Locations)
            {
                if (location.IsLandmark && RaidWorldUtil.FlatDistance(reference, location.Position) >= minDistance)
                    landmarks.Add((location.DisplayName, location.Position.x, location.Position.y, location.Position.z));
            }

            return landmarks.Count > 0;
        }

        /// <summary>Asset names of all landmarks, as raids.json spells them. The player base is never among them.</summary>
        public IReadOnlyList<string> GetAllLandmarkNames()
        {
            List<string> names = new List<string>();
            if (_layout == null)
                return names;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SectorLocation location in _layout.Locations)
            {
                if (location.IsLandmark && seen.Add(location.Id))
                    names.Add(location.Id);
            }

            return names;
        }

        /// <summary>
        /// Accepts asset names and localised names. For a sealed location this is a walkable spot on its approach.
        /// </summary>
        public bool TryGetLandmarkPosition(string landmarkName, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            SectorLocation location = _layout != null ? _layout.FindLandmark(landmarkName) : null;
            if (location == null)
                return false;

            x = location.Position.x;
            y = location.Position.y;
            z = location.Position.z;
            return true;
        }

        /// <summary>The asset name behind a localised landmark name; anything unknown comes back unchanged.</summary>
        public string ResolveLandmarkId(string landmarkName)
        {
            SectorLocation location = _layout != null ? _layout.FindLandmark(landmarkName) : null;
            return location != null ? location.Id : landmarkName;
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
                    // Back across the line but not yet past the re-entry inset: the clock waits.
                    if (IsPointInSector(position.x, position.z, 0f))
                        break;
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

            foreach (EventTrigger trigger in _disabledTriggers)
            {
                if (trigger != null)
                    trigger.disabled = false;
            }

            _disabledEvents.Clear();
            _disabledTriggers.Clear();
            _layout = null;
            _label = "Sector";
            ActiveRaid = null;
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
            Occupancy = SectorOccupancy.Inside;
            GraceRemainingSeconds = 0f;
            AcceptedChunkCount = 0;
            IsInitialized = false;
        }

        // ---- Setup ----

        /// <summary>
        /// Every way out of the sector (cellar doors, ladders, dream triggers, map transitions) is a GameEvent
        /// of one of these types; DreamTransition and OutsideLocations only run from them. Disabling the events
        /// seals the exits without touching the objects themselves. At the base and at sealed locations the trigger
        /// is disabled as well, because its other events black out the screen and lock input for the trip.
        /// </summary>
        private void SealTransitions()
        {
            HashSet<GameEvents> transitions = new HashSet<GameEvents>();
            foreach (GameEvents group in Resources.FindObjectsOfTypeAll<GameEvents>())
            {
                if (group == null || group.events == null || !group.gameObject.scene.IsValid())
                    continue;
                Vector3 position = group.transform.position;
                if (!IsPointInSector(position.x, position.z, 300f) && !BelongsToSealedLocation(group.transform))
                    continue;

                foreach (GameEvent gameEvent in group.events)
                {
                    if (gameEvent == null || !IsTransition(gameEvent.type))
                        continue;
                    transitions.Add(group);
                    if (gameEvent.disabled)
                        continue;
                    gameEvent.disabled = true;
                    _disabledEvents.Add(gameEvent);
                }
            }

            if (transitions.Count == 0)
                return;

            foreach (EventTriggers owner in Resources.FindObjectsOfTypeAll<EventTriggers>())
            {
                if (owner == null || owner.eventTriggers == null || !owner.gameObject.scene.IsValid()
                    || !BelongsToSealedLocation(owner.transform))
                    continue;

                foreach (EventTrigger trigger in owner.eventTriggers)
                {
                    if (trigger == null || trigger.disabled)
                        continue;
                    GameEvents target = trigger.gameEvents;
                    if (target == null && trigger.getGameEventsFromMe)
                        target = owner.GetComponent<GameEvents>();
                    if (target == null || !transitions.Contains(target))
                        continue;
                    trigger.disabled = true;
                    _disabledTriggers.Add(trigger);
                }
            }
        }

        internal static bool IsTransition(GameEvent.Type type)
        {
            return type == GameEvent.Type.transportToOutsideLocation
                || type == GameEvent.Type.transportPlayerToObject
                || type == GameEvent.Type.returnToWorld
                || type == GameEvent.Type.startDream;
        }

        private bool BelongsToSealedLocation(Transform transform)
        {
            Vector3 position = transform.position;
            if (_layout.IsInForbiddenLocation(position.x, position.z))
                return true;

            foreach (SectorLocation location in _layout.Locations)
            {
                if ((location.Hidden || location.Sealed) && location.Source != null && transform.IsChildOf(location.Source.transform))
                    return true;
            }

            return false;
        }

        private bool TryRandomPerimeterPoint(System.Random rng, out Vector3 point)
        {
            SectorRect rect = _layout.Chunks[rng.Next(_layout.Chunks.Count)];
            int side = rng.Next(4);
            point = _layout.RandomEdgePoint(rng, rect, side);

            // Only sides that face out of the core count as perimeter; a border skirt may lie beyond them.
            float probeX = rect.CenterX;
            float probeZ = rect.CenterZ;
            if (side == 0) probeX = rect.MinX - 200f;
            else if (side == 1) probeX = rect.MaxX + 200f;
            else if (side == 2) probeZ = rect.MinZ - 200f;
            else probeZ = rect.MaxZ + 200f;
            return !_layout.IsInAnyCoreChunk(probeX, probeZ);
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
                        RaidWorldUtil.Say("SECTOR EDGE: TURN BACK");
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
            _diagnostics?.LogInfo(_label + ": player left the sector.");
        }

        private void TickOutside(Vector3 position, float deltaTime)
        {
            // Back across the line but not yet past the re-entry inset: damage and its escalation wait.
            if (!IsBoundaryDamageActive)
            {
                _damageTimer = 0f;
                return;
            }

            _outsideElapsed += deltaTime;
            if (_layout.DistanceOutside(position.x, position.z) > FarOutsideDistance && _redirectCooldown <= 0f)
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
                _diagnostics?.LogWarning(_label + ": player was far outside the sector and was returned to the last safe point.");
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(_label + ": redirect failed: " + ex.Message);
            }
        }
    }
}
