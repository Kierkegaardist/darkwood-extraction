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
    public class HideoutMessTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private static (MemoryStore Store, HideoutMessService Service) Fresh(int credits = 1000)
        {
            var profile = Make.NewCampaign(credits);
            profile.HomeInventory.Stash = SerializedInventory.Empty(60);
            var store = new MemoryStore(profile);
            new HideoutBuildService(store, Catalog).PlaceStarters();
            var service = new HideoutMessService(store, Catalog);
            Assert.True(service.EnsureSeeded());
            return (store, service);
        }

        private static CampaignProfile AfterSiege(CampaignProfile profile, params HideoutMessRecord[] mess)
        {
            profile = profile.Clone();
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = Guid.NewGuid().ToString("N"), Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.OutcomeCaptured,
                CapturedOutcome = SiegeOutcomeKind.Defeat, CapturedMess = mess.ToList()
            };
            return SiegeSettlementCalculator.Settle(profile, profile.ActiveSiege.SiegeId, Catalog, out _);
        }

        [Fact]
        public void EverySpotIsOnFreeFloorOfTheHouse()
        {
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            var bodies = Catalog.HideoutVisuals.Families.SelectMany(f => f.Pieces).Where(HideoutVisualPolicy.HasBody).ToList();
            foreach (var room in Catalog.Mess.Rooms)
            {
                foreach (var spot in room.Spots)
                {
                    var name = room.Room + " " + spot.X + "," + spot.Z;
                    var kind = Catalog.Mess.Find(spot.Kind);
                    Assert.True(kind != null && spot.Look >= 0 && spot.Look < kind.Looks.Count, name);
                    Assert.True(grid.HasFloor(HideoutPlanGrid.ToCell(spot.X), HideoutPlanGrid.ToCell(spot.Z)), name);
                    Assert.All(Catalog.Mess.Rooms.SelectMany(r => r.Spots).Where(o => o != spot), o => Assert.True(Math.Abs(o.X - spot.X) + Math.Abs(o.Z - spot.Z) > 80, name));
                    Assert.All(bodies, b => Assert.True(Math.Abs(b.X - spot.X) > 40 || Math.Abs(b.Z - spot.Z) > 40, name + " " + b.Name));
                }
            }
            Assert.All(Catalog.Mess.Kinds, k => Assert.True(k.Seconds > 0 && k.Label.Length > 0 && k.Looks.Count > 0));
            Assert.All(Catalog.Mess.Kinds.SelectMany(k => k.Finds), f => Assert.NotNull(Catalog.FindItem(f.TypeId)));
            Assert.All(Catalog.HideoutVisuals.Rooms, r => Assert.Contains(Catalog.Mess.Rooms, m => m.Room == r.Room));
            Assert.All(new[] { HideoutMessPolicy.Blood, HideoutMessPolicy.Mud }, k => Assert.NotNull(Catalog.Mess.Find(k)));
        }

        [Fact]
        public void ANewHouseIsFilthyAndTheStartersDoNotHideAnyOfIt()
        {
            var (store, service) = Fresh();
            var total = Catalog.Mess.Rooms.Sum(r => r.Spots.Count);
            Assert.InRange(total, 1, 15);
            Assert.Equal(total, store.Current.Hideout.Mess.Count);
            Assert.Equal(0, HideoutMessPolicy.PercentClean(Catalog.Mess, store.Current));
            Assert.False(service.EnsureSeeded());
        }

        [Fact]
        public void WhatUpgradesHadCleanedStaysClean()
        {
            var profile = Make.NewCampaign(0);
            profile.Upgrades.PackRigLevel = 3;
            profile.Upgrades.FieldRadioLevel = 1;
            var mess = HideoutMessPolicy.Seed(Catalog.Mess, Catalog.Furniture, profile);
            Assert.Equal(new[] { "east", "kitchen", "ruin" }, mess.Select(m => m.Id.Split('/')[0]).Distinct());

            // Nor is there dirt on a floor that the player has laid, or below what he has built.
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            for (var x = 3; x <= 8; x++)
                for (var z = -2; z <= 8; z++)
                    grid.SetFloor(x, z, 1);
            profile.Hideout.Plan = grid.ToPlan();
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/1", TypeId = "crate_wood", WorldX = 60, WorldZ = 150 });
            mess = HideoutMessPolicy.Seed(Catalog.Mess, Catalog.Furniture, profile);
            Assert.DoesNotContain(mess, m => m.Id.StartsWith("east") || m.Id == "kitchen/1");
            Assert.Contains(mess, m => m.Id == "kitchen/2");
        }

        [Fact]
        public void CleaningTurnsUpScrapsForThePlayerOnly()
        {
            var (store, service) = Fresh();
            var junk = store.Current.Hideout.Mess.First(m => m.Kind == "junk");
            var find = HideoutMessPolicy.FindIn(Catalog.Mess, junk);
            Assert.Equal("+" + find.Amount + " " + Catalog.FindItem(find.TypeId).DisplayName, service.Clean(junk.Id, true).Message);
            Assert.Equal(find.Amount, InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(store.Current), find.TypeId));
            Assert.False(service.Clean(junk.Id, true).Success);

            var other = store.Current.Hideout.Mess.First(m => m.Kind == "junk");
            Assert.Equal(string.Empty, service.Clean(other.Id, false).Message);
            Assert.Equal(find.Amount, InventoryOperations.EnumerateOwned(store.Current).Sum(i => i.Amount));
            foreach (var mess in store.Current.Hideout.Mess.ToList())
                Assert.True(service.Clean(mess.Id, true).Success);
            Assert.Empty(store.Current.Hideout.Mess);
            Assert.False(service.EnsureSeeded());
            Assert.Equal(100, HideoutMessPolicy.PercentClean(Catalog.Mess, store.Current));
        }

        [Fact]
        public void TheFloorTurnsCleanAroundTheSpotsThatAreGone()
        {
            var room = Catalog.Mess.Rooms.Single(r => r.Room == "workshop");
            var all = Enumerable.Range(0, room.Spots.Count).Select(i => HideoutMessPolicy.IdOf(room, i)).ToList();
            float At(ICollection<string> dirty, int spot) => HideoutMessPolicy.CleannessAt(room, dirty, room.Spots[spot].X, room.Spots[spot].Z, 80f);
            Assert.Equal(0f, At(all, 0));
            Assert.Equal(1f, At(new string[0], 0));
            var dirty = all.Skip(1).ToList();
            Assert.Equal(1f, At(dirty, 0));
            Assert.Equal(0f, At(dirty, 1));
            float x = (room.Spots[0].X + room.Spots[1].X) / 2f, z = (room.Spots[0].Z + room.Spots[1].Z) / 2f;
            Assert.InRange(HideoutMessPolicy.CleannessAt(room, dirty, x, z, 80f), 0.4f, 0.6f);
        }

        [Fact]
        public void NothingIsBuiltOnDirt()
        {
            var (store, service) = Fresh(20000);
            foreach (var type in new[] { "wood", "nail" })
                InventoryOperations.AddItem(store.Current.HomeInventory.Stash, Make.Item(type, 60), Catalog);
            store.Current.Upgrades.PackRigLevel = 1;
            var building = new HideoutBuildService(store, Catalog);
            var structure = new HideoutStructureService(store, Catalog);
            var spot = store.Current.Hideout.Mess.Single(m => m.Id == "north_east/1");
            Assert.Equal("Blocked: CLEAN FIRST.", building.Build("crate_wood", spot.X, spot.Z, 0f).Message);
            int x = HideoutPlanGrid.ToCell(spot.X), z = HideoutPlanGrid.ToCell(spot.Z);
            var floor = new HideoutPlanEdit { Tool = HideoutPlanTool.Floor, X0 = x, Z0 = z, X1 = x, Z1 = z, Style = 1 };
            Assert.Equal("CLEAN FIRST", structure.Preview(store.Current, floor).Problem);
            floor.Tool = HideoutPlanTool.DemolishArea;
            Assert.Equal("CLEAN FIRST", structure.Preview(store.Current, floor).Problem);
            floor.Tool = HideoutPlanTool.Floor;
            Assert.True(service.Clean(spot.Id, false).Success);
            Assert.Equal(string.Empty, structure.Preview(store.Current, floor).Problem);
            Assert.True(building.Build("crate_wood", spot.X, spot.Z, 0f).Success);
            // Cosmetic floor styles are unlocked from the start.
            floor.Style = 4;
            Assert.Equal(string.Empty, structure.Preview(store.Current, floor).Problem);
            var locked = new FurnitureCatalogConfig { Structure = new StructureConfig { FloorStyles = new List<FloorStyle> { new FloorStyle { UpgradeLevels = 8 } } } };
            Assert.Equal("UPGRADES 1/8", HideoutStructurePolicy.FindStyleRefusal(locked, store.Current, 0));
            store.Current.Upgrades.WorkbenchLevel = 8;
            Assert.Equal(string.Empty, HideoutStructurePolicy.FindStyleRefusal(locked, store.Current, 0));
        }

        [Fact]
        public void ASiegeLeavesBloodInTheHouseButNeverTooMuch()
        {
            var (store, _) = Fresh();
            var profile = store.Current.Clone();
            profile.Hideout.Mess.Clear();
            HideoutMessRecord Trace(string kind, float x, float z) => new HideoutMessRecord { Kind = kind, X = x, Z = z };
            var settled = AfterSiege(profile, Trace("blood", 300, 100), Trace("blood", 320, 110), Trace("mud", 400, 300), Trace("blood", 3000, 0), Trace("other", 0, 100));
            Assert.Equal(new[] { "siege/1", "siege/2" }, settled.Hideout.Mess.Select(m => m.Id));
            settled.Hideout.Mess.RemoveAt(0);
            settled = AfterSiege(settled, Enumerable.Range(0, 20).Select(i => Trace("blood", 260 + i % 4 * 80, -40 + i / 4 * 80)).ToArray());
            Assert.Equal(Catalog.Mess.MaxSiegeMess, settled.Hideout.Mess.Count);
            Assert.Equal(settled.Hideout.Mess.Count, settled.Hideout.Mess.Select(m => m.Id).Distinct().Count());
            Assert.Single(AfterSiege(settled).Hideout.Mess.Where(m => m.Kind == "mud"));
        }
    }
}
