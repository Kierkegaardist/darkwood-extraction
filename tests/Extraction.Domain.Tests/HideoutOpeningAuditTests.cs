using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutOpeningAuditTests
    {
        private const string Door = HideoutPlanOpening.KindSmallDoor;
        private const string Window = HideoutPlanOpening.KindWindow;

        private static readonly ContentCatalog Catalog = Content.Load();
        private static readonly OpeningFacing[] AllButNorth = { OpeningFacing.South, OpeningFacing.East, OpeningFacing.West };

        // ---- plans -----------------------------------------------------------------------

        private static HideoutOpeningReport Audit(HideoutPlanGrid grid)
        {
            Assert.All(grid.Openings, o => Assert.Equal(string.Empty, grid.FindOpeningError(o)));
            return HideoutOpeningPolicy.Analyze(Catalog.Furniture.Structure, grid);
        }

        private static HideoutPlanGrid Empty()
        {
            return new HideoutPlanGrid(new HideoutPlan());
        }

        private static HideoutPlanOpening Put(HideoutPlanGrid grid, string kind, bool vertical, int line, int start)
        {
            var opening = new HideoutPlanOpening { Kind = kind, Vertical = vertical, Line = line, Start = start };
            grid.Openings.Add(opening);
            return opening;
        }

        /// <summary>The foundation as one room of 18 x 11 without a way in.</summary>
        private static HideoutPlanGrid SealedBunker()
        {
            var grid = Empty();
            grid.AddRoom(-9, -2, 8, 8);
            return grid;
        }

        private static HideoutPlanGrid OneDoorBunker()
        {
            var grid = SealedBunker();
            Put(grid, HideoutPlanOpening.KindDoor, false, 9, -1);
            return grid;
        }

        /// <summary>The same room with N3 S3 E1 W1.</summary>
        private static HideoutPlanGrid OpenHouse()
        {
            var grid = OneDoorBunker();
            foreach (var start in new[] { -7, 5 })
                Put(grid, Window, false, 9, start);
            foreach (var start in new[] { -7, -1, 5 })
                Put(grid, Window, false, -2, start);
            Put(grid, Window, true, -9, 2);
            Put(grid, Window, true, 9, 2);
            var report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal("N3 S3 E1 W1", report.CompactSidesText());
            return grid;
        }

        /// <summary>24 x 11 with the whole north wall full of windows and nothing else.</summary>
        private static HideoutPlanGrid NorthOnlyHouse()
        {
            var grid = Empty();
            grid.AddRoom(-9, -2, 14, 8);
            for (var start = -9; start <= 12; start += 3)
                Put(grid, Window, false, 9, start);
            return grid;
        }

        private static TrackedOpening Tracked(HideoutOpeningReport report, HideoutPlanOpening opening)
        {
            return Assert.Single(report.Openings, o => ReferenceEquals(o.Opening, opening));
        }

        private static string Json(HideoutPlan plan)
        {
            return JsonConvert.SerializeObject(plan);
        }

        // ---- the house and the ready-made rooms ------------------------------------------

        [Fact]
        public void DefaultHouseIsCompliantAndTracksExactPositionsAndSides()
        {
            var report = Audit(new HideoutPlanGrid(HideoutPlan.Default));
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal(string.Empty, report.Summary);
            Assert.Equal(HideoutPlan.Default.Openings.Count, report.Openings.Count);
            Assert.Equal(11, report.MainEffectiveOpenings);
            Assert.Equal(11, report.Openings.Count(o => o.Placement == OpeningPlacement.MainPerimeter && o.IsEffectiveExterior));
            Assert.Equal("N4 S4 E1 W2", report.CompactSidesText());
            Assert.Empty(report.MissingSides);
            Assert.Empty(report.SolidWallSpans);
            Assert.Empty(report.ChokeRooms);
            Assert.Empty(report.ShieldedOpenings);
            Assert.Empty(report.FreestandingWalls);

            At("Door1@96,608", 64f, 608f, OpeningFacing.North, 0, 1, OpeningPlacement.MainPerimeter);
            At("Window_2x1@416,-96", 448f, -96f, OpeningFacing.South, 0, -1, OpeningPlacement.MainPerimeter);
            At("Window_2x1@1120,96", 1120f, 128f, OpeningFacing.East, 1, 0, OpeningPlacement.MainPerimeter);
            At("Window_2x1@-544,416", -544f, 384f, OpeningFacing.West, -1, 0, OpeningPlacement.MainPerimeter);
            At("DoorSmall1@-352,224", -320f, 224f, OpeningFacing.None, 0, 0, OpeningPlacement.Interior);
            At("DoorSmall1@160,-352", 192f, -352f, OpeningFacing.North, 0, 1, OpeningPlacement.DetachedPerimeter);
            At("Window_2x1@-32,-480", -32f, -512f, OpeningFacing.West, -1, 0, OpeningPlacement.DetachedPerimeter);

            Assert.Equal(2, report.Buildings.Count);
            var shed = report.Buildings[1];
            Assert.Equal((1, false, 24, 20, 2, 2), (shed.BuildingId, shed.IsMainHouse, shed.FloorCount, shed.PerimeterEdges, shed.EffectiveOpenings, shed.RequiredOpenings));
            Assert.True(shed.Satisfied);
            Assert.Equal(2, report.Openings.Count(o => o.BuildingId == 1));

            void At(string id, float x, float z, OpeningFacing facing, int outX, int outZ, OpeningPlacement placement)
            {
                var one = Assert.Single(report.Openings, o => o.FixtureId == HideoutState.DefaultLayoutId + "/" + id);
                Assert.Equal((x, z, facing, outX, outZ, placement), (one.WorldX, one.WorldZ, one.Facing, one.OutX, one.OutZ, one.Placement));
            }
        }

        public static IEnumerable<object[]> TurnedRooms()
        {
            return Content.Load().Furniture.Rooms.SelectMany(r => Enumerable.Range(0, 4).Select(q => new object[] { r.DisplayName, q }));
        }

        /// <summary>The room as a building of its own beside a compliant house.</summary>
        private static HideoutPlanGrid Detached(string name, int quarters)
        {
            const int x = 20, z = 0;
            var room = new HideoutPlanGrid(Catalog.Furniture.Rooms.Single(r => r.DisplayName == name).Turned(quarters).ToPlan());
            var grid = OpenHouse();
            foreach (var cell in room.Cells())
                grid.SetFloor(cell[0] + x, cell[1] + z, cell[2]);
            foreach (var edge in room.Edges(false))
                grid.AddWall(false, edge[0] + z, edge[1] + x, 1);
            foreach (var edge in room.Edges(true))
                grid.AddWall(true, edge[0] + x, edge[1] + z, 1);
            foreach (var opening in room.Openings.Select(o => o.Clone()))
            {
                opening.Line += opening.Vertical ? x : z;
                opening.Start += opening.Vertical ? z : x;
                grid.Openings.Add(opening);
            }
            return grid;
        }

        [Theory]
        [MemberData(nameof(TurnedRooms))]
        public void AllBuiltInRoomBlueprintsProduceCompliantAdditions(string name, int quarters)
        {
            var grid = Detached(name, quarters);
            var report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal(2, report.Buildings.Count);
            Assert.True(report.Buildings[1].Satisfied);
            Assert.Equal(Catalog.Furniture.Rooms.Single(r => r.DisplayName == name).Openings.Count, report.Buildings[1].EffectiveOpenings);

            // Without any allowance every stretch of solid wall is listed.
            var spans = HideoutOpeningPolicy.Analyze(new StructureConfig { MaxSolidPerimeterSpan = 0 }, grid).SolidWallSpans.Where(s => s.BuildingId == 1).ToList();
            Assert.InRange(spans.Max(s => s.Length), 1, 12);
        }

        [Fact]
        public void EveryReadyMadeRoomIsAuditedAndHasAWindow()
        {
            Assert.Equal(new[] { "BEDROOM", "BUNK ROOM", "SLEEPING HALL", "STORE ROOM", "TRAINING ROOM", "KITCHEN", "LIVING ROOM" },
                Catalog.Furniture.Rooms.Select(r => r.DisplayName));
            Assert.All(Catalog.Furniture.Rooms, r => Assert.Contains(r.Openings, o => o.Kind == Window));
        }

        // ---- exploits --------------------------------------------------------------------

        [Fact]
        public void Exploit1_StrippingWindowsToOneDoorFailsCountSpanAndSides()
        {
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            var outer = Audit(grid).Openings.Where(o => o.Placement != OpeningPlacement.Interior && !o.IsDoor).Select(o => o.Opening).ToList();
            grid.Openings.RemoveAll(outer.Contains);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal(1, report.MainEffectiveOpenings);
            Assert.True(report.MainEffectiveOpenings < report.MainRequiredOpenings);
            Assert.Equal("N1 S0 E0 W0", report.CompactSidesText());
            Assert.Equal(AllButNorth, report.MissingSides);
            Assert.Contains(report.SolidWallSpans, s => s.BuildingId == 0 && s.Length == report.MainPerimeterEdges - 3);
            Assert.StartsWith("OPENINGS 1/", report.Summary);
        }

        [Fact]
        public void Exploit2_ClusteringAllOpeningsOnOneSideFailsDirectionsAndSpan()
        {
            var report = Audit(NorthOnlyHouse());
            Assert.Equal((8, 6), (report.MainEffectiveOpenings, report.MainRequiredOpenings));
            Assert.True(report.Buildings[0].Satisfied);
            Assert.False(report.IsCompliant);
            Assert.Equal(AllButNorth, report.MissingSides);
            Assert.Equal(11 + 24 + 11, Assert.Single(report.SolidWallSpans).Length);
            Assert.Equal("MISSING S/E/W, 1 SOLID WALL", report.Summary);
        }

        [Fact]
        public void Exploit3_InteriorOneDoorPanicRoomFailsChokeCheck()
        {
            var grid = OpenHouse();
            grid.AddRoom(-2, 1, 1, 4);
            var door = Put(grid, Door, false, 1, -2);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal("1 CHOKE", report.Summary);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal(("1-WAY ROOM", 16), (choke.Reason, choke.Cells.Count));
            Assert.Same(door, Assert.Single(choke.ChokeOpenings).Opening);
            Assert.True(Tracked(report, door).IsChokeBridge);
            Assert.Equal(1, report.Openings.Count(o => o.IsChokeBridge));
        }

        [Fact]
        public void Exploit4_MultiRoomRussianDollInnerVaultFailsBridgeCheck()
        {
            var grid = OpenHouse();
            grid.AddRoom(-4, 0, -1, 7);
            grid.AddRoom(0, 0, 3, 7);
            // Two ways between the rooms, so that only the one into both is a bridge.
            var between = new[] { Put(grid, Door, true, 0, 0), Put(grid, Door, true, 0, 5) };
            var bridge = Put(grid, Door, false, 0, -4);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal("CHOKE DOOR", choke.Reason);
            Assert.Same(bridge, Assert.Single(choke.ChokeOpenings).Opening);
            Assert.True(Tracked(report, bridge).IsChokeBridge);
            Assert.All(between, o => Assert.False(Tracked(report, o).IsChokeBridge));
            Assert.Equal(64, choke.Cells.Count);
            Assert.All(choke.Cells, c => Assert.True(c[0] >= -4 && c[0] <= 3 && c[1] >= 0 && c[1] <= 7));
        }

        [Fact]
        public void Exploit5_AdjacentDoubleDoorPanicRoomFailsClusteredEntries()
        {
            var grid = OpenHouse();
            grid.AddRoom(-3, 1, 2, 4);
            var doors = new[] { Put(grid, Door, false, 1, -3), Put(grid, Door, false, 1, 0) };
            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal(("CLUSTERED ENTRIES", 24), (choke.Reason, choke.Cells.Count));
            Assert.Equal(doors, choke.ChokeOpenings.Select(o => o.Opening));
            Assert.DoesNotContain(report.Openings, o => o.IsChokeBridge);

            grid = OpenHouse();
            grid.AddRoom(-2, 1, 1, 4);
            Put(grid, Door, false, 1, -2);
            Put(grid, Window, false, 5, -2);
            report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
        }

        [Fact]
        public void Exploit6_DetachedOneDoorBunkerFails()
        {
            var grid = OpenHouse();
            grid.AddRoom(20, 0, 24, 4);
            var door = Put(grid, Door, false, 0, 21);
            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.True(report.Buildings[0].Satisfied);
            Assert.Equal((1, 1, 2, false), (report.Buildings[1].BuildingId, report.Buildings[1].EffectiveOpenings, report.Buildings[1].RequiredOpenings, report.Buildings[1].Satisfied));
            Assert.Contains("1 DETACHED", report.Summary);
            Assert.Equal("1-WAY ROOM", Assert.Single(report.ChokeRooms).Reason);
            Assert.True(Tracked(report, door).IsChokeBridge);

            Put(grid, Window, false, 5, 21);
            report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.True(report.Buildings[1].Satisfied);
        }

        [Fact]
        public void Exploit7_FreestandingYardWallBlockedAndCurtainMazeShielded()
        {
            var profile = Make.NewCampaign(0);
            var edit = new HideoutPlanEdit { Tool = HideoutPlanTool.Wall, Line = 14, From = 0, Length = 5 };
            Assert.Equal("NEEDS FLOOR", HideoutStructurePolicy.Preview(Catalog.Furniture, profile, edit).Problem);
            edit.Vertical = true;
            edit.Line = 22;
            Assert.Equal("NEEDS FLOOR", HideoutStructurePolicy.Preview(Catalog.Furniture, profile, edit).Problem);

            var legacy = OpenHouse();
            legacy.AddWall(false, 14, 0, 5);
            var report = Audit(legacy);
            Assert.False(report.IsCompliant);
            Assert.Equal("5 YARD WALLS", report.Summary);
            Assert.Equal(Enumerable.Range(0, 5).Select(at => (false, 14, at)), report.FreestandingWalls.Select(w => (w.Vertical, w.Line, w.At)));

            // Walled strips of floor leave a lane one tile wide along the north wall, open only at its far east end.
            var maze = OpenHouse();
            maze.AddRoom(-10, 10, 20, 10);
            maze.AddRoom(-10, 9, -10, 9);
            maze.AddRoom(9, 8, 20, 8);
            report = Audit(maze);
            Assert.False(report.IsCompliant);
            Assert.Empty(report.FreestandingWalls);
            var north = report.Openings.Where(o => !o.Vertical && o.Line == 9).ToList();
            Assert.Equal(3, north.Count);
            Assert.All(north, o => Assert.True(o.Placement == OpeningPlacement.MainPerimeter && o.IsShielded && !o.IsEffectiveExterior));
            Assert.Equal(north, report.ShieldedOpenings);
            Assert.Contains(OpeningFacing.North, report.MissingSides);
            Assert.Contains("3 SHIELDED", report.Summary);
        }

        [Fact]
        public void Exploit8_SawtoothSolidPerimeterStillFailsSolidSpan()
        {
            // A triangle of steps, one tile each, fills the corner east of the house.
            var grid = OpenHouse();
            grid.Openings.RemoveAll(o => o.Vertical && o.Line == 9);
            for (var z = -2; z <= 5; z++)
                grid.RemoveWall(true, 9, z);
            for (var step = 0; step < 8; step++)
            {
                for (var z = -2; z <= 5 - step; z++)
                    grid.SetFloor(9 + step, z, 0);
                grid.AddWall(false, -2, 9 + step, 1);
                grid.AddWall(false, 6 - step, 9 + step, 1);
                grid.AddWall(true, 10 + step, 5 - step, 1);
            }
            Put(grid, Window, true, 9, 6);
            Put(grid, Window, false, -2, 14);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal("1 SOLID WALL", report.Summary);
            var span = Assert.Single(report.SolidWallSpans);
            Assert.Equal((16, 12), (span.Length, span.MaxAllowed));
            var edges = new HashSet<(bool, int, int)>(span.Edges.Select(e => (e.Vertical, e.Line, e.At)));
            Assert.All(span.Edges, e => Assert.DoesNotContain((e.Vertical, e.Line, e.At + 1), edges));
        }

        [Fact]
        public void Exploit9_OneTileOpenGapCannotBypassPerimeterAudit()
        {
            var grid = SealedBunker();
            grid.RemoveWall(false, 9, 0);
            Assert.True(grid.IsHouseOpen);
            Assert.Empty(grid.Openings);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal((1, 5), (report.MainEffectiveOpenings, report.MainRequiredOpenings));
            Assert.Equal(57, Assert.Single(report.SolidWallSpans).Length);
            Assert.Equal(AllButNorth, report.MissingSides);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal("1-WAY ROOM", choke.Reason);
            Assert.Empty(choke.ChokeOpenings);
        }

        [Fact]
        public void Exploit10_UnwalledPatioRingAroundBunkerCannotBypassPerimeterAudit()
        {
            var grid = OneDoorBunker();
            for (var x = -10; x <= 9; x++)
            {
                for (var z = -3; z <= 9; z++)
                {
                    if (!grid.HasFloor(x, z))
                        grid.SetFloor(x, z, 0);
                }
            }
            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal((1, 5), (report.MainEffectiveOpenings, report.MainRequiredOpenings));
            Assert.Equal(55, Assert.Single(report.SolidWallSpans).Length);
            Assert.Equal(AllButNorth, report.MissingSides);
            Assert.Equal("1-WAY ROOM", Assert.Single(report.ChokeRooms).Reason);

            var house = new HideoutPlanGrid(HideoutPlan.Default);
            for (var x = -2; x <= 2; x++)
            {
                for (var z = 9; z <= 11; z++)
                    house.SetFloor(x, z, 0);
            }
            report = Audit(house);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal("N4 S4 E1 W2", report.CompactSidesText());
        }

        // ---- regressions -----------------------------------------------------------------

        private static List<(bool Vertical, int Line, int At)> Walls(HideoutPlanGrid grid, bool borderingFloor)
        {
            return new[] { false, true }.SelectMany(v => grid.Edges(v).Select(e => (Vertical: v, Line: e[0], At: e[1])))
                .Where(e => borderingFloor == (e.Vertical ? grid.HasFloor(e.Line - 1, e.At) || grid.HasFloor(e.Line, e.At) : grid.HasFloor(e.At, e.Line - 1) || grid.HasFloor(e.At, e.Line)))
                .OrderBy(e => e).ToList();
        }

        private static bool AutoFix(HideoutPlanGrid grid)
        {
            return HideoutOpeningPolicy.AutoFix(Catalog.Furniture.Structure, grid);
        }

        [Fact]
        public void AutoFixNeverDemolishesWallsBorderingFloorOnOpenHallOrPavilion()
        {
            // South and east side open: 29 of 58 edges.
            var hall = SealedBunker();
            for (var x = -9; x <= 8; x++)
                hall.RemoveWall(false, -2, x);
            for (var z = -2; z <= 8; z++)
                hall.RemoveWall(true, 9, z);
            hall.AddWall(false, 14, 0, 5);
            var walls = Walls(hall, true);
            Assert.Equal((29, 5), (walls.Count, Walls(hall, false).Count));
            Assert.False(Audit(hall).IsCompliant);

            Assert.True(AutoFix(hall));
            Assert.Equal(walls, Walls(hall, true));
            Assert.Empty(Walls(hall, false));
            Assert.Equal(18 * 11, hall.FloorCount);
            var report = Audit(hall);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal(18 * 11, Assert.Single(report.Buildings).FloorCount);

            // A pavilion with walls on two of four sides.
            var pavilion = OneDoorBunker();
            pavilion.AddRoom(20, 0, 25, 5);
            for (var i = 0; i < 6; i++)
            {
                pavilion.RemoveWall(false, 0, 20 + i);
                pavilion.RemoveWall(true, 26, i);
            }
            walls = Walls(pavilion, true);
            Assert.Equal(58 + 12, walls.Count);
            report = Audit(pavilion);
            Assert.False(report.IsCompliant);
            Assert.Single(report.Buildings);
            Assert.Empty(report.FreestandingWalls);
            Assert.True(AutoFix(pavilion));
            Assert.Equal(walls, Walls(pavilion, true));
            Assert.Equal(18 * 11 + 36, pavilion.FloorCount);
        }

        [Fact]
        public void OpenSlabWithoutEnclosedBuildingReportsNoHouse()
        {
            var slab = Empty();
            for (var x = 20; x <= 25; x++)
            {
                for (var z = 0; z <= 5; z++)
                    slab.SetFloor(x, z, 0);
            }
            var before = Json(slab.ToPlan());
            var report = Audit(slab);
            Assert.False(report.IsCompliant);
            Assert.Equal("NO HOUSE", report.Summary);
            Assert.Empty(report.Buildings);
            Assert.False(AutoFix(slab));
            Assert.Equal(before, Json(slab.ToPlan()));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void OneTileInteriorGapCannotBypassChokeCheck(int width)
        {
            var grid = OpenHouse();
            grid.AddRoom(-3, 1, 2, 4);
            for (var i = 0; i < width; i++)
                grid.RemoveWall(false, 1, -1 + i);

            var report = Audit(grid);
            Assert.False(report.IsCompliant);
            Assert.Equal("1 CHOKE", report.Summary);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal(("1-WAY ROOM", 24), (choke.Reason, choke.Cells.Count));
            Assert.All(choke.Cells, c => Assert.True(c[0] >= -3 && c[0] <= 2 && c[1] >= 1 && c[1] <= 4));
            Assert.Empty(choke.ChokeOpenings);

            Put(grid, Window, false, 5, -2);
            report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
        }

        [Fact]
        public void SplitVaultAndCornerHuddledDoorsFailClusteredEntries()
        {
            var split = SplitVault(-3, 0, out var doors);
            var report = Audit(split);
            Assert.False(report.IsCompliant);
            var choke = Assert.Single(report.ChokeRooms);
            Assert.Equal(("CLUSTERED ENTRIES", 40), (choke.Reason, choke.Cells.Count));
            Assert.All(doors, d => Assert.Contains(choke.ChokeOpenings, o => ReferenceEquals(o.Opening, d)));
            Assert.DoesNotContain(report.Openings, o => o.IsChokeBridge);

            report = Audit(SplitVault(-4, 1, out _));
            Assert.True(report.IsCompliant, report.Summary);

            var corner = OpenHouse();
            corner.AddRoom(-3, 1, 2, 4);
            doors = new[] { Put(corner, Door, false, 1, -3), Put(corner, Door, true, -3, 1) };
            report = Audit(corner);
            Assert.False(report.IsCompliant);
            choke = Assert.Single(report.ChokeRooms);
            Assert.Equal(("CLUSTERED ENTRIES", 24), (choke.Reason, choke.Cells.Count));
            Assert.Equal(doors, choke.ChokeOpenings.Select(o => o.Opening));

            // The second door on the far side.
            corner.Openings.Remove(doors[1]);
            Put(corner, Door, true, 3, 2);
            report = Audit(corner);
            Assert.True(report.IsCompliant, report.Summary);
        }

        /// <summary>Two rooms joined by a door, each with one door in the same wall to the hall.</summary>
        private static HideoutPlanGrid SplitVault(int startA, int startB, out HideoutPlanOpening[] doors)
        {
            var grid = OpenHouse();
            grid.AddRoom(-4, 1, -1, 5);
            grid.AddRoom(0, 1, 3, 5);
            Put(grid, Door, true, 0, 3);
            doors = new[] { Put(grid, Door, false, 1, startA), Put(grid, Door, false, 1, startB) };
            return grid;
        }

        [Fact]
        public void EnclosedCoreBehindOneTileNeckDoesNotCountAsPorchOrExterior()
        {
            // The core covers the east side of the hall. Its neck leads north.
            var grid = OpenHouse();
            grid.AddRoom(9, -2, 16, 8);
            grid.AddRoom(12, 9, 12, 9);
            grid.RemoveWall(false, 9, 12);
            grid.RemoveWall(false, 10, 12);
            var window = Assert.Single(grid.Openings, o => o.Vertical && o.Line == 9);

            var report = Audit(grid);
            Assert.Equal(18 * 11 + 8 * 11 + 1, Assert.Single(report.Buildings).FloorCount);
            var tracked = Tracked(report, window);
            Assert.Equal((OpeningPlacement.Interior, OpeningFacing.None, false), (tracked.Placement, tracked.Facing, tracked.IsEffectiveExterior));
            Assert.True(tracked.RoomA > 0 && tracked.RoomB > 0 && tracked.RoomA != tracked.RoomB);
            Assert.False(report.IsCompliant);
            Assert.Equal(0, report.MainSides[OpeningFacing.East].EffectiveOpenings);
            Assert.Equal(new[] { OpeningFacing.East }, report.MissingSides);
        }

        [Fact]
        public void PerimeterGapsInsideShieldedMazeLaneDoNotCountAsWaysIn()
        {
            var open = OpenHouse();
            CutNorthGaps(open);
            var report = Audit(open);
            Assert.Equal((3, 8), (report.MainSides[OpeningFacing.North].EffectiveOpenings, report.MainEffectiveOpenings));

            var maze = OpenHouse();
            maze.AddRoom(-10, 10, 20, 10);
            maze.AddRoom(-10, 9, -10, 9);
            maze.AddRoom(9, 8, 20, 8);
            Assert.Equal(5, Audit(maze).MainEffectiveOpenings);
            CutNorthGaps(maze);
            Assert.True(maze.IsHouseOpen);
            report = Audit(maze);
            Assert.False(report.IsCompliant);
            Assert.Equal((0, 5), (report.MainSides[OpeningFacing.North].EffectiveOpenings, report.MainEffectiveOpenings));
            Assert.Contains(OpeningFacing.North, report.MissingSides);
        }

        /// <summary>A gap of one tile in place of the middle of each opening in the north wall.</summary>
        private static void CutNorthGaps(HideoutPlanGrid grid)
        {
            foreach (var x in new[] { -6, 0, 6 })
                grid.RemoveWall(false, 9, x);
            Assert.DoesNotContain(grid.Openings, o => !o.Vertical && o.Line == 9);
        }

        [Fact]
        public void AutoFixOnAdjoiningSealedVaultsPrefersReachableRooms()
        {
            var grid = OpenHouse();
            grid.AddRoom(-4, 1, -1, 4);
            grid.AddRoom(0, 1, 3, 4);
            var before = grid.Openings.ToList();
            var walls = Walls(grid, true);
            Assert.Equal(new[] { "SEALED ROOM", "SEALED ROOM" }, Audit(grid).ChokeRooms.Select(c => c.Reason));

            Assert.True(AutoFix(grid));
            var report = Audit(grid);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal(walls, Walls(grid, true));
            Assert.Equal(before, grid.Openings.Take(before.Count));
            var added = report.Openings.Skip(before.Count).ToList();
            Assert.All(added, o => Assert.Equal((Window, OpeningPlacement.Interior), (o.Kind, o.Placement)));
            Assert.InRange(added.Count, 3, 4);
            var hall = Tracked(report, before[0]).RoomA;
            Assert.True(added[0].RoomA == hall || added[0].RoomB == hall);
            var vaults = added.SelectMany(o => new[] { o.RoomA, o.RoomB }).Where(r => r != hall).GroupBy(r => r).ToList();
            Assert.Equal(2, vaults.Count);
            Assert.All(vaults, v => Assert.Equal(2, v.Count()));
        }

        [Fact]
        public void AutoFixRespectsRequireFloorForWallsFalseAndAlreadyCompliantPlans()
        {
            var rules = new StructureConfig { RequireFloorForWalls = false };
            var grid = OpenHouse();
            grid.AddWall(false, 14, 0, 5);
            var before = Json(grid.ToPlan());
            Assert.True(HideoutOpeningPolicy.Analyze(rules, grid).IsCompliant);
            Assert.True(HideoutOpeningPolicy.AutoFix(rules, grid));
            Assert.Equal(before, Json(grid.ToPlan()));

            // Walls stay in a plan that needs windows, too.
            var bunker = OneDoorBunker();
            bunker.AddWall(false, 14, 0, 5);
            Assert.True(HideoutOpeningPolicy.AutoFix(rules, bunker));
            Assert.Equal(5, Walls(bunker, false).Count);

            Assert.True(HideoutOpeningPolicy.AutoFix(new StructureConfig { RequireFloorForWalls = true }, grid));
            Assert.Empty(Walls(grid, false));
        }

        [Fact]
        public void ClosedCourtyardWindowsAreInteriorNotShielded()
        {
            var grid = Empty();
            grid.AddRoom(-9, -2, 19, 8);
            for (var x = 12; x <= 16; x++)
            {
                for (var z = 1; z <= 5; z++)
                    grid.RemoveFloor(x, z);
            }
            foreach (var line in new[] { 1, 6 })
                grid.AddWall(false, line, 12, 5);
            foreach (var line in new[] { 12, 17 })
                grid.AddWall(true, line, 1, 5);
            foreach (var start in new[] { -7, -1, 5, 12 })
            {
                Put(grid, Window, false, 9, start);
                Put(grid, Window, false, -2, start);
            }
            Put(grid, Window, true, -9, 2);
            Put(grid, Window, true, 20, 2);
            var courtyard = Put(grid, Window, true, 12, 2);

            var report = Audit(grid);
            var tracked = Tracked(report, courtyard);
            Assert.Equal((OpeningPlacement.Interior, false, false), (tracked.Placement, tracked.IsShielded, tracked.IsEffectiveExterior));
            Assert.True(tracked.RoomA > 0);
            Assert.Equal(-1, tracked.RoomB);
            Assert.Empty(report.ShieldedOpenings);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal((80, 10), (report.MainPerimeterEdges, report.MainEffectiveOpenings));
        }

        [Fact]
        public void AutoFixOpeningsUndoesCleanlyThroughHideoutUndoService()
        {
            var bunker = OneDoorBunker();
            bunker.AddWall(true, 22, 0, 10);
            var profile = Make.NewCampaign(0);
            profile.Hideout.Plan = bunker.ToPlan();
            profile.HomeInventory.Stash = SerializedInventory.Empty(50);
            foreach (var type in new[] { "wood", "nail" })
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(type, 20), Catalog));
            var store = new MemoryStore(profile);
            var structure = new HideoutStructureService(store, Catalog);
            var undo = new HideoutUndoService(store, Catalog, structure, new HideoutBuildService(store, Catalog));
            var before = store.Current;
            var plan = Json(before.Hideout.Plan);
            var materials = Materials(before);

            var result = structure.AutoFixOpenings();
            Assert.True(result.Success, result.Message);
            undo.Note(before, store.Current);
            Assert.True(structure.Analyze(store.Current).IsCompliant);
            Assert.NotEqual(plan, Json(store.Current.Hideout.Plan));
            // The yard walls are paid back.
            Assert.NotEqual(materials, Materials(store.Current));
            Assert.Equal(1, undo.Count(store.Current));
            Assert.True(undo.IsStructureNext(store.Current));

            result = undo.Undo();
            Assert.True(result.Success, result.Message);
            Assert.Equal(plan, Json(store.Current.Hideout.Plan));
            Assert.Equal(materials, Materials(store.Current));
            Assert.Equal(before.Credits, store.Current.Credits);
            Assert.Equal((0, 0), (undo.Count(store.Current), structure.CountUndo(store.Current)));
            Assert.False(undo.Undo().Success);
        }

        private static List<(string Type, int Amount)> Materials(CampaignProfile profile)
        {
            return InventoryOperations.EnumerateOwned(profile).GroupBy(i => i.TypeId).Select(g => (g.Key, g.Sum(i => i.Amount))).OrderBy(m => m.Key, StringComparer.Ordinal).ToList();
        }

        // ---- repair, saves and sieges ----------------------------------------------------

        [Fact]
        public void WindowsAreFreeAndAutoFixRepairsBunkerAndUndoesCleanly()
        {
            var store = new MemoryStore(Make.NewCampaign(0));
            var service = new HideoutStructureService(store, Catalog);
            Assert.Empty(InventoryOperations.EnumerateOwned(store.Current));
            foreach (var tool in new[] { HideoutPlanTool.DemolishOpening, HideoutPlanTool.Window })
            {
                var edit = new HideoutPlanEdit { Tool = tool, Line = 9, From = 11 };
                var change = service.Preview(store.Current, edit);
                Assert.Equal(string.Empty, change.Problem);
                Assert.Equal(1, change.OpeningsAdded + change.OpeningsRemoved);
                Assert.Empty(change.Cost);
                Assert.Empty(change.Refund);
                var built = service.Apply(edit);
                Assert.True(built.Success, built.Message);
                Assert.Empty(InventoryOperations.EnumerateOwned(store.Current));
            }

            var profile = Make.NewCampaign(0);
            profile.Hideout.Plan = OneDoorBunker().ToPlan();
            var before = Json(profile.Hideout.Plan);
            store = new MemoryStore(profile);
            service = new HideoutStructureService(store, Catalog);
            Assert.False(service.Analyze(store.Current).IsCompliant);

            var result = service.AutoFixOpenings();
            Assert.True(result.Success, result.Message);
            var report = service.Analyze(store.Current);
            Assert.True(report.IsCompliant, report.Summary);
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(store.Current.Hideout.Plan));
            Assert.Empty(InventoryOperations.EnumerateOwned(store.Current));
            Assert.Equal(1, service.CountUndo(store.Current));
            Assert.False(service.AutoFixOpenings().Success);

            result = service.Undo();
            Assert.True(result.Success, result.Message);
            Assert.Equal(before, Json(store.Current.Hideout.Plan));
            Assert.Empty(InventoryOperations.EnumerateOwned(store.Current));
            Assert.Equal(0, service.CountUndo(store.Current));
        }

        [Fact]
        public void LegacyInvalidSaveStillLoadsWithoutFindError()
        {
            var plan = JsonConvert.DeserializeObject<HideoutPlan>(Json(OneDoorBunker().ToPlan()));
            Assert.False(Audit(new HideoutPlanGrid(plan)).IsCompliant);
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(plan));
        }

        [Fact]
        public void PerimeterHeldSiegeBonusRequiresCompliantBase()
        {
            var bunker = OneDoorBunker();
            bunker.AddRoom(-2, 1, 1, 4);
            Put(bunker, Door, false, 1, -2);
            Put(bunker, Door, false, 5, -2);
            Put(bunker, Door, true, -2, 1);
            Assert.False(IsHeld(bunker));

            // Eight boarded windows in the perimeter, but all in one wall.
            var clustered = NorthOnlyHouse();
            Assert.Equal(8, clustered.PerimeterOpenings().Count);
            Assert.False(IsHeld(clustered));

            Assert.True(IsHeld(OpenHouse()));
        }

        /// <summary>Wins a siege with boards on every door and window.</summary>
        private static bool IsHeld(HideoutPlanGrid grid)
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.Plan = grid.ToPlan();
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege",
                ThreatTier = 1,
                Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = SiegeOutcomeKind.Victory,
                CapturedSurvivors = profile.HomeInventory.ToLoadout(),
                CapturedFortifications = HideoutFortificationCatalog.GetSpecs(profile.Hideout).Select(s => new HideoutFortificationRecord
                {
                    FixtureId = s.FixtureId, Kind = s.Kind, DoorHealth = s.BaseDoorHealth, MaxDoorHealth = s.BaseDoorHealth,
                    Barricaded = true, BarricadeHealth = 180, MaxBarricadeHealth = 180
                }).ToList()
            };
            Assert.True(profile.ActiveSiege.CapturedFortifications.Count >= SiegeSettlementCalculator.PerimeterHeldBarricades);
            SiegeSettlementCalculator.Settle(profile, "siege", Catalog, out var report);
            var held = report.BonusNotes.Contains("PERIMETER HELD", StringComparison.Ordinal);
            Assert.Equal(SiegeSettlementCalculator.VictoryCreditsPerTier + (held ? SiegeSettlementCalculator.PerimeterHeldCredits : 0), report.CreditsDelta);
            return held;
        }
    }
}
