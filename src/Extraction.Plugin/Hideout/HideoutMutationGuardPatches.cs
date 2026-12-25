using System;
using System.Collections;
using System.Linq;
using System.Reflection;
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
        internal const string FortificationsLocked = "Hideout fortifications unlock in a future update.";
        internal const string TrapsLocked = "Hideout traps unlock in a future update.";
        internal const string TrapsFixed = "Hideout traps cannot be disarmed here.";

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

        internal static bool RefuseTrap(Player player)
        {
            try
            {
                player.proxyItem.hide();
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("hide trap preview", ex);
            }
            return Refuse(TrapsLocked);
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

    // ---- fortifications and traps --------------------------------------------------------

    [HarmonyPatch(typeof(ConstructionMenu), "initialize", new[] { typeof(Transform) })]
    internal static class ConstructionMenuPatch
    {
        private static bool Prefix()
        {
            return !HideoutRules.Active || HideoutMutationGuard.Refuse(HideoutMutationGuard.FortificationsLocked);
        }
    }

    [HarmonyPatch(typeof(Player), "initiateConstruction", new Type[0])]
    internal static class PlayerConstructionPatch
    {
        private static bool Prefix()
        {
            return !HideoutRules.Active || HideoutMutationGuard.Refuse(HideoutMutationGuard.FortificationsLocked);
        }
    }

    [HarmonyPatch(typeof(Player), "itemPlacedAction", new Type[0])]
    internal static class PlayerPlaceItemPatch
    {
        private static bool Prefix(Player __instance)
        {
            return !HideoutMutationGuard.IsPlacingTrap(__instance) || HideoutMutationGuard.RefuseTrap(__instance);
        }
    }

    /// <summary>The ordinary click sets an item down too, by a copy of the same code.</summary>
    [HarmonyPatch(typeof(Player), "itemDefaultAction", new Type[0])]
    internal static class PlayerDefaultActionPatch
    {
        private static bool Prefix(Player __instance)
        {
            return !HideoutMutationGuard.IsPlacingTrap(__instance) || HideoutMutationGuard.RefuseTrap(__instance);
        }
    }

    [HarmonyPatch(typeof(Player), "attemptToDisarm", new[] { typeof(Item) })]
    internal static class PlayerDisarmPatch
    {
        private static bool Prefix()
        {
            return !HideoutRules.Active || HideoutMutationGuard.Refuse(HideoutMutationGuard.TrapsFixed);
        }
    }

    /// <summary>A disarmed trap would become a free item.</summary>
    [HarmonyPatch(typeof(Item), "disarm", new Type[0])]
    internal static class ItemDisarmPatch
    {
        private static bool Prefix()
        {
            return !HideoutRules.Active || HideoutMutationGuard.Refuse(HideoutMutationGuard.TrapsFixed);
        }
    }
}
