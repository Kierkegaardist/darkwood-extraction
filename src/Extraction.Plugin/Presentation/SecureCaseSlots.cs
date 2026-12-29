using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    using Controller = global::Controller;
    using Core = global::Core;
    using Globals = global::Globals;
    using InvItemClass = global::InvItemClass;
    using InvSlot = global::InvSlot;
    using Inventory = global::Inventory;
    using InventoryController = global::InventoryController;
    using InventoryLabel = global::InventoryLabel;
    using ItemMenu = global::ItemMenu;
    using Player = global::Player;
    using UIInvSlot = global::UIInvSlot;

    /// <summary>
    /// The secure case: slots of the game's own kind below the open backpack, clear of the windows that open beside it. They only show what the pouch service
    /// holds, and every move goes through that service. The game treats them like those of a dead man, which it never fills by itself.
    /// </summary>
    internal sealed class SecureCaseSlots
    {
        private const float SlotSize = 60f;
        private const float Gap = 24f;
        private const float LabelHeight = 45f;
        private const float PollSeconds = 0.1f;

        /// <summary>The game keeps this setter to itself.</summary>
        private static readonly MethodInfo SetSlot = AccessTools.PropertySetter(typeof(UIInvSlot), "slot");

        internal static SecureCaseSlots Current { get; private set; }

        private readonly IRaidCoordinator _coordinator;
        private GameObject _root;
        private Transform _backpack;
        private Inventory _case;
        private string _shown = string.Empty;
        private float _nextPoll;

        internal SecureCaseSlots(IRaidCoordinator coordinator)
        {
            _coordinator = coordinator;
            Current = this;
        }

        internal bool IsShown
        {
            get { return _root != null; }
        }

        internal static int PlannedCapacity(CampaignProfile profile)
        {
            int balance = PluginServices.Catalog?.Balance != null ? PluginServices.Catalog.Balance.SecurePouchCapacity : 1;
            CapacityPlan plan = profile != null ? PluginServices.Upgrades?.ResolveCapacityPlan(profile) : null;
            return Mathf.Max(1, plan != null ? plan.SecurePouchSlots : balance);
        }

        internal static int UsedSlots(SerializedInventory pouch)
        {
            return InventoryOperations.EnumerateItems(pouch).Count();
        }

        // ---- Picture ----

        internal void Tick(bool allowed)
        {
            Player player = Player.Instance;
            Inventory bag = player != null ? player.Inventory : null;
            ISecurePouchService pouch = PluginServices.SecurePouch;
            bool show = allowed && pouch != null && bag != null && bag.open && bag.thisUI != null && player.alive && !player.dying && !player.inShop && !player.inLevelingMenu;
            if (!show)
            {
                Remove();
                return;
            }

            bool isNew = _root == null || _backpack != bag.thisUI.transform;
            if (!isNew && Time.unscaledTime < _nextPoll)
                return;
            _nextPoll = Time.unscaledTime + PollSeconds;
            if (isNew && _coordinator.Phase == SessionPhase.Hideout)
                pouch.InitializeForHideout(_coordinator.CurrentProfile);
            SerializedInventory held = pouch.CurrentSnapshot;
            string state = Signature(held, pouch.Capacity);
            if (!isNew && state == _shown)
                return;
            Remove();
            _shown = state;
            Build(bag, held, pouch.Capacity);
        }

        private void Remove()
        {
            _shown = string.Empty;
            _backpack = null;
            if (_root == null)
                return;
            // The popup may describe an item that is redrawn.
            InventoryController controller = InventoryController.Instance;
            if (controller != null && _case != null && controller.UIslot != null && controller.UIslot.slot.inventory == _case)
            {
                controller.UIslot = null;
                controller.itemPopup.hide();
            }

            foreach (InvSlot slot in _case != null ? _case.slots : new List<InvSlot>())
            {
                if (slot.invItem.UIInvItem != null)
                    slot.invItem.UIInvItem.despawn();
                if (slot.UIInvSlot != null)
                    UnityEngine.Object.Destroy(slot.UIInvSlot.gameObject);
            }

            UnityEngine.Object.Destroy(_root);
            _root = null;
            _case = null;
        }

        private void Build(Inventory bag, SerializedInventory held, int capacity)
        {
            _backpack = bag.thisUI.transform;
            _root = new GameObject("ExtractionSecureCase");
            _root.transform.SetParent(_backpack, false);
            int columns = Mathf.Max(1, bag.maxColumns);
            float z = -(Mathf.CeilToInt(bag.slots.Count / (float)columns) * SlotSize + Gap + LabelHeight);
            _root.transform.localPosition = new Vector3(0f, 0f, z);
            _case = _root.AddComponent<Inventory>();
            _case.dontInitialize = true;
            _case.ignoreInOverview = true;
            _case.invType = Inventory.InvType.deathDrop;
            _case.maxColumns = columns;
            _case.open = true;
            // The popup of an item works out its place from the slot and the window it lies in.
            _case.thisUI = bag.thisUI;
            for (int i = 0; i < capacity; i++)
            {
                GameObject tile = Core.AddPrefab("UI/InvSlot", new Vector3(i % columns * SlotSize, 0f, z - i / columns * SlotSize), Quaternion.Euler(90f, 0f, 0f), bag.thisUI);
                tile.transform.localScale = Vector3.one;
                InvSlot slot = new InvSlot { name = "Case" + i, inventory = _case, invItem = new InvItemClass() };
                slot.UIInvSlot = tile.GetComponent<UIInvSlot>();
                SetSlot.Invoke(slot.UIInvSlot, new object[] { slot });
                slot.UIInvSlot.initialize();
                _case.slots.Add(slot);
                slot.switchTexture();
                SerializedItem item = ItemAt(held, i);
                if (item != null)
                    (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.ShowItem(slot, item);
                slot.UIInvSlot.sprite.color = Color.white;
                slot.UIInvSlot.sprite.Build();
            }

            InventoryLabel label = Core.AddPrefab("UI/InventoryLabel", new Vector3((columns - 1) * SlotSize / 2f, 0f, LabelHeight), Quaternion.identity, _root).GetComponent<InventoryLabel>();
            label.transform.localEulerAngles = new Vector3(90f, 0f, 0f);
            label.transform.localScale = Vector3.one;
            Vector3 scale = label.labelSprite.scale;
            scale.x = 2f * columns;
            label.labelSprite.scale = scale;
            label.labelSprite.SortingOrder = -1;
            label.leftText.transform.localPosition = new Vector3(-(columns - 1) * SlotSize / 2f - 15f, 5f, 0f);
            label.leftText.text = "CASE";
            label.rightText.text = string.Empty;
            float tooWide = (label.leftText.GetEstimatedMeshBoundsForString("CASE").size.x + 30f) / label.thisRenderer.bounds.size.x;
            if (tooWide > 1f)
                label.leftText.scale = label.leftText.scale / tooWide;
        }

        private static string Signature(SerializedInventory held, int capacity)
        {
            StringBuilder text = new StringBuilder().Append(capacity);
            foreach (SerializedSlot slot in held.Slots)
            {
                if (slot != null && !InventoryOperations.IsEmpty(slot.Item))
                    text.Append('|').Append(slot.Index).Append(':').Append(slot.Item.InstanceId).Append('x').Append(slot.Item.Amount);
            }

            return text.ToString();
        }

        private static SerializedItem ItemAt(SerializedInventory held, int index)
        {
            return held.Slots.FirstOrDefault(slot => slot != null && slot.Index == index && !InventoryOperations.IsEmpty(slot.Item))?.Item;
        }

        // ---- Moves ----

        /// <summary>A click on one of the slots: puts away what is on the cursor, or takes the item out.</summary>
        internal bool TryClick(UIInvSlot under)
        {
            if (_case == null || under == null || under.slot == null || under.slot.inventory != _case)
                return false;
            Player player = Player.Instance;
            if (Core.ForbidInputs || player == null || player.crafting || player.repairingItem || player.upgradingItem)
                return true;
            if (!InvItemClass.isNull(Controller.Instance.pickedUpItem))
                PutAwayHeld();
            else if (!InvItemClass.isNull(under.slot.invItem))
                TakeOut(_case.slots.IndexOf(under.slot));
            return true;
        }

        /// <summary>
        /// The key of the case with the backpack open: the item under the cursor goes in, an empty slot gets the first item of the case.
        /// False when it points at nothing.
        /// </summary>
        internal bool TryKey()
        {
            if (_case == null || ItemMenu.Instance != null && ItemMenu.Instance.opened)
                return false;
            if (!InvItemClass.isNull(Controller.Instance.pickedUpItem) && !Globals.Instance.controllerMode)
            {
                PutAwayHeld();
                return true;
            }

            InvSlot slot = Globals.Instance.controllerMode ? Player.Instance.currentlySelectedInvSlot
                : InventoryController.Instance.UIslot != null ? InventoryController.Instance.UIslot.slot : null;
            if (slot == null || slot.inventory == null)
                return false;
            if (slot.inventory == _case)
            {
                if (!InvItemClass.isNull(slot.invItem))
                    TakeOut(_case.slots.IndexOf(slot));
            }
            else if (InvItemClass.isNull(slot.invItem))
            {
                int full = _case.slots.FindIndex(one => !InvItemClass.isNull(one.invItem));
                if (full >= 0)
                    TakeOut(full);
            }
            else
            {
                PutAway(slot.invItem);
            }

            return true;
        }

        private void PutAwayHeld()
        {
            string error;
            if (_coordinator.Phase == SessionPhase.InRaid)
            {
                PluginServices.SecurePouch.TryRaidDepositHeld(_coordinator.SessionGenerationId, out error);
                Finish(error);
                return;
            }

            IInventoryBridge bridge = PluginServices.InventoryBridge;
            NativeItemReference native;
            SerializedItem item = bridge.PeekHeldItem(out native);
            if (item == null)
                return;
            // Refused while it is still on the cursor.
            if (!CanTake(item, native, out error))
                Finish(error);
            else if (!bridge.ResolveCursorHeldItem())
                Finish("No free slot.");
            else
                PutAway(bridge.ListCarryableItems(true).FirstOrDefault(one => one.InstanceId == item.InstanceId));
        }

        private void PutAway(InvItemClass item)
        {
            NativeItemReference reference = (PluginServices.InventoryBridge as DarkwoodInventoryBridge)?.FindReference(item);
            string error;
            if (reference == null)
                Finish("Take it first.");
            else if (!CanTake(DarkwoodInventoryBridge.SerializeLiveItem(item), reference, out error))
                Finish(error);
            else
                PutAway(reference);
        }

        private bool CanTake(SerializedItem item, NativeItemReference native, out string error)
        {
            ISecurePouchService pouch = PluginServices.SecurePouch;
            if (!pouch.CanStore(item, native, out error))
                return false;
            if (UsedSlots(pouch.CurrentSnapshot) >= pouch.Capacity)
                error = "The secure case is full.";
            return error.Length == 0;
        }

        private void PutAway(NativeItemReference reference)
        {
            string error = string.Empty;
            if (_coordinator.Phase == SessionPhase.InRaid)
                PluginServices.SecurePouch.TryRaidDeposit(_coordinator.SessionGenerationId, reference, out error);
            else
                error = AtHome(() => _coordinator.RequestHideoutPouchDeposit(reference));
            Finish(error);
        }

        private void TakeOut(int index)
        {
            string error;
            if (_coordinator.Phase == SessionPhase.InRaid)
                PluginServices.SecurePouch.TryRaidWithdraw(_coordinator.SessionGenerationId, index, out error);
            else
                error = AtHome(() => _coordinator.RequestHideoutPouchWithdraw(index));
            Finish(error);
        }

        private string AtHome(Action request)
        {
            request();
            return _coordinator.LastError ?? string.Empty;
        }

        private void Finish(string error)
        {
            _nextPoll = 0f;
            if (string.IsNullOrEmpty(error))
                AudioController.Play("UI_placeItem");
            else if (Player.Instance != null)
                Core.displayMessage(error, Player.Instance.transform, 3f);
        }
    }

    [HarmonyPatch(typeof(InventoryController), "onShortClick", new Type[0])]
    internal static class SecureCaseClickPatch
    {
        private static bool Prefix(InventoryController __instance)
        {
            if (SecureCaseSlots.Current == null || Globals.Instance == null || Globals.Instance.controllerMode)
                return true;
            try
            {
                return !SecureCaseSlots.Current.TryClick(__instance.UIslot);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[SecureCase] The click failed: " + ex);
                return false;
            }
        }
    }
}
