using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;
    using Door = global::Door;
    using Ground = global::Ground;
    using Inventory = global::Inventory;
    using Item = global::Item;
    using PosType = global::PosType;
    using Window = global::Window;
    using WorldChunk = global::WorldChunk;

    /// <summary>
    /// The buildings, fences and furniture of a faction's base. They are put up on a cleared part of the map before
    /// anybody is placed, with the same walls, doors and floors the hideout is made of.
    /// </summary>
    internal sealed class FactionCompound
    {
        private const int WallLayer = 15;
        private const int GroundLayer = 1;
        private const int SolidLayer = 22;
        private const float WallHeight = 50f;
        private const float OuterWallY = 15f;
        private const float InnerWallY = 1f;
        private const float FloorY = -78.5f;
        private const float GroundColliderY = -60f;
        private const float DirtY = -190f;
        internal const float ScarY = -70f;
        private const float ScarOutsideY = -150f;
        private const int UsualQueue = 3000;
        /// <summary>The stains in the house are too faint for grass.</summary>
        internal static readonly List<MessLook> BloodOutside = new List<MessLook>
        {
            new MessLook { Prefab = "Biomes/Grounds/ground_add_puddle_01_blood", Size = 150 },
            new MessLook { Prefab = "Biomes/Grounds/ground_add_puddles_03_blood", Size = 190 }
        };
        private const float ClearMargin = 260f;
        private const float ReachMargin = 160f;
        private const float ReachLimit = 1000f;
        private const float TableReach = 170f;
        private const float LightReach = 2000f;
        private const float LightPollSeconds = 0.5f;
        private const int FlatConstraints = 52;

        private static readonly HashSet<string> Holders = new HashSet<string>
        {
            "Stuff", "Ground", "Trees", "Tress", "Objects", "Decals", "Ground ADD", "Locations", "Water", "CharactersFreeRoaming"
        };

        internal sealed class Store
        {
            public Inventory Inventory;
            public int Tier;
        }

        /// <summary>Where one man can sit. It goes with its furniture.</summary>
        internal sealed class Seat
        {
            public Transform Piece;
            public Vector3 BuiltAt;
            public Vector3 At;
            public Vector3 View;
            public bool Taken;

            public bool InPlace
            {
                get { return Piece != null && RaidWorldUtil.FlatDistance(Piece.position, BuiltAt) < 12f; }
            }
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly CompoundConfig _plan;
        private readonly GameObject _root;
        private readonly List<GameObject> _lights = new List<GameObject>();
        private readonly List<GameObject> _openings = new List<GameObject>();
        private float _lightTimer;
        private int _failed;

        /// <summary>Of the running raid, or null.</summary>
        internal static FactionCompound Current { get; private set; }

        internal Vector3 Center { get; private set; }
        internal CompoundConfig Plan { get { return _plan; } }
        internal SectorRect Area { get; private set; }
        internal List<Store> Stores { get; } = new List<Store>();
        /// <summary>Of everything that moves when somebody runs into it.</summary>
        internal List<Collider> Loose { get; } = new List<Collider>();
        internal List<Seat> Seats { get; } = new List<Seat>();
        /// <summary>Null if there is none.</summary>
        internal ArmoryDoor Armory { get; private set; }
        internal List<Vector3> Fires { get; } = new List<Vector3>();

        private FactionCompound(CompoundConfig plan, Vector3 center, IDiagnosticsService diagnostics)
        {
            _plan = plan;
            _diagnostics = diagnostics;
            Center = center;
            float x = (plan.HalfWidth + 1) * HideoutPlanGrid.CellSize, z = (plan.HalfDepth + 1) * HideoutPlanGrid.CellSize;
            Area = new SectorRect { MinX = center.x - x, MaxX = center.x + x, MinZ = center.z - z, MaxZ = center.z + z };
            _root = new GameObject("DWX_Compound");
        }

        internal static void Forget()
        {
            if (Current != null && Current._root != null)
                UObject.Destroy(Current._root);
            Current = null;
        }

        /// <summary>Throws if there is no room for it: a base without buildings is no base.</summary>
        internal static void Build(RaidDefinition raid, BiomeRaidSector sector, IDiagnosticsService diagnostics)
        {
            Forget();
            if (raid.Compound == null || sector == null)
                throw new InvalidOperationException("The base has no compound.");
            SectorRect chunk = PickChunk(sector);
            var compound = new FactionCompound(raid.Compound, new Vector3(chunk.CenterX, 0f, chunk.CenterZ), diagnostics);
            Current = compound;
            sector.KeepClear(compound.Area);
            HideoutPlanGrid grid = raid.Compound.ToGrid();
            List<PlanWall> walls = HideoutPlanSurface.Walls(grid);
            int cleared = compound.Clear();
            string finds = compound.ClearFinds();
            compound.Guard("floor", () => compound.LayFloors(grid));
            compound.Guard("walls", () => compound.RaiseWalls(grid, walls));
            compound.Guard("shade", () => compound.Own(HideoutStructureView.CastShade(grid, walls)));
            int armory = raid.Compound.ArmoryDoor();
            for (int i = 0; i < grid.Openings.Count; i++)
            {
                HideoutPlanOpening opening = grid.Openings[i];
                bool locks = i == armory;
                compound.Guard("opening", () =>
                {
                    GameObject hung = HideoutStructureView.Hang(opening, compound._root.transform, compound.Center, locks ? Resources.Load<GameObject>(ArmoryDoor.PrefabPath) : null);
                    compound._openings.Add(hung);
                    if (locks)
                        compound.Armory = ArmoryDoor.Fit(hung);
                });
            }

            for (int i = 0; i < raid.Compound.Props.Count; i++)
            {
                CompoundProp prop = raid.Compound.Props[i];
                int order = i;
                compound.Guard(prop.Prefab, () => compound.Place(prop, order));
            }

            WarState war = PluginServices.Coordinator?.CurrentProfile?.War;
            List<CompoundPiece> pieces = BasePolicy.PiecesOf(raid.Compound, war, raid.HomeFactionId);
            foreach (CompoundPiece piece in pieces)
                compound.Guard(piece.TypeId + piece.Prefab, () => compound.Furnish(piece));
            foreach (CompoundFire fire in raid.Compound.Fires)
                compound.Fires.Add(compound.At(fire.X, fire.Z));
            foreach (CompoundLight light in raid.Compound.Lights)
                compound.Guard("light", () => compound.Shine(light));
            int scars = 0;
            compound.Guard("damage", () => scars = compound.Scar(BasePolicy.StateOf(PluginServices.Coordinator?.CurrentProfile?.War, raid.HomeFactionId)));
            Physics.SyncTransforms();
            int more = 0;
            if (BasePolicy.IsRich(war, raid.HomeFactionId))
                compound.Guard("goods", () => more = compound.PileGoods(grid));
            compound.Guard("paths", compound.UpdatePaths);
            diagnostics?.RecordCheck("base", "compound", compound._failed == 0 && compound.Armory != null, raid.SectorId + " at " + compound.Center + ": " + cleared + " things cleared, " + finds + ", " + grid.FloorCount
                + " floor tiles, " + walls.Count + " walls, " + compound._openings.Count + "/" + grid.Openings.Count + " doors and windows, " + pieces.Count + "/" + raid.Compound.Pieces.Count + " pieces and " + more + " more crates, "
                + raid.Compound.Props.Count + " props, " + scars + " signs of an attack, " + compound._failed + " failed");
        }

        internal Vector3 At(float x, float z)
        {
            return new Vector3(Center.x + x, Core.getYpos(PosType.character, false), Center.z + z);
        }

        /// <summary>Lights far from the player cost as much as those he sees.</summary>
        internal void Tick(float deltaTime)
        {
            _lightTimer += deltaTime;
            Vector3 player;
            if (_lightTimer < LightPollSeconds || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            _lightTimer = 0f;
            foreach (GameObject light in _lights)
            {
                if (light == null)
                    continue;
                bool near = RaidWorldUtil.FlatDistance(light.transform.position, player) < LightReach;
                if (light.activeSelf != near)
                    light.SetActive(near);
            }
        }

        // ---- the ground ----

        /// <summary>The one with the least on it, away from the native houses.</summary>
        private static SectorRect PickChunk(BiomeRaidSector sector)
        {
            var best = default(SectorRect);
            int least = int.MaxValue;
            foreach (SectorRect chunk in sector.Chunks)
            {
                int score = sector.LocationsIn(chunk) * 1000;
                foreach (Ground ground in Resources.FindObjectsOfTypeAll<Ground>())
                {
                    if (ground != null && ground.gameObject.scene.IsValid() && ground.groundType == global::GroundType.water
                        && chunk.Contains(ground.transform.position.x, ground.transform.position.z, 0f))
                        score += 10;
                }

                if (score >= least)
                    continue;
                least = score;
                best = chunk;
            }

            if (least == int.MaxValue)
                throw new InvalidOperationException("No room for the base.");
            return best;
        }

        /// <summary>
        /// Everything but the ground itself: trees, rocks, water, scattered finds. Most of it is switched off while the
        /// player is far away.
        /// </summary>
        private int Clear()
        {
            GameObject world = WorldChunkRoot();
            if (world == null)
                throw new InvalidOperationException("no world");
            var gone = new HashSet<GameObject>();
            foreach (Component part in world.GetComponentsInChildren<Renderer>(true).Cast<Component>().Concat(world.GetComponentsInChildren<Collider>(true)))
            {
                Transform top = part.transform;
                if ((!Area.Contains(top.position.x, top.position.z, ClearMargin) && !ReachesIn(part as Renderer)) || top.GetComponent<WorldChunk>() != null || top.GetComponent<global::Location>() != null)
                    continue;
                // The whole tree, not only its crown.
                while (top.parent != null && !IsHolder(top.parent))
                    top = top.parent;
                if (!IsBaseGround(top) && !Shelters(top))
                    gone.Add(top.gameObject);
            }

            foreach (GameObject thing in gone)
            {
                // At once for the paths, which are scanned in this frame.
                thing.SetActive(false);
                UObject.Destroy(thing);
            }

            return gone.Count;
        }

        /// <summary>
        /// The base is all there is on its map: whatever holds or gives something elsewhere goes too, in the woods around
        /// the map as well.
        /// </summary>
        private string ClearFinds()
        {
            GameObject world = WorldChunkRoot();
            if (world == null)
                throw new InvalidOperationException("no world");
            var gone = new HashSet<GameObject>();
            foreach (Component part in world.GetComponentsInChildren<Inventory>(true).Cast<Component>().Concat(world.GetComponentsInChildren<Item>(true)))
            {
                if (part.GetComponentInParent<Character>() == null && part.GetComponentInParent<Player>() == null)
                    gone.Add(part.gameObject);
            }

            string kinds = string.Join(" ", gone.GroupBy(g => g.name.Replace("(Clone)", string.Empty)).OrderByDescending(g => g.Count()).Take(12).Select(g => g.Key + "x" + g.Count()).ToArray());
            foreach (GameObject thing in gone)
            {
                thing.SetActive(false);
                UObject.Destroy(thing);
            }

            return gone.Count + " finds cleared (" + kinds + ")";
        }

        /// <summary>A fallen tree lies far from its middle. The big pieces of ground do not count.</summary>
        private bool ReachesIn(Renderer picture)
        {
            if (picture == null)
                return false;
            Bounds seen = picture.bounds;
            return seen.size.x < ReachLimit && seen.size.z < ReachLimit && seen.max.x > Area.MinX - ReachMargin && seen.min.x < Area.MaxX + ReachMargin
                && seen.max.z > Area.MinZ - ReachMargin && seen.min.z < Area.MaxZ + ReachMargin;
        }

        private static GameObject WorldChunkRoot()
        {
            WorldChunk chunk = Resources.FindObjectsOfTypeAll<WorldChunk>().FirstOrDefault(one => one.gameObject.scene.IsValid());
            return chunk != null ? chunk.transform.root.gameObject : null;
        }

        /// <summary>A part of the map that holds many things, and not a thing itself.</summary>
        private static bool IsHolder(Transform one)
        {
            return one.parent == null || one.GetComponent<WorldChunk>() != null || one.GetComponent<global::Location>() != null || one.parent.parent == null
                || Holders.Contains(one.name) || one.name.EndsWith("_GROUP", StringComparison.Ordinal);
        }

        private static bool IsBaseGround(Transform part)
        {
            return part.parent != null && part.parent.name == "Ground" && part.parent.parent != null && part.parent.parent.name == "Stuff";
        }

        private static bool Shelters(Transform part)
        {
            // A raven on a corpse goes with its tree.
            return part.GetComponentsInChildren<Character>(true).Any(one => one.faction != global::Faction.animalPassive) || part.GetComponentsInChildren<Player>(true).Length > 0;
        }

        // ---- the buildings ----

        private void LayFloors(HideoutPlanGrid grid)
        {
            foreach (IGrouping<int, int[]> style in grid.Cells().GroupBy(c => c[2]))
                Own(HideoutStructureView.CreateFloor("CompoundFloor_" + style.Key, style.Key, style.ToList(), HideoutStructureView.ColorOf(style.Key), FloorY));
            Ground native = Resources.Load<GameObject>("Prefabs/Tiles/InsideTileWood")?.GetComponent<Ground>();
            foreach (HideoutPlanRun run in grid.ToPlan().Floor)
            {
                var go = new GameObject("DWX_Ground") { layer = GroundLayer };
                go.SetActive(false);
                go.transform.position = new Vector3(HideoutPlanGrid.ToWorld(run.Start) + run.Length * HideoutPlanGrid.CellSize / 2f, GroundColliderY,
                    HideoutPlanGrid.ToWorld(run.Line) + HideoutPlanGrid.CellSize / 2f);
                go.AddComponent<BoxCollider>().size = new Vector3(run.Length * HideoutPlanGrid.CellSize, 10f, HideoutPlanGrid.CellSize);
                Ground ground = go.AddComponent<Ground>();
                if (native != null)
                    ground.groundType = native.groundType;
                ground.isInside = true;
                Own(go);
                go.SetActive(true);
            }
        }

        private void RaiseWalls(HideoutPlanGrid grid, List<PlanWall> walls)
        {
            foreach (PlanWall wall in walls)
            {
                PlanBox body = wall.Body;
                var go = new GameObject(HideoutStructureView.WallName) { layer = WallLayer };
                go.transform.position = new Vector3((body.X0 + body.X1) / 2f, wall.Inner ? InnerWallY : OuterWallY, (body.Z0 + body.Z1) / 2f);
                go.AddComponent<BoxCollider>().size = new Vector3(body.X1 - body.X0, WallHeight, body.Z1 - body.Z0);
                Own(go);
            }

            Own(HideoutStructureView.CreateInk("CompoundWallsOuter", walls.Where(w => !w.Inner).Select(w => w.Art), OuterWallY));
            Own(HideoutStructureView.CreateInk("CompoundWallsInner", walls.Where(w => w.Inner).Select(w => w.Art), InnerWallY));
        }

        /// <summary>Made around the origin, and moved with everything on it.</summary>
        private GameObject Own(GameObject go)
        {
            go.transform.position += Center;
            go.transform.SetParent(_root.transform, true);
            return go;
        }

        // ---- what stands around ----

        private void Place(CompoundProp prop, int order)
        {
            GameObject prefab = Load(prop.Prefab);
            if (prop.Tree)
            {
                Plant(prefab, prop);
                return;
            }

            float y = prop.Ground ? DirtY + order * 0.02f : Core.getYPos(Vector3.zero, PosType.objects, false).y + order * 0.01f - (prop.Solid.Count == 0 && !prop.Fence ? 3f : 0f);
            GameObject go;
            if (prop.Fence)
            {
                go = Revive(prefab, null);
            }
            else
            {
                go = HideoutProjectionService.CreateGhost(prefab, "Prop");
                foreach (Collider collider in go.GetComponentsInChildren<Collider>(true))
                    UObject.DestroyImmediate(collider);
            }

            go.transform.localScale *= prop.Scale;
            PutCentered(go, prefab.transform.rotation, Center.x + prop.X, Center.z + prop.Z, prop.Yaw, y);
            if (prop.Tint.Count >= 3)
            {
                foreach (tk2dBaseSprite sprite in go.GetComponentsInChildren<tk2dBaseSprite>(true))
                    sprite.color *= new Color(prop.Tint[0], prop.Tint[1], prop.Tint[2], 1f);
            }

            if (prop.Ground)
                Lower(go);
            go.transform.SetParent(_root.transform, true);
            if (prop.Solid.Count < 2)
                return;
            var solid = new GameObject("DWX_Solid") { layer = SolidLayer };
            solid.transform.position = new Vector3(Center.x + prop.X, 0f, Center.z + prop.Z);
            solid.transform.rotation = Quaternion.Euler(0f, prop.Yaw, 0f);
            solid.AddComponent<BoxCollider>().size = new Vector3(prop.Solid[0], 200f, prop.Solid[1]);
            solid.transform.SetParent(_root.transform, true);
        }

        /// <summary>Some pictures of the ground are drawn after everything else, houses and people included.</summary>
        internal static void Lower(GameObject go)
        {
            foreach (Renderer picture in go.GetComponentsInChildren<Renderer>(true))
            {
                if (picture.sharedMaterial != null && picture.sharedMaterial.renderQueue > UsualQueue)
                    picture.material.renderQueue = UsualQueue;
            }
        }

        /// <summary>Stands on its trunk, and its crown moves with the view from the place where it woke up.</summary>
        private void Plant(GameObject prefab, CompoundProp prop)
        {
            GameObject tree = Revive(prefab, copy =>
            {
                copy.transform.position = new Vector3(Center.x + prop.X, prefab.transform.position.y, Center.z + prop.Z);
                copy.transform.rotation = Quaternion.Euler(0f, prop.Yaw, 0f) * prefab.transform.rotation;
                copy.transform.localScale *= prop.Scale;
            });
            tree.transform.SetParent(_root.transform, true);
        }

        /// <summary>By the middle of what is seen: the pivots of the game's art are anywhere.</summary>
        internal static void PutCentered(GameObject go, Quaternion lying, float x, float z, float yaw, float y)
        {
            go.transform.position = Vector3.zero;
            go.transform.rotation = lying;
            Vector3 middle = Vector3.zero;
            var pictures = go.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.GetComponent<tk2dBaseSprite>() != null).ToList();
            if (pictures.Count > 0)
            {
                Bounds all = pictures[0].bounds;
                foreach (Renderer picture in pictures)
                    all.Encapsulate(picture.bounds);
                middle = all.center;
            }

            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            Vector3 offset = turn * new Vector3(middle.x, 0f, middle.z);
            go.transform.rotation = turn * lying;
            go.transform.position = new Vector3(x - offset.x, y, z - offset.z);
        }

        private static GameObject Load(string prefab)
        {
            var loaded = Resources.Load<GameObject>("Prefabs/" + prefab);
            if (loaded == null)
                throw new InvalidOperationException("missing prefab " + prefab);
            return loaded;
        }

        /// <summary>A working copy that is not saved. Whatever must not wake up is taken off before.</summary>
        private static GameObject Revive(GameObject prefab, Action<GameObject> prepare)
        {
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            GameObject go = null;
            try
            {
                go = UObject.Instantiate(prefab, Vector3.zero, prefab.transform.rotation, nursery.transform);
                prepare?.Invoke(go);
                foreach (global::SaveableObject saveable in go.GetComponentsInChildren<global::SaveableObject>(true))
                    saveable.dontSave = true;
                go.transform.SetParent(null, true);
                go.SetActive(true);
                return go;
            }
            catch
            {
                if (go != null)
                    UObject.DestroyImmediate(go);
                throw;
            }
            finally
            {
                UObject.Destroy(nursery);
            }
        }

        // ---- furniture ----

        private void Furnish(CompoundPiece piece)
        {
            FurnitureDefinition definition = piece.TypeId.Length > 0 ? PluginServices.Catalog?.Furniture?.Find(piece.TypeId)
                : new FurnitureDefinition { TypeId = "base", Kind = FurnitureDefinition.KindDecor, Prefab = piece.Prefab, Width = (int)piece.Width, Depth = (int)piece.Depth };
            if (definition == null)
                throw new InvalidOperationException("unknown furniture " + piece.TypeId);
            GameObject prefab = Load(definition.Prefab);
            bool stores = HideoutBuildPolicy.StoresItems(definition);
            bool barricade = HideoutBuildPolicy.IsBarricade(definition);
            var spot = new Vector2(Center.x + piece.X, Center.z + piece.Z);
            GameObject go = Revive(prefab, copy =>
            {
                copy.transform.localScale = FurnitureDisplay.Stretch(definition, copy.transform.localScale);
                foreach (global::InventoryRandom random in copy.GetComponentsInChildren<global::InventoryRandom>(true))
                    UObject.DestroyImmediate(random);
                if (!stores)
                {
                    foreach (Inventory inventory in copy.GetComponentsInChildren<Inventory>(true))
                        UObject.DestroyImmediate(inventory);
                    foreach (global::Examinable text in copy.GetComponentsInChildren<global::Examinable>(true))
                        UObject.DestroyImmediate(text);
                }

                foreach (Rigidbody body in copy.GetComponentsInChildren<Rigidbody>(true))
                    UObject.DestroyImmediate(body);
                foreach (Behaviour station in copy.GetComponentsInChildren<Behaviour>(true))
                {
                    if (station is global::Workbench || station is global::Generator || station is global::Saw || station is global::ExperienceMachine)
                        UObject.DestroyImmediate(station);
                }

                if (barricade || definition.Outdoors)
                    copy.layer = LayerMask.NameToLayer("Furniture");
                if (copy.GetComponent<Item>() == null)
                    HideoutFurnitureService.AddItem(copy, "dwx_" + definition.TypeId);
            });
            go.name = "DWX_Base_" + definition.TypeId;
            Item item = go.GetComponent<Item>();
            item.init();
            Quaternion lying = HideoutFurnitureService.BaseRotation(prefab, definition);
            go.transform.rotation = Quaternion.Euler(0f, piece.Yaw, 0f) * lying;
            go.transform.position = Core.getYPos(new Vector3(spot.x, 0f, spot.y), PosType.objects, false);
            HideoutFurnitureService.FitBody(go, definition, lying, spot);
            FurnitureDisplay.Attach(go, definition, spot, piece.Yaw, stores ? go.GetComponent<Inventory>() : null, false,
                new HideoutBuiltFurnitureRecord { TypeId = definition.TypeId, WorldX = spot.x, WorldZ = spot.y, RotationY = piece.Yaw, CropTypeId = "exp_mushroom", CropAge = 99 });
            go.transform.SetParent(_root.transform, true);
            if (!stores)
                item.destructible = barricade;
            if (stores && go.GetComponent<Inventory>() != null)
                Stores.Add(new Store { Inventory = go.GetComponent<Inventory>(), Tier = piece.Tier });
            foreach (float[] seat in definition.Seats)
            {
                Vector3 at = new Vector3(spot.x, 0f, spot.y) + Quaternion.Euler(0f, piece.Yaw, 0f) * new Vector3(seat[0], 0f, seat[1]);
                Seats.Add(new Seat { Piece = go.transform, BuiltAt = go.transform.position, At = at,
                    View = definition.Faces.HasValue ? Quaternion.Euler(0f, piece.Yaw + definition.Faces.Value, 0f) * Vector3.forward : ToTable(at) });
            }

            if (HideoutBuildPolicy.IsDraggable(definition) && !barricade)
            {
                Loosen(item);
                Loose.AddRange(go.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger));
            }
            else
                item.draggable = false;
        }

        private const int MoreGoods = 8;
        private const int MoreFilled = 2;
        private const float ClearOfPost = 95f;
        private const float ClearOfDoor = 150f;

        /// <summary>More crates next to those that are there already, where nobody stands or walks through a door.</summary>
        private int PileGoods(HideoutPlanGrid grid)
        {
            var doors = new List<Vector3>();
            foreach (HideoutPlanOpening opening in grid.Openings.Where(o => o.Kind != HideoutPlanOpening.KindWindow))
            {
                float x, z;
                HideoutPlanGeometry.Pivot(opening, out x, out z, out _);
                doors.Add(At(x, z));
            }

            List<Vector3> posts = _plan.Posts.Select(p => At(p.X, p.Z)).ToList();
            var random = new System.Random(_plan.Pieces.Count);
            int placed = 0;
            // Where there are few, the new ones get neighbours too.
            List<CompoundPiece> stacks = _plan.Pieces.Where(BasePolicy.IsGoods).OrderBy(_ => random.Next()).ToList();
            for (int i = 0; i < stacks.Count && placed < MoreGoods; i++)
            {
                CompoundPiece piece = stacks[i];
                FurnitureDefinition definition = PluginServices.Catalog?.Furniture?.Find(piece.TypeId);
                if (definition == null)
                    continue;
                bool turned = Mathf.RoundToInt(piece.Yaw / 90f) % 2 != 0;
                float width = turned ? definition.Depth : definition.Width, depth = turned ? definition.Width : definition.Depth;
                foreach (Vector2 side in new[] { Vector2.right, Vector2.left, Vector2.up, Vector2.down }.OrderBy(_ => random.Next()).ToList())
                {
                    float x = piece.X + side.x * (width + 10f) + random.Next(-6, 7) * Mathf.Abs(side.y), z = piece.Z + side.y * (depth + 10f) + random.Next(-6, 7) * Mathf.Abs(side.x);
                    Vector3 at = At(x, z);
                    if (posts.Exists(p => RaidWorldUtil.FlatDistance(p, at) < ClearOfPost) || doors.Exists(d => RaidWorldUtil.FlatDistance(d, at) < ClearOfDoor)
                        || Seats.Exists(s => RaidWorldUtil.FlatDistance(s.At, at) < ClearOfPost) || !IsFree(at, new Vector3(width * 0.5f, 60f, depth * 0.5f)))
                        continue;
                    var added = new CompoundPiece { TypeId = piece.TypeId, X = x, Z = z, Yaw = piece.Yaw + random.Next(-4, 5), Tier = placed < MoreFilled ? 1 : 0 };
                    Furnish(added);
                    stacks.Add(added);
                    Physics.SyncTransforms();
                    placed++;
                    break;
                }
            }

            return placed;
        }

        private static bool IsFree(Vector3 at, Vector3 half)
        {
            return Physics.OverlapBox(at, half, Quaternion.identity, ~((1 << 1) | (1 << 4)), QueryTriggerInteraction.Ignore).Length == 0;
        }

        /// <summary>A stool has no front, so whoever sits there turns to the closest table. Zero without one.</summary>
        private Vector3 ToTable(Vector3 seat)
        {
            CompoundPiece table = _plan.Pieces.Where(p => p.TypeId.StartsWith("decor_table", StringComparison.Ordinal) || p.TypeId == "decor_desk")
                .OrderBy(p => RaidWorldUtil.FlatDistance(At(p.X, p.Z), seat)).FirstOrDefault();
            Vector3 way = table == null ? Vector3.zero : At(table.X, table.Z) - seat;
            way.y = 0f;
            return way.magnitude < TableReach ? way : Vector3.zero;
        }

        /// <summary>Can be dragged, and moves when somebody runs into it.</summary>
        private static void Loosen(Item item)
        {
            foreach (MeshCollider mesh in item.GetComponentsInChildren<MeshCollider>(true))
            {
                if (!mesh.isTrigger)
                    mesh.convex = true;
            }

            Rigidbody body = item.gameObject.AddComponent<Rigidbody>();
            item.rigidBodyPresetType = global::RigidBodyPresetType.none;
            Vector3 size = item.GetComponent<Collider>() != null ? item.GetComponent<Collider>().bounds.size : new Vector3(80f, 0f, 80f);
            body.useGravity = false;
            body.constraints = (RigidbodyConstraints)FlatConstraints;
            body.mass = HideoutFurnitureService.WeightOf(size);
            body.drag = 12f;
            body.angularDrag = 18f;
            HideoutFurnitureService.EnsureSounds(item);
            item.draggable = true;
        }

        // ---- what an attack left ----

        private int Scar(WarBase state)
        {
            List<int> doors;
            List<BaseScar> scars = BasePolicy.Scars(_plan, state, out doors);
            foreach (int index in doors)
            {
                Door door = index < _openings.Count && _openings[index] != null ? _openings[index].GetComponent<Door>() : null;
                if (door != null)
                    door.destroyDoor(true);
            }

            HideoutPlanGrid grid = _plan.ToGrid();
            var pictures = new List<GameObject>();
            for (int i = 0; i < scars.Count; i++)
            {
                BaseScar scar = scars[i];
                MessKind kind = PluginServices.Catalog?.Mess?.Find(scar.Kind);
                List<MessLook> looks = scar.Kind == HideoutMessPolicy.Blood ? BloodOutside : kind?.Looks;
                if (looks == null || looks.Count == 0)
                    continue;
                MessLook look = looks[scar.Look % looks.Count];
                bool inside = grid.HasFloor(Mathf.FloorToInt(scar.X / HideoutPlanGrid.CellSize), Mathf.FloorToInt(scar.Z / HideoutPlanGrid.CellSize));
                GameObject picture = (PluginServices.HideoutProjection as HideoutProjectionService)?.SpawnPicture(pictures, look.Prefab, "Scar_" + i,
                    new Vector2(Center.x + scar.X, Center.z + scar.Z), (inside ? ScarY : ScarOutsideY) + i * 0.1f, scar.Yaw, look.Size);
                if (picture == null)
                    continue;
                Lower(picture);
                picture.transform.SetParent(_root.transform, true);
            }

            return doors.Count + pictures.Count;
        }

        // ---- light ----

        private void Shine(CompoundLight light)
        {
            var host = new GameObject("DWX_Light");
            host.transform.position = Core.getYPos(new Vector3(Center.x + light.X, 0f, Center.z + light.Z), PosType.objects, false);
            host.transform.SetParent(_root.transform, true);
            Color color = light.Color.Count >= 3 ? new Color(light.Color[0], light.Color[1], light.Color[2]) : Color.white;
            SignalBeacon.Attach(host, color, light.Range, light.Intensity, light.Pulse > 0f ? 1.3f : 0f, light.Pulse);
            _lights.Add(host);
        }

        // ---- paths ----

        private void UpdatePaths()
        {
            AstarPath astar = AstarPath.active;
            if (astar == null)
                throw new InvalidOperationException("no path grid");
            var bounds = new Bounds(new Vector3(Area.CenterX, 0f, Area.CenterZ),
                new Vector3(Area.MaxX - Area.MinX + ClearMargin * 2f, 200f, Area.MaxZ - Area.MinZ + ClearMargin * 2f));
            var grid = astar.astarData != null ? astar.astarData.gridGraph : null;
            foreach (Pathfinding.GraphNode node in grid?.GetNodesInArea(new Bounds(bounds.center, new Vector3(bounds.size.x, 4000f, bounds.size.z))) ?? new List<Pathfinding.GraphNode>())
                node.Tag = 0;
            astar.UpdateGraphs(bounds);
            foreach (GameObject opening in _openings)
                HideoutStructureView.TagOpening(opening);
            astar.FlushGraphUpdates();
        }

        private void Guard(string what, Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                _failed++;
                _diagnostics?.LogError("Compound: " + what + " failed: " + ex);
            }
        }
    }
}
