using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    public enum OpeningFacing
    {
        None = 0,
        North = 1,
        South = 2,
        East = 3,
        West = 4
    }

    public enum OpeningPlacement
    {
        /// <summary>Floor of a building on both sides, or on one with a closed yard on the other. Open porches count as outdoors.</summary>
        Interior = 0,
        MainPerimeter = 1,
        DetachedPerimeter = 2,
        /// <summary>Floor of a building on neither side.</summary>
        Freestanding = 3
    }

    /// <summary>A door or window with where it leads. Its middle edge decides.</summary>
    public sealed class TrackedOpening
    {
        public HideoutPlanOpening Opening { get; set; }
        public string FixtureId { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public bool IsDoor { get; set; }
        public bool Vertical { get; set; }
        public int Line { get; set; }
        public int Start { get; set; }
        /// <summary>The middle of its three edges.</summary>
        public float WorldX { get; set; }
        public float WorldZ { get; set; }
        public OpeningPlacement Placement { get; set; }
        public OpeningFacing Facing { get; set; }
        /// <summary>One step outside. 0, 0 unless it is on a perimeter.</summary>
        public int OutX { get; set; }
        public int OutZ { get; set; }
        /// <summary>0 is the main house, 1 and up are detached, -1 is freestanding.</summary>
        public int BuildingId { get; set; }
        /// <summary>Room on the lower side of the line, from 1. -1 without floor.</summary>
        public int RoomA { get; set; } = -1;
        /// <summary>Room on the upper side of the line, from 1. -1 without floor.</summary>
        public int RoomB { get; set; } = -1;
        /// <summary>Walls outside close it off or force a long detour.</summary>
        public bool IsShielded { get; set; }
        /// <summary>The only way to what lies behind it.</summary>
        public bool IsChokeBridge { get; set; }

        public bool IsEffectiveExterior
        {
            get { return (Placement == OpeningPlacement.MainPerimeter || Placement == OpeningPlacement.DetachedPerimeter) && !IsShielded; }
        }
    }

    public sealed class WallEdgeRef
    {
        public bool Vertical { get; set; }
        public int Line { get; set; }
        public int At { get; set; }
    }

    public sealed class PerimeterSpanViolation
    {
        public int BuildingId { get; set; }
        public int Length { get; set; }
        public int MaxAllowed { get; set; }
        public List<WallEdgeRef> Edges { get; set; } = new List<WallEdgeRef>();
        public float CenterX { get; set; }
        public float CenterZ { get; set; }
    }

    public sealed class RoomChokeViolation
    {
        public string Reason { get; set; } = string.Empty;
        public List<int[]> Cells { get; set; } = new List<int[]>();
        /// <summary>Empty if the only way is a gap in the wall, or if there is none.</summary>
        public List<TrackedOpening> ChokeOpenings { get; set; } = new List<TrackedOpening>();
        public float CenterX { get; set; }
        public float CenterZ { get; set; }
    }

    public sealed class SideOpeningStats
    {
        public OpeningFacing Facing { get; set; }
        public int ExteriorEdges { get; set; }
        public int EffectiveOpenings { get; set; }
        public bool Required { get; set; }

        public bool Satisfied
        {
            get { return !Required || EffectiveOpenings >= 1; }
        }
    }

    public sealed class BuildingOpeningSummary
    {
        public int BuildingId { get; set; }
        public bool IsMainHouse { get; set; }
        public int FloorCount { get; set; }
        public int PerimeterEdges { get; set; }
        public int EffectiveOpenings { get; set; }
        public int RequiredOpenings { get; set; }

        public bool Satisfied
        {
            get { return EffectiveOpenings >= RequiredOpenings; }
        }
    }

    public sealed class HideoutOpeningReport
    {
        public List<TrackedOpening> Openings { get; set; } = new List<TrackedOpening>();
        public List<BuildingOpeningSummary> Buildings { get; set; } = new List<BuildingOpeningSummary>();
        public Dictionary<OpeningFacing, SideOpeningStats> MainSides { get; set; } = new Dictionary<OpeningFacing, SideOpeningStats>();
        public List<PerimeterSpanViolation> SolidWallSpans { get; set; } = new List<PerimeterSpanViolation>();
        public List<RoomChokeViolation> ChokeRooms { get; set; } = new List<RoomChokeViolation>();
        public List<TrackedOpening> ShieldedOpenings { get; set; } = new List<TrackedOpening>();
        public List<WallEdgeRef> FreestandingWalls { get; set; } = new List<WallEdgeRef>();
        public int MainPerimeterEdges { get; set; }
        public int MainEffectiveOpenings { get; set; }
        public int MainRequiredOpenings { get; set; }
        public List<OpeningFacing> MissingSides { get; set; } = new List<OpeningFacing>();
        public bool IsCompliant { get; set; }
        /// <summary>Empty when compliant.</summary>
        public string Summary { get; set; } = string.Empty;

        /// <summary>Ways in per side of the main house: N4 S4 E1 W2.</summary>
        public string CompactSidesText()
        {
            return string.Join(" ", HideoutOpeningPolicy.Sides.Select(f =>
                HideoutOpeningPolicy.ShortFacing(f) + (MainSides.TryGetValue(f, out var side) ? side.EffectiveOpenings : 0)));
        }
    }

    /// <summary>Pure rules for how open the hideout has to be to attackers.</summary>
    public static class HideoutOpeningPolicy
    {
        private const int MaxFixRounds = 32;
        /// <summary>A gap in the wall counts as one way in per this many edges.</summary>
        private const int GapEdgesPerOpening = 5;
        /// <summary>Gaps inside a building divide rooms if they are narrower than this. A porch is open along at least as much.</summary>
        private const int WideGapEdges = 3;
        /// <summary>A gap beside a corner divides nothing off that is not larger than this.</summary>
        private const int MaxNookCells = 4;
        /// <summary>In cells, between ways in walls at a right angle.</summary>
        private const double CornerClusterDistance = 3.8;

        internal static readonly OpeningFacing[] Sides = { OpeningFacing.North, OpeningFacing.South, OpeningFacing.East, OpeningFacing.West };

        internal static string ShortFacing(OpeningFacing facing)
        {
            return facing == OpeningFacing.None ? string.Empty : facing.ToString().Substring(0, 1);
        }

        public static HideoutOpeningReport Analyze(StructureConfig rules, HideoutPlanGrid grid)
        {
            return new Audit(rules ?? new StructureConfig(), grid ?? new HideoutPlanGrid(HideoutPlan.Default)).Report;
        }

        public static HideoutOpeningReport Analyze(FurnitureCatalogConfig config, CampaignProfile profile)
        {
            return Analyze(config?.Structure, new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile)));
        }

        /// <summary>
        /// Takes away freestanding walls and cuts windows into the grid until it complies. False if it still does not;
        /// what was changed until then stays.
        /// </summary>
        public static bool AutoFix(StructureConfig rules, HideoutPlanGrid grid, Func<HideoutPlanOpening, bool> canPlace = null)
        {
            rules = rules ?? new StructureConfig();
            if (grid == null)
                return Analyze(rules, null).IsCompliant;
            if (Analyze(rules, grid).IsCompliant)
                return true;
            if (rules.RequireFloorForWalls)
            {
                foreach (var edge in FreestandingWalls(grid))
                    grid.RemoveWall(edge.Vertical, edge.Line, edge.At);
            }
            for (var round = 0; round < MaxFixRounds; round++)
            {
                var audit = new Audit(rules, grid);
                if (audit.Report.IsCompliant)
                    return true;
                var window = audit.FindWindow(canPlace);
                if (window == null)
                    return false;
                grid.Openings.Add(window);
            }
            return Analyze(rules, grid).IsCompliant;
        }

        /// <summary>Walls with no floor on either side.</summary>
        private static List<WallEdgeRef> FreestandingWalls(HideoutPlanGrid grid)
        {
            return new[] { false, true }.SelectMany(vertical => grid.Edges(vertical).Select(e => new WallEdgeRef { Vertical = vertical, Line = e[0], At = e[1] }))
                .Where(e => e.Vertical ? !grid.HasFloor(e.Line - 1, e.At) && !grid.HasFloor(e.Line, e.At) : !grid.HasFloor(e.At, e.Line - 1) && !grid.HasFloor(e.At, e.Line))
                .OrderBy(e => e.Vertical).ThenBy(e => e.Line).ThenBy(e => e.At).ToList();
        }

        private static int CeilDiv(int value, int by)
        {
            by = Math.Max(1, by);
            return (value + by - 1) / by;
        }

        private enum EdgeKind
        {
            Solid,
            Opening,
            Gap
        }

        /// <summary>An edge between a building and what is not one, directed with the floor on its left.</summary>
        private sealed class BoundaryEdge
        {
            public bool Vertical;
            public int Line, At;
            public int FromX, FromZ, ToX, ToZ;
            public (int X, int Z) Inside, Outside;
            public OpeningFacing Facing;
            public EdgeKind Kind;
            public int Building, Room;
        }

        /// <summary>A way between two rooms. Room 0 is outdoors.</summary>
        private sealed class Link
        {
            public int A, B;
            /// <summary>Null for a gap in the wall.</summary>
            public TrackedOpening Opening;
            /// <summary>The middle, in cells.</summary>
            public float GridX, GridZ;
            public bool Vertical;
            public int Line;
            /// <summary>Too wide for one defender.</summary>
            public bool IsWideGap;

            public float Along
            {
                get { return Vertical ? GridZ : GridX; }
            }
        }

        /// <summary>A narrow gap in a wall inside a building.</summary>
        private sealed class Pinch
        {
            public bool Vertical;
            public int Line, Start, Length;
            /// <summary>One end is a wall at a right angle.</summary>
            public bool AtCorner;
        }

        /// <summary>One look at a grid, which must not change its walls meanwhile.</summary>
        private sealed class Audit
        {
            private static readonly int[][] Steps = { new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 } };

            private readonly StructureConfig _rules;
            private readonly HideoutPlanGrid _grid;
            /// <summary>Floor of buildings, without open porches.</summary>
            private readonly List<(int X, int Z)> _cells;
            private readonly Dictionary<(int X, int Z), int> _building = new Dictionary<(int X, int Z), int>();
            private readonly Dictionary<(int X, int Z), int> _room = new Dictionary<(int X, int Z), int>();
            /// <summary>The cells of room 1 are at index 1.</summary>
            private readonly List<List<int[]>> _roomCells = new List<List<int[]>> { new List<int[]>() };
            private readonly Dictionary<HideoutPlanOpening, TrackedOpening> _tracked = new Dictionary<HideoutPlanOpening, TrackedOpening>();
            private int _bx0, _bx1, _bz0, _bz1;
            private HashSet<(int X, int Z)> _outdoors;
            private Dictionary<(int X, int Z), int> _rimDistance;
            /// <summary>Outer walls of every building, and of yards that are open to the outside.</summary>
            private readonly List<List<BoundaryEdge>> _loops = new List<List<BoundaryEdge>>();
            private readonly List<Pinch> _pinches = new List<Pinch>();
            private List<Link>[] _links;
            /// <summary>By room: can be entered from outdoors.</summary>
            private bool[] _reachable;
            private readonly HashSet<Link> _bridges = new HashSet<Link>();

            public readonly HideoutOpeningReport Report = new HideoutOpeningReport();

            public Audit(StructureConfig rules, HideoutPlanGrid grid)
            {
                _rules = rules;
                _grid = grid;
                foreach (var facing in Sides)
                    Report.MainSides[facing] = new SideOpeningStats { Facing = facing };
                _cells = grid.Cells().Select(c => (X: c[0], Z: c[1])).OrderBy(c => c.X).ThenBy(c => c.Z).ToList();
                if (_cells.Count == 0)
                {
                    Report.IsCompliant = true;
                    return;
                }
                FindOutdoors();
                RemovePorches();
                FindBuildings();
                FindRooms();
                TrackOpenings();
                FindLoops();
                CheckPerimeters();
                CheckRooms();
                Conclude();
            }

            // ---- buildings, rooms and the way around them ------------------------------------

            /// <summary>
            /// Floor open to the outside along at least as many edges as it has walls is outdoor ground, not a building.
            /// The hall never is.
            /// </summary>
            private void RemovePorches()
            {
                var porches = new HashSet<(int X, int Z)>();
                var seen = new HashSet<(int X, int Z)>();
                foreach (var start in _cells)
                {
                    if (!_outdoors.Contains(start) || seen.Contains(start))
                        continue;
                    var room = _grid.RoomAt(start.X, start.Z).Select(c => (X: c[0], Z: c[1])).ToList();
                    seen.UnionWith(room);
                    if (!room.Contains((0, 6)) && IsPorch(room))
                        porches.UnionWith(room);
                }
                _cells.RemoveAll(porches.Contains);
            }

            private bool IsPorch(List<(int X, int Z)> room)
            {
                var walls = new HashSet<(bool Vertical, int Line, int At)>();
                var rim = new List<BoundaryEdge>();
                foreach (var c in room)
                {
                    int x = c.X, z = c.Z;
                    Add(c, false, z, x, 0, -1, x, z, x + 1, z);
                    Add(c, true, x + 1, z, 1, 0, x + 1, z, x + 1, z + 1);
                    Add(c, false, z + 1, x, 0, 1, x + 1, z + 1, x, z + 1);
                    Add(c, true, x, z, -1, 0, x, z + 1, x, z);
                }
                var open = rim.Where(e => e.Kind == EdgeKind.Gap).ToList();
                return open.Count > 0 && open.Count >= walls.Count && LongestOpenRun(rim, open) >= WideGapEdges;

                void Add((int X, int Z) cell, bool vertical, int line, int at, int dx, int dz, int fromX, int fromZ, int toX, int toZ)
                {
                    var walled = _grid.HasWall(vertical, line, at);
                    if (walled)
                        walls.Add((vertical, line, at));
                    if (!_grid.HasFloor(cell.X + dx, cell.Z + dz))
                        rim.Add(new BoundaryEdge { FromX = fromX, FromZ = fromZ, ToX = toX, ToZ = toZ, Kind = walled ? EdgeKind.Solid : EdgeKind.Gap });
                }
            }

            private static int LongestOpenRun(List<BoundaryEdge> rim, List<BoundaryEdge> open)
            {
                var from = rim.ToLookup(e => (e.FromX, e.FromZ));
                var next = new Dictionary<BoundaryEdge, BoundaryEdge>();
                foreach (var edge in open)
                {
                    var choices = from[(edge.ToX, edge.ToZ)];
                    var after = choices.Any() ? Next(edge, choices) : null;
                    if (after != null && after.Kind == EdgeKind.Gap)
                        next[edge] = after;
                }
                // Runs with a first edge before closed rings.
                var continued = new HashSet<BoundaryEdge>(next.Values);
                var used = new HashSet<BoundaryEdge>();
                var longest = 0;
                foreach (var start in open.OrderBy(e => continued.Contains(e)))
                {
                    var length = 0;
                    for (var edge = start; edge != null && used.Add(edge); edge = next.TryGetValue(edge, out var after) ? after : null)
                        length++;
                    longest = Math.Max(longest, length);
                }
                return longest;
            }

            private void FindBuildings()
            {
                if (_cells.Count == 0)
                    return;
                var active = new HashSet<(int X, int Z)>(_cells);
                var found = new List<List<(int X, int Z)>>();
                var seen = new HashSet<(int X, int Z)>();
                foreach (var start in _cells)
                {
                    if (!seen.Add(start))
                        continue;
                    var part = new List<(int X, int Z)>();
                    var queue = new Queue<(int X, int Z)>();
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        var c = queue.Dequeue();
                        part.Add(c);
                        foreach (var step in Steps)
                        {
                            var next = (X: c.X + step[0], Z: c.Z + step[1]);
                            if (active.Contains(next) && seen.Add(next))
                                queue.Enqueue(next);
                        }
                    }
                    found.Add(part);
                }
                var main = found.Find(p => p.Contains((0, 6))) ?? found.OrderByDescending(p => p.Count).First();
                found.Remove(main);
                found.Insert(0, main);
                for (var id = 0; id < found.Count; id++)
                {
                    foreach (var cell in found[id])
                        _building[cell] = id;
                    Report.Buildings.Add(new BuildingOpeningSummary { BuildingId = id, IsMainHouse = id == 0, FloorCount = found[id].Count });
                }
            }

            /// <summary>Narrow gaps in walls divide rooms as doors do.</summary>
            private void FindRooms()
            {
                FindPinches();
                FillRooms();
                // A gap beside a corner is no doorway if it only cuts off a nook or a bend.
                if (_pinches.RemoveAll(p => p.AtCorner && PinchEdges(p).Any(e => _roomCells[_room[e.A]].Count <= MaxNookCells || _roomCells[_room[e.B]].Count <= MaxNookCells)) == 0)
                    return;
                _room.Clear();
                _roomCells.RemoveRange(1, _roomCells.Count - 1);
                FillRooms();
            }

            private void FillRooms()
            {
                var closed = new HashSet<((int X, int Z) A, (int X, int Z) B)>(_pinches.SelectMany(PinchEdges));
                foreach (var start in _cells)
                {
                    if (_room.ContainsKey(start))
                        continue;
                    var id = _roomCells.Count;
                    var cells = new List<int[]>();
                    var queue = new Queue<(int X, int Z)>();
                    _room[start] = id;
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        var c = queue.Dequeue();
                        cells.Add(new[] { c.X, c.Z });
                        foreach (var step in Steps)
                        {
                            var next = (X: c.X + step[0], Z: c.Z + step[1]);
                            if (!_building.ContainsKey(next) || _room.ContainsKey(next) || IsBlocked(c, step[0], step[1])
                                || closed.Contains(step[0] + step[1] > 0 ? (c, next) : (next, c)))
                                continue;
                            _room[next] = id;
                            queue.Enqueue(next);
                        }
                    }
                    _roomCells.Add(cells);
                }
            }

            private void FindPinches()
            {
                foreach (var vertical in new[] { false, true })
                {
                    var lines = _cells.Where(c => _building.ContainsKey(vertical ? (c.X - 1, c.Z) : (c.X, c.Z - 1)))
                        .Select(c => (Line: vertical ? c.X : c.Z, At: vertical ? c.Z : c.X))
                        .Where(e => !_grid.HasWall(vertical, e.Line, e.At))
                        .GroupBy(e => e.Line, e => e.At);
                    foreach (var line in lines)
                    {
                        var open = new HashSet<int>(line);
                        foreach (var start in open.Where(at => !open.Contains(at - 1)))
                        {
                            var length = 1;
                            while (open.Contains(start + length))
                                length++;
                            if (length >= WideGapEdges)
                                continue;
                            bool before = _grid.HasWall(vertical, line.Key, start - 1), after = _grid.HasWall(vertical, line.Key, start + length);
                            if (before && after || before && IsCorner(vertical, line.Key, start + length) || after && IsCorner(vertical, line.Key, start))
                                _pinches.Add(new Pinch { Vertical = vertical, Line = line.Key, Start = start, Length = length, AtCorner = !before || !after });
                        }
                    }
                }
            }

            /// <summary>A wall at a right angle to the line meets it at this point.</summary>
            private bool IsCorner(bool vertical, int line, int at)
            {
                return _grid.HasWall(!vertical, at, line) || _grid.HasWall(!vertical, at, line - 1);
            }

            /// <summary>The cells on the lower and the upper side of each edge.</summary>
            private static IEnumerable<((int X, int Z) A, (int X, int Z) B)> PinchEdges(Pinch pinch)
            {
                for (var at = pinch.Start; at < pinch.Start + pinch.Length; at++)
                    yield return pinch.Vertical ? ((pinch.Line - 1, at), (pinch.Line, at)) : ((at, pinch.Line - 1), (at, pinch.Line));
            }

            private bool IsBlocked((int X, int Z) cell, int dx, int dz)
            {
                return dx != 0 ? _grid.HasWall(true, Math.Max(cell.X, cell.X + dx), cell.Z) : _grid.HasWall(false, Math.Max(cell.Z, cell.Z + dz), cell.X);
            }

            /// <summary>Steps to each cell without passing a wall, a door or a window.</summary>
            private Dictionary<(int X, int Z), int> Walk(IEnumerable<(int X, int Z)> starts)
            {
                var distance = new Dictionary<(int X, int Z), int>();
                var queue = new Queue<(int X, int Z)>();
                foreach (var start in starts)
                {
                    if (distance.ContainsKey(start))
                        continue;
                    distance[start] = 0;
                    queue.Enqueue(start);
                }
                while (queue.Count > 0)
                {
                    var c = queue.Dequeue();
                    foreach (var step in Steps)
                    {
                        var next = (X: c.X + step[0], Z: c.Z + step[1]);
                        if (next.X < _bx0 || next.X > _bx1 || next.Z < _bz0 || next.Z > _bz1 || distance.ContainsKey(next) || IsBlocked(c, step[0], step[1]))
                            continue;
                        distance[next] = distance[c] + 1;
                        queue.Enqueue(next);
                    }
                }
                return distance;
            }

            private void FindOutdoors()
            {
                var bounds = _grid.Bounds();
                _bx0 = bounds[0] - 1;
                _bz0 = bounds[1] - 1;
                _bx1 = bounds[2];
                _bz1 = bounds[3];
                _outdoors = new HashSet<(int X, int Z)>(Walk(new[] { (_bx0, _bz0) }).Keys);
                // No wall reaches the rim, so all of it is outdoors.
                var rim = new List<(int X, int Z)>();
                for (var x = _bx0; x <= _bx1; x++)
                {
                    rim.Add((x, _bz0));
                    rim.Add((x, _bz1));
                }
                for (var z = _bz0; z <= _bz1; z++)
                {
                    rim.Add((_bx0, z));
                    rim.Add((_bx1, z));
                }
                _rimDistance = Walk(rim);
            }

            // ---- doors and windows -----------------------------------------------------------

            private void TrackOpenings()
            {
                foreach (var opening in _grid.Openings)
                {
                    var tracked = Track(opening);
                    _tracked[opening] = tracked;
                    Report.Openings.Add(tracked);
                    if (tracked.IsShielded)
                        Report.ShieldedOpenings.Add(tracked);
                }
            }

            private TrackedOpening Track(HideoutPlanOpening opening)
            {
                float across = HideoutPlanGrid.ToWorld(opening.Line), along = HideoutPlanGrid.ToWorld(opening.Start) + 1.5f * HideoutPlanGrid.CellSize;
                var middle = opening.Start + 1;
                var a = opening.Vertical ? (X: opening.Line - 1, Z: middle) : (X: middle, Z: opening.Line - 1);
                var b = opening.Vertical ? (X: opening.Line, Z: middle) : (X: middle, Z: opening.Line);
                bool floorA = _building.TryGetValue(a, out var buildingA), floorB = _building.TryGetValue(b, out var buildingB);
                var tracked = new TrackedOpening
                {
                    Opening = opening,
                    FixtureId = HideoutPlanGeometry.FixtureId(opening),
                    Kind = opening.Kind,
                    IsDoor = opening.Kind != HideoutPlanOpening.KindWindow,
                    Vertical = opening.Vertical,
                    Line = opening.Line,
                    Start = opening.Start,
                    WorldX = opening.Vertical ? across : along,
                    WorldZ = opening.Vertical ? along : across,
                    BuildingId = floorA ? buildingA : floorB ? buildingB : -1,
                    RoomA = floorA ? _room[a] : -1,
                    RoomB = floorB ? _room[b] : -1
                };
                if (floorA == floorB)
                {
                    tracked.Placement = floorA ? OpeningPlacement.Interior : OpeningPlacement.Freestanding;
                    return tracked;
                }
                var outside = floorA ? b : a;
                if (!_outdoors.Contains(outside))
                {
                    // Into a closed yard.
                    tracked.Placement = OpeningPlacement.Interior;
                    return tracked;
                }
                tracked.Placement = tracked.BuildingId == 0 ? OpeningPlacement.MainPerimeter : OpeningPlacement.DetachedPerimeter;
                var step = floorA ? 1 : -1;
                tracked.OutX = opening.Vertical ? step : 0;
                tracked.OutZ = opening.Vertical ? 0 : step;
                tracked.Facing = opening.Vertical ? floorA ? OpeningFacing.East : OpeningFacing.West : floorA ? OpeningFacing.North : OpeningFacing.South;
                tracked.IsShielded = IsShielded(outside, tracked.OutX, tracked.OutZ);
                return tracked;
            }

            private bool IsShielded((int X, int Z) outside, int outX, int outZ)
            {
                if (!_outdoors.Contains(outside) || IsBlocked(outside, outX, outZ) || !_rimDistance.TryGetValue(outside, out var distance))
                    return true;
                var direct = Math.Min(Math.Min(outside.X - _bx0, _bx1 - outside.X), Math.Min(outside.Z - _bz0, _bz1 - outside.Z));
                return distance > Math.Max(direct * _rules.MaxApproachDetourRatio + 4f, 10f);
            }

            // ---- outer walls -----------------------------------------------------------------

            private void FindLoops()
            {
                var edges = new List<BoundaryEdge>();
                foreach (var c in _cells)
                {
                    int x = c.X, z = c.Z;
                    AddEdge(edges, c, OpeningFacing.South, false, z, x, 0, -1, x, z, x + 1, z);
                    AddEdge(edges, c, OpeningFacing.East, true, x + 1, z, 1, 0, x + 1, z, x + 1, z + 1);
                    AddEdge(edges, c, OpeningFacing.North, false, z + 1, x, 0, 1, x + 1, z + 1, x, z + 1);
                    AddEdge(edges, c, OpeningFacing.West, true, x, z, -1, 0, x, z + 1, x, z);
                }
                // Buildings can touch at a corner, so each is followed on its own.
                var from = edges.ToLookup(e => (e.Building, e.FromX, e.FromZ));
                var used = new HashSet<BoundaryEdge>();
                foreach (var start in edges)
                {
                    if (used.Contains(start))
                        continue;
                    var loop = new List<BoundaryEdge>();
                    for (var edge = start; used.Add(edge); edge = Next(edge, from[(edge.Building, edge.ToX, edge.ToZ)]))
                        loop.Add(edge);
                    // Counterclockwise means around a building, otherwise it is around a yard.
                    if (loop.Sum(e => e.FromX * e.ToZ - e.ToX * e.FromZ) > 0 || loop.Any(e => _outdoors.Contains(e.Outside)))
                        _loops.Add(loop);
                }
            }

            private void AddEdge(List<BoundaryEdge> edges, (int X, int Z) inside, OpeningFacing facing, bool vertical, int line, int at, int outX, int outZ,
                int fromX, int fromZ, int toX, int toZ)
            {
                var outside = (X: inside.X + outX, Z: inside.Z + outZ);
                if (_building.ContainsKey(outside))
                    return;
                var building = _building[inside];
                var kind = EdgeKind.Solid;
                if (!_grid.HasWall(vertical, line, at))
                {
                    // A gap into a closed yard or a maze is no way in.
                    if (_outdoors.Contains(outside) && !IsShielded(outside, outX, outZ))
                        kind = EdgeKind.Gap;
                }
                else
                {
                    var opening = _grid.OpeningAt(vertical, line, at);
                    if (opening != null && _tracked[opening].IsEffectiveExterior && _tracked[opening].BuildingId == building)
                        kind = EdgeKind.Opening;
                }
                edges.Add(new BoundaryEdge
                {
                    Vertical = vertical, Line = line, At = at, FromX = fromX, FromZ = fromZ, ToX = toX, ToZ = toZ, Inside = inside, Outside = outside,
                    Facing = facing, Kind = kind, Building = building, Room = _room[inside]
                });
            }

            /// <summary>Where two cells touch at a corner it turns right, which keeps to the same space outside.</summary>
            private static BoundaryEdge Next(BoundaryEdge edge, IEnumerable<BoundaryEdge> choices)
            {
                int dx = edge.ToX - edge.FromX, dz = edge.ToZ - edge.FromZ;
                return choices.OrderByDescending(n => dz * (n.ToX - n.FromX) - dx * (n.ToZ - n.FromZ)).First();
            }

            /// <summary>Longest stretches of a loop with the same key. Those with a key below 0 are left out.</summary>
            private static List<List<BoundaryEdge>> Runs(List<BoundaryEdge> loop, Func<BoundaryEdge, int> key)
            {
                var runs = new List<List<BoundaryEdge>>();
                var start = 0;
                while (start < loop.Count && key(loop[start]) == key(loop[(start + loop.Count - 1) % loop.Count]))
                    start++;
                var last = -1;
                for (var i = 0; i < loop.Count; i++)
                {
                    var edge = loop[(start + i) % loop.Count];
                    var value = key(edge);
                    if (value >= 0)
                    {
                        if (value != last)
                            runs.Add(new List<BoundaryEdge>());
                        runs[runs.Count - 1].Add(edge);
                    }
                    last = value;
                }
                return runs;
            }

            private void CheckPerimeters()
            {
                foreach (var loop in _loops)
                {
                    var building = Report.Buildings[loop[0].Building];
                    building.PerimeterEdges += loop.Count;
                    building.EffectiveOpenings += Runs(loop, e => e.Kind == EdgeKind.Gap ? 0 : -1).Sum(r => Math.Max(1, r.Count / GapEdgesPerOpening));
                    if (building.IsMainHouse)
                    {
                        foreach (var edge in loop)
                            Report.MainSides[edge.Facing].ExteriorEdges++;
                        foreach (var run in Runs(loop, e => e.Kind == EdgeKind.Gap ? (int)e.Facing : -1))
                            Report.MainSides[run[0].Facing].EffectiveOpenings++;
                    }
                    foreach (var run in Runs(loop, e => e.Kind == EdgeKind.Solid ? 0 : -1).Where(r => r.Count > _rules.MaxSolidPerimeterSpan))
                    {
                        Report.SolidWallSpans.Add(new PerimeterSpanViolation
                        {
                            BuildingId = building.BuildingId,
                            Length = run.Count,
                            MaxAllowed = _rules.MaxSolidPerimeterSpan,
                            Edges = run.Select(e => new WallEdgeRef { Vertical = e.Vertical, Line = e.Line, At = e.At }).ToList(),
                            CenterX = run.Average(e => (HideoutPlanGrid.ToWorld(e.FromX) + HideoutPlanGrid.ToWorld(e.ToX)) / 2f),
                            CenterZ = run.Average(e => (HideoutPlanGrid.ToWorld(e.FromZ) + HideoutPlanGrid.ToWorld(e.ToZ)) / 2f)
                        });
                    }
                }
                foreach (var opening in Report.Openings.Where(o => o.IsEffectiveExterior))
                {
                    Report.Buildings[opening.BuildingId].EffectiveOpenings++;
                    if (opening.BuildingId == 0)
                        Report.MainSides[opening.Facing].EffectiveOpenings++;
                }
                foreach (var building in Report.Buildings)
                    building.RequiredOpenings = Math.Max(building.IsMainHouse ? _rules.MinPerimeterOpenings : 2, CeilDiv(building.PerimeterEdges, _rules.MaxEdgesPerOpening));
                foreach (var side in Report.MainSides.Values)
                    side.Required = side.ExteriorEdges >= _rules.MinSideEdgesForOpening;
            }

            // ---- ways into each room ---------------------------------------------------------

            private void CheckRooms()
            {
                var links = new List<Link>();
                foreach (var opening in Report.Openings)
                {
                    if (opening.IsEffectiveExterior)
                        links.Add(OpeningLink(0, Math.Max(opening.RoomA, opening.RoomB), opening));
                    else if (JoinsRooms(opening))
                        links.Add(OpeningLink(opening.RoomA, opening.RoomB, opening));
                }
                foreach (var gap in _loops.SelectMany(l => Runs(l, e => e.Kind == EdgeKind.Gap ? e.Room : -1)))
                {
                    var wide = gap.Count >= GapEdgesPerOpening;
                    for (var i = 0; i < (wide ? 2 : 1); i++)
                    {
                        links.Add(new Link
                        {
                            A = 0, B = gap[0].Room, Vertical = gap[0].Vertical, Line = gap[0].Line, IsWideGap = wide,
                            GridX = gap.Average(e => (e.FromX + e.ToX) / 2f), GridZ = gap.Average(e => (e.FromZ + e.ToZ) / 2f)
                        });
                    }
                }
                foreach (var pinch in _pinches)
                {
                    float along = pinch.Start + pinch.Length / 2f;
                    foreach (var pair in PinchEdges(pinch).Select(e => (A: _room[e.A], B: _room[e.B])).Where(p => p.A != p.B).Distinct())
                    {
                        links.Add(new Link
                        {
                            A = pair.A, B = pair.B, Vertical = pinch.Vertical, Line = pinch.Line,
                            GridX = pinch.Vertical ? pinch.Line : along, GridZ = pinch.Vertical ? along : pinch.Line
                        });
                    }
                }
                _links = new List<Link>[_roomCells.Count];
                for (var i = 0; i < _links.Length; i++)
                    _links[i] = new List<Link>();
                foreach (var link in links)
                {
                    _links[link.A].Add(link);
                    _links[link.B].Add(link);
                }
                if (!_rules.RequireTwoWayRooms)
                    return;

                var order = new List<int>();
                var entered = Enumerable.Repeat(-1, _links.Length).ToArray();
                Visit(0, null, order, entered, new int[_links.Length]);
                _reachable = entered.Select(e => e >= 0).ToArray();
                for (var room = 1; room < _links.Length; room++)
                {
                    if (!_reachable[room])
                        AddViolation("SEALED ROOM", new[] { room }, new List<TrackedOpening>(), false);
                }
                CheckClusters(links);
            }

            private static bool JoinsRooms(TrackedOpening opening)
            {
                return opening.Placement == OpeningPlacement.Interior && opening.RoomA > 0 && opening.RoomB > 0 && opening.RoomA != opening.RoomB;
            }

            private static Link OpeningLink(int a, int b, TrackedOpening opening)
            {
                var along = opening.Start + HideoutPlanGrid.OpeningEdges / 2f;
                return new Link
                {
                    A = a, B = b, Opening = opening, Vertical = opening.Vertical, Line = opening.Line,
                    GridX = opening.Vertical ? opening.Line : along, GridZ = opening.Vertical ? along : opening.Line
                };
            }

            /// <summary>Rooms that can only be entered by ways that one defender covers.</summary>
            private void CheckClusters(List<Link> links)
            {
                // What lies behind a bridge is reported already, and it leads nowhere else.
                var clusters = new List<List<Link>>();
                FindClusters(new List<Link>(), links.Where(l => !l.IsWideGap && !_bridges.Contains(l)).ToList(), new List<Link>(), clusters);
                var known = new HashSet<string>();
                foreach (var cluster in clusters)
                {
                    var reached = ReachedWithout(cluster);
                    var cut = Enumerable.Range(1, _links.Length - 1).Where(r => _reachable[r] && !reached[r]).ToList();
                    if (cut.Count == 0 || !known.Add(string.Join(",", cut)))
                        continue;
                    AddViolation("CLUSTERED ENTRIES", cut,
                        cluster.Where(l => l.Opening != null && (cut.Contains(l.A) || cut.Contains(l.B))).Select(l => l.Opening).Distinct().ToList(), false);
                }
            }

            /// <summary>Largest groups of two or more in which each is clustered with every other (Bron-Kerbosch).</summary>
            private void FindClusters(List<Link> group, List<Link> candidates, List<Link> done, List<List<Link>> clusters)
            {
                if (candidates.Count == 0)
                {
                    if (done.Count == 0 && group.Count >= 2)
                        clusters.Add(group);
                    return;
                }
                while (candidates.Count > 0)
                {
                    var link = candidates[0];
                    FindClusters(new List<Link>(group) { link }, candidates.Skip(1).Where(l => AreClustered(l, link)).ToList(),
                        done.Where(l => AreClustered(l, link)).ToList(), clusters);
                    candidates.RemoveAt(0);
                    done.Add(link);
                }
            }

            private bool[] ReachedWithout(List<Link> removed)
            {
                var reached = new bool[_links.Length];
                var queue = new Queue<int>();
                reached[0] = true;
                queue.Enqueue(0);
                while (queue.Count > 0)
                {
                    var room = queue.Dequeue();
                    foreach (var link in _links[room])
                    {
                        var other = link.A == room ? link.B : link.A;
                        if (reached[other] || removed.Contains(link))
                            continue;
                        reached[other] = true;
                        queue.Enqueue(other);
                    }
                }
                return reached;
            }

            /// <summary>Tarjan's search for bridges. Two links between the same rooms are no bridge, so it remembers the link it came by.</summary>
            private void Visit(int room, Link by, List<int> order, int[] entered, int[] lowest)
            {
                entered[room] = lowest[room] = order.Count;
                order.Add(room);
                foreach (var link in _links[room])
                {
                    if (ReferenceEquals(link, by))
                        continue;
                    var other = link.A == room ? link.B : link.A;
                    if (entered[other] >= 0)
                    {
                        lowest[room] = Math.Min(lowest[room], entered[other]);
                        continue;
                    }
                    Visit(other, link, order, entered, lowest);
                    lowest[room] = Math.Min(lowest[room], lowest[other]);
                    if (lowest[other] <= entered[room])
                        continue;
                    // Everything entered since then lies behind the bridge.
                    var behind = order.Skip(entered[other]).ToList();
                    _bridges.Add(link);
                    if (link.Opening != null)
                        link.Opening.IsChokeBridge = true;
                    AddViolation(behind.Count == 1 ? "1-WAY ROOM" : "CHOKE DOOR", behind,
                        link.Opening == null ? new List<TrackedOpening>() : new List<TrackedOpening> { link.Opening }, true);
                }
            }

            private void AddViolation(string reason, IEnumerable<int> rooms, List<TrackedOpening> openings, bool atOpening)
            {
                var cells = rooms.SelectMany(r => _roomCells[r]).ToList();
                var center = atOpening ? openings.FirstOrDefault() : null;
                Report.ChokeRooms.Add(new RoomChokeViolation
                {
                    Reason = reason,
                    Cells = cells,
                    ChokeOpenings = openings,
                    CenterX = center?.WorldX ?? cells.Average(c => HideoutPlanGrid.ToWorld(c[0])) + HideoutPlanGrid.CellSize / 2f,
                    CenterZ = center?.WorldZ ?? cells.Average(c => HideoutPlanGrid.ToWorld(c[1])) + HideoutPlanGrid.CellSize / 2f
                });
            }

            /// <summary>So close together in one wall or around a corner that one defender covers both.</summary>
            private bool AreClustered(Link a, Link b)
            {
                if (a.IsWideGap || b.IsWideGap)
                    return false;
                if (a.Vertical == b.Vertical)
                    return a.Line == b.Line && Math.Abs(a.Along - b.Along) < _rules.MinSameWallFlankGap;
                double dx = a.GridX - b.GridX, dz = a.GridZ - b.GridZ;
                return Math.Sqrt(dx * dx + dz * dz) < CornerClusterDistance;
            }

            // ---- result ----------------------------------------------------------------------

            private void Conclude()
            {
                Report.FreestandingWalls = FreestandingWalls(_grid);
                Report.MissingSides = Sides.Where(f => !Report.MainSides[f].Satisfied).ToList();
                // Null if all floor is open porch.
                var main = Report.Buildings.FirstOrDefault();
                Report.MainPerimeterEdges = main?.PerimeterEdges ?? 0;
                Report.MainEffectiveOpenings = main?.EffectiveOpenings ?? 0;
                Report.MainRequiredOpenings = main?.RequiredOpenings ?? 0;

                var parts = new List<string>();
                // Not by _cells, which has no porches any more.
                if (_grid.FloorCount > 0 && main == null)
                    parts.Add("NO HOUSE");
                var detached = Report.Buildings.Count(b => !b.IsMainHouse && !b.Satisfied);
                if (main != null && !main.Satisfied)
                    parts.Add($"OPENINGS {main.EffectiveOpenings}/{main.RequiredOpenings}");
                if (detached > 0)
                    parts.Add($"{detached} DETACHED");
                if (Report.MissingSides.Count > 0)
                    parts.Add("MISSING " + string.Join("/", Report.MissingSides.Select(ShortFacing)));
                AddCount(parts, Report.SolidWallSpans.Count, "SOLID WALL", "S");
                AddCount(parts, Report.ChokeRooms.Count, "CHOKE", "S");
                AddCount(parts, Report.ShieldedOpenings.Count, "SHIELDED", string.Empty);
                if (_rules.RequireFloorForWalls)
                    AddCount(parts, Report.FreestandingWalls.Count, "YARD WALL", "S");
                Report.Summary = string.Join(", ", parts);
                Report.IsCompliant = parts.Count == 0;
            }

            private static void AddCount(List<string> parts, int count, string label, string plural)
            {
                if (count > 0)
                    parts.Add(count + " " + label + (count == 1 ? string.Empty : plural));
            }

            // ---- the next window to cut ------------------------------------------------------

            /// <summary>A window that repairs one violation, the most important first, or null if there is no place for any.</summary>
            public HideoutPlanOpening FindWindow(Func<HideoutPlanOpening, bool> canPlace)
            {
                return FindInRuns(SolidRuns(e => 0).Where(r => r.Count > _rules.MaxSolidPerimeterSpan), canPlace)
                    ?? Report.MissingSides.Select(f => FindInRuns(SolidRuns(e => e.Building == 0 && e.Facing == f ? 0 : -1), canPlace)).FirstOrDefault(w => w != null)
                    ?? Report.ChokeRooms.Select(c => FindForRooms(c, canPlace)).FirstOrDefault(w => w != null)
                    ?? Report.Buildings.Where(b => !b.Satisfied).Select(b => FindInRuns(SolidRuns(e => e.Building == b.BuildingId ? 0 : -1), canPlace)).FirstOrDefault(w => w != null);
            }

            private IEnumerable<List<BoundaryEdge>> SolidRuns(Func<BoundaryEdge, int> key)
            {
                return _loops.SelectMany(l => Runs(l, e => e.Kind == EdgeKind.Solid ? key(e) : -1));
            }

            /// <summary>In the longest stretch of wall that has a place, as close to its middle as possible.</summary>
            private HideoutPlanOpening FindInRuns(IEnumerable<List<BoundaryEdge>> runs, Func<HideoutPlanOpening, bool> canPlace)
            {
                foreach (var run in runs.OrderByDescending(r => r.Count))
                {
                    var spots = new List<KeyValuePair<HideoutPlanOpening, float>>();
                    for (var i = 0; i + 2 < run.Count; i++)
                    {
                        BoundaryEdge a = run[i], b = run[i + 2];
                        if (a.Facing != b.Facing || a.Line != b.Line || Math.Abs(a.At - b.At) != 2)
                            continue;
                        var window = Window(a.Vertical, a.Line, Math.Min(a.At, b.At), a.Facing);
                        spots.Add(new KeyValuePair<HideoutPlanOpening, float>(window, Straight(window) - Math.Abs(i + 1 - (run.Count - 1) / 2f)));
                    }
                    var best = spots.OrderByDescending(s => s.Value).Select(s => s.Key).FirstOrDefault(w => Track(w).IsEffectiveExterior && IsFree(w, canPlace));
                    if (best != null)
                        return best;
                }
                return null;
            }

            /// <summary>Another way into closed-in rooms: from outside if possible, otherwise from a room that is not one of them.</summary>
            private HideoutPlanOpening FindForRooms(RoomChokeViolation choke, Func<HideoutPlanOpening, bool> canPlace)
            {
                var rooms = new HashSet<int>(choke.Cells.Select(c => _room[(c[0], c[1])]));
                var entries = rooms.SelectMany(r => _links[r]).Where(l => rooms.Contains(l.A) != rooms.Contains(l.B)).Distinct().ToList();
                bool Fits(HideoutPlanOpening window)
                {
                    // Together with the entries it must not be one more cluster.
                    var added = OpeningLink(0, 0, Track(window));
                    return (entries.Count == 0 || entries.Exists(l => !AreClustered(l, added))) && (canPlace == null || canPlace(window));
                }
                float Score(HideoutPlanOpening window)
                {
                    var tracked = Track(window);
                    return Straight(window) + (_reachable[rooms.Contains(tracked.RoomA) ? tracked.RoomB : tracked.RoomA] ? 100f : 0f);
                }
                var outside = FindInRuns(SolidRuns(e => rooms.Contains(e.Room) ? e.Room : -1), Fits);
                if (outside != null)
                    return outside;
                return new[] { false, true }.SelectMany(vertical => _grid.Edges(vertical).Select(e => Window(vertical, e[0], e[1], OpeningFacing.None)))
                    .Where(w =>
                    {
                        var tracked = Track(w);
                        return JoinsRooms(tracked) && rooms.Contains(tracked.RoomA) != rooms.Contains(tracked.RoomB);
                    })
                    .OrderByDescending(Score).ThenBy(w => w.Vertical).ThenBy(w => w.Line).ThenBy(w => w.Start)
                    .FirstOrDefault(w => IsFree(w, Fits));
            }

            private bool IsFree(HideoutPlanOpening window, Func<HideoutPlanOpening, bool> canPlace)
            {
                return _grid.FindOpeningError(window).Length == 0 && !Track(window).IsShielded && (canPlace == null || canPlace(window));
            }

            private static HideoutPlanOpening Window(bool vertical, int line, int start, OpeningFacing facing)
            {
                return new HideoutPlanOpening
                {
                    Kind = HideoutPlanOpening.KindWindow, Vertical = vertical, Line = line, Start = start,
                    // As the native ones hang.
                    Flip = facing == OpeningFacing.South || facing == OpeningFacing.East
                };
            }

            /// <summary>Up to 2: a window looks best with plain wall on both sides.</summary>
            private float Straight(HideoutPlanOpening window)
            {
                bool Plain(int at) => _grid.HasWall(window.Vertical, window.Line, at) && _grid.OpeningAt(window.Vertical, window.Line, at) == null;
                return (Plain(window.Start - 1) ? 1f : 0f) + (Plain(window.Start + HideoutPlanGrid.OpeningEdges) ? 1f : 0f);
            }
        }
    }
}
