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
    public class MilestoneTwoContentTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void AllNineFilesLoadWithoutDoubledLists()
        {
            Assert.Equal(20, Directory.GetFiles(Content.Directory, "*.json").Length);
            Assert.Equal(new[] { "wolfman", "trader", "piotrek", "the_three" }, _catalog.Merchants.RotationOrder);
            Assert.Equal(4, _catalog.Merchants.Merchants.Count);
            Assert.Equal(4, _catalog.Questlines.Questlines.Count);
            Assert.Equal(5, _catalog.Upgrades.Upgrades.Count);
            Assert.Equal(23, _catalog.Contracts.Contracts.Count);
            Assert.Equal(4, _catalog.Raids.Raids.Count);
            Assert.Equal(new[] { "firearm", "ammo", "melee" }, _catalog.FindMerchant("wolfman").SpecialtyCategories);
        }

        [Fact]
        public void EveryReferenceBetweenTheNineFilesResolves()
        {
            var broken = new List<string>();
            void Item(string id, string where) { if (_catalog.FindItem(id) == null) broken.Add($"{where}: item '{id}'"); }

            foreach (var o in _catalog.Trader.Offers) Item(o.TypeId, "traders");
            foreach (var m in _catalog.Merchants.Merchants)
                foreach (var o in m.Offers) Item(o.TypeId, m.MerchantId);
            foreach (var u in _catalog.Upgrades.Upgrades)
                foreach (var material in u.Levels.SelectMany(l => l.Materials)) Item(material.TypeId, u.UpgradeId);
            foreach (var c in _catalog.Contracts.Contracts)
            {
                if (c.Kind == ContractObjectiveKind.DeliverItems) Item(c.TargetItemTypeId, c.ContractId);
                if (c.BonusItemAmount > 0) Item(c.BonusItemTypeId, c.ContractId);
                if (c.Kind == ContractObjectiveKind.ExtractSector && _catalog.Raids.Raids.All(r => r.SectorId != c.SectorId))
                    broken.Add($"{c.ContractId}: sector '{c.SectorId}'");
            }
            foreach (var t in _catalog.Loot.Tiers)
                foreach (var e in t.Entries) Item(e.TypeId, t.TierId);
            foreach (var r in _catalog.Recipes.Recipes)
            {
                Item(r.OutputTypeId, "recipes");
                foreach (var i in r.Ingredients) Item(i.TypeId, r.OutputTypeId);
                foreach (var o in r.SecondaryOutputs) Item(o.TypeId, r.OutputTypeId);
            }
            foreach (var s in _catalog.Balance.StarterLoadout.Concat(_catalog.Balance.StarterStash).Concat(_catalog.Balance.RecoveryKit))
                Item(s.TypeId, "balance");

            var tiers = _catalog.Loot.Tiers.Select(t => t.TierId).ToList();
            foreach (var raid in _catalog.Raids.Raids)
            {
                foreach (var id in raid.ShortcutExtract.AcceptedConsumables) Item(id, raid.SectorId);
                var used = raid.DaytimePatrols.Select(p => p.DropTierId)
                    .Concat(new[] { raid.StandardLootTierId, raid.HighValueLootTierId, raid.LastTransmissionLootTierId, raid.HvtBoss.DropTierId, raid.Vault.LootTierId });
                Item(raid.Vault.KeyTypeId, raid.SectorId);
                foreach (var g in raid.Vault.GuaranteedItems) Item(g.TypeId, raid.SectorId);
                broken.AddRange(used.Except(tiers).Select(t => $"{raid.SectorId}: tier '{t}'"));
            }
            Assert.Equal(_catalog.Merchants.RotationOrder.OrderBy(i => i), _catalog.Merchants.Merchants.Select(m => m.MerchantId).OrderBy(i => i));
            Assert.Empty(broken);

            foreach (var ids in new[]
            {
                _catalog.Items.Items.Select(i => i.TypeId), _catalog.Contracts.Contracts.Select(c => c.ContractId),
                _catalog.Upgrades.Upgrades.Select(u => u.UpgradeId), tiers, _catalog.Raids.Raids.Select(r => r.SectorId)
            })
                Assert.Empty(ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key));
        }

        [Fact]
        public void ContentFromBeforeMilestoneTwoStillLoadsButBrokenFilesDoNot()
        {
            var dir = Path.Combine(Path.GetTempPath(), "dwx-content-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var added = new[] { "merchants.json", "upgrades.json", "contracts.json" };
                foreach (var file in Directory.GetFiles(Content.Directory, "*.json").Where(f => !added.Contains(Path.GetFileName(f))))
                    File.Copy(file, Path.Combine(dir, Path.GetFileName(file)));
                var old = ContentCatalogLoader.LoadFromDirectory(dir);
                Assert.Empty(old.Merchants.Merchants);
                Assert.NotEmpty(old.Trader.Offers);

                foreach (var name in added)
                {
                    foreach (var bad in new[] { "{ \"version\": ", "", "{}" })
                    {
                        File.WriteAllText(Path.Combine(dir, name), bad);
                        Assert.Contains(name, Assert.Throws<InvalidDataException>(() => ContentCatalogLoader.LoadFromDirectory(dir)).Message);
                    }
                    File.Delete(Path.Combine(dir, name));
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }

    public class MultiMerchantEconomyTests
    {
        private readonly ContentCatalog _catalog = Content.Load();

        [Fact]
        public void NoRealPurchaseCanBeResoldToAnyMerchantWithoutALoss()
        {
            // Written out independently of the validator: every price against every buyer, repaired and fully loaded.
            var merchants = _catalog.Merchants.Merchants;
            Assert.All(merchants, m => Assert.Equal(1.15f, m.SpecialtySellMultiplier));
            foreach (var offer in merchants.SelectMany(m => m.Offers).Concat(_catalog.Trader.Offers))
            {
                var item = Make.Item(offer.TypeId, ammo: _catalog.FindItem(offer.TypeId).MaxAmmo);
                var best = merchants.Max(m => EconomyCalculator.GetSellPriceForMerchant(item, m, _catalog)) * offer.BundleAmount;
                Assert.True(best < EconomyCalculator.GetBuyPrice(offer, _catalog), offer.TypeId);
            }
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void SpecialtyBonusAppliesToMatchingCategoriesOnly()
        {
            var wolfman = _catalog.FindMerchant("wolfman");
            Assert.Equal(178, Sell("shovel", wolfman)); // 155 * 1.15 = 178.25
            Assert.Equal(9, Sell("rag", wolfman));
            Assert.Equal(155, Sell("shovel", _catalog.FindMerchant("trader")));
            Assert.Equal(155, Sell("shovel", null));

            wolfman.SpecialtyCategories[2] = "MELEE";
            Assert.Equal(178, Sell("shovel", wolfman));
            _catalog.FindItem("shovel").BaseSellPrice = 100;
            Assert.Equal(115, Sell("shovel", wolfman)); // not 114, although 1.15f is below 1.15
        }

        [Fact]
        public void SpecialtyBonusNeverMakesWorthlessItemsSellable()
        {
            var wolfman = _catalog.FindMerchant("wolfman");
            Assert.Equal(0, EconomyCalculator.GetSellPriceForMerchant(Make.Item("knife", origin: ItemOrigin.IssuedRecovery), wolfman, _catalog));
            Assert.Equal(0, EconomyCalculator.GetSellPriceForMerchant(null, wolfman, _catalog));
            _catalog.FindItem("knife").Sellable = false;
            Assert.Equal(0, Sell("knife", wolfman));
        }

        [Theory]
        [InlineData(93, false)]
        [InlineData(92, true)] // exactly what the Wolfman pays
        public void BuyingFromOneMerchantAndSellingToAnotherMustLoseMoney(int price, bool flagged)
        {
            _catalog.FindMerchant("the_three").Offers.Single(o => o.TypeId == "knife").BuyPriceOverride = price;
            Assert.Equal(flagged, EconomyCalculator.ValidateNoArbitrage(_catalog).Any(i => i.Rule == "DirectResale"));
        }

        [Fact]
        public void RecipesThatBreakEvenAreRejected()
        {
            _catalog.FindItem("bandages").BaseSellPrice = 20;
            _catalog.FindMerchant("the_three").SpecialtySellMultiplier = 1f;
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
            _catalog.FindMerchant("piotrek").Offers.Single(o => o.TypeId == "rag").BuyPriceOverride = 10; // two make a bandage
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "RecipeResale" && i.NetProfit == 0);
        }

        [Fact]
        public void RecipesOfEveryWorkbenchTierAreChecked()
        {
            var molotovs = _catalog.Recipes.Recipes.Where(r => r.OutputTypeId == "molotov").ToList();
            Assert.Equal(new[] { 3, 3 }, molotovs.Select(m => m.WorkbenchLevel));
            molotovs[0].OutputAmount = 3; // 219 for 102
            Assert.Contains(EconomyCalculator.ValidateNoArbitrage(_catalog), i => i.Rule == "RecipeResale" && i.Detail.Contains("molotov"));
        }

        [Fact]
        public void UnknownIdsInTheNewFilesAreReported()
        {
            _catalog.FindMerchant("piotrek").Offers[0].TypeId = "bad_merchant_offer";
            _catalog.FindUpgrade("workbench").Levels[1].Materials[0].TypeId = "bad_material";
            _catalog.FindContract("deliver_rags_4").TargetItemTypeId = "bad_target";
            _catalog.FindContract("kill_hvt_1").BonusItemTypeId = "bad_bonus";
            _catalog.FindContract("extract_meadow_1").SectorId = "bad_sector";
            _catalog.FindContract("kill_any_3").IssuerMerchantId = "bad_issuer";
            _catalog.Merchants.RotationOrder[1] = "bad_merchant";
            _catalog.Raids.Raids[0].HvtBoss.DropTierId = "bad_tier";
            _catalog.Loot.Tiers.Single(t => t.TierId == "hvt_jackpot").Entries[0].TypeId = "bad_jackpot";
            var details = string.Join("|", EconomyCalculator.ValidateNoArbitrage(_catalog).Select(i => i.Detail));
            foreach (var id in new[] { "bad_merchant_offer", "bad_material", "bad_target", "bad_bonus", "bad_sector", "'bad_issuer'", "'bad_merchant'", "bad_tier", "bad_jackpot" })
                Assert.Contains(id, details);
        }

        [Fact]
        public void NativeRecipesAreJudgedInTheSameMarket()
        {
            Assert.True(Native("knife", 1, In("shovel")));                          // 92 for 320
            Assert.False(Native("weapon_pistol_02_semi", 1, In("axe")));            // arrives loaded: 731 for 560
            Assert.False(Native("nail", 4, In("wood")));                            // 4 * 4 for 16: breaks even
            Assert.True(Native("nail", 3, In("wood")));
            Assert.True(Native("axe", 1, In("axe_edge")));                          // nobody sells axe blades
            Assert.False(Native("knife", 1));
            Assert.False(Native("knife", 0, In("shovel")));
            Assert.False(EconomyCalculator.ValidateNativeRecipeMarket("torch", 1, 0, new[] { In("wood") },
                new[] { new RecipeOutputSpec { TypeId = "toolbox" } }, _catalog));
            Assert.False(Native("rag", 3, In("bandages")));                         // a bandage is made of two rags
            Assert.Equal(21, _catalog.Recipes.Recipes.Count);                       // judging changes nothing
        }

        [Fact]
        public void EveryNativeTorchAndMolotovVariantLosesMoney()
        {
            var variants = _catalog.Recipes.Recipes.Where(r => r.OutputTypeId == "torch" || r.OutputTypeId == "molotov").ToList();
            Assert.Equal(4, variants.Count);
            foreach (var recipe in variants)
            {
                Assert.True(EconomyCalculator.GetRecipeProfit(recipe, _catalog) < 0, recipe.OutputTypeId);
                Assert.True(EconomyCalculator.ValidateNativeRecipeMarket(recipe.OutputTypeId, recipe.OutputAmount, 0, recipe.Ingredients, recipe.SecondaryOutputs, _catalog));
            }
            Assert.Empty(EconomyCalculator.ValidateNoArbitrage(_catalog));
        }

        [Fact]
        public void TheRestOfAPartlyUsedIngredientCountsAsResold()
        {
            // At the 0.90x Trusted price (99), 90% of a gasoline canister leaves one that still sells for 59, so the real cost is 40.
            var most = new RecipeIngredientSpec { TypeId = "gasoline", DurabilityFraction = 0.9f };
            Assert.True(Native("nail", 9, most));   // 36
            Assert.False(Native("nail", 10, most)); // 40
        }

        [Theory]
        [InlineData(0, 50, 42, true)]
        [InlineData(1, 50, 44, true)]
        [InlineData(0, 8, 0, false)] // the last fuel, so the generator stops
        [InlineData(1, 6, 0, false)]
        public void ARadioCallInBurnsFuelTogetherWithTheCredits(int engineerRank, int fuel, int left, bool stillOn)
        {
            var store = Radio(true, fuel, engineerRank);
            var result = new MerchantRotationService(store, _catalog, new GeneratorFuelService()).CallMerchant("piotrek");
            Assert.True(result.Success, result.Message);
            Assert.Equal((25, 2L), (store.Current.Credits, store.Current.CampaignRevision));
            Assert.Equal((left, stillOn), (store.Current.Hideout.GeneratorFuelUnits, store.Current.Hideout.GeneratorOn));
        }

        [Theory]
        [InlineData(false, 50, 0)]
        [InlineData(true, 7, 0)]
        [InlineData(true, 5, 1)]
        [InlineData(true, 0, 0)]
        public void AnUnpoweredRadioIsSilentAndFree(bool on, int fuel, int engineerRank)
        {
            var store = Radio(on, fuel, engineerRank);
            Assert.False(new MerchantRotationService(store, _catalog).CallMerchant("piotrek").Success);
            Assert.Equal((175, 1L, fuel), (store.Current.Credits, store.Current.CampaignRevision, store.Current.Hideout.GeneratorFuelUnits));
            Assert.Equal("wolfman", store.Current.MerchantState.ActiveMerchantId);
        }

        [Fact]
        public void TheRadioIsSilentDuringASiege()
        {
            var store = Radio(true, 50, 0);
            store.Current.ActiveSiege = new ActiveSiegeLedger();
            Assert.False(new MerchantRotationService(store, _catalog).CallMerchant("piotrek").Success);
            Assert.Equal(1, store.Current.CampaignRevision);
        }

        private static MemoryStore Radio(bool on, int fuel, int engineerRank)
        {
            var profile = Make.Profile(175);
            profile.Upgrades.FieldRadioLevel = 2;
            profile.Hideout.GeneratorOn = on;
            profile.Hideout.GeneratorFuelUnits = fuel;
            profile.Hideout.PerkRanks["engineer"] = engineerRank;
            return new MemoryStore(profile);
        }

        private static RecipeIngredientSpec In(string typeId) => new RecipeIngredientSpec { TypeId = typeId };

        private bool Native(string output, int amount, params RecipeIngredientSpec[] ingredients)
            => EconomyCalculator.ValidateNativeRecipeMarket(output, amount, 0, ingredients, null, _catalog);

        private int Sell(string typeId, MerchantProfileConfig merchant)
            => EconomyCalculator.GetSellPriceForMerchant(Make.Item(typeId), merchant, _catalog);
    }
}
