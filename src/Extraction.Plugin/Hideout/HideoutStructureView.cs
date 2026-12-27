using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Shows the campaign's floor plan in the native scene. The native walls are taken down once and all walls are put up
    /// from the plan. Native doors and windows stay as long as the plan has them. Grass runs on far beyond the last wall.
    /// </summary>
    internal sealed class HideoutStructureView
    {
        private const string LogTag = "[Structure] ";
        internal const string WallName = "DWX_Wall";
        private const int WallLayer = 15;
        private const int GroundLayer = 1;
        private const float OuterWallY = 15f;
        private const float InnerWallY = 1f;
        private const float WallHeight = 50f;
        private const float OpeningOverlap = 10f;
        // The painted floor of the house is at -80, clean boards of the old rooms at -79.
        private const float NewFloorY = -79.5f;
        private const float StyledFloorY = -78.5f;
        // Above every floor and below furniture and rugs.
        private const float FinishY = -78.2f;
        private const float GroundColliderY = -60f;

        /// <summary>How far the player may walk from the outermost wall.</summary>
        internal const float WalkMargin = 600f;
        // Grass that can be seen from the walk limit, with the camera zoomed out.
        private const float GrassMargin = 1900f;
        private const float GrassStep = 600f;
        private const float GrassY = -200f;
        private const string GrassPrefab = "Biomes/Grounds/ground_meadow_00_loops";
        private static readonly string[] TuftPrefabs =
        {
            "Biomes/Grounds/ground_add_grass_02", "Biomes/Grounds/ground_add_grass_02b", "Biomes/Grounds/ground_add_grass_05",
            "Biomes/Grounds/ground_add_grass_long_meadow", "Biomes/Grounds/ground_add_flowers_01"
        };

        private static readonly string[] ClearedObjects =
        {
            "wall_small_holes", "wall_big_destroyed", "wall_small_destroyed", "wall_big_holes", "fence_", "cote_1", "cote_3", "ladder_1", "deadbody_mutated_generator_shed"
        };
        private const string HouseTree = "_Tree_dry_medium3lv_01_ani_cottageTree";

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<GameObject> _shell = new List<GameObject>();
        private readonly List<GameObject> _grass = new List<GameObject>();
        private readonly Dictionary<string, GameObject> _openings = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        private readonly HashSet<long> _grassSpots = new HashSet<long>();
        private Transform _location;
        private Transform _tiles;

        internal HideoutStructureView(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        internal bool IsActive { get; private set; }

        /// <summary>The plan that is on screen.</summary>
        internal HideoutPlanGrid Grid { get; private set; } = new HideoutPlanGrid(null);

        /// <summary>X and Z of the outermost walls, widened by a margin.</summary>
        internal Rect Bounds(float margin)
        {
            var b = HideoutStructurePolicy.WorldBounds(Grid, margin);
            return Rect.MinMaxRect(b[0], b[1], b[2], b[3]);
        }

        internal void InitializeForHideout(Transform location, CampaignProfile profile)
        {
            Cleanup();
            _location = location;
            if (location == null)
                return;
            _tiles = location.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Wall Tiles") ?? location;
            var chunk = _tiles.childCount > 0 ? _tiles.GetChild(0) : null;
            if (chunk != null)
                _tiles = chunk;
            var removed = ClearNative();
            IsActive = true;
            Show(profile);
            _diagnostics?.LogInfo(LogTag + removed + " native pieces cleared, " + Grid.FloorCount + " floor tiles, " + Grid.WallCount + " wall tiles, "
                + _openings.Count + " doors and windows, " + _grass.Count + " grass pieces");
            _diagnostics?.RecordCheck("Hideout", "StructureBuilt", _openings.Count == Grid.Openings.Count, _openings.Count + "/" + Grid.Openings.Count + " openings");
        }

        internal void Cleanup()
        {
            foreach (var go in _shell.Concat(_grass).Where(g => g != null))
                UObject.Destroy(go);
            // At once: the next visit may start in this frame and would take them for its own.
            foreach (var go in _openings.Values.Where(g => g != null))
                UObject.DestroyImmediate(go);
            _shell.Clear();
            _grass.Clear();
            _grassSpots.Clear();
            _openings.Clear();
            _location = null;
            _tiles = null;
            IsActive = false;
        }

        /// <summary>Brings the scene in line with the campaign. Doors and windows have to be bound again afterwards.</summary>
        internal void Show(CampaignProfile profile)
        {
            if (!IsActive)
                return;
            var before = Bounds(80f);
            Grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            foreach (var go in _shell.Where(g => g != null))
            {
                // At once: old and new walls must not both be there for the path grid.
                go.SetActive(false);
                UObject.Destroy(go);
            }
            _shell.Clear();
            Guard("floor", LayFloors);
            Guard("walls", RaiseWalls);
            Guard("wall finishes", FinishWalls);
            Guard("doors and windows", HangOpenings);
            Guard("grass", GrowGrass);
            Guard("location", CoverGrounds);
            Physics.SyncTransforms();
            Guard("paths", () => UpdatePaths(before));
        }

        private void UpdatePaths(Rect before)
        {
            var after = Bounds(80f);
            var area = Rect.MinMaxRect(Mathf.Min(before.xMin, after.xMin), Mathf.Min(before.yMin, after.yMin), Mathf.Max(before.xMax, after.xMax), Mathf.Max(before.yMax, after.yMax));
            var bounds = new Bounds(new Vector3(area.center.x, 0f, area.center.y), new Vector3(area.width, 200f, area.height));
            Action<AstarPath> scan = astar =>
            {
                // Doors that are gone would stay on the map as such.
                var grid = astar.astarData != null ? astar.astarData.gridGraph : null;
                foreach (var node in grid?.GetNodesInArea(new Bounds(bounds.center, new Vector3(bounds.size.x, 4000f, bounds.size.z))) ?? new List<Pathfinding.GraphNode>())
                    node.Tag = 0;
                astar.UpdateGraphs(bounds);
                foreach (var go in _openings.Values.Where(g => g != null))
                    TagOpening(go);
                astar.FlushGraphUpdates();
            };
            if (PluginServices.Furniture != null)
                PluginServices.Furniture.Barricades.Rescan(scan);
            else if (AstarPath.active != null)
                scan(AstarPath.active);
        }

        /// <summary>The tags the game gives doors and windows. New ones get theirs when they are bound.</summary>
        private static void TagOpening(GameObject go)
        {
            var door = go.GetComponent<Door>();
            var window = go.GetComponent<Window>();
            var update = door != null ? door.graphUpdateScene : window != null ? window.graphUpdate : null;
            if (update == null)
                return;
            update.setTag = door != null ? door.barricaded ? 5 : door.opened || door.destroyed ? 0 : 7 : window.barricaded ? 5 : window.blocked ? 10 : 4;
            update.Apply();
        }

        // ---- native scene ----------------------------------------------------------------

        private int ClearNative()
        {
            var gone = new List<GameObject>();
            foreach (var part in _location.GetComponentsInChildren<Transform>(true))
            {
                var parent = part.parent;
                if (parent == null || part == _location)
                    continue;
                var name = part.name;
                var isWall = (name.StartsWith("Wall_", StringComparison.Ordinal) || name.StartsWith("WallSmall_", StringComparison.Ordinal))
                    && part.GetComponent<Item>() == null && part.GetComponent<Window>() == null && part.GetComponent<Door>() == null;
                var isJunk = parent.name == "Objects" && !name.StartsWith(HouseTree, StringComparison.Ordinal)
                    && ClearedObjects.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase));
                if (isWall || isJunk || parent.name == "Tress" || parent.name == "Trees" && !name.StartsWith(HouseTree, StringComparison.Ordinal))
                    gone.Add(part.gameObject);
            }
            foreach (var go in gone.Where(g => g != null))
                UObject.DestroyImmediate(go);
            return gone.Count;
        }

        /// <summary>The tree that grew through the ruined room, once that room is restored.</summary>
        internal void FellHouseTree()
        {
            if (_location == null)
                return;
            foreach (var tree in _location.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith(HouseTree, StringComparison.Ordinal)).ToList())
            {
                if (tree != null)
                    UObject.Destroy(tree.gameObject);
            }
        }

        /// <summary>The location is where the game believes the player to be at home.</summary>
        private void CoverGrounds()
        {
            var box = _location.GetComponent<BoxCollider>();
            if (box == null)
                return;
            var area = Bounds(GrassMargin);
            var scale = _location.lossyScale;
            box.center = _location.InverseTransformPoint(new Vector3(area.center.x, box.bounds.center.y, area.center.y));
            var size = Quaternion.Inverse(_location.rotation) * new Vector3(area.width, 0f, area.height);
            box.size = new Vector3(Mathf.Max(box.size.x, Mathf.Abs(size.x / scale.x)), Mathf.Max(box.size.y, Mathf.Abs(size.y / scale.y)), Mathf.Max(box.size.z, Mathf.Abs(size.z / scale.z)));
        }

        // ---- floor -----------------------------------------------------------------------

        private static StructureConfig Rules
        {
            get { return PluginServices.Catalog?.Furniture?.Structure ?? new StructureConfig(); }
        }

        private void LayFloors()
        {
            foreach (var style in Grid.Cells().Where(c => c[2] > 0 || !HideoutPlanGrid.IsFoundation(c[0], c[1])).GroupBy(c => c[2]))
            {
                var cells = style.ToList();
                Guard("floor style " + style.Key, () =>
                {
                    var color = style.Key == 0 ? CleanBoards : TintOf(style.Key);
                    _shell.Add(CreateFloor("Floor_" + style.Key, style.Key, cells, color, style.Key == 0 ? NewFloorY : StyledFloorY));
                });
            }

            // Footsteps, and that this is indoors. The house has its own.
            var native = Resources.Load<GameObject>("Prefabs/Tiles/InsideTileWood")?.GetComponent<Ground>();
            foreach (var run in Grid.ToPlan().Floor)
            {
                var start = run.Start;
                while (start < run.Start + run.Length)
                {
                    var end = start;
                    while (end < run.Start + run.Length && !HideoutPlanGrid.IsFoundation(end, run.Line))
                        end++;
                    if (end > start)
                    {
                        var go = Part("Ground", GroundLayer);
                        go.transform.position = new Vector3(HideoutPlanGrid.ToWorld(start) + (end - start) * HideoutPlanGrid.CellSize / 2f, GroundColliderY,
                            HideoutPlanGrid.ToWorld(run.Line) + HideoutPlanGrid.CellSize / 2f);
                        go.AddComponent<BoxCollider>().size = new Vector3((end - start) * HideoutPlanGrid.CellSize, 10f, HideoutPlanGrid.CellSize);
                        var ground = go.AddComponent<Ground>();
                        if (native != null)
                            ground.groundType = native.groundType;
                        ground.isInside = true;
                        go.SetActive(true);
                    }
                    start = Math.Max(end, start) + 1;
                }
            }
        }

        /// <summary>The same as in the old rooms once they are clean.</summary>
        private static readonly Color CleanBoards = new Color(1f, 0.93f, 0.78f);

        private static Color TintOf(int style)
        {
            var tint = Rules.FloorStyles.ElementAtOrDefault(style)?.Tint;
            return tint != null && tint.Count >= 3 ? new Color(tint[0], tint[1], tint[2]) : Color.white;
        }

        /// <summary>Boards come from a native floor, whose picture sits on a sheet with others and cannot repeat by itself.</summary>
        internal GameObject CreateFloor(string name, int style, List<int[]> cells, Color color, float y)
        {
            var visuals = PluginServices.Catalog?.HideoutVisuals;
            var prefab = Resources.Load<GameObject>("Prefabs/" + visuals?.FloorPrefab);
            var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition == null || definition.material == null || definition.positions.Length != 4 || definition.uvs.Length != 4)
                throw new InvalidOperationException("no usable floor picture " + visuals?.FloorPrefab);
            var rule = Rules.FloorStyles.ElementAtOrDefault(style);
            var own = !string.IsNullOrEmpty(rule?.Image);
            var size = own ? Mathf.Max(64f, rule.Size) : 1024f;
            // The native picture is clear along its edges, so only the tiles in between repeat.
            var period = own ? size : size - 2f * HideoutPlanGrid.CellSize;
            var inset = own ? 0f : HideoutPlanGrid.CellSize;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            foreach (var cell in cells)
            {
                float x = HideoutPlanGrid.ToWorld(cell[0]), z = HideoutPlanGrid.ToWorld(cell[1]);
                // Grid lines lie on 32 + 64 k, so a cell never crosses the edge of the picture.
                float u = (inset + Mathf.Repeat(x - HideoutPlanGrid.Offset, period)) / size, v = (inset + Mathf.Repeat(z - HideoutPlanGrid.Offset, period)) / size;
                var step = HideoutPlanGrid.CellSize / size;
                var first = vertices.Count;
                for (var i = 0; i < 4; i++)
                {
                    int right = i & 1, up = i >> 1;
                    vertices.Add(new Vector3(x + right * HideoutPlanGrid.CellSize, 0f, z + up * HideoutPlanGrid.CellSize));
                    float a = u + right * step, b = v + up * step;
                    uvs.Add(own ? new Vector2(a, b) : definition.uvs[0] + (definition.uvs[1] - definition.uvs[0]) * a + (definition.uvs[2] - definition.uvs[0]) * b);
                }
                triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
            }
            return CreateMesh(name, prefab.layer, vertices, uvs, triangles, color, own ? OwnMaterial(rule.Image, definition.material) : definition.material, y);
        }

        private Material OwnMaterial(string file, Material native)
        {
            if (_materials.TryGetValue(file, out var known) && known != null)
                return known;
            var path = Path.Combine(PluginServices.PluginDirectory, "content", "art", Path.GetFileName(file));
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = file, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat };
            if (!File.Exists(path) || !texture.LoadImage(File.ReadAllBytes(path)))
            {
                UObject.Destroy(texture);
                throw new InvalidOperationException("no picture at " + path);
            }
            return _materials[file] = new Material(native) { mainTexture = texture };
        }

        // ---- walls -----------------------------------------------------------------------

        private void RaiseWalls()
        {
            var sprite = Resources.Load<GameObject>("Prefabs/Tiles/Wall/Wall_leftRight")?.GetComponentsInChildren<tk2dBaseSprite>(true).FirstOrDefault(s => s.name == "bg");
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition?.material == null)
                throw new InvalidOperationException("no wall picture");
            var ink = definition.uvs.Aggregate(Vector2.zero, (sum, uv) => sum + uv) / definition.uvs.Length;

            var outer = new List<Rect>();
            var inner = new List<Rect>();
            foreach (var vertical in new[] { false, true })
            {
                foreach (var line in Grid.Edges(vertical).GroupBy(e => e[0]))
                {
                    var ats = line.Select(e => e[1]).OrderBy(a => a).ToList();
                    var i = 0;
                    while (i < ats.Count)
                    {
                        var from = ats[i];
                        if (Grid.OpeningAt(vertical, line.Key, from) != null)
                        {
                            i++;
                            continue;
                        }
                        var isInner = Grid.IsInnerWall(vertical, line.Key, from);
                        var to = from + 1;
                        i++;
                        while (i < ats.Count && ats[i] == to && Grid.OpeningAt(vertical, line.Key, to) == null && Grid.IsInnerWall(vertical, line.Key, to) == isInner)
                        {
                            to++;
                            i++;
                        }
                        AddWall(vertical, line.Key, from, to, isInner, isInner ? inner : outer);
                    }
                }
            }
            _shell.Add(CreateInk("WallsOuter", outer, ink, definition.material, OuterWallY));
            _shell.Add(CreateInk("WallsInner", inner, ink, definition.material, InnerWallY));
        }

        private void AddWall(bool vertical, int line, int from, int to, bool isInner, List<Rect> art)
        {
            var body = isInner ? 8f : 16f;
            var visible = isInner ? 10f : 20f;
            float across = HideoutPlanGrid.ToWorld(line), start = HideoutPlanGrid.ToWorld(from), end = HideoutPlanGrid.ToWorld(to);
            float before = Reach(vertical, line, from - 1, visible), after = Reach(vertical, line, to, visible);
            art.Add(vertical
                ? Rect.MinMaxRect(across - visible, start - before, across + visible, end + after)
                : Rect.MinMaxRect(start - before, across - visible, end + after, across + visible));

            var go = Part("Wall", WallLayer); // WallName
            before = Reach(vertical, line, from - 1, body);
            after = Reach(vertical, line, to, body);
            var middle = (start - before + end + after) / 2f;
            var length = end + after - start + before;
            go.transform.position = vertical ? new Vector3(across, isInner ? InnerWallY : OuterWallY, middle) : new Vector3(middle, isInner ? InnerWallY : OuterWallY, across);
            go.AddComponent<BoxCollider>().size = vertical ? new Vector3(body * 2f, WallHeight, length) : new Vector3(length, WallHeight, body * 2f);
            go.SetActive(true);
        }

        /// <summary>A strip along the foot of each wall, on the side of the rooms that have a finish.</summary>
        private void FinishWalls()
        {
            var native = Resources.Load<GameObject>("Prefabs/" + PluginServices.Catalog?.HideoutVisuals?.FloorPrefab);
            var sprite = native != null ? native.GetComponent<tk2dBaseSprite>() : null;
            var material = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId].material : null;
            foreach (var group in Grid.Cells().Where(c => Grid.FinishAt(c[0], c[1]) > 0).GroupBy(c => Grid.FinishAt(c[0], c[1])))
            {
                var finish = Rules.WallFinishes.ElementAtOrDefault(group.Key);
                if (string.IsNullOrEmpty(finish?.Image) || material == null)
                    continue;
                foreach (var vertical in new[] { false, true })
                {
                    var vertices = new List<Vector3>();
                    var uvs = new List<Vector2>();
                    var triangles = new List<int>();
                    foreach (var cell in group)
                    {
                        for (var far = 0; far < 2; far++)
                            AddStrip(finish, vertical, cell[0], cell[1], far == 1, vertices, uvs, triangles);
                    }
                    if (vertices.Count > 0)
                        _shell.Add(CreateMesh("Finish_" + group.Key, native.layer, vertices, uvs, triangles, Color.white, OwnMaterial(finish.Image, material), FinishY + (vertical ? 0.1f : 0f)));
                }
            }
        }

        private void AddStrip(WallFinish finish, bool vertical, int x, int z, bool far, List<Vector3> vertices, List<Vector2> uvs, List<int> triangles)
        {
            int line = (vertical ? x : z) + (far ? 1 : 0), at = vertical ? z : x;
            if (!Grid.HasWall(vertical, line, at))
                return;
            var opening = Grid.OpeningAt(vertical, line, at);
            if (opening != null && opening.Kind != HideoutPlanOpening.KindWindow && opening.Start + 1 == at)
                return;
            var visible = Grid.IsInnerWall(vertical, line, at) ? 10f : 20f;
            var into = far ? -1f : 1f;
            // Where the wall turns away from the room, the strip goes around the corner.
            float Past(int next, int corner)
            {
                var turnsAway = !Grid.HasWall(vertical, line, next) && !Grid.HasWall(!vertical, corner, far ? line - 1 : line);
                return turnsAway && Grid.HasWall(!vertical, corner, far ? line : line - 1) ? visible + finish.Depth : 0f;
            }
            float from = HideoutPlanGrid.ToWorld(at) - Past(at - 1, at), to = HideoutPlanGrid.ToWorld(at + 1) + Past(at + 1, at + 1);
            float wall = HideoutPlanGrid.ToWorld(line) + into * (visible - 2f), room = wall + into * finish.Depth;
            var first = vertices.Count;
            foreach (var across in new[] { room, wall })
            {
                foreach (var along in new[] { from, to })
                {
                    vertices.Add(vertical ? new Vector3(across, 0f, along) : new Vector3(along, 0f, across));
                    uvs.Add(new Vector2((along - HideoutPlanGrid.Offset) / finish.Length, across == wall ? 1f : 0f));
                }
            }
            // Seen from above in either direction.
            var isTurned = vertical ? !far : far;
            triangles.AddRange(isTurned ? new[] { first, first + 1, first + 2, first + 1, first + 3, first + 2 } : new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
        }

        /// <summary>How far a wall sticks out past its last tile: into a door frame, or as much as fills a corner.</summary>
        private float Reach(bool vertical, int line, int next, float half)
        {
            if (!Grid.HasWall(vertical, line, next))
                return half;
            return Grid.OpeningAt(vertical, line, next) != null ? OpeningOverlap : 0f;
        }

        private GameObject CreateInk(string name, List<Rect> rects, Vector2 ink, Material material, float y)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            foreach (var r in rects)
            {
                var first = vertices.Count;
                vertices.AddRange(new[] { new Vector3(r.xMin, 0f, r.yMin), new Vector3(r.xMax, 0f, r.yMin), new Vector3(r.xMin, 0f, r.yMax), new Vector3(r.xMax, 0f, r.yMax) });
                triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
            }
            return CreateMesh(name, WallLayer, vertices, Enumerable.Repeat(ink, vertices.Count).ToList(), triangles, Color.black, material, y);
        }

        // ---- doors and windows -----------------------------------------------------------

        private void HangOpenings()
        {
            var wanted = Grid.Openings.ToDictionary(HideoutPlanGeometry.FixtureId, o => o);
            foreach (var native in _location.GetComponentsInChildren<Door>(true).Select(d => d.gameObject)
                .Concat(_location.GetComponentsInChildren<Window>(true).Select(w => w.gameObject)).ToList())
            {
                var id = HideoutFortificationService.BuildId(native.transform);
                if (wanted.ContainsKey(id))
                    _openings[id] = native;
                else
                {
                    _openings.Remove(id);
                    var player = Player.Instance;
                    if (player != null && player.selectedObject != null && player.selectedObject.IsChildOf(native.transform))
                        player.deselectObject(true);
                    // At once, as the fixtures are looked up again in this frame.
                    UObject.DestroyImmediate(native);
                }
            }
            foreach (var entry in wanted.Where(w => !_openings.TryGetValue(w.Key, out var there) || there == null).ToList())
                Guard(entry.Key, () => _openings[entry.Key] = Hang(entry.Value));
        }

        private GameObject Hang(HideoutPlanOpening opening)
        {
            var name = HideoutPlanGeometry.PrefabName(opening.Kind);
            var prefab = Resources.Load<GameObject>("Prefabs/Tiles/" + (opening.Kind == HideoutPlanOpening.KindWindow ? "Window/" : "Door/") + name);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + name);
            HideoutPlanGeometry.Pivot(opening, out var x, out var z, out var yaw);
            var go = UObject.Instantiate(prefab, new Vector3(x, 0f, z), Quaternion.Euler(90f, yaw, 0f), _tiles);
            go.name = name; // the fixture id is built from it
            foreach (var saveable in go.GetComponentsInChildren<SaveableObject>(true))
                saveable.dontSave = true;
            var window = go.GetComponent<Window>();
            if (window != null)
                window.init();
            return go;
        }

        // ---- grass -----------------------------------------------------------------------

        /// <summary>The meadow of the raids, laid the same way. It only ever grows, as a smaller house leaves the rest unseen.</summary>
        private void GrowGrass()
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + GrassPrefab);
            if (prefab == null)
                throw new InvalidOperationException("missing prefab " + GrassPrefab);
            var area = Bounds(GrassMargin);
            var tufts = TuftPrefabs.Select(t => Resources.Load<GameObject>("Prefabs/" + t)).Where(t => t != null).ToArray();
            for (var i = Mathf.FloorToInt(area.xMin / GrassStep); i <= Mathf.CeilToInt(area.xMax / GrassStep); i++)
            {
                for (var k = Mathf.FloorToInt(area.yMin / GrassStep); k <= Mathf.CeilToInt(area.yMax / GrassStep); k++)
                {
                    if (!_grassSpots.Add(((long)i << 32) ^ (uint)k))
                        continue;
                    // The same meadow on every visit.
                    var rng = new System.Random(i * 7919 + k * 104729);
                    Grow(prefab, i * GrassStep, k * GrassStep, GrassY + (float)rng.NextDouble() * 0.5f, rng.Next(2) * 180f, 1f);
                    for (var n = 0; n < 2 && tufts.Length > 0; n++)
                        Grow(tufts[rng.Next(tufts.Length)], i * GrassStep + rng.Next(-300, 300), k * GrassStep + rng.Next(-300, 300), GrassY + 5f + (float)rng.NextDouble() * 5f,
                            rng.Next(360), 0.7f + (float)rng.NextDouble() * 0.5f);
                }
            }
        }

        private void Grow(GameObject prefab, float x, float z, float y, float yaw, float scale)
        {
            var go = UObject.Instantiate(prefab, new Vector3(x, y, z), Quaternion.Euler(90f, yaw, 0f));
            go.name = "DWX_Grass";
            go.transform.localScale = prefab.transform.localScale * scale;
            foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                collider.enabled = false;
            foreach (var saveable in go.GetComponentsInChildren<SaveableObject>(true))
                saveable.dontSave = true;
            _grass.Add(go);
        }

        // ---- helpers ---------------------------------------------------------------------

        private GameObject Part(string name, int layer)
        {
            var go = new GameObject("DWX_" + name);
            go.SetActive(false);
            go.layer = layer;
            _shell.Add(go);
            return go;
        }

        internal static GameObject CreateMesh(string name, int layer, List<Vector3> vertices, List<Vector2> uvs, List<int> triangles, Color color, Material material, float y)
        {
            var mesh = new Mesh { name = "DWX_" + name };
            if (vertices.Count > 65000)
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(Enumerable.Repeat(color, vertices.Count).ToList());
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();
            var go = new GameObject(mesh.name) { layer = layer };
            go.transform.position = new Vector3(0f, y, 0f);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + what + " failed: " + ex);
                _diagnostics?.RecordCheck("Hideout", "Structure " + what, false, ex.Message);
            }
        }
    }
}
