using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class HideoutBuildTests
    {
        private const float X = 400f;
        private const float Z = 100f;
        private static readonly ContentCatalog Catalog = Content.Load();

        private static (MemoryStore Store, HideoutBuildService Service) Rich(int bench = 3, int sets = 4)
        {
            var profile = Make.NewCampaign(20000);
            profile.Upgrades.WorkbenchLevel = bench;
            var totals = Catalog.Furniture.Pieces.SelectMany(HideoutBuildPolicy.Materials).GroupBy(m => m.Key)
                .Select(g => (g.Key, Amount: g.Sum(m => m.Value) * sets)).ToList();
            profile.HomeInventory.Stash = SerializedInventory.Empty(600);
            foreach (var total in totals)
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(total.Key, total.Amount), Catalog));
            var store = new MemoryStore(profile);
            return (store, new HideoutBuildService(store, Catalog));
        }

        private static int Count(MemoryStore store, string typeId)
        {
            return InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(store.Current), typeId);
        }

        private static HideoutContainerSnapshot Fill(string id, params SerializedItem[] items)
        {
            var container = new HideoutContainerSnapshot { ContainerId = id, Inventory = SerializedInventory.Empty(12) };
            for (var i = 0; i < items.Length; i++)
                InventoryOperations.SetSlot(container.Inventory, i, items[i]);
            return container;
        }

        [Fact]
        public void EveryPieceIsCompleteAndBuiltFromKnownItems()
        {
            var config = Catalog.Furniture;
            Assert.Equal(config.Pieces.Count, config.Pieces.Select(p => p.TypeId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.True(config.MaxPieces > 0 && config.RefundPercent >= 0 && config.RefundPercent < 100);
            foreach (var piece in config.Pieces)
            {
                Assert.True(piece.Slots > 0 == HideoutBuildPolicy.StoresItems(piece) && piece.Width > 0 && piece.Depth > 0 && piece.MaxCount > 0, piece.TypeId);
                // A trophy costs a boss instead.
                var free = HideoutBuildPolicy.IsTrophy(piece) || piece.Personal;
                Assert.True(piece.Credits > 0 != free, piece.TypeId);
                Assert.True(piece.Materials.Count > 0 != free, piece.TypeId);
                Assert.InRange(piece.WorkbenchLevel, 1, 3);
                Assert.False(string.IsNullOrWhiteSpace(piece.Prefab) || string.IsNullOrWhiteSpace(piece.DisplayName));
                Assert.All(piece.Materials, m => Assert.NotNull(Catalog.FindItem(m.TypeId)));
            }
        }

        [Fact]
        public void EveryCampaignGetsItsBedAndLampsOnce()
        {
            var store = new MemoryStore(Make.NewCampaign(0));
            var service = new HideoutBuildService(store, Catalog);
            Assert.True(service.PlaceStarters());
            Assert.False(service.PlaceStarters());
            var built = store.Current.Hideout.BuiltFurniture;
            Assert.Equal(Catalog.Furniture.Starters.Select(s => s.TypeId), built.Select(b => b.TypeId));
            // On the first of the wanted spots, in a house without anything in the way.
            Assert.All(Catalog.Furniture.Starters.Zip(built), p => Assert.Equal(p.First.Spots[0], new[] { p.Second.WorldX, p.Second.WorldZ, p.Second.RotationY }));
            // One bed is there for the first recruit.
            Assert.Equal("bed_mattress", Assert.Single(HideoutBuildPolicy.TeamBeds(Catalog.Furniture, store.Current)).TypeId);
            Assert.NotEqual("NEEDS FREE BED", TeamPolicy.FindRecruitRefusal(Catalog, store.Current, 0, 0, 0));
            Assert.Equal("NEEDS FREE BED", TeamPolicy.FindRecruitRefusal(Catalog, store.Current, 1, 0, 0));
            Assert.Equal(0, HideoutBuildPolicy.CountLimited(Catalog.Furniture, store.Current));
            Assert.Equal("YOUR BED", HideoutBuildPolicy.LabelOf(Catalog.Furniture, built[0]));
            Assert.Equal("Cannot be scrapped.", service.Scrap(built[0].FurnitureId).Message);
            Assert.True(service.Move(built[0].FurnitureId, X, Z, 90f).Success);
            Assert.True(service.Scrap(built[1].FurnitureId).Success);
            Assert.False(service.PlaceStarters());
        }

        [Fact]
        public void ACampaignWithATeamBedGetsNoSecondOne()
        {
            var profile = Make.NewCampaign(0);
            profile.Hideout.StartersGiven.AddRange(Catalog.Furniture.Starters.Select(s => s.Key).Where(k => k != "bed_team"));
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_own/1", TypeId = "bed_own", Number = 1, WorldX = 1010f, WorldZ = 530f });
            var without = new MemoryStore(profile.Clone());
            Assert.True(new HideoutBuildService(without, Catalog).PlaceStarters());
            Assert.Single(HideoutBuildPolicy.TeamBeds(Catalog.Furniture, without.Current));

            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_cot/1", TypeId = "bed_cot", Number = 1, WorldX = X, WorldZ = Z });
            var with = new MemoryStore(profile);
            var service = new HideoutBuildService(with, Catalog);
            Assert.True(service.PlaceStarters());
            Assert.Equal("bed_cot", Assert.Single(HideoutBuildPolicy.TeamBeds(Catalog.Furniture, with.Current)).TypeId);
            Assert.False(service.PlaceStarters());
        }

        [Fact]
        public void TheLampOfTheShedCanBeMovedAndNeedsItsWall()
        {
            var store = new MemoryStore(Make.NewCampaign(0));
            var service = new HideoutBuildService(store, Catalog);
            Assert.True(service.PlaceStarters());
            var lamp = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "lamp_wall");
            Assert.True(HideoutBuildPolicy.HasWallBehind(new HideoutPlanGrid(HideoutStructurePolicy.PlanOf(store.Current)), lamp.WorldX, lamp.WorldZ, lamp.RotationY));
            Assert.True(service.Move(lamp.FurnitureId, -300f, 582f, 0f).Success);
            Assert.False(service.PlaceStarters());

            var open = new MemoryStore(Make.NewCampaign(0));
            var grid = new HideoutPlanGrid();
            grid.AddRoom(0, 0, 20, 20);
            open.ApplyProfileMutation(p => { p.Hideout.Plan = grid.ToPlan(); return p; }, open.Current.CampaignRevision);
            new HideoutBuildService(open, Catalog).PlaceStarters();
            Assert.DoesNotContain("lamp_shed", open.Current.Hideout.StartersGiven);
        }

        [Fact]
        public void WallLampsNeedWorkbenchLevelTwo()
        {
            var (store, service) = Rich(sets: 4);
            store.ApplyProfileMutation(p => { p.Upgrades.WorkbenchLevel = 1; return p; }, store.Current.CampaignRevision);
            Assert.Equal("Workbench level 2 needed.", service.Build("lamp_wall", X, Z, 0f).Message);
            store.ApplyProfileMutation(p => { p.Upgrades.WorkbenchLevel = 2; return p; }, store.Current.CampaignRevision);
            Assert.True(service.Build("lamp_wall", X, Z, 0f).Success);
        }

        [Fact]
        public void FurnitureThatStandsPartlyInAWallComesOut()
        {
            var profile = Make.NewCampaign(0);
            var lamp = Catalog.Furniture.Find("lamp_floor");
            // Outer wall placement half-thickness is 12; center at -544 + 22 + 6 puts 6 units inside the wall.
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/lamp_floor/1", TypeId = "lamp_floor", Number = 1, WorldX = -544f + 22f + 6f, WorldZ = 480f - 80f });
            var store = new MemoryStore(profile);
            var service = new HideoutBuildService(store, Catalog);
            Assert.True(service.FreeFromWalls());
            var spot = store.Current.Hideout.BuiltFurniture[0];
            Assert.True(spot.WorldX - lamp.Width / 2f >= -544f + 12f && spot.WorldX < -490f, spot.WorldX.ToString());
            Assert.False(service.FreeFromWalls());
        }

        [Fact]
        public void AStarterMakesDoWithAnotherSpotAndWaitsForRoom()
        {
            var profile = Make.NewCampaign(0);
            var spot = Catalog.Furniture.Starters[0].Spots[0];
            profile.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/shelf/1", TypeId = "shelf", Number = 1, WorldX = spot[0], WorldZ = spot[1] });
            var store = new MemoryStore(profile);
            Assert.True(new HideoutBuildService(store, Catalog).PlaceStarters());
            var bed = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "bed_own");
            Assert.NotEqual((spot[0], spot[1]), (bed.WorldX, bed.WorldZ));

            var full = new MemoryStore(Make.NewCampaign(0));
            var grid = new HideoutPlanGrid();
            grid.AddRoom(0, 0, 0, 0);
            full.ApplyProfileMutation(p => { p.Hideout.Plan = grid.ToPlan(); return p; }, full.Current.CampaignRevision);
            new HideoutBuildService(full, Catalog).PlaceStarters();
            Assert.DoesNotContain("bed_own", full.Current.Hideout.StartersGiven);
            Assert.Equal(full.Current.Hideout.StartersGiven.Count, full.Current.Hideout.BuiltFurniture.Count);
            full.ApplyProfileMutation(p => { p.Hideout.Plan = null; return p; }, full.Current.CampaignRevision);
            Assert.True(new HideoutBuildService(full, Catalog).PlaceStarters());
            Assert.Equal(Catalog.Furniture.Starters.Count, full.Current.Hideout.StartersGiven.Count);
        }

        [Fact]
        public void BedsAndLampsHaveLimitsOfTheirOwn()
        {
            var (store, service) = Rich(sets: 10);
            for (var i = 0; i < Catalog.Furniture.MaxBeds; i++)
                Assert.True(service.Build(i % 2 == 0 ? "bed_cot" : "bed_mattress", X, Z, 0f).Success);
            Assert.Equal("Bed limit reached: 6/6.", service.Build("bed_cot", X, Z, 0f).Message);
            for (var i = 0; i < Catalog.Furniture.MaxLamps; i++)
                Assert.True(service.Build(i % 2 == 0 ? "lamp_floor" : "lamp_square", X, Z, 0f).Success);
            Assert.Equal("Lamp limit reached: 16/16.", service.Build("lamp_floor", X, Z, 0f).Message);
            Assert.Equal("One only.", service.Build("bed_own", X, Z, 0f).Message);
            Assert.Equal(0, HideoutBuildPolicy.CountLimited(Catalog.Furniture, store.Current));
        }

        [Fact]
        public void RacksTakeWeaponsOnlyAndShowEverySlot()
        {
            var rack = Catalog.Furniture.Find("weapon_rack");
            var crate = Catalog.Furniture.Find("crate_wood");
            var wall = Catalog.Furniture.Find("trophy_swamper");
            Assert.Equal(rack.Slots, rack.Display.Count);
            Assert.All(rack.Display, d => Assert.True(Math.Abs(d.X) < rack.Width / 2 && Math.Abs(d.Z) < rack.Depth / 2));
            Assert.All(rack.Parts, p => Assert.True(p.Prefab.Length > 0 && p.ScaleX > 0 && p.ScaleZ > 0 && Math.Abs(p.X) < rack.Width / 2 && Math.Abs(p.Z) < rack.Depth / 2));
            // A weapon lies upright in its slot, so it has to fit the depth.
            Assert.All(Catalog.Furniture.WeaponArt, a => Assert.True(a.Icon.Length > 0 && a.Size > 0 && a.Size <= rack.Depth, a.Icon));
            Assert.Equal(Catalog.Furniture.WeaponArt.Count, Catalog.Furniture.WeaponArt.Select(a => a.Icon).Distinct().Count());
            foreach (var id in new[] { "axe", "torch", "pitchfork", "weapon_pistol_02_semi", "weapon_assault_01_burst" })
                Assert.True(HideoutBuildPolicy.Accepts(rack, Catalog.FindItem(id)), id);
            foreach (var id in new[] { "wood", "nail", "toolbox" })
            {
                Assert.False(HideoutBuildPolicy.Accepts(rack, Catalog.FindItem(id)), id);
                Assert.True(HideoutBuildPolicy.Accepts(crate, Catalog.FindItem(id)), id);
                Assert.False(HideoutBuildPolicy.Accepts(wall, Catalog.FindItem(id)), id);
            }
            Assert.False(HideoutBuildPolicy.Accepts(rack, null));
        }

        private static string Floor(string type, float x, float z, float yaw = 0f)
        {
            return HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, Catalog.Furniture.Find(type), x, z, yaw);
        }

        [Fact]
        public void BarricadesStandInTheYardAndInFrontOfDoors()
        {
            Assert.Equal(string.Empty, Floor("barricade_logs", 62f, 700f));
            Assert.Equal(string.Empty, Floor("barricade_logs", 400f, 100f));
            Assert.Equal(string.Empty, Floor("barricade_logs", 62f, 572f));
            Assert.Equal(string.Empty, Floor("barricade_logs", 62f, 644f));
            Assert.Equal("WALL", Floor("barricade_logs", 62f, 610f));
            Assert.Equal("OUTSIDE YARD", Floor("barricade_logs", 62f, 1200f));
            Assert.Equal("WALL", Floor("barricade_logs", 608f, 100f));
            Assert.Equal("OUTSIDE YARD", Floor("barricade_logs", 1560f, 0f));
            Assert.Equal(string.Empty, Floor("barricade_logs", 1530f, 0f, 90f));
            Assert.Equal("OUTSIDE HOUSE", Floor("shelf", 62f, 700f));
        }

        [Fact]
        public void EveryNonFlatNonWallFurnitureIsDraggable()
        {
            foreach (var piece in Catalog.Furniture.Pieces)
            {
                var expected = !piece.Flat && !piece.NeedsWall;
                Assert.Equal(expected, HideoutBuildPolicy.IsDraggable(piece));
            }
        }

        [Fact]
        public void FurnitureCanBePlacedInFrontOfDoorsAndWindowsAndSnugToWalls()
        {
            // Right inside north main door (z=608), east inner door (x=224), and west window (x=-544).
            Assert.Equal(string.Empty, Floor("crate_wood", 96f, 576f));
            Assert.Equal(string.Empty, Floor("crate_wood", 256f, 256f, 90f));
            Assert.Equal(string.Empty, Floor("crate_wood", -512f, 416f, 90f));
            // Snug against west outer wall (inner edge of wall placement box is -532).
            Assert.Equal(string.Empty, Floor("lamp_floor", -510f, 480f));
            // Straddling the wall centerline is still rejected.
            Assert.Equal("WALL", Floor("crate_wood", 224f, 256f, 90f));
        }

        [Fact]
        public void BarricadesAreCompleteAndHaveTheirOwnLimit()
        {
            var (store, service) = Rich();
            var types = Catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsBarricade).ToList();
            Assert.True(types.Count >= 2 && Catalog.Furniture.RepairPercent > Catalog.Furniture.RefundPercent);
            Assert.All(types, t => Assert.True(t.Health > 0 && t.WreckPrefab.Length > 0 && t.WreckScale > 0f, t.TypeId));
            Assert.All(Catalog.Furniture.Pieces.Except(types), t => Assert.Equal((0, 0), (t.Health, t.Thorns)));
            for (var i = 0; i < 8; i++)
                Assert.True(service.Build("barricade_logs", 62f, 700f, 0f).Success);
            Assert.False(service.Build("barricade_logs", 62f, 700f, 0f).Success);
            Assert.True(service.Build("barricade_wire", 62f, 700f, 0f).Success);
            Assert.True(service.Build("barricade_wire", 62f, 700f, 0f).Success);
            for (var i = 0; i < 4; i++)
                Assert.True(service.Build("barricade_sandbags", 62f, 700f, 0f).Success);
            Assert.Equal("Barricade limit reached: 14/14.", service.Build("barricade_wire", 62f, 700f, 0f).Message);
            Assert.Equal(0, HideoutBuildPolicy.CountLimited(Catalog.Furniture, store.Current));
            Assert.True(service.Build("crate_wood", X, Z, 0f).Success);
            Assert.Equal(180, store.Current.Hideout.BuiltFurniture[0].Health);
            Assert.Equal(0, store.Current.Hideout.BuiltFurniture.Last().Health);
        }

        [Fact]
        public void DevicesStandOutdoorsHaveTheirOwnLimitAndBurnFuel()
        {
            var (store, service) = Rich(3, 12);
            var types = Catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsDevice).ToList();
            Assert.Equal(new[] { "alarm", "camera", "shock", "winder" }, types.Select(t => t.Device).OrderBy(d => d));
            Assert.All(types, t => Assert.True(t.FuelPercent > 0 && t.Outdoors && t.Lamp.Length == 2 && (t.Device == "alarm" || t.Reach > 0f), t.TypeId));
            Assert.All(Catalog.Furniture.Pieces.Except(types), t => Assert.Equal((0, string.Empty), (t.FuelPercent, t.Device)));
            Assert.Equal(string.Empty, Floor("device_winder", 300f, 700f));
            Assert.Equal("OUTSIDE YARD", Floor("device_winder", 62f, 1200f));

            var pending = new PendingSiegeRecord { Kind = SiegeKind.ScavengerRaid, ThreatTier = 1 };
            store.ApplyProfileMutation(p => { p.Hideout.GeneratorOn = true; p.Hideout.GeneratorFuelUnits = 100; return p; }, store.Current.CampaignRevision);
            Assert.Equal(20, SiegeSettlementCalculator.ComputeFuelReserved(store.Current, pending, Catalog.Furniture));
            { var r = service.Build("device_alarm", 300f, 800f, 0f); Assert.True(r.Success, r.Message); }
            Assert.False(service.Build("device_alarm", 62f, 700f, 0f).Success);
            Assert.Equal(22, SiegeSettlementCalculator.ComputeFuelReserved(store.Current, pending, Catalog.Furniture));
            Assert.Equal(20, SiegeSettlementCalculator.ComputeFuelReserved(store.Current, pending));
            for (var i = 0; i < 2; i++)
            {
                { var r = service.Build("device_winder", 300f, 800f, 0f); Assert.True(r.Success, r.Message); }
                { var r = service.Build("device_shock", 300f, 800f, 0f); Assert.True(r.Success, r.Message); }
            }
            for (var i = 0; i < 3; i++)
                { var r = service.Build("device_camera", 300f, 800f, 0f); Assert.True(r.Success, r.Message); }
            Assert.Equal("Device limit reached: 8/8.", service.Build("device_camera", 62f, 700f, 0f).Message);
            Assert.Equal(85, HideoutBuildPolicy.DeviceFuelPercent(Catalog.Furniture, store.Current));
            Assert.Equal(0, HideoutBuildPolicy.CountLimited(Catalog.Furniture, store.Current));
        }

        [Theory]
        [InlineData(0f, 0f, -500f, true)]
        [InlineData(0f, 0f, 500f, false)]
        [InlineData(0f, 0f, -901f, false)]
        [InlineData(0f, 500f, -500f, true)]
        [InlineData(0f, 500f, -300f, false)]
        [InlineData(90f, -500f, 0f, true)]
        [InlineData(90f, 500f, 0f, false)]
        [InlineData(180f, 100f, 500f, true)]
        public void CamerasLookAwayFromTheirWall(float yaw, float x, float z, bool sees)
        {
            Assert.Equal(sees, HideoutBuildPolicy.IsInView(Catalog.Furniture.Find("device_camera"), 0f, 0f, yaw, x, z));
        }

        [Theory]
        [InlineData(0f, 0f, 65f, 0f, -500f, true)]
        [InlineData(0f, 0f, 65f, 0f, 500f, false)]
        [InlineData(0f, 0f, -65f, 0f, 500f, true)]
        [InlineData(0f, 0f, 65f, 400f, -300f, true)]
        [InlineData(0f, 0f, 65f, 500f, -60f, false)]
        [InlineData(0f, 0f, 65f, 500f, 60f, false)]
        [InlineData(0f, 0f, 200f, 0f, -500f, false)]
        [InlineData(0f, 120f, 65f, 120f, -500f, false)]
        [InlineData(90f, 65f, 0f, -500f, 0f, true)]
        [InlineData(90f, 65f, 0f, 500f, 0f, false)]
        [InlineData(90f, 0f, 65f, 0f, -500f, false)]
        public void SandbagsCoverWhoeverStandsBehindThem(float yaw, float manX, float manZ, float fromX, float fromZ, bool covered)
        {
            var bags = Catalog.Furniture.Find("barricade_sandbags");
            Assert.True(HideoutBuildPolicy.IsPost(bags) && !HideoutBuildPolicy.IsPost(Catalog.Furniture.Find("barricade_logs")));
            Assert.Equal(covered, HideoutBuildPolicy.IsBehind(bags, 300f, 700f, yaw, 300f + manX, 700f + manZ, 300f + fromX, 700f + fromZ));
        }

        [Fact]
        public void MenStandBehindTheirPostAndYardLampsNeedNoFloor()
        {
            var bags = Catalog.Furniture.Find("barricade_sandbags");
            foreach (var yaw in new[] { 0f, 45f, 90f, 180f, 270f })
            {
                var at = HideoutBuildPolicy.StandAt(bags, 300f, 700f, yaw);
                // Away from what the post faces, just as the back of a camera.
                Assert.False(HideoutBuildPolicy.IsInView(bags, 300f, 700f, yaw, at[0], at[1]));
                Assert.True(HideoutBuildPolicy.IsBehind(bags, 300f, 700f, yaw, at[0], at[1], 600f - at[0], 1400f - at[1]));
            }
            Assert.Equal(string.Empty, Floor("lamp_yard", 300f, 800f));
            Assert.Equal("OUTSIDE HOUSE", Floor("lamp_floor", 300f, 800f));
            Assert.Equal("OUTSIDE YARD", Floor("lamp_yard", 62f, 1200f));
        }

        private static void SetHealth(MemoryStore store, params int[] healths)
        {
            store.ApplyProfileMutation(p =>
            {
                for (var i = 0; i < healths.Length; i++)
                    p.Hideout.BuiltFurniture[i].Health = healths[i];
                return p;
            }, store.Current.CampaignRevision);
        }

        [Fact]
        public void RepairsCostByDamageAndAreAllOrNothing()
        {
            var (store, service) = Rich();
            service.Build("barricade_logs", 62f, 700f, 0f); // 2 wood, 2 nails
            service.Build("barricade_logs", 300f, 700f, 0f);
            Assert.Equal("Nothing to repair.", service.Repair(null).Message);
            SetHealth(store, 90, 0);
            Assert.Equal(new[] { 1, 1 }, service.QuoteRepair(store.Current, "built/barricade_logs/1").Select(m => m.Value)); // 0.6, rounded up
            Assert.Equal(new[] { 2, 2 }, service.QuoteRepair(store.Current, "built/barricade_logs/2").Select(m => m.Value));
            var wood = Count(store, "wood");
            Assert.True(service.Repair(null).Success);
            Assert.Equal((wood - 3, 180, 180), (Count(store, "wood"), store.Current.Hideout.BuiltFurniture[0].Health, store.Current.Hideout.BuiltFurniture[1].Health));

            SetHealth(store, 0, 0);
            store.ApplyProfileMutation(p => { p.HomeInventory.Stash = SerializedInventory.Empty(20); return p; }, store.Current.CampaignRevision);
            Assert.StartsWith("Missing materials", service.Repair("built/barricade_logs/2").Message);
            Assert.Equal(0, store.Current.Hideout.BuiltFurniture[1].Health);
            Assert.Equal("That barricade is no longer there.", service.Repair("built/barricade_logs/9").Message);
        }

        [Fact]
        public void ScrapReturnsLessForDamageAndNothingForAWreck()
        {
            var (store, service) = Rich();
            service.Build("barricade_wire", 62f, 700f, 0f); // half of 2, 3 and 1
            var record = store.Current.Hideout.BuiltFurniture[0];
            Assert.Equal(new[] { 1, 1 }, HideoutBuildPolicy.Refund(Catalog.Furniture, record, store.Current).Select(m => m.Value));
            SetHealth(store, 140);
            Assert.Empty(HideoutBuildPolicy.Refund(Catalog.Furniture, store.Current.Hideout.BuiltFurniture[0], store.Current));
            SetHealth(store, 0);
            var wood = Count(store, "wood");
            Assert.True(service.Scrap("built/barricade_wire/1").Success);
            Assert.Equal((wood, 0), (Count(store, "wood"), store.Current.Hideout.BuiltFurniture.Count));
        }

        [Fact]
        public void ThePerkMakesBarricadesTougherWithTheNextRepair()
        {
            var (store, service) = Rich();
            service.Build("barricade_logs", 62f, 700f, 0f);
            store.ApplyProfileMutation(p => { p.Hideout.PerkRanks[OvenPerkService.EngineerBranchId] = 3; return p; }, store.Current.CampaignRevision);
            Assert.Equal((180, 234), (store.Current.Hideout.BuiltFurniture[0].Health, HideoutBuildPolicy.MaxHealth(Catalog.Furniture.Find("barricade_logs"), store.Current)));
            Assert.True(service.Repair("built/barricade_logs/1").Success);
            Assert.Equal(234, store.Current.Hideout.BuiltFurniture[0].Health);
            Assert.Equal(0, HideoutBuildPolicy.MaxHealth(Catalog.Furniture.Find("shelf"), store.Current));

            // The last rank also mends what still stands after a victory.
            service.Build("barricade_logs", 300f, 700f, 0f);
            var profile = store.Current.Clone();
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege", Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.OutcomeCaptured, CapturedOutcome = SiegeOutcomeKind.Victory,
                CapturedSurvivors = new LoadoutSnapshot(),
                CapturedBarricades = new Dictionary<string, int> { ["built/barricade_logs/1"] = 100, ["built/barricade_logs/2"] = 0 }
            };
            Assert.Equal(new[] { 136, 0 }, SiegeSettlementCalculator.Settle(profile, "siege", Catalog, out _).Hideout.BuiltFurniture.Select(b => b.Health));
        }

        [Theory]
        [InlineData(SiegeOutcomeKind.Victory)]
        [InlineData(SiegeOutcomeKind.Defeat)]
        public void SiegeDamageStaysAndNothingHeals(SiegeOutcomeKind outcome)
        {
            var (store, service) = Rich();
            for (var i = 0; i < 4; i++)
                service.Build("barricade_logs", 62f, 700f, 0f);
            SetHealth(store, 180, 180, 50, 180);
            var profile = store.Current.Clone();
            profile.ActiveSiege = new ActiveSiegeLedger
            {
                SiegeId = "siege", Kind = SiegeKind.ScavengerRaid, Status = SiegeLedgerStatus.OutcomeCaptured, CapturedOutcome = outcome,
                CapturedSurvivors = new LoadoutSnapshot(),
                CapturedBarricades = new Dictionary<string, int>
                {
                    ["built/barricade_logs/1"] = 70, ["built/barricade_logs/2"] = -5, ["built/barricade_logs/3"] = 180, ["built/unknown/1"] = 4
                }
            };
            Assert.NotSame(profile.ActiveSiege.CapturedBarricades, profile.Clone().ActiveSiege.CapturedBarricades);
            var settled = SiegeSettlementCalculator.Settle(profile, "siege", Catalog, out _);
            Assert.Equal(new[] { 70, 0, 50, 180 }, settled.Hideout.BuiltFurniture.Select(b => b.Health));
            Assert.Equal(180, profile.Hideout.BuiltFurniture[0].Health);

            profile.ActiveSiege.CapturedBarricades = null;
            Assert.Equal(new[] { 180, 180, 50, 180 }, SiegeSettlementCalculator.Settle(profile, "siege", Catalog, out _).Hideout.BuiltFurniture.Select(b => b.Health));
        }

        [Fact]
        public void EveryBossHasOneTrophy()
        {
            var bosses = Catalog.Raids.Raids.SelectMany(r => HvtRosterPolicy.All(r).Select(b => HvtRosterPolicy.IdOf(r, b))).Distinct().OrderBy(s => s, StringComparer.Ordinal);
            var trophies = Catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsTrophy).ToList();
            Assert.Equal(bosses, trophies.Select(t => t.BossId).OrderBy(s => s, StringComparer.Ordinal));
            Assert.All(trophies, t => Assert.Equal((1, 0), (t.MaxCount, t.Slots)));
            foreach (var part in Catalog.Furniture.Pieces.SelectMany(p => p.Parts))
            {
                Assert.True(part.Prefab.Length > 0 && part.ScaleX > 0 && part.ScaleZ > 0);
                Assert.True(part.Color == null || part.Color.Length == 4 && part.Color.All(c => c >= 0f && c <= 1f));
                Assert.True(part.Image.Length == 0 || File.Exists(Path.Combine(Content.Directory, "art", part.Image)), part.Image);
            }
        }

        [Fact]
        public void BossKillsCountOnlyWithAnExtractionAndOldHistoryIsKept()
        {
            var profile = Make.NewCampaign(0);
            var dog = Catalog.Furniture.Find("trophy_dog");
            var bear = Catalog.Furniture.Find("trophy_bear");
            Assert.Equal(0, HideoutTrophyPolicy.KillsFor(profile, dog));
            profile.CompletedRuns.Add(new CompletedRunRecord { RunId = "a", SectorId = "dry_meadow", Outcome = RunOutcomeKind.Extracted, HvtDefeated = true });
            profile.CompletedRuns.Add(new CompletedRunRecord { RunId = "b", SectorId = "swamp", Outcome = RunOutcomeKind.KilledInAction, HvtDefeated = true });
            profile.CompletedRuns.Add(new CompletedRunRecord { RunId = "c", SectorId = "old_woods", Outcome = RunOutcomeKind.Extracted });
            Assert.Equal("dry_meadow", Assert.Single(HideoutTrophyPolicy.Kills(profile)).Key);

            HideoutTrophyPolicy.RecordExtraction(profile, "Dry_Meadow", new CapturedRaidFacts { HvtDefeated = true });
            HideoutTrophyPolicy.RecordExtraction(profile, "swamp", new CapturedRaidFacts { HvtDefeated = false });
            HideoutTrophyPolicy.RecordExtraction(profile, "old_woods", new CapturedRaidFacts { HvtDefeated = true });
            // From here on the history no longer matters.
            profile.CompletedRuns.Clear();
            var copy = profile.Clone();
            Assert.Equal((2, 1), (HideoutTrophyPolicy.KillsFor(copy, dog), HideoutTrophyPolicy.KillsFor(copy, bear)));
            Assert.Equal("THE PACKMASTER", HideoutTrophyPolicy.BossName(Catalog, dog));
            copy.Hideout.BossKills.Clear();
            Assert.Equal(2, HideoutTrophyPolicy.Kills(profile).Count);
        }

        [Fact]
        public void ATrophyIsFreeOnceItsBossIsDeadAndIgnoresTheLimit()
        {
            var store = new MemoryStore(Make.NewCampaign(0));
            var service = new HideoutBuildService(store, Catalog);
            Assert.Equal("Kill THE DROWNED and extract first.", service.Build("trophy_swamper", X, Z, 0f).Message);
            store.ApplyProfileMutation(p =>
            {
                HideoutTrophyPolicy.RecordExtraction(p, "swamp", new CapturedRaidFacts { HvtDefeated = true });
                for (var i = 1; i <= Catalog.Furniture.MaxPieces; i++)
                    p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/shelf/" + i, TypeId = "shelf", Number = i });
                return p;
            }, store.Current.CampaignRevision);
            Assert.True(service.Build("trophy_swamper", X, Z, 0f).Success);
            Assert.False(service.Build("trophy_swamper", X, Z, 0f).Success);
            Assert.False(service.Build("trophy_bear", X, Z, 0f).Success);
            Assert.Equal((0, Catalog.Furniture.MaxPieces), (store.Current.Credits, HideoutBuildPolicy.CountLimited(Catalog.Furniture, store.Current)));
            Assert.True(service.Scrap("built/trophy_swamper/1").Success);
            Assert.True(service.Build("trophy_swamper", X, Z, 0f).Success);
        }

        [Fact]
        public void ARugMayLieUnderStationsButNotOutside()
        {
            var rug = Catalog.Furniture.Find("trophy_bear");
            var tub = Catalog.Furniture.Find("trophy_swamper");
            Assert.Equal("WALL", HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, tub, -96f, 448f, 0f));
            Assert.Equal(string.Empty, HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, tub, -50f, 448f, 0f));
            Assert.Equal(string.Empty, HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, rug, -420f, 490f, 0f));
            Assert.Equal("OUTSIDE HOUSE", HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, rug, 2000f, 100f, 0f));
        }

        [Fact]
        public void UpgradePiecesAndDoorsStandOnReservedFloor()
        {
            var reserved = Catalog.Furniture.Reserved;
            Assert.All(reserved, r => Assert.True(r.X1 > r.X0 && r.Z1 > r.Z0, r.Label));
            var bodies = Catalog.HideoutVisuals.Families.Where(f => f.UpgradeId == "workbench").SelectMany(f => f.Pieces).Where(HideoutVisualPolicy.HasBody).Select(p => (p.Name, p.X, p.Z));
            reserved = reserved.Concat(HideoutPlan.Default.Openings.Where(o => o.Kind != "window").Select(HideoutStructurePolicy.DoorSpace)).ToList();
            foreach (var door in new[] { (-96f, 448f), (-320f, 224f), (62f, 608f), (224f, 256f) })
                Assert.Contains(reserved, r => r.Label == "DOOR" && door.Item1 >= r.X0 && door.Item1 <= r.X1 && door.Item2 >= r.Z0 && door.Item2 <= r.Z1);
            Assert.All(bodies, b => Assert.Contains(reserved, r => b.Item2 >= r.X0 && b.Item2 <= r.X1 && b.Item3 >= r.Z0 && b.Item3 <= r.Z1));
        }

        [Fact]
        public void EveryUpgradeButTheWorkbenchHasAStationAsLargeAsItsBodies()
        {
            var stations = Catalog.Furniture.Pieces.Where(HideoutBuildPolicy.IsUpgrade).ToList();
            Assert.Equal(Catalog.HideoutVisuals.Families.Select(f => f.UpgradeId).Where(id => id != "workbench").OrderBy(id => id), stations.Select(s => s.UpgradeId).OrderBy(id => id));
            foreach (var s in stations)
            {
                Assert.All(Catalog.HideoutVisuals.Families.Single(f => f.UpgradeId == s.UpgradeId).Pieces.Where(HideoutVisualPolicy.HasBody),
                    p => Assert.True(Math.Abs(p.X - s.Home[0]) < s.Width / 2f && Math.Abs(p.Z - s.Home[1]) < s.Depth / 2f, s.TypeId + " " + p.Name));
            }
        }

        [Fact]
        public void AStationIsPlacedAfterBuyingAndNeverTakesFloorBefore()
        {
            var (store, service) = Rich();
            Assert.Equal("Upgrade not bought.", service.FindBuildRefusal(store.Current, "upgrade_med"));
            // The radio desk and the essence lab are there from the start.
            Assert.Equal(new[] { "essence_lab", "upgrade_radio" }, HideoutBuildPolicy.Unplaced(Catalog.Furniture, store.Current).Select(d => d.TypeId).OrderBy(id => id));
            Assert.True(service.PlaceOldUpgrades());
            Assert.Equal(2, store.Current.Hideout.BuiltFurniture.Count);
            store.Current.Upgrades.MedStationLevel = 0;
            foreach (var material in Catalog.Upgrades.Upgrades.Single(u => u.UpgradeId == "med_station").Levels[0].Materials)
                InventoryOperations.AddItem(store.Current.HomeInventory.Stash, Make.Item(material.TypeId, material.Amount), Catalog);
            var bought = new HideoutUpgradeService(store, Catalog).PurchaseUpgrade("med_station");
            Assert.True(bought.Success, bought.Message);
            // Not put anywhere on its own, not even on the next visit.
            Assert.False(service.PlaceOldUpgrades());
            Assert.Equal("upgrade_med", Assert.Single(HideoutBuildPolicy.Unplaced(Catalog.Furniture, store.Current)).TypeId);
            var credits = store.Current.Credits;
            var built = service.Build("upgrade_med", X, Z, 90f);
            Assert.True(built.Success, built.Message);
            Assert.Equal(credits, store.Current.Credits);
            Assert.Empty(HideoutBuildPolicy.Unplaced(Catalog.Furniture, store.Current));
            Assert.False(service.Build("upgrade_med", X, Z + 200f, 0f).Success);
            var record = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "upgrade_med");
            Assert.Equal("MED STATION", HideoutBuildPolicy.LabelOf(Catalog.Furniture, record));
            Assert.Equal("MED STATION", HideoutBuildPolicy.LabelOf(Catalog.Furniture, store.Current, record));
            Assert.False(service.Scrap(record.FurnitureId).Success);
            Assert.True(service.Move(record.FurnitureId, X, Z + 20f, 0f).Success);
        }

        [Fact]
        public void TheRadioDeskStandsInEveryHouseAndStaysTheSameWhenUpgraded()
        {
            Assert.Equal("upgrade_radio", Assert.Single(Catalog.Furniture.Pieces, p => p.FromStart).TypeId);
            var (store, service) = Rich();
            store.Current.Upgrades = new HideoutUpgradeState();
            var definition = Catalog.Furniture.Find("upgrade_radio");
            Assert.True(service.PlaceOldUpgrades());
            var desk = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "upgrade_radio");
            Assert.Equal(new[] { definition.Home[0], definition.Home[1] }, new[] { desk.WorldX, desk.WorldZ });
            Assert.Equal(0, store.Current.Upgrades.FieldRadioLevel);
            Assert.Equal(0, HideoutBuildPolicy.LevelShown(definition, store.Current));
            Assert.Equal("One only.", service.FindBuildRefusal(store.Current, "upgrade_radio"));
            Assert.False(service.PlaceOldUpgrades());

            Assert.True(service.Move(desk.FurnitureId, X, Z, 90f).Success);
            var before = HideoutBuildPolicy.AsStanding(definition, store.Current);
            for (var level = 1; level <= 2; level++)
            {
                foreach (var material in Catalog.Upgrades.Upgrades.Single(u => u.UpgradeId == "field_radio").Levels[level - 1].Materials)
                    InventoryOperations.AddItem(store.Current.HomeInventory.Stash, Make.Item(material.TypeId, material.Amount), Catalog);
                var bought = new HideoutUpgradeService(store, Catalog).PurchaseUpgrade("field_radio");
                Assert.True(bought.Success, bought.Message);
                if (level == 1)
                    Assert.Same(before, HideoutBuildPolicy.AsStanding(definition, store.Current));
                Assert.False(service.PlaceOldUpgrades());
                var same = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "upgrade_radio");
                Assert.Equal((desk.FurnitureId, X, Z, 90f), (same.FurnitureId, same.WorldX, same.WorldZ, same.RotationY));
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void AMissingRadioDeskFindsRoomElsewhereOrWaits(int level)
        {
            var (store, service) = Rich();
            store.Current.Upgrades.FieldRadioLevel = level;
            store.Current.Hideout.StartersGiven = new List<string> { HideoutBuildPolicy.UpgradeKey("field_radio"), HideoutBuildPolicy.UpgradeKey("essence_stove") };
            var home = Catalog.Furniture.Find("upgrade_radio").Home;
            var number = 0;
            void Block(float x, float z)
            {
                number++;
                store.Current.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = HideoutBuildPolicy.MakeId("crate_wood", number), TypeId = "crate_wood", Number = number, WorldX = x, WorldZ = z });
            }
            for (var x = -160; x <= 160; x += 80)
                for (var z = -80; z <= 80; z += 40)
                    Block(home[0] + x, home[1] + z);
            Assert.True(service.PlaceOldUpgrades());
            var desk = store.Current.Hideout.BuiltFurniture.Single(b => b.TypeId == "upgrade_radio");
            Assert.True(Math.Abs(desk.WorldX - home[0]) > 64 || Math.Abs(desk.WorldZ - home[1]) > 64);
            Assert.Equal(level, store.Current.Upgrades.FieldRadioLevel);

            store.Current.Hideout.BuiltFurniture.Remove(desk);
            for (var x = -1000; x <= 1800; x += 70)
                for (var z = -700; z <= 1200; z += 60)
                    Block(x, z);
            Assert.False(service.PlaceOldUpgrades());
            Assert.Contains(HideoutBuildPolicy.Unplaced(Catalog.Furniture, store.Current), d => d.TypeId == "upgrade_radio");
            store.Current.Hideout.BuiltFurniture.Clear();
            Assert.True(service.PlaceOldUpgrades());
        }

        [Fact]
        public void StationsOfOldCampaignsStayWhereTheyStoodOnce()
        {
            var (store, service) = Rich();
            store.Current.Upgrades.PackRigLevel = store.Current.Upgrades.FieldRadioLevel = store.Current.Upgrades.MedStationLevel = 2;
            store.Current.Upgrades.SecureCaseLevel = 1;
            Assert.True(service.PlaceOldUpgrades());
            Assert.Equal(5, store.Current.Hideout.BuiltFurniture.Count);
            Assert.All(store.Current.Hideout.BuiltFurniture, b =>
            {
                var home = Catalog.Furniture.Find(b.TypeId).Home;
                Assert.True(Math.Abs(home[0] - b.WorldX) <= 64 && Math.Abs(home[1] - b.WorldZ) <= 64, b.TypeId);
                Assert.Equal(string.Empty, HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, HideoutBuildPolicy.AsStanding(Catalog.Furniture.Find(b.TypeId), store.Current), b.WorldX, b.WorldZ, b.RotationY));
            });
            Assert.False(service.PlaceOldUpgrades());
        }

        [Fact]
        public void EveryPieceFitsSomewhereInBothDirections()
        {
            foreach (var piece in Catalog.Furniture.Pieces)
            {
                foreach (var yaw in new[] { 0f, 90f })
                {
                    var free = 0;
                    for (var x = -520; x <= 580; x += 20)
                        for (var z = -70; z <= 580; z += 20)
                            free += HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, piece, x, z, yaw).Length == 0 ? 1 : 0;
                    Assert.True(free > 100, piece.TypeId + " " + yaw + ": " + free);
                }
            }
        }

        [Theory]
        [InlineData(400f, 100f, 0f, "")]
        [InlineData(2000f, 100f, 0f, "OUTSIDE HOUSE")]
        [InlineData(224f, 256f, 90f, "WALL")]
        [InlineData(440f, 200f, 0f, "")]
        [InlineData(-430f, 400f, 0f, "")]
        [InlineData(-430f, 400f, 90f, "")]
        [InlineData(float.NaN, 100f, 0f, "INVALID SPOT")]
        [InlineData(400f, 100f, float.PositiveInfinity, "INVALID SPOT")]
        public void FloorRulesRespectTheTurnOfThePiece(float x, float z, float yaw, string expected)
        {
            var shelf = Catalog.Furniture.Find("shelf");
            Assert.Equal(expected, HideoutBuildPolicy.FindFloorError(Catalog.Furniture, null, shelf, x, z, yaw));
        }

        [Fact]
        public void BuildingTakesExactlyThePriceOnce()
        {
            var (store, service) = Rich();
            var definition = Catalog.Furniture.Find("crate_wood");
            var before = HideoutBuildPolicy.Materials(definition).ToDictionary(m => m.Key, m => Count(store, m.Key));
            var result = service.Build("crate_wood", X, Z, 90f);
            Assert.True(result.Success, result.Message);
            Assert.Equal(20000 - definition.Credits, store.Current.Credits);
            Assert.All(HideoutBuildPolicy.Materials(definition), m => Assert.Equal(before[m.Key] - m.Value, Count(store, m.Key)));
            var record = Assert.Single(store.Current.Hideout.BuiltFurniture);
            Assert.Equal(("built/crate_wood/1", X, Z, 90f), (record.FurnitureId, record.WorldX, record.WorldZ, record.RotationY));
        }

        [Fact]
        public void ARefusedBuildChangesNothing()
        {
            var (store, service) = Rich(bench: 1);
            var before = store.Current;
            Assert.False(service.Build("cabinet", X, Z, 0f).Success);
            Assert.False(service.Build("crate_wood", 224f, 256f, 0f).Success);
            Assert.False(service.Build("nothing", X, Z, 0f).Success);
            Assert.Same(before, store.Current);

            var poor = new MemoryStore(Make.NewCampaign(20000));
            Assert.Contains("Missing materials", new HideoutBuildService(poor, Catalog).Build("crate_wood", X, Z, 0f).Message);
            Assert.Equal(20000, poor.Current.Credits);
        }

        [Fact]
        public void LimitsPerPieceAndInTotalHold()
        {
            var (store, service) = Rich(sets: 12);
            foreach (var piece in Catalog.Furniture.Pieces.Where(HideoutBuildPolicy.StoresItems))
            {
                for (var i = 0; i < piece.MaxCount && store.Current.Hideout.BuiltFurniture.Count < Catalog.Furniture.MaxPieces; i++)
                    Assert.True(service.Build(piece.TypeId, X, Z, 0f).Success, piece.TypeId + service.FindBuildRefusal(store.Current, piece.TypeId));
                Assert.False(service.Build(piece.TypeId, X, Z, 0f).Success);
            }
            Assert.Equal(Catalog.Furniture.MaxPieces, store.Current.Hideout.BuiltFurniture.Count);
            Assert.Equal(Catalog.Furniture.MaxPieces, store.Current.Hideout.BuiltFurniture.Select(b => b.FurnitureId).Distinct().Count());
        }

        [Fact]
        public void MovingKeepsTheContentsAndForgetsTheDrag()
        {
            var (store, service) = Rich();
            service.Build("crate_wood", X, Z, 0f);
            var id = store.Current.Hideout.BuiltFurniture[0].FurnitureId;
            store.ApplyProfileMutation(p =>
            {
                p.HomeInventory.FurnitureContainers.Add(Fill(id, Make.Item("axe")));
                p.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = id, WorldX = 1f });
                p.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "other", WorldX = 1f });
                return p;
            }, store.Current.CampaignRevision);
            var credits = store.Current.Credits;
            Assert.False(service.Move(id, 224f, 256f, 0f).Success);
            Assert.True(service.Move(id, 450f, 0f, 90f).Success);
            var record = store.Current.Hideout.BuiltFurniture[0];
            Assert.Equal((450f, 0f, 90f), (record.WorldX, record.WorldZ, record.RotationY));
            Assert.Equal("other", Assert.Single(store.Current.Hideout.MovedFurniture).FurnitureId);
            Assert.Equal((1, credits), (Count(store, "axe"), store.Current.Credits));
        }

        [Fact]
        public void OnlyEmptyFurnitureCanBeScrapped()
        {
            var (store, service) = Rich();
            service.Build("crate_wood", X, Z, 0f);
            var id = store.Current.Hideout.BuiltFurniture[0].FurnitureId;
            store.ApplyProfileMutation(p => { p.HomeInventory.FurnitureContainers.Add(Fill(id, Make.Item("axe"))); return p; }, store.Current.CampaignRevision);
            var before = store.Current;
            Assert.False(service.Scrap(id).Success);
            Assert.False(service.Scrap("built/crate_wood/9").Success);
            Assert.Same(before, store.Current);

            store.ApplyProfileMutation(p => { p.HomeInventory.FurnitureContainers[0].Inventory.Slots.Clear(); return p; }, store.Current.CampaignRevision);
            var credits = store.Current.Credits;
            var wood = Count(store, "wood");
            Assert.True(service.Scrap(id).Success);
            Assert.Empty(store.Current.Hideout.BuiltFurniture);
            Assert.Empty(store.Current.HomeInventory.FurnitureContainers);
            Assert.Equal((credits, wood + 1), (store.Current.Credits, Count(store, "wood")));
        }

        [Fact]
        public void ARefundWithoutRoomWaitsInsteadOfVanishing()
        {
            var (store, service) = Rich(sets: 1);
            service.Build("crate_wood", X, Z, 0f);
            store.ApplyProfileMutation(p =>
            {
                p.HomeInventory.Stash = SerializedInventory.Empty(0);
                p.HomeInventory.PlayerInventory = SerializedInventory.Empty(0);
                return p;
            }, store.Current.CampaignRevision);
            Assert.True(service.Scrap("built/crate_wood/1").Success);
            Assert.Equal((1, 1), (store.Current.OverflowItems.Single(i => i.TypeId == "wood").Amount, store.Current.OverflowItems.Single(i => i.TypeId == "nail").Amount));
        }

        [Fact]
        public void ANewPieceNeverTakesOverTheContainerOfAnother()
        {
            var (store, service) = Rich();
            store.ApplyProfileMutation(p => { p.HomeInventory.FurnitureContainers.Add(Fill("BUILT/crate_wood/1", Make.Item("axe"))); return p; }, 1);
            service.Build("crate_wood", X, Z, 0f);
            Assert.Equal("built/crate_wood/2", store.Current.Hideout.BuiltFurniture[0].FurnitureId);
            Assert.Equal("WOODEN CRATE 2", HideoutBuildPolicy.LabelOf(Catalog.Furniture, store.Current.Hideout.BuiltFurniture[0]));
        }

        [Fact]
        public void NothingCanBeBuiltMovedOrScrappedDuringARaid()
        {
            var (store, service) = Rich();
            service.Build("crate_wood", X, Z, 0f);
            var raid = Make.WithRun(store.Current, RunOutcomeKind.Extracted);
            var other = new HideoutBuildService(new MemoryStore(raid), Catalog);
            Assert.False(other.Build("crate_wood", X, Z, 0f).Success);
            Assert.False(other.Move("built/crate_wood/1", X, 50f, 0f).Success);
            Assert.False(other.Scrap("built/crate_wood/1").Success);
        }
    }
}
