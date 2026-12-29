using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutComfortAndUndoTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private sealed class House
        {
            public MemoryStore Store;
            public HideoutBuildService Building;
            public HideoutStructureService Structure;
            public HideoutUndoService Undo;

            public void Do(System.Func<Economy.TradeResult> action)
            {
                var before = Store.Current;
                var result = action();
                Assert.True(result.Success, result.Message);
                Undo.Note(before, Store.Current);
            }

            public int Count(string type)
            {
                return InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(Store.Current).ToList(), type);
            }
        }

        private static House Rich()
        {
            var profile = Make.NewCampaign(20000);
            profile.Upgrades.WorkbenchLevel = 3;
            profile.Hideout.Mess = new List<HideoutMessRecord>();
            profile.HomeInventory.Stash = SerializedInventory.Empty(200);
            foreach (var type in new[] { "wood", "nail", "rag", "junk", "wire" })
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(type, 100), Catalog));
            var store = new MemoryStore(profile);
            var house = new House { Store = store, Building = new HideoutBuildService(store, Catalog), Structure = new HideoutStructureService(store, Catalog) };
            house.Undo = new HideoutUndoService(store, Catalog, house.Structure, house.Building);
            return house;
        }

        /// <summary>Free floor for a small piece in the east wing.</summary>
        private static float[] Spot(House house, string type, int skip = 0)
        {
            var definition = Catalog.Furniture.Find(type);
            var plan = HideoutStructurePolicy.PlanOf(house.Store.Current);
            return new HideoutPlanGrid(plan).Cells().Select(c => new[] { HideoutPlanGrid.ToWorld(c[0]) + 32f, HideoutPlanGrid.ToWorld(c[1]) + 32f })
                .Where(s => HideoutBuildPolicy.FindFloorError(Catalog.Furniture, plan, definition, s[0], s[1], 0f, HideoutMessPolicy.Reserved(house.Store.Current)).Length == 0).Skip(skip).First();
        }

        [Fact]
        public void UndoTakesBackFurnitureAndWallsInOrderAndAtFullPrice()
        {
            var house = Rich();
            var start = (house.Store.Current.Credits, house.Count("wood"), house.Count("rag"), house.Count("nail"));
            var spot = Spot(house, "decor_sofa");
            var other = Spot(house, "decor_sofa", 6);
            house.Do(() => house.Building.Build("decor_sofa", spot[0], spot[1], 0f));
            var id = house.Store.Current.Hideout.BuiltFurniture.Last().FurnitureId;
            Assert.NotEqual(start.Credits, house.Store.Current.Credits);
            house.Do(() => house.Building.Move(id, other[0], other[1], 0f));
            house.Do(() => house.Structure.Apply(new HideoutPlanEdit { Tool = HideoutPlanTool.Room, X0 = 18, Z0 = -4, X1 = 22, Z1 = 1 }));
            house.Do(() => house.Building.Scrap(id));
            Assert.Equal(4, house.Undo.Count(house.Store.Current));

            Assert.False(house.Undo.IsStructureNext(house.Store.Current));
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal((other[0], other[1]), At(house, id));
            Assert.True(house.Undo.IsStructureNext(house.Store.Current));
            Assert.True(house.Undo.Undo().Success);
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal((spot[0], spot[1]), At(house, id));
            Assert.True(house.Undo.Undo().Success);
            Assert.DoesNotContain(house.Store.Current.Hideout.BuiltFurniture, b => b.FurnitureId == id);
            Assert.Equal(start, (house.Store.Current.Credits, house.Count("wood"), house.Count("rag"), house.Count("nail")));
            Assert.Equal(0, house.Undo.Count(house.Store.Current));
            Assert.False(house.Undo.Undo().Success);
        }

        [Fact]
        public void UndoingAScrappedMushroomBedTakesTheMushroomsBack()
        {
            var house = Rich();
            var spot = Spot(house, "farm_mushrooms");
            Assert.True(house.Building.Build("farm_mushrooms", spot[0], spot[1], 0f).Success);
            var crop = Catalog.Furniture.Crops[0];
            house.Store.Current.Hideout.BuiltFurniture.Last().CropTypeId = crop.TypeId;
            house.Store.Current.Hideout.BuiltFurniture.Last().CropAge = crop.Raids;
            var id = house.Store.Current.Hideout.BuiltFurniture.Last().FurnitureId;
            var had = house.Count(crop.TypeId);

            house.Do(() => house.Building.Scrap(id));
            Assert.Equal(had + crop.Yield, house.Count(crop.TypeId));
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal(had, house.Count(crop.TypeId));
            Assert.Equal(crop.Raids, house.Store.Current.Hideout.BuiltFurniture.Single(b => b.FurnitureId == id).CropAge);
        }

        [Fact]
        public void UndoingTheScrapOfThePlayersBedGivesItBackToHim()
        {
            var house = Rich();
            var type = Catalog.Furniture.Pieces.First(p => HideoutBuildPolicy.IsBed(p) && house.Building.FindBuildRefusal(house.Store.Current, p.TypeId).Length == 0).TypeId;
            var spot = Spot(house, type);
            Assert.True(house.Building.Build(type, spot[0], spot[1], 0f).Success);
            var id = house.Store.Current.Hideout.BuiltFurniture.Last().FurnitureId;
            var other = Spot(house, type, 6);
            Assert.True(house.Building.Build(type, other[0], other[1], 0f).Success);
            house.Store.Current.Hideout.PlayerBedId = id;

            house.Do(() => house.Building.Scrap(id));
            Assert.Equal(string.Empty, house.Store.Current.Hideout.PlayerBedId);
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal(id, house.Store.Current.Hideout.PlayerBedId);
        }

        private static (float, float) At(House house, string id)
        {
            var record = house.Store.Current.Hideout.BuiltFurniture.Single(b => b.FurnitureId == id);
            return (record.WorldX, record.WorldZ);
        }

        [Fact]
        public void AGroupMovesIsCopiedAndScrappedInOneStepEach()
        {
            var house = Rich();
            var a = Spot(house, "decor_stool");
            house.Do(() => house.Building.Build("decor_stool", a[0], a[1], 0f));
            var b = Spot(house, "decor_chair", 1);
            house.Do(() => house.Building.Build("decor_chair", b[0], b[1], 90f));
            var ids = house.Store.Current.Hideout.BuiltFurniture.Skip(house.Store.Current.Hideout.BuiltFurniture.Count - 2).Select(f => f.FurnitureId).ToArray();
            var start = (house.Store.Current.Credits, house.Count("wood"), house.Count("nail"), house.Store.Current.Hideout.BuiltFurniture.Count);

            var c = Spot(house, "decor_stool", 4);
            var d = Spot(house, "decor_chair", 7);
            var body = new FurnitureDefinition { Kind = FurnitureDefinition.KindDecor, DisplayName = "WARDROBE", Width = 40, Depth = 40 };
            var moves = new[]
            {
                new GroupSpot { FurnitureId = ids[0], X = c[0], Z = c[1], Yaw = 90f }, new GroupSpot { FurnitureId = ids[1], X = d[0], Z = d[1], Yaw = 180f },
                new GroupSpot { FurnitureId = "wardrobe", Body = body, X = a[0], Z = a[1], ObjectX = a[0] + 3f, ObjectZ = a[1] }
            };
            house.Do(() => house.Building.MoveGroup(moves));
            Assert.Equal((c[0], c[1]), At(house, ids[0]));
            Assert.Equal((d[0], d[1]), At(house, ids[1]));
            Assert.Equal(a[0] + 3f, house.Store.Current.Hideout.MovedFurniture.Single(m => m.FurnitureId == "wardrobe").WorldX);
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal((a[0], a[1]), At(house, ids[0]));
            Assert.Equal((b[0], b[1]), At(house, ids[1]));
            Assert.DoesNotContain(house.Store.Current.Hideout.MovedFurniture, m => m.FurnitureId == "wardrobe");

            moves[1].X = 90000f;
            Assert.False(house.Building.MoveGroup(moves).Success);
            Assert.Equal((a[0], a[1]), At(house, ids[0]));

            var copies = new[] { new GroupSpot { TypeId = "decor_stool", X = c[0], Z = c[1] }, new GroupSpot { TypeId = "decor_chair", X = d[0], Z = d[1] } };
            house.Do(() => house.Building.CopyGroup(copies));
            Assert.Equal(start.Count + 2, house.Store.Current.Hideout.BuiltFurniture.Count);
            Assert.Equal(house.Store.Current.Hideout.BuiltFurniture.Count, house.Store.Current.Hideout.BuiltFurniture.Select(f => f.FurnitureId).Distinct().Count());
            Assert.True(house.Undo.Undo().Success);
            house.Do(() => house.Building.ScrapGroup(ids));
            Assert.Equal(start.Count - 2, house.Store.Current.Hideout.BuiltFurniture.Count);
            Assert.True(house.Undo.Undo().Success);
            Assert.Equal(start, (house.Store.Current.Credits, house.Count("wood"), house.Count("nail"), house.Store.Current.Hideout.BuiltFurniture.Count));
        }

        [Fact]
        public void AGroupIsRefusedForWhatItCostsAndHoldsTogether()
        {
            var house = Rich();
            var type = "decor_chair";
            var max = Catalog.Furniture.Find(type).MaxCount;
            Assert.Equal(string.Empty, house.Building.FindBuildRefusal(house.Store.Current, Enumerable.Repeat(type, max), out var price));
            Assert.Equal(HideoutBuildPolicy.Materials(Catalog.Furniture.Find(type)).Sum(m => m.Value) * max, price.Sum(m => m.Value));
            Assert.Contains("Limit", house.Building.FindBuildRefusal(house.Store.Current, Enumerable.Repeat(type, max + 1), out _));
            var poor = house.Store.Current.Clone();
            poor.HomeInventory.Stash = SerializedInventory.Empty(20);
            Assert.Contains("/" + price[0].Value, house.Building.FindBuildRefusal(poor, Enumerable.Repeat(type, max), out _));

            // One bed is free and two are not, once a man needs one.
            var bed = Catalog.Furniture.Pieces.First(f => HideoutBuildPolicy.IsBed(f) && !f.Personal).TypeId;
            var profile = house.Store.Current.Clone();
            profile.Population = new PeopleState();
            var had = TeamPolicy.FreeBeds(Catalog.Furniture, profile);
            for (var i = 0; i < 2; i++)
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = HideoutBuildPolicy.MakeId(bed, 50 + i), TypeId = bed, Number = 50 + i });
            Assert.Equal(had + 2, TeamPolicy.FreeBeds(Catalog.Furniture, profile));
            var beds = new[] { HideoutBuildPolicy.MakeId(bed, 50), HideoutBuildPolicy.MakeId(bed, 51) };
            Assert.Equal(string.Empty, house.Building.FindScrapRefusal(profile, beds));
            for (var i = 0; i < had + 1; i++)
                profile.Population.People.Add(new Person { Id = "b" + i, FactionId = TeamPolicy.TeamId });
            Assert.Equal(string.Empty, house.Building.FindScrapRefusal(profile, beds.Take(1)));
            Assert.Contains("Bed in use", house.Building.FindScrapRefusal(profile, beds));
        }

        [Theory]
        [InlineData(90f, 20f, -10f)]
        [InlineData(180f, -10f, -20f)]
        [InlineData(270f, -20f, 10f)]
        [InlineData(360f, 10f, 20f)]
        public void QuarterTurnsAreExact(float yaw, float x, float z)
        {
            Assert.Equal(new[] { x, z }, HideoutBuildPolicy.Turn(10f, 20f, yaw));
        }

        [Fact]
        public void UndoForgetsEverythingOnceTheHouseHasChangedOtherwise()
        {
            var house = Rich();
            var spot = Spot(house, "decor_chair");
            house.Do(() => house.Building.Build("decor_chair", spot[0], spot[1], 0f));
            var changed = house.Store.Current.Clone();
            changed.Hideout.BuiltFurniture.Clear();
            Assert.Equal(0, house.Undo.Count(changed));
        }

        [Fact]
        public void NativeFurnitureMovesAndComesBack()
        {
            var house = Rich();
            var body = new FurnitureDefinition { Kind = FurnitureDefinition.KindDecor, DisplayName = "WARDROBE", Width = 40, Depth = 40 };
            var spot = Spot(house, "decor_stool");
            house.Do(() => house.Building.MoveNative("native/wardrobe", body, spot[0] + 5f, spot[1], 90f, spot[0], spot[1]));
            Assert.Equal((spot[0] + 5f, 90f), house.Store.Current.Hideout.MovedFurniture.Select(m => (m.WorldX, m.RotationY)).Single());
            Assert.False(house.Building.MoveNative("native/wardrobe", body, 9000f, 9000f, 0f, 9000f, 9000f).Success);
            Assert.False(house.Building.MoveNative("built/x/1", body, spot[0], spot[1], 0f, spot[0], spot[1]).Success);
            Assert.True(house.Undo.Undo().Success);
            Assert.Empty(house.Store.Current.Hideout.MovedFurniture);
        }

        [Fact]
        public void ComfortCountsTheFirstPiecesOfEachTypeAndHelpsTheTeam()
        {
            var config = Catalog.Furniture;
            var profile = Make.NewCampaign(1000);
            profile.Hideout.BuiltFurniture.Clear();
            Assert.Equal((0, 0), (HideoutBuildPolicy.Comfort(config, profile), HideoutBuildPolicy.ComfortLevelOf(config, profile)));
            Assert.Equal(1f, HideoutBuildPolicy.ComfortNow(config, profile).Health);
            var chair = config.Find("decor_chair");
            for (var i = 1; i <= 5; i++)
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "c" + i, TypeId = "decor_chair", Number = i });
            Assert.Equal(config.ComfortCopies * chair.Comfort, HideoutBuildPolicy.Comfort(config, profile));
            Assert.Equal(0, HideoutBuildPolicy.ComfortOfNext(config, profile, chair));
            foreach (var type in config.Pieces.Where(HideoutBuildPolicy.IsDecor))
                profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = type.TypeId, TypeId = type.TypeId });
            Assert.Equal(config.ComfortLevels.Count, HideoutBuildPolicy.ComfortLevelOf(config, profile));
            Assert.True(HideoutBuildPolicy.ComfortNow(config, profile).Health > 1f);
            Assert.True(TeamPolicy.RestOf(config, profile, new Person { Id = "x" }) > 0);
            // Better levels ask for more and never give less.
            foreach (var pair in config.ComfortLevels.Zip(config.ComfortLevels.Skip(1), (a, b) => (a, b)))
                Assert.True(pair.a.Points < pair.b.Points && pair.a.Health <= pair.b.Health && pair.a.Rest <= pair.b.Rest && pair.a.Finds <= pair.b.Finds);
            Assert.All(config.Pieces.Where(HideoutBuildPolicy.IsDecor), p => Assert.True(p.Comfort > 0 && !HideoutBuildPolicy.StoresItems(p)));
        }

        [Fact]
        public void AWholeRoomGetsItsFloorUpToTheWalls()
        {
            var house = Rich();
            house.Store.Current.Upgrades.PackRigLevel = 3;
            house.Do(() => house.Structure.Apply(new HideoutPlanEdit { Tool = HideoutPlanTool.Room, X0 = 18, Z0 = -4, X1 = 22, Z1 = 1 }));
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(house.Store.Current));
            Assert.Equal(5 * 6, grid.RoomAt(20, 0).Count);
            var change = house.Structure.Preview(house.Store.Current, new HideoutPlanEdit { Tool = HideoutPlanTool.FloorRoom, X0 = 20, Z0 = 0, X1 = 20, Z1 = 0, Style = 1 });
            Assert.Equal(string.Empty, change.Problem);
            var after = new HideoutPlanGrid(change.After);
            Assert.Equal(5 * 6, after.Cells().Count(c => c[2] == 1) - grid.Cells().Count(c => c[2] == 1));
            Assert.Equal("NO ROOM HERE", house.Structure.Preview(house.Store.Current, new HideoutPlanEdit { Tool = HideoutPlanTool.FloorRoom, X0 = 24, Z0 = 24, X1 = 24, Z1 = 24 }).Problem);
        }

        [Fact]
        public void PiecesJumpToWallsAndNeighboursButOnlyWhenClose()
        {
            var plan = HideoutPlan.Default;
            var stool = Catalog.Furniture.Find("decor_stool");
            var other = new ReservedFloor { X0 = 5000f, X1 = 5100f, Z0 = 0f, Z1 = 100f };
            // Far from any wall: next to the neighbour, in line with its lower edge.
            var spot = HideoutBuildPolicy.Snap(plan, stool, 5100f + stool.Width / 2f + 6f, stool.Depth / 2f + 5f, 90f, new[] { other }, 13f);
            Assert.Equal(5100f + stool.Depth / 2f, spot[0], 2);
            Assert.Equal(stool.Width / 2f, spot[1], 2);
            Assert.Equal(new[] { 5300f, 200f }, HideoutBuildPolicy.Snap(plan, stool, 5300f, 200f, 0f, new[] { other }, 13f));
            Assert.Equal(new[] { 5130f, 20f }, HideoutBuildPolicy.Snap(plan, stool, 5130f, 20f, 15f, new[] { other }, 13f));

            // The east wall of the house from inside (snap aligns to the body face: 4 units inside outer art).
            var grid = new HideoutPlanGrid(plan);
            var wall = grid.Edges(true).First(e => !grid.IsInnerWall(true, e[0], e[1]) && grid.HasFloor(e[0] - 1, e[1]) && grid.HasWall(true, e[0], e[1] + 1) && grid.HasWall(true, e[0], e[1] - 1));
            var face = HideoutPlanGrid.ToWorld(wall[0]) - (HideoutStructurePolicy.HalfThickness(grid, true, wall[0], wall[1]) - 4f);
            var snapped = HideoutBuildPolicy.Snap(plan, stool, face - stool.Width / 2f - 8f, HideoutPlanGrid.ToWorld(wall[1]) + 32f, 0f, null, 13f);
            Assert.Equal(face - stool.Width / 2f, snapped[0], 2);
        }
    }
}
