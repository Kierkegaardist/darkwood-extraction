using System;
using System.Globalization;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Hideout
{
    internal static class InteractionSupport
    {
        internal static ExtractionInteractable Find(Component component)
        {
            return PluginServices.IsInExtractionMode ? ExtractionInteractable.Resolve(component) : null;
        }

        /// <summary>Hands a click on one of our stations to the coordinator.</summary>
        internal static void Dispatch(ExtractionInteractable interactable)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            if (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive)
                return;

            try
            {
                long sessionId;
                if (string.IsNullOrEmpty(interactable.SessionId))
                {
                    sessionId = coordinator.SessionGenerationId;
                }
                else if (!long.TryParse(interactable.SessionId, NumberStyles.Integer, CultureInfo.InvariantCulture, out sessionId))
                {
                    PluginServices.Diagnostics?.LogWarning("[Interaction] Unreadable session id '" + interactable.SessionId + "' on " + interactable.name);
                    return;
                }

                if (coordinator.IsSessionCurrent(sessionId))
                    coordinator.HandleInteraction(interactable.Kind, interactable.TargetId, sessionId);
                else
                    PluginServices.Diagnostics?.LogWarning("[Interaction] Ignored stale interaction " + interactable.Kind + " from session " + sessionId);
            }
            catch (Exception ex)
            {
                Report("Dispatch", ex);
            }
        }

        internal static void ApplyPrompt(Player player, Transform selected)
        {
            if (selected == null || player == null || player.selectedObject != selected)
                return;
            var interactable = Find(selected);
            if (interactable == null)
                return;

            // The marker sits on the character root, the click target may be a child of it.
            // Merchant prefabs differ in where they keep the NPC, so both directions count.
            // Fixtures such as the oven speak through an NPC of their own, but are used, not talked to.
            bool isNpc = !IsHideoutFixture(interactable.Kind)
                && (interactable.GetComponentInChildren<NPC>(true) != null
                    || interactable.GetComponentInParent<NPC>() != null);
            string action = isNpc ? "Talk" : "Use";
            string icon = isNpc ? "Talk" : "Hand";

            var cursor = player.cursor;
            if (cursor != null)
            {
                cursor.hasItemMenu = false;
                if (cursor.actionText != null)
                    cursor.actionText.text = Language.Get(action, "UI");
                cursor.doAction("Open", icon, !UiInput.ControllerMode);
            }

            // The native name label would print the raw localization key of a generated Item.
            if (player.MouseText != null)
                player.MouseText.SetActive(false);

            PluginServices.Presentation?.SetInteractionPrompt(interactable.PromptText);
        }

        private static bool IsHideoutFixture(InteractionKind kind)
        {
            switch (kind)
            {
                case InteractionKind.HideoutGenerator:
                case InteractionKind.HideoutOven:
                case InteractionKind.HideoutFieldRadio:
                case InteractionKind.HideoutMedStation:
                case InteractionKind.HideoutSecureBox:
                    return true;
                default:
                    return false;
            }
        }

        internal static void Report(string where, Exception ex)
        {
            PluginServices.Diagnostics?.LogError("[Interaction] " + where + ": " + ex);
        }
    }

    /// <summary>
    /// The hideout world is never saved, only the bound stash and what the player carries. Anything
    /// that could store, drop or hand out items elsewhere is therefore closed.
    /// </summary>
    internal static class HideoutRules
    {
        internal const string UseStations = "USE STASH TRUNK OR WORKBENCH";
        internal const string FloorNotSaved = "STORE GEAR IN STASH TRUNK — FLOOR ITEMS ARE NOT SAVED";

        private const float MessageInterval = 1.5f;
        private static float _nextMessageAt;

        internal static bool Active
        {
            get { return PluginServices.IsInExtractionHideout; }
        }

        internal static void Say(string message)
        {
            float now = Time.unscaledTime;
            if (now < _nextMessageAt)
                return;
            _nextMessageAt = now + MessageInterval;
            try
            {
                if (Player.Instance != null)
                    Player.Instance.displayMessage(message);
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("message", ex);
            }
        }

        internal static bool IsAllowed(Item item)
        {
            var hub = PluginServices.Hideout as HideoutController;
            var hubBench = hub != null ? hub.HubWorkbench : null;
            var inventory = item.GetComponent<Inventory>();

            if (IsBoundStash(inventory))
                return true;

            var bench = item.GetComponent<Workbench>();
            if (bench == null)
                bench = item.GetComponentInParent<Workbench>();
            // Another bench in the world would open storage that is never saved.
            if (bench != null)
                return (hubBench == null || bench == hubBench)
                    && (bench.gameObject == item.gameObject || inventory == null || inventory == bench.workbenchInventory);

            if (inventory != null || item.isDroppedItem || item.invItem != null)
                return false;
            if (item.GetComponent<NPC>() != null
                || item.GetComponent<OutsideLocations>() != null
                || item.GetComponent<DreamTransition>() != null
                || item.GetComponent<TimeSkip>() != null
                || item.GetComponent<ExperienceMachine>() != null
                || HideoutMutationGuard.HoldsFuel(item)
                || item.GetComponent<InteractiveItem>() != null
                || item.GetComponent<JournalNoteReference>() != null
                || item.GetComponent<DeathDrop>() != null)
                return false;
            if (item.constructible != null && !item.constructible.constructed)
                return false;
            return item.switchable || item.isLight || item.GetComponent<Door>() != null;
        }

        internal static bool IsBoundStash(Inventory inventory)
        {
            var hub = PluginServices.Hideout as HideoutController;
            return inventory != null && hub != null && hub.HubWorkbench != null
                && inventory == hub.HubWorkbench.normalInventory;
        }
    }

    [HarmonyPatch(typeof(Item), "activate", new Type[0])]
    internal static class ItemActivatePatch
    {
        private static bool Prefix(Item __instance, ref bool __result)
        {
            var interactable = InteractionSupport.Find(__instance);
            if (interactable != null)
            {
                // The click is ours: the native Item behind the proxy must never react.
                __result = true;
                InteractionSupport.Dispatch(interactable);
                return false;
            }

            // A drag in progress ends through activate and must be able to.
            if (!HideoutRules.Active || __instance.beingDragged || HideoutRules.IsAllowed(__instance))
                return true;
            __result = false;
            HideoutRules.Say(HideoutRules.UseStations);
            return false;
        }
    }

    /// <summary>The item menu switches the generator on and off without going through Item.activate.</summary>
    [HarmonyPatch(typeof(Item), "switchMe", new Type[0])]
    internal static class ItemSwitchPatch
    {
        private static bool Prefix(Item __instance)
        {
            if (!HideoutRules.Active)
                return true;
            var interactable = InteractionSupport.Find(__instance);
            if (interactable != null)
            {
                InteractionSupport.Dispatch(interactable);
                return false;
            }
            if (!HideoutMutationGuard.HoldsFuel(__instance))
                return true;
            HideoutRules.Say(HideoutRules.UseStations);
            return false;
        }
    }

    /// <summary>The right-click menu opens containers without going through Item.activate.</summary>
    [HarmonyPatch(typeof(Item), "openInventory", new Type[0])]
    internal static class ItemOpenInventoryPatch
    {
        private static bool Prefix(Item __instance)
        {
            var interactable = InteractionSupport.Find(__instance);
            if (interactable != null && (HideoutRules.Active
                || interactable.Kind == InteractionKind.LockedVault
                || interactable.Kind == InteractionKind.LastTransmissionCache))
            {
                InteractionSupport.Dispatch(interactable);
                return false;
            }
            if (!HideoutRules.Active)
                return true;
            if (HideoutRules.IsBoundStash(__instance.GetComponent<Inventory>()))
                return true;
            HideoutRules.Say(HideoutRules.UseStations);
            return false;
        }
    }

    /// <summary>The right-click menu picks up floor items without going through Item.activate.</summary>
    [HarmonyPatch(typeof(Item), "getDroppedItem", new Type[0])]
    internal static class ItemGetDroppedItemPatch
    {
        private static bool Prefix()
        {
            if (!HideoutRules.Active)
                return true;
            HideoutRules.Say(HideoutRules.UseStations);
            return false;
        }
    }

    [HarmonyPatch(typeof(NPC), "talkTo", new Type[0])]
    internal static class NpcTalkToPatch
    {
        private static bool Prefix(NPC __instance)
        {
            var interactable = InteractionSupport.Find(__instance);
            if (interactable != null)
            {
                InteractionSupport.Dispatch(interactable);
                return false;
            }
            if (!HideoutRules.Active)
                return true;
            HideoutRules.Say(HideoutRules.UseStations);
            return false;
        }
    }

    /// <summary>Releases an aimed item such as a lit flare; called on every aim release, mostly as a no-op.</summary>
    [HarmonyPatch(typeof(Player), "dropItem", new[] { typeof(bool) })]
    internal static class PlayerDropItemPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (!HideoutRules.Active)
                return true;
            var current = __instance.currentItem;
            if (__instance.heldItem == null || InvItemClass.isNull(current) || !current.baseClass.dropOnReleaseAim)
                return true;
            // Skipping also skips the stack decrement, so the item stays in its slot.
            HideoutRules.Say(HideoutRules.FloorNotSaved);
            return false;
        }
    }

    /// <summary>Gamepad drop.</summary>
    [HarmonyPatch(typeof(InvSlot), "dropItem", new Type[0])]
    internal static class InvSlotDropItemPatch
    {
        private static bool Prefix()
        {
            if (!HideoutRules.Active)
                return true;
            HideoutRules.Say(HideoutRules.FloorNotSaved);
            return false;
        }
    }

    /// <summary>
    /// Mouse drop, and closing the inventory with an item on the cursor. Neither uses
    /// InvSlot.dropItem. The item goes back to a slot, or stays on the cursor if there is none.
    /// </summary>
    [HarmonyPatch(typeof(Player), "spawnDroppedInvItem", new[] { typeof(InvItemClass) })]
    internal static class PlayerSpawnDroppedInvItemPatch
    {
        private static bool Prefix(InvItemClass __0, ref Transform __result)
        {
            if (!HideoutRules.Active)
                return true;
            var controller = Controller.Instance;
            // Items from elsewhere have no slot to return to; refusing them would destroy them.
            if (controller == null || __0 == null || controller.pickedUpItem != __0)
                return true;

            __result = null;
            try
            {
                PluginServices.InventoryBridge?.ResolveCursorHeldItem();
            }
            catch (Exception ex)
            {
                InteractionSupport.Report("spawnDroppedInvItem", ex);
            }
            HideoutRules.Say(HideoutRules.FloorNotSaved);
            return false;
        }
    }

    [HarmonyPatch(typeof(Item), "dragMe", new Type[0])]
    internal static class ItemDragMePatch
    {
        // dragMe toggles, so a drag already in progress must still be allowed to end.
        private static bool Prefix(Item __instance)
        {
            return !PluginServices.IsInExtractionHideout || __instance.beingDragged;
        }
    }

    [HarmonyPatch(typeof(Player), "selectObjectMouseAndKeyboard", new[] { typeof(Transform), typeof(bool) })]
    internal static class PlayerSelectMousePatch
    {
        private static void Postfix(Player __instance, Transform selectedTransform)
        {
            try { InteractionSupport.ApplyPrompt(__instance, selectedTransform); }
            catch (Exception ex) { InteractionSupport.Report("selectObjectMouseAndKeyboard", ex); }
        }
    }

    [HarmonyPatch(typeof(Player), "selectObjectController", new[] { typeof(Transform), typeof(bool) })]
    internal static class PlayerSelectControllerPatch
    {
        private static void Postfix(Player __instance, Transform selectedTransform)
        {
            try { InteractionSupport.ApplyPrompt(__instance, selectedTransform); }
            catch (Exception ex) { InteractionSupport.Report("selectObjectController", ex); }
        }
    }

    [HarmonyPatch(typeof(Player), "deselectObject", new[] { typeof(bool) })]
    internal static class PlayerDeselectPatch
    {
        private static void Postfix()
        {
            // Selection re-applies the prompt in the same frame when another station is hovered.
            if (PluginServices.IsInExtractionMode)
                PluginServices.Presentation?.SetInteractionPrompt(null);
        }
    }
}
