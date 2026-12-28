using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class MerchantRotationTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(0, "wolfman", "trader")]
        [InlineData(1, "trader", "piotrek")]
        [InlineData(3, "the_three", "wolfman")]
        [InlineData(6, "piotrek", "the_three")]
        [InlineData(-1, "the_three", "wolfman")]
        [InlineData(int.MaxValue, "the_three", "wolfman")]
        public void NaturalRotationFollowsTheIndex(int index, string active, string next)
        {
            var profile = Make.Profile(0, string.Empty);
            profile.MerchantState.RotationIndex = index;
            Assert.Equal(active, Service(profile).GetActiveMerchant(profile).MerchantId);
            Assert.Equal(next, Service(profile).GetNextMerchant(profile).MerchantId);
        }

        [Fact]
        public void ACalledMerchantComesBeforeTheActiveOneAndUnknownIdsAreSkipped()
        {
            var profile = Make.Profile(0, "trader");
            var service = Service(profile);
            profile.MerchantState.CalledMerchantId = "piotrek";
            Assert.Equal("piotrek", service.GetActiveMerchant(profile).MerchantId);
            profile.MerchantState.CalledMerchantId = "nobody";
            Assert.Equal("trader", service.GetActiveMerchant(profile).MerchantId);
            profile.MerchantState.ActiveMerchantId = "nobody";
            Assert.Equal("wolfman", service.GetActiveMerchant(profile).MerchantId);
            Assert.Equal("wolfman", service.GetActiveMerchant(null).MerchantId);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void CallInsAreLockedBeforeRadioLevelTwo(int level)
        {
            var store = Radio(level, 500);
            Assert.False(new MerchantRotationService(store, _catalog).CallMerchant("piotrek").Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Fact]
        public void ACallInChargesAndLeavesTheRotationAlone()
        {
            var store = Radio(2, 150);
            store.Current.MerchantState.RotationIndex = 4;
            var service = new MerchantRotationService(store, _catalog);
            var result = service.CallMerchant("piotrek");
            Assert.True(result.Success, result.Message);
            Assert.Equal(-150, result.CreditsDelta);
            Assert.Equal(0, store.Current.Credits);
            Assert.Equal(HideoutState.StarterGeneratorFuelUnits - 8, store.Current.Hideout.GeneratorFuelUnits);
            var state = store.Current.MerchantState;
            Assert.Equal(("piotrek", "piotrek", 4, 2L), (state.CalledMerchantId, state.ActiveMerchantId, state.RotationIndex, state.VisitSequence));
            Assert.Equal("trader", service.GetNextMerchant(store.Current).MerchantId);
        }

        [Theory]
        [InlineData("wolfman", 500)] // already here
        [InlineData("WOLFMAN", 500)]
        [InlineData("nobody", 500)]
        [InlineData(null, 500)]
        [InlineData("piotrek", 149)]
        public void RejectedCallInsChangeNothing(string merchantId, int credits)
        {
            var store = Radio(2, credits);
            Assert.False(new MerchantRotationService(store, _catalog).CallMerchant(merchantId).Success);
            Assert.Equal(credits, store.Current.Credits);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        private MemoryStore Radio(int level, int credits)
        {
            var profile = Make.Profile(credits);
            profile.Upgrades.FieldRadioLevel = level;
            profile.Hideout.GeneratorOn = true;
            return new MemoryStore(profile);
        }

        private MerchantRotationService Service(CampaignProfile profile) => new MerchantRotationService(new MemoryStore(profile), _catalog);
    }

    public class SectorUnlockPolicyTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData(3, 1, false)]
        [InlineData(2, 2, false)]
        [InlineData(3, 2, true)]
        public void OldWoodsNeedsBothThresholds(int standing, int extractions, bool unlocked)
        {
            var profile = new CampaignProfile { Standing = standing, TotalExtractions = extractions };
            Assert.Equal(unlocked, SectorUnlockPolicy.IsUnlocked(profile, _catalog.FindRaid("old_woods")));
        }

        [Fact]
        public void OpenSectorsNeedNoProfileAndMissingOnesStayLocked()
        {
            Assert.True(SectorUnlockPolicy.IsUnlocked(null, _catalog.FindRaid("dry_meadow")));
            Assert.False(SectorUnlockPolicy.IsUnlocked(null, _catalog.FindRaid("old_woods")));
            Assert.False(SectorUnlockPolicy.IsUnlocked(new CampaignProfile(), null));
        }

        [Fact]
        public void TheRequirementNamesEveryThreshold()
        {
            Assert.Equal("RENOWN 0/3, EXTRACTIONS 0/2", SectorUnlockPolicy.FormatRequirement(null, _catalog.FindRaid("old_woods"), _catalog));
            Assert.Equal("EXTRACTIONS 1/2", SectorUnlockPolicy.FormatRequirement(new CampaignProfile { Standing = 3, TotalExtractions = 1 }, _catalog.FindRaid("old_woods"), _catalog));
            Assert.Equal("RENOWN 3/5, EXTRACTIONS 2/4, THE TRADER QUEST: THE WAY SOUTH", SectorUnlockPolicy.FormatRequirement(new CampaignProfile { Standing = 3, TotalExtractions = 2 }, _catalog.Raids.Raids.Single(r => r.UnlockRequiredFlags.Count > 0 && r.UnlockMinStanding == 5 && r.UnlockMinExtractions == 4 && !r.IsBase), _catalog));
            Assert.Equal(string.Empty, SectorUnlockPolicy.FormatRequirement(null, _catalog.FindRaid("dry_meadow"), _catalog));
            Assert.Equal(string.Empty, SectorUnlockPolicy.FormatRequirement(null, null, _catalog));
        }

        [Fact]
        public void AChapterTwoSectorAlsoNeedsItsCampaignFlag()
        {
            var swamp = new RaidDefinition { SectorId = "swamp", UnlockMinStanding = 8, UnlockRequiredFlags = { "chapter2_swamp_key" } };
            var profile = new CampaignProfile { Standing = 8 };
            Assert.False(SectorUnlockPolicy.IsUnlocked(profile, swamp));
            profile.UnlockedFlags.Add("chapter2_swamp_key");
            Assert.True(SectorUnlockPolicy.IsUnlocked(profile, swamp));
            profile.Standing = 7;
            Assert.False(SectorUnlockPolicy.IsUnlocked(profile, swamp));
            Assert.Equal("RENOWN 7/8", SectorUnlockPolicy.FormatRequirement(profile, swamp, _catalog));

            swamp.UnlockMinStanding = 0; // the flag alone still locks it
            Assert.True(SectorUnlockPolicy.IsUnlocked(profile, swamp));
            Assert.False(SectorUnlockPolicy.IsUnlocked(new CampaignProfile(), swamp));
            Assert.False(SectorUnlockPolicy.IsUnlocked(null, swamp));
            Assert.Equal("CHAPTER2 SWAMP KEY", SectorUnlockPolicy.FormatRequirement(null, swamp, null));
        }
    }

    public class HideoutUpgradeTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void LevelsStartAtTheMinimumAndUnknownUpgradesAreRejected()
        {
            var profile = Make.NewCampaign(1000);
            profile.Upgrades.WorkbenchLevel = 0;
            var service = Service(profile, out _);
            Assert.Equal(5, service.GetDefinitions().Count);
            Assert.Equal(1, service.GetCurrentLevel(profile, "workbench"));
            Assert.Equal(0, service.GetCurrentLevel(profile, "pack_rig"));
            Assert.False(service.CanUpgrade(profile, "nothing", out _));
            Assert.False(service.PurchaseUpgrade(null).Success);
        }

        [Fact]
        public void EveryUpgradeCanBeBoughtUpToItsMaximum()
        {
            var profile = Make.NewCampaign(100000);
            foreach (var definition in _catalog.Upgrades.Upgrades)
            {
                for (var level = Math.Max(definition.MinLevel, 0); level < definition.MaxLevel; level++)
                {
                    foreach (var material in definition.Levels.Single(l => l.Level == level + 1).Materials)
                        Give(profile.HomeInventory.Stash, material.TypeId, material.Amount);
                    var service = Service(profile, out var store);
                    var result = service.PurchaseUpgrade(definition.UpgradeId);
                    Assert.True(result.Success, $"{definition.UpgradeId} {level + 1}: {result.Message}");
                    profile = store.Current.Clone();
                    Assert.Equal(level + 1, service.GetCurrentLevel(profile, definition.UpgradeId));
                    Assert.Empty(InventoryOperations.EnumerateItems(profile.HomeInventory));
                }
                Assert.False(Service(profile, out _).CanUpgrade(profile, definition.UpgradeId, out _));
            }
            var home = profile.HomeInventory;
            Assert.Equal((44, 18, 6), (home.Stash.Capacity, home.PlayerInventory.Capacity, home.Hotbar.Capacity));
            var spent = _catalog.Upgrades.Upgrades.SelectMany(u => u.Levels).Sum(l => l.Credits);
            Assert.Equal(100000 - spent, profile.Credits);
        }

        [Fact]
        public void TheSecureCaseAddsASecondProtectedSlot()
        {
            var profile = Make.NewCampaign(1200);
            Give(profile.HomeInventory.Stash, "toolbox", 1);
            Give(profile.HomeInventory.Stash, "fabric", 1);
            Give(profile.HomeInventory.Stash, "fabric", 1);
            Give(profile.HomeInventory.Stash, "tape", 1);
            var service = Service(profile, out var store);
            Assert.Equal(1, service.ResolveCapacityPlan(profile).SecurePouchSlots);
            Assert.False(service.CanUpgrade(profile, "secure_case", out var reason));
            Assert.Contains("1/2", reason);

            Give(store.Current.HomeInventory.Stash, "tape", 1);
            var result = service.PurchaseUpgrade("secure_case");
            Assert.True(result.Success, result.Message);
            Assert.Equal((0, 1), (store.Current.Credits, store.Current.Upgrades.SecureCaseLevel));
            Assert.Equal(2, service.ResolveCapacityPlan(store.Current).SecurePouchSlots);
            Assert.False(service.CanUpgrade(store.Current, "secure_case", out _));
        }

        [Fact]
        public void MaterialsComeFromTheStashThenTheBackpackThenTheHotbarAndNeverFromIssuedGear()
        {
            var profile = Make.NewCampaign(400);
            var home = profile.HomeInventory;
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("rag", 5, ItemOrigin.IssuedRecovery));
            InventoryOperations.SetSlot(home.Stash, 1, Make.Item("rag", 1));
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("rag", 1));
            InventoryOperations.SetSlot(home.Hotbar, 0, Make.Item("rag", 2));
            InventoryOperations.SetSlot(home.Hotbar, 1, Make.Item("tape"));

            Assert.True(Service(profile, out var store).PurchaseUpgrade("pack_rig").Success);
            home = store.Current.HomeInventory;
            Assert.Equal(0, store.Current.Credits);
            Assert.Equal(5, Assert.Single(InventoryOperations.EnumerateItems(home.Stash)).Amount);
            Assert.Empty(home.PlayerInventory.Slots);
            Assert.Equal(1, Assert.Single(InventoryOperations.EnumerateItems(home.Hotbar)).Amount);
            Assert.Equal((44, 14, 4), (home.Stash.Capacity, home.PlayerInventory.Capacity, home.Hotbar.Capacity));
        }

        [Fact]
        public void NearlyEmptyGasolineIsNotAnUpgradeMaterial()
        {
            _catalog.FindUpgrade("pack_rig").Levels.Single(l => l.Level == 1).Materials =
                new List<RecipeIngredientSpec> { new RecipeIngredientSpec { TypeId = "gasoline", Amount = 2 } };
            var profile = Make.NewCampaign(400);
            var empty = Make.Item("gasoline", durability: 99f);
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, empty);
            InventoryOperations.SetSlot(profile.HomeInventory.PlayerInventory, 0, Make.Item("gasoline", durability: 100f));
            var service = Service(profile, out var store);
            Assert.False(service.CanUpgrade(profile, "pack_rig", out var reason));
            Assert.Contains("1/2", reason);
            Assert.False(service.PurchaseUpgrade("pack_rig").Success);

            InventoryOperations.SetSlot(store.Current.HomeInventory.Hotbar, 0, Make.Item("gasoline"));
            Assert.True(service.PurchaseUpgrade("pack_rig").Success);
            Assert.Equal(empty.InstanceId, Assert.Single(InventoryOperations.EnumerateItems(store.Current.HomeInventory)).InstanceId);
        }

        [Theory]
        [InlineData(399, 3, ItemOrigin.Standard)]
        [InlineData(400, 2, ItemOrigin.Standard)]
        [InlineData(400, 3, ItemOrigin.IssuedRecovery)]
        public void InsufficientCreditsOrMaterialsAreRejected(int credits, int rags, ItemOrigin origin)
        {
            var profile = Make.NewCampaign(credits);
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, Make.Item("rag", rags, origin));
            Give(profile.HomeInventory.Stash, "tape", 1);
            var service = Service(profile, out var store);
            Assert.False(service.CanUpgrade(profile, "pack_rig", out var reason));
            Assert.NotEmpty(reason);
            Assert.False(service.PurchaseUpgrade("pack_rig").Success);
            Assert.Equal(1, store.Current.CampaignRevision);
            Assert.Equal(credits, store.Current.Credits);
        }

        [Fact]
        public void LargerExistingCapacitiesAreNeverCut()
        {
            var profile = Make.Profile(400);
            profile.HomeInventory.Stash = SerializedInventory.Empty(90);
            profile.HomeInventory.PlayerInventory = SerializedInventory.Empty(30);
            Give(profile.HomeInventory.Stash, "rag", 3);
            Give(profile.HomeInventory.Stash, "tape", 1);
            Assert.True(Service(profile, out var store).PurchaseUpgrade("pack_rig").Success);
            Assert.Equal(90, store.Current.HomeInventory.Stash.Capacity);
            Assert.Equal(30, store.Current.HomeInventory.PlayerInventory.Capacity);
        }

        [Fact]
        public void OverflowIsClaimedWithoutLosingAnything()
        {
            var profile = Make.NewCampaign(0);
            profile.HomeInventory.Stash = SerializedInventory.Empty(1);
            profile.HomeInventory.PlayerInventory = SerializedInventory.Empty(1);
            profile.HomeInventory.Hotbar = SerializedInventory.Empty(1);
            var gun = Make.Item("weapon_pistol_02_semi", durability: 40f, ammo: 3);
            profile.OverflowItems.AddRange(new[] { gun, Make.Item("bandages", 8), Make.Item("axe") }); // bandages stack to 3
            var service = Service(profile, out var store);

            var result = service.ClaimOverflowItems();
            Assert.True(result.Success);
            Assert.Equal("Moved 7, 3 still waiting.", result.Message);
            Assert.Equal(gun.InstanceId, store.Current.HomeInventory.Stash.Slots.Single().Item.InstanceId);
            Assert.Equal(3, store.Current.HomeInventory.Stash.Slots.Single().Item.Ammo);
            Assert.Equal(new[] { "bandages", "axe" }, store.Current.OverflowItems.Select(i => i.TypeId));
            Assert.Equal(new[] { 2, 1 }, store.Current.OverflowItems.Select(i => i.Amount));
            var everything = InventoryOperations.EnumerateItems(store.Current.HomeInventory).Concat(store.Current.OverflowItems).ToList();
            Assert.Equal(10, everything.Sum(i => i.Amount));
            Assert.Equal(everything.Count, everything.Select(i => i.InstanceId).Distinct().Count());

            var revision = store.Current.CampaignRevision;
            Assert.False(service.ClaimOverflowItems().Success); // full
            Assert.Equal(revision, store.Current.CampaignRevision);

            store.Current.HomeInventory.Stash.Capacity = 5;
            Assert.Equal("Moved 3, 0 still waiting.", service.ClaimOverflowItems().Message);
            Assert.Empty(store.Current.OverflowItems);
            Assert.False(service.ClaimOverflowItems().Success); // nothing left
        }

        [Fact]
        public void TheHideoutIsClosedDuringARaid()
        {
            var profile = Make.WithRun(Make.NewCampaign(1000), RunOutcomeKind.None);
            profile.Upgrades.FieldRadioLevel = 2;
            profile.OverflowItems.Add(Make.Item("rag"));
            var service = Service(profile, out var store);
            Assert.False(service.PurchaseUpgrade("pack_rig").Success);
            Assert.False(service.ClaimOverflowItems().Success);
            Assert.False(new MerchantRotationService(store, _catalog).CallMerchant("piotrek").Success);
            Assert.False(new ContractService(store, _catalog).RerollContract("any").Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        private void Give(SerializedInventory inventory, string typeId, int amount)
        {
            Assert.Equal(0, InventoryOperations.AddItem(inventory, Make.Item(typeId, amount), _catalog));
        }

        private HideoutUpgradeService Service(CampaignProfile profile, out MemoryStore store)
        {
            store = new MemoryStore(profile);
            return new HideoutUpgradeService(store, _catalog);
        }
    }

    public class ContractServiceTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void TheBoardHoldsThreeDistinctUnlockedContractsForAnySeed()
        {
            var offered = new HashSet<string>();
            for (var seed = -50; seed < 50; seed++)
            {
                var profile = Make.NewCampaign(0);
                profile.Contracts.RerollSeed = seed;
                var service = Service(profile, out _);
                service.EnsureContractsPopulated(profile);
                var ids = service.GetActiveContracts(profile).Select(c => c.ContractId).ToList();
                Assert.Equal(3, ids.Distinct().Count());
                Assert.All(ids, id => Assert.Equal(0, _catalog.FindContract(id).MinStanding));
                offered.UnionWith(ids);

                service.EnsureContractsPopulated(profile);
                Assert.Equal(ids, service.GetActiveContracts(profile).Select(c => c.ContractId));
            }
            Assert.Equal(_catalog.Contracts.Contracts.Count(c => c.MinStanding == 0), offered.Count);
        }

        [Fact]
        public void ABoardThatWasShownButNotSavedIsFilledIdentically()
        {
            var shown = Make.NewCampaign(100);
            var service = Service(Make.NewCampaign(100), out var store);
            service.EnsureContractsPopulated(shown);
            Assert.True(service.RerollContract(shown.Contracts.ActiveContracts[1].InstanceId).Success);
            Assert.Equal(shown.Contracts.ActiveContracts[0].InstanceId, store.Current.Contracts.ActiveContracts[0].InstanceId);
        }

        [Fact]
        public void StaleEntriesAreReplaced()
        {
            var profile = With("kill_any_3", "removed_contract", "kill_any_3");
            Service(profile, out _).EnsureContractsPopulated(profile);
            Assert.Equal("kill_any_3", profile.Contracts.ActiveContracts[0].ContractId);
            Assert.Equal(3, profile.Contracts.ActiveContracts.Select(c => c.ContractId).Distinct().Count());
            Assert.DoesNotContain(profile.Contracts.ActiveContracts, c => c.ContractId == "removed_contract");
        }

        [Fact]
        public void IssuedGearDoesNotCountAsADelivery()
        {
            var profile = With("deliver_rags_4");
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, Make.Item("rag", 4, ItemOrigin.IssuedRecovery));
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 1, Make.Item("rag", 3));
            var service = Service(profile, out var store);
            var entry = profile.Contracts.ActiveContracts[0];
            Assert.False(service.CanTurnIn(profile, entry, out var reason));
            Assert.Contains("3 of 4", reason);
            Assert.False(service.TurnInContract(entry.InstanceId).Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        [Fact]
        public void DeliveriesOnlyCountAndConsumeTheStash()
        {
            var profile = With("deliver_tape_2", "kill_any_3", "kill_hvt_1");
            var home = profile.HomeInventory;
            InventoryOperations.SetSlot(home.PlayerInventory, 0, Make.Item("tape", 3));
            InventoryOperations.SetSlot(home.Hotbar, 0, Make.Item("tape", 2));
            InventoryOperations.SetSlot(home.Stash, 0, Make.Item("tape", 1));
            var service = Service(profile, out var store);
            var entry = profile.Contracts.ActiveContracts[0];
            Assert.False(service.CanTurnIn(profile, entry, out var reason));
            Assert.Contains("1 of 2", reason);
            Assert.False(service.TurnInContract(entry.InstanceId).Success);
            Assert.Equal((1L, 0), (store.Current.CampaignRevision, store.Current.Credits));
            Assert.Equal(6, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(store.Current.HomeInventory), "tape"));

            store.Current.HomeInventory.Stash.Slots[0].Item.Amount = 3;
            Assert.True(service.CanTurnIn(store.Current, entry, out _));
            var result = service.TurnInContract(entry.InstanceId);
            Assert.True(result.Success, result.Message);
            home = store.Current.HomeInventory;
            Assert.Equal(1, Assert.Single(home.Stash.Slots).Item.Amount);
            Assert.Equal(3, Assert.Single(home.PlayerInventory.Slots).Item.Amount);
            Assert.Equal(2, Assert.Single(home.Hotbar.Slots).Item.Amount);
        }

        [Theory]
        [InlineData(0f, false)]
        [InlineData(20f, false)]
        [InlineData(99.9f, false)]
        [InlineData(100f, true)]
        [InlineData(200f, true)]
        [InlineData(-1f, true)] // full
        public void NearlyEmptyGasolineIsNotADelivery(float durability, bool accepted)
        {
            var profile = With("deliver_gas_2", "kill_any_3", "kill_hvt_1");
            var empty = Make.Item("gasoline", durability: 20f);
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 0, empty);
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 1, Make.Item("gasoline"));
            InventoryOperations.SetSlot(profile.HomeInventory.Stash, 2, Make.Item("gasoline", durability: durability));
            var service = Service(profile, out var store);
            var entry = profile.Contracts.ActiveContracts[0];
            Assert.Equal(accepted, service.CanTurnIn(profile, entry, out _));
            Assert.Equal(accepted, service.TurnInContract(entry.InstanceId).Success);
            var cans = InventoryOperations.EnumerateItems(store.Current.HomeInventory).Where(i => i.TypeId == "gasoline").ToList();
            Assert.Equal(accepted ? 1 : 3, cans.Count);
            Assert.Equal(empty.InstanceId, cans[0].InstanceId);
        }

        [Fact]
        public void ACompletedContractCannotBeRerolled()
        {
            var profile = With("kill_any_3", "kill_hvt_1", "transmission_1");
            profile.Credits = 100;
            var entry = profile.Contracts.ActiveContracts[1];
            entry.Progress = 1;
            entry.Completed = true;
            var service = Service(profile, out var store);
            var result = service.RerollContract(entry.InstanceId);
            Assert.False(result.Success);
            Assert.Equal("Completed contracts cannot be rerolled.", result.Message);
            Assert.Equal((100, 1L), (store.Current.Credits, store.Current.CampaignRevision));
            Assert.Equal(entry.InstanceId, store.Current.Contracts.ActiveContracts[1].InstanceId);
            Assert.True(service.TurnInContract(entry.InstanceId).Success);
        }

        [Fact]
        public void ADeliveryConsumesTheGoodsPaysAndRefillsTheSlot()
        {
            var profile = With("deliver_gas_2", "kill_any_3", "kill_hvt_1");
            for (var i = 0; i < 3; i++)
                InventoryOperations.SetSlot(profile.HomeInventory.Stash, i, Make.Item("gasoline"));
            var service = Service(profile, out var store);
            var result = service.TurnInContract(profile.Contracts.ActiveContracts[0].InstanceId);
            Assert.True(result.Success, result.Message);

            var after = store.Current;
            Assert.Equal(300, result.CreditsDelta);
            Assert.Equal((300, 1), (after.Credits, after.Standing));
            Assert.Equal(1, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(after.HomeInventory), "gasoline"));
            Assert.Equal(1, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(after.HomeInventory.Stash), "flare"));
            Assert.Equal(new[] { "deliver_gas_2" }, after.Contracts.CompletedHistory);
            var active = after.Contracts.ActiveContracts.Select(c => c.ContractId).ToList();
            Assert.Equal(3, active.Distinct().Count());
            Assert.DoesNotContain("deliver_gas_2", active);
            Assert.Equal(new[] { "kill_any_3", "kill_hvt_1" }, active.Skip(1));
            Assert.False(service.TurnInContract(profile.Contracts.ActiveContracts[0].InstanceId).Success);
        }

        [Fact]
        public void RaidObjectivesNeedProgressAndABonusWithoutRoomGoesToOverflow()
        {
            var profile = With("kill_hvt_1");
            profile.HomeInventory.Stash = SerializedInventory.Empty(0);
            var entry = profile.Contracts.ActiveContracts[0];
            var service = Service(profile, out var store);
            Assert.False(service.TurnInContract(entry.InstanceId).Success);

            store.Current.Contracts.ActiveContracts[0].Progress = 1;
            Assert.True(service.TurnInContract(entry.InstanceId).Success);
            Assert.Equal((600, 2), (store.Current.Credits, store.Current.Standing));
            Assert.Equal("pills", Assert.Single(store.Current.OverflowItems).TypeId);

            entry.Completed = true;
            entry.Progress = 0;
            Assert.True(service.CanTurnIn(profile, entry, out _));
        }

        [Fact]
        public void ARerollCostsFiftyAndSwapsOnlyThatSlot()
        {
            var profile = With("kill_any_3", "kill_hvt_1", "transmission_1");
            profile.Credits = 99;
            var seed = profile.Contracts.RerollSeed;
            var service = Service(profile, out var store);
            var result = service.RerollContract(profile.Contracts.ActiveContracts[1].InstanceId);
            Assert.True(result.Success, result.Message);
            Assert.Equal(-50, result.CreditsDelta);
            var active = store.Current.Contracts.ActiveContracts;
            Assert.Equal(("kill_any_3", "transmission_1"), (active[0].ContractId, active[2].ContractId));
            Assert.DoesNotContain(active[1].ContractId, new[] { "kill_any_3", "kill_hvt_1", "transmission_1" });
            Assert.NotEqual(seed, store.Current.Contracts.RerollSeed);

            Assert.False(service.RerollContract(active[1].InstanceId).Success); // 49 left
            Assert.Equal(49, store.Current.Credits);
        }

        [Fact]
        public void ARerollWithoutAnAlternativeIsFree()
        {
            _catalog.Contracts.Contracts.RemoveAll(c => !c.ContractId.StartsWith("kill_"));
            _catalog.Contracts.Contracts.RemoveAll(c => c.ContractId == "kill_any_3");
            _catalog.RebuildIndexes();
            var profile = With("kill_scavs_2", "kill_mutants_3", "kill_hvt_1");
            profile.Credits = 100;
            Assert.False(Service(profile, out var store).RerollContract(profile.Contracts.ActiveContracts[0].InstanceId).Success);
            Assert.Equal(100, store.Current.Credits);
        }

        [Fact]
        public void DeliveriesCannotBeFarmedForCreditsWithoutRaiding()
        {
            // Some deliveries pay more than the goods cost, so buying the goods and rerolling must not pay off for ever.
            for (var seed = 0; seed < 20; seed++)
            {
                var profile = Make.NewCampaign(100000);
                profile.Standing = 1;
                profile.Contracts.RerollSeed = seed * 1000;
                var service = Service(profile, out var store);
                service.EnsureContractsPopulated(store.Current);
                for (var step = 0; step < 300; step++)
                {
                    var entry = store.Current.Contracts.ActiveContracts
                        .FirstOrDefault(c => _catalog.FindContract(c.ContractId).Kind == ContractObjectiveKind.DeliverItems && Profit(c) > 0);
                    if (entry == null)
                    {
                        Assert.True(service.RerollContract(store.Current.Contracts.ActiveContracts[step % 3].InstanceId).Success);
                        continue;
                    }
                    var definition = _catalog.FindContract(entry.ContractId);
                    store.Current.Credits -= Price(definition);
                    for (var i = 0; i < definition.TargetCount; i++)
                        Assert.Equal(0, InventoryOperations.AddItem(store.Current.HomeInventory.Stash, Make.Item(definition.TargetItemTypeId), _catalog));
                    Assert.True(service.TurnInContract(entry.InstanceId).Success);
                }
                Assert.True(store.Current.Credits < 100000, $"seed {seed}: {store.Current.Credits}");
            }

            int Price(ContractDefinition d) => _catalog.FindItem(d.TargetItemTypeId).BaseBuyPrice * d.TargetCount;
            int Profit(ContractProgressEntry c) => _catalog.FindContract(c.ContractId).RewardCredits - Price(_catalog.FindContract(c.ContractId));
        }

        [Fact]
        public void OldWoodsContractWaitsForBothStandingAndExtractions()
        {
            var lockedOffered = new HashSet<string>();
            for (var seed = 0; seed < 40; seed++)
            {
                var locked = Make.NewCampaign(0);
                locked.Standing = 3;
                locked.TotalExtractions = 1;
                locked.Contracts.RerollSeed = seed;
                Service(locked, out _).EnsureContractsPopulated(locked);
                lockedOffered.UnionWith(locked.Contracts.ActiveContracts.Select(c => c.ContractId));
            }
            Assert.DoesNotContain("extract_woods_1", lockedOffered);

            var unlockedOffered = new HashSet<string>();
            for (var seed = 0; seed < 80; seed++)
            {
                var unlocked = Make.NewCampaign(0);
                unlocked.Standing = 3;
                unlocked.TotalExtractions = 2;
                unlocked.Contracts.RerollSeed = seed;
                Service(unlocked, out _).EnsureContractsPopulated(unlocked);
                unlockedOffered.UnionWith(unlocked.Contracts.ActiveContracts.Select(c => c.ContractId));
            }
            Assert.Contains("extract_woods_1", unlockedOffered);
        }

        [Fact]
        public void ThePriorityContractAlwaysGetsTheNextFreeSlot()
        {
            for (var seed = 0; seed < 50; seed++)
            {
                var profile = WoodsVeteran();
                profile.Contracts.RerollSeed = seed;
                Service(profile, out _).EnsureContractsPopulated(profile);
                Assert.Equal("gate_woods_hvt", profile.Contracts.ActiveContracts[0].ContractId);
                Assert.DoesNotContain(profile.Contracts.ActiveContracts, c => c.ContractId == "gate_woods_vault");
            }

            // On a full board it waits for the next slot, whether that opens by a turn-in or a reroll.
            foreach (var reroll in new[] { false, true })
            {
                var profile = WoodsVeteran("kill_any_3", "kill_hvt_1", "transmission_1");
                profile.Credits = 50;
                profile.Contracts.ActiveContracts[1].Progress = reroll ? 0 : 1;
                var service = Service(profile, out var store);
                service.EnsureContractsPopulated(profile);
                Assert.DoesNotContain(profile.Contracts.ActiveContracts, c => c.ContractId == "gate_woods_hvt");
                var id = profile.Contracts.ActiveContracts[1].InstanceId;
                Assert.True((reroll ? service.RerollContract(id) : service.TurnInContract(id)).Success);
                Assert.Equal("gate_woods_hvt", store.Current.Contracts.ActiveContracts[1].ContractId);
            }
        }

        [Theory]
        [InlineData(4, 2)]
        [InlineData(5, 1)] // Old Woods itself is still closed
        public void PriorityContractsStillHaveRequirements(int standing, int extractions)
        {
            var profile = WoodsVeteran();
            profile.Standing = standing;
            profile.TotalExtractions = extractions;
            Service(profile, out _).EnsureContractsPopulated(profile);
            Assert.DoesNotContain(profile.Contracts.ActiveContracts, c => _catalog.FindContract(c.ContractId).OneTime);
        }

        [Fact]
        public void PriorityContractsCannotBeRerolled()
        {
            var profile = WoodsVeteran("gate_woods_hvt", "kill_any_3", "kill_hvt_1");
            profile.Credits = 100;
            var result = Service(profile, out var store).RerollContract(profile.Contracts.ActiveContracts[0].InstanceId);
            Assert.False(result.Success);
            Assert.Equal("Priority contracts cannot be rerolled.", result.Message);
            Assert.Equal((100, 1L), (store.Current.Credits, store.Current.CampaignRevision));
        }

        [Fact]
        public void TheGateContractsLeadToChapterTwoOnceEach()
        {
            var profile = WoodsVeteran("gate_woods_hvt", "kill_any_3", "transmission_1");
            profile.UnlockedFlags.Add("zz_other");
            profile.Contracts.ActiveContracts[0].Progress = 1;
            var service = Service(profile, out var store);

            // Reward, key, flag and follow-up contract arrive in one write.
            Assert.True(service.TurnInContract(profile.Contracts.ActiveContracts[0].InstanceId).Success);
            var after = store.Current;
            Assert.Equal((2L, 800, 7), (after.CampaignRevision, after.Credits, after.Standing));
            Assert.Equal(1, InventoryOperations.CountItems(InventoryOperations.EnumerateItems(after.HomeInventory.Stash), "key_outside_doctor_01_rozwalonyDom"));
            Assert.Equal(new[] { "old_woods_alpha_defeated", "zz_other" }, after.UnlockedFlags);
            Assert.Equal("gate_woods_vault", after.Contracts.ActiveContracts[0].ContractId);

            after.Contracts.ActiveContracts[0].Completed = true;
            Assert.True(service.TurnInContract(after.Contracts.ActiveContracts[0].InstanceId).Success);
            after = store.Current;
            Assert.Equal((3L, 2000, 10), (after.CampaignRevision, after.Credits, after.Standing));
            Assert.Equal(new[] { "chapter2_swamp_key", "old_woods_alpha_defeated", "zz_other" }, after.UnlockedFlags);
            Assert.True(SectorUnlockPolicy.IsUnlocked(after, new RaidDefinition { SectorId = "swamp", UnlockRequiredFlags = { "chapter2_swamp_key" } }));

            // The flags decide, not the history, which is trimmed; a leftover copy goes too.
            after.Contracts.CompletedHistory.Clear();
            after.Contracts.ActiveContracts[0] = new ContractProgressEntry { ContractId = "gate_woods_hvt", Completed = true };
            service.EnsureContractsPopulated(after);
            Assert.Equal(3, after.Contracts.ActiveContracts.Count);
            Assert.DoesNotContain(after.Contracts.ActiveContracts, c => _catalog.FindContract(c.ContractId).OneTime);
        }

        private CampaignProfile WoodsVeteran(params string[] contractIds)
        {
            var profile = With(contractIds);
            profile.Standing = 5;
            profile.TotalExtractions = 2;
            return profile;
        }

        private CampaignProfile With(params string[] contractIds)
        {
            var profile = Make.NewCampaign(0);
            foreach (var id in contractIds)
                profile.Contracts.ActiveContracts.Add(new ContractProgressEntry { ContractId = id, Target = _catalog.FindContract(id)?.TargetCount ?? 1 });
            return profile;
        }

        private ContractService Service(CampaignProfile profile, out MemoryStore store)
        {
            store = new MemoryStore(profile);
            return new ContractService(store, _catalog);
        }
    }
}
