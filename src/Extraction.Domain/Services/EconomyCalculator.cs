using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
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
            value *= GunCondition.Worth(item);

            if (entry.HasAmmo && item.Ammo > 0)
            {
                var rounds = entry.MaxAmmo > 0 ? Math.Min(item.Ammo, entry.MaxAmmo) : item.Ammo;
                value += (double)rounds * entry.AmmoValueEach;
            }

            value = value * WeaponPartPolicy.LooseShare(catalog.WeaponParts, item)
                + WeaponPartPolicy.WorthOnWeapon(catalog.WeaponParts, item, id => catalog.FindItem(id)?.BaseSellPrice ?? 0);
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

        /// <summary>Price of one bundle after applying the discount of a merchant who trusts the player, if eligible.</summary>
        public static int GetBuyPriceForTrust(TraderOfferEntry offer, int merchantTrust, ContentCatalog catalog)
        {
            var basePrice = GetBuyPrice(offer, catalog);
            if (merchantTrust < MerchantTrustPolicy.TrustedDiscountThreshold)
                return basePrice;
            return Math.Max(1, ToCredits(Math.Floor(basePrice * MerchantTrustPolicy.TrustedBuyDiscountMultiplier + Epsilon)));
        }

        /// <summary>The older name of <see cref="GetBuyPriceForTrust"/>; the value is merchant trust, not faction standing.</summary>
        public static int GetBuyPriceForStanding(TraderOfferEntry offer, int standing, ContentCatalog catalog)
        {
            return GetBuyPriceForTrust(offer, standing, catalog);
        }

        /// <summary>
        /// By how much a merchant asks more for some of his wares, from one visit to the next. Never less, or what is
        /// crafted from them could be sold on at a profit.
        /// </summary>
        private const double MarketSpread = 0.12;

        /// <summary>What this merchant charges on this visit for one bundle.</summary>
        public static int GetMarketPrice(TraderOfferEntry offer, string merchantId, long visit, int merchantTrust, ContentCatalog catalog)
        {
            var price = GetBuyPriceForTrust(offer, merchantTrust, catalog);
            var rng = new Random(PeopleRoster.Hash((merchantId ?? string.Empty).ToLowerInvariant() + "|" + offer.TypeId + "|" + visit));
            return Math.Max(price, ToCredits(Math.Round(price * (1.0 + MarketSpread * rng.NextDouble()))));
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
            return ValidateNoArbitrage(catalog, false);
        }

        public static List<EconomyValidationIssue> ValidateNoArbitrage(ContentCatalog catalog, bool assumeFriendlyDiscount)
        {
            if (catalog == null)
                throw new ArgumentNullException(nameof(catalog));

            var issues = new List<EconomyValidationIssue>();
            CheckItemIds(catalog, issues);
            CheckOtherIds(catalog, issues);
            CheckMapLayouts(catalog, issues);
            EncounterConfigCheck.Run(catalog, (rule, detail) => Add(issues, rule, detail, 0));
            CheckOffers(catalog, assumeFriendlyDiscount, issues);
            CheckRecipes(catalog, assumeFriendlyDiscount, issues);
            CheckVaultsAndKeys(catalog, assumeFriendlyDiscount, issues);
            CheckEntryKeys(catalog, issues);
            CheckHideoutSalvage(catalog, assumeFriendlyDiscount, issues);
            CheckSawLogConversion(catalog, assumeFriendlyDiscount, issues);
            CheckFlagGraph(catalog, issues);
            CheckQuestDeliveries(catalog, assumeFriendlyDiscount, issues);
            return issues;
        }

        private static int OfferBuyPrice(TraderOfferEntry offer, ContentCatalog catalog, bool assumeFriendlyDiscount)
        {
            return assumeFriendlyDiscount
                ? GetBuyPriceForTrust(offer, MerchantTrustPolicy.TrustedDiscountThreshold, catalog)
                : GetBuyPrice(offer, catalog);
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
            var model = new ValueModel(catalog, recipe, true);
            return model.Converged && model.Profit(recipe) < -Epsilon;
        }

        private static void CheckOffers(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            // Buying looks an offer up by its item, so a second one could never be bought.
            CheckUnique("traders.json", TraderOffers(catalog));
            foreach (var merchant in Merchants(catalog).GroupBy(m => m.MerchantId ?? string.Empty, StringComparer.Ordinal))
                CheckUnique($"merchants.json '{merchant.Key}'", merchant.SelectMany(MerchantOffers));

            foreach (var offer in Offers(catalog))
            {
                var entry = catalog.FindItem(offer.TypeId);
                if (entry == null)
                    continue; // already reported as an unknown id

                var price = OfferBuyPrice(offer, catalog, assumeFriendlyDiscount);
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

            void CheckUnique(string where, IEnumerable<TraderOfferEntry> offers)
            {
                foreach (var typeId in offers.GroupBy(o => o.TypeId ?? string.Empty, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
                    Add(issues, "DuplicateOffer", $"{where} offers '{typeId}' more than once.", 0);
            }
        }

        private static void CheckRecipes(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            // ExplicitlyApprovedProgressionReward is deliberately not an exemption: a recipe whose ingredients are
            // all for sale can be repeated forever, so approving a profit would approve unlimited credits.
            var model = new ValueModel(catalog, null, assumeFriendlyDiscount);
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

        /// <summary>
        /// Vaults and their keys. A key that is for sale must cost more than the best vault it can open, taken as a
        /// hard upper bound rather than an average: every guaranteed item plus the most valuable rolls, all at their
        /// largest amount, fully loaded and undamaged.
        /// </summary>
        private static void CheckVaultsAndKeys(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            var model = new ValueModel(catalog, null, assumeFriendlyDiscount);
            var vaultByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raid in Raids(catalog))
            {
                CheckKeyDrops(raid, catalog, issues);
                var vault = raid.Vault;
                if (vault == null || !vault.Enabled)
                    continue;

                var where = $"raids.json '{raid.SectorId}' vault";
                var key = catalog.FindItem(vault.KeyTypeId);
                if (key == null || !IsKey(catalog, vault.KeyTypeId))
                    Add(issues, "VaultKeyId", $"{where} needs '{vault.KeyTypeId}', which is not a known key.", 0);
                else if (key.MaxStack != 1)
                    Add(issues, "VaultKeyId", $"{where} key '{vault.KeyTypeId}' must not stack.", 0);
                if (!string.IsNullOrEmpty(vault.KeyTypeId))
                {
                    if (vaultByKey.TryGetValue(vault.KeyTypeId, out var other))
                        Add(issues, "VaultKeyId", $"{where} shares key '{vault.KeyTypeId}' with '{other}'.", 0);
                    else
                        vaultByKey[vault.KeyTypeId] = raid.SectorId;
                }

                var tier = (catalog.Loot?.Tiers ?? new List<LootTierConfig>())
                    .FirstOrDefault(t => t != null && string.Equals(t.TierId, vault.LootTierId, StringComparison.Ordinal));
                var entries = (tier?.Entries ?? new List<LootEntryConfig>()).Where(e => e != null).ToList();
                if (entries.Count == 0)
                    Add(issues, "VaultLootTier", $"{where} loot tier '{vault.LootTierId}' is missing or empty.", 0);

                var guaranteed = (vault.GuaranteedItems ?? new List<VaultGuaranteedDropSpec>()).Where(g => g != null).ToList();
                foreach (var spec in guaranteed.Where(g => catalog.FindItem(g.TypeId) == null))
                    Add(issues, "ItemId", $"{where} guarantees unknown item '{spec.TypeId}'.", 0);
                foreach (var typeId in entries.Select(e => e.TypeId).Concat(guaranteed.Select(g => g.TypeId)).Where(id => IsKey(catalog, id)).Distinct())
                    Add(issues, "VaultYieldsKey", $"{where} can contain key '{typeId}'.", 0);

                var price = model.CheapestOffer(vault.KeyTypeId);
                if (double.IsInfinity(price))
                    continue; // only found, never bought
                var worth = guaranteed.Sum(g => model.BestWorth(g.TypeId, g.MaxAmmo) * Math.Max(g.MinAmount, g.MaxAmount))
                    + entries.Select(e => model.BestWorth(e.TypeId, e.MaxAmmo) * Math.Max(e.MinAmount, e.MaxAmount))
                        .OrderByDescending(v => v)
                        .Take(Math.Max(0, Math.Max(tier?.MinRolls ?? 0, tier?.MaxRolls ?? 0)))
                        .Sum();
                if (worth >= price - Epsilon)
                    Add(issues, "VaultKeyResale", $"Key '{vault.KeyTypeId}' costs {price:0.##}, but its vault can hold {worth:0.##} credits of goods.", worth - price);
            }

            foreach (var recipe in Recipes(catalog))
            {
                var used = new[] { recipe.OutputTypeId }.Concat(Ingredients(recipe).Select(i => i.TypeId)).Concat(Secondary(recipe).Select(o => o.TypeId));
                foreach (var typeId in used.Where(id => IsKey(catalog, id)).Distinct())
                    Add(issues, "KeyRecipe", $"Recipe '{recipe.OutputTypeId}' uses or makes key '{typeId}'.", 0);
            }

            foreach (var contract in Contracts(catalog))
            {
                var hasBonus = contract.BonusItemAmount > 0 && !string.IsNullOrEmpty(contract.BonusItemTypeId);
                if (hasBonus && !contract.OneTime && IsKey(catalog, contract.BonusItemTypeId))
                    Add(issues, "KeyBonusRepeatable", $"Repeatable contract '{contract.ContractId}' hands out key '{contract.BonusItemTypeId}'.", 0);

                if (contract.Kind != ContractObjectiveKind.DeliverItems || !IsKey(catalog, contract.TargetItemTypeId))
                    continue;
                var cost = model.CheapestOffer(contract.TargetItemTypeId) * Math.Max(1, contract.TargetCount);
                var reward = Math.Max(0, contract.RewardCredits)
                    + (hasBonus ? model.BestWorth(contract.BonusItemTypeId, 0) * contract.BonusItemAmount : 0);
                if (!double.IsInfinity(cost) && reward >= cost - Epsilon)
                    Add(issues, "KeyContractResale", $"Contract '{contract.ContractId}' pays {reward:0.##} for a key that costs {cost:0.##}.", reward - cost);
            }
        }

        /// <summary>
        /// The key a sector uses up on entry must be a single item that opens nothing else, and must be obtainable
        /// without having been in that sector: dropped by the HVT of another one, or sold.
        /// </summary>
        private static void CheckEntryKeys(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            foreach (var raid in Raids(catalog).Where(r => !string.IsNullOrEmpty(r.EntryKeyTypeId)))
            {
                var key = raid.EntryKeyTypeId;
                var where = $"raids.json '{raid.SectorId}' entry key '{key}'";
                var entry = catalog.FindItem(key);
                if (entry == null)
                {
                    Add(issues, "EntryKey", $"{where} is not a known item.", 0);
                    continue;
                }
                if (entry.MaxStack != 1)
                    Add(issues, "EntryKey", $"{where} must not stack.", 0);
                var vault = Raids(catalog).FirstOrDefault(r => string.Equals(r.Vault?.KeyTypeId, key, StringComparison.Ordinal));
                if (vault != null)
                    Add(issues, "EntryKey", $"{where} also opens the vault of '{vault.SectorId}'.", 0);

                var dropped = Raids(catalog).Any(r => !IsSector(r.SectorId) && r.HvtBoss?.Enabled == true && r.KeyDrops != null
                    && r.KeyDrops.HvtNextKeyChance > 0f && string.Equals(r.KeyDrops.NextSectorKeyTypeId, key, StringComparison.Ordinal));
                var sold = Offers(catalog).Any(o => string.Equals(o.TypeId, key, StringComparison.Ordinal)
                    && (string.IsNullOrEmpty(o.RequiredFlag) || Contracts(catalog).Any(c => c.GrantsFlag == o.RequiredFlag && !IsSector(c.SectorId))
                        || QuestGrantsOutside(o.RequiredFlag)));
                if (!dropped && !sold)
                    Add(issues, "EntryKey", $"{where} cannot be obtained outside that sector.", 0);

                // Every step up to the one that grants the flag has to be done first.
                bool QuestGrantsOutside(string flag) => ContractProgressEvaluator.Questlines(catalog).Any(q =>
                {
                    var steps = ContractProgressEvaluator.Steps(q).Select(s => s.Contract).ToList();
                    var grants = steps.FindIndex(c => c.GrantsFlag == flag);
                    return grants >= 0 && !steps.Take(grants + 1).Any(c => IsSector(c.SectorId));
                });
                bool IsSector(string sectorId) => string.Equals(sectorId, raid.SectorId, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Barricades and traps that are built from bought goods and taken apart again must lose money, also when the
        /// salvage is crafted onward. Doors have the better refund rate, so an undamaged door is the worst case.
        /// </summary>
        private static void CheckHideoutSalvage(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            var model = new ValueModel(catalog, null, assumeFriendlyDiscount);
            HideoutFortificationCatalog.GetDismantleRefund(HideoutFortificationCatalog.KindDoor, 1, 1, out var wood, out var nails);
            var refund = model.BestWorth(HideoutFortificationCatalog.WoodTypeId, 0) * wood
                + model.BestWorth(HideoutFortificationCatalog.NailTypeId, 0) * nails;
            var cost = model.CheapestOffer(HideoutFortificationCatalog.WoodTypeId) * HideoutFortificationCatalog.BarricadeWoodCost
                + model.CheapestOffer(HideoutFortificationCatalog.NailTypeId) * HideoutFortificationCatalog.BarricadeNailCost;
            if (refund >= cost - Epsilon)
                Add(issues, "BarricadeSalvage", $"A barricade costs {cost:0.##}, but dismantling it returns {refund:0.##} credits of goods.", refund - cost);

            var scrap = model.BestWorth(HideoutFortificationCatalog.ScrapTypeId, 0) * 2;
            CheckTrap(HideoutFortificationCatalog.TrapBearTrap, scrap);
            CheckTrap(HideoutFortificationCatalog.TrapChainTrap, scrap);
            CheckTrap(HideoutFortificationCatalog.TrapBrokenGlass, model.BestWorth(HideoutFortificationCatalog.TrapBrokenGlass, 0));

            void CheckTrap(string typeId, double salvage)
            {
                var price = model.CheapestOffer(typeId); // infinite, and so never a problem, when nobody sells it
                if (salvage >= price - Epsilon)
                    Add(issues, "TrapSalvage", $"Trap '{typeId}' costs {price:0.##}, but disarming it returns {salvage:0.##} credits of goods.", salvage - price);
            }
        }

        /// <summary>
        /// Boards sawn from a bought log on bought fuel must sell for less than both cost, even at the engineer's fuel
        /// discount. Anything nobody sells is priced at its catalog buy price.
        /// </summary>
        private static void CheckSawLogConversion(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            const string log = "woodLog";
            const string gasoline = "gasoline";
            const string wood = HideoutFortificationCatalog.WoodTypeId;
            if (catalog.FindItem(log) == null || catalog.FindItem(wood) == null || catalog.FindItem(gasoline) == null)
                return;

            var model = new ValueModel(catalog, null, assumeFriendlyDiscount);
            var fuelPerLog = (int)Math.Ceiling(GeneratorFuelService.BaseSawLogFuelCost * 0.75);
            var fuelPerCan = GeneratorFuelService.GasolineNominalDurability / GeneratorFuelService.DurabilityPerFuelUnit;
            var income = (double)HideoutActionService.SawBoardsPerLog * model.BestWorth(wood, 0);
            var cost = CheapestBuy(log) + fuelPerLog * CheapestBuy(gasoline) / fuelPerCan;
            if (income >= cost - Epsilon)
                Add(issues, "SawLogConversion", $"Sawing a '{log}' costs {cost:0.##}, but its boards sell for {income:0.##} credits.", income - cost);

            double CheapestBuy(string typeId)
            {
                var offer = model.CheapestOffer(typeId);
                return double.IsInfinity(offer) ? catalog.FindItem(typeId).BaseBuyPrice : offer;
            }
        }

        private static void CheckKeyDrops(RaidDefinition raid, ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            var drops = raid.KeyDrops;
            if (drops == null)
                return;
            var where = $"raids.json '{raid.SectorId}' keyDrops";
            foreach (var chance in new Dictionary<string, float>
            {
                ["hvtOwnKeyChance"] = drops.HvtOwnKeyChance,
                ["hvtNextKeyChance"] = drops.HvtNextKeyChance,
                ["lastTransmissionOwnKeyChance"] = drops.LastTransmissionOwnKeyChance,
                ["highValueContainerOwnKeyChance"] = drops.HighValueContainerOwnKeyChance
            })
            {
                if (!(chance.Value >= 0f && chance.Value <= 1f)) // also true for NaN
                    Add(issues, "KeyDropChance", $"{where} {chance.Key} is {chance.Value}, not between 0 and 1.", 0);
            }
            // The HVT makes a single roll for both keys.
            if ((double)drops.HvtOwnKeyChance + drops.HvtNextKeyChance > 1.0 + Epsilon)
                Add(issues, "KeyDropChance", $"{where} HVT chances add up to more than 1.", 0);
            foreach (var typeId in new[] { drops.OwnSectorKeyTypeId, drops.NextSectorKeyTypeId })
            {
                // Empty means that the sector drops no such key.
                if (!string.IsNullOrEmpty(typeId) && !IsKey(catalog, typeId))
                    Add(issues, "KeyDropChance", $"{where} references '{typeId}', which is not a known key.", 0);
            }
        }

        /// <summary>Every campaign flag that something waits for must be obtainable, in some order.</summary>
        private static void CheckFlagGraph(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            var contracts = Contracts(catalog).ToList();
            foreach (var contract in contracts.Where(c => c.OneTime && string.IsNullOrEmpty(c.GrantsFlag)))
                Add(issues, "FlagGraph", $"One-time contract '{contract.ContractId}' grants no flag, so it would never end.", 0);

            // What the campaign can finish: contracts, and quest steps, each of which also waits for the one before it.
            var open = contracts.Select(c => (Task: c, Previous: (ContractDefinition)null, Kind: "Contract")).ToList();
            foreach (var line in ContractProgressEvaluator.Questlines(catalog))
            {
                ContractDefinition previous = null;
                foreach (var step in ContractProgressEvaluator.Steps(line).Select(s => s.Contract))
                {
                    open.Add((step, previous, "Quest step"));
                    previous = step;
                }
            }

            var granted = new HashSet<string>(open.Select(o => o.Task.GrantsFlag).Where(f => !string.IsNullOrEmpty(f)), StringComparer.Ordinal);
            foreach (var node in open)
            {
                foreach (var flag in Flags(node.Task.RequiredFlags).Where(f => !granted.Contains(f)))
                    Add(issues, "FlagGraph", $"{node.Kind} '{node.Task.ContractId}' requires flag '{flag}', which nothing grants.", 0);
            }
            foreach (var raid in Raids(catalog))
            {
                foreach (var flag in Flags(raid.UnlockRequiredFlags).Where(f => !granted.Contains(f)))
                    Add(issues, "FlagGraph", $"Sector '{raid.SectorId}' requires flag '{flag}', which nothing grants.", 0);
            }

            foreach (var offer in Offers(catalog).Where(o => !string.IsNullOrEmpty(o.RequiredFlag) && !granted.Contains(o.RequiredFlag)))
                Add(issues, "FlagGraph", $"Offer '{offer.TypeId}' requires flag '{offer.RequiredFlag}', which nothing grants.", 0);

            // Finish whatever has all its flags until nothing moves; one granter is enough for each. The rest waits
            // for itself. Flags that nothing grants were reported above.
            var obtained = new HashSet<string>(StringComparer.Ordinal);
            var finished = new HashSet<ContractDefinition>();
            while (true)
            {
                var ready = open.Where(o => (o.Previous == null || finished.Contains(o.Previous))
                    && Needs(o.Task).All(f => obtained.Contains(f) || !granted.Contains(f))).Select(o => o.Task).ToList();
                if (ready.Count == 0)
                    break;
                finished.UnionWith(ready);
                obtained.UnionWith(ready.Select(c => c.GrantsFlag).Where(f => !string.IsNullOrEmpty(f)));
                open.RemoveAll(o => finished.Contains(o.Task));
            }
            if (open.Count > 0)
                Add(issues, "FlagGraph", $"Contracts wait for each other's flags: {string.Join(", ", open.Select(o => o.Task.ContractId))}.", 0);

            // A contract tied to a sector also needs whatever opens that sector.
            IEnumerable<string> Needs(ContractDefinition contract)
            {
                var sector = string.IsNullOrEmpty(contract.SectorId) ? null
                    : Raids(catalog).FirstOrDefault(r => string.Equals(r.SectorId, contract.SectorId, StringComparison.OrdinalIgnoreCase));
                return Flags(contract.RequiredFlags).Concat(Flags(sector?.UnlockRequiredFlags));
            }

            IEnumerable<string> Flags(List<string> flags) => (flags ?? new List<string>()).Where(f => !string.IsNullOrEmpty(f));
        }

        /// <summary>
        /// Goods that a quest asks for should come from raids. If they can be bought or crafted after all, the reward
        /// must be worth less than that costs. Standing, essence and unlocks have no price and are not counted.
        /// </summary>
        private static void CheckQuestDeliveries(ContentCatalog catalog, bool assumeFriendlyDiscount, List<EconomyValidationIssue> issues)
        {
            var model = new ValueModel(catalog, null, assumeFriendlyDiscount);
            foreach (var step in QuestSteps(catalog).Where(s => s.Kind == ContractObjectiveKind.DeliverItems))
            {
                var cost = model.CheapestSource(step.TargetItemTypeId) * Math.Max(1, step.TargetCount);
                if (double.IsInfinity(cost))
                    continue;
                var reward = Math.Max(0, step.RewardCredits)
                    + (step.BonusItemAmount > 0 ? model.BestWorth(step.BonusItemTypeId, 0) * step.BonusItemAmount : 0);
                if (reward >= cost - Epsilon)
                    Add(issues, "QuestDeliveryResale", $"Quest '{step.ContractId}' pays {reward:0.##} for goods that cost {cost:0.##}.", reward - cost);
            }
        }

        private static bool IsKey(ContentCatalog catalog, string typeId)
        {
            return string.Equals(catalog.FindItem(typeId)?.Category, "key", StringComparison.OrdinalIgnoreCase);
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

            foreach (var step in QuestSteps(catalog))
            {
                if (step.Kind == ContractObjectiveKind.DeliverItems || !string.IsNullOrEmpty(step.TargetItemTypeId))
                    Check(step.TargetItemTypeId, $"questlines.json '{step.ContractId}' target");
                if (step.BonusItemAmount > 0 || !string.IsNullOrEmpty(step.BonusItemTypeId))
                    Check(step.BonusItemTypeId, $"questlines.json '{step.ContractId}' bonus");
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
                CheckContract(contract, "contracts.json");
            foreach (var step in QuestSteps(catalog))
                CheckContract(step, "questlines.json");

            // Progress is kept by merchant and step, so neither may be missing or appear twice.
            var questlines = (catalog.Questlines?.Questlines ?? new List<QuestlineDefinition>()).Where(q => q != null).ToList();
            foreach (var line in questlines.Where(q => string.IsNullOrEmpty(q.MerchantId) || (catalog.Merchants?.Merchants?.Count > 0 && catalog.FindMerchant(q.MerchantId) == null)))
                Add(issues, "MerchantId", $"questlines.json references unknown merchant '{line.MerchantId}'.", 0);
            foreach (var merchantId in questlines.GroupBy(q => q.MerchantId ?? string.Empty, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
                Add(issues, "QuestlineId", $"questlines.json has more than one questline for '{merchantId}'.", 0);
            foreach (var line in questlines.Where(q => q.Steps == null || q.Steps.Count == 0 || ContractProgressEvaluator.Steps(q).Count() != q.Steps.Count))
                Add(issues, "QuestlineId", $"questlines.json '{line.MerchantId}' has no steps, or one without an id.", 0);
            foreach (var stepId in QuestSteps(catalog).GroupBy(s => s.ContractId, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
                Add(issues, "QuestlineId", $"questlines.json defines step '{stepId}' more than once.", 0);

            void CheckContract(ContractDefinition contract, string file)
            {
                var needsSector = contract.Kind == ContractObjectiveKind.ExtractSector || !string.IsNullOrEmpty(contract.SectorId);
                if (needsSector && !sectors.Contains(contract.SectorId ?? string.Empty))
                    Add(issues, "SectorId", $"{file} '{contract.ContractId}' references unknown sector '{contract.SectorId}'.", 0);
                if (!string.IsNullOrEmpty(contract.IssuerMerchantId) && catalog.FindMerchant(contract.IssuerMerchantId) == null)
                    Add(issues, "MerchantId", $"{file} '{contract.ContractId}' references unknown merchant '{contract.IssuerMerchantId}'.", 0);
            }

            if (catalog.Loot != null)
            {
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.ContainerEmptyChance))
                    Add(issues, "LootChance", "loot.json containerEmptyChance must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.ContainerEmptyRaidSpread))
                    Add(issues, "LootChance", "loot.json containerEmptyRaidSpread must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.ContainerEmptyPlaceSpread))
                    Add(issues, "LootChance", "loot.json containerEmptyPlaceSpread must be between 0 and 1.", 0);
                foreach (var pair in catalog.Loot.ContainerEmptyChanceBySector ?? new Dictionary<string, float>())
                {
                    if (!sectors.Contains(pair.Key))
                        Add(issues, "SectorId", $"loot.json containerEmptyChanceBySector references unknown sector '{pair.Key}'.", 0);
                    if (!RaidLootPolicy.IsValidChance(pair.Value))
                        Add(issues, "LootChance", $"loot.json containerEmptyChanceBySector '{pair.Key}' must be between 0 and 1.", 0);
                }
                foreach (var pair in catalog.Loot.SalvageChanceBySector ?? new Dictionary<string, float>())
                {
                    if (!sectors.Contains(pair.Key))
                        Add(issues, "SectorId", $"loot.json salvageChanceBySector references unknown sector '{pair.Key}'.", 0);
                    if (!RaidLootPolicy.IsValidChance(pair.Value))
                        Add(issues, "LootChance", $"loot.json salvageChanceBySector '{pair.Key}' must be between 0 and 1.", 0);
                    if (!(catalog.Loot.Tiers ?? new List<LootTierConfig>()).Any(t => t?.TierId == catalog.Loot.SalvageTierId))
                        Add(issues, "LootTierId", $"loot.json salvageTierId references unknown loot tier '{catalog.Loot.SalvageTierId}'.", 0);
                }
                foreach (var kind in (catalog.Loot.ContainerKinds ?? new List<ContainerKindConfig>()).Where(k => k != null))
                {
                    if (!RaidLootPolicy.IsValidChance(kind.EmptyChance))
                        Add(issues, "LootChance", $"loot.json containerKinds '{kind.ObjectName}' emptyChance must be between 0 and 1.", 0);
                    if (!(catalog.Loot.Tiers ?? new List<LootTierConfig>()).Any(t => t?.TierId == kind.TierId))
                        Add(issues, "LootTierId", $"loot.json containerKinds '{kind.ObjectName}' references unknown loot tier '{kind.TierId}'.", 0);
                }
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.RichPlaceChance))
                    Add(issues, "LootChance", "loot.json richPlaceChance must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.RichPlaceEmptyChance))
                    Add(issues, "LootChance", "loot.json richPlaceEmptyChance must be between 0 and 1.", 0);
                foreach (var tier in (catalog.Loot.Tiers ?? new List<LootTierConfig>()).Where(t => t != null && !RaidLootPolicy.IsValidChance(t.ExtraRollChance)))
                    Add(issues, "LootChance", $"loot.json '{tier.TierId}' extraRollChance must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.ClearedContainerLootChance))
                    Add(issues, "LootChance", "loot.json clearedContainerLootChance must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.LooseItemKeepChance))
                    Add(issues, "LootChance", "loot.json looseItemKeepChance must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.EnemyDropRaidSpread))
                    Add(issues, "LootChance", "loot.json enemyDropRaidSpread must be between 0 and 1.", 0);
                if (!RaidLootPolicy.IsValidChance(catalog.Loot.NightBonusChance))
                    Add(issues, "LootChance", "loot.json nightBonusChance must be between 0 and 1.", 0);
                foreach (var tier in (catalog.Loot.Tiers ?? new List<LootTierConfig>()).Where(t => t != null && !RaidLootPolicy.IsValidChance(t.DropChance)))
                    Add(issues, "LootChance", $"loot.json '{tier.TierId}' dropChance must be between 0 and 1.", 0);
            }

            var tiers = new HashSet<string>((catalog.Loot?.Tiers ?? new List<LootTierConfig>()).Select(t => t?.TierId ?? string.Empty), StringComparer.Ordinal);
            foreach (var raid in Raids(catalog))
            {
                var used = new List<string> { raid.StandardLootTierId, raid.HighValueLootTierId, raid.LastTransmissionLootTierId };
                used.AddRange((raid.DaytimePatrols ?? new List<DaytimePatrolGroupConfig>()).Where(p => p != null).Select(p => p.DropTierId));
                used.AddRange(HvtRosterPolicy.All(raid).Select(b => b.DropTierId));
                if (raid.FieldCaches?.Enabled == true)
                {
                    used.Add(raid.FieldCaches.LootTierId);
                    used.Add(raid.FieldCaches.GuardDropTierId);
                }
                used.AddRange((raid.PoiDefenders ?? new List<PoiDefenderGroupConfig>())
                    .Where(p => !string.IsNullOrEmpty(p?.DropTierId)).Select(p => p.DropTierId));
                used.AddRange((raid.LandmarkEncounters?.Groups ?? new List<LandmarkGroupConfig>())
                    .Where(p => !string.IsNullOrEmpty(p?.DropTierId)).Select(p => p.DropTierId));
                foreach (var tierId in used.Where(t => !tiers.Contains(t ?? string.Empty)).Distinct())
                    Add(issues, "LootTierId", $"raids.json '{raid.SectorId}' references unknown loot tier '{tierId}'.", 0);

                if (catalog.Merchants?.Merchants?.Count > 0)
                {
                    if (!string.IsNullOrEmpty(raid.HomeFactionId) && catalog.FindMerchant(raid.HomeFactionId) == null)
                        Add(issues, "FactionId", $"raids.json '{raid.SectorId}' homeFactionId references unknown merchant '{raid.HomeFactionId}'.", 0);
                    foreach (var rival in raid.RivalFactionIds ?? new List<string>())
                    {
                        if (string.IsNullOrEmpty(rival) || catalog.FindMerchant(rival) == null)
                            Add(issues, "FactionId", $"raids.json '{raid.SectorId}' rivalFactionIds references unknown merchant '{rival}'.", 0);
                        else if (!string.IsNullOrEmpty(raid.HomeFactionId) && string.Equals(rival, raid.HomeFactionId, StringComparison.OrdinalIgnoreCase))
                            Add(issues, "FactionId", $"raids.json '{raid.SectorId}' rivalFactionIds includes its own homeFactionId '{rival}'.", 0);
                    }
                }
            }
        }

        /// <summary>The playable rectangle, the border around it and the places inside it must fit together.</summary>
        private static void CheckMapLayouts(ContentCatalog catalog, List<EconomyValidationIssue> issues)
        {
            foreach (var raid in Raids(catalog))
            {
                var layout = raid.MapLayout;
                if (layout == null || !layout.Enabled)
                    continue;

                var where = $"raids.json '{raid.SectorId}' mapLayout";
                if (layout.GridSide < 5)
                    Add(issues, "MapLayout", $"{where} gridSide is {layout.GridSide}, less than 5.", 0);
                var width = Span("columns", layout.PlayableColMin, layout.PlayableColMax);
                var height = Span("rows", layout.PlayableRowMin, layout.PlayableRowMax);
                if (width > 0 && height > 0)
                {
                    if ((long)width * height != raid.ExpectedChunkCount)
                        Add(issues, "MapLayout", $"{where} has {width}x{height} playable chunks, but expectedChunkCount is {raid.ExpectedChunkCount}.", 0);
                    CheckBorders(width, height);
                }

                var placed = new HashSet<string>((layout.GridObjects ?? new List<RaidGridObjectConfig>())
                    .Select(g => g?.PresetName).Where(n => !string.IsNullOrEmpty(n)), StringComparer.OrdinalIgnoreCase);
                foreach (var name in (layout.MajorLocationPool ?? new List<string>()).Where(n => n != null && placed.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase))
                    Add(issues, "MapLayout", $"{where} lists '{name}' in both majorLocationPool and gridObjects.", 0);

                // Zero when the range is invalid.
                int Span(string axis, int min, int max)
                {
                    if (min >= 0 && min <= max && max < layout.GridSide)
                        return max - min + 1;
                    Add(issues, "MapLayout", $"{where} playable {axis} {min}..{max} do not fit a grid of {layout.GridSide}.", 0);
                    return 0;
                }

                void CheckBorders(int columns, int rows)
                {
                    var variants = layout.BorderVariants ?? new List<RaidBorderVariantConfig>();
                    for (var i = 0; i < variants.Count; i++)
                    {
                        CheckSide(i, "south", variants[i]?.South, columns);
                        CheckSide(i, "north", variants[i]?.North, columns);
                        CheckSide(i, "west", variants[i]?.West, rows);
                        CheckSide(i, "east", variants[i]?.East, rows);
                    }
                }

                void CheckSide(int variant, string side, List<string> entries, int expected)
                {
                    var names = entries ?? new List<string>();
                    if (names.Count != expected)
                        Add(issues, "MapLayout", $"{where} border variant {variant} {side} has {names.Count} entries instead of {expected}.", 0);
                    foreach (var name in names.Select(n => n ?? string.Empty))
                    {
                        if (Has(name, "cottageTrailer") || Has(name, "border_main_gate_") || name.StartsWith("border_gate_", StringComparison.OrdinalIgnoreCase))
                            Add(issues, "MapLayout", $"{where} border variant {variant} {side} uses '{name}', which cannot stand on an outer border.", 0);
                        // This far south, their skirts reach the edge of the pathfinding grid. "_road_" spares the railroad.
                        else if (side == "south" && layout.PlayableRowMin <= 1 && (Has(name, "_road_") || Has(name, "wolfmanHideout")))
                            Add(issues, "MapLayout", $"{where} border variant {variant} south uses '{name}', which leaves the pathfinding grid there.", 0);
                    }
                }
            }

            bool Has(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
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

        private static IEnumerable<ContractDefinition> QuestSteps(ContentCatalog catalog)
        {
            return ContractProgressEvaluator.Questlines(catalog).SelectMany(ContractProgressEvaluator.Steps).Select(s => s.Contract);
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
            private readonly bool _assumeFriendlyDiscount;
            private readonly Dictionary<string, double> _cost = new Dictionary<string, double>(StringComparer.Ordinal);
            private readonly Dictionary<string, double> _worth = new Dictionary<string, double>(StringComparer.Ordinal);

            public bool Converged { get; }

            public ValueModel(ContentCatalog catalog, RecipeWhitelistEntry extraRecipe = null, bool assumeFriendlyDiscount = false)
            {
                _catalog = catalog;
                _assumeFriendlyDiscount = assumeFriendlyDiscount;
                foreach (var offer in Offers(catalog))
                {
                    if (catalog.FindItem(offer.TypeId) != null)
                        Lower(_cost, offer.TypeId, OfferBuyPrice(offer, catalog, assumeFriendlyDiscount) / (double)Math.Max(1, offer.BundleAmount));
                }

                var recipes = Recipes(catalog).Concat(new[] { extraRecipe, SawConversionRecipe(catalog) }).Where(r => r != null).Where(r => r.OutputAmount > 0 && Ingredients(r).Count > 0).ToList();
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

            /// <summary>Lowest price per unit over all offers; infinity when nobody sells the item.</summary>
            public double CheapestOffer(string typeId)
            {
                return BuyCost(typeId);
            }

            /// <summary>Lowest cost per unit, bought or crafted from bought goods; infinity when it can only be found.</summary>
            public double CheapestSource(string typeId)
            {
                return Cost(typeId);
            }

            /// <summary>The most one undamaged, fully loaded unit brings in, sold directly or crafted onward.</summary>
            public double BestWorth(string typeId, int ammo)
            {
                return Worth(typeId, ammo);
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
                    .Select(o => OfferBuyPrice(o, _catalog, _assumeFriendlyDiscount) / (double)Math.Max(1, o.BundleAmount))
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

            private static RecipeWhitelistEntry SawConversionRecipe(ContentCatalog catalog)
            {
                const string log = "woodLog";
                const string gasoline = "gasoline";
                const string wood = HideoutFortificationCatalog.WoodTypeId;
                if (catalog.FindItem(log) == null || catalog.FindItem(wood) == null || catalog.FindItem(gasoline) == null)
                    return null;
                var fuelPerLog = Math.Ceiling(GeneratorFuelService.BaseSawLogFuelCost * 0.75);
                var fuelPerCan = GeneratorFuelService.GasolineNominalDurability / GeneratorFuelService.DurabilityPerFuelUnit;
                return new RecipeWhitelistEntry
                {
                    OutputTypeId = wood,
                    OutputAmount = HideoutActionService.SawBoardsPerLog,
                    Ingredients = new List<RecipeIngredientSpec>
                    {
                        new RecipeIngredientSpec { TypeId = log, Amount = 1, DurabilityFraction = 1f },
                        new RecipeIngredientSpec { TypeId = gasoline, Amount = 1, DurabilityFraction = (float)(fuelPerLog / fuelPerCan) }
                    }
                };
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
