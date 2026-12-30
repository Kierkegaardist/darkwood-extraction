using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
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
            Assert.Equal(44, catalog.Balance.StashCapacity);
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
            Assert.Equal(new[]
            {
                "wood 1, rag 1, alcohol 1, matchstick 1 | bottle 1",
                "wood 1, rag 1, gasoline 0.3, matchstick 1 | "
            }, Variants("torch"));
            Assert.Equal(new[]
            {
                "alcohol 1, rag 1, matchstick 1 | ",
                "bottle 1, gasoline 0.5, rag 1, matchstick 1 | "
            }, Variants("molotov"));
            var bottle = Assert.Single(Recipe("bandages_alcohol").SecondaryOutputs);
            Assert.Equal(("bottle", 1), (bottle.TypeId, bottle.Amount));

            IEnumerable<string> Variants(string typeId) => _catalog.Recipes.Recipes.Where(r => r.OutputTypeId == typeId)
                .Select(r => string.Join(", ", r.Ingredients.Select(i => FormattableString.Invariant($"{i.TypeId} {i.Amount * i.DurabilityFraction:0.###}")))
                    + " | " + string.Join(", ", r.SecondaryOutputs.Select(o => $"{o.TypeId} {o.Amount}")));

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
        [InlineData("junk", 28, 11, 5)]
        [InlineData("beartrap", 115, 52, 1)]
        [InlineData("chainTrap", 90, 40, 1)]
        [InlineData("brokenGlass", 28, 12, 1)]
        public void TrapsAndScrapAreSoldAndFound(string typeId, int buy, int sell, int maxStack)
        {
            var entry = _catalog.FindItem(typeId);
            Assert.NotNull(entry);
            Assert.Equal((buy, sell, maxStack, true), (entry.BaseBuyPrice, entry.BaseSellPrice, entry.MaxStack, entry.Sellable));
            Assert.Contains(_catalog.Merchants.Merchants, m => m.Offers.Any(o => o.TypeId == typeId));
            Assert.Contains(_catalog.Loot.Tiers, t => t.Entries.Any(e => e.TypeId == typeId && e.Weight > 0 && e.MaxAmount > 0));
            Assert.DoesNotContain(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Detail.Contains(typeId));
        }

        [Fact]
        public void SalvageIsWorthLessThanWhatWasBuilt()
        {
            // Written out independently of the validator.
            Assert.True(2 * Best("nail") < Cheapest("wood") + 3 * Cheapest("nail"));
            Assert.True(2 * Best("junk") < Cheapest("beartrap"));
            Assert.True(2 * Best("junk") < Cheapest("chainTrap"));
            Assert.True(Best("chainTrap") < Cheapest("beartrap")); // the scrap can be made into a chain trap
            Assert.True(Best("chainTrap") < Cheapest("chainTrap"));
            Assert.True(Best("brokenGlass") < Cheapest("brokenGlass"));

            int Best(string typeId) => EconomyCalculator.GetBestSellPrice(Make.Item(typeId), _catalog);
            double Cheapest(string typeId) => _catalog.Merchants.Merchants.SelectMany(m => m.Offers).Concat(_catalog.Trader.Offers)
                .Where(o => o.TypeId == typeId).Min(o => EconomyCalculator.GetBuyPrice(o, _catalog) / (double)o.BundleAmount);
        }

        [Fact]
        public void DetectsProfitFromDismantledBarricades()
        {
            _catalog.FindItem("nail").BaseSellPrice = 60; // 2 nails alone return more than what was spent
            Assert.Contains(Rules(), r => r == "BarricadeSalvage");
        }

        [Theory]
        [InlineData("beartrap")]
        [InlineData("chainTrap")]
        public void DetectsProfitFromDisarmedTraps(string typeId)
        {
            // Two scrap bring in more made into a chain trap (46) than sold as they are (24).
            var scrap = EconomyCalculator.GetBestSellPrice(Make.Item("chainTrap"), _catalog);
            Assert.Equal(46, scrap);
            var offer = _catalog.Merchants.Merchants.SelectMany(m => m.Offers).First(o => o.TypeId == typeId);
            offer.BuyPriceOverride = scrap + 1;
            Assert.DoesNotContain(Rules(), r => r == "TrapSalvage");
            offer.BuyPriceOverride = scrap; // breaking even at a single merchant is a violation
            Assert.Contains(typeId, Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "TrapSalvage").Detail);
        }

        [Fact]
        public void DetectsProfitFromPickedUpGlass()
        {
            _catalog.FindItem("brokenGlass").BaseSellPrice = 28;
            Assert.Contains(Rules(), r => r == "TrapSalvage");
        }

        [Theory]
        [InlineData(20f, 5)]
        [InlineData(100f, 26)]
        [InlineData(200f, 52)]
        [InlineData(-1f, 52)] // full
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
            Assert.Equal(155, Sell(Make.Item("shovel")));
            Assert.Equal(155, Sell(Make.Item("shovel", durability: 1000f)));
            Assert.Equal(155, Sell(Make.Item("shovel", durability: 5000f)));
            Assert.Equal(52, Sell(Make.Item("shovel", durability: 340f))); // 52.7 rounds down
            Assert.Equal(0, Sell(Make.Item("shovel", durability: 0f)));
            Assert.Equal(540 + 60, Sell(Make.Item("weapon_shotgun_01_breakAction_Double", ammo: 2)));
            Assert.Equal(270 + 30, Sell(Make.Item("weapon_shotgun_01_breakAction_Double", durability: 50f, ammo: 1)));
            Assert.Equal(20, Sell(Make.Item("bandages", durability: 1f))); // ignores durability
        }

        [Fact]
        public void AmmoBeyondTheMagazineOrOnUnloadableItemsIsWorthNothing()
        {
            Assert.Equal(320 + 30, Sell(Make.Item("weapon_shotgun_03_singleShot", ammo: 999)));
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
            Assert.Equal(77, Sell(Make.Item("shovel")));
        }

        [Fact]
        public void BuyPriceUsesOverrideOrBundledBasePrice()
        {
            Assert.Equal(20, EconomyCalculator.GetBuyPrice(new TraderOfferEntry { TypeId = "nail", BundleAmount = 2, BuyPriceOverride = 20 }, _catalog));
            Assert.Equal(66, EconomyCalculator.GetBuyPrice(new TraderOfferEntry { TypeId = "rag", BundleAmount = 3 }, _catalog));
        }

        [Fact]
        public void LiquidatableValueCoversAllThreeInventoriesButNotIssuedItems()
        {
            var home = new HomeInventorySnapshot();
            InventoryOperations.AddItem(home.Stash, Make.Item("rag", 2), _catalog);
            InventoryOperations.AddItem(home.PlayerInventory, Make.Item("wood"), _catalog);
            InventoryOperations.AddItem(home.Hotbar, Make.Item("knife"), _catalog);
            InventoryOperations.AddItem(home.Hotbar, Make.Item("torch", origin: ItemOrigin.IssuedRecovery), _catalog);
            Assert.Equal(18 + 7 + 80, EconomyCalculator.ComputeLiquidatableValue(home, _catalog));
        }

        // The validator has to catch exploits, not merely stay quiet on good content.

        [Fact]
        public void DetectsDirectResale()
        {
            Offer("knife").BuyPriceOverride = 88; // the Wolfman pays 92
            AssertIssue("DirectResale", 4);
        }

        [Fact]
        public void DetectsResaleOfInitialAmmo()
        {
            var offer = Offer("weapon_shotgun_01_breakAction_Double");
            offer.BuyPriceOverride = 650;
            offer.InitialAmmo = 2;
            AssertIssue("DirectResale", 40); // 690 loaded, with the specialty bonus
        }

        [Fact]
        public void DetectsRepairResale()
        {
            var offer = Offer("shovel");
            offer.BuyPriceOverride = 158;
            offer.InitialDurability = 50f; // sells for 89 as bought and 178 repaired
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
            // rag -> bandages -> bandages_alcohol: 44 + 75 = 119 to make, and bandages alone cost 48.
            Recipe("bandages").OutputAmount = 4; // 11 each, below the shop's 48
            _catalog.FindItem("bandages").BaseSellPrice = 5;
            _catalog.FindItem("bandages_alcohol").BaseSellPrice = 90; // sells for 103: more than 11 + 75, but less than 48 + 75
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
            // 560 of ingredients; the pistol sells for 529 empty and 593 with the magazine native crafting puts in.
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "weapon_pistol_02_semi",
                Ingredients = { new RecipeIngredientSpec { TypeId = "axe" } }
            });
            AssertIssue("RecipeResale", 33);
        }

        [Fact]
        public void DetectsCheapRecipesThatConsumeOnlyPartOfAnIngredient()
        {
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "knife",
                Ingredients = { new RecipeIngredientSpec { TypeId = "shovel", DurabilityFraction = 0.2f } } // 64 credits
            });
            AssertIssue("RecipeResale", 28);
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
        /// <summary>The first variant; torches and molotovs have two each.</summary>
        private RecipeWhitelistEntry Recipe(string typeId) => _catalog.Recipes.Recipes.First(r => r.OutputTypeId == typeId);
        private List<string> Rules() => EconomyCalculator.ValidateNoArbitrage(_catalog).Select(i => i.Rule).ToList();

        private void AssertIssue(string rule, float profit)
        {
            var issue = Assert.Single(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule);
            Assert.Equal(profit, issue.NetProfit, 3);
        }
    }

    public class VaultAndKeyEconomyTests
    {
        private const string MeadowKey = "key_bunker_01_maskFamily";
        private const string ForestKey = "key_treeVillage_granny_01";
        private const string WoodsKey = "key_outside_doctor_01_rozwalonyDom";
        private const string SwampPass = "key_radioTower_01";
        private const string SwampKey = "key_doctorHideout";

        private readonly ContentCatalog _catalog = Content.Load();

        [Theory]
        [InlineData("dry_meadow", MeadowKey, 71 + 281 + 247)]
        [InlineData("silent_forest", ForestKey, 270 + 402 + 368 + 333)]
        public void AKeyThatIsForSaleAlwaysCostsMoreThanItsVaultCanHold(string sectorId, string key, int expected)
        {
            // Written out independently of the validator.
            var vault = _catalog.FindRaid(sectorId).Vault;
            var tier = _catalog.Loot.Tiers.Single(t => t.TierId == vault.LootTierId);
            var rolls = tier.Entries.Select(e => Best(e.TypeId) * e.MaxAmount).OrderByDescending(v => v).ToList();
            var guaranteed = vault.GuaranteedItems.Sum(g => Best(g.TypeId) * g.MaxAmount);
            var price = _catalog.Merchants.Merchants.SelectMany(m => m.Offers).Concat(_catalog.Trader.Offers)
                .Where(o => o.TypeId == key).Min(o => EconomyCalculator.GetBuyPrice(o, _catalog));

            Assert.Equal(expected, guaranteed + rolls.Take(tier.MaxRolls).Sum());
            Assert.True(expected < price);
            // Even if the same best entry came up on every roll.
            Assert.True(guaranteed + rolls[0] * tier.MaxRolls < price);
        }

        [Fact]
        public void KeysAreSoldOnlyByTheTraderAndTheWoodsAndSwampVaultKeysByNobody()
        {
            foreach (var merchant in _catalog.Merchants.Merchants)
            {
                Assert.DoesNotContain("key", merchant.SpecialtyCategories);
                Assert.Equal(merchant.MerchantId == "trader" ? new[] { (MeadowKey, 3), (ForestKey, 5), (SwampPass, 5) } : new (string, int)[0], Keys(merchant.Offers));
            }
            Assert.Equal(new[] { (MeadowKey, 3), (ForestKey, 5) }, Keys(_catalog.Trader.Offers));
            Assert.Equal(new[]
            {
                ("weapon_pistol_03_oneShot", "quest_wolfman_s2"), ("weapon_rifle_01_pellet", "quest_wolfman_s4"),
                (SwampPass, "chapter2_swamp_key"), ("lantern", "quest_trader_s2"),
                ("firecraft_handgunFrame", "quest_piotrek_s2"), ("firecraft_boltHandle", "quest_piotrek_s4"), ("firecraft_tubularMagazine", "quest_piotrek_s4")
            }, _catalog.Merchants.Merchants.SelectMany(m => m.Offers).Concat(_catalog.Trader.Offers)
                .Where(o => o.RequiredFlag.Length > 0).Select(o => (o.TypeId, o.RequiredFlag)));
            Assert.Equal(new[] { MeadowKey, ForestKey, WoodsKey, SwampKey }, _catalog.Raids.Raids.Select(r => r.Vault.KeyTypeId));
            Assert.Equal(new[] { ForestKey, WoodsKey, SwampPass, "" }, _catalog.Raids.Raids.Select(r => r.KeyDrops.NextSectorKeyTypeId));
            Assert.All(_catalog.Raids.Raids, r => Assert.True(r.Vault.Enabled && r.Vault.GuaranteedItems.Count == (r.SectorId == "swamp" ? 3 : 1)));

            (string, int)[] Keys(List<TraderOfferEntry> offers) => offers
                .Where(o => _catalog.FindItem(o.TypeId).Category == "key").Select(o => (o.TypeId, o.MinStanding)).ToArray();
        }

        [Fact]
        public void KeysAndMeleeWeaponsMayBeStoredInTheSecurePouch()
        {
            Assert.True(SecurePouchEligibilityPolicy.CanStore(Make.Item(WoodsKey), _catalog, out _));
            foreach (var id in new[] { "torch", "stick", "plank_nails", "knife", "shovel", "axe" })
            {
                Assert.True(_catalog.FindItem(id).IsMeleeWeapon, id);
                Assert.True(SecurePouchEligibilityPolicy.CanStore(Make.Item(id), _catalog, out _), id);
            }
            Assert.Equal(1, _catalog.Balance.SecurePouchCapacity);
        }

        [Fact]
        public void SalvageRules()
        {
            _catalog.Loot.SalvageChanceBySector["nowhere"] = 1.5f;
            _catalog.Loot.SalvageTierId = "no_such_tier";
            AssertRule("SectorId", "'nowhere'");
            AssertRule("LootChance", "salvageChanceBySector 'nowhere'");
            AssertRule("LootTierId", "no_such_tier");
        }

        [Fact]
        public void VaultKeyIdRule()
        {
            Vault(0).KeyTypeId = "missing_key";
            AssertRule("VaultKeyId", "missing_key");
            Vault(0).KeyTypeId = "rag";
            AssertRule("VaultKeyId", "'rag'");
            Vault(0).KeyTypeId = ForestKey;
            AssertRule("VaultKeyId", "shares key");
            Vault(1).Enabled = false;
            Assert.DoesNotContain("VaultKeyId", Rules());
            _catalog.FindItem(ForestKey).MaxStack = 2;
            AssertRule("VaultKeyId", "must not stack");
        }

        [Fact]
        public void VaultLootTierRule()
        {
            Vault(0).LootTierId = "missing_tier";
            AssertRule("VaultLootTier", "missing_tier");
            Vault(0).LootTierId = "vault_meadow";
            Tier("vault_meadow").Entries.Clear();
            AssertRule("VaultLootTier", "vault_meadow");
        }

        [Fact]
        public void VaultYieldsKeyRule()
        {
            Vault(2).GuaranteedItems.Add(new VaultGuaranteedDropSpec { TypeId = WoodsKey });
            AssertRule("VaultYieldsKey", WoodsKey);
            Vault(2).GuaranteedItems.RemoveAt(1);
            Assert.Empty(Rules());
            Tier("vault_woods").Entries.Add(new LootEntryConfig { TypeId = MeadowKey });
            AssertRule("VaultYieldsKey", MeadowKey);
        }

        [Theory]
        [InlineData(600, false)]
        [InlineData(599, true)] // breaking even is a violation
        public void VaultKeyResaleRuleUsesTheHardUpperBound(int price, bool flagged)
        {
            _catalog.FindMerchant("trader").Offers.Single(o => o.TypeId == MeadowKey).BuyPriceOverride = price;
            Assert.Equal(flagged, Rules().Contains("VaultKeyResale"));
        }

        [Fact]
        public void VaultKeyResaleRuleCountsAmountsAmmoAndGuaranteedItems()
        {
            Vault(0).GuaranteedItems[0].MaxAmount = 4; // 3 * 71 more: 812
            Assert.Contains("VaultKeyResale", Rules());
            Vault(0).GuaranteedItems[0].MaxAmount = 1;
            Tier("vault_meadow").MaxRolls = 4;
            Assert.Contains("VaultKeyResale", Rules());
            Tier("vault_meadow").MaxRolls = 2;
            Assert.Empty(Rules());
            Tier("vault_meadow").Entries[0] = new LootEntryConfig { TypeId = "weapon_pistol_02_semi" }; // 731 with a full magazine
            Assert.Contains("VaultKeyResale", Rules());
        }

        [Fact]
        public void KeysNobodySellsAreNotHeldToAPrice()
        {
            Tier("vault_woods").MaxRolls = 12;
            Assert.Empty(Rules());
        }

        [Fact]
        public void KeyRecipeRule()
        {
            _catalog.Recipes.Recipes.Add(new RecipeWhitelistEntry
            {
                OutputTypeId = "nail",
                Ingredients = { new RecipeIngredientSpec { TypeId = MeadowKey } }
            });
            AssertRule("KeyRecipe", MeadowKey);
            _catalog.Recipes.Recipes[_catalog.Recipes.Recipes.Count - 1] = new RecipeWhitelistEntry
            {
                OutputTypeId = WoodsKey,
                Ingredients = { new RecipeIngredientSpec { TypeId = "axe" } }
            };
            AssertRule("KeyRecipe", WoodsKey);
        }

        [Theory]
        [InlineData(749, 0, false)]
        [InlineData(750, 0, true)]
        [InlineData(721, 1, true)] // plus a flare worth 29
        [InlineData(720, 1, false)]
        public void KeyContractResaleRule(int credits, int flares, bool flagged)
        {
            _catalog.Contracts.Contracts.Add(new ContractDefinition
            {
                ContractId = "deliver_key", Kind = ContractObjectiveKind.DeliverItems, TargetItemTypeId = MeadowKey,
                RewardCredits = credits, BonusItemTypeId = "flare", BonusItemAmount = flares
            });
            Assert.Equal(flagged, Rules().Contains("KeyContractResale"));
        }

        [Fact]
        public void KeyBonusRepeatableRule()
        {
            Assert.Equal(WoodsKey, _catalog.FindContract("gate_woods_hvt").BonusItemTypeId); // allowed, because it is one-time
            _catalog.FindContract("kill_hvt_1").BonusItemTypeId = MeadowKey;
            AssertRule("KeyBonusRepeatable", "kill_hvt_1");
        }

        [Theory]
        [InlineData(-0.1f, 0.1f, MeadowKey, true)]
        [InlineData(1.1f, 0f, MeadowKey, true)]
        [InlineData(float.NaN, 0f, MeadowKey, true)]
        [InlineData(0.6f, 0.5f, MeadowKey, true)]
        [InlineData(0.5f, 0.5f, MeadowKey, false)]
        [InlineData(0.5f, 0.1f, "missing_key", true)]
        [InlineData(0.5f, 0.1f, "rag", true)]
        [InlineData(0.5f, 0.1f, "", false)]
        public void KeyDropChanceRule(float own, float next, string key, bool flagged)
        {
            var drops = _catalog.Raids.Raids[0].KeyDrops;
            drops.HvtOwnKeyChance = own;
            drops.HvtNextKeyChance = next;
            drops.OwnSectorKeyTypeId = key;
            Assert.Equal(flagged, Rules().Contains("KeyDropChance"));
        }

        [Fact]
        public void FlagGraphRule()
        {
            var hvt = _catalog.FindContract("gate_woods_hvt");
            hvt.GrantsFlag = string.Empty; // never ends, and the vault contract waits for it in vain
            Assert.Equal(2, Rules().Count(r => r == "FlagGraph"));

            hvt.GrantsFlag = "old_woods_alpha_defeated";
            hvt.RequiredFlags.Add("chapter2_swamp_key");
            Assert.DoesNotContain("FlagGraph", Rules()); // the trader's questline grants it as well
            _catalog.Questlines.Questlines.Single(q => q.MerchantId == "trader").Steps[3].Contract.GrantsFlag = string.Empty;
            AssertRule("FlagGraph", "gate_woods_hvt, gate_woods_vault");

            hvt.RequiredFlags.Clear();
            _catalog.Raids.Raids[2].UnlockRequiredFlags.Add("chapter2_swamp_key"); // earned in the sector it opens
            AssertRule("FlagGraph", "gate_woods_vault");
            _catalog.Raids.Raids[2].UnlockRequiredFlags[0] = "nothing_grants_this";
            AssertRule("FlagGraph", "nothing_grants_this");
        }

        [Fact]
        public void ProgressOnlyCountsInTheContractsSector()
        {
            var facts = new CapturedRaidFacts
            {
                SectorId = "dry_meadow", PlayerAttributedKills = 4, ScavKills = 3, MutantKills = 1,
                HvtDefeated = true, LastTransmissionIntercepted = true, VaultsUnlocked = 1
            };
            foreach (var (kind, expected) in new[]
            {
                (ContractObjectiveKind.EliminateAny, 4), (ContractObjectiveKind.EliminateScavs, 3), (ContractObjectiveKind.EliminateMutants, 1),
                (ContractObjectiveKind.EliminateHvt, 1), (ContractObjectiveKind.LootLastTransmission, 1), (ContractObjectiveKind.OpenVault, 1)
            })
            {
                var contract = new ContractDefinition { Kind = kind };
                Assert.Equal(expected, Delta(contract, RunOutcomeKind.KilledInAction));
                contract.SectorId = "DRY_MEADOW";
                Assert.Equal(expected, Delta(contract, RunOutcomeKind.Extracted));
                contract.SectorId = "old_woods";
                Assert.Equal(0, Delta(contract, RunOutcomeKind.Extracted));
            }

            facts.SectorId = "old_woods";
            Assert.Equal(1, Delta(_catalog.FindContract("gate_woods_hvt"), RunOutcomeKind.KilledInAction));
            Assert.Equal(1, Delta(_catalog.FindContract("vault_any_1"), RunOutcomeKind.KilledInAction));
            Assert.Equal(0, Delta(_catalog.FindContract("gate_woods_vault"), RunOutcomeKind.KilledInAction));
            Assert.Equal(1, Delta(_catalog.FindContract("gate_woods_vault"), RunOutcomeKind.Extracted));
            Assert.Equal(0, Delta(_catalog.FindContract("vault_forest_1"), RunOutcomeKind.Extracted));

            int Delta(ContractDefinition contract, RunOutcomeKind outcome) => ContractProgressEvaluator.ComputeRaidProgressDelta(contract, facts, outcome);
        }

        private int Best(string typeId) => _catalog.Merchants.Merchants
            .Max(m => EconomyCalculator.GetSellPriceForMerchant(Make.Item(typeId, ammo: _catalog.FindItem(typeId).MaxAmmo), m, _catalog));

        private VaultDefinitionConfig Vault(int raid) => _catalog.Raids.Raids[raid].Vault;
        private LootTierConfig Tier(string tierId) => _catalog.Loot.Tiers.Single(t => t.TierId == tierId);
        private List<string> Rules() => EconomyCalculator.ValidateNoArbitrage(_catalog).Select(i => i.Rule).ToList();
        private void AssertRule(string rule, string detail)
            => Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == rule && i.Detail.Contains(detail));
    }
}
