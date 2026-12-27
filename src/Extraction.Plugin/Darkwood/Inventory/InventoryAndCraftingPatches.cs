using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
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
            return entries.Count > 0 && IsEconomicallySafe(output, recipe, entries, level);
        }

        /// <summary>
        /// The economy was validated against the whitelist's ingredients, but the game crafts with its own. A
        /// native recipe that differs is only accepted if it loses money even when every merchant is trading at once.
        /// </summary>
        private static bool IsEconomicallySafe(InvItem output, CraftingRecipes.Recipe recipe, List<RecipeWhitelistEntry> entries, int level)
        {
            if (!ReferenceEquals(_judgedCatalog, PluginServices.Catalog) || _judgedLevel != level)
            {
                Verdicts.Clear();
                _judgedCatalog = PluginServices.Catalog;
                _judgedLevel = level;
            }
            if (Verdicts.TryGetValue(recipe, out var safe))
                return safe;

            var native = Describe(output, recipe);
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

        private static RecipeWhitelistEntry Describe(InvItem output, CraftingRecipes.Recipe recipe)
        {
            return new RecipeWhitelistEntry
            {
                OutputTypeId = output.type,
                OutputAmount = Math.Max(1, recipe.produceAmount),
                // As in CraftingRecipes.doCraft, crafted firearms come loaded.
                InitialAmmo = output.hasAmmo ? output.clipSize : 0,
                Ingredients = DescribeIngredients(recipe.requirements),
                SecondaryOutputs = recipe.additionalItemsProduced.Where(a => a?.item != null)
                    .Select(a => new RecipeOutputSpec { TypeId = a.item.type, Amount = a.amount }).ToList()
            };
        }

        public static List<RecipeIngredientSpec> DescribeIngredients(IEnumerable<CraftingRequirement> requirements)
        {
            return requirements.Where(r => r?.item != null).Select(r =>
            {
                // Native durability costs are in whole items: 1.5 uses up one and a half.
                var amount = r.durabilityAmount > 0f ? Mathf.CeilToInt(r.durabilityAmount) : r.amount;
                return new RecipeIngredientSpec
                {
                    TypeId = r.item.type,
                    Amount = amount,
                    DurabilityFraction = r.durabilityAmount > 0f ? r.durabilityAmount / amount : 1f
                };
            }).ToList();
        }

        /// <summary>
        /// The recipe as the game would craft it, with its exact workbench tier. A native variant that the whitelist
        /// does not list counts as the lowest tier at which its product may be made.
        /// </summary>
        public static PoweredRecipeSpec BuildSpec(CraftingRecipes recipes, CraftingRecipes.Recipe recipe)
        {
            var output = recipes.GetComponent<InvItem>();
            var native = Describe(output, recipe);
            var signature = Signature(native);
            var listed = PluginServices.Catalog.Recipes.Recipes.Where(r => r.OutputTypeId == output.type).ToList();
            var exact = listed.Where(r => Signature(r) == signature).ToList();
            var candidates = exact.Count > 0 ? exact : listed;
            return new PoweredRecipeSpec
            {
                OutputTypeId = native.OutputTypeId,
                OutputAmount = native.OutputAmount,
                InitialAmmo = exact.Count > 0 ? exact[0].InitialAmmo : native.InitialAmmo,
                RecipeIndex = recipes.recipes.IndexOf(recipe),
                WorkbenchLevel = candidates.Count > 0 ? candidates.Min(r => r.WorkbenchLevel) : 0,
                RequiresWorkbench = candidates.Count == 0 || candidates.Any(r => r.RequiresWorkbench),
                Ingredients = native.Ingredients,
                SecondaryOutputs = native.SecondaryOutputs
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
                var items = FurnitureMaterials.ItemsInReach(requirement.item.type);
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

        public static void TeachFieldRecipes(Player player)
        {
            foreach (var entry in PluginServices.Catalog.Recipes.Recipes)
            {
                if (entry.RequiresWorkbench || player.hasRecipe(entry.OutputTypeId) || !ItemsDatabase.Instance.hasItem(entry.OutputTypeId))
                    continue;
                var recipes = ItemsDatabase.Instance.getItem(entry.OutputTypeId, false).GetComponent<CraftingRecipes>();
                if (recipes != null)
                    player.recipes.Add(recipes);
            }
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

    // ---- generator power -------------------------------------------------------------------

    /// <summary>
    /// Crafts, repairs and weapon upgrades that burn generator fuel. The campaign commits items and fuel in one write and the live
    /// inventory is then redrawn from it, so the native code must not run for them as well.
    /// </summary>
    internal static class PoweredWorkbench
    {
        private const int FirstPoweredLevel = 2;
        private const string NeedsHideout = "Tier 2/3 crafting requires the powered hideout workbench.";
        private const string UpgradeNeedsHideout = "Melee upgrades require the powered hideout workbench.";
        private const string CannotUpgrade = "That cannot be upgraded.";
        private const string Unavailable = "The powered workbench is unavailable right now.";

        /// <summary>False in raids, and until the hideout action service is running.</summary>
        public static bool Available
        {
            get
            {
                return PluginServices.IsInExtractionHideout && PluginServices.HideoutActions != null
                    && PluginServices.CampaignStore != null && PluginServices.InventoryBridge != null;
            }
        }

        public static bool IsPowered(PoweredRecipeSpec spec)
        {
            return spec.WorkbenchLevel >= FirstPoweredLevel;
        }

        /// <summary>Checked before the progress bar starts, so that nobody waits for a craft that must fail.</summary>
        public static bool CanStartCraft(PoweredRecipeSpec spec)
        {
            if (!PluginServices.IsInExtractionHideout)
                return HideoutTransaction.Refuse(NeedsHideout);
            if (!Available)
                return HideoutTransaction.Refuse(Unavailable);
            return HideoutTransaction.CanStart(home =>
                PluginServices.HideoutActions.QuotePoweredCraft(PluginServices.CampaignStore.Current, home, spec));
        }

        public static void Craft(CraftingRecipes recipes, PoweredRecipeSpec spec)
        {
            if (!PluginServices.IsInExtractionHideout)
            {
                HideoutTransaction.Refuse(NeedsHideout);
                return;
            }
            if (!Available)
            {
                HideoutTransaction.Refuse(Unavailable);
                return;
            }
            var done = HideoutTransaction.Complete(InventoryCompletionKind.Crafting, home => PluginServices.HideoutActions.ExecutePoweredCraft(home, spec));
            if (!done)
                return;
            HideoutTransaction.Try("finishing a craft", () =>
            {
                AudioController.Play("UI_craftItem");
                if (recipes.timesCraftedLimit > 0)
                    Player.Instance.addToCraftedItems(recipes);
            });
        }

        public static void Repair(InvItemClass item, RepairRequirements repair)
        {
            var done = HideoutTransaction.Complete(InventoryCompletionKind.Repairing, home =>
            {
                // Quoted again, now against everything the player holds at this moment.
                var target = (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.FindReference(item);
                var quote = RepairQuotes.Build(home, target, repair, item.baseClass.maxDurability);
                if (quote == null || !quote.CanExecute || !quote.UsesGeneratorPower)
                {
                    var reason = quote != null && !string.IsNullOrEmpty(quote.RefusalReason) ? quote.RefusalReason : "The generator cannot power this repair.";
                    return HideoutActionResult.Fail(HideoutActionKind.PoweredRepair, reason);
                }
                return PluginServices.HideoutActions.ExecutePoweredRepair(home, quote);
            });
            if (done)
                HideoutTransaction.Try("finishing a repair", () => AudioController.Play("UI_placeItem"));
        }

        /// <summary>Checked before the progress bar starts, so that nobody waits for an upgrade that must fail.</summary>
        public static bool CanStartUpgrade(InvItemClass item, ItemUpgrade upgrade)
        {
            return MayUpgrade(item, upgrade) && HideoutTransaction.CanStart(home =>
                PluginServices.HideoutActions.QuotePoweredWeaponUpgrade(PluginServices.CampaignStore.Current, home, BuildUpgradeSpec(item, upgrade)));
        }

        public static void Upgrade(InvItemClass item, ItemUpgrade upgrade)
        {
            if (!MayUpgrade(item, upgrade))
                return;
            // Closed first: redrawing the inventory replaces the item that the menu still points to.
            HideoutTransaction.Try("closing the upgrade menu", () =>
            {
                var menu = UI.Instance != null ? UI.Instance.upgradeItemMenu : null;
                if (menu != null && menu.opened)
                    menu.close();
            });
            var done = HideoutTransaction.Complete(InventoryCompletionKind.Upgrading, home =>
                PluginServices.HideoutActions.ExecutePoweredWeaponUpgrade(home, BuildUpgradeSpec(item, upgrade)));
            if (done)
                HideoutTransaction.Try("finishing a weapon upgrade", () => AudioController.Play("UI_craftItem"));
        }

        private static bool MayUpgrade(InvItemClass item, ItemUpgrade upgrade)
        {
            if (HideoutRules.RefuseWhileSealed())
                return false;
            if (!PluginServices.IsInExtractionHideout)
                return HideoutTransaction.Refuse(UpgradeNeedsHideout);
            if (!Available)
                return HideoutTransaction.Refuse(Unavailable);
            if (InvItemClass.isNull(item) || upgrade == null)
                return HideoutTransaction.Refuse(CannotUpgrade);
            return !ProvenanceTracker.IsIssued(item) || HideoutTransaction.Refuse(ItemUpgradePolicy.IssuedRefusal);
        }

        /// <summary>Call it right after the capture, so that the target is where the captured inventory has it.</summary>
        private static PoweredWeaponUpgradeSpec BuildUpgradeSpec(InvItemClass item, ItemUpgrade upgrade)
        {
            return new PoweredWeaponUpgradeSpec
            {
                Target = (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.FindReference(item),
                UpgradeId = upgrade.name,
                UpgradeDisplayName = Language.Get(upgrade.name, "Modifiers"),
                Ingredients = CraftingPolicy.DescribeIngredients(upgrade.requirements)
            };
        }
    }

    /// <summary>
    /// One campaign action on the live hideout inventory: capture, commit, redraw from the save. Used by powered
    /// crafts, repairs and weapon upgrades, fortifications and traps.
    /// </summary>
    internal static class HideoutTransaction
    {
        /// <summary>Runs one action on the live inventory. When it returns false, nothing has been used up.</summary>
        internal static bool Complete(InventoryCompletionKind kind, Func<HomeInventorySnapshot, HideoutActionResult> action)
        {
            try
            {
                HideoutActionResult result;
                bool shown;
                using (PluginServices.InventoryBridge.BeginCompletionScope(kind))
                {
                    if (!TryCaptureHome(out var home, out var reason))
                        return Refuse(reason);
                    result = action(home);
                    if (!result.Success)
                        return Refuse(result.Feedback);
                    shown = TryShowCommitted("first attempt") || TryShowCommitted("retry");
                }

                // The save stands from here on, whatever happens on screen.
                Try("refreshing inventory windows", PluginServices.InventoryBridge.RefreshCraftingAndRepairUi);
                Try("refreshing the generator", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(PluginServices.CampaignStore.Current));
                Say(shown ? result.Feedback : result.Feedback + " Saved, but the inventory could not refresh. Reopen the stash to sync.");
                return true;
            }
            catch (Exception ex)
            {
                return RefuseAfter("a hideout action", ex);
            }
        }

        /// <summary>Asks for the price before an action's progress starts, so that nobody waits for one that must fail.</summary>
        internal static bool CanStart(Func<HomeInventorySnapshot, HideoutActionQuote> ask)
        {
            try
            {
                if (!TryCaptureHome(out var home, out var reason))
                    return Refuse(reason);
                var quote = ask(home);
                return quote.Allowed || Refuse(quote.RefusalReason);
            }
            catch (Exception ex)
            {
                return RefuseAfter("quoting a hideout action", ex);
            }
        }

        private static bool TryCaptureHome(out HomeInventorySnapshot home, out string reason)
        {
            home = null;
            var bridge = PluginServices.InventoryBridge;
            if (!bridge.ResolveCursorHeldItem())
            {
                reason = "Put down the item you are holding first.";
                return false;
            }
            if (!bridge.IsInventoryStateStable(out reason))
            {
                reason = "Inventory is busy: " + reason;
                return false;
            }
            home = bridge.CaptureHomeInventory();
            return true;
        }

        /// <summary>After a failure the bridge refuses captures, so the old live items can never overwrite the save.</summary>
        private static bool TryShowCommitted(string attempt)
        {
            return Try("showing the saved inventory (" + attempt + ")",
                () => PluginServices.InventoryBridge.ApplyHomeInventory(PluginServices.CampaignStore.Current.HomeInventory));
        }

        internal static bool Try(string what, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Hideout action] Problem while " + what + ": " + ex);
                return false;
            }
        }

        internal static bool RefuseAfter(string what, Exception ex)
        {
            PluginServices.Diagnostics?.LogError("[Hideout action] Problem while " + what + ": " + ex);
            return Refuse("That could not be done.");
        }

        internal static bool Refuse(string reason)
        {
            Say(reason);
            return false;
        }

        private static void Say(string message)
        {
            if (!string.IsNullOrEmpty(message))
                Try("showing a message", () => Player.Instance.displayMessage(message));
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

    // ---- weapon racks ----------------------------------------------------------------------

    /// <summary>Every native way into another slot: placing, swapping (which also fills the slot the held item came from) and sending over.</summary>
    internal static class WeaponRackRule
    {
        internal static bool Allows(Inventory inventory, InvItemClass item)
        {
            if (!PluginServices.IsInExtractionHideout || PluginServices.Furniture == null || !PluginServices.Furniture.Refuses(inventory, item))
                return true;
            Player.Instance.displayMessage("WEAPONS ONLY");
            return false;
        }
    }

    [HarmonyPatch(typeof(InvSlot), "placeItem", new[] { typeof(bool) })]
    internal static class RackPlacePatch
    {
        private static bool Prefix(InvSlot __instance, bool force)
        {
            return force || WeaponRackRule.Allows(__instance.inventory, Controller.Instance.pickedUpItem);
        }
    }

    [HarmonyPatch(typeof(InvSlot), "swapItems", new Type[0])]
    internal static class RackSwapPatch
    {
        private static bool Prefix(InvSlot __instance)
        {
            var held = Controller.Instance.pickedUpItem;
            return InvItemClass.isNull(held) || WeaponRackRule.Allows(__instance.inventory, held)
                && WeaponRackRule.Allows(held.slot != null ? held.slot.inventory : null, __instance.invItem);
        }
    }

    [HarmonyPatch(typeof(InvSlot), "moveItemToFreeSlotIn", new[] { typeof(int), typeof(Inventory) })]
    internal static class RackTransferPatch
    {
        private static bool Prefix(InvSlot __instance, Inventory _destInv, ref bool __result)
        {
            if (WeaponRackRule.Allows(_destInv, __instance.invItem))
                return true;
            __result = false;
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

    // ---- furniture as material storage -----------------------------------------------------

    /// <summary>
    /// At the bench the game counts and takes materials from the stash as well. These add the hideout furniture, always
    /// last. getAllItemsInPlayer stays native: it also decides which stacks finished items are merged into.
    /// </summary>
    internal static class FurnitureMaterials
    {
        public static List<Inventory> InReach(bool includeStorage)
        {
            var bridge = includeStorage ? PluginServices.InventoryBridge as DarkwoodInventoryBridge : null;
            return bridge != null ? bridge.CraftingFurniture().ToList() : new List<Inventory>();
        }

        /// <summary>Everything the player, the open stash and the furniture hold of this type.</summary>
        public static List<InvItemClass> ItemsInReach(string type)
        {
            var items = Player.Instance.Inventory.getAllItemsInPlayer(type, true);
            items.AddRange(InReach(true).SelectMany(i => i.getAllItems(type)));
            return items;
        }

        public static float Fraction(InvItemClass item)
        {
            return item.durability / Math.Max(0.0001f, item.baseClass.maxDurability);
        }
    }

    [HarmonyPatch(typeof(Inventory), "haveItemAmountInPlayer", new[] { typeof(string), typeof(bool) })]
    internal static class HaveItemAmountFurniturePatch
    {
        private static void Postfix(string __0, bool __1, ref float __result)
        {
            foreach (var inventory in FurnitureMaterials.InReach(__1))
                __result += inventory.haveItemAmount(__0);
        }
    }

    [HarmonyPatch(typeof(Inventory), "haveItemDurabilityInPlayer", new[] { typeof(string), typeof(bool), typeof(bool) })]
    internal static class HaveItemDurabilityFurniturePatch
    {
        private static void Postfix(string __0, bool __1, bool __2, ref float __result)
        {
            var stored = FurnitureMaterials.InReach(__1).Sum(i => i.haveItemDurability(__0));
            if (stored <= 0f)
                return;
            if (!__2)
            {
                __result += stored;
                return;
            }
            var max = ItemsDatabase.Instance.getItem(__0, false).maxDurability;
            __result = Mathf.Round((__result + stored / Math.Max(0.0001f, max)) * 100f) / 100f; // rounded as natively
        }
    }

    [HarmonyPatch(typeof(Inventory), "removeItemAmountFromPlayer", new[] { typeof(string), typeof(int), typeof(bool) })]
    internal static class RemoveItemAmountFurniturePatch
    {
        // The native body counts its argument down, so the wanted amount is kept from before.
        private static void Prefix(int __1, out int __state) { __state = __1; }

        /// <summary>The native result is the amount taken.</summary>
        private static void Postfix(string __0, bool __2, int __state, ref int __result)
        {
            var missing = __state - __result;
            if (missing <= 0)
                return;
            foreach (var inventory in FurnitureMaterials.InReach(__2))
            {
                if (missing <= 0)
                    break;
                missing = inventory.removeItemAmount(__0, missing);
            }
            __result = __state - missing;
        }
    }

    [HarmonyPatch(typeof(Inventory), "removeItemDurabilityFromPlayer", new[] { typeof(string), typeof(float), typeof(bool) })]
    internal static class RemoveItemDurabilityFurniturePatch
    {
        /// <summary>What the native method cannot cover, in whole items.</summary>
        private static void Prefix(string __0, float __1, bool __2, out float __state)
        {
            __state = 0f;
            if (FurnitureMaterials.InReach(__2).Count > 0)
                __state = __1 - Player.Instance.Inventory.getAllItemsInPlayer(__0, true).Where(i => i.durability > 0f).Sum(i => FurnitureMaterials.Fraction(i));
        }

        private static void Postfix(string __0, bool __2, float __state)
        {
            const float nothing = 0.0001f;
            if (__state <= nothing)
                return;
            foreach (var item in FurnitureMaterials.InReach(__2).SelectMany(i => i.getAllItems(__0)).Where(i => i.durability > 0f).ToList())
            {
                if (__state <= nothing)
                    break;
                var available = FurnitureMaterials.Fraction(item);
                item.drainDurability(__state * item.baseClass.maxDurability);
                __state -= available;
            }
        }
    }

    [HarmonyPatch(typeof(Inventory), "getItemInPlayer", new[] { typeof(string), typeof(float), typeof(bool) })]
    internal static class GetItemInPlayerFurniturePatch
    {
        /// <summary>
        /// Only while ingredients are taken. canCraft asks the same question to learn whether a carried slot will come
        /// free, which an item in the furniture never does.
        /// </summary>
        private static void Postfix(string __0, float __1, bool __2, ref InvItemClass __result)
        {
            if (!StackScope.Current.Crafting || !InvItemClass.isNull(__result))
                return;
            foreach (var inventory in FurnitureMaterials.InReach(__2))
            {
                var item = inventory.getItem(__0, __1);
                if (InvItemClass.isNull(item))
                    continue;
                __result = item;
                return;
            }
        }
    }

    // ---- repairs ---------------------------------------------------------------------------

    /// <summary>The one place that asks what a repair costs, for the price shown as well as for the repair itself.</summary>
    internal static class RepairQuotes
    {
        private const string StashKind = "stash";
        private static bool _quoting;

        /// <summary>
        /// The item the running native call is about. Costs live on the item type, so without this a worn item of
        /// the same type stands in.
        /// </summary>
        public static InvItemClass Subject;

        public static RepairQuote Build(HomeInventorySnapshot home, NativeItemReference target, RepairRequirements repair, float maxDurability)
        {
            if (_quoting || PluginServices.HideoutActions == null || repair == null || repair.requirements == null)
                return null;
            _quoting = true;
            try
            {
                var costs = repair.requirements.Where(r => r != null).Select(r => new RepairRequirementEntry
                {
                    TypeId = r.item != null ? r.item.type : string.Empty,
                    Amount = r.amount,
                    DurabilityFraction = r.durabilityAmount
                }).ToList();
                return PluginServices.HideoutActions.QuoteRepair(PluginServices.CampaignStore?.Current, home, target, costs,
                    maxDurability, PluginServices.IsInExtractionHideout);
            }
            finally
            {
                _quoting = false;
            }
        }

        /// <summary>
        /// The discounted quote for a repair, or null if it costs the full price: in raids, without power or fuel,
        /// for issued gear, and when the discount saves nothing.
        /// </summary>
        public static RepairQuote FindPowered(RepairRequirements repair)
        {
            if (_quoting || !CraftingPolicy.Enforced || !PoweredWorkbench.Available || repair == null)
                return null;
            var bridge = PluginServices.InventoryBridge as DarkwoodInventoryBridge;
            var type = repair.GetComponent<InvItem>();
            if (bridge == null || type == null)
                return null;

            var item = !InvItemClass.isNull(Subject) && Subject.type == type.type ? Subject : bridge.FindOwnedDamagedItem(type.type);
            if (InvItemClass.isNull(item) || bridge.FindReference(item) == null)
                return null;

            // Power and price do not depend on the materials at hand, which the native code counts itself. The item
            // alone is enough, and much cheaper than a full capture for every tooltip.
            var saved = DarkwoodInventoryBridge.SerializeLiveItem(item);
            var home = new HomeInventorySnapshot { Stash = SerializedInventory.Empty(1) };
            home.Stash.Slots.Add(new SerializedSlot { Index = 0, Item = saved });
            var target = new NativeItemReference { ContainerKind = StashKind, SlotIndex = 0, TypeId = saved.TypeId, Amount = saved.Amount };
            var quote = Build(home, target, repair, item.baseClass.maxDurability);
            return quote != null && quote.UsesGeneratorPower ? quote : null;
        }
    }

    /// <summary>
    /// Shows the powered repair costs for the duration of one native call. The costs live on the shared item prefab,
    /// so they have to be put back every time.
    /// </summary>
    internal sealed class RepairCostScope
    {
        private struct Original
        {
            public CraftingRequirement Requirement;
            public int Amount;
            public float DurabilityAmount;
        }

        private static readonly HashSet<RepairRequirements> Discounted = new HashSet<RepairRequirements>();

        private readonly RepairRequirements _repair;
        private readonly List<Original> _originals = new List<Original>();

        private RepairCostScope(RepairRequirements repair)
        {
            _repair = repair;
        }

        /// <summary>Null if the full price applies, or if an outer call has already lowered it.</summary>
        public static RepairCostScope Enter(RepairRequirements repair)
        {
            if (repair == null || repair.requirements == null || Discounted.Contains(repair))
                return null;
            RepairQuote quote;
            try
            {
                quote = RepairQuotes.FindPowered(repair);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Crafting] Problem while quoting a repair: " + ex);
                return null;
            }
            var requirements = repair.requirements.Where(r => r != null).ToList();
            if (quote == null || quote.EffectiveRequirements.Count != requirements.Count)
                return null;

            var scope = new RepairCostScope(repair);
            Discounted.Add(repair);
            for (var i = 0; i < requirements.Count; i++)
            {
                scope._originals.Add(new Original
                {
                    Requirement = requirements[i],
                    Amount = requirements[i].amount,
                    DurabilityAmount = requirements[i].durabilityAmount
                });
                requirements[i].amount = quote.EffectiveRequirements[i].Amount;
                requirements[i].durabilityAmount = quote.EffectiveRequirements[i].DurabilityFraction;
            }
            return scope;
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

    /// <summary>Asks for the price of this very item, not of another one of its type.</summary>
    [HarmonyPatch(typeof(InvItemClass), "canRepair", new[] { typeof(bool) })]
    internal static class CanRepairPatch
    {
        private static bool Prefix(InvItemClass __instance, bool displayMsg, ref bool __result, out InvItemClass __state)
        {
            __state = RepairQuotes.Subject;
            if (HideoutRules.IsSiegeLocked())
            {
                if (displayMsg)
                    HideoutRules.Say(HideoutRules.Sealed);
                __result = false;
                return false;
            }
            RepairQuotes.Subject = __instance;
            // The player clicked: the generator may have been switched since the costs were last compared.
            if (displayMsg && PluginServices.IsInExtractionMode && __instance.baseClass != null)
            {
                var repair = __instance.baseClass.GetComponent<RepairRequirements>();
                if (repair != null)
                    repair.refresh();
            }
            return true;
        }

        private static void Finalizer(InvItemClass __state) { RepairQuotes.Subject = __state; }
    }

    /// <summary>Decides which materials count as available, so it has to see the lowered costs.</summary>
    [HarmonyPatch(typeof(RepairRequirements), "refresh", new Type[0])]
    internal static class RepairRefreshCostPatch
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
            __state = null;
            var item = slot != null ? slot.invItem : null;
            if (InvItemClass.isNull(item) || item.baseClass == null)
                return;
            var outer = RepairQuotes.Subject;
            RepairQuotes.Subject = item;
            try
            {
                __state = RepairCostScope.Enter(item.baseClass.GetComponent<RepairRequirements>());
            }
            finally
            {
                RepairQuotes.Subject = outer;
            }
        }

        private static void Finalizer(RepairCostScope __state) { RepairCostScope.Exit(__state); }
    }

    internal static class RepairPolicy
    {
        /// <summary>True when owned items alone cover the price that applies right now, powered or not.</summary>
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

        /// <summary>Compares owned items with the costs as they stand, counted the way the native code counts them.</summary>
        public static bool CoversCosts(RepairRequirements repair)
        {
            return CoversCosts(repair.requirements);
        }

        public static bool CoversCosts(IEnumerable<CraftingRequirement> requirements)
        {
            foreach (var requirement in requirements)
            {
                if (requirement?.item == null)
                    continue;
                var owned = FurnitureMaterials.ItemsInReach(requirement.item.type)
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
            return FurnitureMaterials.Fraction(item);
        }
    }

    internal static class ItemUpgradePolicy
    {
        public const string IssuedRefusal = "Issued recovery gear cannot be upgraded.";

        /// <summary>True when owned items alone cover the upgrade. Reads the live inventory, not the native "met" flags.</summary>
        public static bool HasOwnedMaterials(ItemUpgrade upgrade)
        {
            return upgrade != null && upgrade.requirements != null && RepairPolicy.CoversCosts(upgrade.requirements);
        }
    }

    /// <summary>Tooltips show what the mod pays for an item instead of its native value.</summary>
    [HarmonyPatch(typeof(InvItemClass), "getSellValue", new Type[0])]
    internal static class ItemSellValuePatch
    {
        private static void Postfix(InvItemClass __instance, ref int __result)
        {
            try
            {
                if (!(PluginServices.IsInExtractionHideout || PluginServices.IsInExtractionRun) || PluginServices.Catalog == null
                    || InvItemClass.isNull(__instance) || string.IsNullOrEmpty(__instance.type))
                    return;

                // Native barter balances both sides with this value.
                var invType = __instance.slot?.inventory?.invType;
                if (invType == Inventory.InvType.shop || invType == Inventory.InvType.shopExchangeTrader
                    || invType == Inventory.InvType.shopExchangePlayer)
                    return;

                // Not SerializeLiveItem, which would start tracking every item that is hovered.
                var baseClass = __instance.baseClass;
                var probe = new SerializedItem
                {
                    TypeId = __instance.type,
                    Amount = 1,
                    Durability = baseClass != null && baseClass.hasDurability ? Math.Max(0f, __instance.durability) : -1f,
                    Ammo = baseClass != null && baseClass.hasAmmo ? __instance.ammo : 0,
                    IsRecipe = __instance.isRecipe,
                    Origin = ProvenanceTracker.IsIssued(__instance) ? ItemOrigin.IssuedRecovery : ItemOrigin.Standard
                };
                __result = PluginServices.IsInExtractionHideout && PluginServices.TradeService != null
                    ? PluginServices.TradeService.GetSellPrice(probe)
                    : EconomyCalculator.GetUnitSellValue(probe, PluginServices.Catalog);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Inventory] Problem while valuing an item: " + ex);
            }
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

    /// <summary>
    /// The repair runs after a progress bar, so power and materials are checked again. The native method restores
    /// the durability even if nothing was taken, and therefore must not run for a powered or refused repair.
    /// </summary>
    [HarmonyPatch(typeof(InvItemClass), "repair", new Type[0])]
    internal static class RepairPatch
    {
        private static bool Prefix(InvItemClass __instance, out InvItemClass __state)
        {
            __state = RepairQuotes.Subject;
            if (!PluginServices.IsInExtractionMode)
                return true;
            if (HideoutRules.RefuseWhileSealed())
                return false;
            RepairQuotes.Subject = __instance;
            try
            {
                var repair = __instance.baseClass != null ? __instance.baseClass.GetComponent<RepairRequirements>() : null;
                if (RepairQuotes.FindPowered(repair) != null)
                {
                    PoweredWorkbench.Repair(__instance, repair);
                    return false;
                }
                // Without power the native method takes the full price, whatever was shown when the repair began.
                if (repair != null && RepairPolicy.CoversCosts(repair))
                    return true;
                Player.Instance.displayMessage("You have no materials of your own for this repair.");
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Crafting] Problem while repairing: " + ex);
            }
            return false;
        }

        private static void Finalizer(InvItemClass __state) { RepairQuotes.Subject = __state; }
    }

    // ---- crafting whitelist ----------------------------------------------------------------

    [HarmonyPatch(typeof(Workbench), "setRecipes", new Type[0])]
    internal static class WorkbenchSetRecipesPatch
    {
        private static bool Prefix(Workbench __instance)
        {
            if (HideoutRules.IsSiegeLocked())
                return false;
            // Before the native body, which copies this level and lists recipes by it.
            if (CraftingPolicy.Enforced && Controller.Instance != null)
                Controller.Instance.workbenchLevel = CraftingPolicy.PlannedLevel(__instance);
            return true;
        }

        private static void Postfix(Workbench __instance)
        {
            if (HideoutRules.IsSiegeLocked())
            {
                // Runs although the native body was skipped: recipes listed before the siege must go as well.
                if (__instance.workbenchInventory != null)
                    __instance.workbenchInventory.clear();
                return;
            }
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
            __instance.itemUpgradeSlots = HideoutActionService.GetMeleeUpgradeSlots(CraftingPolicy.CurrentPlan.WorkbenchLevel);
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

    /// <summary>
    /// The game shows the field crafting list only to a character that has learned a recipe, and forgets them all on
    /// every load. Recipes that need no workbench are therefore taught before the inventory opens.
    /// </summary>
    [HarmonyPatch(typeof(Player), "initiateOpenCloseInventory", new[] { typeof(Inventory) })]
    internal static class TeachFieldRecipesPatch
    {
        private static void Prefix(Player __instance)
        {
            try
            {
                if (CraftingPolicy.Enforced && ItemsDatabase.Instance != null)
                    CraftingPolicy.TeachFieldRecipes(__instance);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Crafting] Problem while teaching field recipes: " + ex);
            }
        }
    }

    /// <summary>Opening the workbench, whose storage is the stash, makes up for a failed refresh of the hideout inventory.</summary>
    [HarmonyPatch(typeof(Player), "initiateOpenCloseInventory", new[] { typeof(Inventory) })]
    internal static class RefreshStashPatch
    {
        private static void Prefix()
        {
            try
            {
                if (PluginServices.IsInExtractionHideout && !HideoutRules.IsSiegeLocked())
                    (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.RetryFailedHomeApply();
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[Inventory] Problem while refreshing the stash: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(CraftingRecipes), "doCraft", new[] { typeof(CraftingRecipes.Recipe) })]
    internal static class DoCraftPatch
    {
        private static bool Prefix(CraftingRecipes __instance, CraftingRecipes.Recipe recipe, out StackScope __state)
        {
            __state = StackScope.Current;
            if (HideoutRules.RefuseWhileSealed())
                return false;
            if (!CraftingPolicy.Enforced || recipe == null)
                return true;
            if (!CraftingPolicy.CheckCraft(__instance, recipe))
                return false;
            var spec = CraftingPolicy.BuildSpec(__instance, recipe);
            if (PoweredWorkbench.IsPowered(spec))
            {
                PoweredWorkbench.Craft(__instance, spec);
                return false;
            }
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
            if (HideoutRules.RefuseWhileSealed())
                return false;
            if (!CraftingPolicy.Enforced || InventoryController.Instance.RepairMode || InventoryController.Instance.UpgradeMode)
                return true;
            var recipes = __instance.baseClass != null ? __instance.baseClass.GetComponent<CraftingRecipes>() : null;
            var index = __instance.usedRecipe;
            var recipe = recipes != null && index >= 0 && index < recipes.recipes.Count ? recipes.recipes[index] : null;
            if (!CraftingPolicy.CheckCraft(recipes, recipe))
                return false;
            var spec = CraftingPolicy.BuildSpec(recipes, recipe);
            return !PoweredWorkbench.IsPowered(spec) || PoweredWorkbench.CanStartCraft(spec);
        }
    }

    // ---- weapon upgrades -------------------------------------------------------------------

    /// <summary>Opens the upgrade menu. Repairs do not come through here.</summary>
    [HarmonyPatch(typeof(InvItemClass), "tryToUpgrade", new Type[0])]
    internal static class TryToUpgradePatch
    {
        private static bool Prefix(InvItemClass __instance)
        {
            if (!CraftingPolicy.Enforced)
                return true;
            if (HideoutRules.RefuseWhileSealed())
                return false;
            if (!PluginServices.IsInExtractionHideout)
                return HideoutTransaction.Refuse("Melee upgrades require the hideout workbench.");
            if (CraftingPolicy.CurrentPlan.WorkbenchLevel < 2)
                return HideoutTransaction.Refuse("Weapon upgrades need workbench tier 2.");
            return !ProvenanceTracker.IsIssued(__instance) || HideoutTransaction.Refuse(ItemUpgradePolicy.IssuedRefusal);
        }
    }

    /// <summary>Colours the weapons in upgrade mode. The native slot count follows another workbench scale.</summary>
    [HarmonyPatch(typeof(InvItemClass), "isUpgradeAvailable", new Type[0])]
    internal static class InvItemClassIsUpgradeAvailablePatch
    {
        private static void Postfix(InvItemClass __instance, ref bool __result)
        {
            if (CraftingPolicy.Enforced)
                __result = IsAvailable(__instance);
        }

        private static bool IsAvailable(InvItemClass item)
        {
            if (!PluginServices.IsInExtractionHideout || HideoutRules.IsSiegeLocked() || ProvenanceTracker.IsIssued(item)
                || item.baseClass == null || item.baseClass.upgrades == null)
                return false;
            var slots = HideoutActionService.GetMeleeUpgradeSlots(CraftingPolicy.CurrentPlan.WorkbenchLevel);
            return slots > 0 && item.upgrades.Count < slots
                && item.baseClass.upgrades.Any(u => u != null && !item.hasUpgrade(u) && ItemUpgradePolicy.HasOwnedMaterials(u));
        }
    }

    [HarmonyPatch(typeof(ItemUpgrade), "requirementsMet", new Type[0])]
    internal static class ItemUpgradeRequirementsMetPatch
    {
        private static void Postfix(ItemUpgrade __instance, ref bool __result)
        {
            if (__result && PluginServices.IsInExtractionMode)
                __result = ItemUpgradePolicy.HasOwnedMaterials(__instance);
        }
    }

    /// <summary>The bar's end is handled by PlayerProgressBarCompletedPatch.</summary>
    [HarmonyPatch(typeof(UpgradeItemBtn), "tryToCraft", new Type[0])]
    internal static class UpgradeItemBtnTryToCraftPatch
    {
        private static bool Prefix(UpgradeItemBtn __instance)
        {
            return !CraftingPolicy.Enforced || PoweredWorkbench.CanStartUpgrade(__instance.invItem, __instance.itemUpgrade);
        }
    }
}
