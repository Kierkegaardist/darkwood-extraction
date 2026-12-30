using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Hideout;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    using Inventory = global::Inventory; // otherwise the name means this namespace

    /// <summary>A piece of hideout furniture whose slots belong to the campaign.</summary>
    internal sealed class FurnitureStorage
    {
        public string ContainerId;
        public string Label;
        public Inventory Inventory;
        public int NativeSlots;
        /// <summary>True once the campaign has been shown in it. Until then it looks empty and must not be captured.</summary>
        public bool Applied;
    }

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
        private readonly List<FurnitureStorage> _furniture = new List<FurnitureStorage>();
        private Player _appliedHomePlayer;
        private Player _appliedRaidPlayer;
        private Player _failedHomePlayer; // set while the campaign could not be shown to this player
        private ItemsDatabase _syncedDatabase;
        private HashSet<string> _livePouchIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<InventoryCompletionKind, int> _scopes = new Dictionary<InventoryCompletionKind, int>();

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
            else if (HasUnrelatedWork(player))
                reason = "crafting, repair, building or trap work in progress";
            else if (PluginServices.IsInExtractionHideout && !IsHomeLive)
                reason = "the campaign inventory has not been applied yet";
            else
                reason = string.Empty;
            return reason.Length == 0;
        }

        /// <summary>
        /// The game clears its work flags only after the finished action has run. An action that
        /// opened a completion scope may therefore see its own flag, but never another one next to it.
        /// </summary>
        private bool HasUnrelatedWork(Player player)
        {
            var active = 0;
            var unscoped = false;
            Count(InventoryCompletionKind.Crafting, player.crafting);
            Count(InventoryCompletionKind.Repairing, player.repairingItem);
            Count(InventoryCompletionKind.Upgrading, player.upgradingItem);
            // Doors and windows are hammered without "constructing" ever being set.
            Count(InventoryCompletionKind.Constructing, player.constructing || player.wantToHammer || player.hammering);
            Count(InventoryCompletionKind.PlacingTrap, player.placingItem);
            Count(InventoryCompletionKind.DisarmingTrap, player.disarmingTrap);
            return unscoped || active > 1;

            void Count(InventoryCompletionKind kind, bool busy)
            {
                if (!busy)
                    return;
                active++;
                unscoped |= !_scopes.TryGetValue(kind, out var open) || open <= 0;
            }
        }

        /// <summary>Marks the running code as the completion of this kind of work, until the scope is disposed.</summary>
        public IDisposable BeginCompletionScope(InventoryCompletionKind kind)
        {
            return new CompletionScope(this, kind);
        }

        private void CountScope(InventoryCompletionKind kind, int change)
        {
            if (kind == InventoryCompletionKind.None)
                return;
            _scopes.TryGetValue(kind, out var open);
            _scopes[kind] = open + change;
        }

        private sealed class CompletionScope : IDisposable
        {
            private readonly InventoryCompletionKind _kind;
            private DarkwoodInventoryBridge _owner;

            public CompletionScope(DarkwoodInventoryBridge owner, InventoryCompletionKind kind)
            {
                _owner = owner;
                _kind = kind;
                owner.CountScope(kind, 1);
            }

            public void Dispose()
            {
                _owner?.CountScope(_kind, -1);
                _owner = null;
            }
        }

        /// <summary>Redraws every open inventory, recipe list and item popup after items or prices changed.</summary>
        public void RefreshCraftingAndRepairUi()
        {
            var player = Player.Instance;
            if (player == null || player.Inventory == null || player.Hotbar == null)
                return;

            foreach (var inventory in new[] { player.Inventory, player.Hotbar, _stash }.Concat(LiveFurniture().Select(f => f.Inventory)))
            {
                if (inventory == null || !inventory.open)
                    continue;
                Guard("refreshing an inventory window", inventory.refresh);
                Guard("refreshing repair costs", inventory.refreshRequirements);
            }
            Guard("refreshing recipes", player.refreshRecipes); // also covers an open workbench
            Guard("refreshing the item popup", () =>
            {
                var controller = InventoryController.Instance;
                if (controller == null || controller.itemPopup == null || !controller.itemPopup.gameObject.activeInHierarchy)
                    return;
                // It may still describe an item that is gone, so it is only reopened for the slot in focus.
                controller.itemPopup.hide();
                var focused = Globals.Instance != null && Globals.Instance.controllerMode
                    ? player.currentlySelectedInvSlot
                    : controller.UIslot != null ? controller.UIslot.slot : null;
                if (focused != null && focused.inventory != null && focused.inventory.open && !InvItemClass.isNull(focused.invItem))
                    controller.itemPopup.show(focused, focused.inventory.invType);
            });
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

        /// <summary>A copy of the item on the cursor, or null without one. A gamepad's preview of an item that is still in its slot is none.</summary>
        public SerializedItem PeekHeldItem(out NativeItemReference reference)
        {
            reference = null;
            var held = Controller.Instance != null ? Controller.Instance.pickedUpItem : null;
            if (InvItemClass.isNull(held) || Player.Instance == null || FindPreviewOriginal(held) != null)
                return null;
            reference = Describe(Player.Instance, string.Empty, -1, held);
            return SerializeLiveItem(held);
        }

        public void ClearHeldItem()
        {
            ClearCursor(null);
        }

        /// <summary>Puts a picture of a saved item into a slot that belongs to no inventory of the game.</summary>
        internal void ShowItem(InvSlot slot, SerializedItem item)
        {
            var shown = item.Clone();
            shown.ShouldBeActive = false;
            CreateItem(slot, shown);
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
                .Concat(LiveFurniture().Select(f => f.Inventory))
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
            // Storage only counts while it shows the campaign and no siege has sealed it. Anything put in earlier would be overwritten or lost.
            var allowStorage = IsHomeLive && PluginServices.CampaignStore?.Current?.ActiveSiege == null;
            var candidates = new[] { player.Inventory, player.Hotbar, allowStorage ? _stash : null }
                .Concat(allowStorage ? LiveFurniture().Select(f => f.Inventory) : Enumerable.Empty<Inventory>())
                .Where(i => i != null).ToList();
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

        /// <summary>The storage of the workbench, without the bench. The game does not mind how far away it is.</summary>
        public bool OpenHideoutStash()
        {
            if (HideoutRules.IsSiegeLocked() || !BindHideoutStashInventory())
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
            if (_failedHomePlayer == null || _failedHomePlayer != Player.Instance || IsHomeLive || profile == null || profile.ActiveRun != null
                || profile.ActiveSiege != null)
                return;
            Guard("refreshing the hideout inventory", () => ApplyHomeInventory(profile.HomeInventory));
            // The upgrade bonuses were held back together with the inventory.
            if (IsHomeLive)
                Guard("applying hideout bonuses", () => PluginServices.Hideout?.ApplyHideoutStatsProjection());
        }

        // ---- furniture -------------------------------------------------------------------

        /// <summary>Call it before the campaign is applied, which is what makes the containers usable.</summary>
        internal void BindFurniture(IEnumerable<FurnitureStorage> storages)
        {
            _furniture.Clear();
            _furniture.AddRange(storages);
        }

        /// <summary>One more container. It stays out of every capture until the campaign is applied again.</summary>
        internal void AddFurniture(FurnitureStorage storage)
        {
            RemoveFurniture(storage.ContainerId);
            _furniture.Add(storage);
        }

        internal void RemoveFurniture(string containerId)
        {
            _furniture.RemoveAll(f => string.Equals(f.ContainerId, containerId, StringComparison.OrdinalIgnoreCase));
        }

        internal void UnbindFurniture()
        {
            _furniture.Clear();
        }

        internal bool IsLiveFurniture(Inventory inventory)
        {
            return inventory != null && LiveFurniture().Any(f => f.Inventory == inventory);
        }

        /// <summary>Furniture that shows the campaign right now.</summary>
        private IEnumerable<FurnitureStorage> LiveFurniture()
        {
            return IsHomeLive ? _furniture.Where(f => f.Applied && f.Inventory != null) : Enumerable.Empty<FurnitureStorage>();
        }

        /// <summary>Furniture that counts as material storage: only at the open hideout bench, as natively for the stash.</summary>
        internal IEnumerable<Inventory> CraftingFurniture()
        {
            var player = Player.Instance;
            if (!PluginServices.IsInExtractionHideout || !IsHomeLive || HideoutRules.IsSiegeLocked()
                || player.openedItemInventory2 == null || player.openedItemInventory == null || !player.openedItemInventory.isWorkbench)
                return Enumerable.Empty<Inventory>();
            return LiveFurniture().Select(f => f.Inventory);
        }

        private static IEnumerable<HideoutContainerSnapshot> SavedFurniture()
        {
            return (PluginServices.CampaignStore?.Current?.HomeInventory?.FurnitureContainers ?? new List<HideoutContainerSnapshot>()).Where(c => c != null);
        }

        /// <summary>Saved containers without a live copy. Every capture has to carry them along.</summary>
        private List<HideoutContainerSnapshot> UnshownFurniture()
        {
            var live = new HashSet<string>(LiveFurniture().Select(f => f.ContainerId), StringComparer.OrdinalIgnoreCase);
            return SavedFurniture().Where(c => !live.Contains(c.ContainerId ?? string.Empty)).ToList();
        }

        /// <summary>The name shown for a container kind. Never the kind of a piece of furniture, which holds its raw id.</summary>
        public string GetContainerDisplayLabel(string containerKind)
        {
            if (string.IsNullOrEmpty(containerKind))
                return string.Empty;
            if (!containerKind.StartsWith(InventoryOperations.FurnitureKindPrefix, StringComparison.OrdinalIgnoreCase))
                return containerKind.ToUpperInvariant();
            InventoryOperations.TryParseFurnitureContainerId(containerKind, out var id);
            var label = _furniture.FirstOrDefault(f => string.Equals(f.ContainerId, id, StringComparison.OrdinalIgnoreCase))?.Label
                ?? SavedFurniture().FirstOrDefault(c => string.Equals(c.ContainerId, id, StringComparison.OrdinalIgnoreCase))?.DisplayName;
            return string.IsNullOrWhiteSpace(label) ? "FURNITURE" : label.ToUpperInvariant();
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
            var ids = ReservedHomeIds();
            return new HomeInventorySnapshot
            {
                Stash = CaptureInventory(_stash, ids),
                PlayerInventory = CaptureInventory(player.Inventory, ids),
                Hotbar = CaptureInventory(player.Hotbar, ids),
                SelectedHotbarIndex = player.Hotbar.getSelectedSlotId(),
                FurnitureContainers = HideoutFurniturePolicy.MergeContainers(SavedFurniture(), LiveFurniture().Select(f => new HideoutContainerSnapshot
                {
                    ContainerId = f.ContainerId,
                    DisplayName = f.Label,
                    Inventory = CaptureInventory(f.Inventory, ids)
                }).ToList())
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
            foreach (var storage in _furniture)
                storage.Applied = false;
            SyncCatalogWithNativeItems();
            ApplyInventory(_stash, snapshot.Stash, ResolvePlan().StashSlots, true);
            foreach (var storage in _furniture.Where(f => f.Inventory != null))
            {
                var saved = snapshot.FurnitureContainers?.FirstOrDefault(c => c != null
                    && string.Equals(c.ContainerId, storage.ContainerId, StringComparison.OrdinalIgnoreCase));
                ApplyInventory(storage.Inventory, saved?.Inventory, storage.NativeSlots, true);
                storage.Applied = true;
            }
            ApplyCarried(player, snapshot.PlayerInventory, snapshot.Hotbar, snapshot.SelectedHotbarIndex);
            _appliedStash = _stash;
            _appliedHomePlayer = player;
            _failedHomePlayer = null;
        }

        public LoadoutSnapshot CaptureRaidLoadout()
        {
            var player = RequirePlayer();
            // A siege runs on the hideout player rather than ApplyRaidLoadout. Check the ledger, not IsInSiege,
            // because IsInSiege is cleared before any victory retry.
            var siegeLoadout = _appliedHomePlayer == player
                && PluginServices.CampaignStore?.Current?.ActiveSiege != null;
            if (_appliedRaidPlayer != player && !siegeLoadout)
                throw new InvalidOperationException("The raid loadout has not been applied to this player.");
            var ids = ReservedIds();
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
            var ids = PluginServices.IsInExtractionHideout ? ReservedHomeIds() : ReservedIds();
            foreach (var inventory in new[] { _stash, player.Inventory, player.Hotbar }.Concat(LiveFurniture().Select(f => f.Inventory)))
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

        private void ApplyInventory(Inventory inventory, SerializedInventory snapshot, int? capacity, bool isStorage)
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
            ResizeInventoryToCapacity(inventory, Math.Max(occupied, capacity ?? inventory.slots.Count), isStorage);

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
            foreach (var id in WeaponPartPolicy.Renewed(PluginServices.Catalog?.WeaponParts, type, saved.UpgradeIds))
            {
                var upgrade = ItemsDatabase.Instance.getUpgrade(id);
                if (upgrade != null)
                    item.upgrades.Add(upgrade);
                else
                    _diagnostics.LogWarning($"[Inventory] Unknown upgrade '{id}' on '{type}' was dropped.");
            }
            WeaponBuilds.Refresh(item);
            // Again, for what a larger magazine holds.
            if (item.baseClass.hasAmmo)
                item.ammo = Mathf.Clamp(saved.Ammo, 0, item.baseClass.clipSize);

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
        private static void ResizeInventoryToCapacity(Inventory inventory, int targetCapacity, bool isStorage)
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

            if (isStorage)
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

        // ---- single items (secure pouch and vault keys) -----------------------------------

        private const string BackpackKind = "backpack";
        private const string HotbarKind = "hotbar";
        private const string StashKind = "stash";

        /// <summary>Ids of the items now in the secure pouch, which no native item may share.</summary>
        public void RegisterLivePouchInstanceIds(IEnumerable<string> instanceIds)
        {
            _livePouchIds = new HashSet<string>(StringComparer.Ordinal);
            if (instanceIds != null)
                _livePouchIds.UnionWith(instanceIds.Where(id => !string.IsNullOrEmpty(id)));
        }

        private HashSet<string> ReservedIds()
        {
            return new HashSet<string>(_livePouchIds, StringComparer.Ordinal);
        }

        /// <summary>Also the ids of saved furniture items without a live copy.</summary>
        private HashSet<string> ReservedHomeIds()
        {
            var ids = ReservedIds();
            ids.UnionWith(UnshownFurniture().SelectMany(c => InventoryOperations.EnumerateItems(c.Inventory))
                .Select(i => i.InstanceId).Where(id => !string.IsNullOrEmpty(id)));
            return ids;
        }

        private static HashSet<string> NewIdSet()
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        private Inventory FindContainer(string kind)
        {
            var player = Player.Instance;
            switch (kind)
            {
                case BackpackKind: return player != null ? player.Inventory : null;
                case HotbarKind: return player != null ? player.Hotbar : null;
                case StashKind: return IsHomeLive ? _stash : null;
                default:
                    return InventoryOperations.TryParseFurnitureContainerId(kind, out var id)
                        ? LiveFurniture().FirstOrDefault(f => string.Equals(f.ContainerId, id, StringComparison.OrdinalIgnoreCase))?.Inventory
                        : null;
            }
        }

        private InvSlot FindSlot(string kind, int index)
        {
            var inventory = FindContainer(kind);
            return inventory != null && index >= 0 && index < inventory.slots.Count ? inventory.slots[index] : null;
        }

        /// <summary>With the stash comes all other storage of the hideout.</summary>
        private List<string> CarryKinds(bool includeStash)
        {
            var kinds = new List<string> { BackpackKind, HotbarKind };
            if (includeStash)
            {
                kinds.Add(StashKind);
                kinds.AddRange(LiveFurniture().Select(f => InventoryOperations.MakeFurnitureKind(f.ContainerId)));
            }
            return kinds;
        }

        public IReadOnlyList<NativeItemReference> ListCarryableItems(bool includeStash)
        {
            var result = new List<NativeItemReference>();
            var player = Player.Instance;
            if (player == null)
                return result;
            foreach (var kind in CarryKinds(includeStash))
            {
                var inventory = FindContainer(kind);
                for (var i = 0; inventory != null && i < inventory.slots.Count; i++)
                {
                    var item = inventory.slots[i].invItem;
                    if (InvItemClass.isNull(item))
                        continue;
                    result.Add(Describe(player, kind, i, item));
                }
            }
            return result;
        }

        private static NativeItemReference Describe(Player player, string kind, int index, InvItemClass item)
        {
            return new NativeItemReference
            {
                ContainerKind = kind,
                SlotIndex = index,
                InstanceId = ProvenanceTracker.GetOrCreate(item).InstanceId,
                TypeId = item.type,
                Amount = Math.Max(1, item.amount), // as Serialize reports it
                // Player.heldItem is the scene object of a readied throwable, whose item is currentItem.
                IsActiveOrEquipped = item.activated || player.currentItem == item,
                NativeIsFirearm = item.baseClass.isFirearm,
                NativeIsMelee = item.baseClass.isMelee,
                NativeIsRecipe = item.isRecipe,
                NativeIsWorkbenchUpgrade = item.baseClass.isWorkbenchUpgrade
            };
        }

        /// <summary>
        /// Where a live item is right now, or null if it is neither carried nor stored. Ask after
        /// capturing the inventory, which may give duplicate stacks new ids.
        /// </summary>
        internal NativeItemReference FindReference(InvItemClass item)
        {
            var player = Player.Instance;
            if (player == null || InvItemClass.isNull(item))
                return null;
            foreach (var kind in CarryKinds(true))
            {
                var inventory = FindContainer(kind);
                var index = inventory != null ? inventory.slots.FindIndex(s => ReferenceEquals(s.invItem, item)) : -1;
                if (index >= 0)
                    return Describe(player, kind, index, item);
            }
            return null;
        }

        /// <summary>A worn item of this type that the player owns, or null.</summary>
        internal InvItemClass FindOwnedDamagedItem(string typeId)
        {
            return CarryKinds(true).Select(FindContainer).Where(i => i != null)
                .SelectMany(i => i.slots)
                .Select(s => s.invItem)
                .FirstOrDefault(i => !InvItemClass.isNull(i) && i.type == typeId && !i.isRecipe
                    && i.durability < i.baseClass.maxDurability && !ProvenanceTracker.IsIssued(i));
        }

        internal static SerializedItem SerializeLiveItem(InvItemClass item)
        {
            return Serialize(item, ProvenanceTracker.GetOrCreate(item));
        }

        public bool TryFindEmptyCarrySlot(bool includeStash, out string containerKind, out int slotIndex)
        {
            foreach (var kind in CarryKinds(includeStash))
            {
                var inventory = FindContainer(kind);
                slotIndex = inventory != null ? inventory.slots.FindIndex(s => InvItemClass.isNull(s.invItem)) : -1;
                if (slotIndex < 0)
                    continue;
                containerKind = kind;
                return true;
            }
            containerKind = string.Empty;
            slotIndex = -1;
            return false;
        }

        /// <summary>A copy of what is in that slot, with its condition and rounds. Null if it is no longer there.</summary>
        internal SerializedItem Peek(NativeItemReference reference)
        {
            var item = reference == null ? null : FindSlot(reference.ContainerKind, reference.SlotIndex)?.invItem;
            return InvItemClass.isNull(item) || !ProvenanceTracker.TryGet(item, out var metadata)
                || !string.Equals(metadata.InstanceId, reference.InstanceId, StringComparison.Ordinal) ? null : Serialize(item, metadata);
        }

        /// <summary>Takes one exact stack out of the game. If this returns false, the stack is still where it was.</summary>
        public bool TryRemoveFullStack(NativeItemReference reference, out SerializedItem removed, out string error)
        {
            removed = null;
            if (reference == null)
            {
                error = "No item was selected.";
                return false;
            }
            if (!IsInventoryStateStable(out error))
                return false;

            var slot = FindSlot(reference.ContainerKind, reference.SlotIndex);
            var item = slot?.invItem;
            if (InvItemClass.isNull(item)
                || !ProvenanceTracker.TryGet(item, out var metadata)
                || !string.Equals(metadata.InstanceId, reference.InstanceId, StringComparison.Ordinal)
                || item.type != reference.TypeId
                || Math.Max(1, item.amount) != reference.Amount)
            {
                error = "That item is no longer where it was.";
                return false;
            }
            if (ProvenanceTracker.IsIssued(item))
            {
                error = "Issued recovery gear cannot be moved there.";
                return false;
            }
            var player = Player.Instance;
            var inHand = player.currentItem == item;
            if (IsInUse(player, slot, item, inHand))
            {
                error = "Put the item away first.";
                return false;
            }

            try
            {
                if (item.activated)
                    item.switchActive(false);
                removed = Serialize(item, metadata);
                removed.ShouldBeActive = false;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError($"[Inventory] Could not take '{reference.TypeId}': {ex}");
                removed = null;
                error = "The item could not be moved.";
                return false;
            }

            // While the item still exists, so that its light and hand sprite are taken down properly.
            if (inHand && !player.inBearTrap)
                Guard("lowering the item in hand", () => player.switchToItem(player.fists));
            Guard("emptying a slot", slot.removeItem);
            if (!InvItemClass.isNull(slot.invItem))
                slot.invItem.clear(); // the icon code threw before the native method got this far
            Guard("refreshing a slot", () =>
            {
                slot.inventory.RefreshingItems = true;
                slot.switchTexture();
            });
            error = string.Empty;
            return true;
        }

        private static bool IsInUse(Player player, InvSlot slot, InvItemClass item, bool inHand)
        {
            if (slot.selected && player.switchingItem)
                return true;
            return inHand && (player.heldItem != null || player.aiming || player.attacking || player.reloading || player.spillingLiquid
                || item.baseClass.isFirearm || item.baseClass.isMelee || item.baseClass.isThrowable);
        }

        /// <summary>Creates the item in one exact empty slot. If this returns false, the slot is empty.</summary>
        public bool TryMaterializeItemToSlot(string containerKind, int slotIndex, SerializedItem item, out string error)
        {
            if (item == null || string.IsNullOrEmpty(item.TypeId) || item.Amount <= 0)
            {
                error = "There is no item to place.";
                return false;
            }
            var slot = FindSlot(containerKind, slotIndex);
            if (slot == null || !InvItemClass.isNull(slot.invItem))
            {
                error = "That slot is not free.";
                return false;
            }

            var saved = item.Clone();
            saved.ShouldBeActive = false;
            try
            {
                CreateItem(slot, saved);
                var created = slot.invItem;
                if (InvItemClass.isNull(created) || created.amount != saved.Amount)
                    throw new InvalidOperationException("the game did not create the item as requested");
            }
            catch (Exception ex)
            {
                // The caller keeps the item, so a half-made one must not stay behind as a second copy.
                Guard("undoing a failed item", slot.removeItem);
                if (!InvItemClass.isNull(slot.invItem))
                    slot.invItem.clear();
                _diagnostics.LogError($"[Inventory] Could not place '{item.TypeId}' in {containerKind} slot {slotIndex}: {ex}");
                error = "The item could not be placed.";
                return false;
            }

            Guard("showing a placed item", () =>
            {
                slot.inventory.RefreshingItems = true;
                if (slot.selected && slot.inHotbar)
                {
                    slot.select(true); // as native transfers into the selected slot do
                    slot.invItem.shouldBeActive = false;
                }
                slot.switchTexture();
            });
            error = string.Empty;
            return true;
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
