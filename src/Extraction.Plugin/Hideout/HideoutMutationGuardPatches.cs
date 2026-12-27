using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using System.Collections;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Fuel, essence, traps and fortifications belong to the campaign. The native game would change them in a world
    /// that is never saved, or use up items for nothing, so its own ways of doing so are closed in the hideout.
    /// </summary>
    internal static class HideoutMutationGuard
    {
        internal const string UseGeneratorPanel = "Use the Generator panel to refuel.";
        internal const string FortificationsLocked = "That cannot be fortified.";
        internal const string TrapsLocked = "That cannot be set up inside the hideout.";
        internal const string TrapsFixed = "That cannot be disarmed here.";

        // Everything the game lets the player set down is a trap or an explosive.
        private static readonly string[] TrapTypes =
        {
            "barrelExploding", "beartrap", "brokenGlass", "chainTrap", "fartPillow", "gasBottle"
        };

        internal static bool Refuse(string message)
        {
            HideoutRules.Say(message);
            return false;
        }

        internal static bool HoldsFuel(Component target)
        {
            return target != null && (target.GetComponent<Generator>() != null || target.GetComponent<Saw>() != null);
        }

        internal static bool IsPouringIntoMachine(Player player)
        {
            return HideoutRules.Active && player != null && HoldsFuel(player.currentlySelectedTransform);
        }

        internal static void StopPouring(Player player)
        {
            try
            {
                // Ends the pouring sound and animation as well, which it only does while still pouring.
                player.stopUsingItem();
                player.interruptProgressBar();
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("stop pouring", ex);
            }
            player.spillingLiquid = false;
            HideoutRules.Say(UseGeneratorPanel);
        }

        /// <summary>
        /// True if this click would set a trap down. Clicks on the stash or a door with a trap in hand stay possible.
        /// </summary>
        internal static bool IsPlacingTrap(Player player)
        {
            if (!HideoutRules.Active || player.proxyItem == null || player.progressBar != null
                || !player.proxyItem.canPlace || player.running || InvItemClass.isNull(player.currentItem))
                return false;
            var type = player.currentItem.type;
            return type != null && (TrapTypes.Contains(type, StringComparer.OrdinalIgnoreCase)
                || type.IndexOf("trap", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static bool RefuseTrap(Player player, string message)
        {
            try
            {
                player.proxyItem.hide();
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("hide trap preview", ex);
            }
            return Refuse(message);
        }
    }

    // ---- fuel ----------------------------------------------------------------------------

    /// <summary>Fuel burns per powered action, never with time.</summary>
    [HarmonyPatch(typeof(Generator), "drainFuel", new Type[0])]
    internal static class GeneratorDrainFuelPatch
    {
        private static bool Prefix() { return !HideoutRules.Active; }
    }

    [HarmonyPatch(typeof(Generator), "addFuel", new[] { typeof(float) })]
    internal static class GeneratorAddFuelPatch
    {
        private static bool Prefix() { return !HideoutRules.Active; }
    }

    [HarmonyPatch(typeof(Saw), "addFuel", new[] { typeof(float) })]
    internal static class SawAddFuelPatch
    {
        private static bool Prefix() { return !HideoutRules.Active; }
    }

    [HarmonyPatch(typeof(Player), "waitToSpillLiquid", new Type[0])]
    internal static class PlayerSpillLiquidPatch
    {
        private static bool Prefix(Player __instance, ref IEnumerator __result)
        {
            if (!HideoutMutationGuard.IsPouringIntoMachine(__instance))
                return true;
            // The caller hands the result to StartCoroutine, which does not accept null.
            __result = new object[0].GetEnumerator();
            HideoutMutationGuard.StopPouring(__instance);
            return false;
        }
    }

    /// <summary>
    /// The native loop reads the target anew at every step, so the player can start on the ground and then move the
    /// cursor to the generator. It drains the can right after adding fuel, hence the check before each step.
    /// </summary>
    [HarmonyPatch]
    internal static class PlayerSpillLiquidStepPatch
    {
        private static MethodBase TargetMethod()
        {
            var iterator = typeof(Player).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
                .First(type => type.Name.Contains("waitToSpillLiquid"));
            return AccessTools.Method(iterator, "MoveNext");
        }

        private static bool Prefix(ref bool __result)
        {
            var player = Player.Instance;
            if (!HideoutMutationGuard.IsPouringIntoMachine(player))
                return true;
            __result = false;
            if (player.spillingLiquid)
                HideoutMutationGuard.StopPouring(player);
            return false;
        }
    }

    // ---- oven ----------------------------------------------------------------------------

    /// <summary>The native oven spends campaign essence on native skills, neither of which exists here.</summary>
    [HarmonyPatch(typeof(ExperienceMachine), "tryToCook", new Type[0])]
    internal static class ExperienceMachineCookPatch
    {
        private static bool Prefix()
        {
            if (!PluginServices.IsInExtractionMode)
                return true;
            if (HideoutRules.Active)
            {
                try { PluginServices.Coordinator?.RequestOpenOven(); }
                catch (Exception ex) { InteractionSupport.Report("tryToCook", ex); }
            }
            return false;
        }
    }

    // ---- saw -----------------------------------------------------------------------------

    /// <summary>The native saw burns its own tank and makes boards in an inventory that is never saved.</summary>
    [HarmonyPatch(typeof(Saw), "tryToConvert", new Type[0])]
    internal static class SawTryToConvertPatch
    {
        private static bool Prefix()
        {
            if (!PluginServices.IsInExtractionMode)
                return true;
            if (HideoutRules.Active)
            {
                try { PluginServices.Coordinator?.RequestOpenSaw(); }
                catch (Exception ex) { InteractionSupport.Report("tryToConvert", ex); }
            }
            return false;
        }
    }

    // ---- fortifications --------------------------------------------------------------------

    /// <summary>
    /// Building on doors and windows. The native menu and hammering are kept, but the result comes from the campaign:
    /// quoted before the first hit, committed on the last, and then shown on the fixture. The native code would apply
    /// the barricade first and take the materials afterwards, from a world that is never saved.
    /// </summary>
    internal static class HideoutConstruction
    {
        private const int HitsToFinish = 3; // as Door and Window count them
        private const float NormalMass = 2f;

        private static HideoutActionKind _action;
        private static string _fixtureId;
        private static Transform _fixture;
        private static int _hits;

        /// <summary>Only while the menu hands an accepted order to the player.</summary>
        internal static bool Starting { get; private set; }

        internal static bool CanOpenMenu(Transform target)
        {
            if (HideoutRules.RefuseWhileSealed())
                return false;
            var service = PluginServices.Fortifications;
            if (service == null || string.IsNullOrEmpty(service.ResolveFixtureId(target)))
                return HideoutMutationGuard.Refuse(HideoutMutationGuard.FortificationsLocked);
            // The player may have hit the door meanwhile. The menu has to offer what the campaign would accept.
            service.ApplyState(PluginServices.CampaignStore?.Current);
            return true;
        }

        /// <summary>False leaves the menu open, as the native code does when materials are missing.</summary>
        internal static bool TryStart(ConstructionMenu menu)
        {
            Clear();
            if (HideoutRules.RefuseWhileSealed())
            {
                menu.close();
                return false;
            }
            var action = ActionFor(menu.selectedIcon.type);
            var fixtureId = PluginServices.Fortifications?.ResolveFixtureId(menu.selectedObject);
            if (action == HideoutActionKind.None || string.IsNullOrEmpty(fixtureId))
                return HideoutMutationGuard.Refuse(HideoutMutationGuard.FortificationsLocked);
            if (!HideoutTransaction.CanStart(home => Quote(action, home, fixtureId)))
                return false;

            // The campaign also counts the stash, which the icon does not know about.
            foreach (var requirement in menu.selectedIcon.requirements)
                requirement.met = true;
            _action = action;
            _fixtureId = fixtureId;
            _fixture = menu.selectedObject;
            PluginServices.Fortifications.ResetFixtureBuildProgress(_fixture);
            Starting = true;
            return true;
        }

        internal static void Started()
        {
            if (!Starting)
                return;
            Starting = false;
            HideoutFortificationService.NeutralizeConstruction();
            var player = Player.Instance;
            if (player == null || !player.wantToHammer)
                Clear();
        }

        /// <summary>One blow of the hammer, in place of the whole native reaction to it.</summary>
        internal static void Hit(Player player)
        {
            if (_action == HideoutActionKind.None || _fixture == null || HideoutRules.IsSiegeLocked())
            {
                Stop(player);
                HideoutRules.RefuseWhileSealed();
                return;
            }
            AudioController.Play("hammer_barricade", player.transform);
            if (++_hits < HitsToFinish)
                return;

            var action = _action;
            var fixtureId = _fixtureId;
            try
            {
                // Still hammering: ending it re-equips the selected item, which must be one of the redrawn inventory.
                if (HideoutTransaction.Complete(InventoryCompletionKind.Constructing, home => Execute(action, home, fixtureId)))
                    HideoutTransaction.Try("showing a fortification", () => PluginServices.Fortifications.ApplyState(PluginServices.CampaignStore.Current));
            }
            finally
            {
                Stop(player);
            }
        }

        /// <summary>The native interruption forgets the half-built fixture and the weight that pins the player down.</summary>
        internal static void Interrupted(Player player)
        {
            if (_action == HideoutActionKind.None)
                return;
            Clear();
            if (player.Rigidbody != null)
                player.Rigidbody.mass = NormalMass;
        }

        private static void Stop(Player player)
        {
            Clear();
            try
            {
                player.endHammering();
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("end hammering", ex);
                player.wantToHammer = false;
                player.hammering = false;
                player.performingAction = false;
            }
            player.doneBuilding = false;
        }

        private static void Clear()
        {
            if (_fixture != null)
                PluginServices.Fortifications?.ResetFixtureBuildProgress(_fixture);
            HideoutFortificationService.NeutralizeConstruction();
            Starting = false;
            _action = HideoutActionKind.None;
            _fixtureId = null;
            _fixture = null;
            _hits = 0;
        }

        /// <summary>What this mod asks for, or gives back.</summary>
        internal static void ShowPrice(ConstructionIcon icon)
        {
            var fixtureId = PluginServices.Fortifications?.ResolveFixtureId(ConstructionMenu.Instance.selectedObject);
            var opening = HideoutDefensePolicy.Openings(PluginServices.Catalog?.Furniture, PluginServices.CampaignStore?.Current, true).Find(o => o.Id == fixtureId);
            if (opening == null)
                return;
            var isRefund = icon.type == "dismantle";
            var price = isRefund ? HideoutDefensePolicy.Refund(opening) : HideoutDefensePolicy.Price(icon.type == "door" ? DefenseWork.Rebuild : DefenseWork.Barricade);
            icon.requirements.Clear();
            foreach (var material in price ?? new List<KeyValuePair<string, int>>())
                icon.requirements.Add(new ConstructionRequirement(material.Value, 0f, material.Key) { reclaim = isRefund, met = isRefund || CountOwned(material.Key) >= material.Value });
        }

        /// <summary>In the storage and on the player.</summary>
        internal static int CountOwned(string typeId)
        {
            string unstable;
            var bridge = PluginServices.InventoryBridge;
            var home = bridge != null && bridge.IsInventoryStateStable(out unstable) ? bridge.CaptureHomeInventory() : null;
            return InventoryOperations.CountItems(InventoryOperations.EnumerateItems(home ?? PluginServices.CampaignStore?.Current?.HomeInventory)
                .Where(item => !InventoryOperations.IsIssued(item)), typeId);
        }

        private static HideoutActionKind ActionFor(string icon)
        {
            switch (icon)
            {
                case "wood": return HideoutActionKind.BarricadeFixture;
                case "door": return HideoutActionKind.RebuildDoor;
                case "dismantle": return HideoutActionKind.DismantleFortification;
                default: return HideoutActionKind.None;
            }
        }

        private static HideoutActionQuote Quote(HideoutActionKind action, HomeInventorySnapshot home, string fixtureId)
        {
            var actions = PluginServices.HideoutActions;
            var profile = PluginServices.CampaignStore.Current;
            switch (action)
            {
                case HideoutActionKind.BarricadeFixture: return actions.QuoteBarricadeFixture(profile, home, fixtureId);
                case HideoutActionKind.RebuildDoor: return actions.QuoteRebuildDoor(profile, home, fixtureId);
                default: return actions.QuoteDismantleFortification(profile, home, fixtureId);
            }
        }

        private static HideoutActionResult Execute(HideoutActionKind action, HomeInventorySnapshot home, string fixtureId)
        {
            var actions = PluginServices.HideoutActions;
            switch (action)
            {
                case HideoutActionKind.BarricadeFixture: return actions.BarricadeFixture(home, fixtureId);
                case HideoutActionKind.RebuildDoor: return actions.RebuildDoor(home, fixtureId);
                default: return actions.DismantleFortification(home, fixtureId);
            }
        }
    }

    [HarmonyPatch(typeof(ConstructionMenu), "initialize", new[] { typeof(Transform) })]
    internal static class ConstructionMenuPatch
    {
        private static bool Prefix(Transform __0)
        {
            return !HideoutRules.Active || HideoutConstruction.CanOpenMenu(__0);
        }
    }

    /// <summary>The native menu shows the prices of the base game, and only counts what the player carries.</summary>
    [HarmonyPatch(typeof(ConstructionIcon), "initialize", new[] { typeof(string) })]
    internal static class ConstructionIconPricePatch
    {
        private static void Postfix(ConstructionIcon __instance)
        {
            if (!HideoutRules.Active)
                return;
            try { HideoutConstruction.ShowPrice(__instance); }
            catch (Exception ex) { InteractionSupport.Report("construction price", ex); }
        }
    }

    [HarmonyPatch(typeof(ConstructionPopupItem), "initialize", new[] { typeof(string), typeof(float), typeof(float) })]
    internal static class ConstructionPopupItemPatch
    {
        private static void Postfix(ConstructionPopupItem __instance, string itemType, float needsResources)
        {
            if (!HideoutRules.Active || __instance.haveResources == null)
                return;
            try
            {
                int owned = HideoutConstruction.CountOwned(itemType);
                __instance.haveResources.text = Language.Get("youHave", "UI") + ": " + owned;
                __instance.haveResources.color = owned >= needsResources ? Color.white : new Color(0.75f, 0.22f, 0.22f, 1f);
                __instance.haveResources.Commit();
            }
            catch (Exception ex) { InteractionSupport.Report("construction materials", ex); }
        }
    }

    [HarmonyPatch(typeof(ConstructionMenu), "onInstantClick", new Type[0])]
    internal static class ConstructionMenuClickPatch
    {
        private static bool Prefix(ConstructionMenu __instance)
        {
            if (!HideoutRules.Active || !__instance.open || __instance.selectedIcon == null
                || InputScript.Instance.didInstantAction)
                return true;
            return HideoutConstruction.TryStart(__instance);
        }

        private static void Finalizer()
        {
            HideoutConstruction.Started();
        }
    }

    [HarmonyPatch(typeof(Player), "initiateConstruction", new Type[0])]
    internal static class PlayerConstructionPatch
    {
        private static bool Prefix()
        {
            return !HideoutRules.Active || HideoutConstruction.Starting
                || HideoutMutationGuard.Refuse(HideoutMutationGuard.FortificationsLocked);
        }
    }

    [HarmonyPatch(typeof(Player), "checkFrameTrigger", new[]
    {
        typeof(string), typeof(int), typeof(float), typeof(tk2dSpriteAnimationFrame.Trigger.Type), typeof(Vector3),
        typeof(Vector3), typeof(UnityEngine.Object), typeof(string), typeof(bool)
    })]
    internal static class PlayerHammerWorkPatch
    {
        private static bool Prefix(Player __instance, string eventInfo)
        {
            if (eventInfo != "HammerWork" || !HideoutRules.Active)
                return true;
            HideoutConstruction.Hit(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "stopAllPerformingActionAnims", new Type[0])]
    internal static class PlayerStopHammeringPatch
    {
        private static void Postfix(Player __instance)
        {
            if (HideoutRules.Active)
                HideoutConstruction.Interrupted(__instance);
        }
    }

    // ---- traps -----------------------------------------------------------------------------

    /// <summary>
    /// Placing and disarming the campaign's traps. The native progress bars are kept. What happens at their end is
    /// replaced, because the native code would pay or take items on its own.
    /// </summary>
    internal static class HideoutTraps
    {
        internal static bool IsTracked(object target)
        {
            return HideoutRules.Active && PluginServices.Traps != null && PluginServices.Traps.IsTrackedTrap(target);
        }

        internal static bool IsSprung(object target)
        {
            var service = PluginServices.Traps as HideoutTrapService;
            return HideoutRules.Active && service != null && service.IsSprung(target);
        }

        /// <summary>Checked when the player clicks. True lets the native progress bar start.</summary>
        internal static bool CanStartPlacing(Player player)
        {
            if (HideoutRules.IsSiegeLocked())
                return HideoutMutationGuard.RefuseTrap(player, HideoutRules.Sealed);
            var service = PluginServices.Traps as HideoutTrapService;
            if (service == null || !service.AcceptsPlacement || !HideoutFortificationCatalog.IsSupportedTrapType(player.currentItem.type))
                return HideoutMutationGuard.RefuseTrap(player, HideoutMutationGuard.TrapsLocked);
            // With an item on the cursor the native click does nothing.
            if (!InvItemClass.isNull(Controller.Instance.pickedUpItem))
                return true;
            var request = RequestAt(player.proxyItem.transform);
            return HideoutTransaction.CanStart(home =>
            {
                request.Source = SourceOf(player);
                return PluginServices.HideoutActions.QuotePlaceTrap(PluginServices.CampaignStore.Current, home, request);
            });
        }

        internal static void FinishPlacing(Player player)
        {
            if (HideoutRules.RefuseWhileSealed())
                return;
            var service = PluginServices.Traps as HideoutTrapService;
            if (player.proxyItem == null || service == null || !service.AcceptsPlacement)
            {
                HideoutMutationGuard.Refuse(HideoutMutationGuard.TrapsLocked);
                return;
            }

            // Read first: redrawing the inventory removes the preview.
            var request = RequestAt(player.proxyItem.transform);
            var done = HideoutTransaction.Complete(InventoryCompletionKind.PlacingTrap, home =>
            {
                request.Source = SourceOf(player);
                return PluginServices.HideoutActions.PlaceTrap(home, request);
            });
            if (!done)
                return;
            HideoutTransaction.Try("placing a trap", () =>
            {
                // The action service always appends the new trap.
                var record = PluginServices.CampaignStore.Current.Hideout.PlacedTraps.Last();
                service.SpawnPlacedTrap(record, false);
                AudioController.Play(record.TypeId == HideoutFortificationCatalog.TrapBrokenGlass ? "brokenGlass_use" : "beartrap_use", player.transform);
            });
        }

        /// <summary>Takes a sprung trap away at once and starts the progress bar for a ready one.</summary>
        internal static void Disarm(Player player, Item trap)
        {
            if (HideoutRules.RefuseWhileSealed() || player == null)
                return;
            if (IsSprung(trap))
            {
                FinishDisarming(trap);
                return;
            }
            if (player.progressBar != null || player.disarmingTrap || player.placingItem)
                return;
            var trapId = PluginServices.Traps.ResolveTrapId(trap);
            // Not Player.attemptToDisarm, which wants a free slot even when the salvage fits elsewhere.
            if (HideoutTransaction.CanStart(home => PluginServices.HideoutActions.QuoteDisarmTrap(PluginServices.CampaignStore.Current, home, trapId)))
                player.doDisarm(trap);
        }

        internal static void FinishDisarming(Item trap)
        {
            if (HideoutRules.RefuseWhileSealed())
                return;
            var trapId = trap != null && PluginServices.Traps != null ? PluginServices.Traps.ResolveTrapId(trap) : null;
            if (string.IsNullOrEmpty(trapId))
            {
                HideoutMutationGuard.Refuse(HideoutMutationGuard.TrapsFixed);
                return;
            }
            if (HideoutTransaction.Complete(InventoryCompletionKind.DisarmingTrap, home => PluginServices.HideoutActions.DisarmTrap(home, trapId)))
                HideoutTransaction.Try("removing a trap", () => PluginServices.Traps.RemoveTrapObject(trapId));
        }

        /// <summary>After capturing the inventory, which may give duplicate stacks new ids.</summary>
        private static NativeItemReference SourceOf(Player player)
        {
            return (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.FindReference(player.currentItem);
        }

        private static TrapPlacementRequest RequestAt(Transform preview)
        {
            // Lying flat, the sprite's up axis is its heading. Euler angles are ambiguous at 90 degrees.
            var heading = preview.up;
            return new TrapPlacementRequest
            {
                WorldX = preview.position.x,
                WorldY = preview.position.y,
                WorldZ = preview.position.z,
                RotationY = Mathf.Atan2(heading.x, heading.z) * Mathf.Rad2Deg
            };
        }
    }

    [HarmonyPatch(typeof(Player), "itemPlacedAction", new Type[0])]
    internal static class PlayerPlaceItemPatch
    {
        private static bool Prefix(Player __instance)
        {
            return !HideoutMutationGuard.IsPlacingTrap(__instance) || HideoutTraps.CanStartPlacing(__instance);
        }
    }

    /// <summary>The ordinary click sets an item down too, by a copy of the same code.</summary>
    [HarmonyPatch(typeof(Player), "itemDefaultAction", new Type[0])]
    internal static class PlayerDefaultActionPatch
    {
        private static bool Prefix(Player __instance)
        {
            return !HideoutMutationGuard.IsPlacingTrap(__instance) || HideoutTraps.CanStartPlacing(__instance);
        }
    }

    /// <summary>
    /// The end of the bar for placing, disarming or upgrading a weapon. The caller, ProgressBar.onCompleted, then
    /// clears the work flags and removes the preview and the bar itself. The native upgrade takes materials and
    /// changes the weapon directly, so it must not run in raids either.
    /// </summary>
    [HarmonyPatch(typeof(Player), "progressBarCompleted", new Type[0])]
    internal static class PlayerProgressBarCompletedPatch
    {
        private static readonly MethodInfo ResetProgressBar = AccessTools.Method(typeof(Player), "resetProgressBar");

        private static bool Prefix(Player __instance, Item ___trapBeingDisarmed)
        {
            var upgrading = PluginServices.IsInExtractionMode && __instance.upgradingItem;
            if (!upgrading && !(HideoutRules.Active && (__instance.placingItem || __instance.disarmingTrap)))
                return true;
            // Redrawing the inventory switches items, which would stop the bar halfway through this method.
            __instance.progressBar = null;
            try
            {
                if (upgrading)
                    PoweredWorkbench.Upgrade(__instance.itemBeingUpgraded, __instance.itemUpgradeBeingAdded);
                else if (__instance.placingItem)
                    HideoutTraps.FinishPlacing(__instance);
                else
                    HideoutTraps.FinishDisarming(___trapBeingDisarmed);
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("progressBarCompleted", ex);
            }
            finally
            {
                // resetProgressBar forgets the weapon and the upgrade, but leaves this flag to ProgressBar.stop.
                if (upgrading)
                    __instance.upgradingItem = false;
                ResetProgressBar.Invoke(__instance, null);
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "attemptToDisarm", new[] { typeof(Item) })]
    internal static class PlayerDisarmPatch
    {
        private static bool Prefix(Player __instance, Item __0)
        {
            if (!HideoutRules.Active)
                return true;
            if (!HideoutTraps.IsTracked(__0))
                return HideoutMutationGuard.Refuse(HideoutMutationGuard.TrapsFixed);
            HideoutTraps.Disarm(__instance, __0);
            return false;
        }
    }

    /// <summary>Natively a disarmed trap becomes free items.</summary>
    [HarmonyPatch(typeof(Item), "disarm", new Type[0])]
    internal static class ItemDisarmPatch
    {
        private static bool Prefix(Item __instance)
        {
            if (!HideoutRules.Active)
                return true;
            HideoutTraps.FinishDisarming(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(Trigger), "OnAfterTrigger", new[] { typeof(Collider), typeof(bool) })]
    internal static class TriggerSprungPatch
    {
        private static void Postfix(Trigger __instance)
        {
            // Restoring a sprung trap runs the same method.
            if (!HideoutRules.Active || __instance.loadedFromSave)
                return;
            try { PluginServices.Traps?.RecordTrapTriggered(__instance); }
            catch (Exception ex) { InteractionSupport.Report("OnAfterTrigger", ex); }
        }
    }

    // ---- mushrooms & organic essence specimens --------------------------------------------

    /// <summary>Specimens never rot in extraction mode (raids or hideout).</summary>
    [HarmonyPatch(typeof(InvItemClass), "drainDurability", new[] { typeof(float) })]
    internal static class InvItemDrainDurabilityPatch
    {
        private static bool Prefix(InvItemClass __instance)
        {
            return !(PluginServices.IsInExtractionMode && __instance != null && __instance.baseClass != null
                && __instance.baseClass.rottenItem != null);
        }
    }

    [HarmonyPatch(typeof(InvItemClass), "convertToRotten", new Type[0])]
    internal static class InvItemConvertToRottenPatch
    {
        private static bool Prefix() { return !PluginServices.IsInExtractionMode; }
    }

    /// <summary>Eating raw mushrooms would spend XP on native skills instead of feeding the essence lab.</summary>
    [HarmonyPatch(typeof(InvItemClass), "consumeExp", new Type[0])]
    internal static class InvItemConsumeExpPatch
    {
        private static bool Prefix()
        {
            if (!PluginServices.IsInExtractionMode)
                return true;
            HideoutRules.Say("COOK AT ESSENCE LAB");
            return false;
        }
    }
}
