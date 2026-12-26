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
    public class TableSawTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store;

        public TableSawTests()
        {
            var profile = Make.NewCampaign(500);
            profile.Hideout.GeneratorOn = true;
            profile.Hideout.GeneratorFuelUnits = 50;
            _store = new MemoryStore(profile);
        }

        private HideoutState Hideout => _store.Current.Hideout;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private HideoutActionService Service => ServiceOn(_store);

        [Fact]
        public void TheSharedContractIsFrozen()
        {
            Assert.Equal((19, 15), ((int)HideoutActionKind.SawLogs, (int)InteractionKind.HideoutSaw));
            Assert.Equal((4, 4), (GeneratorFuelService.BaseSawLogFuelCost, HideoutActionService.SawBoardsPerLog));
        }

        // ---- batches ----

        [Fact]
        public void LogsComeFromTheBackpackThenTheHotbarThenTheStash()
        {
            var home = NewHome();
            Put(home.PlayerInventory, 0, "woodLog");
            Put(home.Hotbar, 0, "woodLog");
            Put(home.Stash, 0, "woodLog", 2);

            foreach (var left in new[] { (0, 1, 2), (0, 0, 2), (0, 0, 1), (0, 0, 0) })
            {
                var result = Service.SawLogs(home, 1);
                Assert.True(result.Success, result.Feedback);
                Assert.Equal("Sawed 1 log into 4 boards (-4 fuel).", result.Feedback);
                Assert.Equal((HideoutActionKind.SawLogs, -4, true, true),
                    (result.Action, result.FuelDelta, result.RequiresInventoryRefresh, result.RequiresHideoutProjectionRefresh));
                home = Home;
                Assert.Equal(left, (Count(home.PlayerInventory, "woodLog"), Count(home.Hotbar, "woodLog"), Count(home.Stash, "woodLog")));
            }
            Assert.Equal((16, 34, 5L), (Count(home.Stash, "wood"), Hideout.GeneratorFuelUnits, _store.Current.CampaignRevision));
            Assert.Empty(home.PlayerInventory.Slots);
            Assert.Empty(home.Hotbar.Slots);
            Assert.All(InventoryOperations.EnumerateItems(home), i => Assert.Equal((ItemOrigin.Standard, -1f), (i.Origin, i.Durability)));
        }

        [Fact]
        public void BoardsFillTheStashBeforeTheBackpackAndNeverTheHotbar()
        {
            var home = NewHome();
            Fill(home.Stash);
            Put(home.Stash, 0, "wood", 7);
            Put(home.PlayerInventory, 0, "woodLog");

            Assert.True(Service.SawLogs(home, 1).Success);
            Assert.Equal((10, 1, 0), (Count(Home.Stash, "wood"), Count(Home.PlayerInventory, "wood"), Count(Home.Hotbar, "wood")));
            Assert.Empty(_store.Current.OverflowItems);
            var ids = InventoryOperations.EnumerateItems(Home).Select(i => i.InstanceId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        [Fact]
        public void SeveralLogsAreOneWriteAndTheQuoteMatches()
        {
            var home = NewHome();
            Put(home.PlayerInventory, 3, "woodLog", 2);
            Put(home.Stash, 5, "woodLog");
            var before = JsonConvert.SerializeObject(home);

            var quote = Service.QuoteSawLogs(_store.Current, home, 2);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((1L, HideoutActionKind.SawLogs, 8, 8, string.Empty),
                (quote.CampaignRevision, quote.Action, quote.BaseFuelCost, quote.ResolvedFuelCost, quote.RefusalReason));
            Assert.Equal(new[] { ("woodLog", 2) }, quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount)));
            Assert.Equal(new[] { ("wood", 8) }, quote.Outputs.Select(o => (o.TypeId, o.Amount)));

            var result = Service.SawLogs(home, 2);
            Assert.Equal((true, "Sawed 2 logs into 8 boards (-8 fuel).", 2L, 42),
                (result.Success, result.Feedback, result.CommittedRevision, result.NewFuelUnits));
            Assert.Equal((1, 8), (Count(Home.Stash, "woodLog"), Count(Home.Stash, "wood")));
            Assert.Equal(before, JsonConvert.SerializeObject(home)); // the caller's snapshot is only read
        }

        // ---- saw all ----

        [Theory]
        [InlineData(0, 50, 5)] // every log
        [InlineData(-1, 50, 5)]
        [InlineData(0, 15, 3)] // fuel for three
        [InlineData(0, 4, 1)]
        public void SawAllStopsAtTheLogsOrTheFuel(int logCount, int fuel, int sawn)
        {
            Hideout.GeneratorFuelUnits = fuel;
            var home = WithLogs(5);
            Assert.Equal(sawn * 4, Service.QuoteSawLogs(_store.Current, home, logCount).ResolvedFuelCost);
            Assert.True(Service.SawLogs(home, logCount).Success);
            Assert.Equal((5 - sawn, sawn * 4, fuel - sawn * 4), (Count("woodLog"), Count("wood"), Hideout.GeneratorFuelUnits));
        }

        [Fact]
        public void SawAllStopsWhenTheBoardsNoLongerFit()
        {
            var home = NewHome();
            Fill(home.Stash);
            Fill(home.PlayerInventory);
            for (var i = 0; i < 3; i++)
                Put(home.Hotbar, i, "woodLog", 2);
            home.Stash.Slots.RemoveAll(s => s.Index == 0); // room for 10 boards

            Assert.Equal(8, Service.QuoteSawLogs(_store.Current, home, 0).Outputs.Single().Amount);
            Assert.False(Service.QuoteSawLogs(_store.Current, home, 3).Allowed);
            Assert.True(Service.SawLogs(home, 0).Success);
            Assert.Equal((4, 8), (Count("woodLog"), Count("wood")));
        }

        [Fact]
        public void SawAllFindsABatchThatFitsOnlyBecauseItUsesUpAWholeStack()
        {
            var home = FullHome();
            Put(home.Stash, 0, "woodLog", 2);

            var single = Service.QuoteSawLogs(_store.Current, home, 1); // one log stays behind and keeps the slot
            Assert.Equal((false, "Not enough stash or backpack space for 4 boards."), (single.Allowed, single.RefusalReason));
            Assert.True(Service.SawLogs(home, 0).Success);
            Assert.Equal((0, 8), (Count("woodLog"), Count("wood")));
        }

        // ---- fuel ----

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(5)]
        public void AnEngineerPaysThreeFuelForEveryLog(int logs)
        {
            Hideout.PerkRanks["engineer"] = 1;
            var quote = Service.QuoteSawLogs(_store.Current, WithLogs(5), logs);
            Assert.Equal((4 * logs, 3 * logs), (quote.BaseFuelCost, quote.ResolvedFuelCost));
            var result = Service.SawLogs(WithLogs(5), logs);
            Assert.Equal((-3 * logs, 50 - 3 * logs), (result.FuelDelta, Hideout.GeneratorFuelUnits));
            Assert.Contains($"(-{3 * logs} fuel)", result.Feedback);
        }

        [Fact]
        public void AnEmptyTankSwitchesTheGeneratorOff()
        {
            Hideout.GeneratorFuelUnits = 8;
            var result = Service.SawLogs(WithLogs(3), 0);
            Assert.Equal((true, 0, false), (result.Success, result.NewFuelUnits, result.GeneratorOn));
            Assert.Equal((0, false), (Hideout.GeneratorFuelUnits, Hideout.GeneratorOn));
        }

        // ---- refusals ----

        [Theory]
        [InlineData(1)]
        [InlineData(0)]
        public void SawingNeedsPower(int logCount)
        {
            Hideout.GeneratorOn = false;
            Refused(WithLogs(2), logCount, "The generator is off.");
            Hideout.GeneratorOn = true;
            Hideout.GeneratorFuelUnits = 3;
            Refused(WithLogs(2), logCount, "Not enough generator fuel: 4 needed, 3 available.");
        }

        [Fact]
        public void AnExactBatchIsNeverCutShort()
        {
            Hideout.GeneratorFuelUnits = 7;
            Refused(WithLogs(2), 2, "Not enough generator fuel: 8 needed, 7 available.");
            Refused(WithLogs(2), 3, "Not enough Wood Log of your own.");
            Refused(WithLogs(2), int.MaxValue, "Not enough Wood Log of your own.");
        }

        [Theory]
        [InlineData(1)]
        [InlineData(0)]
        public void OnlyOwnLogsAtHandCount(int logCount)
        {
            Refused(NewHome(), logCount, "No wood logs available.");

            _store.Current.SecurePouch = Make.Pouch(Make.Item("woodLog"));
            _store.Current.OverflowItems.Add(Make.Item("woodLog"));
            var home = NewHome();
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("woodLog", 2, ItemOrigin.IssuedRecovery));
            Refused(home, logCount, "No wood logs available.");
        }

        [Fact]
        public void IssuedLogsAreSkipped()
        {
            var home = NewHome();
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("woodLog", 2, ItemOrigin.IssuedRecovery));
            Put(home.Stash, 0, "woodLog");
            Assert.True(Service.SawLogs(home, 0).Success);
            Assert.Equal((2, 0, 4), (Count(Home.PlayerInventory, "woodLog"), Count(Home.Stash, "woodLog"), Count("wood")));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(0)]
        public void BoardsNeedRoomInTheStashOrBackpack(int logCount)
        {
            var home = FullHome();
            Put(home.Hotbar, 0, "woodLog"); // the freed hotbar slot is no place for boards
            Refused(home, logCount, "Not enough stash or backpack space for 4 boards.");
        }

        [Fact]
        public void NothingIsSawnWithoutACampaignOrInventoryOrDuringARaidOrSiege()
        {
            Assert.False(Service.QuoteSawLogs(null, WithLogs(1), 1).Allowed);
            Refused(null, 1, "The hideout inventory could not be read.");

            _store.Current.ActiveSiege = new ActiveSiegeLedger();
            Refused(WithLogs(1), 1, "unresolved");
            _store.Current.ActiveSiege = null;
            _store.Current.ActiveRun = new ActiveRunLedger();
            Refused(WithLogs(1), 0, "unresolved");
        }

        [Fact]
        public void AConflictingWriteLosesNothing()
        {
            _store.Current.HomeInventory = WithLogs(1);
            var result = ServiceOn(RacingStore.Around(_store)).SawLogs(Home, 1);
            Assert.False(result.Success);
            Assert.Contains("changed", result.Feedback);
            Assert.Equal((2L, 50, 1, 0), (result.CommittedRevision, Hideout.GeneratorFuelUnits, Count("woodLog"), Count("wood")));
        }

        // ---- economy ----

        [Fact]
        public void SawingBoughtLogsLosesMoney()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void DetectsProfitFromSawnBoards()
        {
            _catalog.FindItem("wood").BaseSellPrice = 15;
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "SawLogConversion");
            Assert.Contains("woodLog", issue.Detail);
            Assert.True(issue.NetProfit > 0);
        }

        [Fact]
        public void LogsAndFuelNobodySellsArePricedFromTheCatalog()
        {
            foreach (var offers in _catalog.Merchants.Merchants.Select(m => m.Offers).Concat(new[] { _catalog.Trader.Offers }))
                offers.RemoveAll(o => o.TypeId == "woodLog" || o.TypeId == "gasoline");
            Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "SawLogConversion");
            _catalog.FindItem("woodLog").BaseBuyPrice = 1;
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "SawLogConversion");
        }

        [Fact]
        public void SawnBoardsCannotBeCraftedForProfit()
        {
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            _catalog.FindItem("woodLog").BaseBuyPrice = 36;
            Assert.NotEmpty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        // ---- helpers ----

        private HideoutActionService ServiceOn(ICampaignStore store)
            => new HideoutActionService(store, _catalog, new GeneratorFuelService(), new OvenPerkService());

        /// <summary>Quote and action give the same reason, and nothing is saved.</summary>
        private void Refused(HomeInventorySnapshot home, int logCount, string reason)
        {
            var before = JsonConvert.SerializeObject(_store.Current);
            var quote = Service.QuoteSawLogs(_store.Current, home, logCount);
            var result = Service.SawLogs(home, logCount);
            Assert.False(quote.Allowed);
            Assert.False(result.Success);
            Assert.Contains(reason, quote.RefusalReason);
            Assert.Equal(quote.RefusalReason, result.Feedback);
            Assert.Equal(before, JsonConvert.SerializeObject(_store.Current));
        }

        private static HomeInventorySnapshot NewHome() => Make.NewCampaign(0).HomeInventory;

        private static HomeInventorySnapshot WithLogs(int logs)
        {
            var home = NewHome();
            for (var i = 0; i < logs; i++)
                Put(home.Stash, i, "woodLog");
            return home;
        }

        private static HomeInventorySnapshot FullHome()
        {
            var home = NewHome();
            Fill(home.Stash);
            Fill(home.PlayerInventory);
            Fill(home.Hotbar);
            return home;
        }

        private static void Fill(SerializedInventory inventory)
        {
            for (var i = 0; i < inventory.Capacity; i++)
                Put(inventory, i, "knife");
        }

        private static void Put(SerializedInventory inventory, int slot, string typeId, int amount = 1)
            => InventoryOperations.SetSlot(inventory, slot, Make.Item(typeId, amount));

        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        private static int Count(SerializedInventory inventory, string typeId)
            => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(inventory), typeId);
    }
}
