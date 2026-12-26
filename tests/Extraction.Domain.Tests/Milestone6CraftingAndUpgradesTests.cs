using System;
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
    public class Milestone6ContentTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void AllRecipesAreSafeToSellInto()
        {
            Assert.Equal(21, _catalog.Recipes.Recipes.Count);
            var issues = EconomyCalculator.ValidateNoArbitrage(_catalog);
            Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues.Select(i => i.Rule + ": " + i.Detail)));
        }

        [Theory]
        [InlineData("brokenGlass", 0, 0, "bottle 1")]
        [InlineData("chainTrap", 1, 0, "junk 2")]
        [InlineData("beartrap", 1, 0, "junk 3")]
        [InlineData("weapon_pistol_01_pellet", 1, 1, "junk 4, wire 1, wood 5")]
        [InlineData("lantern", 2, 0, "gasoline 0.2, rag 1, bottle 1")]
        [InlineData("shovel", 2, 0, "shovel_edge 1, stick 1, tape 1")]
        [InlineData("weapon_rifle_01_pellet", 2, 1, "weapon_pistol_01_pellet 1, wire 3, wood 20, junk 4")]
        [InlineData("weapon_shotgun_03_singleShot", 2, 1, "firecraft_weaponParts 1, firecraft_longBarrel 1, tape 1")]
        [InlineData("axe", 3, 0, "axe_edge 1, stick 1, tape 5")]
        [InlineData("weapon_pistol_02_semi", 3, 8, "firecraft_weaponParts 1, firecraft_handgunFrame 1, tape 1")]
        [InlineData("weapon_shotgun_01_breakAction_Double", 3, 2, "firecraft_weaponParts 1, firecraft_longBarrel 2, tape 2")]
        [InlineData("weapon_shotgun_02_pumpAction", 3, 8, "firecraft_weaponParts 3, firecraft_longBarrel 1, tape 1, firecraft_tubularMagazine 1")]
        [InlineData("weapon_rifle_02_boltAction", 3, 1, "firecraft_weaponParts 1, firecraft_longBarrel 1, firecraft_boltHandle 1")]
        public void NewRecipesMatchTheNativeOnes(string output, int level, int ammo, string ingredients)
        {
            var recipe = Assert.Single(_catalog.Recipes.Recipes, r => r.OutputTypeId == output);
            Assert.Equal((1, level, level > 0, ammo), (recipe.OutputAmount, recipe.WorkbenchLevel, recipe.RequiresWorkbench, recipe.InitialAmmo));
            Assert.Equal(ingredients, string.Join(", ", recipe.Ingredients.Select(i => FormattableString.Invariant($"{i.TypeId} {i.Amount * i.DurabilityFraction:0.###}"))));
            Assert.Empty(recipe.SecondaryOutputs);
        }

        [Fact]
        public void CraftedFirearmsComeWithAFullMagazine()
        {
            var firearms = _catalog.Recipes.Recipes.Where(r => _catalog.FindItem(r.OutputTypeId).HasAmmo).ToList();
            Assert.Equal(7, firearms.Count);
            Assert.All(firearms, r => Assert.Equal(_catalog.FindItem(r.OutputTypeId).MaxAmmo, r.InitialAmmo));
            Assert.Equal(1, _catalog.FindItem("weapon_rifle_02_boltAction").MaxAmmo);
        }

        [Fact]
        public void NoLootedFirearmHoldsMoreThanItsMagazine()
        {
            foreach (var entry in _catalog.Loot.Tiers.SelectMany(t => t.Entries).Where(e => _catalog.FindItem(e.TypeId).HasAmmo))
                Assert.True(entry.MaxAmmo <= _catalog.FindItem(entry.TypeId).MaxAmmo, entry.TypeId);
        }

        [Theory]
        [InlineData("lantern", "light", 120, 44)]
        [InlineData("firecraft_longBarrel", "valuable", 520, 265)]
        [InlineData("firecraft_tubularMagazine", "valuable", 580, 295)]
        [InlineData("firecraft_boltHandle", "valuable", 600, 305)]
        public void NewItemsAreInTheCatalog(string typeId, string category, int buy, int sell)
        {
            var item = _catalog.FindItem(typeId);
            Assert.NotNull(item);
            Assert.Equal((category, buy, sell, 1, true), (item.Category, item.BaseBuyPrice, item.BaseSellPrice, item.MaxStack, item.Sellable));
            Assert.Equal(typeId != "lantern", item.IgnoreDurabilityInValue);
            if (typeId == "lantern")
                Assert.Equal(1200f, item.NominalDurability);
        }

        [Theory]
        [InlineData("stick", "meadow_standard 8, forest_standard 8")]
        [InlineData("lantern", "meadow_high_value 6, forest_high_value 6")]
        [InlineData("firecraft_longBarrel", "forest_high_value 9, woods_standard 7, woods_high_value 12, transmission_cache 12, hvt_jackpot 12, vault_woods 12, field_stash_forest 9, field_stash_woods 10, swamp_high_value 10, field_stash_swamp 9")]
        [InlineData("firecraft_tubularMagazine", "woods_high_value 8, transmission_cache 8, hvt_jackpot 8, vault_woods 8, field_stash_woods 6, swamp_high_value 8, field_stash_swamp 7")]
        [InlineData("firecraft_boltHandle", "woods_high_value 8, transmission_cache 8, hvt_jackpot 8, vault_woods 8, field_stash_woods 6, swamp_high_value 8, field_stash_swamp 7")]
        public void NewLootAppearsOnlyInItsTiers(string typeId, string tiers)
        {
            Assert.Equal(tiers, string.Join(", ", _catalog.Loot.Tiers
                .SelectMany(t => t.Entries.Where(e => e.TypeId == typeId).Select(e => t.TierId + " " + e.Weight))));
        }

        [Fact]
        public void PiotrekSellsSticks()
        {
            var offer = Assert.Single(_catalog.FindMerchant("piotrek").Offers, o => o.TypeId == "stick");
            Assert.Equal((0, 1, 18), (offer.MinStanding, offer.BundleAmount, EconomyCalculator.GetBuyPrice(offer, _catalog)));
        }
    }

    public class PoweredWeaponUpgradeTests
    {
        private readonly ContentCatalog _catalog = Content.Load();
        private readonly MemoryStore _store;

        public PoweredWeaponUpgradeTests()
        {
            var profile = Make.NewCampaign(500);
            profile.Hideout.GeneratorOn = true;
            profile.Upgrades.WorkbenchLevel = 2;
            _store = new MemoryStore(profile);
            Put(Home.PlayerInventory, 0, Make.Item("nail", 20));
            Put(Home.Stash, 0, Make.Item("tape", 3));
        }

        private CampaignProfile Profile => _store.Current;
        private HomeInventorySnapshot Home => _store.Current.HomeInventory;
        private HideoutActionService Service => new HideoutActionService(_store, _catalog, new GeneratorFuelService(), new OvenPerkService());

        [Theory]
        [InlineData(0, 0)]
        [InlineData(1, 0)]
        [InlineData(2, 1)]
        [InlineData(3, 2)]
        public void SlotsGrowWithTheWorkbench(int level, int slots)
        {
            Assert.Equal(slots, HideoutActionService.GetMeleeUpgradeSlots(level));
        }

        [Fact]
        public void AnUpgradeSavesFuelMaterialsAndWeaponInOneWrite()
        {
            var shovel = Weapon("shovel", 37f);
            shovel.Modifiers.Add(new SerializedModifier { Type = 2, Strength = 1.5f });
            var before = JsonConvert.SerializeObject(Home);
            var spec = Spec(shovel, "spikes", ("nail", 5, 1f), ("tape", 1, 1f));

            var quote = Service.QuotePoweredWeaponUpgrade(Profile, Home, spec);
            Assert.True(quote.Allowed, quote.RefusalReason);
            Assert.Equal((HideoutActionKind.PoweredWeaponUpgrade, 4, 4, -4, 1L), (quote.Action, quote.BaseFuelCost, quote.ResolvedFuelCost, quote.FuelDelta, quote.CampaignRevision));
            Assert.Equal(new[] { ("nail", -5, 1f, 0f), ("tape", -1, 1f, 0f) },
                quote.MaterialDeltas.Select(d => (d.TypeId, d.Amount, d.DurabilityFraction, d.NativeDurabilityDelta)));
            Assert.Equal((before, 1L), (JsonConvert.SerializeObject(Home), Profile.CampaignRevision)); // quoting changes nothing

            var live = Home;
            var fuel = Profile.Hideout.GeneratorFuelUnits;
            var result = Service.ExecutePoweredWeaponUpgrade(live, spec);
            Assert.True(result.Success, result.Feedback);
            Assert.Equal((2L, -4, "Upgraded Shovel.", true), (result.CommittedRevision, result.FuelDelta, result.Feedback, result.RequiresInventoryRefresh));
            Assert.Equal((2L, fuel - 4), (Profile.CampaignRevision, Profile.Hideout.GeneratorFuelUnits));
            Assert.Equal((15, 2), (Count("nail"), Count("tape")));
            Assert.Equal(before, JsonConvert.SerializeObject(live)); // the caller's snapshot is left alone

            var slot = Assert.Single(Home.Hotbar.Slots);
            Assert.Equal((0, shovel.InstanceId, 37f), (slot.Index, slot.Item.InstanceId, slot.Item.Durability));
            Assert.Equal(new[] { "spikes" }, slot.Item.UpgradeIds);
            Assert.Single(slot.Item.Modifiers);
        }

        [Fact]
        public void TierOneCannotUpgrade()
        {
            Profile.Upgrades.WorkbenchLevel = 1;
            Refused(Spec(Weapon(), "spikes"), "Weapon upgrades need workbench tier 2.");
        }

        [Theory]
        [InlineData(2, 1)]
        [InlineData(3, 2)]
        public void EachTierFillsItsSlotsAndNoMore(int level, int slots)
        {
            Profile.Upgrades.WorkbenchLevel = level;
            var knife = Weapon("knife");
            for (var i = 0; i < slots; i++)
                Assert.True(Service.ExecutePoweredWeaponUpgrade(Home, Spec(knife, "upgrade" + i)).Success);
            Assert.Equal(slots, Assert.Single(Home.Hotbar.Slots).Item.UpgradeIds.Count);
            Refused(Spec(knife, "one_too_many"), "No upgrade slots left on this weapon.");
        }

        [Theory]
        [InlineData(2)] // the duplicate is named even when the slots are full as well
        [InlineData(3)]
        public void AnUpgradeCannotBeInstalledTwice(int level)
        {
            Profile.Upgrades.WorkbenchLevel = level;
            var knife = Weapon("knife");
            knife.UpgradeIds.Add("spikes");
            Refused(Spec(knife, "spikes"), "That upgrade is already installed.");
        }

        [Theory]
        [InlineData("weapon_pistol_02_semi")]
        [InlineData("flashlight")]
        [InlineData("not_in_catalog")]
        public void OnlyMeleeWeaponsCanBeUpgraded(string typeId)
        {
            Refused(Spec(Weapon(typeId), "spikes"), "Only melee weapons can be upgraded.");
        }

        [Fact]
        public void IssuedWeaponsAndBlueprintsCannotBeUpgraded()
        {
            var weapon = Weapon();
            weapon.Origin = ItemOrigin.IssuedRecovery;
            Refused(Spec(weapon, "spikes"), "Issued recovery gear cannot be upgraded.");
            weapon.Origin = ItemOrigin.Standard;
            weapon.IsRecipe = true;
            Refused(Spec(weapon, "spikes"), "That cannot be upgraded.");
        }

        [Fact]
        public void IssuedMaterialsAreNotUsed()
        {
            foreach (var slot in Home.PlayerInventory.Slots)
                slot.Item.Origin = ItemOrigin.IssuedRecovery;
            Refused(Spec(Weapon(), "spikes"), "Not enough Nails of your own.");
        }

        [Fact]
        public void TheWeaponIsNeverItsOwnMaterial()
        {
            var stick = Weapon("stick");
            var spec = Spec(stick, "spikes", ("stick", 1, 1f));
            Refused(spec, "Not enough Wooden Stick of your own.");

            Put(Home.Stash, 1, Make.Item("stick"));
            Assert.True(Service.ExecutePoweredWeaponUpgrade(Home, spec).Success);
            Assert.Equal(1, Count("stick"));
            Assert.Equal((stick.InstanceId, "spikes"), (Home.Hotbar.Slots[0].Item.InstanceId, Home.Hotbar.Slots[0].Item.UpgradeIds.Single()));
        }

        [Fact]
        public void PartialMaterialsAreDrained()
        {
            Put(Home.Stash, 1, Make.Item("gasoline"));
            var spec = Spec(Weapon(), "oiled", ("gasoline", 1, 0.25f));
            Assert.Equal(-50f, Assert.Single(Service.QuotePoweredWeaponUpgrade(Profile, Home, spec).MaterialDeltas).NativeDurabilityDelta, 3);
            Assert.True(Service.ExecutePoweredWeaponUpgrade(Home, spec).Success);
            Assert.Equal(150f, Home.Stash.Slots.Single(s => s.Item.TypeId == "gasoline").Item.Durability, 3);
        }

        [Fact]
        public void TheGeneratorHasToRunWithEnoughFuel()
        {
            var spec = Spec(Weapon(), "spikes");
            Profile.Hideout.GeneratorOn = false;
            Refused(spec, "The generator is off.");
            Profile.Hideout.GeneratorOn = true;
            Profile.Hideout.GeneratorFuelUnits = 3;
            Refused(spec, "Not enough generator fuel: 4 needed, 3 available.");

            Profile.Hideout.PerkRanks["engineer"] = 1; // 25% off: 3 are enough, and empty the tank
            var result = Service.ExecutePoweredWeaponUpgrade(Home, spec);
            Assert.True(result.Success, result.Feedback);
            Assert.Equal((-3, 0, false), (result.FuelDelta, Profile.Hideout.GeneratorFuelUnits, Profile.Hideout.GeneratorOn));
        }

        [Fact]
        public void MalformedRequestsAreRefused()
        {
            const string reason = "That upgrade cannot be installed here.";
            var weapon = Weapon();
            Refused(null, reason);
            Refused(Spec(weapon, ""), reason);
            Refused(new PoweredWeaponUpgradeSpec { Target = Ref(weapon), UpgradeId = "spikes" }, reason);
            Refused(new PoweredWeaponUpgradeSpec { Target = Ref(weapon), UpgradeId = "spikes", Ingredients = null }, reason);
            Refused(new PoweredWeaponUpgradeSpec { Target = Ref(weapon), UpgradeId = "spikes", Ingredients = { null } }, reason);
            Refused(Spec(weapon, "spikes", ("nail", 0, 1f)), reason);
            Refused(Spec(weapon, "spikes", ("nail", 1, 0f)), reason);
            Refused(Spec(weapon, "spikes", ("not_in_catalog", 1, 1f)), reason);

            var spec = Spec(weapon, "spikes");
            spec.Target = null;
            Refused(spec, "No item was selected.");
            spec.Target = Ref(Make.Item("shovel"));
            Refused(spec, "That item is no longer there.");
            Assert.False(Service.QuotePoweredWeaponUpgrade(null, null, spec).Allowed);
            Assert.False(Service.ExecutePoweredWeaponUpgrade(null, spec).Success);
        }

        [Fact]
        public void TheHideoutIsClosedDuringARaid()
        {
            var spec = Spec(Weapon(), "spikes");
            Profile.ActiveRun = new ActiveRunLedger();
            Refused(spec, "The hideout is closed while a raid or siege is unresolved.");
        }

        /// <summary>Quote and execution refuse for the same reason, and nothing is saved.</summary>
        private void Refused(PoweredWeaponUpgradeSpec spec, string reason)
        {
            var before = JsonConvert.SerializeObject(Profile);
            var quote = Service.QuotePoweredWeaponUpgrade(Profile, Home, spec);
            var result = Service.ExecutePoweredWeaponUpgrade(Home, spec);
            Assert.Equal((false, reason), (quote.Allowed, quote.RefusalReason));
            Assert.Equal((false, reason, 0), (result.Success, result.Feedback, result.FuelDelta));
            Assert.Equal(before, JsonConvert.SerializeObject(Profile));
        }

        private int Count(string typeId) => InventoryOperations.CountItems(InventoryOperations.EnumerateItems(Home), typeId);

        private SerializedItem Weapon(string typeId = "shovel", float durability = 60f) => Put(Home.Hotbar, 0, Make.Item(typeId, durability: durability));

        private static SerializedItem Put(SerializedInventory inventory, int slot, SerializedItem item)
        {
            InventoryOperations.SetSlot(inventory, slot, item);
            return item;
        }

        private static NativeItemReference Ref(SerializedItem item)
            => new NativeItemReference { ContainerKind = "hotbar", SlotIndex = 0, InstanceId = item.InstanceId, TypeId = item.TypeId };

        /// <summary>Costs five nails unless told otherwise.</summary>
        private static PoweredWeaponUpgradeSpec Spec(SerializedItem target, string upgradeId, params (string Type, int Amount, float Fraction)[] ingredients)
        {
            if (ingredients.Length == 0)
                ingredients = new[] { ("nail", 5, 1f) };
            return new PoweredWeaponUpgradeSpec
            {
                Target = Ref(target),
                UpgradeId = upgradeId,
                UpgradeDisplayName = upgradeId,
                Ingredients = ingredients.Select(i => new RecipeIngredientSpec { TypeId = i.Type, Amount = i.Amount, DurabilityFraction = i.Fraction }).ToList()
            };
        }
    }
}
