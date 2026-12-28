using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutPlanSurfaceTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();
        private const float Cell = HideoutPlanGrid.CellSize;

        /// <summary>The house after that many strokes at random places.</summary>
        private static HideoutPlanGrid Random(int seed, int strokes)
        {
            var rng = new Random(seed);
            var profile = Make.NewCampaign(0);
            for (var i = 0; i < strokes; i++)
            {
                int x = rng.Next(-18, 16), z = rng.Next(-16, 12), w = rng.Next(2, 7), d = rng.Next(2, 7);
                var tools = new[] { HideoutPlanTool.Room, HideoutPlanTool.Room, HideoutPlanTool.Floor, HideoutPlanTool.Wall, HideoutPlanTool.SmallDoor, HideoutPlanTool.Door,
                    HideoutPlanTool.Window, HideoutPlanTool.DemolishArea, HideoutPlanTool.DemolishWall, HideoutPlanTool.DemolishOpening };
                var edit = new HideoutPlanEdit { Tool = tools[rng.Next(tools.Length)], X0 = x, Z0 = z, X1 = x + w, Z1 = z + d, Vertical = rng.Next(2) == 0, Line = rng.Next(-12, 12),
                    From = rng.Next(-12, 10), Length = rng.Next(1, 6), Flip = rng.Next(2) == 0 };
                var change = HideoutStructurePolicy.Preview(Catalog.Furniture, profile, edit);
                if (change.Problem.Length == 0)
                    profile.Hideout.Plan = change.After;
            }
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(HideoutStructurePolicy.PlanOf(profile)));
            return new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(profile));
        }

        public static IEnumerable<object[]> Plans()
        {
            yield return new object[] { 0, 0 };
            for (var seed = 1; seed <= 40; seed++)
                yield return new object[] { seed, 30 };
        }

        [Fact]
        public void RandomHousesReallyDiffer()
        {
            var sizes = Enumerable.Range(1, 40).Select(s => Random(s, 30)).Select(g => g.FloorCount * 1000 + g.WallCount).Distinct().Count();
            Assert.True(sizes > 30, sizes + " different houses");
        }

        [Theory]
        [MemberData(nameof(Plans))]
        public void WallsMeetInEveryCornerWithoutGapsOrKnobs(int seed, int strokes)
        {
            var grid = Random(seed, strokes);
            var walls = HideoutPlanSurface.Walls(grid);
            foreach (var vertical in new[] { false, true })
            {
                foreach (var edge in grid.Edges(vertical).Where(e => grid.OpeningAt(vertical, e[0], e[1]) == null))
                {
                    // Every wall tile is painted in its full width from end to end.
                    var half = grid.IsInnerWall(vertical, edge[0], edge[1]) ? HideoutPlanSurface.InnerArt : HideoutPlanSurface.OuterArt;
                    float across = HideoutPlanGrid.ToWorld(edge[0]), from = HideoutPlanGrid.ToWorld(edge[1]);
                    foreach (var side in new[] { -half + 0.5f, half - 0.5f })
                    {
                        for (var at = 0.5f; at < Cell; at += 7f)
                            Assert.Contains(walls, w => vertical ? w.Art.Contains(across + side, from + at) : w.Art.Contains(from + at, across + side));
                    }
                }
            }
            var bounds = grid.Bounds();
            for (var x = bounds[0]; x <= bounds[2]; x++)
            {
                for (var z = bounds[1]; z <= bounds[3]; z++)
                {
                    float px = HideoutPlanGrid.ToWorld(x), pz = HideoutPlanGrid.ToWorld(z);
                    var across = new[] { x - 1, x }.Where(at => grid.HasWall(false, z, at)).Select(at => grid.IsInnerWall(false, z, at)).ToList();
                    var along = new[] { z - 1, z }.Where(at => grid.HasWall(true, x, at)).Select(at => grid.IsInnerWall(true, x, at)).ToList();
                    if (across.Count == 0 || along.Count == 0)
                        continue;
                    // The outside of a corner is filled as wide as its walls are, and nothing sticks out of it on a side without one.
                    float hx = along.Contains(false) ? HideoutPlanSurface.OuterArt : HideoutPlanSurface.InnerArt, hz = across.Contains(false) ? HideoutPlanSurface.OuterArt : HideoutPlanSurface.InnerArt;
                    foreach (var sx in new[] { -1, 1 })
                    {
                        foreach (var sz in new[] { -1, 1 }.Where(d => !grid.HasWall(false, z, sx > 0 ? x : x - 1) && !grid.HasWall(true, x, d > 0 ? z : z - 1)))
                            Assert.Contains(walls, w => w.Art.Contains(px + sx * (hx - 0.5f), pz + sz * (hz - 0.5f)));
                    }
                    if (!grid.HasWall(false, z, x))
                        Assert.DoesNotContain(walls, w => !w.Vertical && w.Art.Contains(px + hx + 0.5f, pz));
                    if (!grid.HasWall(false, z, x - 1))
                        Assert.DoesNotContain(walls, w => !w.Vertical && w.Art.Contains(px - hx - 0.5f, pz));
                    if (!grid.HasWall(true, x, z))
                        Assert.DoesNotContain(walls, w => w.Vertical && w.Art.Contains(px, pz + hz + 0.5f));
                    if (!grid.HasWall(true, x, z - 1))
                        Assert.DoesNotContain(walls, w => w.Vertical && w.Art.Contains(px, pz - hz - 0.5f));
                }
            }
        }

        /// <summary>Whatever is painted of the old walls is under a wall that is at least as wide, or under a patch.</summary>
        [Theory]
        [MemberData(nameof(Plans))]
        public void NothingOfThePaintedWallsShows(int seed, int strokes)
        {
            var grid = Random(seed, strokes);
            var walls = HideoutPlanSurface.Walls(grid);
            var patches = HideoutPlanSurface.Patches(grid);
            var native = HideoutPlanSurface.Walls(new HideoutPlanGrid(HideoutPlan.Default));
            // The walls of the house as it was painted, without the later wings.
            var house = new HideoutPlanGrid(HideoutPlan.Default);
            foreach (var cell in house.Cells().Where(c => !HideoutPlanGrid.IsFoundation(c[0], c[1])).ToList())
                house.RemoveFloor(cell[0], cell[1]);
            foreach (var vertical in new[] { false, true })
            {
                foreach (var edge in house.Edges(vertical).ToList())
                {
                    int line = edge[0], at = edge[1];
                    bool inner = house.IsInnerWall(vertical, line, at), any = vertical ? house.HasFloor(line - 1, at) || house.HasFloor(line, at) : house.HasFloor(at, line - 1) || house.HasFloor(at, line);
                    if (!any || HideoutPlan.Default.Openings.Any(o => o.Vertical == vertical && o.Line == line && at >= o.Start && at < o.Start + 3))
                        continue;
                    var half = inner ? HideoutPlanSurface.InnerArt : HideoutPlanSurface.OuterArt;
                    float across = HideoutPlanGrid.ToWorld(line), from = HideoutPlanGrid.ToWorld(at);
                    for (var side = -half + 0.5f; side < half; side += half / 2f)
                    {
                        for (var along = 1f; along < Cell; along += 10f)
                        {
                            float x = vertical ? across + side : from + along, z = vertical ? from + along : across + side;
                            Assert.True(walls.Exists(w => w.Art.Contains(x, z)) || patches.Exists(p => p.Contains(x, z)), $"{seed}: {x} {z}");
                        }
                    }
                }
            }
            Assert.NotEmpty(native);
        }

        [Fact]
        public void TheCleanFloorsAreTheTilesOfTheHouse()
        {
            for (var x = -20; x < 20; x++)
            {
                for (var z = -20; z < 20; z++)
                {
                    float cx = HideoutPlanGrid.ToWorld(x) + Cell / 2f, cz = HideoutPlanGrid.ToWorld(z) + Cell / 2f;
                    var rooms = Catalog.HideoutVisuals.Rooms.Count(r => r.Rects.Any(q => cx > q.X0 && cx < q.X1 && cz > q.Z0 && cz < q.Z1));
                    Assert.Equal(HideoutPlanGrid.IsFoundation(x, z) ? 1 : 0, rooms);
                }
            }
            Assert.All(Catalog.HideoutVisuals.Rooms.SelectMany(r => r.Rects), q => Assert.All(new[] { q.X0, q.X1, q.Z0, q.Z1 }, v => Assert.Equal(v, HideoutPlanGrid.ToWorld(HideoutPlanGrid.ToLine(v)))));
        }

        [Fact]
        public void TheBoardPictureHasNoSeams()
        {
            for (var line = -45; line <= 45; line++)
            {
                var at = HideoutPlanGrid.ToWorld(line);
                Assert.Equal(HideoutPlanSurface.InPicture(at, at - 1f, false), HideoutPlanSurface.InPicture(at, at + 1f, false), 4);
                Assert.InRange(HideoutPlanSurface.InPicture(at, at + 1f, true), 64f / 1024f - 0.0001f, 960f / 1024f + 0.0001f);
            }
        }

        [Fact]
        public void NoFloorShowsOutsideOfDoorsAndWindows()
        {
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            var steps = HideoutPlanSurface.Doorsteps(grid);
            var patches = HideoutPlanSurface.Patches(grid);
            foreach (var opening in grid.Openings)
            {
                float across = HideoutPlanGrid.ToWorld(opening.Line), middle = HideoutPlanGrid.ToWorld(opening.Start) + 1.5f * Cell;
                foreach (var side in new[] { -15f, 15f })
                {
                    float x = opening.Vertical ? across + side : middle, z = opening.Vertical ? middle : across + side;
                    var inside = grid.HasFloor(HideoutPlanGrid.ToCell(x), HideoutPlanGrid.ToCell(z));
                    Assert.Equal(!inside, steps.Exists(s => s.Contains(x, z)));
                    Assert.True(inside || !patches.Exists(p => p.Contains(x, z)));
                }
            }
        }

        [Fact]
        public void TheShedIsARoomLikeAnyOther()
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "fixture/generator", WorldX = 900, WorldZ = 0 });
            var change = HideoutStructurePolicy.Preview(Catalog.Furniture, profile, new HideoutPlanEdit { Tool = HideoutPlanTool.DemolishArea, X0 = -1, Z0 = -10, X1 = 4, Z1 = -7 });
            Assert.Equal(string.Empty, change.Problem);
            Assert.Equal(24, change.FloorRemoved);
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(change.After));
            Assert.DoesNotContain(new HideoutPlanGrid(change.After).Edges(false), e => e[0] <= -6);
        }

        [Fact]
        public void TheGeneratorIsInTheWayOnlyWhereItStands()
        {
            var profile = Make.NewCampaign(0);
            var wall = new HideoutPlanEdit { Tool = HideoutPlanTool.Wall, Vertical = true, Line = 4, From = -9, Length = 2 };
            Assert.Equal("GENERATOR", HideoutStructurePolicy.Preview(Catalog.Furniture, profile, wall).Problem);
            profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "fixture/generator", WorldX = 900, WorldZ = 0 });
            Assert.NotEqual("GENERATOR", HideoutStructurePolicy.Preview(Catalog.Furniture, profile, wall).Problem);
        }
    }
}
