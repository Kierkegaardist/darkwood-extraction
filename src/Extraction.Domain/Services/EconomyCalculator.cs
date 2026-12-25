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

        public static int GetUnitSellValue(SerializedItem item, ContentCatalog catalog)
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

            value *= catalog.Trader?.DefaultSellMultiplier ?? 1f;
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

        public static List<EconomyValidationIssue> ValidateNoArbitrage(ContentCatalog catalog)
        {
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));

            var issues = new List<EconomyValidationIssue>();
            CheckItemIds(catalog, issues);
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
                var direct = GetStackSellValue(bought, catalog) - price;
                if (direct > 0)
                    Add(issues, "DirectResale", $"Buying '{offer.TypeId}' for {price} and reselling it profits.", direct);

                // Repair prices live in native prefabs, not in the catalog, so assume repairs are free.
                if (bought.Durability >= 0f)
                {
                    bought.Durability = -1f;
                    var repaired = GetStackSellValue(bought, catalog) - price;
                    if (repaired > 0 && repaired > direct)
                        Add(issues, "RepairResale", $"Worn '{offer.TypeId}' bought for {price} profits once repaired.", repaired);
                }

                // Nor does the catalog say which ammo feeds which weapon, so assume reloads are free as well.
                if (entry.HasAmmo && entry.MaxAmmo > bought.Ammo)
                {
                    bought.Ammo = entry.MaxAmmo;
                    var loaded = GetStackSellValue(bought, catalog) - price;
                    if (loaded > 0 && loaded > direct)
                        Add(issues, "ReloadResale", $"'{offer.TypeId}' bought for {price} profits once reloaded.", loaded);
                }
            }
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
                if (direct > Epsilon)
                    Add(issues, "RecipeResale", $"Crafting '{recipe.OutputTypeId}' from bought ingredients profits.", direct);
                else if (chained > Epsilon)
                    Add(issues, "ChainResale", $"Crafting '{recipe.OutputTypeId}' profits as part of a longer chain.", chained);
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

            foreach (var offer in Offers(catalog))
                Check(offer.TypeId, "traders.json");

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

        private static IEnumerable<TraderOfferEntry> Offers(ContentCatalog catalog)
        {
            return (catalog.Trader?.Offers ?? new List<TraderOfferEntry>()).Where(o => o != null);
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

            public ValueModel(ContentCatalog catalog)
            {
                _catalog = catalog;
                foreach (var offer in Offers(catalog))
                {
                    if (catalog.FindItem(offer.TypeId) != null)
                        Lower(_cost, offer.TypeId, GetBuyPrice(offer, catalog) / (double)Math.Max(1, offer.BundleAmount));
                }

                var recipes = Recipes(catalog).Where(r => r.OutputAmount > 0 && Ingredients(r).Count > 0).ToList();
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
                return GetUnitSellValue(new SerializedItem
                {
                    TypeId = typeId,
                    Ammo = entry != null && entry.HasAmmo ? Math.Max(initialAmmo, entry.MaxAmmo) : 0
                }, _catalog);
            }

            private static double Expense(double unitCost, RecipeIngredientSpec ingredient)
            {
                var consumed = Consumed(ingredient);
                return consumed <= 0 ? 0 : unitCost * consumed; // avoids infinity * 0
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
