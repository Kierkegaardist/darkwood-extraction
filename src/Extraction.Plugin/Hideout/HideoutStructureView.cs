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
        private const float PatchY = -79.8f;
        private const float NewFloorY = -79.5f;
        private const float StyledFloorY = -78.5f;
        // Above every floor and below furniture and rugs.
        private const float FinishY = -78.2f;
        // Above all of them and below whatever lies on the floor.
        private const float ShadeY = -78.05f;
        private const float ShadeReach = 95f;
        private const float ShadeStrength = 0.62f;
        private const int ShadeSteps = 4;
        private const float PaintingY = -80f;
        private const float PaintingStep = 32f;
        private const float GroundColliderY = -60f;
        private const string WallLampName = "Lamp_wall_01_outside";
        private const string PaintingName = "Level_med_cottage_tree_01";
        private const string NativeShadeName = "Level_ao_med_cottage_tree_01";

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
        private static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        private readonly HashSet<long> _grassSpots = new HashSet<long>();
        private readonly List<Renderer> _painted = new List<Renderer>();
        private List<PlanWall> _walls = new List<PlanWall>();
        private GameObject _painting;
        private Transform _wallLamp;
        private Vector3 _wallLampAt;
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
            Guard("painting", Repaint);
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
            foreach (var painted in _painted.Where(r => r != null))
                painted.enabled = true;
            _painted.Clear();
            if (_painting != null)
                UObject.Destroy(_painting);
            _painting = null;
            if (_wallLamp != null)
            {
                _wallLamp.position = _wallLampAt;
                _wallLamp.gameObject.SetActive(true);
            }
            _wallLamp = null;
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
            Guard("shade", CastShade);
            Guard("wall lamp", HangWallLamp);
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

        /// <summary>
        /// Floor, walls, shed and rubble of the native house are one picture, and so is its shading. The picture is laid again
        /// without the shed, which is a room like any other now, and the shading follows the walls that really stand.
        /// </summary>
        private void Repaint()
        {
            var sprites = _location.GetComponentsInChildren<tk2dBaseSprite>(true);
            var picture = sprites.FirstOrDefault(s => s.name.StartsWith(PaintingName, StringComparison.Ordinal));
            var definition = picture != null ? picture.CurrentSprite : null;
            if (definition == null || definition.positions.Length != 4 || definition.uvs.Length != 4)
                throw new InvalidOperationException("no usable house picture");
            var corners = definition.positions.Select(c => picture.transform.TransformPoint(Vector3.Scale(c, picture.scale))).ToArray();
            Vector3 along = corners[1] - corners[0], up = corners[2] - corners[0];
            int columns = Mathf.CeilToInt(along.magnitude / PaintingStep), rows = Mathf.CeilToInt(up.magnitude / PaintingStep);
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            for (var row = 0; row <= rows; row++)
            {
                for (var column = 0; column <= columns; column++)
                {
                    float s = (float)column / columns, t = (float)row / rows;
                    var at = corners[0] + along * s + up * t;
                    vertices.Add(new Vector3(at.x, 0f, at.z));
                    uvs.Add(definition.uvs[0] + (definition.uvs[1] - definition.uvs[0]) * s + (definition.uvs[2] - definition.uvs[0]) * t);
                    var color = picture.color;
                    color.a *= PaintedAt(at.x, at.z);
                    colors.Add(color);
                    if (row == rows || column == columns)
                        continue;
                    int first = row * (columns + 1) + column, above = first + columns + 1;
                    triangles.AddRange(new[] { first, above, first + 1, first + 1, above, above + 1 });
                }
            }
            _painting = CreateMesh("House", picture.gameObject.layer, vertices, uvs, triangles, picture.color, picture.GetComponent<Renderer>().sharedMaterial, PaintingY);
            _painting.GetComponent<MeshFilter>().sharedMesh.SetColors(colors);
            foreach (var native in sprites.Where(s => s == picture || s.name.StartsWith(NativeShadeName, StringComparison.Ordinal)).Select(s => s.GetComponent<Renderer>()).Where(r => r != null && r.enabled))
            {
                native.enabled = false;
                _painted.Add(native);
            }
        }

        /// <summary>The shed, its rubble and the cable to it lie south of the house. The rubble of the house does not reach that far.</summary>
        private static float PaintedAt(float x, float z)
        {
            var south = x > -90f ? -122f : -270f;
            return Mathf.Clamp01((z - south) / PaintingStep + 1f);
        }

        /// <summary>The native lamp on the south wall of the shed. It goes and comes with that wall.</summary>
        private void HangWallLamp()
        {
            if (_wallLamp == null)
            {
                _wallLamp = _location.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name.StartsWith(WallLampName, StringComparison.Ordinal));
                if (_wallLamp == null)
                    return;
                _wallLampAt = _wallLamp.position;
            }
            int line = HideoutPlanGrid.ToLine(_wallLampAt.z), at = HideoutPlanGrid.ToCell(_wallLampAt.x);
            var hangs = Grid.HasWall(false, line, at) && Grid.OpeningAt(false, line, at) == null && Grid.HasFloor(at, line);
            _wallLamp.gameObject.SetActive(hangs);
            if (hangs)
                _wallLamp.position = _wallLampAt + new Vector3(0f, 0f, Grid.IsInnerWall(false, line, at) ? 0f : HideoutPlanSurface.OuterArt - HideoutPlanSurface.InnerArt);
        }

        /// <summary>The floor is darker at the foot of the walls, in old rooms and new ones alike.</summary>
        private void CastShade()
        {
            var prefab = Resources.Load<GameObject>("Prefabs/" + PluginServices.Catalog?.HideoutVisuals?.FloorPrefab);
            var definition = prefab.GetComponent<tk2dBaseSprite>().Collection.spriteDefinitions[prefab.GetComponent<tk2dBaseSprite>().spriteId];
            var middle = definition.uvs.Aggregate(Vector2.zero, (sum, uv) => sum + uv) / definition.uvs.Length;
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var triangles = new List<int>();
            const float step = HideoutPlanGrid.CellSize / ShadeSteps;
            foreach (var cell in Grid.Cells())
            {
                float x = HideoutPlanGrid.ToWorld(cell[0]), z = HideoutPlanGrid.ToWorld(cell[1]);
                var near = _walls.Where(w => w.Art.X0 < x + HideoutPlanGrid.CellSize + ShadeReach && w.Art.X1 > x - ShadeReach
                    && w.Art.Z0 < z + HideoutPlanGrid.CellSize + ShadeReach && w.Art.Z1 > z - ShadeReach).ToList();
                if (near.Count == 0)
                    continue;
                var first = vertices.Count;
                for (var row = 0; row <= ShadeSteps; row++)
                {
                    for (var column = 0; column <= ShadeSteps; column++)
                    {
                        vertices.Add(new Vector3(x + column * step, 0f, z + row * step));
                        colors.Add(new Color(0f, 0f, 0f, ShadeStrength * HideoutPlanSurface.ShadeAt(near, x + column * step, z + row * step, ShadeReach)));
                        if (row == ShadeSteps || column == ShadeSteps)
                            continue;
                        int at = first + row * (ShadeSteps + 1) + column, above = at + ShadeSteps + 1;
                        triangles.AddRange(new[] { at, above, at + 1, at + 1, above, above + 1 });
                    }
                }
            }
            var go = CreateMesh("Shade", prefab.layer, vertices, Enumerable.Repeat(middle, vertices.Count).ToList(), triangles, Color.black, definition.material, ShadeY);
            go.GetComponent<MeshFilter>().sharedMesh.SetColors(colors);
            _shell.Add(go);
        }

        private void LayFloors()
        {
            Guard("floor patches", () => _shell.Add(CreateFloor("Patches", HideoutPlanSurface.Patches(Grid), WornBoards, PatchY)));
            Guard("thresholds", () => _shell.Add(CreateFloor("Thresholds", HideoutPlanSurface.Thresholds(Grid), CleanBoards, NewFloorY)));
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

        /// <summary>Close to the painted floor of the house before it is cleaned.</summary>
        private static readonly Color WornBoards = new Color(0.66f, 0.6f, 0.45f);

        private static Color TintOf(int style)
        {
            var tint = Rules.FloorStyles.ElementAtOrDefault(style)?.Tint;
            return tint != null && tint.Count >= 3 ? new Color(tint[0], tint[1], tint[2]) : Color.white;
        }

        internal GameObject CreateFloor(string name, int style, List<int[]> cells, Color color, float y)
        {
            var rule = Rules.FloorStyles.ElementAtOrDefault(style);
            var boxes = cells.Select(c => new PlanBox
            {
                X0 = HideoutPlanGrid.ToWorld(c[0]), Z0 = HideoutPlanGrid.ToWorld(c[1]), X1 = HideoutPlanGrid.ToWorld(c[0] + 1), Z1 = HideoutPlanGrid.ToWorld(c[1] + 1)
            }).ToList();
            return CreateFloor(name, boxes, color, y, string.IsNullOrEmpty(rule?.Image) ? null : rule);
        }

        /// <summary>
        /// Boards come from a native floor, whose picture sits on a sheet with others and cannot repeat by itself. They are cut by
        /// world position and therefore run on from room to room.
        /// </summary>
        /// <param name="own">With a picture of the mod itself instead.</param>
        internal static GameObject CreateFloor(string name, List<PlanBox> boxes, Color color, float y, FloorStyle own = null, float step = HideoutPlanGrid.CellSize)
        {
            var visuals = PluginServices.Catalog?.HideoutVisuals;
            var prefab = Resources.Load<GameObject>("Prefabs/" + visuals?.FloorPrefab);
            var sprite = prefab != null ? prefab.GetComponent<tk2dBaseSprite>() : null;
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition == null || definition.material == null || definition.positions.Length != 4 || definition.uvs.Length != 4)
                throw new InvalidOperationException("no usable floor picture " + visuals?.FloorPrefab);
            var size = own != null ? Mathf.Max(64f, own.Size) : 1f;

            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            foreach (var box in boxes)
            {
                foreach (var x in Cuts(box.X0, box.X1, step))
                {
                    foreach (var z in Cuts(box.Z0, box.Z1, step))
                    {
                        var first = vertices.Count;
                        for (var i = 0; i < 4; i++)
                        {
                            float px = (i & 1) == 0 ? x.x : x.y, pz = i >> 1 == 0 ? z.x : z.y;
                            vertices.Add(new Vector3(px, 0f, pz));
                            if (own != null)
                            {
                                uvs.Add(new Vector2((px - HideoutPlanGrid.Offset) / size, (pz - HideoutPlanGrid.Offset) / size));
                                continue;
                            }
                            float u = HideoutPlanSurface.InPicture(px, (x.x + x.y) / 2f, false), v = HideoutPlanSurface.InPicture(pz, (z.x + z.y) / 2f, true);
                            uvs.Add(definition.uvs[0] + (definition.uvs[1] - definition.uvs[0]) * u + (definition.uvs[2] - definition.uvs[0]) * v);
                        }
                        triangles.AddRange(new[] { first, first + 2, first + 1, first + 1, first + 2, first + 3 });
                    }
                }
            }
            return CreateMesh(name, prefab.layer, vertices, uvs, triangles, color, own != null ? OwnMaterial(own.Image, definition.material) : definition.material, y);
        }

        /// <summary>Cuts a side at every line of a grid that the floor tiles are on as well.</summary>
        private static List<Vector2> Cuts(float from, float to, float step)
        {
            var cuts = new List<Vector2>();
            while (from < to - 0.01f)
            {
                var next = Mathf.Min(to, (Mathf.Floor((from - HideoutPlanGrid.Offset) / step + 0.001f) + 1f) * step + HideoutPlanGrid.Offset);
                cuts.Add(new Vector2(from, next));
                from = next;
            }
            return cuts;
        }

        private static Material OwnMaterial(string file, Material native)
        {
            if (Materials.TryGetValue(file, out var known) && known != null)
                return known;
            var path = Path.Combine(PluginServices.PluginDirectory, "content", "art", Path.GetFileName(file));
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = file, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat };
            if (!File.Exists(path) || !texture.LoadImage(File.ReadAllBytes(path)))
            {
                UObject.Destroy(texture);
                throw new InvalidOperationException("no picture at " + path);
            }
            return Materials[file] = new Material(native) { mainTexture = texture };
        }

        // ---- walls -----------------------------------------------------------------------

        private void RaiseWalls()
        {
            var sprite = Resources.Load<GameObject>("Prefabs/Tiles/Wall/Wall_leftRight")?.GetComponentsInChildren<tk2dBaseSprite>(true).FirstOrDefault(s => s.name == "bg");
            var definition = sprite != null && sprite.Collection != null ? sprite.Collection.spriteDefinitions[sprite.spriteId] : null;
            if (definition?.material == null)
                throw new InvalidOperationException("no wall picture");
            var ink = definition.uvs.Aggregate(Vector2.zero, (sum, uv) => sum + uv) / definition.uvs.Length;

            _walls = HideoutPlanSurface.Walls(Grid);
            foreach (var wall in _walls)
            {
                var body = wall.Body;
                var go = Part("Wall", WallLayer); // WallName
                go.transform.position = new Vector3((body.X0 + body.X1) / 2f, wall.Inner ? InnerWallY : OuterWallY, (body.Z0 + body.Z1) / 2f);
                go.AddComponent<BoxCollider>().size = new Vector3(body.X1 - body.X0, WallHeight, body.Z1 - body.Z0);
                go.SetActive(true);
            }
            _shell.Add(CreateInk("WallsOuter", _walls.Where(w => !w.Inner).Select(w => w.Art), ink, definition.material, OuterWallY));
            _shell.Add(CreateInk("WallsInner", _walls.Where(w => w.Inner).Select(w => w.Art), ink, definition.material, InnerWallY));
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
                // A free end of a wall reaches past its last tile, and so does the strip.
                if (!Grid.HasWall(vertical, line, next) && !Grid.HasWall(!vertical, corner, line) && !Grid.HasWall(!vertical, corner, line - 1))
                    return visible;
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

        private GameObject CreateInk(string name, IEnumerable<PlanBox> rects, Vector2 ink, Material material, float y)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            foreach (var r in rects)
            {
                var first = vertices.Count;
                vertices.AddRange(new[] { new Vector3(r.X0, 0f, r.Z0), new Vector3(r.X1, 0f, r.Z0), new Vector3(r.X0, 0f, r.Z1), new Vector3(r.X1, 0f, r.Z1) });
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
