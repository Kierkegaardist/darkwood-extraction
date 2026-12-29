using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class RoomBlueprintTests
    {
        private static readonly ContentCatalog Catalog = Content.Load();

        private sealed class House
        {
            public MemoryStore Store;
            public HideoutBuildService Building;
            public HideoutStructureService Structure;
            public HideoutUndoService Undo;
            public RoomBlueprintService Rooms;

            public CampaignProfile Now
            {
                get { return Store.Current; }
            }

            public void Do(System.Func<Economy.TradeResult> action)
            {
                var before = Now;
                var result = action();
                Assert.True(result.Success, result.Message);
                Undo.Note(before, Now);
            }

            public int Count(string type)
            {
                return InventoryOperations.CountItems(InventoryOperations.EnumerateOwned(Now).ToList(), type);
            }

            public (int, int, int, int, int, int, int) Wealth()
            {
                return (Now.Credits, Count("wood"), Count("nail"), Count("rag"), Count("junk"), Count("wire"), Now.Hideout.BuiltFurniture.Count);
            }
        }

        [Fact]
        public void PeopleSitOnTheirSeats()
        {
            var seats = Catalog.Furniture.Pieces.Where(one => one.Seats.Count > 0).ToList();
            Assert.Equal(6, seats.Count);
            foreach (var one in seats)
                Assert.All(one.Seats, seat => Assert.True(seat.Length == 2 && System.Math.Abs(seat[0]) < one.Width / 2 && System.Math.Abs(seat[1]) < one.Depth / 2, one.TypeId));
        }

        [Fact]
        public void ChairsOfABlueprintFaceTheTable()
        {
            var chairs = 0;
            foreach (var room in Catalog.Furniture.Rooms)
            foreach (var chair in room.Pieces.Where(p => p.TypeId == "decor_chair"))
            {
                var table = room.Pieces.Where(p => p.TypeId.StartsWith("decor_table")).OrderBy(p => (p.X - chair.X) * (p.X - chair.X) + (p.Z - chair.Z) * (p.Z - chair.Z)).First();
                var yaw = (chair.Yaw + Catalog.Furniture.Find(chair.TypeId).Faces.Value) * System.Math.PI / 180;
                double x = table.X - chair.X, z = table.Z - chair.Z;
                Assert.True((x * System.Math.Sin(yaw) + z * System.Math.Cos(yaw)) / System.Math.Sqrt(x * x + z * z) > 0.9, room.DisplayName);
                chairs++;
            }

            Assert.Equal(5, chairs);
        }

        [Fact]
        public void EveryReadyMadeRoomWorksOnceItIsBuiltAndFurnished()
        {
            var ids = Catalog.Furniture.RoomKinds.Select(k => k.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            foreach (var need in Catalog.Furniture.RoomKinds.SelectMany(k => k.Needs))
            {
                var takes = Catalog.Furniture.Pieces.Where(need.Takes).ToList();
                Assert.True(need.Label.Length > 0 && takes.Sum(p => p.MaxCount) >= need.Count, need.Label);
                Assert.All(need.Types, t => Assert.NotNull(Catalog.Furniture.Find(t)));
            }
            foreach (var room in Catalog.Furniture.Rooms)
            {
                var kind = HideoutRoomPolicy.KindOf(Catalog.Furniture, room.Pieces.ConvertAll(p => Catalog.Furniture.Find(p.TypeId)), out var missing);
                Assert.True(kind != null && missing.Count == 0, room.DisplayName);
                Assert.True(HideoutRoomPolicy.Effects(kind).Length > 0);
                var house = Make_();
                Assert.DoesNotContain(HideoutRoomPolicy.RoomsOf(Catalog.Furniture, house.Now), r => r.Works);
                house.Do(() => house.Rooms.Build(room, 18, -12, 1, true));
                var works = Assert.Single(HideoutRoomPolicy.RoomsOf(Catalog.Furniture, house.Now), r => r.Works);
                Assert.Equal(kind.Id, works.Kind.Id);
                Assert.Equal(room.Pieces.Count, works.Pieces.Count);
            }
        }

        [Fact]
        public void WhatCameWithTheHouseCountsInRooms()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            var config = Catalog.Furniture;
            var profile = house.Now;
            Assert.All(config.Native, n => Assert.NotNull(config.Find(n.TypeId)));
            var chairs = profile.Hideout.BuiltFurniture.Where(b => b.TypeId == "decor_chair").Take(2).ToList();
            var spot = chairs[0];
            profile.Hideout.BuiltFurniture.RemoveAll(chairs.Contains);
            Assert.DoesNotContain(HideoutRoomPolicy.RoomsOf(config, profile), r => r.Works);
            var stool = Assert.Single(config.Native, n => n.TypeId == "decor_stool");
            profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = stool.Id, WorldX = spot.WorldX, WorldZ = spot.WorldZ });
            var room = Assert.Single(HideoutRoomPolicy.RoomsOf(config, profile), r => r.Works);
            Assert.DoesNotContain(stool.Id, room.Pieces);
        }

        [Fact]
        public void TheLampsOfTheHouseLightALivingRoom()
        {
            var config = Catalog.Furniture;
            var pieces = config.Native.Where(n => n.Id.Contains("Lamp_")).Select(n => config.Find(n.TypeId))
                .Concat(new[] { "decor_sofa", "decor_table_lace", "decor_armchair", "decor_armchair" }.Select(config.Find)).ToList();
            Assert.Equal("living", HideoutRoomPolicy.KindOf(config, pieces, out var missing).Id);
            Assert.Empty(missing);
        }

        [Fact]
        public void ARoomNeedsItsFurnitureAndItsWalls()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            var config = Catalog.Furniture;
            var profile = house.Now;
            Assert.Equal(5, HideoutRoomPolicy.BonusOf(config, profile).Health);
            Assert.Equal(HideoutBuildPolicy.ComfortNow(config, profile).Health + 0.05f, HideoutRoomPolicy.TeamHealth(config, profile), 3);

            // Two chairs elsewhere: the room is still known, but does nothing.
            var chairs = profile.Hideout.BuiltFurniture.Where(b => b.TypeId == "decor_chair").Take(2).ToList();
            foreach (var chair in chairs)
                profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = chair.FurnitureId, WorldX = 0, WorldZ = 300 });
            var room = Assert.Single(HideoutRoomPolicy.RoomsOf(config, profile), r => r.Kind?.Id == "kitchen");
            Assert.False(room.Works);
            Assert.Equal("NEEDS 1 SEAT", HideoutRoomPolicy.MissingText(room));
            Assert.Equal(0, HideoutRoomPolicy.BonusOf(config, profile).Health);
            profile.Hideout.MovedFurniture.RemoveAll(m => chairs.Any(c => c.FurnitureId == m.FurnitureId));
            Assert.Equal(5, HideoutRoomPolicy.BonusOf(config, profile).Health);

            // A gap in the wall.
            var grid = new HideoutPlanGrid(profile.Hideout.Plan);
            var edge = room.Cells.OrderByDescending(c => c[0]).ThenBy(c => c[1]).First();
            grid.RemoveWall(true, edge[0] + 1, edge[1]);
            profile.Hideout.Plan = grid.ToPlan();
            Assert.DoesNotContain(HideoutRoomPolicy.RoomsOf(config, profile), r => r.Works);
        }

        private static void Change(House house, System.Action<CampaignProfile> change)
        {
            house.Store.ApplyProfileMutation(p =>
            {
                change(p);
                return p;
            }, house.Now.CampaignRevision);
        }

        [Fact]
        public void AMealNeedsAKitchenAndBreadAndLastsForOneRaid()
        {
            var house = Make_();
            Change(house, p =>
            {
                PeopleRoster.EnsureInitialized(p);
                for (var i = 0; i < 3; i++)
                {
                    p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/" + (900 + i), TypeId = "bed_mattress" });
                    Assert.True(TeamPolicy.Join(Catalog, p, p.Population.People.First(m => m.FactionId == string.Empty), 0));
                }
            });
            var service = new TeamService(house.Store, Catalog);
            Assert.Equal("NEEDS KITCHEN", service.Feed().Message);
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            Change(house, p => InventoryOperations.AddItem(p.HomeInventory.Stash, Make.Item("bread", 1), Catalog));
            Assert.False(service.Feed().Success);
            Change(house, p => InventoryOperations.AddItem(p.HomeInventory.Stash, Make.Item("bread", 2), Catalog));
            var plain = TeamPolicy.HealthFactor(Catalog.Furniture, house.Now, TeamPolicy.Members(house.Now)[0]);
            var fed = service.Feed();
            Assert.True(fed.Success, fed.Message);
            Assert.Equal(1, house.Count("bread"));
            var man = TeamPolicy.Members(house.Now)[0];
            Assert.Equal(plain + 0.2f, TeamPolicy.HealthFactor(Catalog.Furniture, house.Now, man), 3);
            Assert.Equal("ALL FED", service.Feed().Message);

            var raid = house.Now.Clone();
            PeopleRoster.AfterRaid(raid, new CapturedRaidFacts(), "a", false, Catalog);
            Assert.Empty(TeamPolicy.Hungry(raid));
            PeopleRoster.AfterRaid(raid, new CapturedRaidFacts(), "b", true, Catalog);
            Assert.Equal(3, TeamPolicy.Hungry(raid).Count);
            var siege = house.Now.Clone();
            PeopleRoster.AfterSiege(siege, null, Catalog);
            Assert.Equal(3, TeamPolicy.Hungry(siege).Count);
        }

        [Fact]
        public void RoomsHelpTheMenWhoUseThem()
        {
            var house = Make_();
            var man = new Person { Id = "x" };
            var before = TeamPolicy.TrainingGain(Catalog, house.Now);
            house.Do(() => house.Rooms.Build(Room("TRAINING ROOM"), 18, -12, 0, true));
            Assert.Equal(before + 1, TeamPolicy.TrainingGain(Catalog, house.Now));
            Assert.Equal(1.25f * TeamPolicy.Healing(Catalog.Team, 100, 10, true, false), TeamPolicy.Healing(Catalog.Team, 100, 10, true, false, 25), 3);
            Assert.Equal(TeamPolicy.Healing(Catalog.Team, 100, 10, true, true), TeamPolicy.Healing(Catalog.Team, 100, 10, true, true, 25), 3);
            Assert.Equal(0, TeamPolicy.RestOf(Catalog.Furniture, house.Now, man));

            var bunk = Make_();
            bunk.Do(() => bunk.Rooms.Build(Room("BUNK ROOM"), 18, -12, 0, true));
            var bed = HideoutBuildPolicy.TeamBeds(Catalog.Furniture, bunk.Now)[0];
            Assert.Equal(1, HideoutRoomPolicy.RestAt(Catalog.Furniture, bunk.Now, bed.FurnitureId));
            Assert.Equal(0, HideoutRoomPolicy.RestAt(Catalog.Furniture, bunk.Now, "other"));
        }

        private static RoomKind KindOf(params string[] types)
        {
            var kind = HideoutRoomPolicy.KindOf(Catalog.Furniture, types.Select(Catalog.Furniture.Find).ToList(), out var missing);
            return missing.Count == 0 ? kind : null;
        }

        [Fact]
        public void MoreOfTheSameTurnsARoomIntoAnother()
        {
            Assert.Equal("bedroom", KindOf("bed_mattress", "decor_sofa", "lamp_floor").Id);
            Assert.Equal("barracks", KindOf("bed_mattress", "bed_mattress", "decor_sofa", "lamp_floor").Id);
            Assert.Equal("kitchen", KindOf("decor_stove", "decor_table", "decor_chair", "decor_chair", "decor_chair", "decor_chair").Id);
            Assert.Equal("cafeteria", KindOf("decor_oven", "decor_table", "decor_chair", "decor_chair", "decor_chair", "decor_chair", "decor_chair").Id);
            var living = new[] { "decor_sofa", "decor_table", "decor_armchair", "lamp_floor" };
            Assert.Equal("living", KindOf(living).Id);
            var rec = KindOf(living.Concat(living).Concat(new[] { "decor_sofa", "decor_sofa" }).ToArray());
            Assert.Equal("rec", rec.Id);
            Assert.True(rec.Healing > KindOf(living).Healing);
            Assert.True(KindOf("bed_mattress", "decor_chair", "lamp_floor").Sleep > 3 * KindOf("bed_mattress", "bed_mattress", "decor_chair", "lamp_floor").Sleep);
        }

        [Fact]
        public void TooManyBedsHalveARoomButNeverALivingRoom()
        {
            bool Crowded(string id, int beds)
            {
                return HideoutRoomPolicy.IsCrowded(Catalog.Furniture.RoomKinds.Single(k => k.Id == id), Enumerable.Repeat(Catalog.Furniture.Find("bed_mattress"), beds).ToList());
            }
            Assert.False(Crowded("barracks", 4));
            Assert.True(Crowded("barracks", 5));
            Assert.True(Crowded("kitchen", 1));
            Assert.False(Crowded("living", 6) || Crowded("rec", 6));
            Assert.Equal(10, Catalog.Furniture.RoomKinds.Single(k => k.Id == "kitchen").Half().Meals);
        }

        [Fact]
        public void ABedroomHelpsWhoeverSleepsInIt()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("BEDROOM"), 18, -12, 0, true));
            var config = Catalog.Furniture;
            var bed = HideoutBuildPolicy.TeamBeds(config, house.Now)[0];
            Assert.Equal((25, 2), (HideoutRoomPolicy.SleepAt(config, house.Now, bed.FurnitureId), HideoutRoomPolicy.RestAt(config, house.Now, bed.FurnitureId)));
            Assert.Equal(0, HideoutRoomPolicy.StaminaOf(config, house.Now));
            Change(house, p => p.Hideout.BuiltFurniture.Find(b => b.FurnitureId == bed.FurnitureId).TypeId = "bed_own");
            Assert.Equal(20, HideoutRoomPolicy.StaminaOf(config, house.Now));
        }

        [Fact]
        public void TwoBedroomsDoNotStackStaminaAndLabelOnlyTheirOwnBonuses()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("BEDROOM"), 18, -12, 0, true));
            house.Do(() => house.Rooms.Build(Room("BEDROOM"), 18, -20, 0, true));
            var config = Catalog.Furniture;
            var teamBeds = HideoutBuildPolicy.TeamBeds(config, house.Now);
            Assert.Equal(2, teamBeds.Count);
            Change(house, p => p.Hideout.BuiltFurniture.Find(b => b.FurnitureId == teamBeds[0].FurnitureId).TypeId = "bed_own");

            Assert.Equal(20, HideoutRoomPolicy.StaminaOf(config, house.Now));
            var rooms = HideoutRoomPolicy.RoomsOf(config, house.Now).Where(r => r.Works && r.Kind.Id == "bedroom").ToList();
            Assert.Equal(2, rooms.Count);
            var yourRoom = rooms.Single(r => r.Pieces.Contains(teamBeds[0].FurnitureId));
            var otherRoom = rooms.Single(r => r.Pieces.Contains(teamBeds[1].FurnitureId));
            var yourText = HideoutRoomPolicy.Effects(config, house.Now, yourRoom);
            var otherText = HideoutRoomPolicy.Effects(config, house.Now, otherRoom);
            Assert.Contains("YOUR BED +20 STAMINA", yourText);
            Assert.DoesNotContain("SLEEPER", yourText);
            Assert.Contains("SLEEPER +25% HP", otherText);
            Assert.Contains("SLEEPER HEAL +2", otherText);
            Assert.DoesNotContain("YOUR BED", otherText);
            Assert.DoesNotContain("STAMINA", otherText);

            // Moving PlayerBedId to the other bedroom swaps which room shows YOUR BED without stacking stamina.
            Change(house, p => p.Hideout.PlayerBedId = teamBeds[1].FurnitureId);
            Assert.Equal(20, HideoutRoomPolicy.StaminaOf(config, house.Now));
            Assert.Contains("YOUR BED +20 STAMINA", HideoutRoomPolicy.Effects(config, house.Now, otherRoom));
            Assert.DoesNotContain("YOUR BED", HideoutRoomPolicy.Effects(config, house.Now, yourRoom));
        }

        [Fact]
        public void TheWorkbenchCountsAsStorageInStoreRooms()
        {
            var config = Catalog.Furniture;
            var bench = Assert.Single(config.Native, n => n.Id == "fixture/workbench");
            Assert.True(HideoutBuildPolicy.StoresItems(config.Find(bench.TypeId)));

            var house = Make_();
            Change(house, p =>
            {
                p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/1", TypeId = "crate_wood", Number = 1, WorldX = -300f, WorldZ = 500f });
                p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/2", TypeId = "crate_wood", Number = 2, WorldX = -200f, WorldZ = 500f });
                p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/crate_wood/3", TypeId = "crate_wood", Number = 3, WorldX = -300f, WorldZ = 350f });
                p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/lamp_floor/1", TypeId = "lamp_floor", Number = 1, WorldX = -200f, WorldZ = 350f });
            });
            var workshop = Assert.Single(HideoutRoomPolicy.RoomsOf(config, house.Now), r => r.Works && r.Kind?.Id == "store");
            Assert.True(workshop.Works);
            Assert.DoesNotContain(bench.Id, workshop.Pieces);

            // Moving the workbench into another room with 3 storage pieces and a lamp turns it into a working store room.
            var movedHouse = Make_();
            movedHouse.Do(() => movedHouse.Rooms.Build(Room("STORE ROOM"), 18, -12, 0, true));
            var crates = movedHouse.Now.Hideout.BuiltFurniture.Where(b => b.TypeId == "crate_wood").ToList();
            var spot = crates[0];
            Change(movedHouse, p => p.Hideout.BuiltFurniture.RemoveAll(b => b.FurnitureId == spot.FurnitureId));
            Assert.DoesNotContain(HideoutRoomPolicy.RoomsOf(config, movedHouse.Now), r => r.Works && r.Kind?.Id == "store");
            Change(movedHouse, p => p.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = bench.Id, WorldX = spot.WorldX, WorldZ = spot.WorldZ }));
            Assert.Contains(HideoutRoomPolicy.RoomsOf(config, movedHouse.Now), r => r.Works && r.Kind?.Id == "store");
        }

        [Fact]
        public void SeveralKitchensSeatMoreMenAndTheRestEatStanding()
        {
            var house = Make_();
            Assert.Empty(TeamPolicy.MealFor(Catalog, house.Now, 2, out _));
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            var seats = TeamPolicy.MealPlaces(Catalog.Furniture, house.Now).Count;
            Assert.InRange(seats, 3, 4);
            var health = TeamPolicy.MealFor(Catalog, house.Now, seats + 1, out var standing);
            Assert.Equal((1, 20, 5), (standing, health[0], health[seats]));
            Assert.Equal(seats + " MEN +20% HP, 1 MAN +5% HP, 1 WITHOUT SEAT", TeamPolicy.MealText(health, standing));
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -20, 0, true));
            Assert.Equal(2 * seats, TeamPolicy.MealPlaces(Catalog.Furniture, house.Now).Count);
            TeamPolicy.MealFor(Catalog, house.Now, seats + 1, out standing);
            Assert.Equal(0, standing);
        }

        [Fact]
        public void ThePlayerPicksWhoSitsAtAMeal()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            var seats = TeamPolicy.MealPlaces(Catalog.Furniture, house.Now).Count;
            Change(house, p =>
            {
                PeopleRoster.EnsureInitialized(p);
                for (var i = 0; i < seats + 2; i++)
                {
                    p.Hideout.BuiltFurniture.Add(new HideoutBuiltFurnitureRecord { FurnitureId = "built/bed_mattress/" + (900 + i), TypeId = "bed_mattress" });
                    Assert.True(TeamPolicy.Join(Catalog, p, p.Population.People.First(m => m.FactionId == string.Empty), 0));
                }
                InventoryOperations.AddItem(p.HomeInventory.Stash, Make.Item("bread", 5), Catalog);
                TeamPolicy.Members(p)[seats].InSquad = true;
            });
            var men = TeamPolicy.Members(house.Now);
            var service = new TeamService(house.Store, Catalog);
            Assert.True(service.ToggleSeat(men[seats + 1].Id).Success);
            Assert.Equal(new[] { men[seats + 1].Id, men[seats].Id, men[0].Id }, TeamPolicy.Hungry(house.Now).Take(3).Select(m => m.Id));
            Assert.True(service.Feed().Success);
            var fed = TeamPolicy.Members(house.Now);
            Assert.Equal((20, 20, 20, 5), (fed[seats + 1].FedHealth, fed[seats].FedHealth, fed[0].FedHealth, fed[seats - 1].FedHealth));
            Assert.True(service.ToggleSeat(men[0].Id).Success);
            Assert.True(service.ToggleSeat(men[0].Id).Success);
            Assert.False(TeamPolicy.Members(house.Now)[0].SeatFirst);
        }

        [Fact]
        public void ARackMendsItsWeaponsAndSteadiesTheTeam()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("STORE ROOM"), 18, -12, 0, true));
            var config = Catalog.Furniture;
            Assert.Equal(0, HideoutBuildPolicy.RackAim(config, house.Now));
            var rack = house.Now.Hideout.BuiltFurniture.Single(b => b.TypeId == "weapon_rack");
            var full = Catalog.FindItem("axe").NominalDurability;
            var axe = Make.Item("axe");
            axe.Durability = full * 0.5f;
            Change(house, p =>
            {
                var slots = SerializedInventory.Empty(6);
                InventoryOperations.AddItem(slots, axe, Catalog);
                p.HomeInventory.FurnitureContainers.RemoveAll(c => c.ContainerId == rack.FurnitureId);
                p.HomeInventory.FurnitureContainers.Add(new HideoutContainerSnapshot { ContainerId = rack.FurnitureId, Inventory = slots });
            });
            Assert.Equal(5, HideoutBuildPolicy.RackAim(config, house.Now));
            Assert.Equal(5, HideoutRoomPolicy.BonusOf(config, house.Now).Aim);
            var after = house.Now.Clone();
            PeopleRoster.EnsureInitialized(after);
            PeopleRoster.AfterRaid(after, new CapturedRaidFacts(), "r", true, Catalog);
            Assert.Equal(full * 0.75f, after.HomeInventory.FurnitureContainers.Single(c => c.ContainerId == rack.FurnitureId).Inventory.Slots.Single(s => s.Item != null).Item.Durability, 2);
        }

        [Fact]
        public void TheEssenceLabLooksBetterWithEveryThirdSkill()
        {
            var profile = Make.NewCampaign(0);
            var looks = new List<string>();
            var allSkills = new OvenPerkService().GetAllSkills();
            foreach (var skills in new[] { 0, 3, 4, 10, 20 })
            {
                profile.Hideout.UnlockedSkills = allSkills.Take(skills).Select(s => s.SkillId).ToList();
                var pieces = HideoutVisualPolicy.PiecesAt(Catalog.HideoutVisuals, HideoutVisualPolicy.EssenceStoveId, HideoutVisualPolicy.LevelOf(profile, HideoutVisualPolicy.EssenceStoveId));
                Assert.Single(pieces, HideoutVisualPolicy.IsStation);
                looks.Add(string.Join(",", pieces.Select(p => p.Name)));
            }
            Assert.Equal(looks[0], looks[1]);
            Assert.Equal(4, looks.Distinct().Count());
        }

        private static House Make_(int each = 200, int workbench = 3)
        {
            var profile = Make.NewCampaign(20000);
            profile.Upgrades.WorkbenchLevel = workbench;
            profile.Hideout.Mess = new List<HideoutMessRecord>();
            profile.HomeInventory.Stash = SerializedInventory.Empty(200);
            foreach (var type in new[] { "wood", "nail", "rag", "junk", "wire" })
                Assert.Equal(0, InventoryOperations.AddItem(profile.HomeInventory.Stash, Make.Item(type, each), Catalog));
            var store = new MemoryStore(profile);
            var house = new House { Store = store, Building = new HideoutBuildService(store, Catalog), Structure = new HideoutStructureService(store, Catalog) };
            house.Undo = new HideoutUndoService(store, Catalog, house.Structure, house.Building);
            house.Rooms = new RoomBlueprintService(store, Catalog, house.Structure, house.Building);
            return house;
        }

        private static RoomBlueprint Room(string name)
        {
            return Catalog.Furniture.Rooms.Single(r => r.DisplayName == name);
        }

        public static IEnumerable<object[]> AllRooms()
        {
            return Content.Load().Furniture.Rooms.SelectMany(r => Enumerable.Range(0, 4).Select(q => new object[] { r.DisplayName, q }));
        }

        [Theory]
        [MemberData(nameof(AllRooms))]
        public void EveryReadyMadeRoomStandsWithAllItsFurnitureInEveryDirection(string name, int quarters)
        {
            var house = Make_();
            var room = Room(name);
            Assert.Equal(string.Empty, room.FindError());
            var placement = house.Rooms.Preview(house.Now, room, 18, -12, quarters, true);
            Assert.Equal(string.Empty, placement.Problem);
            Assert.All(placement.Pieces, p => Assert.True(p.Reason.Length == 0, p.Spot.TypeId + ": " + p.Reason));
            Assert.Equal(room.Openings.Count, placement.Change.OpeningsAdded);
            Assert.False(placement.Change.DoorIncluded);

            // No two pieces stand in each other.
            var solid = placement.Spots.Where(s => !Catalog.Furniture.Find(s.TypeId).Flat).ToList();
            foreach (var a in solid)
            {
                foreach (var b in solid.Where(b => b != a))
                {
                    var p = HideoutBuildPolicy.Around(Catalog.Furniture.Find(a.TypeId), a.X, a.Z, a.Yaw);
                    var q = HideoutBuildPolicy.Around(Catalog.Furniture.Find(b.TypeId), b.X, b.Z, b.Yaw);
                    Assert.False(p.X0 < q.X1 && p.X1 > q.X0 && p.Z0 < q.Z1 && p.Z1 > q.Z0, a.TypeId + " in " + b.TypeId);
                }
            }
            house.Do(() => house.Rooms.Build(room, 18, -12, quarters, true));
            Assert.Equal(string.Empty, HideoutPlanGrid.FindError(house.Now.Hideout.Plan));
        }

        [Fact]
        public void ARoomIsPaidAndUndoneInOneStep()
        {
            var house = Make_();
            var before = house.Wealth();
            var plan = HideoutStructurePolicy.PlanOf(house.Now);
            var placement = house.Rooms.Preview(house.Now, Room("LIVING ROOM"), 17, -4, 1, true);
            // Its door meets a window of the house, so it gets another one.
            Assert.True(placement.Change.DoorIncluded);
            house.Do(() => house.Rooms.Build(Room("LIVING ROOM"), 17, -4, 1, true));
            Assert.Equal(before.Item1 - placement.Credits, house.Now.Credits);
            foreach (var m in placement.Change.Cost)
                Assert.Equal(200 - m.Value, house.Count(m.Key));
            Assert.Equal(1, house.Undo.Count(house.Now));
            Assert.True(house.Undo.IsStructureNext(house.Now));

            var undone = house.Undo.Undo();
            Assert.True(undone.Success, undone.Message);
            Assert.Equal(before, house.Wealth());
            Assert.True(HideoutStructureService.SamePlan(plan, HideoutStructurePolicy.PlanOf(house.Now)));
            Assert.Equal(0, house.Undo.Count(house.Now));
        }

        [Fact]
        public void UndoRefusesWhileSomethingIsInsideAndChangesNothing()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("STORE ROOM"), 18, -12, 0, true));
            var crate = house.Now.Hideout.BuiltFurniture.Last(b => b.TypeId == "crate_wood").FurnitureId;
            var filled = house.Now.Clone();
            var inside = SerializedInventory.Empty(4);
            InventoryOperations.AddItem(inside, Make.Item("rag", 1), Catalog);
            filled.HomeInventory.FurnitureContainers.Add(new HideoutContainerSnapshot { ContainerId = crate, Inventory = inside });
            house.Store.ApplyProfileMutation(_ => filled, house.Now.CampaignRevision);
            Assert.False(house.Undo.Undo().Success);
            Assert.Contains(house.Now.Hideout.BuiltFurniture, b => b.FurnitureId == crate);
            Assert.True(new HideoutPlanGrid(house.Now.Hideout.Plan).HasFloor(18, -12));
        }

        [Fact]
        public void FurnitureThatIsNotAllowedStaysOutAndIsNotPaid()
        {
            var house = Make_(workbench: 1);
            var placement = house.Rooms.Preview(house.Now, Room("KITCHEN"), 18, -12, 0, true);
            Assert.Equal(string.Empty, placement.Problem);
            Assert.Equal(new[] { "decor_stove", "decor_oven" }, placement.Pieces.Where(p => p.IsRefused).Select(p => p.Spot.TypeId));
            Assert.False(placement.Change.Cost.Any(m => m.Key == "junk"));
            house.Do(() => house.Rooms.Build(Room("KITCHEN"), 18, -12, 0, true));
            Assert.DoesNotContain(house.Now.Hideout.BuiltFurniture, b => b.TypeId == "decor_stove");

            // Two dummies are all there may be.
            house.Do(() => house.Rooms.Build(Room("TRAINING ROOM"), 18, -20, 0, true));
            Assert.Equal(2, house.Rooms.Preview(house.Now, Room("TRAINING ROOM"), 18, 0, 0, true).Pieces.Count(p => p.IsRefused));
        }

        [Theory]
        [InlineData("BUNK ROOM", 1, 0)]
        [InlineData("BUNK ROOM", -1, 0)]
        [InlineData("BUNK ROOM", 0, -1)]
        [InlineData("STORE ROOM", 0, -1)]
        [InlineData("BEDROOM", 1, 0)]
        [InlineData("KITCHEN", 0, -1)]
        [InlineData("LIVING ROOM", 0, -1)]
        public void ARoomNextToItsLikeIsUndone(string name, int right, int up)
        {
            for (var quarters = 0; quarters < 4; quarters++)
            {
                var house = Make_();
                var room = Room(name).Turned(quarters);
                house.Do(() => house.Rooms.Build(Room(name), 16, -9, quarters, true));
                var before = house.Now.Hideout.BuiltFurniture.Count;
                house.Do(() => house.Rooms.Build(Room(name), 16 + right * room.Width, -9 + up * room.Depth, quarters, true));
                var undone = house.Undo.Undo();
                Assert.True(undone.Success, name + " " + quarters + ": " + undone.Message);
                Assert.Equal(before, house.Now.Hideout.BuiltFurniture.Count);
            }
        }

        /// <summary>As the scene saves it: the art of a bed lies on its side, so its object is turned by another quarter.</summary>
        [Fact]
        public void BedsThatWereNudgedDoNotKeepTheNextRoomFromBeingUndone()
        {
            var house = Make_();
            var room = Room("BUNK ROOM");
            house.Do(() => house.Rooms.Build(room, 16, -9, 0, true));
            var beds = house.Now.Hideout.BuiltFurniture.Where(b => b.TypeId == "bed_mattress").Select(b => b.Clone()).ToList();
            house.Do(() => house.Rooms.Build(room, 16 + room.Width, -9, 0, true));
            Change(house, p => p.Hideout.MovedFurniture.AddRange(beds.Select(b => new HideoutFurniturePlacementRecord
            {
                FurnitureId = b.FurnitureId, WorldX = b.WorldX + 2, WorldZ = b.WorldZ - 9, RotationY = 1, Spot = new[] { b.WorldX + 2, b.WorldZ - 9, b.RotationY + 1 }
            })));
            var undone = house.Undo.Undo();
            Assert.True(undone.Success, undone.Message);
            var standing = HideoutFurniturePolicy.Standing(house.Now, beds[0]);
            Assert.Equal(beds[0].WorldZ - 9, standing.WorldZ);
            Assert.Equal(beds[0].RotationY + 1, standing.RotationY);
        }

        [Fact]
        public void AnAccurateRecordLearnsItsSpot()
        {
            var old = new HideoutFurniturePlacementRecord { FurnitureId = "bed", WorldX = 5, WorldZ = 6, RotationY = 1 };
            var live = new HideoutFurniturePlacementRecord { FurnitureId = "bed", WorldX = 5.1f, WorldZ = 6, RotationY = 1, Spot = new[] { 5f, 6f, 91f } };
            var merged = HideoutFurniturePolicy.MergePlacements(new[] { old }, new[] { "bed" }, new[] { live });
            Assert.Equal(91f, Assert.Single(merged).Clone().Stand()[2]);
            Assert.False(HideoutFurniturePolicy.SamePlacements(new[] { old }, merged));
            Assert.Equal(1f, old.Stand()[2]);
        }

        [Fact]
        public void FurnitureCanStayOutAndFollowLater()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("BUNK ROOM"), 18, -12, 0, false));
            var bare = house.Now.Hideout.BuiltFurniture.Count;
            Assert.Equal("NOTHING TO CHANGE", house.Rooms.Preview(house.Now, Room("BUNK ROOM"), 18, -12, 0, false).Problem);
            house.Do(() => house.Rooms.Build(Room("BUNK ROOM"), 18, -12, 0, true));
            Assert.Equal(bare + 6, house.Now.Hideout.BuiltFurniture.Count);
            Assert.False(house.Undo.IsStructureNext(house.Now));
            // Everything stands already.
            Assert.Equal("NOTHING TO CHANGE", house.Rooms.Preview(house.Now, Room("BUNK ROOM"), 18, -12, 0, true).Problem);
        }

        [Fact]
        public void ACopiedRoomIsTheSameAgain()
        {
            var house = Make_();
            house.Do(() => house.Rooms.Build(Room("LIVING ROOM"), 18, -14, 1, true));
            var copy = RoomBlueprint.Copy(Catalog.Furniture, house.Now, 20, -12);
            Assert.Equal(string.Empty, copy.FindError());
            Assert.Equal((6, 7), (copy.Width, copy.Depth));
            Assert.Equal(9, copy.Pieces.Count);
            var original = Room("LIVING ROOM").Turned(1);
            Assert.True(HideoutStructureService.SamePlan(original.ToPlan(), copy.ToPlan()));
            foreach (var p in original.Pieces)
                Assert.Contains(copy.Pieces, c => c.TypeId == p.TypeId && c.X == p.X && c.Z == p.Z && c.Yaw == p.Yaw);

            house.Do(() => house.Rooms.Build(copy, 18, 0, 0, true));
            Assert.True(new HideoutPlanGrid(house.Now.Hideout.Plan).HasFloor(23, 6));
            Assert.Null(RoomBlueprint.Copy(Catalog.Furniture, house.Now, 26, 26));
        }

        [Fact]
        public void EveryRoomOfTheHouseCanBeCopiedAndTurned()
        {
            var house = Make_();
            var grid = new HideoutPlanGrid(HideoutPlan.Default);
            foreach (var cell in grid.Rooms().Select(r => r[0]))
            {
                var copy = RoomBlueprint.Copy(Catalog.Furniture, house.Now, cell[0], cell[1]);
                Assert.Equal(string.Empty, copy.FindError());
                Assert.True(HideoutStructureService.SamePlan(copy.ToPlan(), copy.Turned(3).Turned(1).ToPlan()));
                Assert.DoesNotContain(copy.Pieces, p => Catalog.Furniture.Find(p.TypeId).Personal);
                for (var q = 0; q < 4; q++)
                {
                    var turned = new HideoutPlanGrid(copy.Turned(q).ToPlan());
                    Assert.All(turned.Openings, o => Assert.Equal(string.Empty, turned.FindOpeningError(o)));
                }
            }
        }

        [Fact]
        public void BesideTheHouseTheWallAndItsDoorAreShared()
        {
            var house = Make_();
            // The window in the east wall of the wing stays where it is.
            var placement = house.Rooms.Preview(house.Now, Room("BUNK ROOM"), 17, -1, 0, true);
            Assert.Equal(string.Empty, placement.Problem);
            Assert.Equal(15, placement.Change.WallsAdded);
            Assert.NotNull(new HideoutPlanGrid(placement.Change.After).OpeningAt(true, 17, 0));
            Assert.Equal(25, placement.Change.FloorAdded);
        }

        [Fact]
        public void TooFarOutOrTooDearIsRefused()
        {
            // Windows are free. The floor, walls and door alone take 12 wood.
            var house = Make_(10);
            Assert.Equal("TOO FAR OUT", house.Rooms.Preview(house.Now, Room("BUNK ROOM"), 24, 0, 0, true).Problem);
            Assert.Equal("MISSING MATERIALS", house.Rooms.Preview(house.Now, Room("SLEEPING HALL"), 18, -8, 0, true).Problem);
            Assert.False(house.Rooms.Build(Room("SLEEPING HALL"), 18, -8, 0, true).Success);
            Assert.Equal(10, house.Count("wood"));
        }
    }
}
