using System;
using System.Collections.Generic;
using System.Linq;

namespace DarkwoodExtraction.Domain.Campaign
{
    /// <summary>A door or window. It takes three wall edges in a row, with the hole in the middle.</summary>
    public sealed class HideoutPlanOpening
    {
        public const string KindDoor = "door";
        public const string KindSmallDoor = "door_small";
        public const string KindWindow = "window";

        public string Kind { get; set; } = KindSmallDoor;
        /// <summary>Along Z instead of along X.</summary>
        public bool Vertical { get; set; }
        /// <summary>The grid line it lies on: Z, or X if vertical.</summary>
        public int Line { get; set; }
        /// <summary>The first of its three edges, along the line.</summary>
        public int Start { get; set; }
        /// <summary>Hung the other way round.</summary>
        public bool Flip { get; set; }

        public HideoutPlanOpening Clone()
        {
            return (HideoutPlanOpening)MemberwiseClone();
        }
    }

    /// <summary>Floor cells or wall edges in a row.</summary>
    public sealed class HideoutPlanRun
    {
        /// <summary>Z of a row of floor or of a wall along X, X of a wall along Z.</summary>
        public int Line { get; set; }
        public int Start { get; set; }
        public int Length { get; set; }
        /// <summary>Floor only.</summary>
        public int Style { get; set; }
        /// <summary>Floor only: what the walls around it look like from this side.</summary>
        public int Finish { get; set; }

        public HideoutPlanRun Clone()
        {
            return (HideoutPlanRun)MemberwiseClone();
        }
    }

    /// <summary>
    /// The floor plan of the hideout as it is saved: runs of floor cells and wall edges on a grid. A plan is never changed
    /// once it is part of a campaign, edits make a new one. Missing in a campaign, it is the house as it was found.
    /// </summary>
    public sealed class HideoutPlan
    {
        public List<HideoutPlanRun> Floor { get; set; } = new List<HideoutPlanRun>();
        public List<HideoutPlanRun> WallsX { get; set; } = new List<HideoutPlanRun>();
        public List<HideoutPlanRun> WallsZ { get; set; } = new List<HideoutPlanRun>();
        public List<HideoutPlanOpening> Openings { get; set; } = new List<HideoutPlanOpening>();

        public HideoutPlan Clone()
        {
            return new HideoutPlan
            {
                Floor = Floor?.Select(r => r?.Clone()).ToList(),
                WallsX = WallsX?.Select(r => r?.Clone()).ToList(),
                WallsZ = WallsZ?.Select(r => r?.Clone()).ToList(),
                Openings = Openings?.Select(o => o?.Clone()).ToList()
            };
        }

        public static readonly HideoutPlan Default = CreateDefault();

        /// <summary>The native house and generator shed, with an east wing of two rooms and a west room.</summary>
        private static HideoutPlan CreateDefault()
        {
            var grid = new HideoutPlanGrid();
            grid.AddRoom(-9, -2, 8, 8);
            grid.AddRoom(-1, -10, 4, -7);
            grid.AddRoom(9, -2, 16, 4);
            grid.AddRoom(9, 5, 16, 8);
            grid.AddRoom(-16, -2, -10, 2);
            // Workshop, hall, kitchen, east room and the ruined room with its open passage.
            grid.AddWall(true, -2, 1, 8);
            grid.AddWall(true, 3, -2, 11);
            grid.AddWall(false, 3, -9, 7);
            grid.AddWall(false, 5, -2, 5);
            grid.AddWall(false, 5, 6, 3);

            grid.Openings.AddRange(new[]
            {
                Opening(HideoutPlanOpening.KindDoor, false, 9, -1, true),
                Opening(HideoutPlanOpening.KindSmallDoor, false, 3, -7, false),
                Opening(HideoutPlanOpening.KindSmallDoor, true, 3, 2, false),
                Opening(HideoutPlanOpening.KindSmallDoor, true, -2, 5, false),
                Opening(HideoutPlanOpening.KindSmallDoor, false, -6, 1, false),
                Opening(HideoutPlanOpening.KindWindow, true, -9, 4, false),
                Opening(HideoutPlanOpening.KindWindow, false, 9, -7, false),
                Opening(HideoutPlanOpening.KindWindow, false, 9, 4, false),
                Opening(HideoutPlanOpening.KindWindow, false, -2, 5, true),
                Opening(HideoutPlanOpening.KindWindow, false, -2, -2, true),
                Opening(HideoutPlanOpening.KindWindow, false, -2, -8, true),
                // Not native.
                Opening(HideoutPlanOpening.KindSmallDoor, true, 3, 6, false),
                Opening(HideoutPlanOpening.KindSmallDoor, true, 9, 2, false),
                Opening(HideoutPlanOpening.KindSmallDoor, false, 5, 12, false),
                Opening(HideoutPlanOpening.KindSmallDoor, true, -9, -1, false),
                Opening(HideoutPlanOpening.KindWindow, false, -2, 11, true),
                Opening(HideoutPlanOpening.KindWindow, true, 17, 0, true),
                Opening(HideoutPlanOpening.KindWindow, false, 9, 11, false),
                Opening(HideoutPlanOpening.KindWindow, true, -16, -1, false),
                Opening(HideoutPlanOpening.KindWindow, true, -1, -10, false)
            });
            return grid.ToPlan();
        }

        private static HideoutPlanOpening Opening(string kind, bool vertical, int line, int start, bool flip)
        {
            return new HideoutPlanOpening { Kind = kind, Vertical = vertical, Line = line, Start = start, Flip = flip };
        }
    }

    /// <summary>
    /// A floor plan to read and change. Cell X spans the world from 32 + 64 X to 96 + 64 X, and line X lies at its start.
    /// </summary>
    public sealed class HideoutPlanGrid
    {
        public const float CellSize = 64f;
        public const float Offset = 32f;
        public const int OpeningEdges = 3;
        /// <summary>No plan reaches further than this, whatever the configured limit.</summary>
        public const int HardLimit = 40;

        private const int Bias = 64;

        private readonly Dictionary<int, int> _floor = new Dictionary<int, int>();
        /// <summary>Only cells with one other than the first.</summary>
        private readonly Dictionary<int, int> _finish = new Dictionary<int, int>();
        private readonly HashSet<int> _wallsX = new HashSet<int>();
        private readonly HashSet<int> _wallsZ = new HashSet<int>();

        public HideoutPlanGrid()
        {
        }

        public HideoutPlanGrid(HideoutPlan plan)
        {
            plan = plan ?? HideoutPlan.Default;
            foreach (var run in plan.Floor)
            {
                for (var i = 0; i < run.Length; i++)
                {
                    _floor[Key(run.Start + i, run.Line)] = run.Style;
                    SetFinish(run.Start + i, run.Line, run.Finish);
                }
            }
            foreach (var run in plan.WallsX)
                AddWall(false, run.Line, run.Start, run.Length);
            foreach (var run in plan.WallsZ)
                AddWall(true, run.Line, run.Start, run.Length);
            Openings.AddRange(plan.Openings.Select(o => o.Clone()));
        }

        public List<HideoutPlanOpening> Openings { get; } = new List<HideoutPlanOpening>();

        public int FloorCount
        {
            get { return _floor.Count; }
        }

        public int WallCount
        {
            get { return _wallsX.Count + _wallsZ.Count; }
        }

        public static float ToWorld(int line)
        {
            return Offset + CellSize * line;
        }

        public static int ToCell(float world)
        {
            return (int)Math.Floor((world - Offset) / CellSize);
        }

        public static int ToLine(float world)
        {
            return (int)Math.Round((world - Offset) / CellSize);
        }

        /// <summary>The native house. Its floor and stations stay, so it cannot be taken away.</summary>
        public static bool IsFoundation(int x, int z)
        {
            return x >= -9 && x <= 8 && z >= -2 && z <= 8;
        }

        // ---- reading ---------------------------------------------------------------------

        public bool HasFloor(int x, int z)
        {
            return _floor.ContainsKey(Key(x, z));
        }

        public int StyleAt(int x, int z)
        {
            return _floor.TryGetValue(Key(x, z), out var style) ? style : 0;
        }

        /// <summary>How the walls look from this cell.</summary>
        public int FinishAt(int x, int z)
        {
            return _finish.TryGetValue(Key(x, z), out var finish) ? finish : 0;
        }

        /// <summary>Walls along the four sides of a cell.</summary>
        public int WallsAround(int x, int z)
        {
            return (HasWall(true, x, z) ? 1 : 0) + (HasWall(true, x + 1, z) ? 1 : 0) + (HasWall(false, z, x) ? 1 : 0) + (HasWall(false, z + 1, x) ? 1 : 0);
        }

        /// <summary>Vertical: line is X and at is Z. Otherwise line is Z and at is X. Doors and windows are in walls, so they count.</summary>
        public bool HasWall(bool vertical, int line, int at)
        {
            return (vertical ? _wallsZ : _wallsX).Contains(Key(line, at));
        }

        public HideoutPlanOpening OpeningAt(bool vertical, int line, int at)
        {
            return Openings.Find(o => o.Vertical == vertical && o.Line == line && at >= o.Start && at < o.Start + OpeningEdges);
        }

        /// <summary>A wall with floor on both sides.</summary>
        public bool IsInnerWall(bool vertical, int line, int at)
        {
            return vertical ? HasFloor(line - 1, at) && HasFloor(line, at) : HasFloor(at, line - 1) && HasFloor(at, line);
        }

        public IEnumerable<int[]> Cells()
        {
            return _floor.Select(c => new[] { X(c.Key), Z(c.Key), c.Value });
        }

        /// <summary>Line and position of every edge.</summary>
        public IEnumerable<int[]> Edges(bool vertical)
        {
            return (vertical ? _wallsZ : _wallsX).Select(k => new[] { X(k), Z(k) });
        }

        /// <summary>First and last line of everything built: x0, z0, x1, z1.</summary>
        public int[] Bounds()
        {
            int x0 = int.MaxValue, z0 = int.MaxValue, x1 = int.MinValue, z1 = int.MinValue;
            void Add(int xa, int za, int xb, int zb)
            {
                x0 = Math.Min(x0, xa);
                z0 = Math.Min(z0, za);
                x1 = Math.Max(x1, xb);
                z1 = Math.Max(z1, zb);
            }
            foreach (var c in _floor.Keys)
                Add(X(c), Z(c), X(c) + 1, Z(c) + 1);
            foreach (var k in _wallsX)
                Add(Z(k), X(k), Z(k) + 1, X(k));
            foreach (var k in _wallsZ)
                Add(X(k), Z(k), X(k), Z(k) + 1);
            return x0 > x1 ? new[] { 0, 0, 0, 0 } : new[] { x0, z0, x1, z1 };
        }

        // ---- changing --------------------------------------------------------------------

        public void SetFloor(int x, int z, int style)
        {
            _floor[Key(x, z)] = style;
        }

        public void SetFinish(int x, int z, int finish)
        {
            if (finish > 0)
                _finish[Key(x, z)] = finish;
            else
                _finish.Remove(Key(x, z));
        }

        public void RemoveFloor(int x, int z)
        {
            _finish.Remove(Key(x, z));
            _floor.Remove(Key(x, z));
        }

        public void AddWall(bool vertical, int line, int from, int length)
        {
            for (var i = 0; i < length; i++)
                (vertical ? _wallsZ : _wallsX).Add(Key(line, from + i));
        }

        /// <summary>A door or window in it goes as well.</summary>
        public void RemoveWall(bool vertical, int line, int at)
        {
            if (!(vertical ? _wallsZ : _wallsX).Remove(Key(line, at)))
                return;
            Openings.RemoveAll(o => o.Vertical == vertical && o.Line == line && at >= o.Start && at < o.Start + OpeningEdges);
        }

        /// <summary>Floor with walls around it. Cells are inclusive.</summary>
        public void AddRoom(int x0, int z0, int x1, int z1, int style = 0)
        {
            for (var x = x0; x <= x1; x++)
            {
                for (var z = z0; z <= z1; z++)
                {
                    if (!HasFloor(x, z))
                        SetFloor(x, z, style);
                }
            }
            AddWall(false, z0, x0, x1 - x0 + 1);
            AddWall(false, z1 + 1, x0, x1 - x0 + 1);
            AddWall(true, x0, z0, z1 - z0 + 1);
            AddWall(true, x1 + 1, z0, z1 - z0 + 1);
        }

        // ---- doors and windows -----------------------------------------------------------

        /// <summary>Why a door or window cannot be here as far as walls go, or an empty string. The opening itself is ignored.</summary>
        public string FindOpeningError(HideoutPlanOpening opening)
        {
            for (var i = 0; i < OpeningEdges; i++)
            {
                if (!HasWall(opening.Vertical, opening.Line, opening.Start + i))
                    return "NEEDS 3 WALL TILES";
                var other = OpeningAt(opening.Vertical, opening.Line, opening.Start + i);
                if (other != null && !ReferenceEquals(other, opening))
                    return other.Kind == HideoutPlanOpening.KindWindow ? "WINDOW" : "DOOR";
            }
            for (var i = 1; i < OpeningEdges; i++)
            {
                // Another wall would end in the hole.
                if (HasWall(!opening.Vertical, opening.Start + i, opening.Line) || HasWall(!opening.Vertical, opening.Start + i, opening.Line - 1))
                    return "WALL";
            }
            return string.Empty;
        }

        // ---- ways through the house ------------------------------------------------------

        /// <summary>
        /// Every cell that can be walked to from one of the starts, as cell keys, within one line around the plan.
        /// </summary>
        private HashSet<int> Flood(IEnumerable<int> starts, bool throughOpenings, Func<int, int, bool> allowed)
        {
            var bounds = Bounds();
            var seen = new HashSet<int>();
            var queue = new Queue<int>();
            foreach (var start in starts)
            {
                if (seen.Add(start))
                    queue.Enqueue(start);
            }
            while (queue.Count > 0)
            {
                var key = queue.Dequeue();
                int x = X(key), z = Z(key);
                for (var side = 0; side < 4; side++)
                {
                    int nx = x + (side == 0 ? 1 : side == 1 ? -1 : 0), nz = z + (side == 2 ? 1 : side == 3 ? -1 : 0);
                    if (nx < bounds[0] - 1 || nx > bounds[2] || nz < bounds[1] - 1 || nz > bounds[3])
                        continue;
                    var vertical = side < 2;
                    var line = vertical ? Math.Max(x, nx) : Math.Max(z, nz);
                    var at = vertical ? z : x;
                    if (HasWall(vertical, line, at))
                    {
                        // Only the middle is open, and nobody walks through a window.
                        var opening = throughOpenings ? OpeningAt(vertical, line, at) : null;
                        if (opening == null || opening.Kind == HideoutPlanOpening.KindWindow || opening.Start + 1 != at)
                            continue;
                    }
                    if (allowed != null && !allowed(nx, nz))
                        continue;
                    if (seen.Add(Key(nx, nz)))
                        queue.Enqueue(Key(nx, nz));
                }
            }
            return seen;
        }

        private int Corner()
        {
            var bounds = Bounds();
            return Key(bounds[0] - 1, bounds[1] - 1);
        }

        /// <summary>Everything under the open sky: reachable from outside without a door.</summary>
        private HashSet<int> Outdoors()
        {
            return Flood(new[] { Corner() }, false, null);
        }

        /// <summary>One cell inside of each area without a door, or an empty list.</summary>
        private List<HashSet<int>> SealedAreas()
        {
            var reached = Flood(new[] { Corner() }, true, null);
            var bounds = Bounds();
            var areas = new List<HashSet<int>>();
            var known = new HashSet<int>(reached);
            for (var x = bounds[0]; x < bounds[2]; x++)
            {
                for (var z = bounds[1]; z < bounds[3]; z++)
                {
                    if (known.Contains(Key(x, z)))
                        continue;
                    var area = Flood(new[] { Key(x, z) }, true, null);
                    known.UnionWith(area);
                    areas.Add(area);
                }
            }
            return areas;
        }

        /// <summary>The floor that can be reached from this cell without passing a wall, a door or a window.</summary>
        public List<int[]> RoomAt(int x, int z)
        {
            var cells = new List<int[]>();
            var seen = new HashSet<int>();
            var open = new Queue<int[]>();
            void Visit(int cx, int cz)
            {
                if (HasFloor(cx, cz) && seen.Add(Key(cx, cz)))
                    open.Enqueue(new[] { cx, cz });
            }
            Visit(x, z);
            while (open.Count > 0)
            {
                var c = open.Dequeue();
                cells.Add(c);
                if (!HasWall(true, c[0], c[1]))
                    Visit(c[0] - 1, c[1]);
                if (!HasWall(true, c[0] + 1, c[1]))
                    Visit(c[0] + 1, c[1]);
                if (!HasWall(false, c[1], c[0]))
                    Visit(c[0], c[1] - 1);
                if (!HasWall(false, c[1] + 1, c[0]))
                    Visit(c[0], c[1] + 1);
            }
            return cells;
        }

        public bool HasSealedArea
        {
            get { return SealedAreas().Count > 0; }
        }

        /// <summary>
        /// Puts a door into every area that has none: to another room if possible, as far from corners as possible.
        /// False if there is no place for one.
        /// </summary>
        public bool AddMissingDoors(Func<HideoutPlanOpening, bool> isFree)
        {
            for (var round = 0; round < 16; round++)
            {
                var areas = SealedAreas();
                if (areas.Count == 0)
                    return true;
                HideoutPlanOpening best = null;
                var bestScore = float.MinValue;
                foreach (var area in areas)
                {
                    foreach (var candidate in area.SelectMany(DoorsAround))
                    {
                        int x = candidate.Vertical ? candidate.Line : candidate.Start + 1, z = candidate.Vertical ? candidate.Start + 1 : candidate.Line;
                        var a = candidate.Vertical ? Key(x - 1, z) : Key(x, z - 1);
                        var b = Key(x, z);
                        if (area.Contains(a) == area.Contains(b) || FindOpeningError(candidate).Length > 0 || isFree != null && !isFree(candidate))
                            continue;
                        var other = area.Contains(a) ? b : a;
                        var score = (_floor.ContainsKey(other) ? 100f : 0f) + Straight(candidate, -1) + Straight(candidate, 1);
                        if (score <= bestScore)
                            continue;
                        best = candidate;
                        bestScore = score;
                    }
                }
                if (best == null)
                    return false;
                Openings.Add(best);
            }
            return false;
        }

        private IEnumerable<HideoutPlanOpening> DoorsAround(int cell)
        {
            int x = X(cell), z = Z(cell);
            foreach (var spot in new[] { new[] { 1, x, z }, new[] { 1, x + 1, z }, new[] { 0, z, x }, new[] { 0, z + 1, x } })
            {
                if (HasWall(spot[0] == 1, spot[1], spot[2]))
                    yield return new HideoutPlanOpening { Kind = HideoutPlanOpening.KindSmallDoor, Vertical = spot[0] == 1, Line = spot[1], Start = spot[2] - 1 };
            }
        }

        /// <summary>How far the wall runs on beside a door, up to 4. The door looks best in the middle.</summary>
        private float Straight(HideoutPlanOpening opening, int direction)
        {
            var at = direction < 0 ? opening.Start - 1 : opening.Start + OpeningEdges;
            var length = 0;
            while (length < 4 && HasWall(opening.Vertical, opening.Line, at) && OpeningAt(opening.Vertical, opening.Line, at) == null)
            {
                length++;
                at += direction;
            }
            return Math.Min(length, 2) * 2 + length * 0.1f;
        }

        /// <summary>The areas with a roof, split at walls and doors. The largest comes first.</summary>
        public List<List<int[]>> Rooms()
        {
            var outdoors = Outdoors();
            var known = new HashSet<int>(outdoors);
            var rooms = new List<List<int[]>>();
            foreach (var cell in _floor.Keys.OrderBy(k => k))
            {
                if (known.Contains(cell))
                    continue;
                var room = Flood(new[] { cell }, false, null);
                known.UnionWith(room);
                rooms.Add(room.Where(k => _floor.ContainsKey(k)).Select(k => new[] { X(k), Z(k) }).ToList());
            }
            return rooms.OrderByDescending(r => r.Count).ToList();
        }

        /// <summary>Openings between the main house and the outside. A separate building does not count.</summary>
        public HashSet<HideoutPlanOpening> PerimeterOpenings()
        {
            var outdoors = Outdoors();
            var house = Flood(new[] { Key(0, 6) }, true, (x, z) => !outdoors.Contains(Key(x, z)));
            // The hall itself lies open.
            if (outdoors.Contains(Key(0, 6)))
                house.Clear();
            return new HashSet<HideoutPlanOpening>(Openings.Where(o =>
            {
                int a, b;
                Sides(o, out a, out b);
                return outdoors.Contains(a) && house.Contains(b) || outdoors.Contains(b) && house.Contains(a);
            }));
        }

        /// <summary>The openings of <see cref="PerimeterOpenings"/>, each with the way outside along its axis: -1 or 1.</summary>
        public List<KeyValuePair<HideoutPlanOpening, int>> PerimeterSides()
        {
            var outdoors = Outdoors();
            return PerimeterOpenings().Select(o =>
            {
                Sides(o, out var a, out _);
                return new KeyValuePair<HideoutPlanOpening, int>(o, outdoors.Contains(a) ? -1 : 1);
            }).ToList();
        }

        /// <summary>A gap in the outer walls of the main house, which no barricade can close.</summary>
        public bool IsHouseOpen
        {
            get { return Outdoors().Contains(Key(0, 6)); }
        }

        private static void Sides(HideoutPlanOpening opening, out int a, out int b)
        {
            var middle = opening.Start + 1;
            a = opening.Vertical ? Key(opening.Line - 1, middle) : Key(middle, opening.Line - 1);
            b = opening.Vertical ? Key(opening.Line, middle) : Key(middle, opening.Line);
        }

        // ---- saving ----------------------------------------------------------------------

        public HideoutPlan ToPlan()
        {
            var plan = new HideoutPlan();
            foreach (var row in _floor.GroupBy(c => Z(c.Key)).OrderBy(g => g.Key))
            {
                HideoutPlanRun run = null;
                foreach (var cell in row.OrderBy(c => X(c.Key)))
                {
                    if (run != null && run.Start + run.Length == X(cell.Key) && run.Style == cell.Value && run.Finish == FinishAt(X(cell.Key), row.Key))
                        run.Length++;
                    else
                        plan.Floor.Add(run = new HideoutPlanRun { Line = row.Key, Start = X(cell.Key), Length = 1, Style = cell.Value, Finish = FinishAt(X(cell.Key), row.Key) });
                }
            }
            plan.WallsX = Runs(_wallsX);
            plan.WallsZ = Runs(_wallsZ);
            plan.Openings = Openings.Select(o => o.Clone()).ToList();
            return plan;
        }

        private static List<HideoutPlanRun> Runs(HashSet<int> edges)
        {
            var runs = new List<HideoutPlanRun>();
            foreach (var line in edges.GroupBy(X).OrderBy(g => g.Key))
            {
                HideoutPlanRun run = null;
                foreach (var at in line.Select(Z).OrderBy(v => v))
                {
                    if (run != null && run.Start + run.Length == at)
                        run.Length++;
                    else
                        runs.Add(run = new HideoutPlanRun { Line = line.Key, Start = at, Length = 1 });
                }
            }
            return runs;
        }

        /// <summary>What is wrong with a saved plan, or an empty string.</summary>
        public static string FindError(HideoutPlan plan)
        {
            if (plan == null)
                return string.Empty;
            if (plan.Floor == null || plan.WallsX == null || plan.WallsZ == null || plan.Openings == null)
                return "floor plan is incomplete";
            if (plan.Floor.Concat(plan.WallsX).Concat(plan.WallsZ).Any(r => r == null || r.Style < 0 || r.Finish < 0 || !InRange(r)))
                return "floor plan has an invalid run";
            if (plan.Openings.Any(o => o == null || o.Kind != HideoutPlanOpening.KindDoor && o.Kind != HideoutPlanOpening.KindSmallDoor && o.Kind != HideoutPlanOpening.KindWindow
                || Math.Abs((long)o.Line) > HardLimit || Math.Abs((long)o.Start) > HardLimit))
                return "floor plan has an invalid door or window";
            var grid = new HideoutPlanGrid(plan);
            for (var x = -HardLimit; x <= HardLimit; x++)
            {
                for (var z = -HardLimit; z <= HardLimit; z++)
                {
                    if (IsFoundation(x, z) && !grid.HasFloor(x, z))
                        return "floor plan is missing part of the house";
                }
            }
            return grid.Openings.Any(o => grid.FindOpeningError(o).Length > 0) ? "floor plan has a door or window without a wall" : string.Empty;
        }

        private static bool InRange(HideoutPlanRun run)
        {
            return run.Length > 0 && run.Length <= 2 * HardLimit && Math.Abs((long)run.Line) <= HardLimit && Math.Abs((long)run.Start) <= HardLimit
                && run.Start + run.Length <= HardLimit + 1;
        }

        private static int Key(int x, int z)
        {
            return (x + Bias) * 256 + z + Bias;
        }

        private static int X(int key)
        {
            return key / 256 - Bias;
        }

        private static int Z(int key)
        {
            return key % 256 - Bias;
        }
    }

    /// <summary>Where doors and windows of a plan stand in the world, and under which id their state is saved.</summary>
    public static class HideoutPlanGeometry
    {
        /// <summary>The name of the native prefab, which is also the start of the fixture id.</summary>
        public static string PrefabName(string kind)
        {
            return kind == HideoutPlanOpening.KindWindow ? "Window_2x1" : kind == HideoutPlanOpening.KindDoor ? "Door1" : "DoorSmall1";
        }

        /// <summary>The pivot is not in the middle of the three edges: one edge from the start, or two for a flipped door.</summary>
        public static void Pivot(HideoutPlanOpening opening, out float x, out float z, out float yaw)
        {
            var window = opening.Kind == HideoutPlanOpening.KindWindow;
            var along = HideoutPlanGrid.ToWorld(opening.Start + (opening.Flip == window ? 1 : 2));
            var across = HideoutPlanGrid.ToWorld(opening.Line);
            x = opening.Vertical ? across : along;
            z = opening.Vertical ? along : across;
            // A door runs along Z at yaw 0, a window along X.
            yaw = window ? opening.Vertical ? opening.Flip ? 90f : 270f : opening.Flip ? 180f : 0f
                : opening.Vertical ? opening.Flip ? 180f : 0f : opening.Flip ? 270f : 90f;
        }

        public static string FixtureId(HideoutPlanOpening opening)
        {
            Pivot(opening, out var x, out var z, out _);
            return HideoutState.DefaultLayoutId + "/" + PrefabName(opening.Kind) + "@" + (int)Math.Round(x) + "," + (int)Math.Round(z);
        }
    }
}
