using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>A rectangle on the ground in world units.</summary>
    public struct PlanBox
    {
        public float X0;
        public float Z0;
        public float X1;
        public float Z1;

        /// <param name="vertical">Along Z instead of along X.</param>
        public static PlanBox Along(bool vertical, float from, float to, float across0, float across1)
        {
            return vertical ? new PlanBox { X0 = across0, X1 = across1, Z0 = from, Z1 = to } : new PlanBox { X0 = from, X1 = to, Z0 = across0, Z1 = across1 };
        }

        public bool Contains(float x, float z)
        {
            return x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
        }
    }

    /// <summary>Walls in a row without a door or window between them.</summary>
    public struct PlanWall
    {
        public bool Vertical;
        public bool Inner;
        /// <summary>What is seen of it.</summary>
        public PlanBox Art;
        /// <summary>What stops people and bullets.</summary>
        public PlanBox Body;
    }

    /// <summary>
    /// Where floor and walls of a plan lie in the world, so that nothing of the ground or of the painted house shows between them.
    /// Floor always reaches the middle of the wall.
    /// </summary>
    public static class HideoutPlanSurface
    {
        public const float InnerArt = 10f;
        public const float OuterArt = 20f;
        private const float InnerBody = 8f;
        private const float OuterBody = 16f;
        /// <summary>How far a wall reaches into the frame of a door or window.</summary>
        private const float FrameOverlap = 10f;
        /// <summary>The walls in the painted floor are a little wider than the ones that stand on them.</summary>
        private const float PaintMargin = 2f;
        /// <summary>The dirt painted along the outside of the walls.</summary>
        private const float PaintedRim = 6f;
        /// <summary>Tiles of the board picture before it is mirrored, so that it has no seams.</summary>
        private const int PictureCells = 14;
        private const int PictureSide = 16;

        private static readonly HideoutPlanGrid Native = new HideoutPlanGrid(HideoutPlan.Default);

        /// <summary>The native house in its picture, up to the outer edge of its walls. Around it are rubble, cables and the shed.</summary>
        public static readonly PlanBox PaintedHouse = new PlanBox { X0 = -544f - OuterArt, Z0 = -96f - OuterArt, X1 = 608f + OuterArt, Z1 = 608f + OuterArt };

        public static List<PlanWall> Walls(HideoutPlanGrid grid)
        {
            var walls = new List<PlanWall>();
            foreach (var vertical in new[] { false, true })
            {
                foreach (var line in grid.Edges(vertical).GroupBy(e => e[0]))
                {
                    var ats = line.Select(e => e[1]).OrderBy(a => a).ToList();
                    for (var i = 0; i < ats.Count;)
                    {
                        var from = ats[i++];
                        if (grid.OpeningAt(vertical, line.Key, from) != null)
                            continue;
                        var inner = grid.IsInnerWall(vertical, line.Key, from);
                        var to = from + 1;
                        for (; i < ats.Count && ats[i] == to && grid.OpeningAt(vertical, line.Key, to) == null && grid.IsInnerWall(vertical, line.Key, to) == inner; i++)
                            to++;
                        walls.Add(new PlanWall
                        {
                            Vertical = vertical, Inner = inner,
                            Art = Box(grid, vertical, line.Key, from, to, inner, InnerArt, OuterArt),
                            Body = Box(grid, vertical, line.Key, from, to, inner, InnerBody, OuterBody)
                        });
                    }
                }
            }
            return walls;
        }

        private static PlanBox Box(HideoutPlanGrid grid, bool vertical, int line, int from, int to, bool inner, float innerHalf, float outerHalf)
        {
            var half = inner ? innerHalf : outerHalf;
            var across = HideoutPlanGrid.ToWorld(line);
            return PlanBox.Along(vertical, HideoutPlanGrid.ToWorld(from) - Reach(grid, vertical, line, from, from - 1, half, innerHalf, outerHalf),
                HideoutPlanGrid.ToWorld(to) + Reach(grid, vertical, line, to, to, half, innerHalf, outerHalf), across - half, across + half);
        }

        /// <summary>How far a wall sticks out past its last tile: into a door frame, or as much as fills the corner with the walls that cross it there.</summary>
        private static float Reach(HideoutPlanGrid grid, bool vertical, int line, int corner, int next, float half, float innerHalf, float outerHalf)
        {
            if (grid.HasWall(vertical, line, next))
                return grid.OpeningAt(vertical, line, next) != null ? FrameOverlap : 0f;
            var crossing = new[] { line - 1, line }.Where(at => grid.HasWall(!vertical, corner, at)).Select(at => grid.IsInnerWall(!vertical, corner, at) ? innerHalf : outerHalf).ToList();
            return crossing.Count > 0 ? crossing.Max() : half;
        }

        /// <summary>
        /// Floor in the painted house where a wall is painted that no longer stands there, or is thinner now.
        /// </summary>
        public static List<PlanBox> Patches(HideoutPlanGrid grid)
        {
            var patches = new List<PlanBox>();
            foreach (var vertical in new[] { false, true })
            {
                foreach (var edge in Native.Edges(vertical))
                {
                    int line = edge[0], at = edge[1];
                    bool before = vertical ? HideoutPlanGrid.IsFoundation(line - 1, at) : HideoutPlanGrid.IsFoundation(at, line - 1);
                    bool after = vertical ? HideoutPlanGrid.IsFoundation(line, at) : HideoutPlanGrid.IsFoundation(at, line);
                    if (!before && !after)
                        continue;
                    // The extension was not there when the house was painted.
                    var painted = before && after ? InnerArt : OuterArt;
                    if (grid.HasWall(vertical, line, at) && grid.OpeningAt(vertical, line, at) == null && (grid.IsInnerWall(vertical, line, at) ? InnerArt : OuterArt) >= painted)
                        continue;
                    float half = painted + PaintMargin, across = HideoutPlanGrid.ToWorld(line);
                    if (grid.OpeningAt(vertical, line, at) != null)
                    {
                        // Up to the door or window itself, and not out from under the walls next to it.
                        patches.Add(PlanBox.Along(vertical, HideoutPlanGrid.ToWorld(at), HideoutPlanGrid.ToWorld(at + 1),
                            HasFloorBeside(grid, vertical, line, at, -1) ? across - half : across, HasFloorBeside(grid, vertical, line, at, 0) ? across + half : across));
                        continue;
                    }
                    patches.Add(PlanBox.Along(vertical, HideoutPlanGrid.ToWorld(at) - half, HideoutPlanGrid.ToWorld(at + 1) + half, across - half, across + half));
                }
            }
            return patches;
        }

        /// <summary>The outer half of every door and window that leads outside. No floor belongs there, not even the painted one.</summary>
        public static List<PlanBox> Doorsteps(HideoutPlanGrid grid)
        {
            const float reach = OuterArt + PaintedRim;
            var found = new List<PlanBox>();
            foreach (var opening in grid.Openings)
            {
                for (var at = opening.Start; at < opening.Start + HideoutPlanGrid.OpeningEdges; at++)
                {
                    float across = HideoutPlanGrid.ToWorld(opening.Line), from = HideoutPlanGrid.ToWorld(at), to = HideoutPlanGrid.ToWorld(at + 1);
                    if (!HasFloorBeside(grid, opening.Vertical, opening.Line, at, -1))
                        found.Add(PlanBox.Along(opening.Vertical, from, to, across - reach, across));
                    if (!HasFloorBeside(grid, opening.Vertical, opening.Line, at, 0))
                        found.Add(PlanBox.Along(opening.Vertical, from, to, across, across + reach));
                }
            }
            return found;
        }

        /// <param name="side">-1 for the tile before the wall line, 0 for the one after it.</param>
        private static bool HasFloorBeside(HideoutPlanGrid grid, bool vertical, int line, int at, int side)
        {
            return vertical ? grid.HasFloor(line + side, at) : grid.HasFloor(at, line + side);
        }

        /// <summary>
        /// Where a point lies in the native board picture, from 0 to 1. It is clear along its edges. Along the boards it is mirrored every
        /// other time, across them it starts again, which looks like the joint between two boards.
        /// </summary>
        /// <param name="inside">A point in the same tile, as both ends of a tile may lie on a seam.</param>
        public static float InPicture(float at, float inside, bool acrossBoards)
        {
            const float half = PictureCells * HideoutPlanGrid.CellSize, side = PictureSide * HideoutPlanGrid.CellSize;
            var start = (float)Math.Floor((inside - HideoutPlanGrid.Offset) / (2f * half)) * 2f * half + HideoutPlanGrid.Offset;
            var along = at - start;
            return (HideoutPlanGrid.CellSize + (inside - start < half ? along : acrossBoards ? along - half : 2f * half - along)) / side;
        }

        /// <summary>How dark the floor is here, from 0 to 1: darkest at the foot of the walls.</summary>
        /// <param name="walls">Of this grid.</param>
        public static float ShadeAt(List<PlanWall> walls, float x, float z, float reach)
        {
            float x1 = 1f, z1 = 1f;
            foreach (var wall in walls)
            {
                var a = wall.Art;
                float dx = Math.Max(0f, Math.Max(a.X0 - x, x - a.X1)), dz = Math.Max(0f, Math.Max(a.Z0 - z, z - a.Z1));
                if (dx >= reach || dz >= reach)
                    continue;
                var share = Math.Min(1f, (float)Math.Sqrt(dx * dx + dz * dz) / reach);
                // Walls of both directions add up in the corners, those in one row do not.
                if (wall.Vertical)
                    x1 = Math.Min(x1, share);
                else
                    z1 = Math.Min(z1, share);
            }
            return 1f - Smooth(x1) * Smooth(z1);
        }

        private static float Smooth(float t)
        {
            return t * (2f - t);
        }
    }
}
