using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutDefenseTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static MemoryStore Home(int wood, int nails, params string[] traps)
        {
            var profile = Make.NewCampaign(1000);
            PeopleRoster.EnsureInitialized(profile);
            foreach (var item in new[] { Make.Item("wood", wood), Make.Item("nail", nails) }.Concat(traps.Select(t => Make.Item(t))).Where(i => i.Amount > 0))
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, item, Catalog));
            return new MemoryStore(profile);
        }

        private static int Count(MemoryStore store, string type)
        {
            return ProfileCount(store.Current, type);
        }

        private static int ProfileCount(CampaignProfile profile, string type)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(profile).ToList(), type);
        }

        private static List<DefenseOpening> Openings(MemoryStore store)
        {
            return HideoutDefensePolicy.Openings(Catalog.Furniture, store.Current);
        }

        [Fact]
        public void EveryWayInIsListedWithItsOutside()
        {
            var openings = Openings(Home(0, 0));
            Assert.Equal(HideoutFortificationCatalog.GetSpecs(Home(0, 0).Current.Hideout).Count(s => s.IsPerimeterDefense), openings.Count);
            var east = openings.Single(o => o.Id.EndsWith("Window_2x1@1120,96"));
            Assert.Equal((1f, 0f), (east.OutX, east.OutZ));
            Assert.True(east.IsOpen);
            var north = openings.Single(o => o.IsDoor && o.Id.EndsWith("Door1@96,608"));
            Assert.Equal((0f, 1f), (north.OutX, north.OutZ));
            Assert.False(north.IsOpen);
            Assert.Equal(60, north.Health);
            var west = openings.Single(o => o.Id.EndsWith("Window_2x1@-544,416"));
            Assert.Equal((-1f, 200, 200), (west.OutX, west.Health, west.MaxHealth));
        }

        [Fact]
        public void SealingBoardsUpWindowsAsFarAsTheMaterialsGo()
        {
            var store = Home(3, 100);
            var service = new HideoutDefenseService(store, Catalog);
            var open = Openings(store).Count(o => o.IsOpen);
            Assert.True(open > 3);
            Assert.Equal(3, service.PlanAll(store.Current, out var needed).Count);
            Assert.Equal(open, needed);
            Assert.True(service.SealAll().Success);
            Assert.Equal(open - 3, Openings(store).Count(o => o.IsOpen));
            Assert.Equal((0, 91), (Count(store, "wood"), Count(store, "nail")));
            Assert.False(service.SealAll().Success);
            Assert.All(Openings(store).Where(o => o.IsDoor), o => Assert.False(o.Record.Barricaded));
        }

        [Fact]
        public void OneOpeningGoesFromBrokenToSealedAndBack()
        {
            var store = Home(20, 40);
            var service = new HideoutDefenseService(store, Catalog);
            var undo = new HideoutUndoService(store, Catalog, new HideoutStructureService(store, Catalog), new HideoutBuildService(store, Catalog));
            var id = Openings(store).First(o => o.IsDoor).Id;
            store.Current.Hideout.Fortifications.Add(new HideoutFortificationRecord { FixtureId = id, Kind = "door", MaxDoorHealth = 60, DoorDestroyed = true, MaxBarricadeHealth = 180 });
            DefenseOpening Door() => Openings(store).Single(o => o.Id == id);
            Assert.Equal(DefenseWork.Rebuild, HideoutDefensePolicy.NextWork(Door()));
            Assert.True(service.Fix(id).Success);
            Assert.Equal((60, 60, false), (Door().Health, Door().MaxHealth, Door().IsOpen));
            var before = store.Current;
            Assert.True(service.Fix(id).Success);
            undo.Note(before, store.Current);
            Assert.Equal((240, 240), (Door().Health, Door().MaxHealth));
            Assert.Equal((17, 33), (Count(store, "wood"), Count(store, "nail")));
            Assert.False(service.Fix(id).Success);
            Assert.Equal(1, undo.Count(store.Current));
            Assert.True(undo.Undo().Success);
            Assert.False(Door().Record.Barricaded);
            Assert.Equal((18, 36), (Count(store, "wood"), Count(store, "nail")));

            Assert.True(service.Fix(id).Success);
            store.Current.Hideout.Fortifications.Single(f => f.FixtureId == id).BarricadeHealth = 40;
            Assert.Equal(DefenseWork.Repair, HideoutDefensePolicy.NextWork(Door()));
            Assert.True(service.Fix(id).Success);
            Assert.Equal(240, Door().Health);
            Assert.True(service.Unseal(id).Success);
            Assert.Equal(60, Door().Health);
            Assert.Equal((16, 34), (Count(store, "wood"), Count(store, "nail")));
        }

        [Fact]
        public void TrapsAreLaidMovedAndTakenBack()
        {
            var store = Home(0, 0, "beartrap");
            var service = new HideoutDefenseService(store, Catalog);
            var undo = new HideoutUndoService(store, Catalog, new HideoutStructureService(store, Catalog), new HideoutBuildService(store, Catalog));
            Assert.Equal("NONE OWNED", service.FindTrapRefusal(store.Current, "chainTrap"));
            Assert.False(service.PlaceTrap("beartrap", 90000, 0, 0, 0).Success);
            Assert.Equal("WALL IN THE WAY", HideoutDefensePolicy.FindTrapRefusal(Catalog.Furniture, store.Current, 1130, 300));
            var east = Openings(store).Single(o => o.Id.EndsWith("Window_2x1@1120,96"));
            Assert.False(east.IsCovered);
            var before = store.Current;
            Assert.True(service.PlaceTrap("beartrap", 1200, 0, 128, 45).Success);
            undo.Note(before, store.Current);
            Assert.Equal(0, Count(store, "beartrap"));
            Assert.Equal(1, Openings(store).Single(o => o.Id == east.Id).Traps);
            var id = store.Current.Hideout.PlacedTraps.Single().TrapId;
            before = store.Current;
            Assert.True(service.MoveTrap(id, 1500, 128, 0).Success);
            undo.Note(before, store.Current);
            Assert.Equal(0, Openings(store).Single(o => o.Id == east.Id).Traps);
            Assert.True(undo.Undo().Success);
            Assert.Equal(1200, store.Current.Hideout.PlacedTraps.Single().WorldX);
            Assert.True(undo.Undo().Success);
            Assert.Empty(store.Current.Hideout.PlacedTraps);
            Assert.Equal(1, Count(store, "beartrap"));
            Assert.True(service.PlaceTrap("beartrap", 1200, 0, 128, 45).Success);
            Assert.True(service.RemoveTrap(store.Current.Hideout.PlacedTraps.Single().TrapId).Success);
            Assert.Equal(1, Count(store, "beartrap"));
        }

        [Fact]
        public void MenWatchWhatNoWallHides()
        {
            var store = Home(0, 0);
            var grid = new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(store.Current));
            Assert.True(HideoutDefensePolicy.CanSee(grid, 1000, 128, 1080, 128, o => true));
            Assert.False(HideoutDefensePolicy.CanSee(grid, 1000, 128, 1200, 128, o => true));
            Assert.True(HideoutDefensePolicy.CanSee(grid, 1000, 128, 1200, 128, o => false));
            Assert.True(HideoutDefensePolicy.CanSee(grid, 1200, 128, 1000, 128, o => false));
            var man = new Person { Id = "m1", Name = "M1", FactionId = TeamPolicy.TeamId, JoinedNumber = 1, Station = new HomeStation { X = 960, Z = 128 } };
            store.Current.Population.People.Add(man);
            Assert.Equal(1, Openings(store).Single(o => o.Id.EndsWith("Window_2x1@1120,96")).Men);
            Assert.Equal(0, Openings(store).Single(o => o.Id.EndsWith("Window_2x1@-544,416")).Men);
        }
    }
}
