using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    using Inventory = global::Inventory; // otherwise the name means this namespace

    /// <summary>
    /// While active, native stack lookups only see items that may be mixed with the one being moved. The native
    /// code then finds no partial stack and falls back to a free slot by itself.
    /// </summary>
    internal struct StackScope
    {
        public static StackScope Current;

        public bool Active;
        public bool Crafting;
        public string Type; // null: every type
        public string Kit;  // null: owned items

        public static StackScope Moving(InvItemClass item)
        {
            return new StackScope { Active = true, Type = item.type, Kit = ProvenanceTracker.IssuedKit(item) };
        }

        public static StackScope Receiving(string type)
        {
            return new StackScope { Active = true, Type = type, Crafting = Current.Crafting };
        }

        public bool Hides(InvItemClass item)
        {
            return Active
                && (Type == null || item.type == Type)
                && !string.Equals(ProvenanceTracker.IssuedKit(item), Kit, StringComparison.Ordinal);
        }
    }

    internal static class CraftingPolicy
    {
        private static readonly Dictionary<CraftingRecipes.Recipe, bool> Verdicts = new Dictionary<CraftingRecipes.Recipe, bool>();
        private static ContentCatalog _judgedCatalog;
        private static int _judgedLevel;

        public static bool Enforced
        {
            get { return PluginServices.IsInExtractionMode && PluginServices.Catalog != null; }
        }

        public static CapacityPlan CurrentPlan
        {
            get { return CapacityPlanResolver.Resolve(PluginServices.Coordinator?.CurrentProfile, PluginServices.Catalog); }
        }

        /// <summary>The purchased workbench tier, as far as this bench has levels for it.</summary>
        public static int PlannedLevel(Workbench workbench)
        {
            return Mathf.Clamp(CurrentPlan.WorkbenchLevel, 1, Math.Max(1, workbench.levels.Count));
        }

        public static bool IsAllowed(CraftingRecipes recipes, CraftingRecipes.Recipe recipe, bool atWorkbench)
        {
            var output = recipes != null ? recipes.GetComponent<InvItem>() : null;
            if (output == null || recipe == null || output.isWorkbenchUpgrade)
                return false;

            var level = CurrentPlan.WorkbenchLevel;
            var entries = PluginServices.Catalog.Recipes.Recipes.Where(r => r.OutputTypeId == output.type
                && (atWorkbench || !r.RequiresWorkbench)
                && r.WorkbenchLevel <= level).ToList();
            return entries.Count > 0 && IsEconomicallySafe(output.type, recipe, entries, level);
        }

        /// <summary>
        /// The economy was validated against the whitelist's ingredients, but the game crafts with its own. A
        /// native recipe that differs is only accepted if it loses money even when every merchant is trading at once.
        /// </summary>
        private static bool IsEconomicallySafe(string type, CraftingRecipes.Recipe recipe, List<RecipeWhitelistEntry> entries, int level)
        {
            if (!ReferenceEquals(_judgedCatalog, PluginServices.Catalog) || _judgedLevel != level)
            {
                Verdicts.Clear();
                _judgedCatalog = PluginServices.Catalog;
                _judgedLevel = level;
            }
            if (Verdicts.TryGetValue(recipe, out var safe))
                return safe;

            var native = Describe(type, recipe);
            if (entries.Any(e => Signature(e) == Signature(native)))
            {
                safe = true;
            }
            else
            {
                safe = EconomyCalculator.ValidateNativeRecipeMarket(native.OutputTypeId, native.OutputAmount, native.InitialAmmo,
                    native.Ingredients, native.SecondaryOutputs, PluginServices.Catalog);
                PluginServices.Diagnostics?.LogWarning(
                    $"[Crafting] Native recipe differs from recipes_whitelist.json and is {(safe ? "allowed" : "blocked as profitable")}: {Signature(native)}");
            }
            return Verdicts[recipe] = safe;
        }

        private static RecipeWhitelistEntry Describe(string type, CraftingRecipes.Recipe recipe)
        {
            return new RecipeWhitelistEntry
            {
                OutputTypeId = type,
                OutputAmount = Math.Max(1, recipe.produceAmount),
                Ingredients = recipe.requirements.Where(r => r?.item != null).Select(r =>
                {
                    // Native durability costs are in whole items: 1.5 uses up one and a half.
                    var amount = r.durabilityAmount > 0f ? Mathf.CeilToInt(r.durabilityAmount) : r.amount;
                    return new RecipeIngredientSpec
                    {
                        TypeId = r.item.type,
                        Amount = amount,
                        DurabilityFraction = r.durabilityAmount > 0f ? r.durabilityAmount / amount : 1f
                    };
                }).ToList(),
                SecondaryOutputs = recipe.additionalItemsProduced.Where(a => a?.item != null)
                    .Select(a => new RecipeOutputSpec { TypeId = a.item.type, Amount = a.amount }).ToList()
            };
        }

        private static string Signature(RecipeWhitelistEntry recipe)
        {
            var inputs = recipe.Ingredients.Select(i => $"{i.Amount * i.DurabilityFraction:0.###} {i.TypeId}").OrderBy(s => s, StringComparer.Ordinal);
            var extras = recipe.SecondaryOutputs.Select(o => $"{o.Amount} {o.TypeId}").OrderBy(s => s, StringComparer.Ordinal);
            return $"{recipe.OutputAmount} {recipe.OutputTypeId} <- {string.Join(" + ", inputs.ToArray())} | {string.Join(" + ", extras.ToArray())}";
        }

        /// <summary>True when the ingredients are covered without touching issued recovery gear.</summary>
        public static bool HasOwnedIngredients(CraftingRecipes.Recipe recipe)
        {
            foreach (var requirement in recipe.requirements)
            {
                if (requirement?.item == null)
                    continue;
                var items = Player.Instance.Inventory.getAllItemsInPlayer(requirement.item.type, true);
                if (!items.Any(ProvenanceTracker.IsIssued))
                    continue; // nothing issued is involved, so the native check already answers this
                var owned = items.Where(i => !ProvenanceTracker.IsIssued(i)).ToList();
                var enough = requirement.durabilityAmount > 0f
                    ? owned.Sum(i => i.durability / Math.Max(0.0001f, i.baseClass.maxDurability)) >= requirement.durabilityAmount
                    : owned.Sum(i => i.amount) >= requirement.amount;
                if (!enough)
                    return false;
            }
            return true;
        }

        public static bool CheckCraft(CraftingRecipes recipes, CraftingRecipes.Recipe recipe)
        {
            if (!IsAllowed(recipes, recipe, InventoryController.Instance.inWorkbench))
            {
                Player.Instance.displayMessage("That cannot be crafted here.");
                return false;
            }
            if (!HasOwnedIngredients(recipe))
            {
                Player.Instance.displayMessage("Issued recovery gear cannot be used for crafting.");
                return false;
            }
            return true;
        }

        /// <summary>Reduces a crafting list to whitelisted recipes and adds whitelisted ones the character has not learned.</summary>
        public static void ApplyWhitelist(Inventory list, bool atWorkbench)
        {
            var kept = new List<KeyValuePair<CraftingRecipes, int>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var changed = false;

            foreach (var item in list.getAllItems())
            {
                if (item.isFutureWorkbenchUpgradeItem || !TryKeep(item.baseClass.GetComponent<CraftingRecipes>(), item.usedRecipe))
                    changed = true;
            }
            foreach (var entry in PluginServices.Catalog.Recipes.Recipes)
            {
                if (!ItemsDatabase.Instance.hasItem(entry.OutputTypeId))
                    continue;
                var recipes = ItemsDatabase.Instance.getItem(entry.OutputTypeId, false).GetComponent<CraftingRecipes>();
                for (var i = 0; recipes != null && i < recipes.recipes.Count; i++)
                    changed |= TryKeep(recipes, i);
            }
            if (!changed)
                return;

            list.clear();
            foreach (var pair in kept)
            {
                var slot = list.getNextFreeSlot() ?? list.addSlot();
                slot.createItem(pair.Key.GetComponent<InvItem>().type, pair.Key.recipes[pair.Value].produceAmount).usedRecipe = pair.Value;
            }
            list.refreshRecipes();

            bool TryKeep(CraftingRecipes recipes, int index)
            {
                if (recipes == null || index < 0 || index >= recipes.recipes.Count
                    || !IsAllowed(recipes, recipes.recipes[index], atWorkbench)
                    || !seen.Add(recipes.GetComponent<InvItem>().type + "#" + index))
                    return false;
                kept.Add(new KeyValuePair<CraftingRecipes, int>(recipes, index));
                return true;
            }
        }
    }

    // ---- provenance ----------------------------------------------------------------------

    /// <summary>Dragging, dropping, throwing and moving to another slot all go through this constructor.</summary>
    [HarmonyPatch(typeof(InvItemClass), MethodType.Constructor, new[] { typeof(InvItemClass) })]
    internal static class InvItemCopyPatch
    {
        private static void Prefix(InvItemClass source)
        {
            ProvenanceTracker.EnsureTracked(source);
        }

        private static void Postfix(InvItemClass __instance, InvItemClass source)
        {
            ProvenanceTracker.Copy(source, __instance);
        }
    }

    [HarmonyPatch(typeof(InvSlot), "createItem", new[] { typeof(InvItemClass), typeof(int) })]
    internal static class InvSlotCreateItemPatch
    {
        private static void Prefix(InvItemClass _invItem)
        {
            ProvenanceTracker.EnsureTracked(_invItem);
        }

        private static void Postfix(InvItemClass _invItem, InvItemClass __result)
        {
            ProvenanceTracker.Copy(_invItem, __result);
        }
    }

    // The two native methods that can move part of a stack. Both halves would otherwise share one id, and a held
    // half would look like a preview copy of the other.

    [HarmonyPatch(typeof(InvSlot), "moveItemToFreeSlotInPlayer", new[] { typeof(int) })]
    internal static class SplitToPlayerPatch
    {
        private static void Postfix(InvSlot __instance, bool __result)
        {
            if (__result)
                ProvenanceTracker.AssignNewId(__instance.invItem);
        }
    }

    [HarmonyPatch(typeof(InvSlot), "moveItemToFreeSlotIn", new[] { typeof(int), typeof(Inventory) })]
    internal static class SplitToInventoryPatch
    {
        private static void Postfix(InvSlot __instance, bool __result)
        {
            if (__result)
                ProvenanceTracker.AssignNewId(__instance.invItem);
        }
    }

    // ---- keys stay items -------------------------------------------------------------------

    /// <summary>
    /// Activating a key natively files it in the journal and destroys the item. Catalog keys are ordinary loot, so
    /// they get the branch the native method uses for every other item.
    /// </summary>
    [HarmonyPatch(typeof(InvSlot), "defaultActivateItem", new Type[0])]
    internal static class KeyActivatePatch
    {
        private static bool Prefix(InvSlot __instance, ref bool __result)
        {
            if (!PluginServices.IsInExtractionMode || PluginServices.Catalog == null || InvItemClass.isNull(__instance.invItem))
                return true;
            var entry = PluginServices.Catalog.FindItem(__instance.invItem.type);
            if (entry == null || !string.Equals(entry.Category, "key", StringComparison.OrdinalIgnoreCase))
                return true;

            // False means "not used up". On a pad the native caller then moves the item itself, so moving it here
            // as well would do it twice. With the mouse the native method does the moving.
            __result = false;
            if (!Globals.Instance.controllerMode)
            {
                var input = InputScript.Instance.rewiredPlayer;
                if (input.GetButton("Run"))
                    __instance.transferItemAll();
                else if (input.GetButton("Dodge"))
                    __instance.transferItem();
                else
                    __instance.grabItem();
            }
            if (InvItemClass.isNull(__instance.invItem))
                InventoryController.Instance.itemPopup.hide();
            return false;
        }
    }

    // ---- keeping issued stacks separate ----------------------------------------------------

    [HarmonyPatch(typeof(InventoryController), "stackOrSwampItems", new[] { typeof(InvItemClass), typeof(InvItemClass) })]
    internal static class StackOrSwapPatch
    {
        private static bool Prefix(InvItemClass destItem, InvItemClass sourceItem)
        {
            if (!PluginServices.IsInExtractionMode || destItem.type != sourceItem.type || ProvenanceTracker.CanMerge(destItem, sourceItem))
                return true;
            // swapItems pools durability for some items (such as torches), which is a merge as well.
            if (destItem.baseClass.stacksDurability)
                Player.Instance.displayMessage("Issued recovery gear cannot be combined with your own.");
            else
                destItem.slot.swapItems();
            return false;
        }
    }

    [HarmonyPatch(typeof(InvSlot), "transferItemAllToPlayer", new Type[0])]
    internal static class TransferAllToPlayerPatch
    {
        private static void Prefix(InvSlot __instance, out StackScope __state) { TransferScope.Enter(__instance, out __state); }
        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    [HarmonyPatch(typeof(InvSlot), "transferItemToPlayer", new Type[0])]
    internal static class TransferToPlayerPatch
    {
        private static void Prefix(InvSlot __instance, out StackScope __state) { TransferScope.Enter(__instance, out __state); }
        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    [HarmonyPatch(typeof(InvSlot), "transferItemAllTo", new[] { typeof(Inventory) })]
    internal static class TransferAllToPatch
    {
        private static void Prefix(InvSlot __instance, out StackScope __state) { TransferScope.Enter(__instance, out __state); }
        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    [HarmonyPatch(typeof(InvSlot), "transferItemTo", new[] { typeof(Inventory) })]
    internal static class TransferToPatch
    {
        private static void Prefix(InvSlot __instance, out StackScope __state) { TransferScope.Enter(__instance, out __state); }
        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    internal static class TransferScope
    {
        public static void Enter(InvSlot slot, out StackScope previous)
        {
            previous = StackScope.Current;
            if (PluginServices.IsInExtractionMode && !InvItemClass.isNull(slot.invItem))
                StackScope.Current = StackScope.Moving(slot.invItem);
        }
    }

    /// <summary>Newly received items must not disappear into an issued stack, which is taken back after the raid.</summary>
    [HarmonyPatch(typeof(Inventory), "addItemTypeToPlayer", new[] { typeof(string), typeof(int), typeof(bool) })]
    internal static class AddItemTypeToPlayerPatch
    {
        private static void Prefix(string type, out StackScope __state)
        {
            __state = StackScope.Current;
            if (PluginServices.IsInExtractionMode)
                StackScope.Current = StackScope.Receiving(type);
        }

        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    [HarmonyPatch(typeof(Inventory), "getAllItems", new[] { typeof(string) })]
    internal static class GetAllItemsPatch
    {
        private static void Postfix(List<InvItemClass> __result)
        {
            if (StackScope.Current.Active)
                __result.RemoveAll(i => StackScope.Current.Hides(i));
        }
    }

    [HarmonyPatch(typeof(Inventory), "removeItemAmount", new[] { typeof(string), typeof(int) })]
    internal static class RemoveItemAmountPatch
    {
        /// <summary>The native loop reads slots directly, so during crafting it has to be replaced to skip issued items.</summary>
        private static bool Prefix(Inventory __instance, string type, int removeAmount, ref int __result)
        {
            if (!StackScope.Current.Crafting)
                return true;
            foreach (var slot in __instance.slots)
            {
                if (removeAmount <= 0)
                    break;
                var item = slot.invItem;
                if (InvItemClass.isNull(item) || item.type != type || ProvenanceTracker.IsIssued(item))
                    continue;
                var taken = Math.Min(removeAmount, item.amount);
                removeAmount -= taken;
                item.removeAmount(taken);
            }
            __result = removeAmount;
            return false;
        }
    }

    [HarmonyPatch(typeof(Inventory), "getItem", new[] { typeof(string), typeof(float) })]
    internal static class GetItemPatch
    {
        /// <summary>While ingredients are taken, an issued match is replaced by the next one the player owns.</summary>
        private static void Postfix(Inventory __instance, string type, float minDurability, ref InvItemClass __result)
        {
            if (!StackScope.Current.Crafting || !ProvenanceTracker.IsIssued(__result))
                return;
            __result = __instance.slots.Select(s => s.invItem).FirstOrDefault(i => !InvItemClass.isNull(i)
                && i.type == type
                && !ProvenanceTracker.IsIssued(i)
                && (!i.baseClass.hasDurability || i.durability / i.baseClass.maxDurability >= minDurability));
        }
    }

    // ---- repairs ---------------------------------------------------------------------------

    /// <summary>
    /// Lowers the repair costs for the duration of one native call. The costs live on the shared item prefab, so
    /// they have to be put back every time.
    /// </summary>
    internal sealed class RepairCostScope
    {
        private struct Original
        {
            public CraftingRequirement Requirement;
            public int Amount;
            public float DurabilityAmount;
        }

        /// <summary>From this discount on (workbench tier 3), every whole-item cost is lowered.</summary>
        private const float FullDiscountFraction = 0.25f;

        private static readonly HashSet<RepairRequirements> Discounted = new HashSet<RepairRequirements>();

        private readonly RepairRequirements _repair;
        private readonly List<Original> _originals = new List<Original>();

        private RepairCostScope(RepairRequirements repair)
        {
            _repair = repair;
        }

        /// <summary>Null if there is nothing to discount, or if an outer call has already done it.</summary>
        public static RepairCostScope Enter(RepairRequirements repair)
        {
            if (!CraftingPolicy.Enforced || repair == null || repair.requirements == null || Discounted.Contains(repair))
                return null;
            var discount = Mathf.Clamp(CraftingPolicy.CurrentPlan.RepairDiscountFraction, 0f, 0.9f);
            if (discount <= 0f)
                return null;
            var keep = 1f - discount;

            var scope = new RepairCostScope(repair);
            Discounted.Add(repair);
            foreach (var requirement in repair.requirements)
            {
                if (requirement == null)
                    continue;
                scope._originals.Add(new Original
                {
                    Requirement = requirement,
                    Amount = requirement.amount,
                    DurabilityAmount = requirement.durabilityAmount
                });
                if (requirement.durabilityAmount > 0f)
                    requirement.durabilityAmount *= keep;
            }
            DiscountWholeItems(repair.requirements, discount, keep);
            return scope;
        }

        /// <summary>
        /// Native costs are so small that rounding up would cancel the discount, so whole items round down, but
        /// never below one. The smaller discount leaves amounts of one or two alone, unless that would save
        /// nothing at all; then one item comes off the first requirement that can spare it.
        /// </summary>
        private static void DiscountWholeItems(IEnumerable<CraftingRequirement> requirements, float discount, float keep)
        {
            var smallestReduced = discount >= FullDiscountFraction ? 1 : 3;
            var saved = false;
            foreach (var requirement in requirements)
            {
                if (requirement == null || requirement.amount < smallestReduced)
                    continue;
                // The margin absorbs float error.
                var lowered = Math.Max(1, Mathf.FloorToInt(requirement.amount * keep + 0.001f));
                saved |= lowered < requirement.amount;
                requirement.amount = lowered;
            }
            if (saved)
                return;
            var spare = requirements.FirstOrDefault(r => r != null && r.amount >= 2);
            if (spare != null)
                spare.amount--;
        }

        public static void Exit(RepairCostScope scope)
        {
            if (scope == null)
                return;
            for (var i = scope._originals.Count - 1; i >= 0; i--)
            {
                var original = scope._originals[i];
                original.Requirement.amount = original.Amount;
                original.Requirement.durabilityAmount = original.DurabilityAmount;
            }
            Discounted.Remove(scope._repair);
        }
    }

    /// <summary>Decides which materials count as available, so it has to see the lowered costs.</summary>
    [HarmonyPatch(typeof(RepairRequirements), "refresh", new Type[0])]
    internal static class RepairRefreshCostPatch
    {
        private static void Prefix(RepairRequirements __instance, out RepairCostScope __state) { __state = RepairCostScope.Enter(__instance); }
        private static void Finalizer(RepairCostScope __state) { RepairCostScope.Exit(__state); }
    }

    [HarmonyPatch(typeof(RepairRequirements), "removeIngredients", new Type[0])]
    internal static class RepairRemoveCostPatch
    {
        private static void Prefix(RepairRequirements __instance, out RepairCostScope __state) { __state = RepairCostScope.Enter(__instance); }
        private static void Finalizer(RepairCostScope __state) { RepairCostScope.Exit(__state); }
    }

    /// <summary>The tooltip lists the repair costs.</summary>
    [HarmonyPatch(typeof(ItemPopup), "show", new[] { typeof(InvSlot), typeof(Inventory.InvType) })]
    internal static class RepairPopupCostPatch
    {
        private static void Prefix(InvSlot slot, out RepairCostScope __state)
        {
            var item = slot != null ? slot.invItem : null;
            __state = !InvItemClass.isNull(item) && item.baseClass != null
                ? RepairCostScope.Enter(item.baseClass.GetComponent<RepairRequirements>())
                : null;
        }

        private static void Finalizer(RepairCostScope __state) { RepairCostScope.Exit(__state); }
    }

    internal static class RepairPolicy
    {
        /// <summary>True when owned items alone cover the repair, counted the way the native code counts them.</summary>
        public static bool HasOwnedMaterials(RepairRequirements repair)
        {
            var cost = RepairCostScope.Enter(repair);
            try
            {
                return CoversCosts(repair);
            }
            finally
            {
                RepairCostScope.Exit(cost);
            }
        }

        private static bool CoversCosts(RepairRequirements repair)
        {
            foreach (var requirement in repair.requirements)
            {
                if (requirement?.item == null)
                    continue;
                var owned = Player.Instance.Inventory.getAllItemsInPlayer(requirement.item.type, true)
                    .Where(i => !ProvenanceTracker.IsIssued(i)).ToList();
                // Durability is drained from one single item, so one of them has to have enough.
                var enough = requirement.durabilityAmount > 0f
                    ? owned.Any(i => !i.baseClass.hasDurability || Fraction(i) >= requirement.durabilityAmount)
                    : owned.Sum(i => CountedAmount(i)) >= requirement.amount;
                if (!enough)
                    return false;
            }
            return true;
        }

        /// <summary>Same as Inventory.haveItemAmount for one item: a worn item counts as a part of one.</summary>
        private static float CountedAmount(InvItemClass item)
        {
            if (item.baseClass.stackable)
                return item.baseClass.hasDurability ? item.amount - 1 + Fraction(item) : item.amount;
            return item.baseClass.hasDurability && !item.baseClass.isMelee ? Fraction(item) : 1f;
        }

        private static float Fraction(InvItemClass item)
        {
            return item.durability / Math.Max(0.0001f, item.baseClass.maxDurability);
        }
    }

    /// <summary>Also decides InvItemClass.canRepair and the repair icons, which ask this method.</summary>
    [HarmonyPatch(typeof(RepairRequirements), "requirementsMet", new Type[0])]
    internal static class RepairRequirementsMetPatch
    {
        private static void Postfix(RepairRequirements __instance, ref bool __result)
        {
            if (__result && PluginServices.IsInExtractionMode)
                __result = RepairPolicy.HasOwnedMaterials(__instance);
        }
    }

    [HarmonyPatch(typeof(RepairRequirements), "removeIngredients", new Type[0])]
    internal static class RepairRemoveIngredientsPatch
    {
        private static void Prefix(out StackScope __state)
        {
            __state = StackScope.Current;
            if (PluginServices.IsInExtractionMode)
                StackScope.Current = new StackScope { Active = true, Crafting = true };
        }

        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    /// <summary>The repair runs after a progress bar. If the materials are gone by then, it must not be free.</summary>
    [HarmonyPatch(typeof(InvItemClass), "repair", new Type[0])]
    internal static class RepairPatch
    {
        private static bool Prefix(InvItemClass __instance)
        {
            if (!PluginServices.IsInExtractionMode)
                return true;
            var repair = __instance.baseClass != null ? __instance.baseClass.GetComponent<RepairRequirements>() : null;
            if (repair != null && RepairPolicy.HasOwnedMaterials(repair))
                return true;
            Player.Instance.displayMessage("You have no materials of your own for this repair.");
            return false;
        }
    }

    // ---- crafting whitelist ----------------------------------------------------------------

    [HarmonyPatch(typeof(Workbench), "setRecipes", new Type[0])]
    internal static class WorkbenchSetRecipesPatch
    {
        private static void Prefix(Workbench __instance)
        {
            // Before the native body, which copies this level and lists recipes by it.
            if (CraftingPolicy.Enforced && Controller.Instance != null)
                Controller.Instance.workbenchLevel = CraftingPolicy.PlannedLevel(__instance);
        }

        private static void Postfix(Workbench __instance)
        {
            if (!CraftingPolicy.Enforced)
                return;
            __instance.currentLevel = CraftingPolicy.PlannedLevel(__instance);
            CraftingPolicy.ApplyWhitelist(__instance.workbenchInventory, true);
        }
    }

    [HarmonyPatch(typeof(Workbench), "refreshWorkbenchUpgrade", new Type[0])]
    internal static class WorkbenchUpgradeButtonPatch
    {
        private static void Postfix(Workbench __instance)
        {
            if (!CraftingPolicy.Enforced)
                return;
            __instance.itemUpgradeSlots = 0;
            var button = InventoryController.Instance.upgradeWorkbenchBtn;
            if (button == null)
                return;
            button.GetComponent<Inventory>().clear();
            button.setDisabled();
        }
    }

    [HarmonyPatch(typeof(Inventory), "populateCraftingMenu", new Type[0])]
    internal static class PopulateCraftingMenuPatch
    {
        private static void Postfix(Inventory __instance)
        {
            if (CraftingPolicy.Enforced && __instance.invType == Inventory.InvType.crafting)
                CraftingPolicy.ApplyWhitelist(__instance, __instance.isWorkbench);
        }
    }

    [HarmonyPatch(typeof(CraftingRecipes), "doCraft", new[] { typeof(CraftingRecipes.Recipe) })]
    internal static class DoCraftPatch
    {
        private static bool Prefix(CraftingRecipes __instance, CraftingRecipes.Recipe recipe, out StackScope __state)
        {
            __state = StackScope.Current;
            if (!CraftingPolicy.Enforced || recipe == null)
                return true;
            if (!CraftingPolicy.CheckCraft(__instance, recipe))
                return false;
            StackScope.Current = new StackScope { Active = true, Crafting = true };
            return true;
        }

        private static void Finalizer(StackScope __state) { StackScope.Current = __state; }
    }

    [HarmonyPatch(typeof(InvItemClass), "tryToCraft", new Type[0])]
    internal static class TryToCraftPatch
    {
        private static bool Prefix(InvItemClass __instance)
        {
            if (!CraftingPolicy.Enforced || InventoryController.Instance.RepairMode || InventoryController.Instance.UpgradeMode)
                return true;
            var recipes = __instance.baseClass != null ? __instance.baseClass.GetComponent<CraftingRecipes>() : null;
            var index = __instance.usedRecipe;
            var recipe = recipes != null && index >= 0 && index < recipes.recipes.Count ? recipes.recipes[index] : null;
            return CraftingPolicy.CheckCraft(recipes, recipe);
        }
    }

    /// <summary>Weapon upgrades are outside milestone 1. Repairs do not come through here and keep working.</summary>
    [HarmonyPatch(typeof(InvItemClass), "tryToUpgrade", new Type[0])]
    internal static class TryToUpgradePatch
    {
        private static bool Prefix()
        {
            if (!CraftingPolicy.Enforced)
                return true;
            Player.Instance.displayMessage("Weapon upgrades are not available.");
            return false;
        }
    }
}
