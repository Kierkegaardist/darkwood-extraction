using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// The native furniture of the hideout: which pieces store items for the campaign, which can be dragged, and where
    /// the campaign left them.
    /// </summary>
    public sealed class HideoutFurnitureService
    {
        private const string LogTag = "[Furniture] ";
        // Item.startDragging looks for the piece on exactly these layers.
        private const int DragMask = 8470529;
        // Position Y and tilt stay fixed, as in the native presets.
        private const RigidbodyConstraints FlatConstraints = (RigidbodyConstraints)52;
        private const float PlayerClearance = 22f;
        private const float StationClearance = 20f;

        private static readonly string[] FurnitureWords =
        {
            "table", "chair", "stool", "shelf", "cupboard", "wardrobe", "drawer", "dresser", "cabinet", "container", "crate",
            "chest", "trunk", "desk", "bookcase", "bed", "couch", "sofa", "bench", "barrel", "box", "lamp"
        };

        private static readonly string[] NotFurnitureWords =
        {
            "junk", "dead", "corpse", "body", "woodlog", "wood_log", "grave", "mushroom", "package", "wall"
        };

        // Stations of the extraction hub, or what it turns into one after this service has run.
        private static readonly string[] StationPrefixes = { "radio", "dwx_" };

        private struct Origin
        {
            public Vector3 Position;
            public Quaternion Rotation;
        }

        private sealed class Piece
        {
            public Item Item;
            public string Id;
            public Origin Origin;
            public bool Draggable;
            /// <summary>The workbench, the generator or the saw. Build mode knows their size.</summary>
            public bool Machine;

            public bool Movable
            {
                get { return Draggable || Machine; }
            }

            public Quaternion BaseRotation;
            /// <summary>The body was added or set free here.</summary>
            public bool OwnsBody;
            /// <summary>Whoever runs into it pushes it. Barricades only move by hand, or attackers would not have to break them.</summary>
            public bool Pushable;
            public Vector3 SeenAt;
            public Quaternion SeenTurn;
            /// <summary>It was moved without a drag, and not saved yet.</summary>
            public bool Shoved;
            public float ShovedAt;
            public Bounds LastBounds;
            /// <summary>The definition its body was made from. For built pieces.</summary>
            public FurnitureDefinition Body;
            /// <summary>For the station of an upgrade: the level it looks like.</summary>
            public int Level;
            /// <summary>Set for furniture the player has built, which this service has spawned.</summary>
            public HideoutBuiltFurnitureRecord Built;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Piece> _pieces = new List<Piece>();
        // By object, across Cleanup: the original spot can only be read before the first move.
        private readonly Dictionary<Item, Origin> _origins = new Dictionary<Item, Origin>();
        private readonly HashSet<Item> _ownBodies = new HashSet<Item>();
        private Rect _yard;
        private Item _bench;
        private float _floorY;
        private bool _savesPositions;
        private bool _moved;
        private float _nextPushCheck;
        private const float PushCheckSeconds = 0.2f;
        private const float PushSettleSeconds = 0.8f;
        private const float PushedDistance = 3f;
        private const float PushedAngle = 3f;
        private const float FarFromPiece = 260f;
        // The player weighs 2, a native stool 4 and a native wardrobe 5.
        private const float AreaPerWeight = 1800f;
        private const float LightestPiece = 1.5f;
        private const float HeaviestPiece = 4f;
        private const float DragCheckSeconds = 0.5f;
        /// <summary>Layers of walls, and of furniture that hides what is behind it.</summary>
        private const int BetweenMask = 32769;
        private const float SmallPiece = 3000f;

        public HideoutFurnitureService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
            Barricades = new HideoutBarricades(diagnostics) { Pushed = PushedBodies };
        }

        internal HideoutBarricades Barricades { get; }

        internal HideoutLamps Lamps { get; } = new HideoutLamps();

        /// <summary>Health of the built barricades by furniture id, or null if this hideout does not show them.</summary>
        internal Dictionary<string, int> SnapshotBarricades()
        {
            return CanBuild ? Barricades.Snapshot() : null;
        }

        /// <summary>A drag has ended whose result is not saved yet.</summary>
        internal bool IsDirty
        {
            get { return _moved || _savesPositions && !HideoutRules.IsSiegeLocked() && Lamps.HasChanges; }
        }

        /// <summary>Building needs world positions that mean the same on the next visit.</summary>
        internal bool CanBuild { get; private set; }

        /// <param name="yard">X and Z of the hideout grounds.</param>
        internal void InitializeForHideout(Transform location, Workbench workbench, Rect yard, bool isStandalone, CampaignProfile profile)
        {
            Cleanup();
            _yard = yard;
            // Elsewhere the world is generated, so a world position means nothing on the next visit.
            _savesPositions = isStandalone;
            _bench = workbench != null ? workbench.GetComponent<Item>() ?? workbench.GetComponentInParent<Item>() : null;
            CanBuild = isStandalone && workbench != null && HideoutProjectionService.IsKnownLayout(NativeSpot(workbench));
            _floorY = workbench != null ? workbench.transform.position.y : 0f;
            foreach (var gone in _origins.Keys.Where(i => i == null).ToList())
                _origins.Remove(gone);
            _ownBodies.RemoveWhere(i => i == null);

            var storages = new List<Piece>();
            foreach (var item in UObject.FindObjectsOfType<Item>())
            {
                if (item == null || !IsCandidate(item, workbench))
                    continue;
                var stores = CanStore(item);
                var drags = CanDrag(item, stores);
                if (!stores && !drags)
                    continue;
                if (!_origins.TryGetValue(item, out var origin))
                    _origins[item] = origin = new Origin { Position = item.transform.position, Rotation = item.transform.rotation };
                var piece = new Piece { Item = item, Origin = origin, Draggable = drags };
                _pieces.Add(piece);
                if (stores)
                    storages.Add(piece);
            }

            AssignIds(location, profile);
            Guard("native seats", () => BindNativeSeats());
            if (CanBuild)
            {
                AddMachines();
                foreach (var record in BuiltIn(profile))
                {
                    Guard("placing " + record.FurnitureId, () =>
                    {
                        var piece = SpawnBuilt(record);
                        if (piece != null && HideoutBuildPolicy.StoresItems(DefinitionOf(piece)))
                            storages.Add(piece);
                    });
                }
            }
            Guard("lamps", () => BindLamps(profile));
            foreach (var piece in _pieces.Where(p => p.Draggable))
                Guard("preparing " + piece.Id, () => PrepareBody(piece));
            BindStorages(storages);
            Physics.SyncTransforms();
            // The ground below what came with the house was closed when the scene was loaded.
            var scanned = _pieces.Where(p => p.OwnsBody).Select(p => BoundsOf(p.Item)).ToList();
            Guard("restoring positions", () => RestorePositions(profile));
            foreach (var piece in _pieces)
            {
                piece.LastBounds = BoundsOf(piece.Item);
                Settle(piece);
                if (piece.OwnsBody || piece.Built != null)
                    scanned.Add(piece.LastBounds);
            }
            Guard("updating paths", () => Barricades.Rescan(astar =>
            {
                foreach (var area in scanned)
                {
                    area.Expand(20f);
                    astar.UpdateGraphs(area);
                }
            }));

            _diagnostics?.LogInfo(LogTag + "Storage: " + Names(storages) + ". Draggable: " + Names(_pieces.Where(p => p.Draggable)));
            _diagnostics?.RecordCheck("Hideout", "FurnitureBound", true, storages.Count + " storage, " + _pieces.Count(p => p.Draggable) + " draggable");
        }

        private const string GeneratorId = "fixture/generator";
        private const string SawId = "fixture/saw";
        private const string BenchId = "fixture/workbench";
        private const float GeneratorShift = 14f;
        // Their bodies are smaller than what is seen of them.
        private static readonly Vector2 GeneratorSize = new Vector2(128f, 112f);
        private static readonly Vector2 SawSize = new Vector2(176f, 88f);
        private static readonly Vector2 BenchSize = new Vector2(150f, 80f);

        private void AddMachines()
        {
            foreach (var item in UObject.FindObjectsOfType<Item>().Where(i => i == _bench || IsMachine(i) && !IsBench(i) && _yard.Contains(Flat(i.transform.position))))
            {
                var id = IsBench(item) ? BenchId : item.GetComponent<Saw>() != null ? SawId : GeneratorId;
                if (_pieces.Exists(p => p.Id == id))
                    continue;
                if (item.GetComponentsInChildren<Renderer>().Any(r => r.isPartOfStaticBatch))
                {
                    _diagnostics?.LogWarning(LogTag + item.name + " cannot be moved");
                    continue;
                }
                if (!_origins.TryGetValue(item, out var origin))
                {
                    // The walls of the shed are thicker than the native ones it leans against.
                    if (id == GeneratorId)
                        item.transform.position += Vector3.left * GeneratorShift;
                    _origins[item] = origin = new Origin { Position = item.transform.position, Rotation = item.transform.rotation };
                }
                _pieces.Add(new Piece { Item = item, Id = id, Origin = origin, Machine = true, Draggable = true });
            }
        }

        internal static bool IsMachine(Item item)
        {
            return item != null && (item.GetComponent<Generator>() != null || item.GetComponent<Saw>() != null || IsBench(item));
        }

        internal static bool IsBench(Item item)
        {
            return item != null && item.GetComponentInChildren<Workbench>() != null;
        }

        /// <summary>Where the workbench stood before the player moved it. The layout is recognized by that.</summary>
        internal Vector3 NativeSpot(Workbench workbench)
        {
            var item = workbench.GetComponent<Item>() ?? workbench.GetComponentInParent<Item>();
            return item != null && _origins.TryGetValue(item, out var origin) ? origin.Position : workbench.transform.position;
        }

        /// <summary>Pictures that were laid out around the workbench at its first spot go where it is now, and follow it.</summary>
        internal void HangOnWorkbench(List<GameObject> props)
        {
            var piece = _pieces.Find(p => p.Id == BenchId);
            if (piece?.Item == null)
                return;
            var bench = piece.Item.transform;
            var turn = Quaternion.Euler(0f, YawOf(bench.rotation) - YawOf(piece.Origin.Rotation), 0f);
            foreach (var prop in props)
            {
                var from = prop.transform.position - piece.Origin.Position;
                prop.transform.position = new Vector3(bench.position.x, piece.Origin.Position.y, bench.position.z) + turn * from;
                prop.transform.rotation = turn * prop.transform.rotation;
                prop.transform.SetParent(bench, true);
            }
        }

        private void BindLamps(CampaignProfile profile)
        {
            Lamps.Begin(profile?.Hideout?.LampsOff);
            foreach (var piece in _pieces.Where(p => p.Item != null && p.Item.isLight))
                Lamps.Add(piece.Item, _savesPositions ? piece.Id : string.Empty);
            // Lamps that are neither dragged nor built, for example on a wall.
            foreach (var item in UObject.FindObjectsOfType<Item>().Where(i => i.isLight && !i.destroyed && !i.isDroppedItem && _yard.Contains(Flat(i.transform.position))))
                Lamps.Add(item, string.Empty);
            _diagnostics?.LogInfo(LogTag + "Lamps: " + Lamps.Count);
        }

        /// <param name="yard">X and Z of the hideout grounds, after they have grown or shrunk.</param>
        internal void SetYard(Rect yard)
        {
            _yard = yard;
        }

        public void Cleanup()
        {
            Guard("ending a drag", EndDrag);
            (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.UnbindFurniture();
            foreach (var piece in _pieces.Where(p => p.Built != null && p.Item != null))
                Discard(piece);
            Barricades.Clear();
            Lamps.Clear();
            _pieces.Clear();
            _moved = false;
            CanBuild = false;
        }

        // ---- built furniture -------------------------------------------------------------

        private static List<HideoutBuiltFurnitureRecord> BuiltIn(CampaignProfile profile)
        {
            return (profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>()).Where(b => b != null).ToList();
        }

        /// <summary>The record of the built piece at this spot. What stands on a rug goes before the rug.</summary>
        internal HideoutBuiltFurnitureRecord BuiltAt(Vector2 spot)
        {
            return _pieces.Where(p => p.Built != null && p.Item != null && AreaOf(p).Contains(spot))
                .OrderBy(p => AreaOf(p).width * AreaOf(p).height).FirstOrDefault()?.Built;
        }

        /// <summary>Where a built piece stands now. The middle of its body may be next to that.</summary>
        internal Vector2 SpotOf(string furnitureId)
        {
            var piece = _pieces.Find(p => string.Equals(p.Id, furnitureId, StringComparison.OrdinalIgnoreCase));
            return piece?.Item != null ? SpotOf(piece) : Vector2.zero;
        }

        private static Vector2 SpotOf(Piece piece)
        {
            var center = AreaOf(piece).center;
            var body = piece.Body;
            if (body == null)
                return center;
            var offset = HideoutBuildPolicy.Turn(body.OffsetX, body.OffsetZ, LiveYaw(piece));
            return center - new Vector2(offset[0], offset[1]);
        }

        internal float LiveYaw(string furnitureId)
        {
            var piece = _pieces.Find(p => string.Equals(p.Id, furnitureId, StringComparison.OrdinalIgnoreCase));
            return piece?.Item != null ? LiveYaw(piece) : 0f;
        }

        private static float LiveYaw(Piece piece)
        {
            var delta = Mathf.DeltaAngle(YawOf(piece.Origin.Rotation), YawOf(piece.Item.transform.rotation));
            return piece.Built != null ? Mathf.Repeat(piece.Built.RotationY + delta, 360f) : Mathf.Repeat(delta, 360f);
        }

        /// <summary>World center, yaw, and definition for a live built or tracked native piece.</summary>
        internal bool TryGetFurniturePose(string furnitureId, CampaignProfile profile, out Vector3 worldPos, out float yaw, out FurnitureDefinition definition)
        {
            worldPos = Vector3.zero;
            yaw = 0f;
            definition = null;
            if (string.IsNullOrEmpty(furnitureId))
                return false;
            var piece = _pieces.Find(p => string.Equals(p.Id, furnitureId, StringComparison.OrdinalIgnoreCase));
            var catalog = PluginServices.Catalog?.Furniture;
            if (piece == null || piece.Item == null || catalog == null)
                return false;
            if (piece.Built != null)
            {
                definition = catalog.Find(piece.Built.TypeId);
                if (definition == null)
                    return false;
                var area = AreaOf(piece);
                worldPos = new Vector3(area.center.x, piece.Item.transform.position.y, area.center.y);
                yaw = LiveYaw(piece);
                return true;
            }
            var native = catalog.Native?.Find(n => n != null && string.Equals(n.Id, piece.Id, StringComparison.OrdinalIgnoreCase));
            if (native == null)
                return false;
            definition = catalog.Find(native.TypeId);
            if (definition == null)
                return false;
            worldPos = piece.Item.transform.position;
            yaw = LiveYaw(piece);
            return true;
        }

        private void BindNativeSeats()
        {
            var catalog = PluginServices.Catalog?.Furniture;
            if (catalog?.Native == null)
                return;
            foreach (var piece in _pieces.Where(p => p.Built == null && p.Item != null))
            {
                var native = catalog.Native.Find(n => n != null && string.Equals(n.Id, piece.Id, StringComparison.OrdinalIgnoreCase));
                var definition = native != null ? catalog.Find(native.TypeId) : null;
                if (definition?.Seats != null && definition.Seats.Count > 0)
                    ExtractionInteractable.EnsureSelectableProxy(piece.Item.gameObject, Domain.Raids.InteractionKind.Seat, piece.Id, string.Empty, definition.DisplayName, 50f);
            }
        }

        internal Rect AreaOf(string furnitureId)
        {
            var piece = _pieces.Find(p => string.Equals(p.Id, furnitureId, StringComparison.OrdinalIgnoreCase));
            return piece?.Item != null ? AreaOf(piece) : new Rect();
        }

        private static Rect AreaOf(Piece piece)
        {
            var body = piece.Item.GetComponent<Collider>();
            if (body != null && body.enabled)
                return Rect.MinMaxRect(body.bounds.min.x, body.bounds.min.z, body.bounds.max.x, body.bounds.max.z);
            // Rugs and wrecks have no body.
            var definition = DefinitionOf(piece);
            var turn = Quaternion.Euler(0f, piece.Built.RotationY, 0f);
            Vector3 a = turn * new Vector3(definition?.Width ?? 40f, 0f, definition?.Depth ?? 40f), b = turn * new Vector3(definition?.Width ?? 40f, 0f, -(definition?.Depth ?? 40f));
            var size = new Vector2(Mathf.Max(Mathf.Abs(a.x), Mathf.Abs(b.x)), Mathf.Max(Mathf.Abs(a.z), Mathf.Abs(b.z)));
            return new Rect(piece.Built.WorldX - size.x / 2f, piece.Built.WorldZ - size.y / 2f, size.x, size.y);
        }

        // ---- native furniture in build mode ----------------------------------------------

        /// <summary>A piece that came with the house and can be moved, or null.</summary>
        internal Item NativeAt(Vector2 spot)
        {
            return CanBuild ? _pieces.Find(p => p.Built == null && CanMoveNative(p)
                && Contains(BoundsOf(p.Item), spot))?.Item : null;
        }

        /// <summary>Everything that build mode can move and that has its middle in the box.</summary>
        internal List<string> Inside(Rect box)
        {
            return CanBuild ? _pieces.Where(p => p.Item != null && (p.Built != null || CanMoveNative(p)) && box.Contains(PickArea(p).center)).Select(p => p.Id).ToList() : new List<string>();
        }

        /// <summary>The furniture that came with the house, or null for built pieces and unknown ids.</summary>
        internal Item NativeOf(string id)
        {
            return _pieces.Find(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) && p.Built == null && CanMoveNative(p))?.Item;
        }

        internal Rect PickArea(string id)
        {
            var piece = _pieces.Find(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
            return piece?.Item != null ? PickArea(piece) : new Rect();
        }

        private static Rect PickArea(Piece piece)
        {
            return piece.Built != null ? AreaOf(piece) : AreaOf(piece.Item);
        }

        private static bool CanMoveNative(Piece piece)
        {
            if (piece.Machine)
                return piece.Item != null;
            if (!piece.Draggable || piece.Item == null || piece.Item.destroyed)
                return false;
            var marker = ExtractionInteractable.Resolve(piece.Item);
            return marker == null || marker.Kind == Domain.Raids.InteractionKind.Seat;
        }

        private static bool Contains(Bounds area, Vector2 spot)
        {
            return spot.x >= area.min.x && spot.x <= area.max.x && spot.y >= area.min.z && spot.y <= area.max.z;
        }

        internal string IdOf(Item item)
        {
            return Find(item)?.Id;
        }

        internal static Rect AreaOf(Item item)
        {
            var bounds = BoundsOf(item);
            return Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
        }

        internal static float HeadingOf(Item item)
        {
            return Mathf.Repeat(YawOf(item.transform.rotation), 360f);
        }

        internal static string NameOf(Item item)
        {
            if (IsMachine(item))
                return IsBench(item) ? "WORKBENCH" : item.GetComponent<Saw>() != null ? "TABLE SAW" : "GENERATOR";
            var name = DisplayName(item);
            return (name == "CONTAINER" && item.isLight ? "LAMP" : name).ToUpperInvariant();
        }

        /// <summary>Its body as if it were a piece from the catalog.</summary>
        internal static FurnitureDefinition Describe(Item item)
        {
            var turned = item.transform.rotation;
            item.transform.rotation = Quaternion.AngleAxis(-YawOf(turned), Vector3.up) * turned;
            Physics.SyncTransforms();
            var size = BoundsOf(item).size;
            if (IsMachine(item))
            {
                var seen = IsBench(item) ? BenchSize : item.GetComponent<Saw>() != null ? SawSize : GeneratorSize;
                size = new Vector3(seen.x, size.y, seen.y);
            }
            item.transform.rotation = turned;
            Physics.SyncTransforms();
            return new FurnitureDefinition { Kind = FurnitureDefinition.KindDecor, DisplayName = NameOf(item), Outdoors = IsMachine(item) && !IsBench(item), Width = Mathf.Max(8f, size.x), Depth = Mathf.Max(8f, size.z) };
        }

        /// <summary>Puts everything that can be dragged where the campaign says it is.</summary>
        internal void ShowMoved(CampaignProfile profile)
        {
            if (!CanBuild)
                return;
            foreach (var piece in _pieces.Where(p => p.Movable && p.Item != null))
            {
                var record = profile?.Hideout?.MovedFurniture?.Find(m => m != null && string.Equals(m.FurnitureId, piece.Id, StringComparison.OrdinalIgnoreCase));
                var origin = piece.Origin.Position;
                float x = record?.WorldX ?? origin.x, z = record?.WorldZ ?? origin.z, yaw = record?.RotationY ?? YawOf(piece.Origin.Rotation);
                var at = piece.Item.transform.position;
                if (!HideoutFurniturePolicy.HasMoved(x, z, yaw, at.x, at.z, YawOf(piece.Item.transform.rotation)))
                    continue;
                var before = BoundsOf(piece.Item);
                Place(piece, x, z, yaw);
                Physics.SyncTransforms();
                RefreshPaths(piece, before);
                piece.LastBounds = BoundsOf(piece.Item);
            }
        }

        /// <summary>Boxes around everything that stands on the floor, except for some pieces.</summary>
        internal List<ReservedFloor> Boxes(List<string> exceptIds)
        {
            return _pieces.Where(p => p.Item != null && !exceptIds.Contains(p.Id, StringComparer.OrdinalIgnoreCase) && DefinitionOf(p)?.Flat != true && DefinitionOf(p)?.NeedsWall != true)
                .Select(p => p.Built != null ? AreaOf(p) : AreaOf(p.Item))
                .Select(r => new ReservedFloor { X0 = r.xMin, X1 = r.xMax, Z0 = r.yMin, Z1 = r.yMax }).ToList();
        }

        /// <summary>True if the object belongs to anything the player has built.</summary>
        internal bool IsBuilt(Transform part)
        {
            return part != null && _pieces.Any(p => p.Built != null && p.Item != null && part.IsChildOf(p.Item.transform));
        }

        /// <summary>True if the object belongs to this piece of built furniture.</summary>
        internal bool IsPartOf(Transform part, string furnitureId)
        {
            var piece = _pieces.Find(p => string.Equals(p.Id, furnitureId, StringComparison.OrdinalIgnoreCase));
            return piece != null && piece.Item != null && part != null && part.IsChildOf(piece.Item.transform);
        }

        /// <summary>
        /// Brings the scene in line with what the campaign says is built. New containers show nothing until the home
        /// inventory is applied, which has to follow.
        /// </summary>
        internal void SyncBuilt(CampaignProfile profile)
        {
            if (!CanBuild)
                return;
            var bridge = PluginServices.InventoryBridge as DarkwoodInventoryBridge;
            var records = BuiltIn(profile);
            var barricadesChanged = false;
            foreach (var piece in _pieces.Where(p => p.Built != null).ToList())
            {
                barricadesChanged |= HideoutBuildPolicy.IsBarricade(DefinitionOf(piece));
                var record = records.Find(r => string.Equals(r.FurnitureId, piece.Id, StringComparison.OrdinalIgnoreCase));
                if (record == null || piece.Item == null)
                {
                    bridge?.RemoveFurniture(piece.Id);
                    _pieces.Remove(piece);
                    if (piece.Item != null)
                    {
                        var bounds = BoundsOf(piece.Item);
                        Discard(piece);
                        UpdatePaths(bounds);
                    }
                }
                else if (HideoutBuildPolicy.IsBarricade(DefinitionOf(piece)))
                {
                    if (!SameSpot(record, piece.Built) || record.Health != piece.Built.Health)
                    {
                        PutAt(piece, record);
                        ShowBarricade(piece);
                    }
                }
                else if (!SameSpot(record, piece.Built))
                {
                    var before = BoundsOf(piece.Item);
                    PutAt(piece, record);
                    Physics.SyncTransforms();
                    RefreshPaths(piece, before);
                    piece.LastBounds = BoundsOf(piece.Item);
                }
            }
            foreach (var piece in _pieces.Where(p => p.Built != null && p.Item != null && FarmPolicy.IsFarm(DefinitionOf(p))))
            {
                var record = records.Find(r => string.Equals(r.FurnitureId, piece.Id, StringComparison.OrdinalIgnoreCase));
                if (record == null || record.CropTypeId == piece.Built.CropTypeId && record.CropAge == piece.Built.CropAge)
                    continue;
                piece.Built.CropTypeId = record.CropTypeId;
                piece.Built.CropAge = record.CropAge;
                Guard("dressing " + piece.Id, () => FurnitureDisplay.ShowCrop(piece.Item.gameObject, DefinitionOf(piece), piece.Built, AreaOf(piece).center, LiveYaw(piece)));
            }
            foreach (var piece in _pieces.Where(p => p.Item != null && HideoutBuildPolicy.IsUpgrade(DefinitionOf(p)) && p.Level != FurnitureDisplay.LevelShown(DefinitionOf(p))))
            {
                piece.Level = FurnitureDisplay.LevelShown(DefinitionOf(piece));
                Guard("dressing " + piece.Id, () =>
                {
                    var spot = SpotOf(piece);
                    var before = BoundsOf(piece.Item);
                    piece.Body = HideoutBuildPolicy.AsStanding(DefinitionOf(piece), PluginServices.CampaignStore?.Current);
                    FitBody(piece.Item.gameObject, piece.Body, piece.BaseRotation, spot);
                    FurnitureDisplay.ShowLevel(piece.Item.gameObject, DefinitionOf(piece), piece.Built, spot, LiveYaw(piece));
                    Physics.SyncTransforms();
                    RefreshPaths(piece, before);
                    piece.LastBounds = BoundsOf(piece.Item);
                });
            }
            foreach (var record in records.Where(r => _pieces.All(p => !string.Equals(p.Id, r.FurnitureId, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                var piece = SpawnBuilt(record);
                if (piece == null)
                    continue;
                barricadesChanged |= HideoutBuildPolicy.IsBarricade(DefinitionOf(piece));
                if (piece.Draggable)
                    PrepareBody(piece);
                if (HideoutBuildPolicy.StoresItems(DefinitionOf(piece)))
                    bridge?.AddFurniture(PrepareStorage(piece, HideoutBuildPolicy.LabelOf(PluginServices.Catalog.Furniture, record)));
                Physics.SyncTransforms();
                piece.LastBounds = BoundsOf(piece.Item);
                RefreshPaths(piece, piece.LastBounds);
            }
            if (barricadesChanged)
                Guard("updating paths", () => Barricades.Rescan(null));
        }

        private void ShowBarricade(Piece piece)
        {
            Barricades.Show(piece.Item, DefinitionOf(piece), piece.Built, HideoutBuildPolicy.LabelOf(PluginServices.Catalog?.Furniture, piece.Built));
        }

        /// <summary>Stands in the yard and is low enough to shoot over.</summary>
        internal bool IsLow(Transform transform)
        {
            var piece = _pieces.Find(p => p.Item != null && p.Item.transform == transform);
            return piece != null && HideoutBuildPolicy.StandsOutdoors(DefinitionOf(piece));
        }

        private static bool SameSpot(HideoutBuiltFurnitureRecord a, HideoutBuiltFurnitureRecord b)
        {
            return a.WorldX.Equals(b.WorldX) && a.WorldZ.Equals(b.WorldZ) && a.RotationY.Equals(b.RotationY);
        }

        private Piece SpawnBuilt(HideoutBuiltFurnitureRecord record)
        {
            var definition = PluginServices.Catalog?.Furniture?.Find(record.TypeId);
            var prefab = definition != null ? Resources.Load<GameObject>("Prefabs/" + definition.Prefab) : null;
            if (prefab == null)
            {
                // Its items stay in the campaign untouched, as those of any container without a live copy.
                _diagnostics?.LogError(LogTag + "Cannot show " + record.FurnitureId + ": unknown type or missing prefab");
                return null;
            }

            GameObject go = null;
            // Below an inactive parent nothing wakes up before the free loot is gone.
            var nursery = new GameObject("DWX_Nursery");
            nursery.SetActive(false);
            try
            {
                go = UObject.Instantiate(prefab, new Vector3(record.WorldX, _floorY, record.WorldZ), prefab.transform.rotation, nursery.transform);
                go.name = "DWX_Built_" + record.TypeId + "_" + record.Number;
                go.transform.localScale = FurnitureDisplay.Stretch(definition, go.transform.localScale);
                var stores = HideoutBuildPolicy.StoresItems(definition);
                var barricade = HideoutBuildPolicy.IsBarricade(definition);
                foreach (var random in go.GetComponentsInChildren<InventoryRandom>(true))
                    UObject.DestroyImmediate(random);
                if (!stores)
                {
                    foreach (var inventory in go.GetComponentsInChildren<global::Inventory>(true))
                        UObject.DestroyImmediate(inventory);
                    foreach (var text in go.GetComponentsInChildren<Examinable>(true))
                        UObject.DestroyImmediate(text);
                }
                // PrepareBody adds its own.
                foreach (var body in go.GetComponentsInChildren<Rigidbody>(true))
                    UObject.DestroyImmediate(body);
                if (barricade)
                {
                    // One body instead of its many native ones, which hide what is behind them.
                    foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                        UObject.DestroyImmediate(collider);
                    foreach (var random in go.GetComponentsInChildren<SpriteRandomizer>(true))
                        UObject.DestroyImmediate(random);
                    // Characters look for what they attack on this layer. Shots and looks pass over it.
                    go.layer = LayerMask.NameToLayer("Furniture");
                    FitBody(go, definition, BaseRotation(prefab, definition), new Vector2(record.WorldX, record.WorldZ));
                }
                // Low enough to look and shoot over, and kept off sight-blocking layer 0.
                if (HideoutBuildPolicy.IsDevice(definition) || definition.Outdoors || HideoutBuildPolicy.IsUpgrade(definition)
                    || HideoutBuildPolicy.IsTraining(definition) || HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindWeapons))
                    go.layer = LayerMask.NameToLayer("Furniture");
                if (go.GetComponent<Item>() == null)
                    AddItem(go, "dwx_" + definition.TypeId);
                // The lamps on walls have none, so nobody could switch them. Item.Awake looks for it.
                if (HideoutBuildPolicy.IsLamp(definition) && go.GetComponent<Selectable>() == null)
                    ExtractionInteractable.EnsureSelectable(go);
                go.transform.SetParent(null, true);
                go.SetActive(true);
                var item = go.GetComponent<Item>();
                if (item == null || stores != (go.GetComponent<global::Inventory>() != null))
                    throw new InvalidOperationException(definition.Prefab + (stores ? " cannot store items" : " still stores items"));
                // A later Start would apply the native body preset to the body added below.
                item.init();
                if (HideoutBuildPolicy.IsLamp(definition) && definition.Shine > 0f && definition.Shine != 1f)
                {
                    foreach (var light in go.GetComponentsInChildren<Light2D>(true))
                        light.LightRadius *= definition.Shine;
                }
                var piece = new Piece { Item = item, Id = record.FurnitureId, Draggable = HideoutBuildPolicy.IsDraggable(definition) };
                piece.BaseRotation = BaseRotation(prefab, definition);
                PutAt(piece, record);
                piece.Body = HideoutBuildPolicy.AsStanding(definition, PluginServices.CampaignStore?.Current);
                FitBody(go, piece.Body, BaseRotation(prefab, definition), new Vector2(record.WorldX, record.WorldZ));
                Guard("dressing " + record.FurnitureId, () => FurnitureDisplay.Attach(go, definition, new Vector2(record.WorldX, record.WorldZ), record.RotationY,
                    stores ? go.GetComponent<global::Inventory>() : null, false, record));
                if (HideoutBuildPolicy.IsUpgrade(definition))
                {
                    piece.Level = FurnitureDisplay.LevelShown(definition);
                    MarkStation(go, definition);
                }
                if (!stores)
                {
                    item.destructible = false;
                    foreach (var saveable in go.GetComponentsInChildren<SaveableObject>(true))
                        saveable.dontSave = true;
                    if (barricade)
                    {
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Barricade, record.FurnitureId, string.Empty, definition.DisplayName, 50f);
                        ShowBarricade(piece);
                    }
                    else if (FarmPolicy.IsFarm(definition))
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Farm, record.FurnitureId, string.Empty, definition.DisplayName, 50f);
                    else if (HideoutRoomPolicy.IsStove(PluginServices.Catalog.Furniture, definition))
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Stove, record.FurnitureId, string.Empty, definition.DisplayName, 50f);
                    else if (HideoutBuildPolicy.IsBed(definition))
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Bed, record.FurnitureId, string.Empty, definition.DisplayName, 50f);
                    else if (HideoutBuildPolicy.IsTrophy(definition) && !definition.Flat)
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Trophy, definition.TypeId, string.Empty, definition.DisplayName, 50f);
                    else if (definition.Seats != null && definition.Seats.Count > 0)
                        ExtractionInteractable.EnsureSelectableProxy(go, Domain.Raids.InteractionKind.Seat, record.FurnitureId, string.Empty, definition.DisplayName, 50f);
                }
                _pieces.Add(piece);
                Lamps.Add(item, record.FurnitureId);
                return piece;
            }
            catch
            {
                if (go != null)
                {
                    go.SetActive(false);
                    UObject.Destroy(go);
                }
                throw;
            }
            finally
            {
                UObject.Destroy(nursery);
            }
        }

        /// <summary>What a click on the station of an upgrade opens. The bench for packs opens nothing.</summary>
        private static void MarkStation(GameObject go, FurnitureDefinition definition)
        {
            switch (definition.UpgradeId)
            {
                case "field_radio": Mark(Domain.Raids.InteractionKind.HideoutFieldRadio, "hideout_field_radio", RadioCallSign.Label); RadioCallSign.Attach(go); break;
                case Domain.Services.HideoutActionService.WeaponBenchId: Mark(Domain.Raids.InteractionKind.HideoutWeaponBench, "hideout_weapon_bench", "WEAPON BENCH"); break;
                case "med_station": Mark(Domain.Raids.InteractionKind.HideoutMedStation, "hideout_med_station", "MED STATION"); break;
                case HideoutVisualPolicy.EssenceStoveId: Mark(Domain.Raids.InteractionKind.HideoutOven, "hideout_oven", "ESSENCE LAB"); break;
                case "secure_case": Mark(Domain.Raids.InteractionKind.HideoutSecureBox, "hideout_secure_box", "SECURE LOCKBOX"); break;
            }
            void Mark(Domain.Raids.InteractionKind kind, string targetId, string prompt)
            {
                ExtractionInteractable.EnsureSelectableProxy(go, kind, targetId, string.Empty, prompt, 50f);
            }
        }

        /// <summary>How the art lies at yaw 0.</summary>
        internal static Quaternion BaseRotation(GameObject prefab, FurnitureDefinition definition)
        {
            return definition.Straight ? Quaternion.Euler(90f, 0f, 0f) : prefab.transform.rotation;
        }

        /// <summary>For art without one. It must not be awake yet.</summary>
        internal static void AddItem(GameObject go, string name)
        {
            go.layer = LayerMask.NameToLayer("Furniture");
            var item = go.AddComponent<Item>();
            item.name = name;
            item.maxHealth = 100;
            item.health = 100;
            if (item.particlesWhileOn == null)
                item.particlesWhileOn = new List<ParticleSystem>();
            if (item.gameObjectsToDeactivateWhilePlacing == null)
                item.gameObjectsToDeactivateWhilePlacing = new List<GameObject>();
        }

        /// <summary>
        /// Gives a trophy or barricade the body its definition asks for, as its native one belongs to something else or is missing.
        /// The one of a rug only serves to measure.
        /// </summary>
        internal static void FitBody(GameObject go, FurnitureDefinition definition, Quaternion baseRotation, Vector2 center)
        {
            if (HideoutBuildPolicy.StoresItems(definition))
                return;
            var body = go.GetComponent<BoxCollider>();
            if (body == null)
                body = go.AddComponent<BoxCollider>();
            var scale = go.transform.lossyScale;
            // Some native art lies on its side at yaw 0: its X then points along Z.
            var right = baseRotation * Vector3.right;
            var onSide = Mathf.Abs(right.z) > Mathf.Abs(right.x);
            float x = onSide ? definition.Depth : definition.Width, y = onSide ? definition.Width : definition.Depth;
            body.size = new Vector3(x / Mathf.Abs(scale.x), y / Mathf.Abs(scale.y), 50f / Mathf.Abs(scale.z));
            var offset = go.transform.rotation * Quaternion.Inverse(baseRotation) * new Vector3(definition.OffsetX, 0f, definition.OffsetZ);
            body.center = go.transform.InverseTransformPoint(new Vector3(center.x + offset.x, go.transform.position.y, center.y + offset.z));
            body.enabled = !definition.Flat;
            if (definition.NeedsWall)
                body.isTrigger = false;
        }

        private static FurnitureDefinition DefinitionOf(Piece piece)
        {
            return piece?.Built != null ? PluginServices.Catalog?.Furniture?.Find(piece.Built.TypeId) : null;
        }

        /// <summary>True if the inventory may not hold the item. Only weapon racks are particular.</summary>
        internal bool Refuses(global::Inventory inventory, InvItemClass item)
        {
            if (inventory == null || InvItemClass.isNull(item))
                return false;
            var definition = DefinitionOf(_pieces.Find(p => p.Built != null && p.Item != null && p.Item.gameObject == inventory.gameObject));
            return definition != null && HideoutBuildPolicy.IsKind(definition, FurnitureDefinition.KindWeapons)
                && !HideoutBuildPolicy.Accepts(definition, PluginServices.Catalog?.FindItem(item.type));
        }

        /// <summary>The recorded spot is the original one: dragging the piece away from it is saved like for any other.</summary>
        private static void PutAt(Piece piece, HideoutBuiltFurnitureRecord record)
        {
            var transform = piece.Item.transform;
            transform.rotation = Quaternion.Euler(0f, record.RotationY, 0f) * piece.BaseRotation;
            HideoutProjectionService.CenterOn(piece.Item.gameObject, new Vector2(record.WorldX, record.WorldZ));
            Halt(piece.Item);
            piece.Origin = new Origin { Position = transform.position, Rotation = transform.rotation };
            piece.Built = record.Clone();
        }

        private void Discard(Piece piece)
        {
            Barricades.Remove(piece.Item);
            Lamps.Remove(piece.Item);
            var player = Player.Instance;
            if (player != null && player.selectedObject != null && player.selectedObject.IsChildOf(piece.Item.transform))
                player.deselectObject(true);
            piece.Item.gameObject.SetActive(false);
            UObject.Destroy(piece.Item.gameObject);
        }

        // ---- discovery -------------------------------------------------------------------

        private bool IsCandidate(Item item, Workbench workbench)
        {
            var go = item.gameObject;
            var name = go.name;
            if (item.destroyed || item.isDroppedItem || item.invItem != null || item.GetComponent<Selectable>() == null
                || !_yard.Contains(Flat(item.transform.position)))
                return false;
            if (StationPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) || Matches(item, NotFurnitureWords))
                return false;
            if (workbench != null && (item.transform.IsChildOf(workbench.transform) || workbench.transform.IsChildOf(item.transform)))
                return false;
            if (item.shadowArmor != null || item.destroyToAccessInventory
                || item.constructible != null && !item.constructible.constructed && !item.constructible.onlyWhenDestroyed)
                return false;
            var locked = item.GetComponent<Locked>();
            var padlock = item.GetComponent<Padlock>();
            if (locked != null && locked.locked || padlock != null && padlock.locked)
                return false;
            // Only these look upwards: the root of a location may carry world scripts of its own.
            if (item.GetComponentInParent<Character>() != null || item.GetComponentInParent<Door>() != null
                || item.GetComponentInParent<Window>() != null || item.GetComponentInParent<ExtractionInteractable>() != null)
                return false;
            return !Has<Character>(go) && !Has<NPC>(go) && !Has<Door>(go) && !Has<Window>(go) && !Has<Trigger>(go) && !Has<Workbench>(go)
                && !Has<Generator>(go) && !Has<Saw>(go) && !Has<ExperienceMachine>(go) && !Has<Feeder>(go) && !Has<OutsideLocations>(go)
                && !Has<TimeSkip>(go) && !Has<DreamTransition>(go) && !Has<InteractiveItem>(go) && !Has<JournalNoteReference>(go)
                && !Has<DeathDrop>(go) && !Has<ExtractionInteractable>(go);
        }

        private static bool Has<T>(GameObject go) where T : Component
        {
            return go.GetComponentInChildren<T>() != null;
        }

        private static bool Matches(Item item, string[] words)
        {
            return words.Any(w => item.gameObject.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0
                || item.name != null && item.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool CanStore(Item item)
        {
            var inventory = item.GetComponent<global::Inventory>();
            return inventory != null && inventory.invType == global::Inventory.InvType.itemInv && !inventory.dontInitialize
                && inventory.slots != null && inventory.slots.Count > 0 && !item.switchable
                && item.GetComponents<Collider>().Any(c => c.enabled);
        }

        private static bool CanDrag(Item item, bool stores)
        {
            var go = item.gameObject;
            if (!item.draggable && !stores && !Matches(item, FurnitureWords))
                return false;
            if ((DragMask & (1 << go.layer)) == 0 || !item.GetComponents<Collider>().Any(IsSolid))
                return false;
            // A piece with others on or in it is part of something bigger.
            if (go.GetComponentsInChildren<Item>().Length > 1 || item.transform.parent != null && item.transform.parent.GetComponentInParent<Item>() != null)
                return false;
            // Lying flat, or the drag joint would turn it out of the ground plane.
            if (Mathf.Abs(item.transform.forward.y) < 0.9f)
                return false;
            return !go.GetComponentsInChildren<Renderer>().Any(r => r.isPartOfStaticBatch);
        }

        private static bool IsSolid(Collider collider)
        {
            var mesh = collider as MeshCollider;
            return collider.enabled && !collider.isTrigger && (mesh == null || mesh.convex);
        }

        private void AssignIds(Transform location, CampaignProfile profile)
        {
            var layout = location != null ? location.name : "hideout";
            var known = (profile?.HomeInventory?.FurnitureContainers ?? new List<Domain.Inventory.HideoutContainerSnapshot>()).Select(c => c?.ContainerId)
                .Concat((profile?.Hideout?.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>()).Select(r => r?.FurnitureId));
            // Built furniture is added later and brings its own id.
            var ids = HideoutFurniturePolicy.AssignIds(layout, _pieces.Select(p =>
            {
                // Relative to the location, which a generated world may put elsewhere and turn around.
                var position = p.Origin.Position;
                if (location != null)
                    position = Quaternion.Inverse(Quaternion.Euler(0f, YawOf(location.rotation), 0f)) * (position - location.position);
                return new FurnitureSpot { Name = p.Item.gameObject.name, X = position.x, Z = position.z, RotationY = YawOf(p.Origin.Rotation) };
            }).ToList(), known);
            for (var i = 0; i < _pieces.Count; i++)
                _pieces[i].Id = ids[i];
        }

        // ---- storage ---------------------------------------------------------------------

        private void BindStorages(List<Piece> storages)
        {
            storages.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            var native = storages.Where(p => p.Built == null).ToList();
            var labels = HideoutFurniturePolicy.MakeLabels(native.Select(p => DisplayName(p.Item)).ToList());
            var bound = native.Select((piece, i) => PrepareStorage(piece, labels[i])).ToList();
            bound.AddRange(storages.Where(p => p.Built != null)
                .Select(p => PrepareStorage(p, HideoutBuildPolicy.LabelOf(PluginServices.Catalog?.Furniture, p.Built))));
            (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.BindFurniture(bound);
        }

        private static FurnitureStorage PrepareStorage(Piece piece, string label)
        {
            var item = piece.Item;
            var inventory = item.GetComponent<global::Inventory>();
            foreach (var random in item.GetComponents<InventoryRandom>())
            {
                random.disabled = true;
                random.spawnedItems = true;
            }
            inventory.init(); // otherwise a late Start would refill the slots
            inventory.clear();
            inventory.removeWhenEmpty = false;
            item.destructible = false; // a broken piece would spill or swallow its items
            item.disarmTime = 0f;      // no search bar on every visit
            foreach (var saveable in item.GetComponents<SaveableObject>())
                saveable.dontSave = true;
            var definition = piece.Built != null ? PluginServices.Catalog?.Furniture?.Find(piece.Built.TypeId) : null;
            return new FurnitureStorage
            {
                ContainerId = piece.Id,
                Label = label,
                Inventory = inventory,
                NativeSlots = definition != null ? definition.Slots : inventory.slots.Count
            };
        }

        private static string DisplayName(Item item)
        {
            string text = null;
            try
            {
                text = Language.Get(item.name, "Objects");
            }
            catch (Exception)
            {
                // Language files are not loaded.
            }
            // Without a translation the game echoes the key.
            return string.IsNullOrWhiteSpace(text) || text == item.name || text.IndexOf('_') >= 0 ? "CONTAINER" : text;
        }

        // ---- positions -------------------------------------------------------------------

        private void RestorePositions(CampaignProfile profile)
        {
            foreach (var piece in _pieces.Where(p => p.Movable))
                Place(piece, piece.Origin.Position.x, piece.Origin.Position.z, YawOf(piece.Origin.Rotation));
            Physics.SyncTransforms();
            var saved = profile?.Hideout?.MovedFurniture;
            if (!_savesPositions || saved == null || saved.Count == 0)
                return;

            var stations = HideoutProjectionService.StandaloneStationSpots(profile.Upgrades);
            var originals = _pieces.Where(p => p.Movable).ToDictionary(p => p.Id, p => new FurnitureSpot
            {
                Name = p.Item.gameObject.name,
                X = p.Origin.Position.x,
                Z = p.Origin.Position.z,
                RotationY = YawOf(p.Origin.Rotation)
            });
            var shown = HideoutFurniturePolicy.ResolvePlacements(originals, saved, record => IsFree(record, stations));
            foreach (var piece in _pieces.Where(p => p.Movable))
            {
                if (!shown.TryGetValue(piece.Id, out var record))
                    continue;
                var before = BoundsOf(piece.Item);
                Place(piece, record.WorldX, record.WorldZ, record.RotationY);
                Physics.SyncTransforms();
                if (Barricades.Owns(piece.Item))
                    Barricades.Moved(piece.Item, LiveYaw(piece));
                RefreshPaths(piece, before);
            }
            // Older campaigns do not know the spot yet.
            _moved |= _pieces.Any(p => p.Built != null && shown.TryGetValue(p.Id, out var old) && old.Spot == null);
            _diagnostics?.LogInfo(LogTag + "Restored " + shown.Count + " of " + saved.Count + " moved pieces");
        }

        /// <summary>In bounds, and neither on the player nor on a station. Tried out with the piece itself.</summary>
        private bool IsFree(HideoutFurniturePlacementRecord record, List<Vector2> stations)
        {
            if (!HideoutFurniturePolicy.IsValidPlacement(record, _yard.xMin, _yard.xMax, _yard.yMin, _yard.yMax))
                return false;
            var piece = _pieces.First(p => string.Equals(p.Id, record.FurnitureId, StringComparison.OrdinalIgnoreCase));
            var collider = piece.Item.GetComponents<Collider>().First(IsSolid);
            Place(piece, record.WorldX, record.WorldZ, record.RotationY);
            Physics.SyncTransforms();
            var player = Player.Instance;
            var free = (player == null || Gap(collider, Flat(player.transform.position)) >= PlayerClearance)
                && stations.All(s => Gap(collider, s) >= StationClearance);
            Place(piece, piece.Origin.Position.x, piece.Origin.Position.z, YawOf(piece.Origin.Rotation));
            Physics.SyncTransforms();
            return free;
        }

        private static float Gap(Collider collider, Vector2 point)
        {
            var nearest = collider.ClosestPoint(new Vector3(point.x, collider.bounds.center.y, point.y));
            return Vector2.Distance(Flat(nearest), point);
        }

        /// <summary>Height and tilt stay: PositionOverride and the native layering own them.</summary>
        private static void Place(Piece piece, float x, float z, float yaw)
        {
            var transform = piece.Item.transform;
            transform.rotation = Quaternion.AngleAxis(yaw - YawOf(piece.Origin.Rotation), Vector3.up) * piece.Origin.Rotation;
            transform.position = new Vector3(x, transform.position.y, z);
            Halt(piece.Item);
            Settle(piece);
        }

        private static void Halt(Item item)
        {
            var body = item.GetComponent<Rigidbody>();
            if (body == null || body.isKinematic)
                return;
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        internal void MarkSaved(List<string> lampsOff)
        {
            _moved = false;
            Lamps.MarkSaved(lampsOff);
        }

        /// <summary>True once the last drag is completely over, including the player's animation.</summary>
        internal bool IsSettled
        {
            get
            {
                var player = Player.Instance;
                return player == null || player.itemBeingDragged == null && !player.dragging && !player.startingDragging && !player.endingDragging;
            }
        }

        /// <summary>Everything that stands away from its original spot, including pieces pushed aside by the dragged one.</summary>
        internal List<HideoutFurniturePlacementRecord> BuildPlacements(IEnumerable<HideoutFurniturePlacementRecord> saved)
        {
            var live = _pieces.Where(p => p.Draggable && p.Item != null).ToList();
            var moved = new List<HideoutFurniturePlacementRecord>();
            foreach (var piece in live)
            {
                var position = piece.Item.transform.position;
                var yaw = YawOf(piece.Item.transform.rotation);
                var origin = piece.Origin.Position;
                if (!HideoutFurniturePolicy.HasMoved(origin.x, origin.z, YawOf(piece.Origin.Rotation), position.x, position.z, yaw))
                    continue;
                var record = new HideoutFurniturePlacementRecord
                {
                    FurnitureId = piece.Id,
                    WorldX = Mathf.Round(position.x * 100f) / 100f,
                    WorldZ = Mathf.Round(position.z * 100f) / 100f,
                    RotationY = Mathf.Round(yaw * 100f) / 100f
                };
                if (piece.Built != null)
                {
                    var spot = SpotOf(piece);
                    record.Spot = new[] { Mathf.Round(spot.x * 100f) / 100f, Mathf.Round(spot.y * 100f) / 100f, Mathf.Round(LiveYaw(piece) * 100f) / 100f };
                }
                if (HideoutFurniturePolicy.IsValidPlacement(record, _yard.xMin, _yard.xMax, _yard.yMin, _yard.yMax))
                    moved.Add(record);
            }
            return HideoutFurniturePolicy.MergePlacements(saved, live.Select(p => p.Id), moved);
        }

        // ---- dragging --------------------------------------------------------------------

        internal bool IsDraggable(Item item)
        {
            var piece = Find(item);
            return piece != null && piece.Draggable && !item.destroyed;
        }

        private Piece Find(Item item)
        {
            return item == null ? null : _pieces.Find(p => p.Item == item);
        }

        private void PrepareBody(Piece piece)
        {
            piece.Pushable = !HideoutBuildPolicy.IsBarricade(DefinitionOf(piece));
            var item = piece.Item;
            if ((DragMask & (1 << item.gameObject.layer)) == 0)
            {
                var furnitureLayer = LayerMask.NameToLayer("Furniture");
                if (furnitureLayer >= 0)
                    item.gameObject.layer = furnitureLayer;
            }
            var body = item.GetComponent<Rigidbody>();
            if (body == null)
            {
                body = item.gameObject.AddComponent<Rigidbody>();
                body.isKinematic = true;
                _ownBodies.Add(item);
            }
            else if (body.isKinematic || (body.constraints & (RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ)) != 0)
                _ownBodies.Add(item);
            piece.OwnsBody = _ownBodies.Contains(item);
            if (piece.OwnsBody)
            {
                body.useGravity = false;
                // The end of a drag applies it again, and some hold a piece in place for good.
                item.rigidBodyPresetType = RigidBodyPresetType.none;
                // A body that moves cannot have any others.
                foreach (var mesh in item.GetComponentsInChildren<MeshCollider>(true).Where(m => !m.convex && !m.isTrigger))
                    mesh.convex = true;
                var size = BoundsOf(item).size;
                body.constraints = FlatConstraints;
                body.mass = WeightOf(size);
                body.drag = 12f;
                body.angularDrag = 18f;
                body.isKinematic = !piece.Pushable;
            }
            Settle(piece);
            EnsureSounds(item);
            item.draggable = piece.Built == null || HideoutBuildPolicy.IsDraggable(DefinitionOf(piece));
        }

        /// <summary>Light enough to be pushed by whoever runs into it.</summary>
        internal static float WeightOf(Vector3 size)
        {
            return Mathf.Clamp(size.x * size.z / AreaPerWeight, LightestPiece, HeaviestPiece);
        }

        /// <summary>The game plays them, and alerts whoever is near, while the body moves. Much of its art has none.</summary>
        internal static void EnsureSounds(Item item)
        {
            var sounds = item.GetComponent<ItemSounds>();
            if (sounds == null)
            {
                sounds = item.gameObject.AddComponent<ItemSounds>();
                sounds.switchSound = sounds.startSound = sounds.endSound = sounds.loopSound = sounds.hitSound = sounds.destroySound = string.Empty;
            }
            sounds.enabled = true;
            if (string.IsNullOrEmpty(sounds.movingSound))
            {
                var size = BoundsOf(item).size;
                sounds.movingSound = size.x * size.z < SmallPiece ? "moving_light" : "moving_heavy";
            }
            if (string.IsNullOrEmpty(sounds.movingSound_grass))
                sounds.movingSound_grass = "moving_ground";
        }

        // ---- pushing ---------------------------------------------------------------------

        private IEnumerable<Collider> PushedBodies()
        {
            return _pieces.Where(p => p.Pushable && p.OwnsBody && p.Item != null)
                .SelectMany(p => p.Item.GetComponentsInChildren<Collider>()).Where(c => c.enabled && !c.isTrigger);
        }

        /// <summary>Something that can be pushed stands there. Paths may lead through it, but nobody should be sent to it.</summary>
        internal bool StandsAt(Vector3 point)
        {
            foreach (var piece in _pieces)
            {
                if (!piece.Pushable || !piece.OwnsBody || piece.Item == null)
                    continue;
                var at = piece.Item.transform.position;
                if (Mathf.Abs(at.x - point.x) > FarFromPiece || Mathf.Abs(at.z - point.z) > FarFromPiece)
                    continue;
                foreach (var body in piece.Item.GetComponents<Collider>())
                {
                    if (IsSolid(body) && Gap(body, Flat(point)) < HideoutBarricades.PushedMargin)
                        return true;
                }
            }
            return false;
        }

        /// <summary>Notices what has been pushed. Also during a siege.</summary>
        internal void Tick()
        {
            var now = Time.unscaledTime;
            if (now < _nextPushCheck)
                return;
            _nextPushCheck = now + PushCheckSeconds;
            Guard("pushed furniture", () => WatchPushed(now));
        }

        private void WatchPushed(float now)
        {
            var moving = false;
            foreach (var piece in _pieces)
            {
                if (!piece.Pushable || piece.Item == null || piece.Item.beingDragged)
                    continue;
                var body = piece.Item.GetComponent<Rigidbody>();
                if (body == null)
                    continue;
                if (piece.OwnsBody)
                {
                    var held = InputGate.Placing || PlayerRestController.Uses(piece.Id) || TeamDirector.IsRestingOn(piece.Id, piece.Item.transform.position);
                    if (held && !body.isKinematic)
                        Halt(piece.Item);
                    if (body.isKinematic != held)
                        body.isKinematic = held;
                }
                var transform = piece.Item.transform;
                if (Vector2.Distance(Flat(transform.position), Flat(piece.SeenAt)) > PushedDistance || Quaternion.Angle(transform.rotation, piece.SeenTurn) > PushedAngle)
                {
                    piece.SeenAt = transform.position;
                    piece.SeenTurn = transform.rotation;
                    piece.Shoved = true;
                    piece.ShovedAt = now;
                    moving = true;
                }
                else if (piece.Shoved && now - piece.ShovedAt > PushSettleSeconds)
                {
                    KeepInYard(piece.Item);
                    Settle(piece);
                    piece.LastBounds = BoundsOf(piece.Item);
                    moving = true;
                    if (_savesPositions && !HideoutRules.IsSiegeLocked())
                        _moved = true;
                }
            }
            if (moving)
                Barricades.MarkPushed();
            KeepFromMen();
        }

        /// <summary>
        /// The men live here and would have the whole house rearranged within minutes. They walk around furniture, and slip past
        /// it where that is too narrow. Again and again, as switching a body off and on makes the game forget it.
        /// </summary>
        private void KeepFromMen()
        {
            foreach (var mate in TeamMate.All)
            {
                var man = mate != null ? mate.GetComponent<Collider>() : null;
                if (man == null || !man.enabled || !man.gameObject.activeInHierarchy)
                    continue;
                foreach (var piece in _pieces)
                {
                    if (!piece.Pushable || piece.Item == null || Vector2.Distance(Flat(piece.Item.transform.position), Flat(man.transform.position)) > FarFromPiece)
                        continue;
                    foreach (var body in piece.Item.GetComponentsInChildren<Collider>())
                    {
                        if (body.enabled && !body.isTrigger)
                            Physics.IgnoreCollision(man, body, true);
                    }
                }
            }
        }

        /// <summary>Where it stands now is where it belongs.</summary>
        private static void Settle(Piece piece)
        {
            piece.SeenAt = piece.Item.transform.position;
            piece.SeenTurn = piece.Item.transform.rotation;
            piece.Shoved = false;
        }

        /// <summary>Out of the player's reach otherwise.</summary>
        private void KeepInYard(Item item)
        {
            var position = item.transform.position;
            if (_yard.Contains(Flat(position)))
                return;
            item.transform.position = new Vector3(Mathf.Clamp(position.x, _yard.xMin + 5f, _yard.xMax - 5f), position.y,
                Mathf.Clamp(position.z, _yard.yMin + 5f, _yard.yMax - 5f));
            Physics.SyncTransforms();
        }

        /// <summary>Before the native drag starts, which needs a body that can move.</summary>
        internal void BeforeDrag(Item item)
        {
            var piece = Find(item);
            var body = piece != null ? item.GetComponent<Rigidbody>() : null;
            if (body == null)
                return;
            body.isKinematic = false;
        }

        /// <summary>
        /// Lets go when a wall comes between the player and the piece. The native check also lets go for its own parts and for
        /// other furniture, and looks from the pivot, which is not in the middle of every piece.
        /// </summary>
        internal IEnumerator WatchDrag(Item item)
        {
            while (item != null && item.beingDragged)
            {
                var player = Player.Instance;
                if (player != null && player.dragging && IsWallBetween(item, player))
                {
                    item.stopDragging();
                    yield break;
                }
                yield return new WaitForSeconds(DragCheckSeconds);
            }
        }

        private static bool IsWallBetween(Item item, Player player)
        {
            var from = BoundsOf(item).center;
            var way = player.transform.position - from;
            way.y = 0f;
            return Physics.RaycastAll(from, way, way.magnitude, BetweenMask, QueryTriggerInteraction.Ignore)
                .Any(hit => hit.rigidbody == null && !hit.transform.IsChildOf(item.transform) && !hit.transform.IsChildOf(player.transform));
        }

        /// <summary>After a drag attempt that may have been refused for distance.</summary>
        internal void AfterDragAttempt(Item item)
        {
            if (!item.beingDragged)
                Freeze(Find(item));
        }

        internal void OnDragStopped(Item item)
        {
            var piece = Find(item);
            if (piece == null)
                return;
            Halt(item);
            Freeze(piece);
            KeepInYard(item);
            Settle(piece);
            Physics.SyncTransforms();
            if (Barricades.Owns(item))
            {
                Barricades.Moved(item, LiveYaw(piece));
                if (!piece.OwnsBody)
                    Barricades.Rescan(null);
            }
            RefreshPaths(piece, piece.LastBounds);
            piece.LastBounds = BoundsOf(item);
            // Whatever moves during a siege is back in place when the hideout is loaded after it.
            if (_savesPositions && !HideoutRules.IsSiegeLocked())
                _moved = true;
        }

        private static void Freeze(Piece piece)
        {
            if (piece == null || !piece.OwnsBody || piece.Pushable)
                return;
            var body = piece.Item.GetComponent<Rigidbody>();
            if (body == null)
                return;
            body.isKinematic = true;
        }

        /// <summary>Ends a drag at once, wherever its animation is.</summary>
        internal void EndDrag()
        {
            var player = Player.Instance;
            var item = player != null ? player.itemBeingDragged : null;
            if (item != null)
                item.stopDragging(true);
        }

        /// <summary>Only for pieces that are static natively: the game does not rescan for the ones it lets players drag.</summary>
        private void RefreshPaths(Piece piece, Bounds before)
        {
            if (!piece.OwnsBody || AstarPath.active == null)
                return;
            // The ground below it is always open.
            if (piece.Pushable)
            {
                Guard("updating paths", Barricades.MarkPushed);
                return;
            }
            Guard("updating paths", () => Barricades.Rescan(astar =>
            {
                before.Expand(20f);
                var after = BoundsOf(piece.Item);
                after.Expand(20f);
                astar.UpdateGraphs(before);
                astar.UpdateGraphs(after);
            }));
        }

        private void UpdatePaths(Bounds area)
        {
            if (AstarPath.active == null)
                return;
            Guard("updating paths", () => Barricades.Rescan(astar =>
            {
                area.Expand(20f);
                astar.UpdateGraphs(area);
            }));
        }

        // ---- helpers ---------------------------------------------------------------------

        private static Bounds BoundsOf(Item item)
        {
            var collider = item.GetComponent<Collider>();
            return collider != null ? collider.bounds : new Bounds(item.transform.position, Vector3.zero);
        }

        private static Vector2 Flat(Vector3 position)
        {
            return new Vector2(position.x, position.z);
        }

        /// <summary>Heading of an object that lies flat, as Quaternion.Euler(90, yaw, 0) sets it, or of an upright one.</summary>
        private static float YawOf(Quaternion rotation)
        {
            var axis = rotation * Vector3.up;
            if (Mathf.Abs(axis.y) > 0.7f)
                axis = rotation * Vector3.forward;
            return Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
        }

        private static string Names(IEnumerable<Piece> pieces)
        {
            var names = pieces.Select(p => p.Id).ToArray();
            return names.Length > 0 ? string.Join(", ", names) : "none";
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "Problem while " + what + ": " + ex);
            }
        }
    }
}
