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
}
