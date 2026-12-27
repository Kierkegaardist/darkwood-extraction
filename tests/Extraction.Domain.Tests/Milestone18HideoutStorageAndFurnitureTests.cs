using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Newtonsoft.Json;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public sealed class Milestone18HideoutStorageAndFurnitureTests
    {
        private const string CupboardKind = "furniture:cupboard_1";
        private const string Door = "med_hideout_04/Door1@96,608";
        private const string Pass = "key_radioTower_01";

        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store;

        public Milestone18HideoutStorageAndFurnitureTests()
        {
            _store = new MemoryStore(NewProfile());
        }

        private CampaignProfile Profile => _store.Current;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private SerializedInventory Cupboard => Home.FurnitureContainers[0].Inventory;
        private SerializedInventory Shelf => Home.FurnitureContainers[1].Inventory;
        private HideoutActionService Service => new HideoutActionService(_store, _catalog, new GeneratorFuelService(), new OvenPerkService());

        // ---- capacity ----

        [Theory]
        [InlineData(0, 44)]
        [InlineData(1, 56)]
        [InlineData(2, 68)]
        [InlineData(3, 80)]
        public void StashCapacityFollowsTheUpgradeLevel(int level, int slots)
        {
            var profile = Make.NewCampaign(0);
            profile.Upgrades.SmugglerStashLevel = level;
            Assert.Equal(slots, CapacityPlanResolver.Resolve(profile, _catalog).StashSlots);
        }

        [Fact]
        public void CapacityDefaultsAndUpgradeCostsMatch()
        {
            Assert.Equal((44, 44, 44, 44), (_catalog.Balance.StashCapacity, new BalanceConfig().StashCapacity, new CapacityPlan().StashSlots,
                new HomeInventorySnapshot().Stash.Capacity));
            Assert.Equal(44, new HomeInventorySnapshot { Stash = null }.Clone().Stash.Capacity);
            var levels = _catalog.FindUpgrade("smuggler_stash").Levels;
            Assert.Equal(new[] { (320, "56 stash slots."), (700, "68 stash slots."), (1250, "80 stash slots.") }, levels.Select(l => (l.Credits, l.Description)));
            Assert.Equal(new[] { "3 wood, 8 nail", "2 woodLog, 3 wire, 12 nail", "2 pipe_metal, 1 toolbox, 2 tape" },
                levels.Select(l => string.Join(", ", l.Materials.Select(m => $"{m.Amount} {m.TypeId}"))));
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        // ---- inventory operations ----

        [Theory]
        [InlineData("furniture:cupboard_1", true, "cupboard_1")]
        [InlineData("FURNITURE:Cupboard_1", true, "Cupboard_1")]
        [InlineData("furniture:a:b", true, "a:b")]
        [InlineData("furniture:", false, "")]
        [InlineData("furniture:  ", false, "")]
        [InlineData("stash", false, "")]
        [InlineData("", false, "")]
        [InlineData(null, false, "")]
        public void FurnitureKindsAreParsed(string kind, bool parsed, string id)
        {
            Assert.Equal(parsed, InventoryOperations.TryParseFurnitureContainerId(kind, out var actual));
            Assert.Equal(id, actual);
        }

        [Fact]
        public void EnumerationCoversFurnitureInOrder()
        {
            Assert.Equal(CupboardKind, InventoryOperations.MakeFurnitureKind("cupboard_1"));
            Home.FurnitureContainers.Insert(1, new HideoutContainerSnapshot { ContainerId = "none", Inventory = null });
            Home.FurnitureContainers.Insert(0, null);
            var cupboard = Home.FurnitureContainers[1].Inventory;
            var shelf = Home.FurnitureContainers[3].Inventory;
            Assert.Equal(new[] { Home.Stash, cupboard, shelf }, InventoryOperations.EnumerateStorageInventories(Home));
            Assert.Equal(new[] { Home.Stash, cupboard, shelf, Home.PlayerInventory, Home.Hotbar }, InventoryOperations.EnumerateAllInventories(Home));
            Assert.Empty(InventoryOperations.EnumerateAllInventories(null));

            var rag = Put(shelf, 0, Make.Item("rag", 3));
            Assert.Same(rag, InventoryOperations.FindByInstanceId(Home, rag.InstanceId));
            Assert.False(InventoryOperations.RemoveByInstanceId(Home, rag.InstanceId, 4));
            Assert.True(InventoryOperations.RemoveByInstanceId(Home, rag.InstanceId, 3));
            Assert.Empty(InventoryOperations.EnumerateItems(Home));
        }

        [Fact]
        public void ClonesAreDeep()
        {
            Put(Cupboard, 0, Make.Item("rag"));
            Profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "bed", WorldX = 1f, WorldZ = -2f, RotationY = 90f });
            var copy = Profile.Clone();
            Assert.Equal(JsonConvert.SerializeObject(Profile), JsonConvert.SerializeObject(copy));
            copy.HomeInventory.FurnitureContainers[0].Inventory.Slots[0].Item.Amount = 9;
            copy.Hideout.MovedFurniture[0].WorldX = 9f;
            Assert.Equal(1, Cupboard.Slots[0].Item.Amount);
            Assert.Equal(1f, Profile.Hideout.MovedFurniture[0].WorldX);
        }

        [Fact]
        public void SanitizeRepairsIdsAcrossStashCarriedAndFurniture()
        {
            foreach (var inventory in InventoryOperations.EnumerateAllInventories(Home))
            {
                Put(inventory, 0, Make.Item("rag")).InstanceId = "same";
                Put(inventory, 1, Make.Item("rag")).InstanceId = "stored";
            }
            var ids = new HashSet<string> { "stored" };
            var clean = InventoryOperations.Sanitize(Home, null, ids);
            var found = InventoryOperations.EnumerateItems(clean).Select(i => i.InstanceId).ToList();
            Assert.Equal(10, found.Distinct().Count());
            Assert.DoesNotContain("stored", found);
            Assert.Equal("same", clean.Stash.Slots[0].Item.InstanceId);
        }

        [Fact]
        public void SanitizeDropsInvalidContainersAndKeepsCapacityZero()
        {
            var kept = Make.Item("axe");
            var twin = Make.Item("knife");
            var home = new HomeInventorySnapshot
            {
                FurnitureContainers = new List<HideoutContainerSnapshot>
                {
                    null,
                    Container(null, 2),
                    Container("  ", 2),
                    Container("empty", 0),
                    Container("negative", 0),
                    new HideoutContainerSnapshot { ContainerId = "missing", Inventory = null },
                    Container("shelf", 1, twin),
                    Container("SHELF", 2, twin.Clone(), kept),
                    Container("small", 0, Make.Item("rag"))
                }
            };
            home.FurnitureContainers[4].Inventory.Capacity = -3;

            var clean = InventoryOperations.Sanitize(home).FurnitureContainers;
            Assert.Equal(new[] { ("empty", 0, 0), ("negative", 0, 0), ("missing", 0, 0), ("shelf", 2, 2), ("small", 1, 1) },
                clean.Select(c => (c.ContainerId, c.Inventory.Capacity, c.Inventory.Slots.Count)));
            Assert.Equal("SHELF-NAME", clean[3].DisplayName.ToUpperInvariant());
            Assert.Equal(new[] { twin.InstanceId, kept.InstanceId }, clean[3].Inventory.Slots.Select(s => s.Item.InstanceId));
        }

        // ---- trade ----

        [Fact]
        public void SellingFromFurniturePaysTheSpecialtyPriceAndConserves()
        {
            var axe = Put(Cupboard, 2, Make.Item("axe"));
            var tape = Put(Shelf, 0, Make.Item("tape", 3));
            Put(Home.Stash, 0, Make.Item("tape", 2));
            var trade = new TradeServiceCore(_store, _catalog);

            var price = trade.GetSellPrice(axe);
            Assert.True(price > EconomyCalculator.GetStackSellValue(axe, _catalog));
            var credits = Profile.Credits;
            var sold = trade.SellItemInstance(axe.InstanceId, 1);
            Assert.True(sold.Success, sold.Message);
            Assert.Equal(credits + price, Profile.Credits);
            Assert.Empty(Cupboard.Slots);

            Assert.True(trade.SellItemInstance(tape.InstanceId, 1).Success);
            Assert.Equal((2, 2), (Shelf.Slots.Single().Item.Amount, Home.Stash.Slots.Single().Item.Amount));
            Assert.False(trade.SellItemInstance(tape.InstanceId, 3).Success);
            Assert.Equal(4, Count("tape"));
        }

        // ---- upgrades, contracts, quests ----

        [Fact]
        public void UpgradeMaterialsComeFromFurniture()
        {
            Put(Home.Stash, 0, Make.Item("wood", 1));
            Put(Cupboard, 0, Make.Item("wood", 2));
            Put(Shelf, 0, Make.Item("nail", 9));
            var result = new HideoutUpgradeService(_store, _catalog).PurchaseUpgrade("smuggler_stash");
            Assert.True(result.Success, result.Message);
            Assert.Equal((0, 1, 56), (Count("wood"), Count("nail"), Home.Stash.Capacity));
        }

        [Fact]
        public void ContractDeliveriesCountStashAndFurnitureButNotCarried()
        {
            Profile.Contracts.ActiveContracts.Add(new ContractProgressEntry { ContractId = "deliver_tape_2", Target = 2 });
            var entry = Profile.Contracts.ActiveContracts[0];
            Put(Home.PlayerInventory, 0, Make.Item("tape", 3));
            Put(Home.Stash, 0, Make.Item("tape"));
            Put(Shelf, 0, Make.Item("tape", origin: ItemOrigin.IssuedRecovery));
            var service = new ContractService(_store, _catalog);
            Assert.False(service.CanTurnIn(Profile, entry, out var reason));
            Assert.Contains("1 of 2", reason);

            Put(Cupboard, 0, Make.Item("tape", 2));
            var result = service.TurnInContract(entry.InstanceId);
            Assert.True(result.Success, result.Message);
            Assert.Empty(Home.Stash.Slots);
            Assert.Equal((1, 1, 3), (Cupboard.Slots.Single().Item.Amount, Shelf.Slots.Single().Item.Amount, Home.PlayerInventory.Slots.Single().Item.Amount));
        }

        [Fact]
        public void QuestDeliveriesCountStashAndFurnitureButNotCarried()
        {
            var steps = _catalog.Questlines.Questlines.Single(q => q.MerchantId == "piotrek").Steps.Select(s => s.Contract.ContractId).ToList();
            Profile.Questlines.Add(new MerchantQuestProgress { MerchantId = "piotrek", CompletedStepIds = steps.Take(3).ToList(), ActiveStepId = steps[3] });
            var service = new QuestlineService(_store, _catalog);
            var live = Home.Clone();
            Put(live.Stash, 0, Make.Item("firecraft_longBarrel"));
            Put(live.PlayerInventory, 0, Make.Item("firecraft_longBarrel"));
            Assert.False(service.CanClaim(Profile, live, "piotrek", out var reason));
            Assert.StartsWith("1 of 2", reason);

            Put(live.FurnitureContainers[1].Inventory, 0, Make.Item("firecraft_longBarrel"));
            var result = service.ClaimStep("piotrek", steps[3], live);
            Assert.True(result.Success, result.Message);
            Assert.Empty(Home.Stash.Slots);
            Assert.Empty(Shelf.Slots);
            Assert.Single(Home.PlayerInventory.Slots);
        }

        // ---- hideout actions ----

        [Fact]
        public void PoweredCraftUsesFurniture()
        {
            Put(Cupboard, 0, Make.Item("bandages"));
            Put(Shelf, 0, Make.Item("alcohol"));
            var recipe = _catalog.Recipes.Recipes.Single(r => r.OutputTypeId == "bandages_alcohol");
            Succeeded(Service.ExecutePoweredCraft(Home, new PoweredRecipeSpec
            {
                OutputTypeId = recipe.OutputTypeId,
                OutputAmount = recipe.OutputAmount,
                WorkbenchLevel = recipe.WorkbenchLevel,
                Ingredients = recipe.Ingredients,
                SecondaryOutputs = recipe.SecondaryOutputs
            }));
            Assert.Equal((0, 0, 1), (Count("bandages"), Count("alcohol"), Count("bandages_alcohol")));
        }

        [Fact]
        public void WeaponUpgradeTargetsAndConsumesFurniture()
        {
            var shovel = Put(Cupboard, 3, Make.Item("shovel"));
            Put(Shelf, 0, Make.Item("nail", 6));
            Succeeded(Service.ExecutePoweredWeaponUpgrade(Home, new PoweredWeaponUpgradeSpec
            {
                Target = Ref("FURNITURE:Cupboard_1", 3, shovel),
                UpgradeId = "spikes",
                Ingredients = { new RecipeIngredientSpec { TypeId = "nail", Amount = 5 } }
            }));
            var slot = Assert.Single(Cupboard.Slots);
            Assert.Equal((3, shovel.InstanceId, "spikes"), (slot.Index, slot.Item.InstanceId, Assert.Single(slot.Item.UpgradeIds)));
            Assert.Equal(1, Count("nail"));
        }

        [Theory]
        [InlineData(CupboardKind)]
        [InlineData("")]
        public void PoweredRepairTargetsAndConsumesFurniture(string kind)
        {
            var axe = Put(Cupboard, 1, Make.Item("axe", durability: 20f));
            Put(Shelf, 0, Make.Item("nail", 10));
            var requirements = new List<RepairRequirementEntry> { new RepairRequirementEntry { TypeId = "nail", Amount = 10 } };
            var quote = Service.QuoteRepair(Profile, Home, Ref(kind, 1, axe), requirements, 100f, true);
            Assert.True(quote.CanExecute, quote.RefusalReason);
            Assert.Equal((CupboardKind, 1), (quote.TargetContainerKind, quote.TargetSlotIndex));
            Succeeded(Service.ExecutePoweredRepair(Home, quote));
            Assert.Equal(100f, Cupboard.Slots.Single().Item.Durability);
            Assert.Equal(10 - quote.EffectiveRequirements.Single().Amount, Count("nail"));
        }

        [Fact]
        public void BarricadeUsesFurniture()
        {
            Put(Cupboard, 0, Make.Item("wood", HideoutFortificationCatalog.BarricadeWoodCost));
            Put(Shelf, 0, Make.Item("nail", HideoutFortificationCatalog.BarricadeNailCost));
            Succeeded(Service.BarricadeFixture(Home, Door));
            Assert.True(Profile.Hideout.Fortifications.Single(f => f.FixtureId == Door).Barricaded);
            Assert.Empty(InventoryOperations.EnumerateItems(Home));
        }

        [Fact]
        public void TableSawUsesFurniture()
        {
            Put(Cupboard, 0, Make.Item("woodLog"));
            Put(Shelf, 0, Make.Item("woodLog", 2));
            Succeeded(Service.SawLogs(Home, 0));
            Assert.Equal((0, 12), (Count("woodLog"), Count("wood")));
        }

        [Fact]
        public void OvenCooksFurnitureSpecimens()
        {
            var nearRot = Put(Shelf, 0, Make.Item("exp_meat_mutated", durability: 100f));
            Put(Home.Stash, 0, Make.Item("exp_nightMushroom", durability: 800f));
            Put(Cupboard, 0, Make.Item("exp_meat_mutated", durability: 850f));
            Assert.Equal(6, HideoutActionService.CountSpecimenEssence(Home, _catalog));
            Succeeded(Service.CookEssenceBatch(Home));
            Assert.Equal(4, Profile.Hideout.CookedEssence);
            Assert.Null(InventoryOperations.FindByInstanceId(Home, nearRot.InstanceId));
            Assert.Equal(2, HideoutActionService.CountSpecimenEssence(Home, _catalog));
        }

        [Fact]
        public void GeneratorRefuelsFromFurnitureAndRemovesTheEmptyCan()
        {
            Profile.Hideout.GeneratorFuelUnits = 0;
            Profile.Hideout.GeneratorOn = false;
            var can = Put(Cupboard, 2, Make.Item("gasoline", durability: 40f));
            Assert.False(Service.RefuelGenerator(Home, Ref("furniture:other", 2, can)).Success);
            Succeeded(Service.RefuelGenerator(Home, Ref(CupboardKind, 2, can)));
            Assert.True(Profile.Hideout.GeneratorFuelUnits > 0);
            Assert.Empty(Cupboard.Slots);
        }

        [Fact]
        public void TrapsArePlacedFromFurniture()
        {
            var trap = Put(Shelf, 1, Make.Item(HideoutFortificationCatalog.TrapBearTrap));
            Assert.False(Service.PlaceTrap(Home, new TrapPlacementRequest { Source = Ref("furniture:", 1, trap) }).Success);
            Succeeded(Service.PlaceTrap(Home, new TrapPlacementRequest { Source = Ref("Furniture:SHELF_1", 1, trap) }));
            Assert.Equal(HideoutFortificationCatalog.TrapBearTrap, Assert.Single(Profile.Hideout.PlacedTraps).TypeId);
            Assert.Empty(Shelf.Slots);
        }

        [Fact]
        public void PresetsPullFromCarriedThenStashThenFurniture()
        {
            var knife = Put(Shelf, 0, Make.Item("knife", durability: 90f));
            Put(Cupboard, 0, Make.Item("knife", durability: 10f));
            var rags = Put(Cupboard, 1, Make.Item("rag", 5));
            Put(Home.Stash, 0, Make.Item("rag", 1));
            Put(Home.PlayerInventory, 0, Make.Item("rag", 1));
            var axe = Put(Home.Hotbar, 0, Make.Item("axe"));
            Profile.LoadoutPresets[0] = new LoadoutPreset
            {
                Name = "A",
                Entries =
                {
                    new LoadoutPresetEntry { TypeId = "knife", Amount = 1, PreferredSlot = 0, PutInHotbar = true },
                    new LoadoutPresetEntry { TypeId = "rag", Amount = 4, PreferredSlot = 3 }
                }
            };
            Succeeded(Service.EquipLoadoutPreset(Home, 0, false));
            Assert.Equal(knife.InstanceId, Home.Hotbar.Slots.Single().Item.InstanceId);
            Assert.Equal((3, 4), (Home.PlayerInventory.Slots.Single().Index, Home.PlayerInventory.Slots.Single().Item.Amount));
            Assert.Equal(axe.InstanceId, Home.Stash.Slots.Single().Item.InstanceId);
            Assert.Equal(3, InventoryOperations.FindByInstanceId(Home, rags.InstanceId).Amount);
            Assert.Empty(Shelf.Slots);
            Assert.Equal((7, 2), (Count("rag"), Count("knife")));
        }

        [Fact]
        public void ActionsKeepZeroCapacitiesAndRepairIds()
        {
            var live = new HomeInventorySnapshot
            {
                Stash = SerializedInventory.Empty(4),
                PlayerInventory = SerializedInventory.Empty(0),
                Hotbar = SerializedInventory.Empty(0),
                SelectedHotbarIndex = 2,
                FurnitureContainers = { Container("empty", 0), Container("box", 2, Make.Item("rag"), Make.Item("wood", HideoutFortificationCatalog.BarricadeWoodCost)) }
            };
            Put(live.Stash, 0, Make.Item("nail", HideoutFortificationCatalog.BarricadeNailCost)).InstanceId = "same";
            live.FurnitureContainers[1].Inventory.Slots[0].Item.InstanceId = "same";
            Succeeded(Service.BarricadeFixture(live, Door));
            Assert.Equal((4, 0, 0, 2), (Home.Stash.Capacity, Home.PlayerInventory.Capacity, Home.Hotbar.Capacity, Home.SelectedHotbarIndex));
            Assert.Equal(new[] { 0, 2 }, Home.FurnitureContainers.Select(c => c.Inventory.Capacity));
            Assert.NotEqual("same", Assert.Single(InventoryOperations.EnumerateItems(Home)).InstanceId);
        }

        // ---- raids ----

        [Fact]
        public void EntryKeysComeFromFurnitureLast()
        {
            var stored = Put(Shelf, 0, Make.Item(Pass));
            var stash = Put(Home.Stash, 0, Make.Item(Pass));
            Assert.Equal(stash.InstanceId, RaidSettlementCalculator.TakeEntryKey(Home, null, "swamp", _catalog).InstanceId);
            Assert.Equal(stored.InstanceId, RaidSettlementCalculator.TakeEntryKey(Home, null, "swamp", _catalog).InstanceId);
            Assert.Empty(Shelf.Slots);
        }

        [Fact]
        public void RecoveryEligibilityCountsFurniture()
        {
            Profile.Credits = 0;
            Assert.True(RecoveryKitPolicy.Evaluate(Profile, _catalog).Eligible);
            Put(Cupboard, 0, Make.Item("axe"));
            Assert.Equal(280, EconomyCalculator.ComputeLiquidatableValue(Home, _catalog));
            var result = RecoveryKitPolicy.Evaluate(Profile, _catalog);
            Assert.Equal((false, 280), (result.Eligible, result.LiquidatableValue));

            Cupboard.Slots.Clear();
            Put(Cupboard, 0, Make.Item("bandages", origin: ItemOrigin.IssuedRecovery));
            Assert.True(RecoveryKitPolicy.Evaluate(Profile, _catalog).HasActiveRecoveryKit);
        }

        [Fact]
        public void RestoreLoadoutKeepsFurnitureAndUniqueIds()
        {
            var stored = Put(Cupboard, 2, Make.Item("axe"));
            var carried = Put(Home.PlayerInventory, 0, Make.Item("tape"));
            var loadout = new LoadoutSnapshot();
            Put(loadout.PlayerInventory, 0, Make.Item("knife")).InstanceId = carried.InstanceId;

            var restored = InventoryOperations.RestoreLoadout(Home, loadout);
            Assert.Equal(new[] { ("cupboard_1", "CUPBOARD", 4), ("shelf_1", "SHELF", 4) },
                restored.FurnitureContainers.Select(c => (c.ContainerId, c.DisplayName, c.Inventory.Capacity)));
            var slot = Assert.Single(restored.FurnitureContainers[0].Inventory.Slots);
            Assert.Equal((2, stored.InstanceId), (slot.Index, slot.Item.InstanceId));
            Assert.NotSame(stored, slot.Item);
            var ids = InventoryOperations.EnumerateItems(restored).Select(i => i.InstanceId).ToList();
            Assert.Equal((3, 3), (ids.Count, ids.Distinct().Count()));
        }

        [Theory]
        [InlineData(RunOutcomeKind.Extracted)]
        [InlineData(RunOutcomeKind.KilledInAction)]
        [InlineData(RunOutcomeKind.Abandoned)]
        [InlineData(RunOutcomeKind.Refunded)]
        public void SettlementKeepsFurniture(RunOutcomeKind outcome)
        {
            Put(Cupboard, 2, Make.Item("axe"));
            Put(Shelf, 0, Make.Item("rag", 4));
            Put(Home.PlayerInventory, 0, Make.Item("knife"));
            Profile.Hideout.MovedFurniture.Add(new HideoutFurniturePlacementRecord { FurnitureId = "bed", WorldX = 5f });
            var furniture = JsonConvert.SerializeObject(Home.FurnitureContainers);
            var moved = JsonConvert.SerializeObject(Profile.Hideout.MovedFurniture);
            var run = Make.WithRun(Profile, outcome, Home.ToLoadout());
            var settled = RaidSettlementCalculator.Settle(run, run.ActiveRun.RunId, _catalog, out _);
            Assert.Equal(furniture, JsonConvert.SerializeObject(settled.HomeInventory.FurnitureContainers));
            Assert.Equal(moved, JsonConvert.SerializeObject(settled.Hideout.MovedFurniture));
            var home = outcome == RunOutcomeKind.Extracted || outcome == RunOutcomeKind.Refunded;
            Assert.Equal(home ? 1 : 0, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(settled.HomeInventory), "knife"));
        }

        // ---- helpers ----

        private static CampaignProfile NewProfile()
        {
            var profile = Make.NewCampaign(1000);
            profile.Hideout.GeneratorOn = true;
            profile.Hideout.GeneratorFuelUnits = 100;
            profile.Upgrades.WorkbenchLevel = 2;
            profile.HomeInventory.FurnitureContainers.Add(new HideoutContainerSnapshot
            {
                ContainerId = "cupboard_1", DisplayName = "CUPBOARD", Inventory = SerializedInventory.Empty(4)
            });
            profile.HomeInventory.FurnitureContainers.Add(new HideoutContainerSnapshot
            {
                ContainerId = "shelf_1", DisplayName = "SHELF", Inventory = SerializedInventory.Empty(4)
            });
            return profile;
        }

        private static HideoutContainerSnapshot Container(string id, int capacity, params SerializedItem[] items)
        {
            var container = new HideoutContainerSnapshot { ContainerId = id, DisplayName = id + "-name", Inventory = SerializedInventory.Empty(capacity) };
            for (var i = 0; i < items.Length; i++)
                container.Inventory.Slots.Add(new SerializedSlot { Index = i, Item = items[i] });
            return container;
        }

        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        private static SerializedItem Put(SerializedInventory inventory, int slot, SerializedItem item)
        {
            InventoryOperations.SetSlot(inventory, slot, item);
            return item;
        }

        private static NativeItemReference Ref(string kind, int slot, SerializedItem item)
        {
            return new NativeItemReference { ContainerKind = kind, SlotIndex = slot, InstanceId = item.InstanceId, TypeId = item.TypeId };
        }

        private void Succeeded(HideoutActionResult result)
        {
            Assert.True(result.Success, result.Feedback);
            Assert.Equal(2, Profile.CampaignRevision);
        }
    }
}
