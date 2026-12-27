using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutStructureTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static (MemoryStore Store, HideoutStructureService Service) Rich(int each = 400)
        {
            var profile = Make.NewCampaign(20000);
            profile.HomeInventory.Stash = SerializedInventory.Empty(200);
            foreach (var type in new[] { "wood", "nail" })
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(type, each), Catalog));
            var store = new MemoryStore(profile);
            return (store, new HideoutStructureService(store, Catalog));
        }

        private static (int Wood, int Nails) Owned(MemoryStore store)
        {
            var items = InventoryOperations.EnumerateOwned(store.Current).ToList();
            return (InventoryOperations.CountItems(items, "wood"), InventoryOperations.CountItems(items, "nail"));
        }

        private static HideoutPlanEdit Area(HideoutPlanTool tool, int x0, int z0, int x1, int z1, int style = 0)
        {
            return new HideoutPlanEdit { Tool = tool, X0 = x0, Z0 = z0, X1 = x1, Z1 = z1, Style = style };
        }

        private static HideoutPlanEdit Edge(HideoutPlanTool tool, bool vertical, int line, int from, int length = 1, bool flip = false)
        {
            return new HideoutPlanEdit { Tool = tool, Vertical = vertical, Line = line, From = from, Length = length, Flip = flip };
        }

        private static HideoutPlanGrid Grid(MemoryStore store)
        {
            return new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(store.Current));
        }

        [Fact]
        public void TheDefaultHouseIsSoundAndKeepsTheNativeFixtures()
        {
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(HideoutPlan.Default));
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            Assert.False(grid.HasSealedArea || grid.IsHouseOpen);
            // Workshop, hall, kitchen with the ruined room, east room, two rooms in the east wing, west room, shed.
            Assert.Equal(8, grid.Rooms().Count);
            Assert.Equal(new[] { -16, -10, 17, 9 }, grid.Bounds());

            var specs = HideoutFortificationCatalog.GetSpecs(new HideoutState());
            var native = HideoutFortificationCatalog.GetSpecs("med_hideout_04", 1).Select(s => s.FixtureId).ToList();
            // The east window made way for the door to the wing.
            Assert.Equal(new[] { "med_hideout_04/Window_2x1@608,224" }, native.Except(specs.Select(s => s.FixtureId)));
            Assert.Equal(specs.Count, specs.Select(s => s.FixtureId).Distinct().Count());
            Assert.Equal(specs.Count, specs.Select(s => s.DisplayName).Distinct().Count());
            Assert.True(specs.Single(s => s.FixtureId == "med_hideout_04/Window_2x1@-544,416").InitiallyBarricaded);
            Assert.True(specs.Single(s => s.FixtureId == "med_hideout_04/DoorSmall1@-96,416").InitiallyDestroyed);
            Assert.Equal(1, specs.Count(s => s.IsPerimeterDefense && s.Kind == "door"));
            Assert.Equal(11, specs.Count(s => s.IsPerimeterDefense));
            Assert.False(specs.Single(s => s.FixtureId == "med_hideout_04/DoorSmall1@160,-352").IsPerimeterDefense);
        }

        [Fact]
        public void ARoomGetsItsWallsPaintedPaidAndUndone()
        {
            var finishes = Catalog.Furniture.Structure.WallFinishes;
            Assert.True(finishes.Count > 1 && finishes[0].Image.Length == 0);
            Assert.All(finishes.Skip(1), f => Assert.True(f.Image.Length > 0 && f.Depth > 0f && f.Length > 0f && f.Price.Materials.TrueForAll(m => Catalog.FindItem(m.TypeId) != null), f.DisplayName));

            var (store, service) = Rich();
            var planks = finishes.FindIndex(f => f.DisplayName == "PLANKS");
            var paint = Area(HideoutPlanTool.Finish, 0, 6, 0, 6, planks);
            Assert.StartsWith("UPGRADES", service.Preview(store.Current, paint).Problem);
            store.Current.Upgrades.SmugglerStashLevel = 3;
            Assert.Equal("NO ROOM HERE", service.Preview(store.Current, Area(HideoutPlanTool.Finish, 25, 20, 25, 20, planks)).Problem);

            var before = Owned(store);
            var room = Grid(store).RoomAt(0, 6);
            var tiles = room.Sum(c => Grid(store).WallsAround(c[0], c[1]));
            Assert.True(service.Apply(paint).Success);
            Assert.Equal((before.Wood - (tiles + 14) / 15, before.Nails), Owned(store));
            Assert.All(room, c => Assert.Equal(planks, Grid(store).FinishAt(c[0], c[1])));
            Assert.Equal(room.Count, Grid(store).Cells().Count(c => Grid(store).FinishAt(c[0], c[1]) > 0));
            Assert.Equal("NOTHING TO CHANGE", service.Preview(store.Current, paint).Problem);

            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<HideoutPlan>(Newtonsoft.Json.JsonConvert.SerializeObject(store.Current.Hideout.Plan));
            Assert.True(HideoutStructureService.SamePlan(store.Current.Hideout.Plan, copy) && HideoutPlanGrid.FindError(copy).Length == 0);
            var blueprint = RoomBlueprint.Copy(Catalog.Furniture, store.Current, 0, 6);
            for (var turn = 0; turn < 4; turn++)
            {
                var turned = new HideoutPlanGrid(blueprint.Turned(turn).Plan);
                Assert.All(turned.Cells(), c => Assert.Equal(planks, turned.FinishAt(c[0], c[1])));
            }

            Assert.True(service.Undo().Success);
            Assert.Equal(before, Owned(store));
            Assert.Equal(0, Grid(store).FinishAt(0, 6));
        }

        [Fact]
        public void ThePlanSurvivesBeingWrittenAndRead()
        {
            var plan = HideoutPlan.Default;
            var copy = Newtonsoft.Json.JsonConvert.DeserializeObject<HideoutPlan>(Newtonsoft.Json.JsonConvert.SerializeObject(plan));
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(copy));
            Assert.Equal(Newtonsoft.Json.JsonConvert.SerializeObject(plan), Newtonsoft.Json.JsonConvert.SerializeObject(new HideoutPlanGrid(copy).ToPlan()));
        }

        [Fact]
        public void ARoomComesWithWallsAndADoorAndCostsWhatThePreviewSays()
        {
            var (store, service) = Rich();
            var edit = Area(HideoutPlanTool.Room, -4, -3, -8, -7);
            var change = service.Preview(store.Current, edit);
            Assert.Equal(string.Empty, change.Problem);
            Assert.Equal((25, 15, 1, true), (change.FloorAdded, change.WallsAdded, change.OpeningsAdded, change.DoorIncluded));
            var cost = change.Cost.ToDictionary(c => c.Key, c => c.Value);
            Assert.Equal((3 + 3 + 1, 3 + 2), (cost["wood"], cost["nail"]));

            var before = Owned(store);
            var result = service.Apply(edit);
            Assert.True(result.Success, result.Message);
            Assert.Equal((before.Wood - 7, before.Nails - 5), Owned(store));
            var grid = Grid(store);
            Assert.False(grid.HasSealedArea);
            Assert.Equal(9, grid.Rooms().Count);
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(store.Current.Hideout.Plan));
        }

        [Fact]
        public void UndoReturnsEverythingInReverseOrder()
        {
            var (store, service) = Rich();
            var before = Owned(store);
            Assert.True(service.Apply(Area(HideoutPlanTool.Room, -8, -7, -4, -3)).Success);
            var middle = Owned(store);
            Assert.True(service.Apply(Area(HideoutPlanTool.DemolishArea, -8, -7, -4, -3)).Success);
            Assert.NotEqual(middle, Owned(store));
            Assert.Equal(2, service.CountUndo(store.Current));
            Assert.True(service.Undo().Success);
            Assert.Equal(middle, Owned(store));
            Assert.True(Grid(store).HasFloor(-6, -5));
            Assert.True(service.Undo().Success);
            Assert.Equal(before, Owned(store));
            Assert.False(Grid(store).HasFloor(-6, -5));
            Assert.False(service.Undo().Success);
        }

        [Fact]
        public void DemolishingReturnsHalfAndNeverTheHouse()
        {
            var (store, service) = Rich();
            var before = Owned(store);
            Assert.True(service.Apply(Area(HideoutPlanTool.Room, -8, -7, -4, -3)).Success);
            Assert.True(service.Apply(Area(HideoutPlanTool.DemolishArea, -8, -7, -4, -3)).Success);
            var after = Owned(store);
            Assert.InRange(before.Wood - after.Wood, 4, 6);
            var grid = Grid(store);
            Assert.False(grid.HasFloor(-6, -5));
            Assert.True(grid.HasWall(false, -2, -5));
            // Its outer wall closes again: the door to the lost room is now an outer door.
            Assert.False(grid.IsHouseOpen);

            Assert.True(service.Preview(store.Current, Area(HideoutPlanTool.DemolishArea, 5, 0, 7, 2)).Problem == "NOTHING TO CHANGE");
            Assert.True(Grid(store).HasFloor(0, 0));
        }

        [Fact]
        public void ABarricadedWindowHasToBeClearedBeforeItsWallGoes()
        {
            var (store, service) = Rich();
            Assert.Equal("BARRICADED", service.Preview(store.Current, Edge(HideoutPlanTool.DemolishWall, true, -9, 5)).Problem);
            Assert.Equal("BARRICADED", service.Preview(store.Current, Edge(HideoutPlanTool.DemolishOpening, true, -9, 5)).Problem);
            Assert.Equal(string.Empty, service.Preview(store.Current, Edge(HideoutPlanTool.DemolishOpening, false, 9, -6)).Problem);
        }

        [Fact]
        public void OpeningsNeedThreeStraightWallTiles()
        {
            var (store, service) = Rich();
            Assert.Equal("NEEDS 3 WALL TILES", service.Preview(store.Current, Edge(HideoutPlanTool.Window, false, 9, 16)).Problem);
            Assert.Equal("NEEDS 3 WALL TILES", service.Preview(store.Current, Edge(HideoutPlanTool.SmallDoor, false, 12, 0)).Problem);
            // The wall between the two eastern rooms ends in it.
            Assert.Equal("WALL", service.Preview(store.Current, Edge(HideoutPlanTool.Window, true, 17, 4)).Problem);
            Assert.Equal("WINDOW", service.Preview(store.Current, Edge(HideoutPlanTool.SmallDoor, false, 9, 5)).Problem);
            // In exactly the same place a door takes over from a window.
            var swap = service.Preview(store.Current, Edge(HideoutPlanTool.SmallDoor, false, 9, 4));
            Assert.Equal((string.Empty, 1, 1), (swap.Problem, swap.OpeningsAdded, swap.OpeningsRemoved));
        }

        [Fact]
        public void TurningADoorIsFree()
        {
            var (store, service) = Rich();
            var before = Owned(store);
            var turn = service.Apply(Edge(HideoutPlanTool.SmallDoor, true, 9, 2, flip: true));
            Assert.True(turn.Success, turn.Message);
            Assert.Equal(before, Owned(store));
            Assert.Contains(HideoutFortificationCatalog.GetSpecs(store.Current.Hideout), s => s.FixtureId == "med_hideout_04/DoorSmall1@608,288");
        }

        [Fact]
        public void NoRoomIsEverSealed()
        {
            var (store, service) = Rich();
            Assert.Equal("LAST DOOR OF THE ROOM", service.Preview(store.Current, Edge(HideoutPlanTool.DemolishOpening, true, -9, 0)).Problem);
            // A wall through the big east room.
            var split = service.Preview(store.Current, Edge(HideoutPlanTool.Wall, true, 11, -2, 7));
            Assert.Equal((string.Empty, true), (split.Problem, split.DoorIncluded));
            Assert.Equal("DOOR", service.Preview(store.Current, Edge(HideoutPlanTool.Wall, true, 13, -2, 7)).Problem);
        }

        [Fact]
        public void WallsDoNotCrossStationsOrFurniture()
        {
            var (store, service) = Rich();
            Assert.Equal("WORKBENCH", service.Preview(store.Current, Edge(HideoutPlanTool.Wall, true, -8, 3, 6)).Problem);
            Assert.Equal("MERCHANT CAMP", service.Preview(store.Current, Area(HideoutPlanTool.Room, 7, 9, 11, 13)).Problem);
            store.Current.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/1", TypeId = "crate_wood", Number = 1, WorldX = 864, WorldZ = 96 });
            Assert.Equal("WOODEN CRATE 1", service.Preview(store.Current, Edge(HideoutPlanTool.Wall, false, 1, 9, 8)).Problem);
            Assert.Equal("WOODEN CRATE 1", service.Preview(store.Current, Area(HideoutPlanTool.DemolishArea, 9, -2, 16, 4)).Problem);
            Assert.Equal("PLAYER", service.Preview(store.Current, Edge(HideoutPlanTool.Wall, false, 2, 9, 3),
                new[] { new PlanObstacle { Label = "PLAYER", X0 = 700, X1 = 730, Z0 = 150, Z1 = 180 } }).Problem);
        }

        [Fact]
        public void SizeAndMoneyHaveLimits()
        {
            var (store, service) = Rich(5);
            Assert.Equal("MIN 3x3", service.Preview(store.Current, Area(HideoutPlanTool.Room, 20, 9, 21, 13)).Problem);
            Assert.Equal("TOO FAR OUT", service.Preview(store.Current, Area(HideoutPlanTool.Room, 20, 9, 40, 13)).Problem);
            Assert.StartsWith("MAX ", service.Preview(store.Current, Area(HideoutPlanTool.Floor, -26, -26, 25, 25)).Problem);
            var poor = service.Apply(Area(HideoutPlanTool.Room, 18, 9, 22, 13));
            Assert.False(poor.Success);
            Assert.StartsWith("Missing materials", poor.Message);
            Assert.Null(store.Current.Hideout.Plan);
        }

        [Fact]
        public void FurnitureFollowsThePlan()
        {
            var (store, service) = Rich();
            var shelf = Catalog.Furniture.Find("shelf");
            string At(float x, float z) => HideoutBuildPolicy.FindFloorError(Catalog.Furniture, HideoutStructurePolicy.PlanOf(store.Current), shelf, x, z, 0f);
            Assert.Equal("OUTSIDE HOUSE", At(-300f, -260f));
            var room = service.Apply(Area(HideoutPlanTool.Room, -8, -7, -3, -3));
            Assert.True(room.Success, room.Message);
            Assert.Equal(string.Empty, At(-300f, -260f));
            Assert.Equal("WALL", At(-385f, -260f));
        }

        [Fact]
        public void DamagedPlansAreRecognized()
        {
            HideoutPlan Broken(Action<HideoutPlan> change)
            {
                var plan = new HideoutPlanGrid(HideoutPlan.Default).ToPlan();
                change(plan);
                return plan;
            }
            foreach (var plan in new[]
            {
                Broken(p => p.Floor = null), Broken(p => p.Floor.Clear()), Broken(p => p.Floor[0].Length = 5000), Broken(p => p.WallsX.Add(new HideoutPlanRun { Line = 1, Start = 2 })),
                Broken(p => p.WallsZ.Clear()), Broken(p => p.Openings[0].Kind = "gate"), Broken(p => p.Openings.Add(p.Openings[0].Clone())), Broken(p => p.Openings.Add(null))
            })
                Assert.NotEqual(string.Empty, HideoutPlanGrid.FindError(plan));
        }
    }
}
