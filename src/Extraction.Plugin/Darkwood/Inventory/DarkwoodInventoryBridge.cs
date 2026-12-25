using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    using Inventory = global::Inventory; // otherwise the name means this namespace

    /// <summary>
    /// Copies inventories between the campaign and the live game. Captures refuse to run until the campaign has
    /// been applied to the current scene, because an unapplied stash would look like an empty one.
    /// </summary>
    public sealed class DarkwoodInventoryBridge : IInventoryBridge
    {
        private const string PreferredHideout = "med_hideout_04";

        // Native regeneration only asks whether an item has been idle for a second. A cap keeps idle items from
        // looking changed at every autosave.
        private const float MaxDeactivatedElapsed = 10f;

        private readonly IDiagnosticsService _diagnostics;
        private readonly ContentCatalog _catalog;

        private Inventory _stash;
        private Inventory _appliedStash;
        private Player _appliedHomePlayer;
        private Player _appliedRaidPlayer;
        private Player _failedHomePlayer; // set while the campaign could not be shown to this player
        private ItemsDatabase _syncedDatabase;

        public DarkwoodInventoryBridge(IDiagnosticsService diagnostics, ContentCatalog catalog)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        private bool IsHomeLive
        {
            get { return _stash != null && _appliedStash == _stash && Player.Instance != null && _appliedHomePlayer == Player.Instance; }
        }

        // ---- state checks ----------------------------------------------------------------

        public bool IsInventoryStateStable(out string reason)
        {
            var player = Player.Instance;
            var controller = Controller.Instance;
            if (player == null || controller == null || player.Inventory == null || player.Hotbar == null)
                reason = "player is not loaded";
            else if (!InvItemClass.isNull(controller.pickedUpItem))
                reason = "an item is held on the cursor";
            else if (player.crafting || player.repairingItem || player.upgradingItem)
                reason = "crafting, repair or upgrade in progress";
            else if (PluginServices.IsInExtractionHideout && !IsHomeLive)
                reason = "the campaign inventory has not been applied yet";
            else
                reason = string.Empty;
            return reason.Length == 0;
        }

        public bool ResolveCursorHeldItem()
        {
            var controller = Controller.Instance;
            if (controller == null || controller.pickedUpItem == null)
                return true;

            var held = controller.pickedUpItem;
            if (InvItemClass.isNull(held))
            {
                controller.pickedUpItem = null;
                return true;
            }

            // Only a real item needs a slot. A preview copy still has its original in one.
            var original = FindPreviewOriginal(held);
            InvSlot target = null;
            if (original == null)
            {
                target = FindSlotFor(held.slot);
                if (target == null)
                    return false; // stays on the cursor; CaptureRaidLoadout includes it
            }

            ClearCursor(original);
            if (target != null)
            {
                target.createItem(held, held.amount);
                target.switchTexture();
            }
            return true;
        }

        /// <summary>Finds the live item that the held one is merely a copy of, or null if the held item is the only one.</summary>
        private InvItemClass FindPreviewOriginal(InvItemClass held)
        {
            var origin = held.slot;
            var inOrigin = origin != null && !InvItemClass.isNull(origin.invItem) ? origin.invItem : null;
            if (inOrigin != null && ProvenanceTracker.IsSameInstance(held, inOrigin))
                return inOrigin;

            var player = Player.Instance;
            var live = new[] { player != null ? player.Inventory : null, player != null ? player.Hotbar : null, IsHomeLive ? _stash : null }
                .Where(i => i != null)
                .SelectMany(i => i.getAllItems())
                .FirstOrDefault(i => ProvenanceTracker.IsSameInstance(held, i));
            if (live != null)
                return live;

            // Looks are only trusted when an id is missing, and only in the slot the copy came from. Two equal
            // bandages with different ids are two bandages.
            var untracked = inOrigin != null && (!ProvenanceTracker.TryGet(held, out _) || !ProvenanceTracker.TryGet(inOrigin, out _));
            return untracked && Globals.Instance != null && Globals.Instance.controllerMode
                && held.type == inOrigin.type && held.amount == inOrigin.amount && held.ammo == inOrigin.ammo
                && held.durability.Equals(inOrigin.durability)
                ? inOrigin
                : null;
        }

        /// <summary>Empties the cursor. A preview shares its icon with the original, which must keep it.</summary>
        private static void ClearCursor(InvItemClass original)
        {
            var controller = Controller.Instance;
            var held = controller != null ? controller.pickedUpItem : null;
            if (held == null)
                return;
            controller.pickedUpItem = null;
            if (held.UIInvItem != null && (original == null || held.UIInvItem != original.UIInvItem))
                held.UIInvItem.despawn();
            held.UIInvItem = null;
            var origin = held.slot;
            if (origin != null && origin.UIInvSlot != null && origin.UIInvSlot.controllerPickUp != null)
                origin.UIInvSlot.controllerPickUp.gameObject.SetActive(false);
            if (UI.Instance != null && UI.Instance.InventorySelectionPrompt != null)
                UI.Instance.InventorySelectionPrompt.Hide();
        }

        private InvSlot FindSlotFor(InvSlot origin)
        {
            var player = Player.Instance;
            if (player == null)
                return null;
            // The stash only counts while it shows the campaign. Anything put in earlier would be overwritten.
            var candidates = new[] { player.Inventory, player.Hotbar, IsHomeLive ? _stash : null }.Where(i => i != null).ToList();
            if (origin != null && InvItemClass.isNull(origin.invItem) && candidates.Contains(origin.inventory))
                return origin;
            return candidates.Select(i => i.getNextFreeSlot()).FirstOrDefault(s => s != null);
        }

        // ---- stash -----------------------------------------------------------------------

        public int GetStashSlotCount()
        {
            return _stash != null ? _stash.slots.Count : 0;
        }

        public bool BindHideoutStashInventory()
        {
            if (_stash != null)
                return true;
            if (PluginServices.IsInExtractionRun)
                return false;

            var workbench = FindHideoutWorkbench();
            if (workbench == null)
            {
                _diagnostics.LogError("[Inventory] No workbench with storage was found in the hideout.");
                return false;
            }

            _stash = workbench.normalInventory;
            _stash.init(); // no-op if Start already ran; otherwise Start would refill the slots after we clear them
            _stash.removeWhenEmpty = false;
            foreach (var saveable in _stash.GetComponents<SaveableObject>().Concat(workbench.GetComponents<SaveableObject>()))
                saveable.dontSave = true;
            ResizeInventoryToCapacity(_stash, ResolvePlan().StashSlots, true);
            return true;
        }

        public bool OpenHideoutStash()
        {
            if (!BindHideoutStashInventory())
                return false;
            RetryFailedHomeApply();
            if (!IsHomeLive)
                return false;
            if (!_stash.open)
                Player.Instance.initiateOpenCloseInventory(_stash);
            return _stash.open;
        }

        /// <summary>
        /// Shows the committed campaign again if the last attempt in this hideout failed. Does nothing otherwise,
        /// so it can never replace live items that have not been saved yet.
        /// </summary>
        public void RetryFailedHomeApply()
        {
            var profile = PluginServices.CampaignStore?.Current;
            if (_failedHomePlayer == null || _failedHomePlayer != Player.Instance || IsHomeLive || profile == null || profile.ActiveRun != null)
                return;
            Guard("refreshing the hideout inventory", () => ApplyHomeInventory(profile.HomeInventory));
        }

        private static Workbench FindHideoutWorkbench()
        {
            var from = Player.Instance != null ? Player.Instance.transform.position : Vector3.zero;
            return UObject.FindObjectsOfType<Workbench>()
                .Where(w => w.normalInventory != null)
                .OrderByDescending(w => HasAncestorNamed(w.transform, PreferredHideout))
                .ThenBy(w => (w.transform.position - from).sqrMagnitude)
                .FirstOrDefault();
        }

        private static bool HasAncestorNamed(Transform transform, string name)
        {
            for (; transform != null; transform = transform.parent)
            {
                if (transform.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        // ---- snapshots -------------------------------------------------------------------

        public HomeInventorySnapshot CaptureHomeInventory()
        {
            if (!IsHomeLive)
                throw new InvalidOperationException("The campaign inventory has not been applied to this hideout.");
            var player = Player.Instance;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            return new HomeInventorySnapshot
            {
                Stash = CaptureInventory(_stash, ids),
                PlayerInventory = CaptureInventory(player.Inventory, ids),
                Hotbar = CaptureInventory(player.Hotbar, ids),
                SelectedHotbarIndex = player.Hotbar.getSelectedSlotId()
            };
        }

        public void ApplyHomeInventory(HomeInventorySnapshot snapshot)
        {
            if (snapshot == null)
                throw new ArgumentNullException(nameof(snapshot));
            var player = RequirePlayer();
            if (!BindHideoutStashInventory())
                throw new InvalidOperationException("The hideout stash is not available.");

            // While the stash still counts as live, so a preview of a stash item is recognised as one.
            ReleaseCursor();
            // Cleared first: if anything below throws, a half-applied inventory must never be captured.
            _appliedStash = null;
            _appliedHomePlayer = null;
            _failedHomePlayer = player;
            SyncCatalogWithNativeItems();
            ApplyInventory(_stash, snapshot.Stash, ResolvePlan().StashSlots, true);
            ApplyCarried(player, snapshot.PlayerInventory, snapshot.Hotbar, snapshot.SelectedHotbarIndex);
            _appliedStash = _stash;
            _appliedHomePlayer = player;
            _failedHomePlayer = null;
        }

        public LoadoutSnapshot CaptureRaidLoadout()
        {
            var player = RequirePlayer();
            if (_appliedRaidPlayer != player)
                throw new InvalidOperationException("The raid loadout has not been applied to this player.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var loadout = new LoadoutSnapshot
            {
                PlayerInventory = CaptureInventory(player.Inventory, ids),
                Hotbar = CaptureInventory(player.Hotbar, ids),
                SelectedHotbarIndex = player.Hotbar.getSelectedSlotId()
            };

            // An item that had no free slot is still on the cursor. It gets an extra slot here, which settlement
            // empties into the stash.
            var held = Controller.Instance != null ? Controller.Instance.pickedUpItem : null;
            if (!InvItemClass.isNull(held) && FindPreviewOriginal(held) == null)
            {
                var metadata = ProvenanceTracker.GetOrCreate(held);
                ProvenanceTracker.EnsureUniqueId(metadata, ids);
                var backpack = loadout.PlayerInventory;
                backpack.Slots.Add(new SerializedSlot { Index = backpack.Capacity++, Item = Serialize(held, metadata) });
            }
            return loadout;
        }

        public void ApplyRaidLoadout(LoadoutSnapshot loadout)
        {
            if (loadout == null)
                throw new ArgumentNullException(nameof(loadout));
            var player = RequirePlayer();
            _appliedRaidPlayer = null;
            SyncCatalogWithNativeItems();
            ApplyCarried(player, loadout.PlayerInventory, loadout.Hotbar, loadout.SelectedHotbarIndex);
            _appliedRaidPlayer = player;
        }

        public void ClearPlayerInventory()
        {
            var player = RequirePlayer();
            ApplyCarried(player, SerializedInventory.Empty(0), SerializedInventory.Empty(0), 0);
        }

        /// <summary>Tags every live item and makes ids unique again after native stack splits.</summary>
        public void EnsureLiveInventoryTracking()
        {
            SyncCatalogWithNativeItems();
            var player = Player.Instance;
            if (player == null)
                return;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var inventory in new[] { _stash, player.Inventory, player.Hotbar })
            {
                if (inventory == null)
                    continue;
                foreach (var item in inventory.getAllItems())
                    ProvenanceTracker.EnsureUniqueId(ProvenanceTracker.GetOrCreate(item), ids);
            }
        }

        private void ReleaseCursor()
        {
            Guard("clearing the cursor", () =>
            {
                var held = Controller.Instance != null ? Controller.Instance.pickedUpItem : null;
                ClearCursor(held != null ? FindPreviewOriginal(held) : null);
            });
        }

        private void ApplyCarried(Player player, SerializedInventory backpack, SerializedInventory hotbar, int selectedIndex)
        {
            // The snapshot replaces everything the player holds. An item left on the cursor (it can outlive the
            // scene) is either already in the snapshot or gone, and placing it later would duplicate it.
            ReleaseCursor();
            Guard("switching off carried items", () =>
            {
                if (!InvItemClass.isNull(player.currentItem) && player.currentItem.activated)
                    player.currentItem.switchActive(false);
                player.Hotbar.deactivateSwitches("", true);
            });
            foreach (var item in player.Inventory.getAllItems().Concat(player.Hotbar.getAllItems()))
            {
                item.activated = false;
                player.activeItems.Remove(item);
            }
            foreach (var slot in player.Hotbar.slots)
                slot.selected = false;

            var plan = ResolvePlan();
            ApplyInventory(player.Inventory, backpack, plan.BackpackSlots, false);
            ApplyInventory(player.Hotbar, hotbar, plan.HotbarSlots, false);

            if (player.Hotbar.slots.Count == 0)
                return;
            var selected = player.Hotbar.slots[Mathf.Clamp(selectedIndex, 0, player.Hotbar.slots.Count - 1)];
            var selectedItem = selected.invItem;
            var shouldBeActive = selectedItem != null && selectedItem.shouldBeActive;
            // Not Inventory.selectSlot: it silently refuses while a menu is open or the world is still loading.
            selected.selected = true;
            Guard("selecting the hotbar slot", () => selected.select(true));
            if (!InvItemClass.isNull(selectedItem))
                selectedItem.shouldBeActive = shouldBeActive; // select() forces this on
        }

        // ---- one inventory ---------------------------------------------------------------

        public SerializedInventory CaptureInventory(Inventory inventory)
        {
            return CaptureInventory(inventory, new HashSet<string>(StringComparer.Ordinal));
        }

        private static SerializedInventory CaptureInventory(Inventory inventory, ISet<string> usedIds)
        {
            if (inventory == null)
                throw new ArgumentNullException(nameof(inventory));
            var result = SerializedInventory.Empty(inventory.slots.Count);
            for (var i = 0; i < inventory.slots.Count; i++)
            {
                var item = inventory.slots[i].invItem;
                if (InvItemClass.isNull(item))
                    continue;
                var metadata = ProvenanceTracker.GetOrCreate(item);
                ProvenanceTracker.EnsureUniqueId(metadata, usedIds);
                result.Slots.Add(new SerializedSlot { Index = i, Item = Serialize(item, metadata) });
            }
            return result;
        }

        private static SerializedItem Serialize(InvItemClass item, ItemMetadata metadata)
        {
            return new SerializedItem
            {
                InstanceId = metadata.InstanceId,
                Origin = metadata.Origin,
                IssuedKitId = metadata.IssuedKitId,
                TypeId = item.type,
                // Unlike the native SaveState, which stores ammo in "amount" for firearms.
                Amount = Math.Max(1, item.amount),
                Ammo = item.baseClass.hasAmmo ? item.ammo : 0,
                // Items without durability may report 0, which would read as "broken" and be worth nothing.
                Durability = item.baseClass.hasDurability ? Math.Max(0f, item.durability) : -1f,
                IsRecipe = item.isRecipe,
                RecipeFor = item.recipeFor ?? string.Empty,
                UsedRecipe = item.usedRecipe,
                ModifierQuality = (int)item.modifierQuality,
                Modifiers = item.modifiers.Where(m => m != null).Select(m => new SerializedModifier
                {
                    Type = (int)m.type,
                    Strength = m.strength,
                    IsAttachment = m.isAttachment,
                    StrengthType = (int)m.strengthType
                }).ToList(),
                UpgradeIds = item.upgrades.Where(u => u != null).Select(u => u.name).ToList(),
                ShouldBeActive = item.shouldBeActive,
                TimeSeen = item.timeSeen,
                TimeDeactivatedElapsed = Mathf.Clamp(Time.time - item.timeDeactivated, 0f, MaxDeactivatedElapsed)
            };
        }

        /// <summary>Restores a snapshot into the slots the inventory has, adding some only if an item needs them.</summary>
        public void ApplyInventory(Inventory inventory, SerializedInventory snapshot)
        {
            ApplyInventory(inventory, snapshot, null, false);
        }

        private void ApplyInventory(Inventory inventory, SerializedInventory snapshot, int? capacity, bool isStash)
        {
            if (inventory == null)
                throw new ArgumentNullException(nameof(inventory));

            inventory.init();
            foreach (var slot in inventory.slots)
            {
                slot.inventory = inventory;
                slot.inHotbar = inventory.isHotbar();
            }
            inventory.clear(); // also drops items configured in the editor

            var slots = (snapshot?.Slots ?? new List<SerializedSlot>())
                .Where(s => s?.Item != null && s.Index >= 0 && !string.IsNullOrEmpty(s.Item.TypeId) && s.Item.Amount > 0)
                .ToList();
            var occupied = slots.Count > 0 ? slots.Max(s => s.Index) + 1 : 0;
            ResizeInventoryToCapacity(inventory, Math.Max(occupied, capacity ?? inventory.slots.Count), isStash);

            foreach (var slot in slots)
                CreateItem(inventory.slots[slot.Index], slot.Item);

            if (inventory.invType == Inventory.InvType.playerInv || inventory.isHotbar())
            {
                Guard("restoring active items", () => inventory.checkForActiveSwitches(true));
                inventory.RefreshingItems = true;
            }
            inventory.refresh();
        }

        private void CreateItem(InvSlot slot, SerializedItem saved)
        {
            var type = saved.IsRecipe && !string.IsNullOrEmpty(saved.RecipeFor) ? saved.RecipeFor : saved.TypeId;
            if (!ItemsDatabase.Instance.hasItem(type))
                throw new InvalidOperationException($"Item '{type}' does not exist in this version of Darkwood.");

            var item = new InvItemClass(type, 1f, 1, (InvItem.ModifierQuality)saved.ModifierQuality, saved.IsRecipe);
            // Set directly: the constructor treats durability as a multiplier and amount as ammo for firearms.
            item.amount = saved.Amount;
            item.ammo = item.baseClass.hasAmmo ? Mathf.Clamp(saved.Ammo, 0, item.baseClass.clipSize) : 0;
            item.durability = saved.Durability < 0f ? item.baseClass.maxDurability : saved.Durability;
            item.usedRecipe = saved.UsedRecipe;
            item.shouldBeActive = saved.ShouldBeActive;
            item.timeSeen = saved.TimeSeen;
            item.timeDeactivated = Time.time - saved.TimeDeactivatedElapsed;
            item.modifiers = saved.Modifiers.Select(m => new InvItemModifier
            {
                type = (InvItemModifier.Type)m.Type,
                strength = m.Strength,
                isAttachment = m.IsAttachment,
                strengthType = (InvItemModifier.Strength)m.StrengthType
            }).ToList();
            foreach (var id in saved.UpgradeIds)
            {
                var upgrade = ItemsDatabase.Instance.getUpgrade(id);
                if (upgrade != null)
                    item.upgrades.Add(upgrade);
                else
                    _diagnostics.LogWarning($"[Inventory] Unknown upgrade '{id}' on '{type}' was dropped.");
            }

            ProvenanceTracker.Set(item, saved.InstanceId, saved.Origin, saved.IssuedKitId);
            var created = slot.createItem(item, item.amount);
            // createItem copies the item. Repeat the tag here so it holds even if that patch is not installed.
            ProvenanceTracker.Copy(item, created);
        }

        private CapacityPlan ResolvePlan()
        {
            return CapacityPlanResolver.Resolve(PluginServices.CampaignStore?.Current, _catalog);
        }

        /// <summary>
        /// Gives the inventory exactly the target number of slots, except that slots holding an item always stay.
        /// Call it before restoring items and after emptying the cursor.
        /// </summary>
        private static void ResizeInventoryToCapacity(Inventory inventory, int targetCapacity, bool isStash)
        {
            // The hotbar counts as open all the time, and the game adds and removes its slot icons itself. Any
            // other open window can only be extended: a new column count would not move the icons on screen.
            if (inventory.open && !inventory.isHotbar())
            {
                Grow();
                return;
            }

            var held = Controller.Instance != null ? Controller.Instance.pickedUpItem : null;
            var heldOrigin = InvItemClass.isNull(held) ? null : held.slot;
            var player = Player.Instance;
            while (inventory.slots.Count > targetCapacity)
            {
                var last = inventory.slots[inventory.slots.Count - 1];
                if (!InvItemClass.isNull(last.invItem) || last == heldOrigin)
                    break;
                if (player != null && player.currentlySelectedInvSlot == last)
                    player.currentlySelectedInvSlot = null;
                // Not removeSlot(slot), which leaves the layout position where it was.
                inventory.removeSlot();
            }

            if (isStash)
                inventory.maxColumns = Math.Max(targetCapacity, inventory.slots.Count) >= 30 ? 6 : 4; // as Inventory.init does
            // Where the next slot goes, counted the way Inventory.initSlots does.
            var columns = Math.Max(1, inventory.maxColumns);
            inventory.currentColumn = inventory.slots.Count % columns;
            inventory.currentRow = inventory.slots.Count / columns;
            Grow();

            void Grow()
            {
                while (inventory.slots.Count < targetCapacity)
                    inventory.addSlot();
            }
        }

        /// <summary>
        /// Prices and stack limits are based on the installed game where it disagrees with items.json, so that a
        /// pristine native item is never valued as worn.
        /// </summary>
        private void SyncCatalogWithNativeItems()
        {
            var database = ItemsDatabase.Instance;
            if (database == null || _syncedDatabase == database)
                return;
            foreach (var entry in _catalog.Items.Items)
            {
                if (!database.hasItem(entry.TypeId))
                {
                    _diagnostics.LogError($"[Inventory] items.json lists '{entry.TypeId}', which this game version does not have.");
                    continue;
                }
                var native = database.getItem(entry.TypeId, false);
                var maxStack = native.stackable ? Math.Max(1, native.maxAmount) : 1;
                if (native.hasDurability && native.maxDurability > 0f)
                    entry.NominalDurability = native.maxDurability;
                if (entry.MaxStack != maxStack)
                {
                    _diagnostics.LogInfo($"[Inventory] '{entry.TypeId}' stacks to {maxStack} in game, not {entry.MaxStack}.");
                    entry.MaxStack = maxStack;
                }
                if (entry.HasAmmo != native.hasAmmo)
                    _diagnostics.LogWarning($"[Inventory] '{entry.TypeId}' hasAmmo is {native.hasAmmo} in game.");
            }
            _syncedDatabase = database;
        }

        private static Player RequirePlayer()
        {
            var player = Player.Instance;
            if (player == null || player.Inventory == null || player.Hotbar == null)
                throw new InvalidOperationException("The player is not loaded.");
            return player;
        }

        // ---- M3.0 stubs (implemented in M3-B) --------------------------------------------

        public void RegisterLivePouchInstanceIds(IEnumerable<string> instanceIds)
        {
        }

        public IReadOnlyList<NativeItemReference> ListCarryableItems(bool includeStash)
        {
            return new List<NativeItemReference>();
        }

        public bool TryFindEmptyCarrySlot(bool includeStash, out string containerKind, out int slotIndex)
        {
            containerKind = string.Empty;
            slotIndex = -1;
            return false;
        }

        public bool TryRemoveFullStack(NativeItemReference reference, out SerializedItem removed, out string error)
        {
            removed = null;
            error = "Not implemented yet.";
            return false;
        }

        public bool TryMaterializeItemToSlot(string containerKind, int slotIndex, SerializedItem item, out string error)
        {
            error = "Not implemented yet.";
            return false;
        }

        /// <summary>For native side effects (lights, animation) whose failure must not cost the player items.</summary>
        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics.LogWarning($"[Inventory] Problem while {what}: {ex}");
            }
        }
    }
}
