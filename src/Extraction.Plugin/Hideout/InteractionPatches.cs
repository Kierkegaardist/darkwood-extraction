using System;
using System.Globalization;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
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
            // Every station comes through here, whatever was clicked to use it.
            if (HideoutRules.Active && HideoutRules.RefuseWhileSealed())
                return;
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            if (PluginServices.InputGate != null && PluginServices.InputGate.IsModalActive)
                return;
            if (PlayerRestController.IsResting)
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
            if (PlayerRestController.IsResting)
                return;
            if (HideoutTraps.IsSprung(selected) && !HideoutRules.IsSiegeLocked())
            {
                // The game shows no action on a trap that has gone off.
                if (player.cursor != null)
                {
                    if (player.cursor.actionText != null)
                        player.cursor.actionText.text = Language.Get("Disarm", "UI");
                    ShowIcon(player.cursor, selected, "Hand");
                }
                return;
            }
            var selectedItem = selected.GetComponent<Item>();
            if (selectedItem != null && selectedItem.beingDragged)
            {
                PluginServices.Presentation?.SetInteractionPrompt(null);
                return;
            }
            var interactable = Find(selected);
            if (interactable == null)
            {
                if (HideoutRules.Active && HideoutRules.IsSiegeLocked() && selectedItem != null && HideoutRules.IsDraggableFurniture(selectedItem) && player.cursor != null)
                {
                    player.cursor.hasItemMenu = false;
                    if (player.cursor.actionText != null)
                        player.cursor.actionText.text = Language.Get("Drag", "UI");
                    ShowIcon(player.cursor, selected, "Hand");
                }
                else if (HideoutRules.Active && selectedItem != null && player.cursor != null && HideoutFurnitureService.IsBench(selectedItem) && HideoutRules.IsDraggableFurniture(selectedItem))
                {
                    // The game counts what the bench can do and finds only the dragging.
                    player.cursor.hasItemMenu = true;
                    PluginServices.Presentation?.SetInteractionPrompt("WORKBENCH  [HOLD] DRAG");
                    if (player.MouseText != null)
                        player.MouseText.SetActive(false);
                }
                return;
            }

            var item = interactable.GetComponent<Item>() ?? selectedItem;
            bool draggable = HideoutRules.Active && item != null && HideoutRules.IsDraggableFurniture(item);
            if (draggable && HideoutRules.IsSiegeLocked())
            {
                if (player.cursor != null)
                {
                    player.cursor.hasItemMenu = false;
                    if (player.cursor.actionText != null)
                        player.cursor.actionText.text = Language.Get("Drag", "UI");
                    ShowIcon(player.cursor, selected, "Hand");
                }
                if (player.MouseText != null)
                    player.MouseText.SetActive(false);
                PluginServices.Presentation?.SetInteractionPrompt(interactable.PromptText + "  [LMB] DRAG");
                return;
            }

            // The marker sits on the character root, the click target may be a child of it.
            // Merchant prefabs differ in where they keep the NPC, so both directions count.
            // Fixtures such as the oven speak through an NPC of their own, but are used, not talked to.
            bool isPerson = interactable.Kind == InteractionKind.Talk;
            bool isNpc = isPerson || !IsHideoutFixture(interactable.Kind)
                && (interactable.GetComponentInChildren<NPC>(true) != null
                    || interactable.GetComponentInParent<NPC>() != null);
            string action = isNpc ? "Talk" : "Use";
            string icon = isNpc ? "Talk" : "Hand";

            var cursor = player.cursor;
            if (cursor != null)
            {
                cursor.hasItemMenu = draggable;
                if (cursor.actionText != null)
                    cursor.actionText.text = Language.Get(action, "UI");
                ShowIcon(cursor, selected, icon);
            }

            // The native name label would print the raw localization key of a generated Item. For people it shows the name.
            if (player.MouseText != null)
                player.MouseText.SetActive(isPerson);

            PluginServices.Presentation?.SetInteractionPrompt(isPerson ? null : PromptOf(interactable, draggable));
        }

        private static string PromptOf(ExtractionInteractable interactable, bool draggable)
        {
            string text = interactable.PromptText;
            if (interactable.Kind == InteractionKind.Seat)
                text = "SIT: " + interactable.PromptText;
            else if (interactable.Kind == InteractionKind.Bed)
            {
                var config = PluginServices.Catalog?.Furniture;
                var profile = PluginServices.Coordinator?.CurrentProfile;
                if (HideoutBuildPolicy.IsPlayerBed(config, profile, interactable.TargetId))
                {
                    var bed = profile?.Hideout?.BuiltFurniture?.Find(b => b != null && string.Equals(b.FurnitureId, interactable.TargetId, StringComparison.OrdinalIgnoreCase));
                    var label = bed != null ? HideoutBuildPolicy.LabelOf(config, profile, bed) : interactable.PromptText;
                    text = "LIE DOWN: " + label;
                }
            }
            return draggable ? text + "  [HOLD] DRAG" : text;
        }

        // A little less than the native opening takes, or it would start once more.
        private const float OpenSeconds = 0.18f;
        private static Transform _iconFor;
        private static string _icon;
        private static float _iconSince;
        private static int _iconFrame;

        /// <summary>This runs every frame. The icon opens once and then stays: opened again and again it flickers.</summary>
        private static void ShowIcon(global::Cursor cursor, Transform selected, string icon)
        {
            if (_iconFor != selected || _icon != icon || Time.frameCount - _iconFrame > 2)
            {
                _iconFor = selected;
                _icon = icon;
                _iconSince = Time.unscaledTime;
            }
            _iconFrame = Time.frameCount;
            // Also draws the text.
            cursor.doAction("Open", icon, !UiInput.ControllerMode);
            if (Time.unscaledTime - _iconSince >= OpenSeconds)
                cursor.doAction("Idle", icon, !UiInput.ControllerMode);
        }

        private static bool IsHideoutFixture(InteractionKind kind)
        {
            switch (kind)
            {
                case InteractionKind.HideoutGenerator:
                case InteractionKind.HideoutOven:
                case InteractionKind.HideoutSaw:
                case InteractionKind.HideoutFieldRadio:
                case InteractionKind.HideoutMedStation:
                case InteractionKind.HideoutWeaponBench:
                case InteractionKind.HideoutSecureBox:
                case InteractionKind.HideoutStash:
                case InteractionKind.Trophy:
                case InteractionKind.Barricade:
                case InteractionKind.Bed:
                case InteractionKind.Teammate:
                case InteractionKind.Farm:
                case InteractionKind.Stove:
                case InteractionKind.Seat:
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
    /// The hideout world is never saved, only the bound stash and furniture and what the player carries. Anything
    /// that could store, drop or hand out items elsewhere is therefore closed.
    /// </summary>
    internal static class HideoutRules
    {
        internal const string Sealed = "Sealed while the hideout is under attack.";
        internal const string UseStations = "USE STASH OR WORKBENCH";
        internal const string FloorNotSaved = "STORE GEAR IN STASH — FLOOR ITEMS ARE NOT SAVED";

        private const string ThrowAgain = "AGAIN TO THROW AWAY";
        private const float ThrowSeconds = 4f;
        private static InvItemClass _toThrow;
        private static float _throwUntil;

        /// <summary>A click beside all windows is being handled, not the closing of the inventory.</summary>
        internal static bool ClickedOutside;

        /// <summary>
        /// Nothing can lie on the floor of the hideout, so what is dropped there is gone. True on the second try with the same item.
        /// </summary>
        internal static bool ConfirmsThrow(InvItemClass item)
        {
            if (RefuseWhileSealed())
                return false;
            if (_toThrow == item && Time.unscaledTime < _throwUntil)
            {
                _toThrow = null;
                AudioController.Play("UI_placeItem");
                return true;
            }
            _toThrow = item;
            _throwUntil = Time.unscaledTime + ThrowSeconds;
            _nextMessageAt = 0f;
            Say(ThrowAgain);
            return false;
        }

        private const float MessageInterval = 1.5f;
        private static float _nextMessageAt;

        internal static bool Active
        {
            get { return PluginServices.IsInExtractionHideout; }
        }

        /// <summary>From the moment a siege is prepared until its summary is closed, nothing in the hideout may change.</summary>
        internal static bool IsSiegeLocked()
        {
            if (PluginServices.IsInSiege)
                return true;
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return false;
            switch (coordinator.Phase)
            {
                case SessionPhase.PreparingSiege:
                case SessionPhase.InSiege:
                case SessionPhase.SettlingSiege:
                case SessionPhase.SiegeSummary:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>True, with a message, while a siege keeps the hideout sealed.</summary>
        internal static bool RefuseWhileSealed()
        {
            if (!IsSiegeLocked())
                return false;
            Say(Sealed);
            return true;
        }

        /// <summary>Why something was refused: the siege, or the usual reason.</summary>
        internal static void SayRefused(string usualReason)
        {
            Say(IsSiegeLocked() ? Sealed : usualReason);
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
            var sealedOff = IsSiegeLocked();

            if (IsBoundStash(inventory) || IsBoundFurnitureStorage(inventory))
                return !sealedOff;
            // Native activate drags or switches these and opens nothing.
            if (inventory == null && IsDraggableFurniture(item))
                return true;
            if (HideoutTraps.IsTracked(item))
                return !sealedOff;

            var bench = item.GetComponent<Workbench>();
            if (bench == null)
                bench = item.GetComponentInParent<Workbench>();
            // Another bench in the world would open storage that is never saved.
            if (bench != null)
                return !sealedOff && (hubBench == null || bench == hubBench)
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

        internal static bool IsBoundFurnitureStorage(Inventory inventory)
        {
            var bridge = PluginServices.InventoryBridge as DarkwoodInventoryBridge;
            return bridge != null && bridge.IsLiveFurniture(inventory);
        }

        /// <summary>Also during a siege, when it can block a door but is not saved.</summary>
        internal static bool IsDraggableFurniture(Item item)
        {
            return PluginServices.Furniture != null && PluginServices.Furniture.IsDraggable(item);
        }
    }

    /// <summary>The hideout is always known, so it shows no discovery popup, and neither does what a base was built on. Raid locations keep theirs.</summary>
    [HarmonyPatch(typeof(Location), "discoverMe", new[] { typeof(bool), typeof(bool), typeof(bool) })]
    internal static class HideoutDiscoveryPopupPatch
    {
        private static void Prefix(ref bool showPopup)
        {
            if (PluginServices.IsInExtractionHideout || Raid.FactionCompound.Current != null)
                showPopup = false;
        }
    }

    [HarmonyPatch(typeof(Item), "activate", new Type[0])]
    internal static class ItemActivatePatch
    {
        private static bool Prefix(Item __instance, ref bool __result)
        {
            // A drag in progress ends through activate and must always be allowed to drop.
            if (__instance.beingDragged)
                return true;

            var interactable = InteractionSupport.Find(__instance);
            if (interactable != null)
            {
                if (HideoutRules.Active && HideoutRules.IsSiegeLocked() && HideoutRules.IsDraggableFurniture(__instance))
                {
                    __instance.dragMe();
                    __result = true;
                    return false;
                }
                // The click is ours: the native Item behind the proxy must never react.
                __result = true;
                InteractionSupport.Dispatch(interactable);
                return false;
            }

            if (HideoutRules.Active && !__instance.beingDragged && HideoutTraps.IsTracked(__instance))
            {
                // Natively a sprung trap opens as a container, and a ready one can refuse for lack of a free slot.
                __result = true;
                HideoutTraps.Disarm(Player.Instance, __instance);
                return false;
            }

            if (HideoutRules.Active && HideoutRules.IsSiegeLocked() && HideoutRules.IsDraggableFurniture(__instance))
            {
                __instance.dragMe();
                __result = true;
                return false;
            }

            if (!HideoutRules.Active || HideoutRules.IsAllowed(__instance))
                return true;
            __result = false;
            HideoutRules.SayRefused(HideoutRules.UseStations);
            return false;
        }
    }

    /// <summary>Paths may lead through furniture, which gives way, but it is no place to stand, spawn or put anything.</summary>
    [HarmonyPatch(typeof(Core), "isPointWalkable", new[] { typeof(Vector3) })]
    internal static class FurnitureGroundPatch
    {
        private static void Postfix(Vector3 position, ref bool __result)
        {
            if (__result && PluginServices.IsInExtractionHideout && PluginServices.Furniture != null && PluginServices.Furniture.StandsAt(position))
                __result = false;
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
            HideoutRules.SayRefused(HideoutRules.UseStations);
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
                || interactable.Kind == InteractionKind.LastTransmissionCache
                || interactable.Kind == InteractionKind.BaseArmory
                || interactable.Kind == InteractionKind.BasePrisoner
                || interactable.Kind == InteractionKind.Outpost
                || interactable.Kind == InteractionKind.FieldStashCache))
            {
                InteractionSupport.Dispatch(interactable);
                return false;
            }
            if (!HideoutRules.Active)
                return true;
            if (HideoutTraps.IsTracked(__instance))
            {
                HideoutTraps.Disarm(Player.Instance, __instance);
                return false;
            }
            var bench = __instance.GetComponent<Workbench>();
            if (bench != null && !HideoutRules.IsSiegeLocked() && bench == (PluginServices.Hideout as HideoutController)?.HubWorkbench)
            {
                bench.open();
                return false;
            }
            var inventory = __instance.GetComponent<Inventory>();
            if ((HideoutRules.IsBoundStash(inventory) || HideoutRules.IsBoundFurnitureStorage(inventory)) && !HideoutRules.IsSiegeLocked())
                return true;
            HideoutRules.SayRefused(HideoutRules.UseStations);
            return false;
        }

        private static void Postfix(Item __instance)
        {
            // Own storage is never shown as already searched.
            if (HideoutRules.Active && HideoutRules.IsBoundFurnitureStorage(__instance.GetComponent<Inventory>()))
                __instance.searched = false;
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
            HideoutRules.SayRefused(HideoutRules.UseStations);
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
            HideoutRules.SayRefused(HideoutRules.UseStations);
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
        private static bool Prefix(InvSlot __instance)
        {
            if (!HideoutRules.Active)
                return true;
            if (!InvItemClass.isNull(__instance.invItem) && HideoutRules.ConfirmsThrow(__instance.invItem))
            {
                __instance.removeItem();
                PluginServices.Coordinator?.CommitHideoutInventoryIfStable();
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(InventoryController), "onShortClick", new Type[0])]
    internal static class ClickOutsidePatch
    {
        private static void Prefix(InventoryController __instance)
        {
            HideoutRules.ClickedOutside = __instance.UIslot == null;
        }

        private static void Finalizer()
        {
            HideoutRules.ClickedOutside = false;
        }
    }

    /// <summary>
    /// Mouse drop, and closing the inventory with an item on the cursor. Neither uses InvSlot.dropItem. Dropped twice, the
    /// item is thrown away. On closing it goes back to a slot, or stays on the cursor if there is none.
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
                NativeItemReference held;
                if (HideoutRules.ClickedOutside && PluginServices.InventoryBridge is DarkwoodInventoryBridge bridge && bridge.PeekHeldItem(out held) != null)
                {
                    if (HideoutRules.ConfirmsThrow(__0))
                    {
                        bridge.ClearHeldItem();
                        Player.Instance.refreshRecipes();
                        PluginServices.Coordinator?.CommitHideoutInventoryIfStable();
                    }
                    return false;
                }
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
            if (!PluginServices.IsInExtractionHideout || __instance.beingDragged)
                return true;
            if (!HideoutRules.IsDraggableFurniture(__instance))
                return false;
            PluginServices.Furniture.BeforeDrag(__instance);
            return true;
        }

        private static void Postfix(Item __instance)
        {
            if (PluginServices.IsInExtractionHideout)
                PluginServices.Furniture?.AfterDragAttempt(__instance);
        }
    }

    [HarmonyPatch(typeof(Item), "waitToCheckWhileDragging", new Type[0])]
    internal static class ItemWatchDragPatch
    {
        private static bool Prefix(Item __instance, ref System.Collections.IEnumerator __result)
        {
            if (!HideoutRules.Active || !HideoutRules.IsDraggableFurniture(__instance))
                return true;
            __result = PluginServices.Furniture.WatchDrag(__instance);
            return false;
        }
    }

    [HarmonyPatch(typeof(Item), "stopDragging", new[] { typeof(bool) })]
    internal static class ItemStopDraggingPatch
    {
        private static void Postfix(Item __instance)
        {
            // The native method does nothing while the player is still taking hold or letting go.
            if (!PluginServices.IsInExtractionHideout || __instance.beingDragged)
                return;
            try { PluginServices.Furniture?.OnDragStopped(__instance); }
            catch (Exception ex) { InteractionSupport.Report("stopDragging", ex); }
        }
    }

    /// <summary>
    /// A living person is a target too, but one that does nothing, and may be found before what stands on him: the
    /// spot to talk to him, or to bandage him.
    /// </summary>
    [HarmonyPatch(typeof(Player), "getSelectedObject")]
    internal static class PlayerFindSelectedPatch
    {
        private static void Postfix(Player __instance, ref Transform __result)
        {
            if (__result == null || !PluginServices.IsInExtractionMode || !IsLiving(__result))
                return;
            foreach (var other in __instance.selectedTransforms)
            {
                if (other == null || other == __result || IsLiving(other) || InteractionSupport.Find(other) == null)
                    continue;
                __instance.currentlySelectedTransform = other;
                __result = other;
                return;
            }
        }

        private static bool IsLiving(Transform target)
        {
            var character = target.GetComponent<Character>();
            return character != null && character.alive;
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
