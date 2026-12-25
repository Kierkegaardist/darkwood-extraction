using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using Xunit;

namespace DarkwoodExtraction.Domain.Tests
{
    public class ContentCatalogLoaderTests
    {
        [Fact]
        public void RealContentLoads()
        {
            var catalog = Content.Load();
            Assert.NotNull(catalog.FindItem("plank_nails"));
            Assert.Equal(24, catalog.Balance.StashCapacity);
            Assert.NotEmpty(catalog.Loot.Tiers);
        }

        [Fact]
        public void JsonListsReplaceModelDefaultsInsteadOfAppending()
        {
            Assert.Equal(new[] { "DogMutated", "ChomperRed" }, Content.Load().FindRaid("silent_forest").LastTransmissionGuards);
        }

        [Theory]
        [InlineData("items.json")]
        [InlineData("traders.json")]
        [InlineData("recipes_whitelist.json")]
        [InlineData("loot.json")]
        [InlineData("raids.json")]
        [InlineData("balance.json")]
        public void MissingOrMalformedFilesAreNamedInTheError(string fileName)
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwx-content-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                foreach (var file in Directory.GetFiles(Content.Directory, "*.json"))
                    File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));

                foreach (var bad in new[] { "{ \"version\": ", "", "{}" })
                {
                    File.WriteAllText(Path.Combine(dir, fileName), bad);
                    Assert.Contains(fileName, Assert.Throws<InvalidDataException>(() => ContentCatalogLoader.LoadFromDirectory(dir)).Message);
                }
                File.Delete(Path.Combine(dir, fileName));
                Assert.Contains(fileName, Assert.Throws<FileNotFoundException>(() => ContentCatalogLoader.LoadFromDirectory(dir)).Message);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }

    public class EconomyTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void RealContentHasNoArbitrageAndNoUnknownIds()
        {
            var issues = EconomyCalculator.ValidateNoArbitrage(_catalog);
            Assert.True(issues.Count == 0, string.Join(Environment.NewLine, issues));
        }

        [Fact]
        public void WhitelistedRecipesMatchTheNativeOnes()
        {
            Assert.DoesNotContain(_catalog.Recipes.Recipes, r => r.OutputTypeId == "fabric"); // not craftable in the game
            Assert.Equal("wood 2, nail 10", Describe("plank_nails"));
            Assert.Equal("wood 1, rag 1, matchstick 1", Describe("torch"));
            Assert.Equal("bottle 1, gasoline 1, rag 1, matchstick 1", Describe("molotov"));
            var bottle = Assert.Single(Recipe("bandages_alcohol").SecondaryOutputs);
            Assert.Equal(("bottle", 1), (bottle.TypeId, bottle.Amount));

            string Describe(string typeId) => string.Join(", ", Recipe(typeId).Ingredients.Select(i => $"{i.TypeId} {i.Amount}"));
        }

        [Fact]
        public void MatchsticksAreSoldAndFound()
        {
            Assert.Equal(50, _catalog.FindItem("matchstick").MaxStack);
            foreach (var offers in new[] { _catalog.Trader.Offers, _catalog.FindMerchant("trader").Offers, _catalog.FindMerchant("piotrek").Offers })
            {
                var offer = Assert.Single(offers, o => o.TypeId == "matchstick");
                Assert.Equal((0, 3, 15), (offer.MinStanding, offer.BundleAmount, EconomyCalculator.GetBuyPrice(offer, _catalog)));
            }
            foreach (var tier in new[] { "meadow_standard", "forest_standard", "woods_standard", "scav_drop" })
            {
                var entry = Assert.Single(_catalog.Loot.Tiers.Single(t => t.TierId == tier).Entries, e => e.TypeId == "matchstick");
                Assert.Equal((11, 1, 3), (entry.Weight, entry.MinAmount, entry.MaxAmount));
            }
        }

        [Theory]
        [InlineData(10f, 2)]
        [InlineData(50f, 12)]
        [InlineData(100f, 24)]
        [InlineData(-1f, 24)] // full
        public void GasolineSellsForTheFuelThatIsLeft(float durability, int value)
        {
            Assert.Equal(value, Sell(Make.Item("gasoline", durability: durability)));
        }

        [Fact]
        public void EveryRealRecipeLosesMoneyWhenItsIngredientsAreBought()
        {
            foreach (var recipe in _catalog.Recipes.Recipes)
                Assert.True(EconomyCalculator.GetRecipeProfit(recipe, _catalog) < 0, recipe.OutputTypeId);
        }

        [Fact]
        public void BuyingThenSellingEveryRealOfferLosesMoney()
        {
            foreach (var offer in _catalog.Trader.Offers)
            {
                var item = EconomyCalculator.CreateOfferedItem(offer, 1);
                Assert.True(EconomyCalculator.GetStackSellValue(item, _catalog) < EconomyCalculator.GetBuyPrice(offer, _catalog), offer.TypeId);
            }
        }

        [Fact]
        public void SellValueScalesWithDurabilityAndAddsLoadedAmmo()
        {
            Assert.Equal(70, Sell(Make.Item("shovel")));
            Assert.Equal(70, Sell(Make.Item("shovel", durability: 100f)));
            Assert.Equal(70, Sell(Make.Item("shovel", durability: 500f)));
            Assert.Equal(23, Sell(Make.Item("shovel", durability: 34f))); // 23.8 rounds down
            Assert.Equal(0, Sell(Make.Item("shovel", durability: 0f)));
            Assert.Equal(240 + 56, Sell(Make.Item("weapon_shotgun_01_breakAction_Double", ammo: 2)));
            Assert.Equal(120 + 28, Sell(Make.Item("weapon_shotgun_01_breakAction_Double", durability: 50f, ammo: 1)));
            Assert.Equal(16, Sell(Make.Item("bandages", durability: 1f))); // ignores durability
        }

        [Fact]
        public void AmmoBeyondTheMagazineOrOnUnloadableItemsIsWorthNothing()
        {
            Assert.Equal(145 + 28, Sell(Make.Item("weapon_shotgun_03_singleShot", ammo: 999)));
            Assert.Equal(9, Sell(Make.Item("rag", ammo: 999)));
        }

        [Fact]
        public void WorthlessItemsSellForZero()
        {
            Assert.Equal(0, Sell(null));
            Assert.Equal(0, Sell(Make.Item("not_in_catalog")));
            Assert.Equal(0, Sell(Make.Item("shovel", origin: ItemOrigin.IssuedRecovery)));
            _catalog.FindItem("shovel").Sellable = false;
            Assert.Equal(0, Sell(Make.Item("shovel")));
        }

        [Fact]
        public void SellMultiplierApplies()
        {
            _catalog.Trader.DefaultSellMultiplier = 0.5f;
            Assert.Equal(35, Sell(Make.Item("shovel")));
        }

        [Fact]
        public void BuyPriceUsesOverrideOrBundledBasePrice()
        {
            Assert.Equal(20, EconomyCalculator.GetBuyPrice(new TraderOfferEntry { TypeId = "nail", BundleAmount = 2, BuyPriceOverride = 20 }, _catalog));
            Assert.Equal(60, EconomyCalculator.GetBuyPrice(new TraderOfferEntry { TypeId = "rag", BundleAmount = 3 }, _catalog));
        }

        [Fact]
        public void LiquidatableValueCoversAllThreeInventoriesButNotIssuedItems()
        {
            var home = new HomeInventorySnapshot();
            InventoryOperations.AddItem(home.Stash, Make.Item("rag", 2), _catalog);
            InventoryOperations.AddItem(home.PlayerInventory, Make.Item("wood"), _catalog);
            InventoryOperations.AddItem(home.Hotbar, Make.Item("knife"), _catalog);
            InventoryOperations.AddItem(home.Hotbar, Make.Item("torch", origin: ItemOrigin.IssuedRecovery), _catalog);
            Assert.Equal(18 + 6 + 42, EconomyCalculator.ComputeLiquidatableValue(home, _catalog));
        }

        // The validator has to catch exploits, not merely stay quiet on good content.

        [Fact]
        public void DetectsDirectResale()
        {
            Offer("knife").BuyPriceOverride = 44; // the Wolfman pays 48
            AssertIssue("DirectResale", 4);
        }

        [Fact]
        public void DetectsResaleOfInitialAmmo()
        {
            var offer = Offer("weapon_shotgun_01_breakAction_Double");
            offer.BuyPriceOverride = 300;
            offer.InitialAmmo = 2;
            AssertIssue("DirectResale", 40); // 340 loaded, with the specialty bonus
        }

        [Fact]
        public void DetectsRepairResale()
        {
            var offer = Offer("shovel");
            offer.BuyPriceOverride = 60;
            offer.InitialDurability = 50f; // sells for 40 as bought and 80 repaired
            AssertIssue("RepairResale", 20);
        }

        [Fact]
        public void DetectsBundleResale()
        {
            Offer("nail").BundleAmount = 6; // still 20 credits, sells for 24
            AssertIssue("DirectResale", 4);
        }

        [Fact]
        public void DetectsRecipeResale()
        {
            _catalog.FindItem("bandages").BaseSellPrice = 41;
            Assert.Contains(Rules(), r => r == "RecipeResale");
        }

        [Fact]
        public void DetectsProfitThroughAMultiStepChain()
        {
            // rag -> bandages -> bandages_alcohol: 40 + 55 = 95 to make, but bandages alone cost only 35.
            Recipe("bandages").OutputAmount = 4; // 10 each, below the shop's 35
            _catalog.FindItem("bandages").BaseSellPrice = 5;
            _catalog.FindItem("bandages_alcohol").BaseSellPrice = 70; // 70 > 10 + 55, but < 35 + 55
            Assert.Contains(Rules(), r => r == "ChainResale");
            Assert.DoesNotContain(Rules(), r => r == "RecipeResale");
        }

        [Fact]
        public void DetectsProfitFromSecondaryOutputs()
        {
            Recipe("torch").SecondaryOutputs.Add(new RecipeOutputSpec { TypeId = "toolbox" });
            Assert.Contains(Rules(), r => r == "RecipeResale");
        }

        [Fact]
        public void DetectsSecondaryOutputsThatOnlyPayOffAfterMoreCrafting()
        {
            _catalog.Items.Items.Add(new ItemCatalogEntry { TypeId = "slag", BaseSellPrice = 0 });
            _catalog.RebuildIndexes();
            Recipe("torch").SecondaryOutputs.Add(new RecipeOutputSpec { TypeId = "slag" });
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "toolbox",
                Ingredients = { new RecipeIngredientSpec { TypeId = "slag" } }
            });
            Assert.Contains(Rules(), r => r == "ChainResale");
        }

        [Fact]
        public void DetectsCraftedFirearmsArrivingLoaded()
        {
            // 260 of ingredients; the pistol sells for 218 empty and 384 with the magazine native crafting puts in.
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "weapon_pistol_02_semi",
                Ingredients = { new RecipeIngredientSpec { TypeId = "axe" } }
            });
            AssertIssue("RecipeResale", 124);
        }

        [Fact]
        public void DetectsCheapRecipesThatConsumeOnlyPartOfAnIngredient()
        {
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "knife",
                Ingredients = { new RecipeIngredientSpec { TypeId = "shovel", DurabilityFraction = 0.2f } } // 30 credits
            });
            AssertIssue("RecipeResale", 18);
        }

        [Fact]
        public void DetectsSelfFeedingRecipes()
        {
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "rag",
                OutputAmount = 3,
                Ingredients = { new RecipeIngredientSpec { TypeId = "fabric" } }
            });
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "fabric",
                Ingredients = { new RecipeIngredientSpec { TypeId = "rag" } }
            });
            Assert.Contains(Rules(), r => r == "RecipeCycle");
        }

        [Fact]
        public void ApprovedProgressionRewardsAreStillChecked()
        {
            _catalog.FindItem("bandages").BaseSellPrice = 41;
            Recipe("bandages").ExplicitlyApprovedProgressionReward = true;
            Assert.Contains(Rules(), r => r == "RecipeResale");
        }

        [Fact]
        public void UnbuyableIngredientsAreNotArbitrage()
        {
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "axe",
                Ingredients = { new RecipeIngredientSpec { TypeId = "axe_edge" } }
            });
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void DetectsUnknownIdsInEveryFile()
        {
            Offer("knife").TypeId = "bad_offer";
            Recipe("torch").Ingredients[0].TypeId = "bad_ingredient";
            Recipe("torch").SecondaryOutputs.Add(new RecipeOutputSpec { TypeId = "bad_secondary" });
            _catalog.Loot.Tiers[0].Entries[0].TypeId = "bad_loot";
            _catalog.Balance.RecoveryKit[0].TypeId = "bad_kit";
            _catalog.Balance.StarterStash[0].TypeId = "bad_stash";
            var details = string.Join("|", EconomyCalculator.ValidateNoArbitrage(_catalog).Where(i => i.Rule == "ItemId").Select(i => i.Detail));
            foreach (var id in new[] { "bad_offer", "bad_ingredient", "bad_secondary", "bad_loot", "bad_kit", "bad_stash" })
                Assert.Contains(id, details);
        }

        private int Sell(SerializedItem item) => EconomyCalculator.GetUnitSellValue(item, _catalog);
        private TraderOfferEntry Offer(string typeId) => _catalog.Trader.Offers.Single(o => o.TypeId == typeId);
        private RecipeWhitelistEntry Recipe(string typeId) => _catalog.Recipes.Recipes.Single(r => r.OutputTypeId == typeId);
        private List<string> Rules() => EconomyCalculator.ValidateNoArbitrage(_catalog).Select(i => i.Rule).ToList();

        private void AssertIssue(string rule, float profit)
        {
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule);
            Assert.Equal(profit, issue.NetProfit, 3);
        }
    }
}
