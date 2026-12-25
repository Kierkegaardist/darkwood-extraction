using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    public static class EconomyCalculator
    {
        private const double Epsilon = 1e-6;

        /// <summary>What one unit is worth without any merchant's specialty bonus.</summary>
        public static int GetUnitSellValue(SerializedItem item, ContentCatalog catalog)
        {
            return GetUnitSellValue(item, catalog, 1.0);
        }

        /// <summary>What the merchant pays for one unit, including the bonus on the categories they specialise in.</summary>
        public static int GetSellPriceForMerchant(SerializedItem item, MerchantProfileConfig merchant, ContentCatalog catalog)
        {
            var category = catalog?.FindItem(item?.TypeId)?.Category;
            var isSpecialty = !string.IsNullOrEmpty(category)
                && merchant?.SpecialtyCategories?.Any(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase)) == true;
            // Rounding removes the float error: 1.15f is slightly less than 1.15 and would turn 115 into 114.
            return GetUnitSellValue(item, catalog, isSpecialty ? Math.Round((double)merchant.SpecialtySellMultiplier, 5) : 1.0);
        }

        /// <summary>The most any merchant, or the legacy trader, pays for one unit.</summary>
        public static int GetBestSellPrice(SerializedItem item, ContentCatalog catalog)
        {
            var best = GetUnitSellValue(item, catalog);
            foreach (var merchant in Merchants(catalog))
                best = Math.Max(best, GetSellPriceForMerchant(item, merchant, catalog));
            return best;
        }

        private static int GetUnitSellValue(SerializedItem item, ContentCatalog catalog, double merchantMultiplier)
        {
            if (item == null || catalog == null || item.Origin == ItemOrigin.IssuedRecovery || item.IsRecipe)
                return 0;
            var entry = catalog.FindItem(item.TypeId);
            if (entry == null || !entry.Sellable)
                return 0;

            double value = entry.BaseSellPrice;
            // A negative durability is the "full" sentinel.
            if (!entry.IgnoreDurabilityInValue && entry.NominalDurability > 0f && item.Durability >= 0f)
                value *= Math.Min(1.0, item.Durability / (double)entry.NominalDurability);

            if (entry.HasAmmo && item.Ammo > 0)
            {
                var rounds = entry.MaxAmmo > 0 ? Math.Min(item.Ammo, entry.MaxAmmo) : item.Ammo;
                value += (double)rounds * entry.AmmoValueEach;
            }

            value *= (catalog.Trader?.DefaultSellMultiplier ?? 1f) * merchantMultiplier;
            return ToCredits(Math.Floor(value + Epsilon));
        }

        public static int GetStackSellValue(SerializedItem item, ContentCatalog catalog)
        {
            return item == null ? 0 : ToCredits((double)GetUnitSellValue(item, catalog) * Math.Max(0, item.Amount));
        }

        /// <summary>Price of one bundle of the offer.</summary>
        public static int GetBuyPrice(TraderOfferEntry offer, ContentCatalog catalog)
        {
            if (offer == null)
                throw new ArgumentNullException(nameof(offer));
            if (offer.BuyPriceOverride > 0)
                return offer.BuyPriceOverride;
            var entry = catalog.FindItem(offer.TypeId);
            if (entry == null)
                throw new InvalidOperationException($"Trader offer '{offer.TypeId}' is not in the item catalog.");
            return ToCredits((double)entry.BaseBuyPrice * Math.Max(1, offer.BundleAmount));
        }

        public static int ComputeLiquidatableValue(HomeInventorySnapshot home, ContentCatalog catalog)
        {
            return ToCredits(InventoryOperations.EnumerateItems(home).Sum(i => (double)GetStackSellValue(i, catalog)));
        }

        public static SerializedItem CreateOfferedItem(TraderOfferEntry offer, int bundles)
        {
            return new SerializedItem
            {
                TypeId = offer.TypeId,
                Amount = checked(Math.Max(1, offer.BundleAmount) * bundles),
                Ammo = Math.Max(0, offer.InitialAmmo),
                Durability = offer.InitialDurability,
                Origin = ItemOrigin.Standard
            };
        }

        /// <summary>
        /// Checks every id in the content files, and that no purchase can be turned back into its price. The
        /// market is judged at its worst: all merchants (and the legacy trader) are open at once at any standing,
        /// everything is bought where it is cheapest and sold where it pays most, repairs and reloads are free, and
        /// every workbench tier is unlocked. Breaking even counts as a violation.
        /// </summary>
        public static List<EconomyValidationIssue> ValidateNoArbitrage(ContentCatalog catalog)
        {
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));

            var issues = new List<EconomyValidationIssue>();
            CheckItemIds(catalog, issues);
            CheckOtherIds(catalog, issues);
            CheckOffers(catalog, issues);
            CheckRecipes(catalog, issues);
            return issues;
        }

        /// <summary>
        /// Best-case profit of buying every ingredient, crafting, and selling (directly or after further
        /// whitelisted crafting). Negative infinity when an ingredient cannot be bought at all.
        /// </summary>
        public static double GetRecipeProfit(RecipeWhitelistEntry recipe, ContentCatalog catalog)
        {
            return new ValueModel(catalog).Profit(recipe);
        }

        /// <summary>
        /// True when a recipe taken from the game rather than the whitelist loses money in the same worst-case
        /// market as <see cref="ValidateNoArbitrage"/>, also when combined with the whitelisted recipes. Recipes
        /// needing an ingredient that nobody sells are safe; ones without ingredients or output are not.
        /// </summary>
        public static bool ValidateNativeRecipeMarket(string outputTypeId, int outputAmount, int initialAmmo,
            IEnumerable<RecipeIngredientSpec> ingredients, IEnumerable<RecipeOutputSpec> secondaryOutputs, ContentCatalog catalog)
        {
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));
            var recipe = new RecipeWhitelistEntry
            {
                OutputTypeId = outputTypeId,
                OutputAmount = outputAmount,
                InitialAmmo = initialAmmo,
                Ingredients = ingredients?.ToList(),
                SecondaryOutputs = secondaryOutputs?.ToList()
            };
            if (outputAmount <= 0 || Ingredients(recipe).Count == 0)
                return false;
            var model = new ValueModel(catalog, recipe);
            return model.Converged && model.Profit(recipe) < -Epsilon;
        }

        private static void CheckOffers(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            foreach (var offer in Offers(catalog))
            {
                var entry = catalog.FindItem(offer.TypeId);
                if (entry == null)
                    continue; // already reported as an unknown id

                var price = GetBuyPrice(offer, catalog);
                if (price <= 0)
                    Add(issues, "NonPositivePrice", $"Offer '{offer.TypeId}' costs {price}.", 0);

                var bought = CreateOfferedItem(offer, 1);
                var direct = BestStackValue(bought) - price;
                if (direct >= 0)
                    Add(issues, "DirectResale", $"Buying '{offer.TypeId}' for {price} and reselling it does not lose money.", direct);

                // Repair prices live in native prefabs, not in the catalog, so assume repairs are free.
                if (bought.Durability >= 0f)
                {
                    bought.Durability = -1f;
                    var repaired = BestStackValue(bought) - price;
                    if (repaired >= 0 && repaired > direct)
                        Add(issues, "RepairResale", $"Worn '{offer.TypeId}' bought for {price} does not lose money once repaired.", repaired);
                }

                // Nor does the catalog say which ammo feeds which weapon, so assume reloads are free as well.
                if (entry.HasAmmo && entry.MaxAmmo > bought.Ammo)
                {
                    bought.Ammo = entry.MaxAmmo;
                    var loaded = BestStackValue(bought) - price;
                    if (loaded >= 0 && loaded > direct)
                        Add(issues, "ReloadResale", $"'{offer.TypeId}' bought for {price} does not lose money once reloaded.", loaded);
                }
            }

            double BestStackValue(SerializedItem item) => (double)GetBestSellPrice(item, catalog) * item.Amount;
        }

        private static void CheckRecipes(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            // ExplicitlyApprovedProgressionReward is deliberately not an exemption: a recipe whose ingredients are
            // all for sale can be repeated forever, so approving a profit would approve unlimited credits.
            var model = new ValueModel(catalog);
            foreach (var recipe in Recipes(catalog))
            {
                if (recipe.OutputAmount <= 0 || Ingredients(recipe).Count == 0)
                {
                    Add(issues, "MalformedRecipe", $"Recipe '{recipe.OutputTypeId}' needs an output amount and ingredients.", 0);
                    continue;
                }

                var direct = model.DirectProfit(recipe);
                var chained = model.Profit(recipe);
                if (direct >= -Epsilon)
                    Add(issues, "RecipeResale", $"Crafting '{recipe.OutputTypeId}' from bought ingredients does not lose money.", direct);
                else if (chained >= -Epsilon)
                    Add(issues, "ChainResale", $"Crafting '{recipe.OutputTypeId}' does not lose money as part of a longer chain.", chained);
            }

            if (!model.Converged)
                Add(issues, "RecipeCycle", "Whitelisted recipes form a loop that keeps creating value.", 0);
        }

        private static void CheckItemIds(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in catalog.Items?.Items ?? new List<ItemCatalogEntry>())
            {
                if (string.IsNullOrEmpty(item?.TypeId))
                    Add(issues, "ItemId", "items.json has an entry without a typeId.", 0);
                else if (!seen.Add(item.TypeId))
                    Add(issues, "ItemId", $"items.json defines '{item.TypeId}' more than once.", 0);
            }

            void Check(string typeId, string where)
            {
                if (catalog.FindItem(typeId) == null)
                    Add(issues, "ItemId", $"{where} references unknown item '{typeId}'.", 0);
            }

            foreach (var offer in TraderOffers(catalog))
                Check(offer.TypeId, "traders.json");

            foreach (var merchant in Merchants(catalog))
            {
                foreach (var offer in MerchantOffers(merchant))
                    Check(offer.TypeId, $"merchants.json '{merchant.MerchantId}'");
            }

            foreach (var upgrade in catalog.Upgrades?.Upgrades ?? new List<HideoutUpgradeDefinition>())
            {
                foreach (var level in upgrade?.Levels ?? new List<UpgradeLevelCost>())
                {
                    foreach (var material in level?.Materials ?? new List<RecipeIngredientSpec>())
                        Check(material?.TypeId, $"upgrades.json '{upgrade.UpgradeId}' level {level.Level}");
                }
            }

            foreach (var contract in Contracts(catalog))
            {
                if (contract.Kind == ContractObjectiveKind.DeliverItems || !string.IsNullOrEmpty(contract.TargetItemTypeId))
                    Check(contract.TargetItemTypeId, $"contracts.json '{contract.ContractId}' target");
                if (contract.BonusItemAmount > 0 || !string.IsNullOrEmpty(contract.BonusItemTypeId))
                    Check(contract.BonusItemTypeId, $"contracts.json '{contract.ContractId}' bonus");
            }

            foreach (var raid in Raids(catalog))
            {
                foreach (var typeId in raid.ShortcutExtract?.AcceptedConsumables ?? new List<string>())
                    Check(typeId, $"raids.json '{raid.SectorId}' shortcut");
            }

            foreach (var recipe in Recipes(catalog))
            {
                Check(recipe.OutputTypeId, "recipes_whitelist.json output");
                foreach (var ingredient in Ingredients(recipe))
                    Check(ingredient.TypeId, $"recipes_whitelist.json '{recipe.OutputTypeId}' ingredient");
                foreach (var output in Secondary(recipe))
                    Check(output.TypeId, $"recipes_whitelist.json '{recipe.OutputTypeId}' secondary output");
            }

            foreach (var tier in catalog.Loot?.Tiers ?? new List<LootTierConfig>())
            {
                foreach (var entry in tier?.Entries ?? new List<LootEntryConfig>())
                    Check(entry?.TypeId, $"loot.json tier '{tier.TierId}'");
            }

            CheckSpecs(catalog.Balance?.StarterLoadout, "starterLoadout");
            CheckSpecs(catalog.Balance?.StarterStash, "starterStash");
            CheckSpecs(catalog.Balance?.RecoveryKit, "recoveryKit");

            void CheckSpecs(List<StarterItemSpec> specs, string name)
            {
                foreach (var spec in specs ?? new List<StarterItemSpec>())
                    Check(spec?.TypeId, $"balance.json {name}");
            }
        }

        /// <summary>References between content files that are not item ids.</summary>
        private static void CheckOtherIds(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            foreach (var merchantId in catalog.Merchants?.RotationOrder ?? new List<string>())
            {
                if (catalog.FindMerchant(merchantId) == null)
                    Add(issues, "MerchantId", $"merchants.json rotationOrder references unknown merchant '{merchantId}'.", 0);
            }

            var sectors = new HashSet<string>(Raids(catalog).Select(r => r.SectorId ?? string.Empty), StringComparer.OrdinalIgnoreCase);
            foreach (var contract in Contracts(catalog))
            {
                var needsSector = contract.Kind == ContractObjectiveKind.ExtractSector || !string.IsNullOrEmpty(contract.SectorId);
                if (needsSector && !sectors.Contains(contract.SectorId ?? string.Empty))
                    Add(issues, "SectorId", $"contracts.json '{contract.ContractId}' references unknown sector '{contract.SectorId}'.", 0);
            }

            var tiers = new HashSet<string>((catalog.Loot?.Tiers ?? new List<LootTierConfig>()).Select(t => t?.TierId ?? string.Empty), StringComparer.Ordinal);
            foreach (var raid in Raids(catalog))
            {
                var used = new List<string> { raid.StandardLootTierId, raid.HighValueLootTierId, raid.LastTransmissionLootTierId };
                used.AddRange((raid.DaytimePatrols ?? new List<DaytimePatrolGroupConfig>()).Where(p => p != null).Select(p => p.DropTierId));
                if (raid.HvtBoss?.Enabled == true)
                    used.Add(raid.HvtBoss.DropTierId);
                foreach (var tierId in used.Where(t => !tiers.Contains(t ?? string.Empty)).Distinct())
                    Add(issues, "LootTierId", $"raids.json '{raid.SectorId}' references unknown loot tier '{tierId}'.", 0);
            }
        }

        /// <summary>Every offer in the game: all merchants and the legacy trader.</summary>
        private static IEnumerable<TraderOfferEntry> Offers(ContentCatalog catalog)
        {
            return TraderOffers(catalog).Concat(Merchants(catalog).SelectMany(MerchantOffers));
        }

        private static IEnumerable<TraderOfferEntry> TraderOffers(ContentCatalog catalog)
        {
            return (catalog.Trader?.Offers ?? new List<TraderOfferEntry>()).Where(o => o != null);
        }

        private static IEnumerable<TraderOfferEntry> MerchantOffers(MerchantProfileConfig merchant)
        {
            return (merchant.Offers ?? new List<TraderOfferEntry>()).Where(o => o != null);
        }

        private static IEnumerable<MerchantProfileConfig> Merchants(ContentCatalog catalog)
        {
            return (catalog?.Merchants?.Merchants ?? new List<MerchantProfileConfig>()).Where(m => m != null);
        }

        private static IEnumerable<ContractDefinition> Contracts(ContentCatalog catalog)
        {
            return (catalog.Contracts?.Contracts ?? new List<ContractDefinition>()).Where(c => c != null);
        }

        private static IEnumerable<RaidDefinition> Raids(ContentCatalog catalog)
        {
            return (catalog.Raids?.Raids ?? new List<RaidDefinition>()).Where(r => r != null);
        }

        private static IEnumerable<RecipeWhitelistEntry> Recipes(ContentCatalog catalog)
        {
            return (catalog.Recipes?.Recipes ?? new List<RecipeWhitelistEntry>()).Where(r => r != null);
        }

        private static List<RecipeIngredientSpec> Ingredients(RecipeWhitelistEntry recipe)
        {
            return (recipe.Ingredients ?? new List<RecipeIngredientSpec>()).Where(i => i != null).ToList();
        }

        private static List<RecipeOutputSpec> Secondary(RecipeWhitelistEntry recipe)
        {
            return (recipe.SecondaryOutputs ?? new List<RecipeOutputSpec>()).Where(o => o != null).ToList();
        }

        private static void Add(List<EconomyValidationIssue> issues, string rule, string detail, double profit)
        {
            issues.Add(new EconomyValidationIssue { Rule = rule, Detail = detail, NetProfit = (float)profit });
        }

        private static int ToCredits(double value)
        {
            return value >= int.MaxValue ? int.MaxValue : value <= 0 ? 0 : (int)value;
        }

        /// <summary>
        /// Relaxes, to a fixed point, the cheapest way to obtain one unit of each item (buying or crafting) and
        /// the most one unit can bring in (selling or crafting onward). Bundles are treated as divisible, which
        /// can only understate costs, so rounding cannot hide an exploit.
        /// </summary>
        private sealed class ValueModel
        {
            private readonly ContentCatalog _catalog;
            private readonly Dictionary<string, double> _cost = new Dictionary<string, double>(StringComparer.Ordinal);
            private readonly Dictionary<string, double> _worth = new Dictionary<string, double>(StringComparer.Ordinal);

            public bool Converged { get; }

            public ValueModel(ContentCatalog catalog, RecipeWhitelistEntry extraRecipe = null)
            {
                _catalog = catalog;
                foreach (var offer in Offers(catalog))
                {
                    if (catalog.FindItem(offer.TypeId) != null)
                        Lower(_cost, offer.TypeId, GetBuyPrice(offer, catalog) / (double)Math.Max(1, offer.BundleAmount));
                }

                var recipes = Recipes(catalog).Concat(new[] { extraRecipe }).Where(r => r != null).Where(r => r.OutputAmount > 0 && Ingredients(r).Count > 0).ToList();
                for (var pass = 0; pass < recipes.Count * 2 + 4; pass++)
                {
                    var changed = false;
                    foreach (var recipe in recipes)
                        changed |= Relax(recipe);
                    if (!changed)
                    {
                        Converged = true;
                        break;
                    }
                }
            }

            public double Profit(RecipeWhitelistEntry recipe)
            {
                return OutputWorth(recipe) - InputCost(recipe);
            }

            public double DirectProfit(RecipeWhitelistEntry recipe)
            {
                var income = CraftedSellValue(recipe.OutputTypeId, recipe.InitialAmmo) * recipe.OutputAmount
                    + Secondary(recipe).Sum(o => CraftedSellValue(o.TypeId, o.InitialAmmo) * o.Amount);
                return income - Ingredients(recipe).Sum(i => Expense(BuyCost(i.TypeId), i));
            }

            private bool Relax(RecipeWhitelistEntry recipe)
            {
                var input = InputCost(recipe);
                var byproducts = Secondary(recipe).Sum(o => Worth(o.TypeId, o.InitialAmmo) * o.Amount);
                var changed = false;
                if (!double.IsInfinity(input))
                    changed |= Lower(_cost, recipe.OutputTypeId, Math.Max(0, input - byproducts) / recipe.OutputAmount);

                var income = OutputWorth(recipe);
                var ingredients = Ingredients(recipe);
                foreach (var ingredient in ingredients)
                {
                    var consumed = Consumed(ingredient);
                    if (consumed <= 0)
                        continue;
                    var others = ingredients.Where(i => !ReferenceEquals(i, ingredient)).Sum(i => Expense(Cost(i.TypeId), i));
                    if (double.IsInfinity(others))
                        continue;
                    var worth = (income - others) / consumed;
                    if (worth > Worth(ingredient.TypeId, 0) + Epsilon)
                    {
                        _worth[ingredient.TypeId] = worth;
                        changed = true;
                    }
                }
                return changed;
            }

            private double InputCost(RecipeWhitelistEntry recipe)
            {
                return Ingredients(recipe).Sum(i => Expense(Cost(i.TypeId), i));
            }

            private double OutputWorth(RecipeWhitelistEntry recipe)
            {
                return Worth(recipe.OutputTypeId, recipe.InitialAmmo) * recipe.OutputAmount
                    + Secondary(recipe).Sum(o => Worth(o.TypeId, o.InitialAmmo) * o.Amount);
            }

            private double Cost(string typeId)
            {
                return typeId != null && _cost.TryGetValue(typeId, out var cost) ? cost : double.PositiveInfinity;
            }

            private double BuyCost(string typeId)
            {
                var prices = Offers(_catalog)
                    .Where(o => string.Equals(o.TypeId, typeId, StringComparison.Ordinal) && _catalog.FindItem(o.TypeId) != null)
                    .Select(o => GetBuyPrice(o, _catalog) / (double)Math.Max(1, o.BundleAmount))
                    .ToList();
                return prices.Count == 0 ? double.PositiveInfinity : prices.Min();
            }

            private double Worth(string typeId, int initialAmmo)
            {
                var sell = CraftedSellValue(typeId, initialAmmo);
                return typeId != null && _worth.TryGetValue(typeId, out var worth) ? Math.Max(worth, sell) : sell;
            }

            /// <summary>Native crafting always hands out firearms at full durability with a full magazine.</summary>
            private double CraftedSellValue(string typeId, int initialAmmo)
            {
                var entry = _catalog.FindItem(typeId);
                return GetBestSellPrice(new SerializedItem
                {
                    TypeId = typeId,
                    Ammo = entry != null && entry.HasAmmo ? Math.Max(initialAmmo, entry.MaxAmmo) : 0
                }, _catalog);
            }

            private double Expense(double unitCost, RecipeIngredientSpec ingredient)
            {
                var consumed = Consumed(ingredient);
                if (consumed <= 0)
                    return 0; // avoids infinity * 0
                var spread = unitCost * consumed;
                var units = Math.Ceiling(consumed - Epsilon);
                if (units - consumed <= Epsilon || double.IsInfinity(unitCost))
                    return spread;
                // The partly used unit can also be sold on, at full price if its value ignores wear or repairs are free.
                return Math.Max(0, Math.Min(spread, unitCost * units - CraftedSellValue(ingredient.TypeId, 0)));
            }

            private static double Consumed(RecipeIngredientSpec ingredient)
            {
                return Math.Max(0, ingredient.Amount) * Math.Max(0.0, Math.Min(1.0, ingredient.DurabilityFraction));
            }

            private static bool Lower(Dictionary<string, double> map, string key, double value)
            {
                if (key == null || (map.TryGetValue(key, out var current) && value >= current - Epsilon))
                    return false;
                map[key] = value;
                return true;
            }
        }
    }
}
