using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>What a number of tiles costs together. Parts of a batch are charged as a whole one.</summary>
    public sealed class StructurePrice
    {
        public int Per { get; set; } = 1;
        public List<RecipeIngredientSpec> Materials { get; set; } = new List<RecipeIngredientSpec>();
    }

    /// <summary>A floor the player can choose. Its place in the list is what the plan saves, so new ones go to the end.</summary>
    public sealed class FloorStyle
    {
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>Empty for the boards of the house.</summary>
        public string Prefab { get; set; } = string.Empty;
        /// <summary>A picture that comes with the mod and repeats, instead of a native one.</summary>
        public string Image { get; set; } = string.Empty;
        /// <summary>The part of the native picture to repeat, from 0 to 1: x0, z0, x1, z1. Empty for all of it.</summary>
        public List<float> Crop { get; set; } = new List<float>();
        /// <summary>World units that the picture covers before it repeats. 0 keeps the native size.</summary>
        public float Size { get; set; }
        public List<float> Tint { get; set; } = new List<float>();
        public StructurePrice Price { get; set; } = new StructurePrice();
        /// <summary>Upgrade levels, all together, from which on it can be laid.</summary>
        public int UpgradeLevels { get; set; }
    }

    /// <summary>What a wall looks like from inside: a strip along its foot. The plan saves its place in the list as well.</summary>
    public sealed class WallFinish
    {
        public string DisplayName { get; set; } = string.Empty;
        /// <summary>A picture that repeats along the wall, with the wall at its top. Empty for the bare wall.</summary>
        public string Image { get; set; } = string.Empty;
        /// <summary>World units along the wall before it repeats.</summary>
        public float Length { get; set; } = 256f;
        public float Depth { get; set; } = 18f;
        /// <summary>For tiles of wall, seen from one side.</summary>
        public StructurePrice Price { get; set; } = new StructurePrice();
        public int UpgradeLevels { get; set; }
    }

    public sealed class StructureConfig
    {
        public int MaxFloor { get; set; } = 600;
        /// <summary>How many grid lines the plan may reach from the origin.</summary>
        public int MaxLine { get; set; } = 26;
        public int MinRoomSide { get; set; } = 3;
        /// <summary>Barricades may stand this far from the outermost wall.</summary>
        public float YardMargin { get; set; } = 450f;
        public int RefundPercent { get; set; } = 50;
        public StructurePrice Floor { get; set; } = new StructurePrice();
        public StructurePrice Wall { get; set; } = new StructurePrice();
        public StructurePrice DoorSmall { get; set; } = new StructurePrice();
        public StructurePrice Door { get; set; } = new StructurePrice();
        public StructurePrice Window { get; set; } = new StructurePrice();
        /// <summary>Native things that only walls and rooms have to keep away from.</summary>
        public List<ReservedFloor> Scenery { get; set; } = new List<ReservedFloor>();
        public List<FloorStyle> FloorStyles { get; set; } = new List<FloorStyle>();
        public List<WallFinish> WallFinishes { get; set; } = new List<WallFinish>();
        /// <summary>Ways into the main house, however small it is.</summary>
        public int MinPerimeterOpenings { get; set; } = 5;
        /// <summary>One way in for each of these many edges of outer wall.</summary>
        public int MaxEdgesPerOpening { get; set; } = 12;
        /// <summary>Edges of outer wall in a row without a way in.</summary>
        public int MaxSolidPerimeterSpan { get; set; } = 12;
        /// <summary>A side of the main house with this many edges needs a way in.</summary>
        public int MinSideEdgesForOpening { get; set; } = 6;
        /// <summary>Two ways into a room through the same wall have to be this far apart.</summary>
        public int MinSameWallFlankGap { get; set; } = 5;
        /// <summary>How much longer than the direct way from the edge of the yard the way to an opening may be.</summary>
        public float MaxApproachDetourRatio { get; set; } = 2.5f;
        public bool RequireTwoWayRooms { get; set; } = true;
        public bool RequireFloorForWalls { get; set; } = true;
    }

    public enum HideoutPlanTool
    {
        /// <summary>Floor and walls around it, X0 Z0 to X1 Z1.</summary>
        Room,
        /// <summary>Floor without walls. Over existing floor it only changes the style.</summary>
        Floor,
        /// <summary>The style of a whole room, up to its walls and doors, from the cell X0, Z0.</summary>
        FloorRoom,
        /// <summary>The finish of all walls of the room around the cell X0, Z0, in Style.</summary>
        Finish,
        /// <summary>Along Line, from From, Length edges.</summary>
        Wall,
        SmallDoor,
        Door,
        Window,
        DemolishArea,
        DemolishWall,
        DemolishOpening,
        /// <summary>A room that comes with its own plan. It is put over what is there and takes nothing away.</summary>
        Blueprint
    }

    /// <summary>One stroke of the builder. Areas are inclusive cells in any order.</summary>
    public sealed class HideoutPlanEdit
    {
        public HideoutPlanTool Tool { get; set; }
        public int X0 { get; set; }
        public int Z0 { get; set; }
        public int X1 { get; set; }
        public int Z1 { get; set; }
        public bool Vertical { get; set; }
        public int Line { get; set; }
        public int From { get; set; }
        public int Length { get; set; } = 1;
        public bool Flip { get; set; }
        public int Style { get; set; }
        /// <summary>For blueprints, where it goes.</summary>
        public HideoutPlan Stamp { get; set; }
    }

    /// <summary>Something that stands in the hideout and that no wall may cross.</summary>
    public sealed class PlanObstacle
    {
        public string Label { get; set; } = string.Empty;
        public float X0 { get; set; }
        public float Z0 { get; set; }
        public float X1 { get; set; }
        public float Z1 { get; set; }
        /// <summary>The floor below it cannot be taken away.</summary>
        public bool NeedsFloor { get; set; }
        /// <summary>It hangs on a wall, which cannot be taken away.</summary>
        public bool OnWall { get; set; }
        /// <summary>Floor may be laid below it.</summary>
        public bool Movable { get; set; }
        /// <summary>Other furniture may stand on it.</summary>
        public bool Flat { get; set; }
        /// <summary>It comes with the stroke, so that only a door has to keep clear of it.</summary>
        internal bool OnlyDoors { get; set; }

        internal bool Overlaps(float x0, float z0, float x1, float z1)
        {
            return X0 < x1 && X1 > x0 && Z0 < z1 && Z1 > z0;
        }
    }

    /// <summary>What a stroke would do and cost. It cannot be built while there is a problem.</summary>
    public sealed class HideoutPlanChange
    {
        public HideoutPlan Before { get; set; }
        public HideoutPlan After { get; set; }
        public string Problem { get; set; } = string.Empty;
        public int FloorAdded { get; set; }
        public int FloorRemoved { get; set; }
        public int WallsAdded { get; set; }
        public int WallsRemoved { get; set; }
        public int OpeningsAdded { get; set; }
        public int OpeningsRemoved { get; set; }
        /// <summary>The plan needed a door that the player did not draw.</summary>
        public bool DoorIncluded { get; set; }
        public List<KeyValuePair<string, int>> Cost { get; set; } = new List<KeyValuePair<string, int>>();
        public List<KeyValuePair<string, int>> Refund { get; set; } = new List<KeyValuePair<string, int>>();
    }

    /// <summary>Pure rules for rooms, walls, doors and windows.</summary>
    public static class HideoutStructurePolicy
    {
        internal const float Tolerance = 2f;
        internal const string NoDoorPlace = "NO PLACE FOR A DOOR";
        internal const string NothingToChange = "NOTHING TO CHANGE";
        private const float InnerHalf = HideoutPlanSurface.InnerArt;
        private const float OuterHalf = HideoutPlanSurface.OuterArt;
        private const float InnerWallPlacement = 4f;
        private const float OuterWallPlacement = 12f;

        private static readonly string[] LooseLabels = { "DOOR", "PASSAGE" };

        public static HideoutPlan PlanOf(CampaignProfile profile)
        {
            return profile?.Hideout?.Plan ?? HideoutPlan.Default;
        }

        /// <summary>The floor that has to stay free in front of and behind a door.</summary>
        public static ReservedFloor DoorSpace(HideoutPlanOpening opening)
        {
            var from = HideoutPlanGrid.ToWorld(opening.Start) + 33f;
            var to = HideoutPlanGrid.ToWorld(opening.Start + HideoutPlanGrid.OpeningEdges) - 33f;
            var line = HideoutPlanGrid.ToWorld(opening.Line);
            const float depth = 54f;
            return opening.Vertical
                ? new ReservedFloor { Label = "DOOR", X0 = line - depth, X1 = line + depth, Z0 = from, Z1 = to }
                : new ReservedFloor { Label = "DOOR", X0 = from, X1 = to, Z0 = line - depth, Z1 = line + depth };
        }

        public static float HalfThickness(HideoutPlanGrid grid, bool vertical, int line, int at)
        {
            return grid.IsInnerWall(vertical, line, at) ? InnerHalf : OuterHalf;
        }

        /// <summary>The outermost walls in world units, widened by a margin: x0, z0, x1, z1.</summary>
        public static float[] WorldBounds(HideoutPlanGrid grid, float margin)
        {
            var b = grid.Bounds();
            return new[]
            {
                HideoutPlanGrid.ToWorld(b[0]) - margin, HideoutPlanGrid.ToWorld(b[1]) - margin,
                HideoutPlanGrid.ToWorld(b[2]) + margin, HideoutPlanGrid.ToWorld(b[3]) + margin
            };
        }

        /// <summary>Everything the campaign knows to stand in the hideout.</summary>
        public static List<PlanObstacle> Obstacles(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            var found = new List<PlanObstacle>();
            foreach (var r in (config?.Reserved ?? new List<ReservedFloor>()).Concat(config?.Structure?.Scenery ?? new List<ReservedFloor>()))
            {
                // One that has been moved is where the scene has it.
                if (r != null && !LooseLabels.Contains(r.Label) && (r.MachineId.Length == 0 || !HasMoved(profile, r.MachineId)))
                    found.Add(new PlanObstacle { Label = r.Label, X0 = r.X0, Z0 = r.Z0, X1 = r.X1, Z1 = r.Z1 });
            }
            var moved = profile?.Hideout?.MovedFurniture ?? new List<HideoutFurniturePlacementRecord>();
            foreach (var record in profile?.Hideout?.BuiltFurniture ?? new List<HideoutBuiltFurnitureRecord>())
            {
                var definition = config?.Find(record?.TypeId);
                if (definition == null)
                    continue;
                var spot = moved.Find(m => m != null && string.Equals(m.FurnitureId, record.FurnitureId, StringComparison.OrdinalIgnoreCase));
                float x = spot?.WorldX ?? record.WorldX, z = spot?.WorldZ ?? record.WorldZ;
                var angle = (spot?.RotationY ?? record.RotationY) * Math.PI / 180.0;
                double cos = Math.Abs(Math.Cos(angle)), sin = Math.Abs(Math.Sin(angle));
                var halfX = (float)(definition.Width * cos + definition.Depth * sin) / 2f;
                var halfZ = (float)(definition.Width * sin + definition.Depth * cos) / 2f;
                found.Add(new PlanObstacle
                {
                    Label = HideoutBuildPolicy.LabelOf(config, record), X0 = x - halfX, X1 = x + halfX, Z0 = z - halfZ, Z1 = z + halfZ,
                    NeedsFloor = !HideoutBuildPolicy.StandsOutdoors(definition), OnWall = definition.NeedsWall, Flat = definition.Flat
                });
            }
            foreach (var trap in profile?.Hideout?.PlacedTraps ?? new List<HideoutTrapRecord>())
            {
                if (trap != null)
                    found.Add(new PlanObstacle { Label = "TRAP", X0 = trap.WorldX - 16f, X1 = trap.WorldX + 16f, Z0 = trap.WorldZ - 16f, Z1 = trap.WorldZ + 16f });
            }
            found.AddRange(HideoutMessPolicy.Reserved(profile)
                .Select(r => new PlanObstacle { Label = r.Label, X0 = r.X0, Z0 = r.Z0, X1 = r.X1, Z1 = r.Z1, NeedsFloor = true }));
            return found;
        }

        private static bool HasMoved(CampaignProfile profile, string furnitureId)
        {
            return profile?.Hideout?.MovedFurniture?.Exists(m => m != null && string.Equals(m.FurnitureId, furnitureId, StringComparison.OrdinalIgnoreCase)) == true;
        }

        /// <summary>Why this floor cannot be laid yet, or an empty string.</summary>
        public static string FindStyleRefusal(FurnitureCatalogConfig config, CampaignProfile profile, int style)
        {
            var needed = config?.Structure?.FloorStyles?.ElementAtOrDefault(style)?.UpgradeLevels ?? 0;
            var levels = HideoutVisualPolicy.TotalLevels(profile?.Upgrades);
            return levels < needed ? "UPGRADES " + levels + "/" + needed : string.Empty;
        }

        public static string FindFinishRefusal(FurnitureCatalogConfig config, CampaignProfile profile, int finish)
        {
            var needed = config?.Structure?.WallFinishes?.ElementAtOrDefault(finish)?.UpgradeLevels ?? 0;
            var levels = HideoutVisualPolicy.TotalLevels(profile?.Upgrades);
            return levels < needed ? "UPGRADES " + levels + "/" + needed : string.Empty;
        }

        /// <summary>The result of one stroke, without looking at what the player owns.</summary>
        public static HideoutPlanChange Preview(FurnitureCatalogConfig config, CampaignProfile profile, HideoutPlanEdit edit, IEnumerable<PlanObstacle> scenery = null)
        {
            var rules = config?.Structure ?? new StructureConfig();
            var before = PlanOf(profile);
            var grid = new HideoutPlanGrid(before);
            var obstacles = Obstacles(config, profile);
            if (scenery != null)
                obstacles.AddRange(scenery.Where(o => o != null));

            var problem = edit.Tool == HideoutPlanTool.Room || edit.Tool == HideoutPlanTool.Floor || edit.Tool == HideoutPlanTool.FloorRoom ? FindStyleRefusal(config, profile, edit.Style)
                : edit.Tool == HideoutPlanTool.Finish ? FindFinishRefusal(config, profile, edit.Style) : string.Empty;
            if (problem.Length == 0)
                problem = Draw(rules, grid, edit, obstacles);
            if (problem.Length == 0 && HideoutMessPolicy.Of(profile).SelectMany(m => HideoutMessPolicy.CellsUnder(m.X, m.Z))
                .Any(c => grid.HasFloor(c[0], c[1]) && new HideoutPlanGrid(before).StyleAt(c[0], c[1]) != grid.StyleAt(c[0], c[1])))
                problem = HideoutMessPolicy.CleanFirst;
            var included = false;
            if (problem.Length == 0 && grid.HasSealedArea)
            {
                if (edit.Tool == HideoutPlanTool.DemolishOpening || edit.Tool == HideoutPlanTool.Window)
                    problem = "LAST DOOR OF THE ROOM";
                else if (grid.AddMissingDoors(o => BlockerOf(DoorSpace(o), obstacles) == null))
                    included = true;
                else
                    problem = NoDoorPlace;
            }
            var change = Compare(config, profile, before, grid, obstacles.Where(o => !o.OnlyDoors).ToList());
            change.DoorIncluded = included;
            if (problem.Length > 0)
                change.Problem = problem;
            else if (change.Problem.Length == 0 && change.FloorAdded + change.FloorRemoved + change.WallsAdded + change.WallsRemoved + change.OpeningsAdded
                + change.OpeningsRemoved == 0 && change.Cost.Count == 0 && !IsOtherStyle(before, grid) && !IsOtherOpening(before, grid))
                change.Problem = NothingToChange;
            return change;
        }

        private static bool IsOtherStyle(HideoutPlan before, HideoutPlanGrid after)
        {
            var old = new HideoutPlanGrid(before);
            return after.Cells().Any(c => old.HasFloor(c[0], c[1]) && (old.StyleAt(c[0], c[1]) != c[2] || old.FinishAt(c[0], c[1]) != after.FinishAt(c[0], c[1])));
        }

        private static bool IsOtherOpening(HideoutPlan before, HideoutPlanGrid after)
        {
            return !new HashSet<string>(before.Openings.Select(HideoutPlanGeometry.FixtureId)).SetEquals(after.Openings.Select(HideoutPlanGeometry.FixtureId));
        }

        /// <summary>Puts the stroke on the grid. Returns why that does not work, or an empty string.</summary>
        private static string Draw(StructureConfig rules, HideoutPlanGrid grid, HideoutPlanEdit edit, List<PlanObstacle> obstacles)
        {
            int x0 = Math.Min(edit.X0, edit.X1), x1 = Math.Max(edit.X0, edit.X1), z0 = Math.Min(edit.Z0, edit.Z1), z1 = Math.Max(edit.Z0, edit.Z1);
            var limit = Math.Min(rules.MaxLine, HideoutPlanGrid.HardLimit);
            if (edit.Tool == HideoutPlanTool.Blueprint)
                return Stamp(rules, grid, edit.Stamp, limit, obstacles);
            var area = edit.Tool == HideoutPlanTool.Room || edit.Tool == HideoutPlanTool.Floor || edit.Tool == HideoutPlanTool.FloorRoom || edit.Tool == HideoutPlanTool.Finish
                || edit.Tool == HideoutPlanTool.DemolishArea;
            if (area ? x0 < -limit || x1 >= limit || z0 < -limit || z1 >= limit
                : Math.Abs(edit.Line) > limit || edit.From < -limit || edit.Length < 1 || edit.Length > 2 * limit || edit.From + edit.Length > limit)
                return "TOO FAR OUT";

            switch (edit.Tool)
            {
                case HideoutPlanTool.Room:
                    if (x1 - x0 + 1 < rules.MinRoomSide || z1 - z0 + 1 < rules.MinRoomSide)
                        return "MIN " + rules.MinRoomSide + "x" + rules.MinRoomSide;
                    grid.AddRoom(x0, z0, x1, z1, StyleIn(rules, edit.Style));
                    break;
                case HideoutPlanTool.Floor:
                    for (var x = x0; x <= x1; x++)
                    {
                        for (var z = z0; z <= z1; z++)
                            grid.SetFloor(x, z, StyleIn(rules, edit.Style));
                    }
                    break;
                case HideoutPlanTool.FloorRoom:
                    if (!grid.HasFloor(edit.X0, edit.Z0))
                        return "NO ROOM HERE";
                    foreach (var cell in grid.RoomAt(edit.X0, edit.Z0))
                        grid.SetFloor(cell[0], cell[1], StyleIn(rules, edit.Style));
                    break;
                case HideoutPlanTool.Finish:
                    if (!grid.HasFloor(edit.X0, edit.Z0))
                        return "NO ROOM HERE";
                    foreach (var cell in grid.RoomAt(edit.X0, edit.Z0))
                        grid.SetFinish(cell[0], cell[1], Math.Max(0, Math.Min(edit.Style, (rules.WallFinishes?.Count ?? 0) - 1)));
                    break;
                case HideoutPlanTool.Wall:
                    for (var at = edit.From; rules.RequireFloorForWalls && at < edit.From + edit.Length; at++)
                    {
                        if (grid.HasWall(edit.Vertical, edit.Line, at))
                            continue;
                        var hasFloor = edit.Vertical
                            ? grid.HasFloor(edit.Line - 1, at) || grid.HasFloor(edit.Line, at)
                            : grid.HasFloor(at, edit.Line - 1) || grid.HasFloor(at, edit.Line);
                        if (!hasFloor)
                            return "NEEDS FLOOR";
                    }
                    grid.AddWall(edit.Vertical, edit.Line, edit.From, edit.Length);
                    break;
                case HideoutPlanTool.SmallDoor:
                case HideoutPlanTool.Door:
                case HideoutPlanTool.Window:
                    return Hang(grid, edit, obstacles);
                case HideoutPlanTool.DemolishArea:
                    DemolishArea(grid, x0, z0, x1, z1);
                    break;
                case HideoutPlanTool.DemolishWall:
                    for (var i = 0; i < edit.Length; i++)
                        grid.RemoveWall(edit.Vertical, edit.Line, edit.From + i);
                    break;
                case HideoutPlanTool.DemolishOpening:
                    grid.Openings.Remove(grid.OpeningAt(edit.Vertical, edit.Line, edit.From));
                    break;
            }
            return grid.FloorCount > rules.MaxFloor ? "MAX " + rules.MaxFloor + " FLOOR TILES" : string.Empty;
        }

        private static string Stamp(StructureConfig rules, HideoutPlanGrid grid, HideoutPlan plan, int limit, List<PlanObstacle> obstacles)
        {
            if (plan == null)
                return NothingToChange;
            var room = new HideoutPlanGrid(plan);
            var bounds = room.Bounds();
            if (bounds[0] < -limit || bounds[1] < -limit || bounds[2] > limit || bounds[3] > limit)
                return "TOO FAR OUT";
            foreach (var cell in room.Cells().Where(c => !grid.HasFloor(c[0], c[1])))
            {
                grid.SetFloor(cell[0], cell[1], StyleIn(rules, cell[2]));
                grid.SetFinish(cell[0], cell[1], Math.Min(room.FinishAt(cell[0], cell[1]), Math.Max(0, (rules.WallFinishes?.Count ?? 0) - 1)));
            }
            foreach (var vertical in new[] { false, true })
            {
                foreach (var edge in room.Edges(vertical))
                    grid.AddWall(vertical, edge[0], edge[1], 1);
            }
            // Where the house has a door or window already, that one stays.
            foreach (var opening in room.Openings.Where(o => grid.FindOpeningError(o).Length == 0
                && (o.Kind == HideoutPlanOpening.KindWindow || BlockerOf(DoorSpace(o), obstacles) == null)))
                grid.Openings.Add(opening);
            return grid.FloorCount > rules.MaxFloor ? "MAX " + rules.MaxFloor + " FLOOR TILES" : string.Empty;
        }

        private static int StyleIn(StructureConfig rules, int style)
        {
            return Math.Max(0, Math.Min(style, (rules.FloorStyles?.Count ?? 0) - 1));
        }

        private static string Hang(HideoutPlanGrid grid, HideoutPlanEdit edit, List<PlanObstacle> obstacles)
        {
            var kind = edit.Tool == HideoutPlanTool.Window ? HideoutPlanOpening.KindWindow
                : edit.Tool == HideoutPlanTool.Door ? HideoutPlanOpening.KindDoor : HideoutPlanOpening.KindSmallDoor;
            var opening = new HideoutPlanOpening { Kind = kind, Vertical = edit.Vertical, Line = edit.Line, Start = edit.From, Flip = edit.Flip };
            // In exactly the same place it takes over.
            var old = grid.OpeningAt(edit.Vertical, edit.Line, edit.From);
            if (old != null && old.Start == edit.From)
                grid.Openings.Remove(old);
            grid.Openings.Add(opening);
            var error = grid.FindOpeningError(opening);
            if (error.Length > 0 || kind == HideoutPlanOpening.KindWindow)
                return error;
            return BlockerOf(DoorSpace(opening), obstacles)?.Label ?? string.Empty;
        }

        private static PlanObstacle BlockerOf(ReservedFloor space, List<PlanObstacle> obstacles)
        {
            return obstacles.Find(o => !o.OnWall && o.Overlaps(space.X0 + Tolerance, space.Z0 + Tolerance, space.X1 - Tolerance, space.Z1 - Tolerance));
        }

        /// <summary>Floor and inner walls go, and outer walls that nothing is left behind of. The house itself keeps its floor.</summary>
        private static void DemolishArea(HideoutPlanGrid grid, int x0, int z0, int x1, int z1)
        {
            for (var x = x0; x <= x1; x++)
            {
                for (var z = z0; z <= z1; z++)
                {
                    if (!HideoutPlanGrid.IsFoundation(x, z))
                        grid.RemoveFloor(x, z);
                }
            }
            for (var x = x0; x <= x1 + 1; x++)
            {
                for (var z = z0; z <= z1; z++)
                {
                    if (x > x0 && x <= x1 || !grid.HasFloor(x - 1, z) && !grid.HasFloor(x, z))
                        grid.RemoveWall(true, x, z);
                }
            }
            for (var z = z0; z <= z1 + 1; z++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    if (z > z0 && z <= z1 || !grid.HasFloor(x, z - 1) && !grid.HasFloor(x, z))
                        grid.RemoveWall(false, z, x);
                }
            }
        }

        /// <summary>The way from one plan to another: price, refund and what stands in the way.</summary>
        internal static HideoutPlanChange Compare(FurnitureCatalogConfig config, CampaignProfile profile, HideoutPlan before, HideoutPlanGrid after, List<PlanObstacle> obstacles)
        {
            var rules = config?.Structure ?? new StructureConfig();
            var old = new HideoutPlanGrid(before);
            var change = new HideoutPlanChange { Before = before, After = after.ToPlan() };
            var cost = new Dictionary<string, int>(StringComparer.Ordinal);
            var refund = new Dictionary<string, int>(StringComparer.Ordinal);

            var newFloor = after.Cells().Where(c => !old.HasFloor(c[0], c[1])).ToList();
            var goneFloor = old.Cells().Where(c => !after.HasFloor(c[0], c[1])).ToList();
            change.FloorAdded = newFloor.Count;
            change.FloorRemoved = goneFloor.Count;
            Charge(cost, rules.Floor, newFloor.Count);
            Repay(refund, rules.Floor, goneFloor.Count, rules.RefundPercent);
            // The look is paid on top of the floor. The first style is free.
            foreach (var style in after.Cells().Where(c => !old.HasFloor(c[0], c[1]) || old.StyleAt(c[0], c[1]) != c[2]).GroupBy(c => c[2]))
                Charge(cost, (rules.FloorStyles ?? new List<FloorStyle>()).ElementAtOrDefault(style.Key)?.Price, style.Count());
            foreach (var finish in after.Cells().Where(c => old.FinishAt(c[0], c[1]) != after.FinishAt(c[0], c[1])).GroupBy(c => after.FinishAt(c[0], c[1])))
                Charge(cost, (rules.WallFinishes ?? new List<WallFinish>()).ElementAtOrDefault(finish.Key)?.Price, finish.Sum(c => after.WallsAround(c[0], c[1])));

            foreach (var vertical in new[] { false, true })
            {
                foreach (var edge in after.Edges(vertical).Where(e => !old.HasWall(vertical, e[0], e[1])))
                {
                    change.WallsAdded++;
                    if (change.Problem.Length == 0)
                        change.Problem = WallBlocker(vertical, edge[0], edge[1], obstacles);
                }
                foreach (var edge in old.Edges(vertical).Where(e => !after.HasWall(vertical, e[0], e[1])))
                {
                    change.WallsRemoved++;
                    if (change.Problem.Length == 0)
                        change.Problem = HangsOn(vertical, edge[0], edge[1], obstacles);
                }
            }
            Charge(cost, rules.Wall, change.WallsAdded);
            Repay(refund, rules.Wall, change.WallsRemoved, rules.RefundPercent);

            foreach (var kind in new[] { HideoutPlanOpening.KindDoor, HideoutPlanOpening.KindSmallDoor, HideoutPlanOpening.KindWindow })
            {
                var price = kind == HideoutPlanOpening.KindDoor ? rules.Door : kind == HideoutPlanOpening.KindWindow ? rules.Window : rules.DoorSmall;
                var had = new HashSet<string>(before.Openings.Where(o => o.Kind == kind).Select(SpotOf));
                var has = new HashSet<string>(after.Openings.Where(o => o.Kind == kind).Select(SpotOf));
                var added = has.Count(s => !had.Contains(s));
                var removed = had.Count(s => !has.Contains(s));
                change.OpeningsAdded += added;
                change.OpeningsRemoved += removed;
                Charge(cost, price, added);
                Repay(refund, price, removed, rules.RefundPercent);
            }
            change.Cost = cost.Where(m => m.Value > 0).ToList();
            change.Refund = refund.Where(m => m.Value > 0).ToList();

            if (change.Problem.Length > 0)
                return change;
            var broken = after.Openings.FirstOrDefault(o => after.FindOpeningError(o).Length > 0);
            if (broken != null)
                change.Problem = broken.Kind == HideoutPlanOpening.KindWindow ? "WINDOW" : "DOOR";
            else if (GoneFixtures(change).Any(id => HideoutFortificationCatalog.ResolveEffective(profile?.Hideout, id)?.Barricaded == true))
                change.Problem = "BARRICADED";
            else
                change.Problem = goneFloor.Select(c => StandsOn(c[0], c[1], obstacles, o => o.NeedsFloor))
                    .Concat(newFloor.Select(c => StandsOn(c[0], c[1], obstacles, o => !o.NeedsFloor && !o.OnWall && !o.Movable)))
                    .FirstOrDefault(l => l.Length > 0) ?? string.Empty;
            return change;
        }

        /// <summary>Fixtures of the old plan that the new one does not have.</summary>
        internal static List<string> GoneFixtures(HideoutPlanChange change)
        {
            return change.Before.Openings.Select(HideoutPlanGeometry.FixtureId).Except(change.After.Openings.Select(HideoutPlanGeometry.FixtureId)).ToList();
        }

        private static string SpotOf(HideoutPlanOpening opening)
        {
            return (opening.Vertical ? "v" : "h") + opening.Line + ":" + opening.Start;
        }

        private static string WallBlocker(bool vertical, int line, int at, List<PlanObstacle> obstacles)
        {
            WallBox(vertical, line, at, InnerHalf - Tolerance, out var x0, out var z0, out var x1, out var z1);
            return obstacles.Find(o => o.Overlaps(x0, z0, x1, z1))?.Label ?? string.Empty;
        }

        private static string HangsOn(bool vertical, int line, int at, List<PlanObstacle> obstacles)
        {
            WallBox(vertical, line, at, OuterHalf + 10f, out var x0, out var z0, out var x1, out var z1);
            return obstacles.Find(o => o.OnWall && o.Overlaps(x0, z0, x1, z1))?.Label ?? string.Empty;
        }

        private static string StandsOn(int x, int z, List<PlanObstacle> obstacles, Func<PlanObstacle, bool> counts)
        {
            float x0 = HideoutPlanGrid.ToWorld(x), z0 = HideoutPlanGrid.ToWorld(z);
            return obstacles.Find(o => counts(o) && o.Overlaps(x0 + Tolerance, z0 + Tolerance, x0 + HideoutPlanGrid.CellSize - Tolerance, z0 + HideoutPlanGrid.CellSize - Tolerance))
                ?.Label ?? string.Empty;
        }

        private static void WallBox(bool vertical, int line, int at, float half, out float x0, out float z0, out float x1, out float z1)
        {
            float across = HideoutPlanGrid.ToWorld(line), along = HideoutPlanGrid.ToWorld(at);
            x0 = vertical ? across - half : along;
            x1 = vertical ? across + half : along + HideoutPlanGrid.CellSize;
            z0 = vertical ? along : across - half;
            z1 = vertical ? along + HideoutPlanGrid.CellSize : across + half;
        }

        /// <summary>The walls near a spot as boxes. Placement checks use a thinner margin so furniture can sit snug against walls.</summary>
        internal static IEnumerable<ReservedFloor> WallsNear(HideoutPlanGrid grid, float x, float z, float reach, bool forSnap = false)
        {
            int xa = HideoutPlanGrid.ToCell(x - reach) - 1, xb = HideoutPlanGrid.ToCell(x + reach) + 1;
            int za = HideoutPlanGrid.ToCell(z - reach) - 1, zb = HideoutPlanGrid.ToCell(z + reach) + 1;
            foreach (var vertical in new[] { false, true })
            {
                for (var line = vertical ? xa : za; line <= (vertical ? xb : zb); line++)
                {
                    for (var at = vertical ? za : xa; at <= (vertical ? zb : xb); at++)
                    {
                        if (!grid.HasWall(vertical, line, at))
                            continue;
                        var half = forSnap
                            ? (grid.IsInnerWall(vertical, line, at) ? InnerHalf - 2f : OuterHalf - 4f)
                            : (grid.IsInnerWall(vertical, line, at) ? InnerWallPlacement : OuterWallPlacement);
                        WallBox(vertical, line, at, half, out var x0, out var z0, out var x1, out var z1);
                        yield return new ReservedFloor { Label = "WALL", X0 = x0, Z0 = z0, X1 = x1, Z1 = z1 };
                    }
                }
            }
        }

        private static void Charge(Dictionary<string, int> total, StructurePrice price, int count)
        {
            if (price?.Materials == null || count <= 0)
                return;
            var batches = (count + Math.Max(1, price.Per) - 1) / Math.Max(1, price.Per);
            foreach (var material in price.Materials.Where(m => m != null && m.Amount > 0))
                total[material.TypeId] = (total.TryGetValue(material.TypeId, out var had) ? had : 0) + batches * material.Amount;
        }

        private static void Repay(Dictionary<string, int> total, StructurePrice price, int count, int percent)
        {
            if (price?.Materials == null || count <= 0)
                return;
            foreach (var material in price.Materials.Where(m => m != null && m.Amount > 0))
                total[material.TypeId] = (total.TryGetValue(material.TypeId, out var had) ? had : 0)
                    + (int)((long)count * material.Amount * Math.Max(0, Math.Min(100, percent)) / (100L * Math.Max(1, price.Per)));
        }
    }

    /// <summary>Changes the floor plan. Each stroke is one atomic write, and the last ones can be taken back at full price.</summary>
    public sealed class HideoutStructureService
    {
        public const int MaxUndo = 40;
        private const string BusyMessage = "Building is closed while a raid or siege is unresolved.";

        private sealed class Step
        {
            public HideoutPlanChange Change;
            public List<HideoutFortificationRecord> Fixtures;
        }

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;
        private readonly List<Step> _steps = new List<Step>();

        public HideoutStructureService(ICampaignStore store, ContentCatalog catalog)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public HideoutPlanChange Preview(CampaignProfile profile, HideoutPlanEdit edit, IEnumerable<PlanObstacle> scenery = null)
        {
            return HideoutStructurePolicy.Preview(_catalog.Furniture, profile, edit, scenery);
        }

        /// <summary>Why the player cannot pay for it now, or an empty string.</summary>
        public string FindMissing(CampaignProfile profile, HideoutPlanChange change)
        {
            var missing = change.Cost.Select(m => new { m.Key, m.Value, Owned = ProfileTransaction.CountOwned(profile?.HomeInventory, m.Key, _catalog) })
                .Where(m => m.Owned < m.Value).Select(m => $"{_catalog.FindItem(m.Key)?.DisplayName ?? m.Key} {m.Owned}/{m.Value}").ToArray();
            return missing.Length > 0 ? "Missing materials: " + string.Join(", ", missing) + "." : string.Empty;
        }

        /// <param name="finish">Changes more in the same write. Returns why that does not work, or an empty string.</param>
        public TradeResult Apply(HideoutPlanEdit edit, IEnumerable<PlanObstacle> scenery = null, Func<CampaignProfile, string> finish = null)
        {
            var profile = _store.Current;
            if (edit == null || profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            var change = Preview(profile, edit, scenery);
            if (change.Problem.Length > 0)
                return ProfileTransaction.Fail(profile, "Blocked: " + change.Problem + ".");
            var missing = FindMissing(profile, change);
            if (missing.Length > 0)
                return ProfileTransaction.Fail(profile, missing);

            return Build(profile, change, "Built.", finish);
        }

        public HideoutOpeningReport Analyze(CampaignProfile profile)
        {
            return HideoutOpeningPolicy.Analyze(_catalog.Furniture, profile);
        }

        /// <summary>Cuts the windows that the rules for openings ask for, as one stroke that can be undone.</summary>
        public TradeResult AutoFixOpenings(IEnumerable<PlanObstacle> scenery = null)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            var before = HideoutStructurePolicy.PlanOf(profile);
            var grid = new HideoutPlanGrid(before);
            var compliant = HideoutOpeningPolicy.AutoFix(_catalog.Furniture?.Structure, grid);
            if (SamePlan(before, grid.ToPlan()))
                return ProfileTransaction.Fail(profile, compliant ? "Base openings already valid." : "No valid opening spot found.");
            var obstacles = HideoutStructurePolicy.Obstacles(_catalog.Furniture, profile);
            if (scenery != null)
                obstacles.AddRange(scenery.Where(o => o != null));
            var change = HideoutStructurePolicy.Compare(_catalog.Furniture, profile, before, grid, obstacles);
            if (change.Problem.Length > 0)
                return ProfileTransaction.Fail(profile, "Blocked: " + change.Problem + ".");
            var missing = FindMissing(profile, change);
            if (missing.Length > 0)
                return ProfileTransaction.Fail(profile, missing);
            return Build(profile, change, compliant ? "Auto-opened." : "Partial auto-open. Edit walls.");
        }

        private TradeResult Build(CampaignProfile profile, HideoutPlanChange change, string message, Func<CampaignProfile, string> finish = null)
        {
            var updated = profile.Clone();
            var gone = HideoutStructurePolicy.GoneFixtures(change);
            var step = new Step { Change = change, Fixtures = updated.Hideout.Fortifications.Where(f => gone.Contains(f.FixtureId)).ToList() };
            var result = Commit(profile, updated, change.After, gone, change.Cost, change.Refund, message, null, finish);
            if (!result.Success)
                return result;
            _steps.Add(step);
            if (_steps.Count > MaxUndo)
                _steps.RemoveAt(0);
            return result;
        }

        /// <summary>How many strokes can be taken back. Steps of another campaign or plan are forgotten.</summary>
        public int CountUndo(CampaignProfile profile)
        {
            if (_steps.Count > 0 && !SamePlan(_steps[_steps.Count - 1].Change.After, HideoutStructurePolicy.PlanOf(profile)))
                _steps.Clear();
            return _steps.Count;
        }

        /// <param name="prepare">Takes back what came with the stroke. Returns why that does not work, or an empty string.</param>
        public TradeResult Undo(IEnumerable<PlanObstacle> scenery = null, Func<CampaignProfile, string> prepare = null)
        {
            var profile = _store.Current;
            if (profile == null || profile.ActiveRun != null || profile.ActiveSiege != null)
                return ProfileTransaction.Fail(profile, profile == null ? "No campaign is loaded." : BusyMessage);
            if (CountUndo(profile) == 0)
                return ProfileTransaction.Fail(profile, "Nothing to undo.");
            var step = _steps[_steps.Count - 1];
            var updated = profile.Clone();
            var error = prepare?.Invoke(updated) ?? string.Empty;
            if (error.Length > 0)
                return ProfileTransaction.Fail(profile, error);
            var obstacles = HideoutStructurePolicy.Obstacles(_catalog.Furniture, updated);
            if (scenery != null)
                obstacles.AddRange(scenery.Where(o => o != null));
            var back = HideoutStructurePolicy.Compare(_catalog.Furniture, profile, step.Change.After, new HideoutPlanGrid(step.Change.Before), obstacles);
            if (back.Problem.Length > 0)
                return ProfileTransaction.Fail(profile, "Blocked: " + back.Problem + ".");
            back.Cost = step.Change.Refund;
            var missing = FindMissing(updated, back);
            if (missing.Length > 0)
                return ProfileTransaction.Fail(profile, missing);
            var result = Commit(profile, updated, step.Change.Before, HideoutStructurePolicy.GoneFixtures(back), step.Change.Refund, step.Change.Cost, "Undone.", step.Fixtures);
            if (result.Success)
                _steps.RemoveAt(_steps.Count - 1);
            return result;
        }

        private TradeResult Commit(CampaignProfile profile, CampaignProfile updated, HideoutPlan plan, List<string> gone,
            List<KeyValuePair<string, int>> cost, List<KeyValuePair<string, int>> refund, string message, List<HideoutFortificationRecord> restored = null,
            Func<CampaignProfile, string> finish = null)
        {
            foreach (var material in cost)
            {
                if (!ProfileTransaction.TakeOwned(updated.HomeInventory, material.Key, material.Value, _catalog))
                    return ProfileTransaction.Fail(profile, "The materials are no longer there.");
            }
            updated.Hideout.Plan = plan;
            updated.Hideout.Fortifications.RemoveAll(f => f == null || gone.Contains(f.FixtureId));
            if (restored != null)
                updated.Hideout.Fortifications.AddRange(restored.Select(f => f.Clone()));
            var error = finish?.Invoke(updated) ?? string.Empty;
            if (error.Length > 0)
                return ProfileTransaction.Fail(profile, error);
            var waiting = 0;
            foreach (var material in refund)
            {
                var item = new SerializedItem { TypeId = material.Key, Amount = material.Value, Durability = -1f };
                if (ProfileTransaction.Place(item, _catalog, updated.HomeInventory.Stash, updated.HomeInventory.PlayerInventory) <= 0)
                    continue;
                waiting += item.Amount;
                updated.OverflowItems.Add(item);
            }
            return ProfileTransaction.Commit(_store, profile, updated, message + (waiting > 0 ? $" {waiting} items waiting to be claimed." : string.Empty));
        }

        public static bool SamePlan(HideoutPlan a, HideoutPlan b)
        {
            if (ReferenceEquals(a, b))
                return true;
            bool Same(List<HideoutPlanRun> x, List<HideoutPlanRun> y) => x.Count == y.Count
                && x.Zip(y, (p, q) => p.Line == q.Line && p.Start == q.Start && p.Length == q.Length && p.Style == q.Style && p.Finish == q.Finish).All(s => s);
            return Same(a.Floor, b.Floor) && Same(a.WallsX, b.WallsX) && Same(a.WallsZ, b.WallsZ)
                && a.Openings.Select(HideoutPlanGeometry.FixtureId).SequenceEqual(b.Openings.Select(HideoutPlanGeometry.FixtureId));
        }
    }
}
