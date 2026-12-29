using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>
    /// The only committer of generator, oven, med station, radio, powered workbench, table saw, fortification, trap, stash and loadout preset actions.
    /// Every action is worked out on copies and saved in one write, so fuel, credits, essence and items change together or not at all.
    /// </summary>
    public sealed class HideoutActionService : IHideoutActionService
    {
        /// <summary>Boards the table saw cuts from one log.</summary>
        public const int SawBoardsPerLog = 4;

        private const string GasolineTypeId = "gasoline";
        private const string WoodLogTypeId = "woodLog";
        private const float DurabilityEpsilon = 0.001f;
        private const double UnitEpsilon = 1e-4;

        private const string NoProfile = "No campaign is loaded.";
        private const string Busy = "The hideout is closed while a raid or siege is unresolved.";
        private const string NoInventory = "The hideout inventory could not be read.";

        /// <summary>Keeps an inventory without slots at capacity 0 instead of the default capacity.</summary>
        private static readonly BalanceConfig NoFallbackCapacity = new BalanceConfig { StashCapacity = 0, PlayerInventoryCapacity = 0, HotbarCapacity = 0 };

        private readonly ICampaignStore _store;
        private readonly ContentCatalog _catalog;
        private readonly IGeneratorFuelService _fuelService;
        private readonly IOvenPerkService _perkService;

        public HideoutActionService(ICampaignStore store, ContentCatalog catalog, IGeneratorFuelService fuelService, IOvenPerkService perkService)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _fuelService = fuelService ?? throw new ArgumentNullException(nameof(fuelService));
            _perkService = perkService ?? throw new ArgumentNullException(nameof(perkService));
        }

        // ---- generator -------------------------------------------------------------------------

        public HideoutActionQuote QuoteToggleGenerator(CampaignProfile profile, bool turnOn)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.ToggleGenerator);
            return Decide(quote, BusyReason(profile)
                ?? (turnOn && _fuelService.GetCurrentFuelUnits(profile) <= 0 ? "The generator has no fuel." : null));
        }

        public HideoutActionResult SetGeneratorPower(bool turnOn)
        {
            var profile = WithHideout(_store.Current);
            var quote = QuoteToggleGenerator(profile, turnOn);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var message = turnOn ? "Generator running." : "Generator off.";
            if (profile.Hideout.GeneratorOn == turnOn)
            {
                // Already so. Nothing to save.
                return HideoutActionResult.Ok(quote.Action, profile.CampaignRevision, 0, _fuelService.GetCurrentFuelUnits(profile),
                    turnOn, message, 0, profile.Credits);
            }
            var updated = profile.Clone();
            updated.Hideout.GeneratorOn = turnOn;
            return Commit(quote.Action, profile, updated, message);
        }

        public HideoutActionQuote QuoteRefuelGenerator(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference source)
        {
            profile = WithHideout(profile);
            return QuoteRefuel(profile, CopyHome(profile, currentHome), source, out _, out _);
        }

        public HideoutActionResult RefuelGenerator(HomeInventorySnapshot currentHome, NativeItemReference source)
        {
            var profile = WithHideout(_store.Current);
            var home = CopyHome(profile, currentHome);
            var quote = QuoteRefuel(profile, home, source, out var slot, out var container);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var remaining = FuelDurability(slot.Item) - quote.FuelDelta * GeneratorFuelService.DurabilityPerFuelUnit;
            if (remaining <= DurabilityEpsilon)
                container.Slots.Remove(slot);
            else
                slot.Item.Durability = remaining;

            var updated = profile.Clone();
            updated.Hideout.GeneratorFuelUnits = _fuelService.GetCurrentFuelUnits(profile) + quote.FuelDelta;
            return Commit(quote.Action, profile, updated, $"Added {quote.FuelDelta} fuel to the generator.", home);
        }

        private HideoutActionQuote QuoteRefuel(CampaignProfile profile, HomeInventorySnapshot home, NativeItemReference source,
            out SerializedSlot slot, out SerializedInventory container)
        {
            slot = null;
            container = null;
            var refusal = BusyReason(profile) ?? (home == null ? NoInventory : null);
            if (refusal == null)
                refusal = LocateGasoline(home, source, out slot, out container);
            if (refusal != null)
                return Decide(NewQuote(profile, HideoutActionKind.RefuelGenerator), refusal);

            var durability = FuelDurability(slot.Item);
            var quote = _fuelService.QuoteRefuel(profile, durability);
            if (quote.Allowed)
            {
                var used = quote.FuelDelta * GeneratorFuelService.DurabilityPerFuelUnit;
                quote.MaterialDeltas.Add(new HideoutMaterialDelta
                {
                    TypeId = slot.Item.TypeId,
                    Amount = durability - used <= DurabilityEpsilon ? -1 : 0,
                    DurabilityFraction = used / GeneratorFuelService.GasolineNominalDurability,
                    NativeDurabilityDelta = -used
                });
            }
            return quote;
        }

        private static string LocateGasoline(HomeInventorySnapshot home, NativeItemReference source,
            out SerializedSlot slot, out SerializedInventory container)
        {
            var refusal = Locate(home, source, out slot, out container);
            if (refusal != null)
                return refusal;
            var item = slot.Item;
            if (item.IsRecipe || !string.Equals(item.TypeId, GasolineTypeId, StringComparison.Ordinal))
                return "Only gasoline can fuel the generator.";
            if (InventoryOperations.IsIssued(item))
                return "Issued recovery gear cannot be used as fuel.";
            // Cans do not stack. One durability for several cans would not say how much fuel each holds.
            return item.Amount == 1 ? null : "Split the stack and pour one can at a time.";
        }

        private static float FuelDurability(SerializedItem can)
        {
            return can.Durability < 0f
                ? GeneratorFuelService.GasolineNominalDurability
                : Math.Min(GeneratorFuelService.GasolineNominalDurability, can.Durability);
        }

        // ---- radio -----------------------------------------------------------------------------

        public HideoutActionQuote QuoteRadioCallIn(CampaignProfile profile, string merchantId)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.RadioCallIn, GeneratorFuelService.BaseRadioFuelCost);
            quote.CreditsCost = MerchantRotationService.CallInCredits(_catalog);
            return Decide(quote, MerchantRotationService.CallInRefusal(profile, _catalog, _fuelService, merchantId));
        }

        public HideoutActionResult CallMerchant(string merchantId)
        {
            var profile = WithHideout(_store.Current);
            var quote = QuoteRadioCallIn(profile, merchantId);
            return quote.Allowed
                ? Commit(quote.Action, profile, MerchantRotationService.ApplyCallIn(profile, _catalog, _fuelService, merchantId),
                    MerchantRotationService.CallInMessage(_catalog, merchantId), merchantChanged: true)
                : Fail(quote, profile);
        }

        // ---- powered crafting ------------------------------------------------------------------

        public HideoutActionQuote QuotePoweredCraft(CampaignProfile profile, HomeInventorySnapshot currentHome, PoweredRecipeSpec recipe)
        {
            return SimulateCraft(WithHideout(profile), currentHome, recipe, out _);
        }

        public HideoutActionResult ExecutePoweredCraft(HomeInventorySnapshot currentHome, PoweredRecipeSpec recipe)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateCraft(profile, currentHome, recipe, out var home);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(quote.Action, profile, updated, $"Crafted {DisplayName(recipe.OutputTypeId)}.", home);
        }

        /// <summary>Plays the whole craft through on a copy of the inventory, which is only valid if the quote is allowed.</summary>
        private HideoutActionQuote SimulateCraft(CampaignProfile profile, HomeInventorySnapshot currentHome, PoweredRecipeSpec recipe, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var level = RequiredWorkbenchLevel(recipe);
            var quote = NewQuote(profile, HideoutActionKind.PoweredCraft,
                level >= 3 ? GeneratorFuelService.BaseTier3CraftFuelCost
                : level == 2 ? GeneratorFuelService.BaseTier2CraftFuelCost
                : 0);

            var refusal = BusyReason(profile)
                ?? (home == null ? NoInventory : null)
                ?? RecipeRefusal(recipe, level)
                ?? (CapacityPlanResolver.Resolve(profile, _catalog).WorkbenchLevel < level ? $"This recipe needs workbench tier {level}." : null)
                ?? GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost);
            if (refusal != null)
                return Decide(quote, refusal);

            AddMaterialDeltas(quote, recipe.Ingredients);
            quote.Outputs.Add(new RecipeOutputSpec { TypeId = recipe.OutputTypeId, Amount = recipe.OutputAmount, InitialAmmo = recipe.InitialAmmo });
            quote.Outputs.AddRange(Secondary(recipe).Select(o => new RecipeOutputSpec { TypeId = o.TypeId, Amount = o.Amount, InitialAmmo = o.InitialAmmo }));

            if (!TryConsume(home, IngredientNeeds(recipe.Ingredients), out var missing))
                return Decide(quote, $"Not enough {DisplayName(missing)} of your own.");

            foreach (var output in quote.Outputs)
            {
                var item = new SerializedItem { TypeId = output.TypeId, Amount = output.Amount, Ammo = Math.Max(0, output.InitialAmmo) };
                if (ProfileTransaction.Place(item, _catalog, home.PlayerInventory, home.Hotbar) > 0)
                    return Decide(quote, $"There is no room for {DisplayName(output.TypeId)}.");
            }
            return Decide(quote, null);
        }

        private void AddMaterialDeltas(HideoutActionQuote quote, IEnumerable<RecipeIngredientSpec> ingredients)
        {
            foreach (var ingredient in ingredients)
            {
                var partial = ingredient.DurabilityFraction < 1f;
                quote.MaterialDeltas.Add(new HideoutMaterialDelta
                {
                    TypeId = ingredient.TypeId,
                    Amount = -ingredient.Amount,
                    DurabilityFraction = ingredient.DurabilityFraction,
                    NativeDurabilityDelta = partial ? -ingredient.Amount * ingredient.DurabilityFraction * NominalDurability(ingredient.TypeId) : 0f
                });
            }
        }

        private static IEnumerable<Need> IngredientNeeds(IEnumerable<RecipeIngredientSpec> ingredients)
        {
            return ingredients.Select(i => i.DurabilityFraction < 1f
                ? new Need(i.TypeId, 0, i.Amount * (double)i.DurabilityFraction, false)
                : new Need(i.TypeId, i.Amount, 0, false));
        }

        private string RecipeRefusal(PoweredRecipeSpec recipe, int level)
        {
            if (recipe == null)
                return "No recipe was selected.";
            if (level < 2)
                return "This recipe does not need the generator.";
            var wellFormed = recipe.OutputAmount > 0
                && _catalog.FindItem(recipe.OutputTypeId) != null
                && recipe.Ingredients != null && recipe.Ingredients.Count > 0
                && recipe.Ingredients.All(i => i != null && i.Amount > 0 && i.DurabilityFraction > 0f)
                && Secondary(recipe).All(o => o.Amount > 0 && _catalog.FindItem(o.TypeId) != null);
            var allowed = wellFormed && (WhitelistMatches(recipe).Any()
                || EconomyCalculator.ValidateNativeRecipeMarket(recipe.OutputTypeId, recipe.OutputAmount, recipe.InitialAmmo,
                    recipe.Ingredients, recipe.SecondaryOutputs, _catalog));
            return allowed ? null : "That cannot be crafted here.";
        }

        /// <summary>
        /// The tier the recipe names, but never below the whitelist's tier for it or, for a native variant that the
        /// whitelist does not list, below the lowest tier at which its product may be made at all.
        /// </summary>
        private int RequiredWorkbenchLevel(PoweredRecipeSpec recipe)
        {
            if (recipe == null)
                return 0;
            var listed = WhitelistMatches(recipe).ToList();
            if (listed.Count == 0)
                listed = Whitelist().Where(r => string.Equals(r.OutputTypeId, recipe.OutputTypeId, StringComparison.Ordinal)).ToList();
            return listed.Count == 0 ? recipe.WorkbenchLevel : Math.Max(recipe.WorkbenchLevel, listed.Min(r => r.WorkbenchLevel));
        }

        private IEnumerable<RecipeWhitelistEntry> WhitelistMatches(PoweredRecipeSpec recipe)
        {
            var inputs = Signature(recipe.Ingredients);
            var extras = Signature(recipe.SecondaryOutputs);
            return Whitelist().Where(r => string.Equals(r.OutputTypeId, recipe.OutputTypeId, StringComparison.Ordinal)
                && r.OutputAmount == recipe.OutputAmount
                && r.InitialAmmo == recipe.InitialAmmo
                && Signature(r.Ingredients) == inputs
                && Signature(r.SecondaryOutputs) == extras);
        }

        private IEnumerable<RecipeWhitelistEntry> Whitelist()
        {
            return (_catalog.Recipes?.Recipes ?? new List<RecipeWhitelistEntry>()).Where(r => r != null);
        }

        private static string Signature(IEnumerable<RecipeIngredientSpec> ingredients)
        {
            return Join((ingredients ?? new List<RecipeIngredientSpec>()).Where(i => i != null)
                .Select(i => FormattableString.Invariant($"{i.Amount * Math.Min(1f, i.DurabilityFraction):0.###} {i.TypeId}")));
        }

        private static string Signature(IEnumerable<RecipeOutputSpec> outputs)
        {
            return Join((outputs ?? new List<RecipeOutputSpec>()).Where(o => o != null)
                .Select(o => FormattableString.Invariant($"{o.Amount} {o.TypeId} {o.InitialAmmo}")));
        }

        private static string Join(IEnumerable<string> parts)
        {
            return string.Join(" + ", parts.OrderBy(p => p, StringComparer.Ordinal));
        }

        private static List<RecipeOutputSpec> Secondary(PoweredRecipeSpec recipe)
        {
            return (recipe.SecondaryOutputs ?? new List<RecipeOutputSpec>()).Where(o => o != null).ToList();
        }

        // ---- powered weapon upgrades -----------------------------------------------------------

        /// <summary>How many upgrades one melee weapon can carry at a workbench tier.</summary>
        public static int GetMeleeUpgradeSlots(int workbenchLevel) => workbenchLevel >= 3 ? 2 : workbenchLevel >= 2 ? 1 : 0;

        public HideoutActionQuote QuotePoweredWeaponUpgrade(CampaignProfile profile, HomeInventorySnapshot currentHome, PoweredWeaponUpgradeSpec upgrade)
        {
            return SimulateWeaponUpgrade(WithHideout(profile), currentHome, upgrade, out _);
        }

        public HideoutActionResult ExecutePoweredWeaponUpgrade(HomeInventorySnapshot currentHome, PoweredWeaponUpgradeSpec upgrade)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateWeaponUpgrade(profile, currentHome, upgrade, out var home);
            if (!quote.Allowed)
                return Fail(quote, profile);

            Locate(home, upgrade.Target, out var slot, out _);
            var updated = profile.Clone();
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(quote.Action, profile, updated, $"Upgraded {DisplayName(slot.Item.TypeId)}.", home);
        }

        /// <summary>Plays the whole upgrade through on a copy of the inventory, which is only valid if the quote is allowed.</summary>
        private HideoutActionQuote SimulateWeaponUpgrade(CampaignProfile profile, HomeInventorySnapshot currentHome, PoweredWeaponUpgradeSpec upgrade, out HomeInventorySnapshot home)
        {
            home = CopyHome(profile, currentHome);
            var quote = NewQuote(profile, HideoutActionKind.PoweredWeaponUpgrade, GeneratorFuelService.BaseWeaponUpgradeFuelCost);
            var workbenchLevel = CapacityPlanResolver.Resolve(profile, _catalog).WorkbenchLevel;

            SerializedSlot slot = null;
            SerializedInventory container = null;
            var refusal = BusyReason(profile)
                ?? (home == null ? NoInventory : null)
                ?? (IsWellFormed(upgrade) ? null : "That upgrade cannot be installed here.")
                ?? (workbenchLevel < 2 ? "Weapon upgrades need workbench tier 2." : null)
                ?? Locate(home, upgrade.Target, out slot, out container);
            refusal = refusal
                ?? UpgradeTargetRefusal(slot.Item, upgrade.UpgradeId, workbenchLevel)
                ?? GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost);
            if (refusal != null)
                return Decide(quote, refusal);

            AddMaterialDeltas(quote, upgrade.Ingredients);

            // Out of reach while the materials are taken, then back in the same slot.
            container.Slots.Remove(slot);
            if (!TryConsume(home, IngredientNeeds(upgrade.Ingredients), out var missing))
                return Decide(quote, $"Not enough {DisplayName(missing)} of your own.");
            slot.Item.UpgradeIds = slot.Item.UpgradeIds ?? new List<string>();
            slot.Item.UpgradeIds.Add(upgrade.UpgradeId);
            InventoryOperations.SetSlot(container, slot.Index, slot.Item);
            return Decide(quote, null);
        }

        private bool IsWellFormed(PoweredWeaponUpgradeSpec upgrade)
        {
            return upgrade != null
                && !string.IsNullOrEmpty(upgrade.UpgradeId)
                && upgrade.Ingredients != null && upgrade.Ingredients.Count > 0
                && upgrade.Ingredients.All(i => i != null && i.Amount > 0 && i.DurabilityFraction > 0f && _catalog.FindItem(i.TypeId) != null);
        }

        private string UpgradeTargetRefusal(SerializedItem item, string upgradeId, int workbenchLevel)
        {
            if (item.IsRecipe)
                return "That cannot be upgraded.";
            if (InventoryOperations.IsIssued(item))
                return "Issued recovery gear cannot be upgraded.";
            if (_catalog.FindItem(item.TypeId)?.IsMeleeWeapon != true)
                return "Only melee weapons can be upgraded.";
            var installed = item.UpgradeIds ?? new List<string>();
            if (installed.Contains(upgradeId, StringComparer.Ordinal))
                return "That upgrade is already installed.";
            return installed.Count >= GetMeleeUpgradeSlots(workbenchLevel) ? "No upgrade slots left on this weapon." : null;
        }

        // ---- powered repairs -------------------------------------------------------------------

        /// <summary>
        /// The price of a repair. Power buys the workbench discount, so it is only used at the hideout and only when
        /// the discount lowers something. Any other repair is quoted unpowered at the full native price.
        /// </summary>
        public RepairQuote QuoteRepair(CampaignProfile profile, HomeInventorySnapshot currentHome, NativeItemReference target,
            IReadOnlyList<RepairRequirementEntry> originalRequirements, float targetMaxDurability, bool inHideout)
        {
            profile = WithHideout(profile);
            var plan = CapacityPlanResolver.Resolve(profile, _catalog);
            var original = CopyRequirements(originalRequirements);
            var quote = new RepairQuote
            {
                CampaignRevision = profile?.CampaignRevision ?? 0,
                TargetContainerKind = target?.ContainerKind ?? string.Empty,
                TargetSlotIndex = target?.SlotIndex ?? -1,
                TargetInstanceId = target?.InstanceId ?? string.Empty,
                TargetTypeId = target?.TypeId ?? string.Empty,
                TargetMaxDurability = targetMaxDurability,
                InHideout = inHideout,
                WorkbenchLevel = plan.WorkbenchLevel,
                OriginalRequirements = original,
                EffectiveRequirements = CopyRequirements(original)
            };

            var home = CopyHome(profile, currentHome);
            SerializedSlot slot = null;
            SerializedInventory container = null;
            var refusal = profile == null ? NoProfile
                : home == null ? NoInventory
                : Locate(home, target, out slot, out container) ?? RepairTargetRefusal(slot.Item, targetMaxDurability);
            if (slot != null)
            {
                quote.TargetContainerKind = KindOf(home, container);
                quote.TargetSlotIndex = slot.Index;
                quote.TargetInstanceId = slot.Item.InstanceId;
                quote.TargetTypeId = slot.Item.TypeId;
            }

            if (inHideout)
            {
                var perkDiscount = _perkService.ResolveModifiers(profile).BonusRepairDiscountFraction;
                quote.DiscountFraction = Math.Max(0f, Math.Min(0.60f, plan.RepairDiscountFraction + perkDiscount));
                var discounted = Discount(original, quote.DiscountFraction);
                quote.DiscountReducesCost = original.Where((o, i) => discounted[i].Amount < o.Amount
                    || discounted[i].DurabilityFraction < o.DurabilityFraction - 0.0001f).Any();
                quote.BaseFuelCost = quote.DiscountReducesCost ? GeneratorFuelService.BaseRepairFuelCost : 0;
                var fuelCost = _fuelService.ResolveFuelCost(profile, quote.BaseFuelCost);
                quote.UsesGeneratorPower = quote.DiscountReducesCost
                    && refusal == null
                    && BusyReason(profile) == null
                    && !InventoryOperations.IsIssued(slot.Item) // only the player's own gear gets the discount
                    && _fuelService.IsPowerAvailable(profile, fuelCost);
                if (quote.UsesGeneratorPower)
                {
                    quote.ResolvedFuelCost = fuelCost;
                    quote.EffectiveRequirements = discounted;
                }
            }

            if (refusal == null)
            {
                container.Slots.Remove(slot); // the item under repair is not a material
                if (!TryConsume(home, RepairNeeds(quote.EffectiveRequirements), out var missing))
                    refusal = $"Not enough {DisplayName(missing)} of your own.";
            }
            quote.CanExecute = refusal == null;
            quote.RefusalReason = refusal ?? string.Empty;
            return quote;
        }

        public HideoutActionResult ExecutePoweredRepair(HomeInventorySnapshot currentHome, RepairQuote quote)
        {
            const HideoutActionKind kind = HideoutActionKind.PoweredRepair;
            var profile = WithHideout(_store.Current);
            var refusal = BusyReason(profile);
            if (refusal != null)
                return Fail(kind, profile, refusal);
            if (quote == null || !quote.InHideout || !quote.UsesGeneratorPower || !quote.CanExecute)
                return Fail(kind, profile, "This is not a powered repair.");
            if (quote.CampaignRevision != profile.CampaignRevision)
                return Fail(kind, profile, "The campaign changed in the meantime. Try again.");

            var fuelCost = _fuelService.ResolveFuelCost(profile, GeneratorFuelService.BaseRepairFuelCost);
            refusal = GeneratorFuelService.PowerRefusal(_fuelService, profile, fuelCost);
            if (refusal != null)
                return Fail(kind, profile, refusal);

            var home = CopyHome(profile, currentHome);
            if (home == null)
                return Fail(kind, profile, NoInventory);
            if (string.IsNullOrEmpty(quote.TargetInstanceId))
                return Fail(kind, profile, "No item was selected.");
            refusal = Locate(home, new NativeItemReference
            {
                ContainerKind = quote.TargetContainerKind,
                SlotIndex = quote.TargetSlotIndex,
                InstanceId = quote.TargetInstanceId,
                TypeId = quote.TargetTypeId
            }, out var slot, out var container);
            refusal = refusal
                ?? (InventoryOperations.IsIssued(slot.Item) ? "Issued recovery gear cannot be repaired with generator power." : null)
                ?? RepairTargetRefusal(slot.Item, quote.TargetMaxDurability);
            if (refusal != null)
                return Fail(kind, profile, refusal);

            // Out of reach while the materials are taken, then back in the same slot.
            container.Slots.Remove(slot);
            if (!TryConsume(home, RepairNeeds(CopyRequirements(quote.EffectiveRequirements)), out var missing))
                return Fail(kind, profile, $"Not enough {DisplayName(missing)} of your own.");
            slot.Item.Durability = quote.TargetMaxDurability;
            InventoryOperations.SetSlot(container, slot.Index, slot.Item);

            var updated = profile.Clone();
            GeneratorFuelService.Spend(updated, fuelCost);
            return Commit(kind, profile, updated, $"Repaired {DisplayName(slot.Item.TypeId)}.", home);
        }

        private static string RepairTargetRefusal(SerializedItem item, float maxDurability)
        {
            if (!(maxDurability > 0f) || float.IsInfinity(maxDurability) || item.IsRecipe)
                return "That cannot be repaired.";
            return item.Durability < 0f || item.Durability >= maxDurability - DurabilityEpsilon
                ? "That does not need repairs."
                : null;
        }

        /// <summary>
        /// The workbench discount, as the plugin's RepairCostScope applies it to native repairs. Whole items round
        /// down but never below one. The smaller discount leaves amounts of one or two alone, unless nothing at all
        /// would be saved; then one item comes off the first entry that can spare it.
        /// </summary>
        private static List<RepairRequirementEntry> Discount(List<RepairRequirementEntry> original, float discount)
        {
            var result = CopyRequirements(original);
            if (discount <= 0f)
                return result;
            var keep = 1f - discount;
            var smallestReduced = discount >= 0.25f ? 1 : 3;
            var saved = false;
            foreach (var entry in result)
            {
                if (entry.DurabilityFraction > 0f)
                {
                    entry.DurabilityFraction *= keep;
                    saved = true;
                }
                else if (entry.Amount >= smallestReduced)
                {
                    // The margin absorbs float error.
                    var lowered = Math.Max(1, (int)Math.Floor(entry.Amount * keep + 0.001f));
                    saved |= lowered < entry.Amount;
                    entry.Amount = lowered;
                }
            }
            if (!saved)
            {
                var spare = result.FirstOrDefault(e => e.Amount >= 2);
                if (spare != null)
                    spare.Amount--;
            }
            return result;
        }

        private static List<RepairRequirementEntry> CopyRequirements(IEnumerable<RepairRequirementEntry> requirements)
        {
            return (requirements ?? Enumerable.Empty<RepairRequirementEntry>()).Where(r => r != null).Select(r => r.Clone()).ToList();
        }

        /// <summary>As in the game, a durability cost replaces the amount and is drained from one single item.</summary>
        private static IEnumerable<Need> RepairNeeds(IEnumerable<RepairRequirementEntry> requirements)
        {
            return requirements.Select(r => r.DurabilityFraction > 0f
                ? new Need(r.TypeId, 0, r.DurabilityFraction, true)
                : new Need(r.TypeId, r.Amount, 0, false));
        }

        // ---- med station and oven --------------------------------------------------------------

        public HideoutActionQuote QuotePrepareEmergencyTreatment(CampaignProfile profile)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.PrepareEmergencyTreatment, GeneratorFuelService.BaseEmergencyTreatmentFuelCost);
            return Decide(quote, BusyReason(profile)
                ?? ((profile.Upgrades?.MedStationLevel ?? 0) < 1 ? "Emergency treatment needs a Med Station." : null)
                ?? (profile.Hideout.PreparedEmergencyTreatment ? "An emergency treatment is already prepared." : null)
                ?? GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost));
        }

        public HideoutActionResult PrepareEmergencyTreatment()
        {
            var profile = WithHideout(_store.Current);
            var quote = QuotePrepareEmergencyTreatment(profile);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Hideout.PreparedEmergencyTreatment = true;
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(quote.Action, profile, updated, "Emergency treatment prepared for the next raid.");
        }

        public HideoutActionQuote QuoteCookEssenceBatch(CampaignProfile profile)
        {
            return QuoteCookEssenceBatch(profile, null);
        }

        public HideoutActionQuote QuoteCookEssenceBatch(CampaignProfile profile, HomeInventorySnapshot currentHome)
        {
            return SimulateCookEssenceBatch(WithHideout(profile), currentHome, out _, out _);
        }

        public HideoutActionResult CookEssenceBatch()
        {
            return CookEssenceBatch(null);
        }

        public HideoutActionResult CookEssenceBatch(HomeInventorySnapshot currentHome)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateCookEssenceBatch(profile, currentHome, out var home, out var consumedSpecimens);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Hideout.RawEssence -= quote.EssenceCost;
            updated.Hideout.CookedEssence += quote.EssenceOutput;
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(
                quote.Action,
                profile,
                updated,
                $"Cooked {quote.EssenceOutput} essence (-{quote.ResolvedFuelCost} fuel).",
                consumedSpecimens > 0 ? home : null);
        }

        public HideoutActionQuote QuoteCookAllEssence(CampaignProfile profile, HomeInventorySnapshot currentHome)
        {
            return SimulateCookAllEssence(WithHideout(profile), currentHome, out _, out _, out _);
        }

        public HideoutActionResult CookAllEssence(HomeInventorySnapshot currentHome)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateCookAllEssence(profile, currentHome, out var updated, out var home, out var consumedAny);
            if (!quote.Allowed)
                return Fail(quote, profile);

            return Commit(
                quote.Action,
                profile,
                updated,
                $"+{quote.EssenceOutput} COOKED ({quote.BatchCount}x, -{quote.ResolvedFuelCost} FUEL)",
                consumedAny ? home : null);
        }

        private HideoutActionQuote SimulateCookAllEssence(
            CampaignProfile profile,
            HomeInventorySnapshot currentHome,
            out CampaignProfile workingProfile,
            out HomeInventorySnapshot workingHome,
            out bool consumedAnySpecimens)
        {
            consumedAnySpecimens = false;
            workingProfile = profile?.Clone();
            workingHome = currentHome != null ? CopyHome(profile, currentHome) : null;
            var total = NewQuote(profile, HideoutActionKind.CookAllEssence);
            if (workingProfile == null)
                return Decide(total, NoProfile);

            var mergedDeltas = new Dictionary<string, int>(StringComparer.Ordinal);
            HideoutActionQuote firstRefusal = null;
            for (var i = 0; i < 50; i++)
            {
                var batch = SimulateCookEssenceBatch(workingProfile, workingHome, out var nextHome, out var consumedSpecimens);
                if (!batch.Allowed)
                {
                    firstRefusal = batch;
                    break;
                }
                total.BatchCount++;
                total.BaseFuelCost += batch.BaseFuelCost;
                total.ResolvedFuelCost += batch.ResolvedFuelCost;
                total.EssenceCost += batch.EssenceCost;
                total.EssenceOutput += batch.EssenceOutput;
                foreach (var delta in batch.MaterialDeltas)
                    mergedDeltas[delta.TypeId] = (mergedDeltas.TryGetValue(delta.TypeId, out var prev) ? prev : 0) + delta.Amount;

                workingProfile.Hideout.RawEssence -= batch.EssenceCost;
                workingProfile.Hideout.CookedEssence += batch.EssenceOutput;
                GeneratorFuelService.Spend(workingProfile, batch.ResolvedFuelCost);
                if (consumedSpecimens > 0)
                {
                    workingHome = nextHome;
                    consumedAnySpecimens = true;
                }
            }

            if (total.BatchCount == 0)
            {
                var refusal = firstRefusal != null ? firstRefusal.RefusalReason : "Nothing to cook.";
                return Decide(total, refusal);
            }

            foreach (var kv in mergedDeltas.OrderBy(k => k.Key, StringComparer.Ordinal))
                total.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = kv.Key, Amount = kv.Value });
            return Decide(total, null);
        }
        public static int CountSpecimenEssence(HomeInventorySnapshot home, ContentCatalog catalog)
        {
            if (home == null || catalog == null)
                return 0;
            var total = 0;
            foreach (var inventory in Containers(home))
            {
                foreach (var item in InventoryOperations.EnumerateItems(inventory))
                {
                    if (!IsCookableSpecimen(item, catalog, out var value))
                        continue;
                    total += value * item.Amount;
                }
            }
            return total;
        }

        private HideoutActionQuote SimulateCookEssenceBatch(
            CampaignProfile profile,
            HomeInventorySnapshot currentHome,
            out HomeInventorySnapshot home,
            out int consumedSpecimens)
        {
            consumedSpecimens = 0;
            home = currentHome != null ? CopyHome(profile, currentHome) : null;
            var quote = NewQuote(profile, HideoutActionKind.CookEssenceBatch, GeneratorFuelService.BaseOvenCookFuelCost);

            var refusal = BusyReason(profile);
            if (refusal != null)
                return Decide(quote, refusal);

            var maxBatch = _perkService.GetMaxCookBatch(profile);
            var bonusOutput = _perkService.ResolveModifiers(profile).BonusCookEssenceOutput;

            // Pick specimens closest to spoiling first, then backpack -> hotbar -> stash -> furniture.
            var candidates = new List<(SerializedInventory Inventory, SerializedSlot Slot, int Value, double DurabilityFraction, int Order)>();
            if (home != null)
            {
                var containers = Containers(home).ToList();
                for (var order = 0; order < containers.Count; order++)
                {
                    var inventory = containers[order];
                    if (inventory?.Slots == null)
                        continue;
                    foreach (var slot in inventory.Slots)
                    {
                        if (!IsCookableSpecimen(slot?.Item, _catalog, out var value))
                            continue;
                        var entry = _catalog.FindItem(slot.Item.TypeId);
                        var nominal = entry != null && entry.NominalDurability > 0f ? entry.NominalDurability : 100f;
                        var frac = slot.Item.Durability < 0f
                            ? 1.0
                            : Math.Max(0.0, Math.Min(1.0, slot.Item.Durability / nominal));
                        candidates.Add((inventory, slot, value, frac, order));
                    }
                }
            }

            var ordered = candidates
                .OrderBy(c => c.DurabilityFraction)
                .ThenBy(c => c.Order)
                .ThenBy(c => c.Slot.Index)
                .ToList();

            var specimenTotal = 0;
            var usedByType = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var candidate in ordered)
            {
                var amount = candidate.Slot.Item.Amount;
                var taken = 0;
                for (var i = 0; i < amount; i++)
                {
                    var remaining = maxBatch - specimenTotal;
                    if (specimenTotal == 0 && candidate.Value > maxBatch)
                    {
                        specimenTotal += candidate.Value;
                        taken = 1;
                        break;
                    }
                    if (candidate.Value > remaining)
                        break;
                    specimenTotal += candidate.Value;
                    taken++;
                }
                if (taken <= 0)
                    continue;
                consumedSpecimens += taken;
                usedByType[candidate.Slot.Item.TypeId] = (usedByType.TryGetValue(candidate.Slot.Item.TypeId, out var prev) ? prev : 0) + taken;
                if (taken >= amount)
                    candidate.Inventory.Slots.Remove(candidate.Slot);
                else
                    candidate.Slot.Item.Amount -= taken;

                if (specimenTotal >= maxBatch)
                    break;
            }

            var bankedRaw = Math.Max(0, profile?.Hideout?.RawEssence ?? 0);
            var rawUsed = Math.Min(bankedRaw, Math.Max(0, maxBatch - specimenTotal));
            foreach (var kv in usedByType.OrderBy(k => k.Key, StringComparer.Ordinal))
                quote.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = kv.Key, Amount = -kv.Value });
            quote.EssenceCost = rawUsed;
            var baseOutput = specimenTotal + rawUsed;
            quote.EssenceOutput = baseOutput > 0 ? baseOutput + bonusOutput : 0;

            return Decide(quote, (baseOutput < 1 ? "Needs glowing or night mushrooms, odd meat, insects, eggs or fish." : null)
                ?? GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost));
        }

        private static bool IsCookableSpecimen(SerializedItem item, ContentCatalog catalog, out int essenceValue)
        {
            essenceValue = 0;
            if (InventoryOperations.IsEmpty(item) || InventoryOperations.IsIssued(item) || item.IsRecipe)
                return false;
            var entry = catalog?.FindItem(item.TypeId);
            if (entry == null || entry.EssenceValue <= 0)
                return false;
            essenceValue = entry.EssenceValue;
            return true;
        }

        public HideoutActionQuote QuoteUnlockPerk(CampaignProfile profile, string branchId, int rank)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.UnlockPerk);
            quote.EssenceCost = FindPerk(branchId, rank)?.CookedEssenceCost ?? 0;
            var allowed = _perkService.CanUnlockPerk(profile, branchId, rank, out var reason);
            return Decide(quote, BusyReason(profile) ?? (allowed ? null : reason));
        }

        public HideoutActionResult UnlockPerk(string branchId, int rank)
        {
            var profile = WithHideout(_store.Current);
            var quote = QuoteUnlockPerk(profile, branchId, rank);
            var perk = FindPerk(branchId, rank);
            if (!quote.Allowed || perk == null)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Hideout.CookedEssence -= quote.EssenceCost;
            updated.Hideout.PerkRanks[perk.BranchId] = rank;
            if (!string.IsNullOrEmpty(perk.SkillId))
                RecordUnlockedSkill(updated.Hideout, perk.SkillId);
            return Commit(quote.Action, profile, updated, $"{perk.Title} unlocked.");
        }

        public HideoutActionQuote QuoteUnlockSkill(CampaignProfile profile, string skillId)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.UnlockPerk);
            quote.EssenceCost = _perkService.FindSkill(skillId)?.CookedEssenceCost ?? 0;
            var allowed = _perkService.CanUnlockSkill(profile, skillId, out var reason);
            return Decide(quote, BusyReason(profile) ?? (allowed ? null : reason));
        }

        public HideoutActionResult UnlockSkill(string skillId)
        {
            var profile = WithHideout(_store.Current);
            var quote = QuoteUnlockSkill(profile, skillId);
            var skill = _perkService.FindSkill(skillId);
            if (!quote.Allowed || skill == null)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Hideout.CookedEssence -= quote.EssenceCost;
            RecordUnlockedSkill(updated.Hideout, skill.SkillId);
            if (!string.IsNullOrEmpty(skill.LegacyBranchId) && skill.LegacyRank > 0)
            {
                var current = 0;
                foreach (var entry in updated.Hideout.PerkRanks)
                {
                    if (string.Equals(entry.Key, skill.LegacyBranchId, StringComparison.OrdinalIgnoreCase))
                        current = Math.Max(current, entry.Value);
                }
                updated.Hideout.PerkRanks[skill.LegacyBranchId] = Math.Max(current, skill.LegacyRank);
            }
            return Commit(quote.Action, profile, updated, "IMPRINTED: " + skill.Title);
        }

        public HideoutActionQuote QuotePurgeSkills(CampaignProfile profile)
        {
            profile = WithHideout(profile);
            var quote = NewQuote(profile, HideoutActionKind.PurgeSkills);
            quote.CreditsCost = OvenPerkService.PurgeSkillsCreditCost;
            quote.EssenceOutput = _perkService.GetTotalSpentEssence(profile);
            var count = _perkService.GetUnlockedSkillCount(profile);
            var refusal = BusyReason(profile)
                ?? (count == 0 ? "NO IMPRINTS TO PURGE" : null)
                ?? (profile.Credits < OvenPerkService.PurgeSkillsCreditCost ? $"NEED {OvenPerkService.PurgeSkillsCreditCost} CR" : null);
            return Decide(quote, refusal);
        }

        public HideoutActionResult PurgeSkills()
        {
            var profile = WithHideout(_store.Current);
            var quote = QuotePurgeSkills(profile);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Credits -= quote.CreditsCost;
            updated.Hideout.CookedEssence += quote.EssenceOutput;
            updated.Hideout.UnlockedSkills.Clear();
            updated.Hideout.PerkRanks.Clear();
            // Barricades built with the barricade skill are stronger than the save allows without it.
            foreach (var record in (updated.Hideout.Fortifications ?? new List<HideoutFortificationRecord>()).Where(r => r != null))
            {
                record.MaxBarricadeHealth = Math.Min(record.MaxBarricadeHealth, MaxBarricadeHealth(updated, record));
                record.BarricadeHealth = Math.Min(record.BarricadeHealth, record.MaxBarricadeHealth);
            }
            updated.Hideout.GeneratorFuelUnits = Math.Min(updated.Hideout.GeneratorFuelUnits, HideoutState.BaseGeneratorCapacity);
            if (updated.Hideout.GeneratorFuelUnits == 0)
                updated.Hideout.GeneratorOn = false;
            return Commit(quote.Action, profile, updated,
                $"PURGED: +{quote.EssenceOutput} COOKED (-{quote.CreditsCost} CR)");
        }

        private static void RecordUnlockedSkill(HideoutState hideout, string skillId)
        {
            if (hideout.UnlockedSkills == null)
                hideout.UnlockedSkills = new List<string>();
            if (!hideout.UnlockedSkills.Any(s => string.Equals(s, skillId, StringComparison.OrdinalIgnoreCase)))
                hideout.UnlockedSkills.Add(skillId);
        }

        private HideoutPerkDefinition FindPerk(string branchId, int rank)
        {
            return _perkService.GetAllPerks().FirstOrDefault(p => p.Rank == rank && string.Equals(p.BranchId, branchId, StringComparison.OrdinalIgnoreCase));
        }

        // ---- fortifications --------------------------------------------------------------------

        // Manual work: none of these actions needs the generator or uses fuel.

        public HideoutActionQuote QuoteBarricadeFixture(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId)
        {
            return SimulateBarricade(WithHideout(profile), currentHome, fixtureId, out _, out _);
        }

        public HideoutActionResult BarricadeFixture(HomeInventorySnapshot currentHome, string fixtureId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateBarricade(profile, currentHome, fixtureId, out var home, out var record);
            return CommitFixture(quote, profile, home, record, "Barricade built.");
        }

        private HideoutActionQuote SimulateBarricade(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId,
            out HomeInventorySnapshot home, out HideoutFortificationRecord record)
        {
            var quote = NewQuote(profile, HideoutActionKind.BarricadeFixture);
            var refusal = LocateFixture(profile, currentHome, fixtureId, out home, out record)
                ?? (record.DoorDestroyed ? "Rebuild the door first." : null)
                ?? (record.Barricaded ? "That is already barricaded." : null)
                ?? PayMaterials(quote, home, HideoutFortificationCatalog.BarricadeWoodCost, HideoutFortificationCatalog.BarricadeNailCost);
            if (refusal != null)
                return Decide(quote, refusal);

            record.Barricaded = true;
            record.MaxBarricadeHealth = MaxBarricadeHealth(profile, record);
            record.BarricadeHealth = record.MaxBarricadeHealth;
            record.BarricadePlayerBuilt = true;
            return Decide(quote, null);
        }

        public HideoutActionQuote QuoteRebuildDoor(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId)
        {
            return SimulateRebuild(WithHideout(profile), currentHome, fixtureId, out _, out _);
        }

        public HideoutActionResult RebuildDoor(HomeInventorySnapshot currentHome, string fixtureId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateRebuild(profile, currentHome, fixtureId, out var home, out var record);
            return CommitFixture(quote, profile, home, record, "Door rebuilt.");
        }

        private HideoutActionQuote SimulateRebuild(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId,
            out HomeInventorySnapshot home, out HideoutFortificationRecord record)
        {
            var quote = NewQuote(profile, HideoutActionKind.RebuildDoor);
            var refusal = LocateFixture(profile, currentHome, fixtureId, out home, out record)
                ?? (IsDoor(record) ? null : "Only doors can be rebuilt.")
                ?? (record.DoorDestroyed ? null : "That door is still standing.")
                ?? PayMaterials(quote, home, HideoutFortificationCatalog.RebuildDoorWoodCost, HideoutFortificationCatalog.RebuildDoorNailCost);
            if (refusal != null)
                return Decide(quote, refusal);

            record.DoorDestroyed = false;
            record.MaxDoorHealth = HideoutFortificationCatalog.DefaultDoorHealth;
            record.DoorHealth = HideoutFortificationCatalog.DefaultDoorHealth;
            RemoveBarricade(record);
            return Decide(quote, null);
        }

        public HideoutActionQuote QuoteRepairFixture(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId)
        {
            return SimulateFixtureRepair(WithHideout(profile), currentHome, fixtureId, out _, out _);
        }

        public HideoutActionResult RepairFixture(HomeInventorySnapshot currentHome, string fixtureId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateFixtureRepair(profile, currentHome, fixtureId, out var home, out var record);
            return CommitFixture(quote, profile, home, record, "Fortification repaired.");
        }

        private HideoutActionQuote SimulateFixtureRepair(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId,
            out HomeInventorySnapshot home, out HideoutFortificationRecord record)
        {
            var quote = NewQuote(profile, HideoutActionKind.RepairFixture);
            var refusal = LocateFixture(profile, currentHome, fixtureId, out home, out record)
                ?? (record.DoorDestroyed ? "Rebuild the door first." : null);
            if (refusal != null)
                return Decide(quote, refusal);

            // The perk also strengthens barricades that were built before it was unlocked, once they are repaired.
            var maxBarricade = MaxBarricadeHealth(profile, record);
            var damaged = (record.Barricaded && record.BarricadeHealth < maxBarricade)
                || (IsDoor(record) && record.DoorHealth < record.MaxDoorHealth);
            refusal = (damaged ? null : "That does not need repairs.")
                ?? PayMaterials(quote, home, HideoutFortificationCatalog.RepairWoodCost, HideoutFortificationCatalog.RepairNailCost);
            if (refusal != null)
                return Decide(quote, refusal);

            if (record.Barricaded)
            {
                record.MaxBarricadeHealth = maxBarricade;
                record.BarricadeHealth = maxBarricade;
            }
            if (IsDoor(record))
                record.DoorHealth = record.MaxDoorHealth;
            return Decide(quote, null);
        }

        public HideoutActionQuote QuoteDismantleFortification(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId)
        {
            return SimulateDismantle(WithHideout(profile), currentHome, fixtureId, out _, out _);
        }

        public HideoutActionResult DismantleFortification(HomeInventorySnapshot currentHome, string fixtureId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateDismantle(profile, currentHome, fixtureId, out var home, out var record);
            return CommitFixture(quote, profile, home, record, "Barricade dismantled.");
        }

        private HideoutActionQuote SimulateDismantle(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId,
            out HomeInventorySnapshot home, out HideoutFortificationRecord record)
        {
            var quote = NewQuote(profile, HideoutActionKind.DismantleFortification);
            var refusal = LocateFixture(profile, currentHome, fixtureId, out home, out record)
                ?? (record.Barricaded ? null : "There is no barricade to dismantle.")
                ?? (record.BarricadePlayerBuilt ? null : "Original barricade cannot be salvaged.");
            if (refusal != null)
                return Decide(quote, refusal);

            HideoutFortificationCatalog.GetDismantleRefund(record.Kind, record.BarricadeHealth, record.MaxBarricadeHealth, out var wood, out var nails);
            AddOutput(quote, HideoutFortificationCatalog.WoodTypeId, wood);
            AddOutput(quote, HideoutFortificationCatalog.NailTypeId, nails);
            refusal = PlaceOutputs(quote, home);
            if (refusal != null)
                return Decide(quote, refusal);

            RemoveBarricade(record);
            return Decide(quote, null);
        }

        /// <summary>
        /// Copies the inventory and finds the fixture's state: a copy of its saved record or, as records are sparse,
        /// the layout's baseline. Returns why the fixture cannot be worked on, or null.
        /// </summary>
        private string LocateFixture(CampaignProfile profile, HomeInventorySnapshot currentHome, string fixtureId,
            out HomeInventorySnapshot home, out HideoutFortificationRecord record)
        {
            home = CopyHome(profile, currentHome);
            record = null;
            var refusal = BusyReason(profile) ?? (home == null ? NoInventory : null);
            if (refusal != null)
                return refusal;
            var hideout = profile.Hideout;
            var spec = HideoutFortificationCatalog.FindSpec(hideout, fixtureId);
            if (spec == null)
                return "That cannot be fortified.";
            record = HideoutFortificationCatalog.ResolveEffective(hideout, fixtureId, BarricadeMultiplier(profile));
            record.Kind = spec.Kind; // the layout decides, whatever the save says
            return null;
        }

        private HideoutActionResult CommitFixture(HideoutActionQuote quote, CampaignProfile profile, HomeInventorySnapshot home,
            HideoutFortificationRecord record, string message)
        {
            if (!quote.Allowed)
                return Fail(quote, profile);
            var updated = profile.Clone();
            var records = updated.Hideout.Fortifications;
            var index = records.FindIndex(r => string.Equals(r.FixtureId, record.FixtureId, StringComparison.Ordinal));
            if (index < 0)
                records.Add(record);
            else
                records[index] = record;
            return Commit(quote.Action, profile, updated, message, home);
        }

        private float BarricadeMultiplier(CampaignProfile profile)
        {
            return _perkService.ResolveModifiers(profile).BarricadeHpMultiplier;
        }

        private int MaxBarricadeHealth(CampaignProfile profile, HideoutFortificationRecord record)
        {
            return HideoutFortificationCatalog.ComputeMaxBarricadeHealth(record.Kind, BarricadeMultiplier(profile));
        }

        private static bool IsDoor(HideoutFortificationRecord record)
        {
            return string.Equals(record.Kind, HideoutFortificationCatalog.KindDoor, StringComparison.OrdinalIgnoreCase);
        }

        private static void RemoveBarricade(HideoutFortificationRecord record)
        {
            record.Barricaded = false;
            record.BarricadeHealth = 0;
            record.BarricadePlayerBuilt = false;
        }

        /// <summary>Lists the price in the quote and takes it from the copied inventory. Returns what is missing, or null.</summary>
        private string PayMaterials(HideoutActionQuote quote, HomeInventorySnapshot home, int wood, int nails)
        {
            quote.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = HideoutFortificationCatalog.WoodTypeId, Amount = -wood });
            quote.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = HideoutFortificationCatalog.NailTypeId, Amount = -nails });
            var needs = quote.MaterialDeltas.Select(d => new Need(d.TypeId, -d.Amount, 0, false));
            return TryConsume(home, needs, out var missing) ? null : $"Not enough {DisplayName(missing)} of your own.";
        }

        private static void AddOutput(HideoutActionQuote quote, string typeId, int amount)
        {
            if (amount > 0)
                quote.Outputs.Add(new RecipeOutputSpec { TypeId = typeId, Amount = amount });
        }

        /// <summary>Puts salvage into the copied inventory, the stash last. Returns why it does not all fit, or null.</summary>
        private string PlaceOutputs(HideoutActionQuote quote, HomeInventorySnapshot home)
        {
            foreach (var output in quote.Outputs)
            {
                var item = new SerializedItem { TypeId = output.TypeId, Amount = output.Amount, Origin = ItemOrigin.Standard };
                if (ProfileTransaction.Place(item, _catalog, home.PlayerInventory, home.Hotbar, home.Stash) > 0)
                    return $"There is no room for {DisplayName(output.TypeId)}.";
            }
            return null;
        }

        // ---- traps -----------------------------------------------------------------------------

        public HideoutActionQuote QuotePlaceTrap(CampaignProfile profile, HomeInventorySnapshot currentHome, TrapPlacementRequest request)
        {
            return SimulatePlaceTrap(WithHideout(profile), currentHome, request, out _, out _);
        }

        public HideoutActionResult PlaceTrap(HomeInventorySnapshot currentHome, TrapPlacementRequest request)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulatePlaceTrap(profile, currentHome, request, out var home, out var typeId);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            // Always last: callers read the last committed record to spawn the live trap.
            updated.Hideout.PlacedTraps.Add(new HideoutTrapRecord
            {
                TrapId = Guid.NewGuid().ToString("N"),
                TypeId = typeId,
                WorldX = request.WorldX,
                WorldY = request.WorldY,
                WorldZ = request.WorldZ,
                RotationY = request.RotationY,
                Armed = true,
                Triggered = false,
                PlayerBuilt = true
            });
            return Commit(quote.Action, profile, updated, $"Placed {DisplayName(typeId)}.", home);
        }

        private HideoutActionQuote SimulatePlaceTrap(CampaignProfile profile, HomeInventorySnapshot currentHome, TrapPlacementRequest request,
            out HomeInventorySnapshot home, out string typeId)
        {
            home = CopyHome(profile, currentHome);
            typeId = null;
            SerializedSlot slot = null;
            SerializedInventory container = null;
            var quote = NewQuote(profile, HideoutActionKind.PlaceTrap);
            var refusal = BusyReason(profile)
                ?? (home == null ? NoInventory : null)
                ?? (request?.Source == null ? "No trap was selected." : null)
                ?? (IsFinite(request.WorldX) && IsFinite(request.WorldY) && IsFinite(request.WorldZ) && IsFinite(request.RotationY)
                    ? null : "A trap cannot be placed there.")
                ?? ((profile.Hideout.PlacedTraps?.Count ?? 0) >= HideoutFortificationCatalog.MaxPlacedTraps
                    ? $"No more than {HideoutFortificationCatalog.MaxPlacedTraps} traps can be placed." : null)
                ?? (IsTrapSource(request.Source.ContainerKind) ? null : "Traps can only be placed from the backpack, hotbar or stash.")
                ?? Locate(home, request.Source, out slot, out container)
                ?? (slot.Item.IsRecipe || !HideoutFortificationCatalog.IsSupportedTrapType(slot.Item.TypeId) ? "That is not a trap." : null)
                ?? (InventoryOperations.IsIssued(slot.Item) ? "Issued recovery gear cannot be placed as a trap." : null);
            if (refusal != null)
                return Decide(quote, refusal);

            typeId = slot.Item.TypeId;
            quote.MaterialDeltas.Add(new HideoutMaterialDelta { TypeId = typeId, Amount = -1 });
            if (--slot.Item.Amount == 0)
                container.Slots.Remove(slot);
            return Decide(quote, null);
        }

        public HideoutActionQuote QuoteDisarmTrap(CampaignProfile profile, HomeInventorySnapshot currentHome, string trapId)
        {
            return SimulateDisarm(WithHideout(profile), currentHome, trapId, out _, out _);
        }

        public HideoutActionResult DisarmTrap(HomeInventorySnapshot currentHome, string trapId)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateDisarm(profile, currentHome, trapId, out var home, out var typeId);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            updated.Hideout.PlacedTraps.RemoveAt(updated.Hideout.PlacedTraps.FindIndex(t => IsTrap(t, trapId)));
            return Commit(quote.Action, profile, updated, $"Removed {DisplayName(typeId)}.", home);
        }

        private HideoutActionQuote SimulateDisarm(CampaignProfile profile, HomeInventorySnapshot currentHome, string trapId,
            out HomeInventorySnapshot home, out string typeId)
        {
            home = CopyHome(profile, currentHome);
            typeId = null;
            var quote = NewQuote(profile, HideoutActionKind.DisarmTrap);
            var refusal = BusyReason(profile) ?? (home == null ? NoInventory : null);
            if (refusal != null)
                return Decide(quote, refusal);
            var trap = string.IsNullOrEmpty(trapId) ? null : profile.Hideout.PlacedTraps?.FirstOrDefault(t => IsTrap(t, trapId));
            if (trap == null)
                return Decide(quote, "That trap is no longer there.");

            typeId = trap.TypeId;
            AddTrapSalvage(quote, trap);
            return Decide(quote, PlaceOutputs(quote, home));
        }

        // ---- table saw ---------------------------------------------------------------------------

        /// <summary>Prices sawing this many logs, or as many as possible when <paramref name="logCount"/> is zero or less.</summary>
        public HideoutActionQuote QuoteSawLogs(CampaignProfile profile, HomeInventorySnapshot currentHome, int logCount)
        {
            return SimulateSaw(WithHideout(profile), currentHome, logCount, out _, out _);
        }

        public HideoutActionResult SawLogs(HomeInventorySnapshot currentHome, int logCount)
        {
            var profile = WithHideout(_store.Current);
            var quote = SimulateSaw(profile, currentHome, logCount, out var home, out var count);
            if (!quote.Allowed)
                return Fail(quote, profile);

            var updated = profile.Clone();
            GeneratorFuelService.Spend(updated, quote.ResolvedFuelCost);
            return Commit(quote.Action, profile, updated,
                $"Sawed {count} {(count == 1 ? "log" : "logs")} into {count * SawBoardsPerLog} boards (-{quote.ResolvedFuelCost} fuel).", home);
        }

        /// <summary>
        /// Saws on a copy of the inventory, which is only valid if the quote is allowed. Fuel is priced per log, so
        /// that a batch never gets a better rounding of the engineer discount than single logs do.
        /// </summary>
        private HideoutActionQuote SimulateSaw(CampaignProfile profile, HomeInventorySnapshot currentHome, int logCount,
            out HomeInventorySnapshot home, out int count)
        {
            var source = CopyHome(profile, currentHome);
            home = source;
            count = 0;
            var quote = NewQuote(profile, HideoutActionKind.SawLogs, GeneratorFuelService.BaseSawLogFuelCost);
            var perLogFuel = quote.ResolvedFuelCost;
            var refusal = BusyReason(profile) ?? (source == null ? NoInventory : null);
            if (refusal != null)
                return Decide(quote, refusal);

            var available = Containers(source).Sum(i => ProfileTransaction.CountOwnedIn(i, WoodLogTypeId, _catalog));
            refusal = (available == 0 ? "No wood logs available." : null)
                ?? GeneratorFuelService.PowerRefusal(_fuelService, profile, perLogFuel)
                ?? (logCount > available ? $"Not enough {DisplayName(WoodLogTypeId)} of your own." : null);
            if (refusal != null)
                return Decide(quote, refusal);

            if (logCount > 0)
            {
                SetSawBatch(quote, logCount, perLogFuel);
                refusal = GeneratorFuelService.PowerRefusal(_fuelService, profile, quote.ResolvedFuelCost);
                if (refusal != null)
                    return Decide(quote, refusal);
            }

            // Largest batch first: using up a stack frees its slot, so two logs can fit where one does not.
            var most = logCount > 0 ? logCount : Math.Min(available, _fuelService.GetCurrentFuelUnits(profile) / perLogFuel);
            var least = logCount > 0 ? logCount : 1;
            for (var batch = most; batch >= least; batch--)
            {
                var attempt = source.Clone();
                if (!TrySaw(attempt, batch))
                    continue;
                home = attempt;
                count = batch;
                SetSawBatch(quote, batch, perLogFuel);
                return Decide(quote, null);
            }
            return Decide(quote, $"{NoRoomForBoards} for {least * SawBoardsPerLog} boards.");
        }

        /// <summary>How the refusal begins when the boards do not fit anywhere.</summary>
        public const string NoRoomForBoards = "Not enough stash or backpack space";

        private static void SetSawBatch(HideoutActionQuote quote, int logs, int perLogFuel)
        {
            quote.BaseFuelCost = GeneratorFuelService.BaseSawLogFuelCost * logs;
            quote.ResolvedFuelCost = perLogFuel * logs;
            quote.FuelDelta = -quote.ResolvedFuelCost;
            quote.MaterialDeltas = new List<HideoutMaterialDelta> { new HideoutMaterialDelta { TypeId = WoodLogTypeId, Amount = logs } };
            quote.Outputs = new List<RecipeOutputSpec>
            {
                new RecipeOutputSpec { TypeId = HideoutFortificationCatalog.WoodTypeId, Amount = logs * SawBoardsPerLog }
            };
        }

        /// <summary>Swaps logs for boards, which go to the stash and then the backpack. When it fails, the inventory is left half done.</summary>
        private bool TrySaw(HomeInventorySnapshot home, int logs)
        {
            if (!TryTake(home, new Need(WoodLogTypeId, logs, 0, false)))
                return false;
            var boards = new SerializedItem
            {
                TypeId = HideoutFortificationCatalog.WoodTypeId,
                Amount = logs * SawBoardsPerLog,
                Durability = -1f,
                Origin = ItemOrigin.Standard
            };
            return ProfileTransaction.Place(boards, _catalog, home.Stash, home.PlayerInventory) == 0;
        }

        // ---- stash and loadout presets -----------------------------------------------------------

        public HideoutActionResult SortStash(HomeInventorySnapshot currentHome)
        {
            const HideoutActionKind kind = HideoutActionKind.SortStash;
            var profile = WithHideout(_store.Current);
            var home = CopyHome(profile, currentHome);
            var refusal = BusyReason(profile) ?? (home == null ? NoInventory : null);
            if (refusal != null)
                return Fail(kind, profile, refusal);

            var result = StashOrganizer.SortAndMerge(home.Stash, _catalog);
            if (!result.Changed)
            {
                return HideoutActionResult.Ok(kind, profile.CampaignRevision, 0, _fuelService.GetCurrentFuelUnits(profile),
                    profile.Hideout.GeneratorOn, "Stash is already sorted.", 0, profile.Credits);
            }
            home.Stash = result.Stash;
            return Commit(kind, profile, profile.Clone(), result.StacksBefore == result.StacksAfter
                ? "Stash sorted."
                : $"Stash sorted ({result.StacksBefore} -> {result.StacksAfter} stacks).", home);
        }

        /// <summary>Remembers which items are carried and where. Issued gear and recipes are left out, and no item moves.</summary>
        public HideoutActionResult SaveLoadoutPreset(HomeInventorySnapshot currentHome, int slot, string name)
        {
            const HideoutActionKind kind = HideoutActionKind.SaveLoadoutPreset;
            var profile = WithHideout(_store.Current);
            var home = CopyHome(profile, currentHome);
            var refusal = BusyReason(profile) ?? PresetSlotRefusal(slot) ?? (home == null ? NoInventory : null);
            if (refusal != null)
                return Fail(kind, profile, refusal);

            var preset = new LoadoutPreset { Name = string.IsNullOrWhiteSpace(name) ? DefaultPresetName(slot) : name.Trim() };
            preset.Entries.AddRange(PresetEntries(home.Hotbar, true));
            preset.Entries.AddRange(PresetEntries(home.PlayerInventory, false));
            if (preset.Entries.Count == 0)
                return Fail(kind, profile, "You are not carrying anything that can be saved.");

            var updated = profile.Clone();
            updated.LoadoutPresets = CampaignProfile.NormalizeLoadoutPresets(updated.LoadoutPresets);
            updated.LoadoutPresets[slot] = preset;
            return Commit(kind, profile, updated, $"Saved {preset.Name}.");
        }

        private static IEnumerable<LoadoutPresetEntry> PresetEntries(SerializedInventory inventory, bool hotbar)
        {
            return inventory.Slots.Where(s => IsPresetItem(s.Item)).Select(s => new LoadoutPresetEntry
            {
                TypeId = s.Item.TypeId,
                Amount = s.Item.Amount,
                PreferredSlot = s.Index,
                PutInHotbar = hotbar
            });
        }

        /// <summary>
        /// Whether the whole preset can be equipped. <see cref="LoadoutEquipQuote.Missing"/> is only filled in when a
        /// shortfall is what stands in the way, so that a partial equip may be offered.
        /// </summary>
        public LoadoutEquipQuote QuoteEquipPreset(CampaignProfile profile, HomeInventorySnapshot currentHome, int slot)
        {
            return SimulateEquip(profile, currentHome, slot, false, out _, out _);
        }

        public HideoutActionResult EquipLoadoutPreset(HomeInventorySnapshot currentHome, int slot, bool allowPartial)
        {
            const HideoutActionKind kind = HideoutActionKind.EquipLoadoutPreset;
            var profile = WithHideout(_store.Current);
            var quote = SimulateEquip(profile, currentHome, slot, allowPartial, out var home, out var name);
            if (!quote.Allowed)
                return Fail(kind, profile, quote.RefusalReason);

            var message = $"Equipped {name}.";
            if (quote.Missing.Count > 0)
                message += " " + MissingSummary(quote.Missing);
            return Commit(kind, profile, profile.Clone(), message, home);
        }

        /// <summary>Plays the whole equip through on a copy of the inventory, which is only valid if the quote is allowed.</summary>
        private LoadoutEquipQuote SimulateEquip(CampaignProfile profile, HomeInventorySnapshot currentHome, int slot, bool allowPartial,
            out HomeInventorySnapshot home, out string name)
        {
            var quote = new LoadoutEquipQuote();
            home = CopyHome(profile, currentHome);
            name = string.Empty;
            quote.RefusalReason = BusyReason(profile) ?? PresetSlotRefusal(slot) ?? (home == null ? NoInventory : null) ?? string.Empty;
            if (quote.RefusalReason.Length > 0)
                return quote;

            var preset = CampaignProfile.NormalizeLoadoutPresets(profile.LoadoutPresets)[slot];
            var entries = (preset?.Entries ?? new List<LoadoutPresetEntry>())
                .Where(e => e != null && !string.IsNullOrEmpty(e.TypeId) && e.Amount > 0).ToList();
            if (entries.Count == 0)
            {
                quote.RefusalReason = "That kit is empty.";
                return quote;
            }
            name = string.IsNullOrWhiteSpace(preset.Name) ? DefaultPresetName(slot) : preset.Name;

            var before = InventoryOperations.EnumerateItems(home).Select(i => i.Clone()).ToList();
            var pool = TakeOwnCarried(home.Hotbar).Concat(TakeOwnCarried(home.PlayerInventory)).ToList();
            var storage = home;
            var gathered = entries.Select(e => Gather(e, pool, storage)).ToList();

            if (!PlaceGathered(home, entries, gathered))
            {
                quote.RefusalReason = "Not enough carried slots.";
                return quote;
            }

            quote.Missing = MissingItems(entries, gathered);
            if (quote.Missing.Count > 0 && !allowPartial)
            {
                quote.RefusalReason = MissingSummary(quote.Missing);
                return quote;
            }

            foreach (var item in pool.Where(i => !InventoryOperations.IsEmpty(i)))
            {
                if (InventoryOperations.AddItem(home.Stash, item, _catalog) == 0)
                    continue;
                quote.Missing.Clear();
                quote.RefusalReason = "Not enough stash room.";
                return quote;
            }
            foreach (var item in InventoryOperations.EnumerateItems(home.Stash))
                item.ShouldBeActive = false;

            StashOrganizer.RequireConserved(before, InventoryOperations.EnumerateItems(home));
            quote.Allowed = true;
            return quote;
        }

        /// <summary>Empties the inventory except for issued gear, which stays in its slots.</summary>
        private static List<SerializedItem> TakeOwnCarried(SerializedInventory inventory)
        {
            var own = inventory.Slots.Where(s => !InventoryOperations.IsIssued(s.Item)).ToList();
            inventory.Slots.RemoveAll(own.Contains);
            return own.Select(s => s.Item).ToList();
        }

        /// <summary>
        /// Takes what the entry asks for, or as much as there is: the best items in the pool, then in the
        /// stash, then in furniture. Whole stacks keep their identity, and the part taken off a larger stack gets a new one.
        /// </summary>
        private List<SerializedItem> Gather(LoadoutPresetEntry entry, List<SerializedItem> pool, HomeInventorySnapshot home)
        {
            var pieces = new List<SerializedItem>();
            var needed = entry.Amount;
            var maxStack = _catalog.FindItem(entry.TypeId)?.MaxStack ?? 0;
            var furniture = InventoryOperations.EnumerateFurnitureInventories(home).SelectMany(InventoryOperations.EnumerateItems);
            foreach (var source in Best(pool).Concat(Best(InventoryOperations.EnumerateItems(home.Stash))).Concat(Best(furniture)))
            {
                if (needed == 0)
                    break;
                var piece = source.Clone();
                piece.Amount = Math.Min(needed, source.Amount);
                if (piece.Amount < source.Amount)
                    piece.InstanceId = Guid.NewGuid().ToString("N");
                source.Amount -= piece.Amount;
                needed -= piece.Amount;

                var target = pieces.FirstOrDefault(p => p.Amount + piece.Amount <= maxStack && InventoryOperations.CanMerge(p, piece));
                if (target != null)
                    target.Amount += piece.Amount;
                else
                    pieces.Add(piece);
            }
            pool.RemoveAll(InventoryOperations.IsEmpty);
            foreach (var inventory in InventoryOperations.EnumerateStorageInventories(home))
                inventory.Slots.RemoveAll(s => InventoryOperations.IsEmpty(s.Item));
            return pieces;

            List<SerializedItem> Best(IEnumerable<SerializedItem> items) => items
                .Where(i => IsPresetItem(i) && string.Equals(i.TypeId, entry.TypeId, StringComparison.Ordinal))
                .OrderByDescending(StashOrganizer.DurabilityRank)
                .ThenByDescending(i => i.Ammo)
                .ThenByDescending(i => i.Amount)
                .ToList();
        }

        /// <summary>
        /// Every entry gets its own slot first. Only then are the others placed: entries whose slot is taken or gone,
        /// and items that could not share a stack with the rest of their entry.
        /// </summary>
        private static bool PlaceGathered(HomeInventorySnapshot home, List<LoadoutPresetEntry> entries, List<List<SerializedItem>> gathered)
        {
            var rest = new List<(LoadoutPresetEntry Entry, SerializedItem Item)>();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var inventory = entry.PutInHotbar ? home.Hotbar : home.PlayerInventory;
                var fits = entry.PreferredSlot >= 0 && gathered[i].Count > 0
                    && InventoryOperations.FindFreeSlot(inventory, entry.PreferredSlot) == entry.PreferredSlot;
                if (fits)
                    InventoryOperations.SetSlot(inventory, entry.PreferredSlot, gathered[i][0]);
                rest.AddRange(gathered[i].Skip(fits ? 1 : 0).Select(item => (entry, item)));
            }

            foreach (var (entry, item) in rest)
            {
                var inventory = entry.PutInHotbar && InventoryOperations.FindFreeSlot(home.Hotbar) >= 0 ? home.Hotbar : home.PlayerInventory;
                var index = InventoryOperations.FindFreeSlot(inventory);
                if (index < 0)
                    return false;
                InventoryOperations.SetSlot(inventory, index, item);
            }
            return true;
        }

        private static List<LoadoutPresetMissingItem> MissingItems(List<LoadoutPresetEntry> entries, List<List<SerializedItem>> gathered)
        {
            return entries.Select((e, i) => (e.TypeId, Wanted: e.Amount, Found: gathered[i].Sum(p => p.Amount)))
                .GroupBy(x => x.TypeId, StringComparer.Ordinal)
                .Select(g => new LoadoutPresetMissingItem { TypeId = g.Key, Wanted = g.Sum(x => x.Wanted), Found = g.Sum(x => x.Found) })
                .Where(m => m.Found < m.Wanted)
                .ToList();
        }

        private string MissingSummary(IEnumerable<LoadoutPresetMissingItem> missing)
        {
            return "Missing: " + string.Join(", ", missing.Select(m => $"{DisplayName(m.TypeId)} ({m.Found}/{m.Wanted})")) + ".";
        }

        private static bool IsPresetItem(SerializedItem item)
        {
            return !InventoryOperations.IsEmpty(item) && !InventoryOperations.IsIssued(item)
                && !item.IsRecipe && string.IsNullOrEmpty(item.RecipeFor);
        }

        private static string PresetSlotRefusal(int slot)
        {
            return slot >= 0 && slot < CampaignProfile.LoadoutPresetSlots ? null : "There is no such kit.";
        }

        private static string DefaultPresetName(int slot)
        {
            return "KIT " + (slot + 1);
        }

        /// <summary>Unbroken glass is picked up again. Metal traps become scrap, and less or none once they have gone off.</summary>
        private static void AddTrapSalvage(HideoutActionQuote quote, HideoutTrapRecord trap)
        {
            var ready = trap.Armed && !trap.Triggered;
            switch (trap.TypeId)
            {
                case HideoutFortificationCatalog.TrapBrokenGlass:
                    AddOutput(quote, HideoutFortificationCatalog.TrapBrokenGlass, trap.Triggered ? 0 : 1);
                    break;
                case HideoutFortificationCatalog.TrapBearTrap:
                    AddOutput(quote, HideoutFortificationCatalog.ScrapTypeId, ready ? 2 : 1);
                    break;
                case HideoutFortificationCatalog.TrapChainTrap:
                    AddOutput(quote, HideoutFortificationCatalog.ScrapTypeId, ready ? 2 : 0);
                    break;
            }
        }

        private static bool IsTrap(HideoutTrapRecord trap, string trapId)
        {
            return trap != null && string.Equals(trap.TrapId, trapId, StringComparison.Ordinal);
        }

        /// <summary>Stricter than <see cref="Locate"/>: the container has to be named, by its own name.</summary>
        private static bool IsTrapSource(string kind)
        {
            return string.Equals(kind, "backpack", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "hotbar", StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, "stash", StringComparison.OrdinalIgnoreCase)
                || InventoryOperations.TryParseFurnitureContainerId(kind, out _);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // ---- items -----------------------------------------------------------------------------

        /// <summary>Whole items or, if <see cref="Units"/> is set, item durability counted in full items.</summary>
        private struct Need
        {
            public readonly string TypeId;
            public readonly int Amount;
            public readonly double Units;
            public readonly bool FromOneItem;

            public Need(string typeId, int amount, double units, bool fromOneItem)
            {
                TypeId = typeId ?? string.Empty;
                Amount = amount;
                Units = units;
                FromOneItem = fromOneItem;
            }
        }

        /// <summary>
        /// Takes owned materials, carried ones before stored ones and never issued gear. When it fails, the inventory
        /// is left half used, so it only ever runs on copies.
        /// </summary>
        private bool TryConsume(HomeInventorySnapshot home, IEnumerable<Need> needs, out string missingTypeId)
        {
            // Whole items first, so that a partly drained item is not then taken for a whole one.
            foreach (var need in needs.OrderBy(n => n.Units > 0 ? 1 : 0).ToList())
            {
                missingTypeId = need.TypeId;
                if (!(need.Units > 0 ? TryDrain(home, need) : TryTake(home, need)))
                    return false;
            }
            missingTypeId = null;
            return true;
        }

        private bool TryTake(HomeInventorySnapshot home, Need need)
        {
            var left = need.Amount;
            foreach (var inventory in Containers(home))
            {
                if (left <= 0)
                    break;
                var taken = Math.Min(left, ProfileTransaction.CountOwnedIn(inventory, need.TypeId, _catalog));
                ProfileTransaction.TakeOwnedFrom(inventory, need.TypeId, taken, _catalog);
                left -= taken;
            }
            return left <= 0;
        }

        private bool TryDrain(HomeInventorySnapshot home, Need need)
        {
            var nominal = NominalDurability(need.TypeId);
            // The most worn item first, which leaves the fewest part-used items behind.
            var sources = Containers(home).SelectMany(inventory => (inventory.Slots ?? new List<SerializedSlot>())
                    .Where(s => s != null && IsOwned(s.Item, need.TypeId))
                    .OrderBy(s => TopFraction(s.Item, nominal))
                    .Select(s => new { Inventory = inventory, Slot = s }))
                .ToList();
            if (need.FromOneItem)
                sources = sources.Where(s => (s.Slot.Item.Amount > 1 ? 1.0 : TopFraction(s.Slot.Item, nominal)) >= need.Units - UnitEpsilon).Take(1).ToList();

            var left = need.Units;
            foreach (var source in sources)
            {
                if (left <= UnitEpsilon)
                    break;
                var item = source.Slot.Item;
                var held = item.Amount - 1 + TopFraction(item, nominal);
                var used = Math.Min(left, held);
                left -= used;
                var remaining = held - used;
                if (remaining * nominal <= DurabilityEpsilon)
                {
                    source.Inventory.Slots.Remove(source.Slot);
                    continue;
                }
                item.Amount = (int)Math.Ceiling(remaining - UnitEpsilon);
                var top = remaining - (item.Amount - 1);
                item.Durability = top >= 1.0 - UnitEpsilon ? -1f : (float)(top * nominal);
            }
            return left <= UnitEpsilon;
        }

        /// <summary>How full the only, or topmost, item of a stack is. A negative durability means full.</summary>
        private static double TopFraction(SerializedItem item, float nominal)
        {
            return item.Durability < 0f ? 1.0 : Math.Min(1.0, item.Durability / (double)nominal);
        }

        private static bool IsOwned(SerializedItem item, string typeId)
        {
            return !InventoryOperations.IsEmpty(item)
                && !InventoryOperations.IsIssued(item)
                && !item.IsRecipe
                && string.Equals(item.TypeId, typeId, StringComparison.Ordinal);
        }

        private float NominalDurability(string typeId)
        {
            var nominal = _catalog.FindItem(typeId)?.NominalDurability ?? 0f;
            return nominal > 0f ? nominal : 100f;
        }

        private string DisplayName(string typeId)
        {
            return _catalog.FindItem(typeId)?.DisplayName ?? typeId;
        }

        private static IEnumerable<SerializedInventory> Containers(HomeInventorySnapshot home)
        {
            return new[] { home.PlayerInventory, home.Hotbar, home.Stash }.Concat(InventoryOperations.EnumerateFurnitureInventories(home));
        }

        /// <summary>
        /// Finds a referenced item by its instance id, or by its slot if it has none. The container and slot have to
        /// agree with the reference when it names a container. The secure pouch is not part of the home inventory
        /// and is never searched.
        /// </summary>
        private static string Locate(HomeInventorySnapshot home, NativeItemReference reference, out SerializedSlot slot, out SerializedInventory container)
        {
            slot = null;
            container = null;
            var kind = reference?.ContainerKind;
            var hasKind = !string.IsNullOrEmpty(kind);
            var hasId = !string.IsNullOrEmpty(reference?.InstanceId);
            if (!hasId && !hasKind)
                return "No item was selected.";

            var searched = Containers(home);
            if (hasKind)
            {
                var named = ContainerOf(home, kind);
                if (named == null)
                    return "Items can only be used from the backpack, hotbar or stash.";
                searched = new[] { named };
            }

            foreach (var inventory in searched)
            {
                var found = inventory.Slots.FirstOrDefault(s => s != null && !InventoryOperations.IsEmpty(s.Item)
                    && (!hasId || string.Equals(s.Item.InstanceId, reference.InstanceId, StringComparison.Ordinal))
                    && (!hasKind || (hasId && reference.SlotIndex < 0) || s.Index == reference.SlotIndex));
                if (found == null || (!string.IsNullOrEmpty(reference.TypeId) && !string.Equals(found.Item.TypeId, reference.TypeId, StringComparison.Ordinal)))
                    continue;
                slot = found;
                container = inventory;
                return null;
            }
            return "That item is no longer there.";
        }

        private static SerializedInventory ContainerOf(HomeInventorySnapshot home, string kind)
        {
            if (InventoryOperations.TryParseFurnitureContainerId(kind, out var containerId))
            {
                return home.FurnitureContainers
                    .FirstOrDefault(c => string.Equals(c.ContainerId, containerId, StringComparison.OrdinalIgnoreCase))?.Inventory;
            }
            switch (kind.ToLowerInvariant())
            {
                case "backpack":
                case "playerinventory":
                case "player_inventory":
                    return home.PlayerInventory;
                case "hotbar":
                    return home.Hotbar;
                case "stash":
                    return home.Stash;
                default:
                    return null;
            }
        }

        private static string KindOf(HomeInventorySnapshot home, SerializedInventory container)
        {
            var furniture = home.FurnitureContainers.FirstOrDefault(c => ReferenceEquals(c.Inventory, container));
            return furniture != null ? InventoryOperations.MakeFurnitureKind(furniture.ContainerId)
                : ReferenceEquals(container, home.Hotbar) ? "hotbar"
                : ReferenceEquals(container, home.Stash) ? "stash"
                : "backpack";
        }

        /// <summary>
        /// A repaired copy of the live inventory, as the campaign store makes one before saving it: instance ids are
        /// unique, also against the secure pouch and the overflow. The caller's snapshot is never touched.
        /// </summary>
        private static HomeInventorySnapshot CopyHome(CampaignProfile profile, HomeInventorySnapshot currentHome)
        {
            if (currentHome == null)
                return null;
            var stored = InventoryOperations.EnumerateItems(profile?.SecurePouch)
                .Concat((profile?.OverflowItems ?? new List<SerializedItem>()).Where(i => !InventoryOperations.IsEmpty(i)))
                .Select(i => i.InstanceId)
                .Where(id => !string.IsNullOrEmpty(id));
            var ids = new HashSet<string>(stored, StringComparer.Ordinal);
            var home = InventoryOperations.Sanitize(currentHome, NoFallbackCapacity, ids);
            home.SelectedHotbarIndex = currentHome.SelectedHotbarIndex;
            return home;
        }

        // ---- transactions ----------------------------------------------------------------------

        /// <summary>The profile, or a copy with the default hideout if it has none.</summary>
        private static CampaignProfile WithHideout(CampaignProfile profile)
        {
            return profile == null || profile.Hideout != null ? profile : profile.Clone();
        }

        private static string BusyReason(CampaignProfile profile)
        {
            return profile == null ? NoProfile
                : profile.ActiveRun != null || profile.ActiveSiege != null ? Busy
                : null;
        }

        private HideoutActionQuote NewQuote(CampaignProfile profile, HideoutActionKind kind, int baseFuelCost = 0)
        {
            var cost = _fuelService.ResolveFuelCost(profile, baseFuelCost);
            return new HideoutActionQuote
            {
                CampaignRevision = profile?.CampaignRevision ?? 0,
                Action = kind,
                BaseFuelCost = baseFuelCost,
                ResolvedFuelCost = cost,
                FuelDelta = -cost
            };
        }

        private static HideoutActionQuote Decide(HideoutActionQuote quote, string refusal)
        {
            quote.Allowed = refusal == null;
            quote.RefusalReason = refusal ?? string.Empty;
            return quote;
        }

        private HideoutActionResult Fail(HideoutActionQuote quote, CampaignProfile profile)
        {
            return Fail(quote.Action, profile, quote.RefusalReason);
        }

        private HideoutActionResult Fail(HideoutActionKind kind, CampaignProfile profile, string reason)
        {
            return HideoutActionResult.Fail(kind, reason, profile?.CampaignRevision ?? 0, _fuelService.GetCurrentFuelUnits(profile),
                _fuelService.IsGeneratorOn(profile), profile?.Credits ?? 0);
        }

        /// <summary>Saves everything the action changed in one write, unless the campaign changed meanwhile.</summary>
        private HideoutActionResult Commit(HideoutActionKind kind, CampaignProfile before, CampaignProfile updated, string message,
            HomeInventorySnapshot home = null, bool merchantChanged = false)
        {
            if (home != null)
            {
                updated.HomeInventory = home;
                RecoveryKitPolicy.ClearConsumedKit(updated);
            }
            var fuel = _fuelService.GetCurrentFuelUnits(updated);
            if (fuel <= 0)
            {
                updated.Hideout.GeneratorFuelUnits = 0;
                updated.Hideout.GeneratorOn = false;
            }

            var saved = ProfileTransaction.Commit(_store, before, updated, message);
            return saved.Success
                ? HideoutActionResult.Ok(kind, saved.NewCampaignRevision, fuel - _fuelService.GetCurrentFuelUnits(before), fuel,
                    updated.Hideout.GeneratorOn, message, saved.CreditsDelta, saved.NewCredits, home != null, merchantChanged)
                : Fail(kind, _store.Current, saved.Message);
        }
    }
}
