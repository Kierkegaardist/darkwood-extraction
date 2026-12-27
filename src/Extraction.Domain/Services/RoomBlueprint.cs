using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A piece of furniture in a blueprint, in world units from the middle of the room.</summary>
    public sealed class BlueprintPiece
    {
        public string TypeId { get; set; } = string.Empty;
        public float X { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
    }

    /// <summary>A whole room to be put down in one go. Its lower left cell is 0, 0.</summary>
    public sealed class RoomBlueprint
    {
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>In cells, along X.</summary>
        public int Width { get; set; }
        /// <summary>In cells, along Z.</summary>
        public int Depth { get; set; }
        /// <summary>Floor of a plain rectangle.</summary>
        public int Style { get; set; }
        /// <summary>Doors and windows of a plain rectangle.</summary>
        public List<HideoutPlanOpening> Openings { get; set; } = new List<HideoutPlanOpening>();
        /// <summary>Floor, walls and openings of a room that was copied. Null for a plain rectangle.</summary>
        public HideoutPlan Plan { get; set; }
        public List<BlueprintPiece> Pieces { get; set; } = new List<BlueprintPiece>();

        public HideoutPlan ToPlan()
        {
            if (Plan != null)
                return Plan;
            var grid = new HideoutPlanGrid(new HideoutPlan());
            grid.AddRoom(0, 0, Width - 1, Depth - 1, Style);
            grid.Openings.AddRange((Openings ?? new List<HideoutPlanOpening>()).Where(o => o != null).Select(o => o.Clone()));
            return grid.ToPlan();
        }

        /// <summary>The same room after quarter turns, in the direction in which furniture turns.</summary>
        public RoomBlueprint Turned(int quarters)
        {
            var room = new RoomBlueprint { DisplayName = DisplayName, Width = Width, Depth = Depth, Plan = ToPlan(), Pieces = Pieces ?? new List<BlueprintPiece>() };
            for (var i = 0; i < (quarters % 4 + 4) % 4; i++)
                room = room.TurnedOnce();
            return room;
        }

        private RoomBlueprint TurnedOnce()
        {
            var old = new HideoutPlanGrid(Plan);
            var grid = new HideoutPlanGrid(new HideoutPlan());
            foreach (var c in old.Cells())
            {
                grid.SetFloor(c[1], Width - 1 - c[0], c[2]);
                grid.SetFinish(c[1], Width - 1 - c[0], old.FinishAt(c[0], c[1]));
            }
            foreach (var e in old.Edges(false))
                grid.AddWall(true, e[0], Width - 1 - e[1], 1);
            foreach (var e in old.Edges(true))
                grid.AddWall(false, Width - e[0], e[1], 1);
            foreach (var o in old.Openings)
            {
                grid.Openings.Add(new HideoutPlanOpening
                {
                    Kind = o.Kind, Vertical = !o.Vertical, Line = o.Vertical ? Width - o.Line : o.Line,
                    Start = o.Vertical ? o.Start : Width - HideoutPlanGrid.OpeningEdges - o.Start, Flip = o.Vertical ? o.Flip : !o.Flip
                });
            }
            return new RoomBlueprint
            {
                DisplayName = DisplayName, Width = Depth, Depth = Width, Plan = grid.ToPlan(),
                Pieces = Pieces.Select(p => new BlueprintPiece { TypeId = p.TypeId, X = p.Z, Z = -p.X, Yaw = (p.Yaw + 90f) % 360f }).ToList()
            };
        }

        /// <summary>The plan with its lower left cell at this one.</summary>
        internal HideoutPlan At(int x, int z)
        {
            var plan = ToPlan().Clone();
            foreach (var run in plan.Floor.Concat(plan.WallsX))
            {
                run.Line += z;
                run.Start += x;
            }
            foreach (var run in plan.WallsZ)
            {
                run.Line += x;
                run.Start += z;
            }
            foreach (var o in plan.Openings)
            {
                o.Line += o.Vertical ? x : z;
                o.Start += o.Vertical ? z : x;
            }
            return plan;
        }

        /// <summary>What is wrong with it, or an empty string.</summary>
        public string FindError()
        {
            const int most = 2 * HideoutPlanGrid.HardLimit;
            if (Width < 1 || Depth < 1 || Width > most || Depth > most || Pieces == null || Pieces.Any(p => p == null || float.IsNaN(p.X + p.Z + p.Yaw) || float.IsInfinity(p.X + p.Z + p.Yaw)))
                return "invalid size or furniture";
            if (Plan == null)
                return Style < 0 ? "invalid floor" : string.Empty;
            if (Plan.Floor == null || Plan.WallsX == null || Plan.WallsZ == null || Plan.Openings == null || Plan.Openings.Any(o => o == null || o.Kind != HideoutPlanOpening.KindDoor
                && o.Kind != HideoutPlanOpening.KindSmallDoor && o.Kind != HideoutPlanOpening.KindWindow))
                return "invalid plan";
            bool Fits(HideoutPlanRun r, int lines, int length) => r != null && r.Style >= 0 && r.Finish >= 0 && r.Line >= 0 && r.Line <= lines && r.Start >= 0 && r.Length > 0 && r.Length <= length - r.Start;
            return Plan.Floor.All(r => Fits(r, Depth - 1, Width)) && Plan.WallsX.All(r => Fits(r, Depth, Width)) && Plan.WallsZ.All(r => Fits(r, Width, Depth))
                ? string.Empty : "plan is larger than the room";
        }

        /// <summary>The room around a cell with everything the player built in it, or null without floor there.</summary>
        public static RoomBlueprint Copy(FurnitureCatalogConfig config, CampaignProfile profile, int x, int z)
        {
            var from = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
            var cells = from.RoomAt(x, z);
            if (cells.Count == 0)
                return null;
            int x0 = cells.Min(c => c[0]), z0 = cells.Min(c => c[1]), width = cells.Max(c => c[0]) - x0 + 1, depth = cells.Max(c => c[1]) - z0 + 1;
            var room = new HideoutPlanGrid(new HideoutPlan());
            foreach (var c in cells)
            {
                int cx = c[0] - x0, cz = c[1] - z0;
                room.SetFloor(cx, cz, from.StyleAt(c[0], c[1]));
                room.SetFinish(cx, cz, from.FinishAt(c[0], c[1]));
                for (var side = 0; side < 2; side++)
                {
                    if (from.HasWall(true, c[0] + side, c[1]))
                        room.AddWall(true, cx + side, cz, 1);
                    if (from.HasWall(false, c[1] + side, c[0]))
                        room.AddWall(false, cz + side, cx, 1);
                }
            }
            foreach (var o in from.Openings)
            {
                var moved = o.Clone();
                moved.Line -= o.Vertical ? x0 : z0;
                moved.Start -= o.Vertical ? z0 : x0;
                if (room.FindOpeningError(moved).Length == 0)
                    room.Openings.Add(moved);
            }
            float middleX = HideoutPlanGrid.ToWorld(x0) + width * HideoutPlanGrid.CellSize / 2f, middleZ = HideoutPlanGrid.ToWorld(z0) + depth * HideoutPlanGrid.CellSize / 2f;
            var pieces = new List<BlueprintPiece>();
            var moves = profile?.Hideout?.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>();
            foreach (var record in profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
            {
                var definition = config?.Find(record?.TypeId);
                if (definition == null || definition.Personal || HideoutBuildPolicy.IsTrophy(definition))
                    continue;
                var spot = moves.Find(m => m != null && string.Equals(m.FurnitureId, record.FurnitureId, StringComparison.OrdinalIgnoreCase));
                float px = spot?.WorldX ?? record.WorldX, pz = spot?.WorldZ ?? record.WorldZ;
                int cx = HideoutPlanGrid.ToCell(px), cz = HideoutPlanGrid.ToCell(pz);
                if (cells.Any(c => c[0] == cx && c[1] == cz))
                    pieces.Add(new BlueprintPiece { TypeId = definition.TypeId, X = px - middleX, Z = pz - middleZ, Yaw = spot?.RotationY ?? record.RotationY });
            }
            return new RoomBlueprint { DisplayName = "ROOM " + width + "x" + depth, Width = width, Depth = depth, Plan = room.ToPlan(), Pieces = pieces };
        }
    }

    /// <summary>One piece of a room about to be built, and why it is left out.</summary>
    public sealed class RoomPieceState
    {
        public GroupSpot Spot { get; set; }
        public string Reason { get; set; } = string.Empty;
        /// <summary>Left out wherever the room goes: a limit is reached, or the workbench is too low.</summary>
        public bool IsRefused { get; set; }
    }

    /// <summary>What a blueprint would do at a place.</summary>
    public sealed class RoomPlacement
    {
        internal HideoutPlanEdit Edit { get; set; }
        internal List<PlanObstacle> Obstacles { get; set; }
        /// <summary>The house has this room already, so only furniture comes in.</summary>
        internal bool OnlyFurniture { get; set; }
        /// <summary>The new plan, and the price of the room with its furniture.</summary>
        public HideoutPlanChange Change { get; set; }
        public int Credits { get; set; }
        /// <summary>In the order of the blueprint.</summary>
        public List<RoomPieceState> Pieces { get; set; } = new List<RoomPieceState>();
        public string Problem { get; set; } = string.Empty;

        public List<GroupSpot> Spots
        {
            get { return Pieces.Where(p => p.Reason.Length == 0).Select(p => p.Spot).ToList(); }
        }
    }

    /// <summary>
    /// Builds a room with its furniture as one step, paid and undone together. Furniture that has no place or is not
    /// allowed is left out, and only a room that cannot stand or be paid for is refused.
    /// </summary>
    public sealed class RoomBlueprintService
    {
        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;
        private readonly HideoutStructureService _structure;
        private readonly HideoutBuildService _building;

        public RoomBlueprintService(ICampaignStore store, ContentCatalog catalog, HideoutStructureService structure, HideoutBuildService building)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _structure = structure ?? throw new ArgumentNullException(nameof(structure));
            _building = building ?? throw new ArgumentNullException(nameof(building));
        }

        /// <param name="x">The lower left cell of the turned room.</param>
        public RoomPlacement Preview(CampaignProfile profile, RoomBlueprint blueprint, int x, int z, int quarters, bool furnished, IEnumerable<PlanObstacle> scenery = null)
        {
            var room = blueprint.Turned(quarters);
            float middleX = HideoutPlanGrid.ToWorld(x) + room.Width * HideoutPlanGrid.CellSize / 2f, middleZ = HideoutPlanGrid.ToWorld(z) + room.Depth * HideoutPlanGrid.CellSize / 2f;
            var placement = new RoomPlacement { Edit = new HideoutPlanEdit { Tool = HideoutPlanTool.Blueprint, Stamp = room.At(x, z) } };
            foreach (var run in placement.Edit.Stamp.Floor.Where(r => HideoutStructurePolicy.FindStyleRefusal(_catalog.Furniture, profile, r.Style).Length > 0))
                run.Style = 0;
            foreach (var run in placement.Edit.Stamp.Floor.Where(r => HideoutStructurePolicy.FindFinishRefusal(_catalog.Furniture, profile, r.Finish).Length > 0))
                run.Finish = 0;
            var things = (scenery ?? new List<PlanObstacle>()).Where(o => o != null).ToList();
            if (furnished)
                placement.Pieces.AddRange(room.Pieces.Zip(FindRefusals(profile, room.Pieces), (piece, refusal) => new RoomPieceState
                {
                    Spot = new GroupSpot { TypeId = piece.TypeId, X = middleX + piece.X, Z = middleZ + piece.Z, Yaw = piece.Yaw }, Reason = refusal, IsRefused = refusal.Length > 0
                }));

            // A door that the house still needs must not end up in front of the furniture that comes along.
            placement.Obstacles = things.Concat(placement.Pieces.Where(p => p.Reason.Length == 0).Select(p =>
            {
                var definition = _catalog.Furniture.Find(p.Spot.TypeId);
                var body = HideoutBuildPolicy.Around(definition, p.Spot.X, p.Spot.Z, p.Spot.Yaw);
                return new PlanObstacle { Label = definition.DisplayName, X0 = body.X0, X1 = body.X1, Z0 = body.Z0, Z1 = body.Z1, NeedsFloor = true, OnlyDoors = true };
            })).ToList();
            var change = _structure.Preview(profile, placement.Edit, placement.Obstacles);
            if (change.Problem == HideoutStructurePolicy.NoDoorPlace)
            {
                // Better a room without the piece in the doorway than none.
                placement.Obstacles = things;
                change = _structure.Preview(profile, placement.Edit, things);
            }
            placement.Change = change;
            placement.OnlyFurniture = change.Problem == HideoutStructurePolicy.NothingToChange;
            placement.Problem = change.Problem;

            var standing = HideoutStructurePolicy.Obstacles(_catalog.Furniture, profile).Concat(things).ToList();
            var dirt = HideoutMessPolicy.Reserved(profile);
            foreach (var piece in placement.Pieces.Where(p => p.Reason.Length == 0))
            {
                var definition = _catalog.Furniture.Find(piece.Spot.TypeId);
                piece.Reason = HideoutBuildPolicy.FindFloorError(_catalog.Furniture, change.After, definition, piece.Spot.X, piece.Spot.Z, piece.Spot.Yaw, dirt);
                if (piece.Reason.Length > 0)
                    continue;
                var body = HideoutBuildPolicy.Around(definition, piece.Spot.X, piece.Spot.Z, piece.Spot.Yaw);
                const float touch = HideoutStructurePolicy.Tolerance;
                if (definition.Flat)
                {
                    // Rugs may cross, but the same one twice in one place is none that anyone would see.
                    piece.Reason = standing.Find(o => o.Flat && Math.Abs(o.X0 - body.X0) + Math.Abs(o.X1 - body.X1) + Math.Abs(o.Z0 - body.Z0) + Math.Abs(o.Z1 - body.Z1) < 4f * touch)?.Label ?? string.Empty;
                    continue;
                }
                piece.Reason = standing.Find(o => !o.Flat && o.Overlaps(body.X0 + touch, body.Z0 + touch, body.X1 - touch, body.Z1 - touch))?.Label ?? string.Empty;
            }

            var definitions = placement.Spots.Select(s => _catalog.Furniture.Find(s.TypeId)).ToList();
            placement.Credits = definitions.Sum(d => Math.Max(0, d.Credits));
            change.Cost = change.Cost.Concat(definitions.SelectMany(HideoutBuildPolicy.Materials)).GroupBy(m => m.Key, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Value))).ToList();
            if (placement.OnlyFurniture && definitions.Count > 0)
                placement.Problem = string.Empty;
            if (placement.Problem.Length == 0 && _structure.FindMissing(profile, change).Length > 0)
                placement.Problem = "MISSING MATERIALS";
            if (placement.Problem.Length == 0 && profile.Credits < placement.Credits)
                placement.Problem = "CREDITS " + profile.Credits + "/" + placement.Credits;
            change.Problem = placement.Problem;
            return placement;
        }

        /// <summary>Why each piece may not be built, whatever it costs, or an empty string. Limits count along the list.</summary>
        private List<string> FindRefusals(CampaignProfile profile, List<BlueprintPiece> pieces)
        {
            var trial = profile.Clone();
            return pieces.Select(piece =>
            {
                var refusal = _catalog.Furniture?.Find(piece.TypeId) == null ? "UNKNOWN" : _building.FindLimitRefusal(trial, piece.TypeId);
                if (refusal.Length == 0)
                    trial.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { TypeId = piece.TypeId, FurnitureId = "trial/" + trial.Hideout.BuiltFurniture.Count });
                return refusal;
            }).ToList();
        }

        /// <summary>The price of a room that stands on its own, with the furniture that is allowed now.</summary>
        public List<KeyValuePair<string, int>> Quote(CampaignProfile profile, RoomBlueprint room, bool furnished, out int credits, out int pieces)
        {
            var allowed = furnished ? room.Pieces.Zip(FindRefusals(profile, room.Pieces), (p, r) => r.Length == 0 ? _catalog.Furniture.Find(p.TypeId) : null).Where(d => d != null).ToList()
                : new List<FurnitureDefinition>();
            credits = allowed.Sum(d => Math.Max(0, d.Credits));
            pieces = allowed.Count;
            return HideoutStructurePolicy.Compare(_catalog.Furniture, null, new HideoutPlan(), new HideoutPlanGrid(room.ToPlan()), new List<PlanObstacle>()).Cost
                .Concat(allowed.SelectMany(HideoutBuildPolicy.Materials)).GroupBy(m => m.Key, StringComparer.Ordinal).Select(g => new KeyValuePair<string, int>(g.Key, g.Sum(m => m.Value))).ToList();
        }

        public TradeResult Build(RoomBlueprint blueprint, int x, int z, int quarters, bool furnished, IEnumerable<PlanObstacle> scenery = null)
        {
            var profile = _store.Current;
            if (blueprint == null || profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : "Building is closed while a raid or siege is unresolved.");
            var placement = Preview(profile, blueprint, x, z, quarters, furnished, scenery);
            if (placement.Problem.Length > 0)
                return ProfileTransaction.Fail(profile, "Blocked: " + placement.Problem + ".");
            return placement.OnlyFurniture ? _building.CopyGroup(placement.Spots)
                : _structure.Apply(placement.Edit, placement.Obstacles, updated => _building.AddTo(updated, placement.Spots));
        }
    }
}
