using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>Builds custom single-biome 7x7 chunk grids and scene-local Biome clones before world generation.</summary>
    public sealed class RaidWorldLayoutService : IRaidWorldLayoutService
    {
        private const int RequiredGridSide = 7;
        private const string CornerPrefabName = "border_main_corner_02";
        private const string GridObjectFolder = "GridObjectPresets";
        private const string LocationFolder = "LocationPresets";
        private const string CharacterFolder = "Prefabs/Characters/";

        /// <summary>In stripNativeGridObjects: only what the layout names itself.</summary>
        private const string AllNativeObjects = "*";

        // Separate random streams, so changing one part of a layout does not reshuffle the others.
        private const int AmbientSeedSalt = 0x3A7F19C5;
        private const int MajorSeedSalt = 0x51D2E86B;
        private const int BorderSeedSalt = 0x1C94B7E3;

        // Border prefabs have the playable area to the north; the corner prefab has it to the north-west.
        private const int SouthRotation = 0;
        private const int WestRotation = 90;
        private const int NorthRotation = 180;
        private const int EastRotation = -90;
        private const int SouthEastCornerRotation = 0;
        private const int SouthWestCornerRotation = 90;
        private const int NorthWestCornerRotation = 180;
        private const int NorthEastCornerRotation = -90;

        private readonly IDiagnosticsService _diagnostics;

        /// <summary>Inactive scene object owning this raid's Biome clones. Unity destroys it with the scene.</summary>
        private GameObject _cloneHolder;

        public RaidWorldLayoutService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>
        /// Points the generator at a custom chunk grid. The generator is only changed once everything has been
        /// resolved, and shared prefabs are never changed. Returns false when the layout cannot be used.
        /// </summary>
        public bool TryPrepareCustomWorldGeneration(object worldGenerator, RaidDefinition raid, int worldSeed)
        {
            var generator = worldGenerator as WorldGenerator;
            var layout = raid?.MapLayout;
            string error;
            if (!TryValidate(generator, layout, out error))
                return Reject(error);

            Biome.Type biomeType;
            if (!TryParseBiome(raid.BiomeTypeName, out biomeType))
                return Reject("unknown biome '" + raid.BiomeTypeName + "'");

            var prepared = false;
            try
            {
                prepared = Prepare(generator, layout, biomeType, worldSeed, out error);
            }
            catch (Exception ex)
            {
                error = ex.ToString();
            }

            if (prepared)
                return true;
            DiscardClones();
            return Reject(error);
        }

        /// <summary>
        /// Only drops the reference: the raid scene is still loaded behind the debrief and its chunks use the clones.
        /// </summary>
        public void Cleanup()
        {
            _cloneHolder = null;
        }

        private bool Prepare(WorldGenerator generator, RaidMapLayoutConfig layout, Biome.Type biomeType, int worldSeed,
            out string error)
        {
            var biomeIndex = generator.biomePresets.FindIndex(b => b != null && b.type == biomeType);
            if (biomeIndex < 0)
            {
                error = "the generator has no " + biomeType + " biome preset";
                return false;
            }
            var sourceBiome = generator.biomePresets[biomeIndex];

            var variantIndex = (int)(Math.Abs((long)(worldSeed ^ BorderSeedSalt)) % layout.BorderVariants.Count);
            Dictionary<string, GameObject> borderPrefabs;
            if (!TryResolveBorders(layout.BorderVariants[variantIndex], out borderPrefabs, out error))
                return false;

            _cloneHolder = new GameObject("ExtractionBiomeClones");
            _cloneHolder.SetActive(false);

            var primaryClone = CloneBiome(sourceBiome);
            primaryClone.gObjects = BuildGridObjects(sourceBiome, layout);
            primaryClone.locationPresets = new List<LocationPreset>();

            var chunkCount = (layout.PlayableColMax - layout.PlayableColMin + 1)
                             * (layout.PlayableRowMax - layout.PlayableRowMin + 1);
            int ambientCount;
            var chunkBiomes = BuildChunkBiomes(sourceBiome, primaryClone, layout, chunkCount, worldSeed, out ambientCount);

            var locationPresets = generator.locationPresets != null
                ? new List<LocationPreset>(generator.locationPresets)
                : new List<LocationPreset>();
            int majorCount;
            var chunkLocations = AssignMajorLocations(layout, locationPresets, chunkCount, worldSeed, out majorCount);

            var chunks = BuildChunks(layout, chunkBiomes, chunkLocations);
            PlaceBorders(chunks, layout, layout.BorderVariants[variantIndex], borderPrefabs);

            var biomePresets = new List<Biome>(generator.biomePresets);
            biomePresets[biomeIndex] = primaryClone;

            generator.biomePresets = biomePresets;
            generator.locationPresets = locationPresets;
            generator.predefinedGrid = true;
            generator.useRandomWorldPreset = false;
            generator.presetOverride = null;
            generator.chunkAmount = layout.GridSide * layout.GridSide;
            generator.chunkGrid = chunks;

            _diagnostics?.RecordCheck("world_layout", "custom_grid", true, string.Format(CultureInfo.InvariantCulture,
                "{0}: {1} core chunks, {2} major locations, {3} ambient characters, {4} grid objects, border variant {5}",
                biomeType, chunkCount, majorCount, ambientCount, primaryClone.gObjects.Sum(g => g.amount), variantIndex));
            return true;
        }

        private static bool TryValidate(WorldGenerator generator, RaidMapLayoutConfig layout, out string error)
        {
            error = null;
            if (generator == null)
                error = "no WorldGenerator was supplied";
            else if (layout == null || !layout.Enabled)
                error = "the raid has no enabled map layout";
            else if (generator.biomePresets == null)
                error = "the generator has no biome presets";
            else if (layout.GridSide != RequiredGridSide)
                error = "gridSide must be " + RequiredGridSide + ", not " + layout.GridSide;
            else if (!IsValidRange(layout.PlayableColMin, layout.PlayableColMax, layout.GridSide)
                     || !IsValidRange(layout.PlayableRowMin, layout.PlayableRowMax, layout.GridSide))
                error = "the playable area must be inside the grid with room for a border ring around it";
            else if (layout.BorderVariants == null || layout.BorderVariants.Count == 0)
                error = "borderVariants is empty";
            if (error != null)
                return false;

            var width = layout.PlayableColMax - layout.PlayableColMin + 1;
            var height = layout.PlayableRowMax - layout.PlayableRowMin + 1;
            for (var i = 0; i < layout.BorderVariants.Count; i++)
            {
                var variant = layout.BorderVariants[i];
                if (variant != null && HasLength(variant.South, width) && HasLength(variant.North, width)
                    && HasLength(variant.West, height) && HasLength(variant.East, height))
                    continue;
                error = "border variant " + i + " does not fit a " + width + "x" + height + " playable area";
                return false;
            }
            return true;
        }

        /// <summary>The border ring takes one cell on each side, so the playable area cannot touch the grid's edge.</summary>
        private static bool IsValidRange(int min, int max, int gridSide)
        {
            return min >= 1 && min <= max && max <= gridSide - 2;
        }

        private static bool HasLength(List<string> side, int length)
        {
            return side != null && side.Count == length;
        }

        private static bool TryParseBiome(string biomeTypeName, out Biome.Type type)
        {
            switch (Normalize(biomeTypeName).ToLowerInvariant())
            {
                case "meadow": type = Biome.Type.meadow; return true;
                case "forest": type = Biome.Type.forest; return true;
                case "forest_mutated": type = Biome.Type.forest_mutated; return true;
                case "swamp": type = Biome.Type.swamp; return true;
                default: type = Biome.Type.forest; return false;
            }
        }

        private Biome CloneBiome(Biome source)
        {
            var clone = UnityEngine.Object.Instantiate(source, _cloneHolder.transform);
            clone.name = source.name;
            return clone;
        }

        private List<GridObject> BuildGridObjects(Biome sourceBiome, RaidMapLayoutConfig layout)
        {
            var stripped = new HashSet<string>(
                (layout.StripNativeGridObjects ?? new List<string>()).Select(Normalize), StringComparer.OrdinalIgnoreCase);
            var result = new List<GridObject>();
            var all = stripped.Contains(AllNativeObjects);
            foreach (var native in sourceBiome.gObjects ?? new List<GridObject>())
            {
                if (!all && native != null && native.preset != null && !stripped.Contains(Normalize(native.preset.name))
                    && HasScene(native.preset.name))
                    result.Add(new GridObject { preset = native.preset, amount = native.amount });
            }

            GridObjectPreset[] allPresets = null;
            foreach (var entry in layout.GridObjects ?? new List<RaidGridObjectConfig>())
            {
                if (entry == null)
                    continue;
                var preset = ResolveGridObjectPreset(entry.PresetName, ref allPresets);
                if (preset == null)
                {
                    _diagnostics?.LogWarning("[WorldLayout] Grid object preset '" + entry.PresetName + "' was not found; skipped.");
                    continue;
                }
                if (!HasScene(preset.name))
                {
                    _diagnostics?.LogWarning("[WorldLayout] Grid object preset '" + entry.PresetName + "' has no scene in this build; skipped.");
                    continue;
                }

                result.RemoveAll(g => NameEquals(g.preset.name, preset.name));
                result.Add(new GridObject { preset = preset, amount = Math.Max(0, entry.Amount) });
            }
            return result;
        }

        private static GridObjectPreset ResolveGridObjectPreset(string presetName, ref GridObjectPreset[] allPresets)
        {
            var name = Normalize(presetName);
            if (name.Length == 0)
                return null;

            var preset = GetDatabasePreset(name);
            if (preset == null)
                preset = Resources.Load<GridObjectPreset>(GridObjectFolder + "/" + name);
            if (preset != null)
                return preset;

            if (allPresets == null)
                allPresets = Resources.LoadAll<GridObjectPreset>(GridObjectFolder);
            return allPresets.FirstOrDefault(p => p != null && NameEquals(p.name, name));
        }

        private static GridObjectPreset GetDatabasePreset(string name)
        {
            var grid = Singleton<WorldGrid>.Instance;
            return grid != null && grid.gridObjectsDatabase != null ? grid.gridObjectsDatabase.getPreset(name) : null;
        }

        /// <summary>
        /// One Biome per playable chunk. Chunks read their biome's characters across many frames, so each needs a
        /// list of its own that never changes.
        /// </summary>
        private Biome[] BuildChunkBiomes(Biome sourceBiome, Biome primaryClone, RaidMapLayoutConfig layout, int chunkCount,
            int worldSeed, out int ambientCount)
        {
            ambientCount = 0;
            var characters = new List<CharacterToSpawn>[chunkCount];
            for (var i = 0; i < chunkCount; i++)
                characters[i] = new List<CharacterToSpawn>();

            var random = new System.Random(worldSeed ^ AmbientSeedSalt);
            var globals = new List<CharacterToSpawn>(primaryClone.characters ?? new List<CharacterToSpawn>());
            foreach (var entry in layout.AmbientCharacters ?? new List<RaidAmbientCharacterConfig>())
            {
                if (entry == null)
                    continue;
                var template = ResolveCharacter(sourceBiome, entry.PrefabName);
                if (template == null)
                {
                    _diagnostics?.LogWarning("[WorldLayout] Ambient character '" + entry.PrefabName + "' was not found; skipped.");
                    continue;
                }

                // The generator also spawns the biome preset's own spawn-point characters, on top of the chunks' ones.
                globals.RemoveAll(c => c != null && c.character != null && NameEquals(c.character.name, template.character.name));

                var total = Math.Max(0, entry.TotalAcrossSector);
                var order = Enumerable.Range(0, chunkCount).ToList();
                Shuffle(order, random);
                for (var i = 0; i < chunkCount; i++)
                {
                    var amount = total / chunkCount + (i < total % chunkCount ? 1 : 0);
                    if (amount > 0)
                        characters[order[i]].Add(CopyForChunk(template, amount));
                }
                ambientCount += total;
            }
            // Those spawns measure their distance to BigBiome.hideout, which a raid map does not have.
            globals.RemoveAll(c => c == null || c.useCharacterSpawnPoint);
            primaryClone.characters = globals;

            var biomes = new Biome[chunkCount];
            for (var i = 0; i < chunkCount; i++)
            {
                biomes[i] = CloneBiome(primaryClone);
                biomes[i].gObjects = primaryClone.gObjects;
                biomes[i].characters = characters[i];
            }
            return biomes;
        }

        private static CharacterToSpawn ResolveCharacter(Biome sourceBiome, string prefabName)
        {
            var name = Normalize(prefabName);
            if (name.Length == 0)
                return null;

            // A character can be listed twice; the free-roaming entry is the one meant for chunks.
            var native = (sourceBiome.characters ?? new List<CharacterToSpawn>())
                .Where(c => c != null && c.character != null && NameEquals(c.character.name, name))
                .OrderBy(c => c.useCharacterSpawnPoint)
                .FirstOrDefault();
            if (native != null)
                return native;

            var prefab = Resources.Load<GameObject>(CharacterFolder + name);
            return prefab != null ? new CharacterToSpawn { character = prefab } : null;
        }

        private static CharacterToSpawn CopyForChunk(CharacterToSpawn template, int amount)
        {
            return new CharacterToSpawn
            {
                character = template.character,
                // WorldChunk.spawnChars() skips spawn-point characters, so these would never appear.
                useCharacterSpawnPoint = false,
                amount = amount,
                gridDensity = template.gridDensity,
                // Custom single-biome raid maps have no BigBiome.hideout; a non-zero distance hits an NRE in getPointWithinBounds.
                minimumDistanceToHideout = 0
            };
        }

        /// <summary>
        /// Chooses a location for each playable chunk, or null. Adds missing presets to locationPresets, because
        /// chunks look their location up by name in the generator's list.
        /// </summary>
        private LocationPreset[] AssignMajorLocations(RaidMapLayoutConfig layout, List<LocationPreset> locationPresets,
            int chunkCount, int worldSeed, out int majorCount)
        {
            LocationPreset[] allPresets = null;
            var pool = new List<LocationPreset>();
            foreach (var configuredName in layout.MajorLocationPool ?? new List<string>())
            {
                var name = Normalize(configuredName);
                var preset = locationPresets.Find(p => p != null && NameEquals(p.name, name));
                if (preset == null)
                {
                    if (allPresets == null)
                        allPresets = Resources.LoadAll<LocationPreset>(LocationFolder);
                    preset = allPresets.FirstOrDefault(p => p != null && NameEquals(p.name, name));
                    if (preset == null)
                    {
                        _diagnostics?.LogWarning("[WorldLayout] Location preset '" + configuredName + "' was not found; skipped.");
                        continue;
                    }
                }
                if (!HasScene(preset.name))
                {
                    _diagnostics?.LogWarning("[WorldLayout] Location '" + configuredName + "' has no scene in this build; skipped.");
                    continue;
                }
                if (!locationPresets.Contains(preset))
                    locationPresets.Add(preset);
                if (!pool.Contains(preset))
                    pool.Add(preset);
            }

            var random = new System.Random(worldSeed ^ MajorSeedSalt);
            Shuffle(pool, random);
            var order = Enumerable.Range(0, chunkCount).ToList();
            Shuffle(order, random);

            var assigned = new LocationPreset[chunkCount];
            majorCount = Math.Min(pool.Count, chunkCount);
            for (var i = 0; i < majorCount; i++)
                assigned[order[i]] = pool[i];
            return assigned;
        }

        private bool TryResolveBorders(RaidBorderVariantConfig variant, out Dictionary<string, GameObject> prefabs,
            out string error)
        {
            prefabs = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<string>();
            foreach (var name in variant.South.Concat(variant.West).Concat(variant.North).Concat(variant.East)
                         .Concat(new[] { CornerPrefabName }).Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var prefab = ResolveBorderPrefab(name);
                if (prefab != null && HasScene(prefab.name))
                    prefabs[name] = prefab;
                else
                    missing.Add("'" + name + "'");
            }

            error = missing.Count > 0 ? "border prefabs or their scenes not found: " + string.Join(", ", missing) : null;
            return missing.Count == 0;
        }

        /// <summary>
        /// The generator loads borders, locations and grid objects as scenes named after their preset. A missing scene
        /// throws inside its coroutine, and generation then never finishes.
        /// </summary>
        private static bool HasScene(string name)
        {
            return !string.IsNullOrEmpty(name) && Application.CanStreamedLevelBeLoaded(name);
        }

        private static GameObject ResolveBorderPrefab(string name)
        {
            if (name.Length == 0)
                return null;
            var prefab = Resources.Load<GameObject>(GridObjectFolder + "/" + name);
            if (prefab != null)
                return prefab;
            var preset = GetDatabasePreset(name);
            return preset != null ? preset.gameObject : null;
        }

        /// <summary>
        /// The generator walks columns inside rows, from the south-west corner. Every cell needs a border object,
        /// even an empty one: the generator reads it without a null check.
        /// </summary>
        private static List<WorldGenerator.Chunk> BuildChunks(RaidMapLayoutConfig layout, Biome[] biomes,
            LocationPreset[] locations)
        {
            var chunks = new List<WorldGenerator.Chunk>(layout.GridSide * layout.GridSide);
            var playableIndex = 0;
            for (var row = 0; row < layout.GridSide; row++)
            {
                for (var col = 0; col < layout.GridSide; col++)
                {
                    var chunk = new WorldGenerator.Chunk { border = new WorldGenerator.Chunk.Border() };
                    if (row >= layout.PlayableRowMin && row <= layout.PlayableRowMax
                        && col >= layout.PlayableColMin && col <= layout.PlayableColMax)
                    {
                        chunk.biome = biomes[playableIndex];
                        chunk.locationPreset = locations[playableIndex];
                        playableIndex++;
                    }
                    chunks.Add(chunk);
                }
            }
            return chunks;
        }

        private static void PlaceBorders(List<WorldGenerator.Chunk> chunks, RaidMapLayoutConfig layout,
            RaidBorderVariantConfig variant, Dictionary<string, GameObject> prefabs)
        {
            var west = layout.PlayableColMin - 1;
            var east = layout.PlayableColMax + 1;
            var south = layout.PlayableRowMin - 1;
            var north = layout.PlayableRowMax + 1;

            void Place(int col, int row, string name, int rotation)
            {
                var border = chunks[row * layout.GridSide + col].border;
                border.border = prefabs[Normalize(name)];
                border.rotation = rotation;
            }

            Place(west, south, CornerPrefabName, SouthWestCornerRotation);
            Place(east, south, CornerPrefabName, SouthEastCornerRotation);
            Place(west, north, CornerPrefabName, NorthWestCornerRotation);
            Place(east, north, CornerPrefabName, NorthEastCornerRotation);

            for (var col = west + 1; col < east; col++)
            {
                Place(col, south, variant.South[col - west - 1], SouthRotation);
                Place(col, north, variant.North[col - west - 1], NorthRotation);
            }
            for (var row = south + 1; row < north; row++)
            {
                Place(west, row, variant.West[row - south - 1], WestRotation);
                Place(east, row, variant.East[row - south - 1], EastRotation);
            }
        }

        private void DiscardClones()
        {
            if (_cloneHolder != null)
                UnityEngine.Object.Destroy(_cloneHolder);
            _cloneHolder = null;
        }

        private bool Reject(string reason)
        {
            _diagnostics?.LogError("[WorldLayout] Custom map layout rejected: " + reason);
            _diagnostics?.RecordCheck("world_layout", "custom_grid", false, reason);
            return false;
        }

        private static void Shuffle<T>(List<T> items, System.Random random)
        {
            for (var i = items.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                var item = items[i];
                items[i] = items[j];
                items[j] = item;
            }
        }

        private static string Normalize(string name)
        {
            return (name ?? string.Empty).Trim();
        }

        private static bool NameEquals(string left, string right)
        {
            return string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);
        }
    }
}
