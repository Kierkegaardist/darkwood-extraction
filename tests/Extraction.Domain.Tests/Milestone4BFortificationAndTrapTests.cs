using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class FortificationAndTrapTests
    {
        private const string Door = "med_hideout_04/Door1@96,608";
        private const string BrokenDoor = "med_hideout_04/DoorSmall1@-96,416";
        private const string StarterWindow = "med_hideout_04/Window_2x1@-544,416";
        private const string Window = "med_hideout_04/Window_2x1@416,608";
        private const string SouthWestWindow = "med_hideout_04/Window_2x1@-416,-96";

        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store;

        public FortificationAndTrapTests()
        {
            var profile = Make.NewCampaign(500);
            // Manual work must not need power.
            profile.Hideout.GeneratorOn = false;
            profile.Hideout.GeneratorFuelUnits = 0;
            _store = new MemoryStore(profile);
        }

        private HideoutState Hideout => _store.Current.Hideout;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private HideoutActionService Service => ServiceOn(_store);

        // ---- the layout ----

        [Fact]
        public void TheHideoutHasTwelveFixturesAndEightOfThemKeepIntrudersOut()
        {
            var specs = HideoutFortificationCatalog.GetSpecs("med_hideout_04", 1);
            Assert.Equal(12, specs.Select(s => s.FixtureId).Distinct().Count());
            Assert.Equal((12, 5, 7), (specs.Count, specs.Count(s => s.Kind == "door"), specs.Count(s => s.Kind == "window")));
            Assert.Equal(new[]
            {
                Door,
                "med_hideout_04/Window_2x1@-544,416", "med_hideout_04/Window_2x1@-288,608", "med_hideout_04/Window_2x1@416,608",
                "med_hideout_04/Window_2x1@608,224", "med_hideout_04/Window_2x1@416,-96", "med_hideout_04/Window_2x1@-32,-96", SouthWestWindow
            }, specs.Where(s => s.IsPerimeterDefense).Select(s => s.FixtureId));
            foreach (var (id, name) in new[] { ("med_hideout_04/DoorSmall1@-352,224", "West Inner Door"), ("med_hideout_04/DoorSmall1@224,224", "East Inner Door") })
            {
                var door = specs.Single(s => s.FixtureId == id);
                Assert.Equal((name, false), (door.DisplayName, door.IsPerimeterDefense));
            }
        }

        [Fact]
        public void TheSouthWestWindowCanBeBarricadedRepairedAndDismantled()
        {
            var spec = HideoutFortificationCatalog.FindSpec("med_hideout_04", 1, SouthWestWindow);
            Assert.Equal(("window", "South-West Window", 200, false), (spec.Kind, spec.DisplayName, spec.BaseBarricadeHealth, spec.InitiallyBarricaded));

            var home = Materials(1, 3);
            var quote = Service.QuoteBarricadeFixture(_store.Current, home, SouthWestWindow);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(new[] { ("wood", -1), ("nail", -3) }, quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
            Succeeded(Service.BarricadeFixture(home, SouthWestWindow), HideoutActionKind.BarricadeFixture);
            Assert.Equal((true, 200, 200), (Fixture(SouthWestWindow).Barricaded, Fixture(SouthWestWindow).BarricadeHealth, Fixture(SouthWestWindow).MaxBarricadeHealth));

            Fixture(SouthWestWindow).BarricadeHealth = 40;
            home = Materials(1, 1);
            quote = Service.QuoteRepairFixture(_store.Current, home, SouthWestWindow);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(new[] { ("wood", -1), ("nail", -1) }, quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
            Succeeded(Service.RepairFixture(home, SouthWestWindow), HideoutActionKind.RepairFixture, 3);
            Assert.Equal(200, Fixture(SouthWestWindow).BarricadeHealth);

            quote = Service.QuoteDismantleFortification(_store.Current, Home, SouthWestWindow);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal(new[] { ("nail", 2) }, quote.Outputs.Select(o => (o.TypeId, o.Amount)));
            Succeeded(Service.DismantleFortification(Home.Clone(), SouthWestWindow), HideoutActionKind.DismantleFortification, 4);
            Assert.Equal((false, 0, 2), (Fixture(SouthWestWindow).Barricaded, Count("wood"), Count("nail")));
        }

        // ---- barricades ----

        [Theory]
        [InlineData(Door, 0, 180)]
        [InlineData(Door, 1, 180)]
        [InlineData(Door, 2, 234)]
        [InlineData(Window, 0, 200)]
        [InlineData(Window, 2, 260)]
        [InlineData(Window, 3, 260)]
        public void ABarricadeCostsWoodAndNailsAndIsStrongerForEngineers(string fixture, int engineer, int health)
        {
            Hideout.PerkRanks["engineer"] = engineer;
            var home = Materials(2, 5);
            var before = Json(home);
            var quote = Service.QuoteBarricadeFixture(_store.Current, home, fixture);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((HideoutActionKind.BarricadeFixture, 1L), (quote.Action, quote.CampaignRevision));
            Assert.Equal(new[] { ("wood", -1), ("nail", -3) }, quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
            Assert.Empty(Hideout.Fortifications); // a quote changes nothing

            Succeeded(Service.BarricadeFixture(home, fixture), HideoutActionKind.BarricadeFixture);
            var record = Assert.Single(Hideout.Fortifications);
            Assert.Equal((fixture, true, true, health, health),
                (record.FixtureId, record.Barricaded, record.BarricadePlayerBuilt, record.BarricadeHealth, record.MaxBarricadeHealth));
            Assert.Equal(fixture == Door ? (60, 60) : (0, 0), (record.DoorHealth, record.MaxDoorHealth));
            Assert.Equal((1, 2), (Count("wood"), Count("nail")));
            Assert.Equal(before, Json(home)); // the caller's snapshot is untouched

            Refused(Service.BarricadeFixture(Materials(9, 50), fixture), "already", 2);
        }

        [Fact]
        public void MaterialsComeFromAllThreeInventories()
        {
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("wood", 1));
            Put(home, "stash", 1, Make.Item("nail", 1, ItemOrigin.FoundInRaid));
            Put(home, "hotbar", 0, Make.Item("nail", 1));
            Put(home, "backpack", 0, Make.Item("nail", 1));
            Succeeded(Service.BarricadeFixture(home, Window), HideoutActionKind.BarricadeFixture);
            Assert.Empty(InventoryOperations.EnumerateItems(Home));
        }

        [Fact]
        public void DestroyedDoorsStarterBarricadesAndUnknownFixturesCannotBeBarricaded()
        {
            var home = Materials(9, 50);
            Refused(Service.BarricadeFixture(home, BrokenDoor), "Rebuild the door first.");
            Refused(Service.BarricadeFixture(home, StarterWindow), "already");
            foreach (var id in new[] { null, "", "nowhere", Door.ToUpperInvariant() })
                Refused(Service.BarricadeFixture(home, id));
            Refused(Service.BarricadeFixture(null, Door));
            Hideout.LayoutVersion = 99;
            Refused(Service.BarricadeFixture(home, Door));
        }

        [Fact]
        public void OtherRecordsSurviveAndTheFixturesOwnRecordIsReplaced()
        {
            Record(new HideoutFortificationRecord { FixtureId = "old/fixture", Kind = "door" });
            Record(new HideoutFortificationRecord { FixtureId = Door, Kind = "door", DoorHealth = 20, MaxDoorHealth = 60 });
            Succeeded(Service.BarricadeFixture(Materials(1, 3), Door), HideoutActionKind.BarricadeFixture);
            Assert.Equal(new[] { "old/fixture", Door }, Hideout.Fortifications.Select(f => f.FixtureId));
            Assert.Equal(20, Fixture(Door).DoorHealth); // a barricade does not mend the door behind it
        }

        // ---- what every paid action has in common ----

        public static IEnumerable<object[]> PaidActions => new[]
        {
            new object[] { HideoutActionKind.BarricadeFixture, 1, 3 },
            new object[] { HideoutActionKind.RebuildDoor, 2, 4 },
            new object[] { HideoutActionKind.RepairFixture, 1, 1 }
        };

        [Theory]
        [MemberData(nameof(PaidActions))]
        public void EveryUnitOfThePriceIsNeededAndIssuedGearDoesNotCount(HideoutActionKind kind, int wood, int nails)
        {
            Record(new HideoutFortificationRecord { FixtureId = Window, Kind = "window", Barricaded = true, BarricadeHealth = 1, MaxBarricadeHealth = 200 });
            foreach (var (w, n, missing) in new[] { (wood - 1, nails, "Wood"), (wood, nails - 1, "Nails") })
            {
                var home = Materials(w, n);
                Put(home, "stash", 10, Make.Item("wood", 10, ItemOrigin.IssuedRecovery));
                Put(home, "stash", 11, Make.Item("nail", 50, ItemOrigin.IssuedRecovery));
                var state = Json(_store.Current);
                Refused(Pay(home), missing);
                Assert.Equal(state, Json(_store.Current));
            }

            var enough = Materials(wood, nails);
            Put(enough, "backpack", 0, Make.Item("wood", 10, ItemOrigin.IssuedRecovery));
            Put(enough, "backpack", 1, Make.Item("nail", 50, ItemOrigin.IssuedRecovery));
            Succeeded(Pay(enough), kind);
            Assert.Equal(new[] { ("wood", 10), ("nail", 50) }, InventoryOperations.EnumerateItems(Home).Select(i => (i.TypeId, i.Amount)));
            Assert.All(InventoryOperations.EnumerateItems(Home), i => Assert.Equal(ItemOrigin.IssuedRecovery, i.Origin));

            HideoutActionResult Pay(HomeInventorySnapshot home) => kind == HideoutActionKind.BarricadeFixture ? Service.BarricadeFixture(home, Door)
                : kind == HideoutActionKind.RebuildDoor ? Service.RebuildDoor(home, BrokenDoor)
                : Service.RepairFixture(home, Window);
        }

        // ---- doors ----

        [Fact]
        public void ARebuiltDoorIsWholeAndHasNoBarricade()
        {
            Record(new HideoutFortificationRecord
            {
                FixtureId = Door, Kind = "door", DoorDestroyed = true, Barricaded = true, BarricadeHealth = 40, MaxBarricadeHealth = 180, BarricadePlayerBuilt = true
            });
            var revision = 1L;
            foreach (var id in new[] { Door, BrokenDoor })
            {
                var home = Materials(2, 4);
                var quote = Service.QuoteRebuildDoor(_store.Current, home, id);
                Assert.True(quote.Allowed, quote.RefusalReason);
                Assert.Equal(new[] { ("wood", -2), ("nail", -4) }, quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
                Succeeded(Service.RebuildDoor(home, id), HideoutActionKind.RebuildDoor, ++revision);
                var door = Fixture(id);
                Assert.Equal((false, 60, 60), (door.DoorDestroyed, door.DoorHealth, door.MaxDoorHealth));
                Assert.Equal((false, 0, false), (door.Barricaded, door.BarricadeHealth, door.BarricadePlayerBuilt));
                Refused(Service.DismantleFortification(Home.Clone(), id), "no barricade", revision); // nothing to salvage
            }
            Succeeded(Service.BarricadeFixture(Materials(1, 3), BrokenDoor), HideoutActionKind.BarricadeFixture, 4);
        }

        [Fact]
        public void OnlyDestroyedDoorsCanBeRebuilt()
        {
            var home = Materials(9, 50);
            Refused(Service.RebuildDoor(home, Door), "standing");
            Refused(Service.RebuildDoor(home, Window), "Only doors");
            Refused(Service.RebuildDoor(home, "nowhere"));
        }

        // ---- repairs ----

        [Fact]
        public void ARepairMendsTheDoorAndItsBarricadeForOnePrice()
        {
            Record(new HideoutFortificationRecord
            {
                FixtureId = Door, Kind = "door", DoorHealth = 5, MaxDoorHealth = 60, Barricaded = true, BarricadeHealth = 10, MaxBarricadeHealth = 180, BarricadePlayerBuilt = true
            });
            var home = Materials(1, 1);
            Assert.Equal(new[] { ("wood", -1), ("nail", -1) },
                Service.QuoteRepairFixture(_store.Current, home, Door).MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
            Succeeded(Service.RepairFixture(home, Door), HideoutActionKind.RepairFixture);
            var door = Fixture(Door);
            Assert.Equal((60, 180, 180, true), (door.DoorHealth, door.BarricadeHealth, door.MaxBarricadeHealth, door.BarricadePlayerBuilt));
            Refused(Service.RepairFixture(Materials(9, 50), Door), "does not need", 2);
        }

        [Fact]
        public void ADamagedDoorWithoutABarricadeStaysWithoutOne()
        {
            Record(new HideoutFortificationRecord { FixtureId = Door, Kind = "door", DoorHealth = 59, MaxDoorHealth = 60, MaxBarricadeHealth = 180 });
            Succeeded(Service.RepairFixture(Materials(1, 1), Door), HideoutActionKind.RepairFixture);
            Assert.Equal((60, false, 0), (Fixture(Door).DoorHealth, Fixture(Door).Barricaded, Fixture(Door).BarricadeHealth));
        }

        [Fact]
        public void ARepairRaisesAnOldBarricadeToTheEngineersStrength()
        {
            Succeeded(Service.BarricadeFixture(Materials(1, 3), Window), HideoutActionKind.BarricadeFixture);
            Refused(Service.RepairFixture(Materials(1, 1), Window), "does not need", 2);
            Hideout.PerkRanks["engineer"] = 2;
            Succeeded(Service.RepairFixture(Materials(1, 1), Window), HideoutActionKind.RepairFixture, 3);
            Assert.Equal((260, 260), (Fixture(Window).BarricadeHealth, Fixture(Window).MaxBarricadeHealth));
        }

        [Fact]
        public void RepairingTheStarterBarricadeDoesNotMakeItSalvageable()
        {
            Record(new HideoutFortificationRecord { FixtureId = StarterWindow, Kind = "window", Barricaded = true, BarricadeHealth = 50, MaxBarricadeHealth = 200 });
            Succeeded(Service.RepairFixture(Materials(1, 1), StarterWindow), HideoutActionKind.RepairFixture);
            Assert.Equal((200, false), (Fixture(StarterWindow).BarricadeHealth, Fixture(StarterWindow).BarricadePlayerBuilt));
            Refused(Service.DismantleFortification(Home.Clone(), StarterWindow), "Original barricade cannot be salvaged.", 2);
        }

        [Fact]
        public void UndamagedDestroyedAndUnknownFixturesAreNotRepaired()
        {
            var home = Materials(9, 50);
            foreach (var id in new[] { Door, Window, StarterWindow })
                Refused(Service.RepairFixture(home, id), "does not need");
            Refused(Service.RepairFixture(home, BrokenDoor), "Rebuild the door first.");
            Refused(Service.RepairFixture(home, "nowhere"));
        }

        // ---- dismantling ----

        [Theory]
        [InlineData(Door, 180, 180, 0, 2)]
        [InlineData(Door, 171, 180, 0, 2)] // 95 %: one nail cheaper to rebuild than to repair, which creates nothing
        [InlineData(Door, 160, 180, 0, 2)]
        [InlineData(Door, 90, 180, 0, 1)]
        [InlineData(Door, 234, 234, 0, 2)]
        [InlineData(Door, 1, 180, 0, 0)]
        [InlineData(Window, 200, 200, 0, 2)]
        [InlineData(Window, 190, 200, 0, 2)]
        [InlineData(Window, 100, 200, 0, 1)]
        [InlineData(Window, 260, 260, 0, 2)]
        [InlineData(Window, 20, 200, 0, 0)]
        public void TheRefundScalesWithTheHealthLeft(string fixture, int health, int max, int wood, int nails)
        {
            var kind = fixture == Door ? "door" : "window";
            HideoutFortificationCatalog.GetDismantleRefund(kind, health, max, out var w, out var n);
            Assert.Equal((wood, nails), (w, n));
            var factor = kind == "door" ? 0.8 : 0.75;
            Assert.Equal(((int)Math.Floor(HideoutFortificationCatalog.BarricadeWoodCost * factor * health / max), (int)Math.Floor(HideoutFortificationCatalog.BarricadeNailCost * factor * health / max)), (w, n));

            Record(new HideoutFortificationRecord
            {
                FixtureId = fixture, Kind = kind, DoorHealth = fixture == Door ? 30 : 0, MaxDoorHealth = fixture == Door ? 60 : 0,
                Barricaded = true, BarricadeHealth = health, MaxBarricadeHealth = max, BarricadePlayerBuilt = true
            });
            var quote = Service.QuoteDismantleFortification(_store.Current, Home, fixture);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((wood, nails), (quote.Outputs.Where(o => o.TypeId == "wood").Sum(o => o.Amount), quote.Outputs.Where(o => o.TypeId == "nail").Sum(o => o.Amount)));

            Succeeded(Service.DismantleFortification(Home.Clone(), fixture), HideoutActionKind.DismantleFortification);
            Assert.Equal((wood, nails), (Count("wood"), Count("nail")));
            Assert.All(InventoryOperations.EnumerateItems(Home), i => Assert.Equal(ItemOrigin.Standard, i.Origin));
            var record = Fixture(fixture);
            Assert.Equal((false, 0, false, fixture == Door ? 30 : 0), (record.Barricaded, record.BarricadeHealth, record.BarricadePlayerBuilt, record.DoorHealth));
        }

        [Fact]
        public void BuildingAndDismantlingLosesMaterialsAndCreditValue()
        {
            var home = Materials(1, 3);
            var value = EconomyCalculator.ComputeLiquidatableValue(home, _catalog);
            Succeeded(Service.BarricadeFixture(home, Window), HideoutActionKind.BarricadeFixture);
            Succeeded(Service.DismantleFortification(Home.Clone(), Window), HideoutActionKind.DismantleFortification, 3);
            Assert.Equal((0, 2, 500), (Count("wood"), Count("nail"), _store.Current.Credits));
            Assert.True(EconomyCalculator.ComputeLiquidatableValue(Home, _catalog) < value);
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void OnlyThePlayersOwnBarricadesAreSalvaged()
        {
            Refused(Service.DismantleFortification(Home.Clone(), StarterWindow), "Original barricade cannot be salvaged.");
            Refused(Service.DismantleFortification(Home.Clone(), Window), "no barricade");
            Refused(Service.DismantleFortification(Home.Clone(), "nowhere"));
        }

        [Fact]
        public void ARefundThatDoesNotFitIsRefusedBeforeAnythingChanges()
        {
            Record(new HideoutFortificationRecord { FixtureId = Window, Kind = "window", Barricaded = true, BarricadeHealth = 200, MaxBarricadeHealth = 200, BarricadePlayerBuilt = true });
            var home = FullHome();
            Put(home, "backpack", 0, Make.Item("wood", 8));
            Put(home, "stash", 0, Make.Item("nail", 49)); // room for only 1 of 2 nails
            Put(home, "stash", 1, Make.Item("nail", 1, ItemOrigin.IssuedRecovery));
            var state = Json(_store.Current);
            var before = Json(home);
            Assert.False(Service.QuoteDismantleFortification(_store.Current, home, Window).Allowed);
            Refused(Service.DismantleFortification(home, Window), "no room for Nails");
            Assert.Equal((state, before), (Json(_store.Current), Json(home)));

            home.Stash.Slots.Single(s => s.Index == 0).Item.Amount = 48;
            Succeeded(Service.DismantleFortification(home, Window), HideoutActionKind.DismantleFortification);
            Assert.Equal((8, 50, 1), (Home.PlayerInventory.Slots[0].Item.Amount, Home.Stash.Slots[0].Item.Amount, Home.Stash.Slots[1].Item.Amount));
        }

        // ---- placing traps ----

        [Theory]
        [InlineData("beartrap", "backpack")]
        [InlineData("chainTrap", "hotbar")]
        [InlineData("brokenGlass", "stash")]
        public void ATrapLeavesTheInventoryAndIsRecordedLast(string typeId, string kind)
        {
            Trap("beartrap");
            var home = Home.Clone();
            var item = Put(home, kind, 2, Make.Item(typeId));
            var before = Json(home);
            var request = Request(kind, 2, item);
            var asked = Json(request);
            var quote = Service.QuotePlaceTrap(_store.Current, home, request);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((typeId, -1), (quote.MaterialDeltas.Single().TypeId, quote.MaterialDeltas.Single().Amount));

            Succeeded(Service.PlaceTrap(home, request), HideoutActionKind.PlaceTrap);
            Assert.Equal(2, Hideout.PlacedTraps.Count);
            var trap = Hideout.PlacedTraps.Last();
            Assert.Equal((typeId, 1.5f, 2f, -3f, 90f), (trap.TypeId, trap.WorldX, trap.WorldY, trap.WorldZ, trap.RotationY));
            Assert.Equal((true, false, true), (trap.Armed, trap.Triggered, trap.PlayerBuilt));
            Assert.Empty(InventoryOperations.EnumerateItems(Home));
            Assert.Equal((before, asked), (Json(home), Json(request)));
        }

        [Fact]
        public void EachTrapIsAppendedWithItsOwnIdUpToTwelve()
        {
            var home = Home.Clone();
            Put(home, "stash", 0, Make.Item("beartrap", 13)); // a stack, to see that single units are taken
            _store.Current.HomeInventory = home;
            for (var i = 1; i <= HideoutFortificationCatalog.MaxPlacedTraps; i++)
            {
                var earlier = Hideout.PlacedTraps.Select(t => t.TrapId).ToList();
                var request = Request("stash", 0, Home.Stash.Slots.Single().Item);
                request.WorldX = i;
                Succeeded(Service.PlaceTrap(Home.Clone(), request), HideoutActionKind.PlaceTrap, i + 1);
                Assert.Equal(earlier, Hideout.PlacedTraps.Take(i - 1).Select(t => t.TrapId));
                Assert.Equal(i, Hideout.PlacedTraps.Last().WorldX);
                Assert.Equal(13 - i, Home.Stash.Slots.Single().Item.Amount);
            }
            Assert.Equal(12, Hideout.PlacedTraps.Select(t => t.TrapId).Where(id => id.Length > 0).Distinct().Count());
            Refused(Service.PlaceTrap(Home.Clone(), Request("stash", 0, Home.Stash.Slots.Single().Item)), "12", 13);
            Assert.Equal((12, 1), (Hideout.PlacedTraps.Count, Count("beartrap")));
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        public void TrapsNeedAFinitePosition(float bad)
        {
            var home = Home.Clone();
            var item = Put(home, "stash", 0, Make.Item("beartrap"));
            foreach (var spoil in new Action<TrapPlacementRequest>[] { r => r.WorldX = bad, r => r.WorldY = bad, r => r.WorldZ = bad, r => r.RotationY = bad })
            {
                var request = Request("stash", 0, item);
                spoil(request);
                Refused(Service.PlaceTrap(home, request));
            }
        }

        [Fact]
        public void OnlyOwnTrapsFromTheHomeInventoryCanBePlaced()
        {
            var pouched = Make.Item("beartrap");
            _store.Current.SecurePouch = Make.Pouch(pouched);
            var home = Home.Clone();
            var trap = Put(home, "stash", 0, Make.Item("beartrap"));
            var rag = Put(home, "stash", 1, Make.Item("rag"));
            var issued = Put(home, "stash", 2, Make.Item("beartrap", origin: ItemOrigin.IssuedRecovery));
            var blueprint = Make.Item("beartrap");
            blueprint.IsRecipe = true;
            Put(home, "stash", 3, blueprint);

            Refused(Service.PlaceTrap(home, null));
            Refused(Service.PlaceTrap(home, new TrapPlacementRequest()));
            Refused(Service.PlaceTrap(null, Request("stash", 0, trap)));
            foreach (var kind in new[] { "pouch", "securePouch", "", null, "chest" })
            {
                Refused(Service.PlaceTrap(home, Request(kind, 0, pouched)), "backpack, hotbar or stash");
                Refused(Service.PlaceTrap(home, Request(kind, 0, trap)), "backpack, hotbar or stash");
            }
            Refused(Service.PlaceTrap(home, Request("stash", 0, pouched)), "no longer there");
            Refused(Service.PlaceTrap(home, Request("backpack", 0, trap)), "no longer there");
            Refused(Service.PlaceTrap(home, Request("stash", 5, trap)), "no longer there");
            var wrongType = Request("stash", 0, trap);
            wrongType.Source.TypeId = "chainTrap";
            Refused(Service.PlaceTrap(home, wrongType), "no longer there");
            Refused(Service.PlaceTrap(home, Request("stash", 1, rag)), "not a trap");
            Refused(Service.PlaceTrap(home, Request("stash", 3, blueprint)), "not a trap");
            Refused(Service.PlaceTrap(home, Request("stash", 2, issued)), "Issued");
            Assert.Empty(Hideout.PlacedTraps);
            Assert.Single(InventoryOperations.EnumerateItems(_store.Current.SecurePouch));
        }

        // ---- disarming traps ----

        [Theory]
        [InlineData("brokenGlass", true, false, "brokenGlass", 1)]
        [InlineData("brokenGlass", false, true, "", 0)]
        [InlineData("beartrap", true, false, "junk", 2)]
        [InlineData("beartrap", false, true, "junk", 1)]
        [InlineData("beartrap", true, true, "junk", 1)]
        [InlineData("chainTrap", true, false, "junk", 2)]
        [InlineData("chainTrap", false, true, "", 0)]
        public void SalvageDependsOnTheTrapAndWhetherItWentOff(string typeId, bool armed, bool triggered, string salvage, int amount)
        {
            var first = Trap("beartrap");
            var trap = Trap(typeId, armed, triggered);
            var last = Trap("chainTrap");
            var home = Home.Clone();
            var quote = Service.QuoteDisarmTrap(_store.Current, home, trap.TrapId);
            Assert.True(quote.Allowed, quote.RefusalReason);
            var expected = amount > 0 ? new[] { (salvage, amount) } : new (string, int)[0];
            Assert.Equal(expected, quote.Outputs.Select(o => (o.TypeId, o.Amount)));

            Succeeded(Service.DisarmTrap(home, trap.TrapId), HideoutActionKind.DisarmTrap);
            Assert.Equal(new[] { first.TrapId, last.TrapId }, Hideout.PlacedTraps.Select(t => t.TrapId));
            Assert.Equal(expected, InventoryOperations.EnumerateItems(Home).Select(i => (i.TypeId, i.Amount)));
            Assert.All(InventoryOperations.EnumerateItems(Home), i => Assert.Equal(ItemOrigin.Standard, i.Origin));
            Assert.Empty(InventoryOperations.EnumerateItems(home));
            Refused(Service.DisarmTrap(Home.Clone(), trap.TrapId), "no longer there", 2);
        }

        [Fact]
        public void ATrapStaysWhenItsSalvageDoesNotFit()
        {
            var trap = Trap("beartrap");
            var spent = Trap("chainTrap", false, true);
            var home = FullHome();
            Put(home, "stash", 0, Make.Item("junk", 4)); // room for one of two
            Put(home, "stash", 1, Make.Item("junk", 1, ItemOrigin.IssuedRecovery));
            var state = Json(_store.Current);
            Assert.False(Service.QuoteDisarmTrap(_store.Current, home, trap.TrapId).Allowed);
            Refused(Service.DisarmTrap(home, trap.TrapId), "no room");
            Assert.Equal(state, Json(_store.Current));

            Succeeded(Service.DisarmTrap(home, spent.TrapId), HideoutActionKind.DisarmTrap); // leaves nothing to carry
            home.Stash.Slots.Single(s => s.Index == 0).Item.Amount = 3;
            Succeeded(Service.DisarmTrap(home, trap.TrapId), HideoutActionKind.DisarmTrap, 3);
            Assert.Equal((5, 1), (Home.Stash.Slots[0].Item.Amount, Home.Stash.Slots[1].Item.Amount));
        }

        [Fact]
        public void UnknownTrapsCannotBeDisarmed()
        {
            Trap("beartrap").TrapId = string.Empty;
            foreach (var id in new[] { null, "", "nothing" })
                Refused(Service.DisarmTrap(Home.Clone(), id), "no longer there");
            Refused(Service.DisarmTrap(null, "nothing"));
        }

        // ---- transactions ----

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EverythingIsLockedDuringARaidOrSiege(bool raid)
        {
            var home = ReadyForEverything(out var request, out var trapId);
            Assert.All(Quotes(home, request, trapId), q => Assert.True(q.Allowed, q.Action + ": " + q.RefusalReason));
            if (raid)
                _store.Current.ActiveRun = new ActiveRunLedger();
            else
                _store.Current.ActiveSiege = new ActiveSiegeLedger();

            var state = Json(_store.Current);
            Assert.All(Quotes(home, request, trapId), q => Assert.Contains("raid or siege", q.RefusalReason));
            foreach (var run in Actions(home, request, trapId))
                Refused(run(Service), "raid or siege");
            Assert.Equal(state, Json(_store.Current));
        }

        [Fact]
        public void AChangeMadeMeanwhileIsReportedAndNothingIsSaved()
        {
            var home = ReadyForEverything(out var request, out var trapId);
            var hideout = Json(Hideout);
            var inventory = Json(Home);
            foreach (var run in Actions(home, request, trapId))
            {
                var result = run(ServiceOn(RacingStore.Around(_store)));
                Assert.False(result.Success);
                Assert.Contains("changed in the meantime", result.Feedback);
                Assert.Equal((hideout, inventory), (Json(Hideout), Json(Home)));
            }
        }

        [Fact]
        public void WithoutACampaignEverythingIsRefused()
        {
            var home = ReadyForEverything(out var request, out var trapId);
            var service = ServiceOn(new MemoryStore(null));
            foreach (var run in Actions(home, request, trapId))
                Assert.False(run(service).Success);
        }

        // ---- helpers ----

        private HideoutActionService ServiceOn(ICampaignStore store)
        {
            return new HideoutActionService(store, _catalog, new GeneratorFuelService(), new OvenPerkService());
        }

        private HomeInventorySnapshot ReadyForEverything(out TrapPlacementRequest request, out string trapId)
        {
            Record(new HideoutFortificationRecord { FixtureId = Window, Kind = "window", Barricaded = true, BarricadeHealth = 150, MaxBarricadeHealth = 200, BarricadePlayerBuilt = true });
            trapId = Trap("beartrap").TrapId;
            var home = Materials(10, 50);
            request = Request("backpack", 0, Put(home, "backpack", 0, Make.Item("chainTrap")));
            return home;
        }

        private IEnumerable<HideoutActionQuote> Quotes(HomeInventorySnapshot home, TrapPlacementRequest request, string trapId)
        {
            var profile = _store.Current;
            return new[]
            {
                Service.QuoteBarricadeFixture(profile, home, Door), Service.QuoteRebuildDoor(profile, home, BrokenDoor),
                Service.QuoteRepairFixture(profile, home, Window), Service.QuoteDismantleFortification(profile, home, Window),
                Service.QuotePlaceTrap(profile, home, request), Service.QuoteDisarmTrap(profile, home, trapId)
            };
        }

        private static IEnumerable<Func<HideoutActionService, HideoutActionResult>> Actions(HomeInventorySnapshot home, TrapPlacementRequest request, string trapId)
        {
            return new Func<HideoutActionService, HideoutActionResult>[]
            {
                s => s.BarricadeFixture(home, Door), s => s.RebuildDoor(home, BrokenDoor), s => s.RepairFixture(home, Window),
                s => s.DismantleFortification(home, Window), s => s.PlaceTrap(home, request), s => s.DisarmTrap(home, trapId)
            };
        }

        private void Succeeded(HideoutActionResult result, HideoutActionKind kind, long revision = 2)
        {
            Assert.True(result.Success, result.Feedback);
            Assert.Equal((kind, revision, revision), (result.Action, result.CommittedRevision, _store.Current.CampaignRevision));
            Assert.True(result.RequiresInventoryRefresh);
            Assert.Equal((0, 0, 0), (result.FuelDelta, result.CreditsDelta, result.NewFuelUnits));
        }

        /// <summary>A refusal says why and saves nothing.</summary>
        private void Refused(HideoutActionResult result, string reason = "", long revision = 1)
        {
            Assert.False(result.Success);
            Assert.NotEmpty(result.Feedback);
            Assert.Contains(reason, result.Feedback);
            Assert.Equal(revision, _store.Current.CampaignRevision);
        }

        /// <summary>The current home with this much wood and nails in the stash and nothing else.</summary>
        private static HomeInventorySnapshot Materials(int wood, int nails)
        {
            var home = Make.NewCampaign(0).HomeInventory;
            if (wood > 0)
                Put(home, "stash", 0, Make.Item("wood", wood));
            if (nails > 0)
                Put(home, "stash", 1, Make.Item("nail", nails));
            return home;
        }

        /// <summary>Every slot holds a knife.</summary>
        private static HomeInventorySnapshot FullHome()
        {
            var home = Make.NewCampaign(0).HomeInventory;
            foreach (var inventory in new[] { home.Stash, home.PlayerInventory, home.Hotbar })
            {
                for (var i = 0; i < inventory.Capacity; i++)
                    InventoryOperations.SetSlot(inventory, i, Make.Item("knife"));
            }
            return home;
        }

        private void Record(HideoutFortificationRecord record) => Hideout.Fortifications.Add(record);

        private HideoutFortificationRecord Fixture(string id) => Hideout.Fortifications.Single(f => f.FixtureId == id);

        private HideoutTrapRecord Trap(string typeId, bool armed = true, bool triggered = false)
        {
            var trap = new HideoutTrapRecord { TypeId = typeId, Armed = armed, Triggered = triggered };
            Hideout.PlacedTraps.Add(trap);
            return trap;
        }

        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        private static SerializedItem Put(HomeInventorySnapshot home, string kind, int slot, SerializedItem item)
        {
            InventoryOperations.SetSlot(kind == "stash" ? home.Stash : kind == "hotbar" ? home.Hotbar : home.PlayerInventory, slot, item);
            return item;
        }

        private static TrapPlacementRequest Request(string kind, int slot, SerializedItem item)
        {
            return new TrapPlacementRequest
            {
                Source = new NativeItemReference { ContainerKind = kind, SlotIndex = slot, InstanceId = item.InstanceId, TypeId = item.TypeId },
                WorldX = 1.5f, WorldY = 2f, WorldZ = -3f, RotationY = 90f
            };
        }

        private static string Json(object value) => JsonConvert.SerializeObject(value);
    }
}
