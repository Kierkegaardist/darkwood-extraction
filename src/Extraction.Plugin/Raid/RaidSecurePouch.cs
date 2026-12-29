using System;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Player = global::Player;

    /// <summary>
    /// Sole owner of the live secure pouch. Main thread only. Every transfer is instant. At home it is one campaign write. In a
    /// raid the pouch lives here, and the campaign keeps a floor of deployed items that survive a crash. An item
    /// leaves that floor on disk before it leaves the pouch, so a crash can lose it but never duplicate it.
    /// </summary>
    public sealed class RaidSecurePouch : ISecurePouchService
    {
        private const int MaxCapacity = 2;

        private enum Mode
        {
            None,
            Hideout,
            Raid
        }

        private readonly ICampaignStore _store;
        private readonly IInventoryBridge _bridge;
        private readonly ContentCatalog _catalog;
        private readonly IDiagnosticsService _diagnostics;

        private SerializedInventory _livePouch = SerializedInventory.Empty(1);
        private Mode _mode;
        private long _sessionId;

        public RaidSecurePouch(ICampaignStore store, IInventoryBridge bridge, ContentCatalog catalog, IDiagnosticsService diagnostics)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public SerializedInventory CurrentSnapshot
        {
            get { return _livePouch.Clone(); }
        }

        public int Capacity { get; private set; } = 1;
        public bool IsFrozen { get; private set; }

        // ---- lifecycle -------------------------------------------------------------------

        public void InitializeForHideout(CampaignProfile profile)
        {
            Load(Mode.Hideout, 0, profile?.SecurePouch, CapacityPlanResolver.Resolve(profile, _catalog).SecurePouchSlots);
        }

        public void InitializeForRaid(long sessionGenerationId, SerializedInventory deployedPouch, int capacity)
        {
            Load(Mode.Raid, sessionGenerationId, deployedPouch, capacity);
        }

        public void Cleanup()
        {
            Load(Mode.None, 0, null, 1);
        }

        private void Load(Mode mode, long sessionId, SerializedInventory contents, int capacity)
        {
            _mode = mode;
            _sessionId = sessionId;
            Capacity = Mathf.Clamp(capacity, 1, MaxCapacity);
            IsFrozen = false;
            SetContents(contents);
        }

        private void SetContents(SerializedInventory contents)
        {
            _livePouch = contents?.Clone() ?? SerializedInventory.Empty(Capacity);
            _livePouch.Capacity = Capacity;
            RegisterIds();
        }

        private void RegisterIds()
        {
            _bridge.RegisterLivePouchInstanceIds(InventoryOperations.EnumerateItems(_livePouch).Select(i => i.InstanceId).ToList());
        }

        public SerializedInventory FreezeForSettlement(long sessionGenerationId)
        {
            if (_mode != Mode.Raid || sessionGenerationId != _sessionId)
                _diagnostics.LogWarning($"[Pouch] Frozen for session {sessionGenerationId} while holding session {_sessionId}.");
            IsFrozen = true;
            return _livePouch.Clone();
        }

        public bool CanStore(SerializedItem item, NativeItemReference nativeMeta, out string reason)
        {
            return SecurePouchEligibilityPolicy.CanStore(item, _catalog, nativeMeta, out reason);
        }

        // ---- hideout ---------------------------------------------------------------------

        public TradeResult HideoutDeposit(NativeItemReference source)
        {
            return RunHideoutTransfer(source?.InstanceId, true, home =>
            {
                if (!TryResolve(source, true, out var fresh, out var error))
                    return Transfer.Refuse(error);
                var item = FindItem(ContainerOf(home, fresh.ContainerKind), fresh);
                if (item == null)
                    return Transfer.Refuse("That item is no longer where it was.");
                if (!CanStore(item, fresh, out error))
                    return Transfer.Refuse(error);
                if (FreePouchSlot(_livePouch) < 0)
                    return Transfer.Refuse("The secure case is full.");

                return Transfer.Do(item, "Secured " + NameOf(item) + ".", (h, p) =>
                {
                    var from = ContainerOf(h, fresh.ContainerKind);
                    var moved = FindItem(from, fresh);
                    p.Capacity = Capacity;
                    var target = FreePouchSlot(p);
                    if (moved == null || target < 0 || !CanStore(moved, fresh, out _))
                        return false;
                    InventoryOperations.SetSlot(from, fresh.SlotIndex, null);
                    PutInactive(p, target, moved);
                    return true;
                });
            });
        }

        public TradeResult HideoutWithdraw(int pouchSlotIndex)
        {
            var instanceId = ItemAt(_livePouch, pouchSlotIndex)?.InstanceId;
            return RunHideoutTransfer(instanceId, false, home =>
            {
                var item = ItemAt(_livePouch, pouchSlotIndex);
                if (item == null)
                    return Transfer.Refuse("That case slot is empty.");
                if (!_bridge.TryFindEmptyCarrySlot(true, out var kind, out var index))
                    return Transfer.Refuse("There is no free slot for it.");

                return Transfer.Do(item, "Took out " + NameOf(item) + ".", (h, p) =>
                {
                    var moved = ItemAt(p, pouchSlotIndex);
                    var to = ContainerOf(h, kind);
                    if (moved == null || moved.InstanceId != instanceId || to == null || ItemAt(to, index) != null)
                        return false;
                    InventoryOperations.SetSlot(p, pouchSlotIndex, null);
                    PutInactive(to, index, moved);
                    return true;
                });
            });
        }

        private sealed class Transfer
        {
            public string Refusal;
            public string Message;
            public SerializedItem Item;
            public Func<HomeInventorySnapshot, SerializedInventory, bool> Mutator;

            public static Transfer Refuse(string reason)
            {
                return new Transfer { Refusal = reason };
            }

            public static Transfer Do(SerializedItem item, string message, Func<HomeInventorySnapshot, SerializedInventory, bool> mutator)
            {
                return new Transfer { Item = item, Message = message, Mutator = mutator };
            }
        }

        private TradeResult RunHideoutTransfer(string instanceId, bool intoPouch, Func<HomeInventorySnapshot, Transfer> plan)
        {
            var profile = _store.Current;
            if (_mode != Mode.Hideout || !PluginServices.IsInExtractionHideout || profile == null || profile.ActiveRun != null)
                return Fail("The secure case is not available right now.");
            if (IsFrozen)
                return Fail("The secure case is locked.");

            try
            {
                if (!_bridge.ResolveCursorHeldItem())
                    return Fail("Put down the item you are holding first.");
                if (!_bridge.IsInventoryStateStable(out var unstable))
                    return Fail("The inventory is busy: " + unstable + ".");

                // Capturing first settles instance ids, which the plan then looks items up by.
                var home = _bridge.CaptureHomeInventory();
                var transfer = plan(home);
                if (transfer.Refusal != null)
                    return Fail(transfer.Refusal);

                _store.TransferHomeAndSecurePouch(home, transfer.Mutator, profile.CampaignRevision);
                var committed = _store.Current;
                var inPouch = InventoryOperations.EnumerateItems(committed.SecurePouch).Any(i => i.InstanceId == instanceId);
                if (inPouch != intoPouch)
                    return Fail("The transfer was refused. Nothing was moved.");

                SetContents(committed.SecurePouch);
                _diagnostics.LogInfo($"[Pouch] Hideout {(intoPouch ? "deposit" : "withdrawal")} of '{transfer.Item.TypeId}'.");
                return TradeResult.Ok(0, committed.Credits, committed.CampaignRevision, transfer.Message);
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Pouch] Hideout transfer failed: " + ex);
                return Fail("The transfer could not be saved: " + ex.Message);
            }
        }

        private TradeResult Fail(string message)
        {
            var profile = _store.Current;
            return TradeResult.Fail(message, profile?.Credits ?? 0, profile?.CampaignRevision ?? 0);
        }

        // ---- raid ------------------------------------------------------------------------

        public bool TryRaidDeposit(long sessionGenerationId, NativeItemReference source, out string error)
        {
            return RunRaidTransfer(sessionGenerationId, "deposit", out error, () => CommitDeposit(source, out var refusal) ? null : refusal);
        }

        public bool TryRaidDepositHeld(long sessionGenerationId, out string error)
        {
            if (!IsRaidUsable(sessionGenerationId, true, out error))
                return false;
            try
            {
                var item = _bridge.PeekHeldItem(out var native);
                if (item == null)
                    error = "There is no item to put away.";
                else if (CanStore(item, native, out error) && FreePouchSlot(_livePouch) < 0)
                    error = "The secure case is full.";
                if (error.Length > 0)
                    return false;
                // The cursor first: a failure loses nothing the player still sees there.
                _bridge.ClearHeldItem();
                PutInactive(_livePouch, FreePouchSlot(_livePouch), item);
                RegisterIds();
                _diagnostics.LogInfo($"[Pouch] Secured {item.Amount}x '{item.TypeId}' from the cursor.");
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Pouch] The deposit from the cursor failed: " + ex);
                error = "The item could not be moved.";
                return false;
            }
        }

        public bool TryRaidWithdraw(long sessionGenerationId, int pouchSlotIndex, out string error)
        {
            return RunRaidTransfer(sessionGenerationId, "withdrawal", out error, () => CommitWithdraw(pouchSlotIndex, out var refusal) ? null : refusal);
        }

        private bool RunRaidTransfer(long sessionGenerationId, string what, out string error, Func<string> commit)
        {
            try
            {
                if (IsRaidUsable(sessionGenerationId, false, out error))
                    error = commit() ?? string.Empty;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError($"[Pouch] The {what} failed: {ex}");
                error = "The item could not be moved.";
            }
            return error.Length == 0;
        }

        private bool IsRaidUsable(long sessionGenerationId, bool isItemHeld, out string error)
        {
            var player = Player.Instance;
            if (!IsLiveRaid(sessionGenerationId))
                error = "The secure case is not available right now.";
            else if (IsFrozen)
                error = "The secure case is locked.";
            else if (player == null || !player.alive || player.dying)
                error = "You cannot do that now.";
            else if (!isItemHeld && !_bridge.IsInventoryStateStable(out var unstable))
                error = "The inventory is busy: " + unstable + ".";
            else
                error = string.Empty;
            return error.Length == 0;
        }

        private bool IsLiveRaid(long sessionGenerationId)
        {
            return _mode == Mode.Raid
                && sessionGenerationId == _sessionId
                && PluginServices.IsInExtractionRun
                && PluginServices.Coordinator != null
                && PluginServices.Coordinator.IsSessionCurrent(sessionGenerationId)
                && _store.Current?.ActiveRun?.Status == RunLedgerStatus.Active;
        }

        // ---- raid commits ----------------------------------------------------------------

        private bool CommitDeposit(NativeItemReference source, out string error)
        {
            if (!CheckDeposit(source, out var fresh, out _, out error))
                return false;
            var target = FreePouchSlot(_livePouch);
            if (!_bridge.TryRemoveFullStack(fresh, out var removed, out error))
                return false;
            PutInactive(_livePouch, target, removed);
            RegisterIds();
            _diagnostics.LogInfo($"[Pouch] Secured {removed.Amount}x '{removed.TypeId}'.");
            return true;
        }

        private bool CommitWithdraw(int slotIndex, out string error)
        {
            var item = ItemAt(_livePouch, slotIndex);
            if (item == null)
            {
                error = "That case slot is empty.";
                return false;
            }
            if (!_bridge.TryFindEmptyCarrySlot(false, out var kind, out var target))
            {
                error = "You have no free slot for it.";
                return false;
            }
            if (!TryBurnFloor(_store.Current.ActiveRun.RunId, item, out error))
                return false;

            InventoryOperations.SetSlot(_livePouch, slotIndex, null);
            var placed = false;
            try
            {
                placed = _bridge.TryMaterializeItemToSlot(kind, target, item, out error);
            }
            finally
            {
                // The floor stays burned: the item is only safe again once this raid has been settled.
                if (!placed)
                    InventoryOperations.SetSlot(_livePouch, slotIndex, item);
                RegisterIds();
            }
            if (!placed)
            {
                _diagnostics.LogError($"[Pouch] '{item.TypeId}' could not be placed and went back into the pouch: {error}");
                return false;
            }
            _diagnostics.LogInfo($"[Pouch] Took out {item.Amount}x '{item.TypeId}'.");
            return true;
        }

        /// <summary>Strikes the item from the crash floor. True only once both files on disk agree.</summary>
        private bool TryBurnFloor(string runId, SerializedItem item, out string error)
        {
            CheckpointBurnResult burn = null;
            try
            {
                burn = _store.BurnSecurePouchFloor(runId, item.InstanceId, _store.Current.CampaignRevision);
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[Pouch] Checkpoint write threw: " + ex);
            }
            if (burn != null && burn.Success && burn.MirrorSynced)
            {
                error = string.Empty;
                return true;
            }
            _diagnostics.LogError($"[Pouch] Checkpoint for '{item.TypeId}' not confirmed: {burn?.Message}");
            error = "The raid checkpoint could not be saved. The item stays in the case.";
            return false;
        }

        // ---- pouched keys ----------------------------------------------------------------

        public bool TryFindKeyInPouch(string keyTypeId, out int slotIndex, out SerializedItem keyItem)
        {
            var slot = string.IsNullOrEmpty(keyTypeId)
                ? null
                : _livePouch.Slots.FirstOrDefault(s => s != null && !InventoryOperations.IsEmpty(s.Item) && s.Item.TypeId == keyTypeId);
            slotIndex = slot?.Index ?? -1;
            keyItem = slot?.Item.Clone();
            return slot != null;
        }

        public bool TryConsumePouchedKey(long sessionGenerationId, string runId, string keyTypeId, out string error)
        {
            if (!IsLiveRaid(sessionGenerationId) || _store.Current.ActiveRun.RunId != runId)
            {
                error = "The secure case is not available right now.";
                return false;
            }
            if (IsFrozen)
            {
                error = "The secure case is locked.";
                return false;
            }
            if (!TryFindKeyInPouch(keyTypeId, out var slotIndex, out var key))
            {
                error = "The key is not in the secure case.";
                return false;
            }
            if (!TryBurnFloor(runId, key, out error))
                return false;

            // One lock takes one key.
            key.Amount--;
            InventoryOperations.SetSlot(_livePouch, slotIndex, key.Amount > 0 ? key : null);
            RegisterIds();
            _diagnostics.LogInfo($"[Pouch] Used '{keyTypeId}' from the pouch.");
            return true;
        }

        // ---- helpers ---------------------------------------------------------------------

        private bool CheckDeposit(NativeItemReference source, out NativeItemReference fresh, out SerializedItem item, out string error)
        {
            item = null;
            if (!TryResolve(source, false, out fresh, out error))
                return false;
            // The reference knows nothing about origin, so eligibility is judged on the item itself.
            var loadout = _bridge.CaptureRaidLoadout();
            item = FindItem(fresh.ContainerKind == "hotbar" ? loadout.Hotbar : loadout.PlayerInventory, fresh);
            if (item == null)
            {
                error = "That item is no longer where it was.";
                return false;
            }
            if (!CanStore(item, fresh, out error))
                return false;
            if (FreePouchSlot(_livePouch) < 0)
            {
                error = "The secure case is full.";
                return false;
            }
            return true;
        }

        /// <summary>Replaces a reference the UI has held on to with what is in that slot now, if it is still the same stack.</summary>
        private bool TryResolve(NativeItemReference source, bool includeStash, out NativeItemReference fresh, out string error)
        {
            fresh = source == null
                ? null
                : _bridge.ListCarryableItems(includeStash).FirstOrDefault(r => r.ContainerKind == source.ContainerKind
                    && r.SlotIndex == source.SlotIndex
                    && r.InstanceId == source.InstanceId
                    && r.TypeId == source.TypeId
                    && r.Amount == source.Amount);
            error = fresh != null ? string.Empty : "That item is no longer where it was.";
            return fresh != null;
        }

        private static SerializedInventory ContainerOf(HomeInventorySnapshot home, string kind)
        {
            switch (kind)
            {
                case "backpack": return home.PlayerInventory;
                case "hotbar": return home.Hotbar;
                case "stash": return home.Stash;
                default:
                    return InventoryOperations.TryParseFurnitureContainerId(kind, out var id)
                        ? home.FurnitureContainers?.FirstOrDefault(c => c != null
                            && string.Equals(c.ContainerId, id, StringComparison.OrdinalIgnoreCase))?.Inventory
                        : null;
            }
        }

        private static SerializedItem ItemAt(SerializedInventory inventory, int index)
        {
            return inventory?.Slots?.FirstOrDefault(s => s != null && s.Index == index && !InventoryOperations.IsEmpty(s.Item))?.Item;
        }

        private static SerializedItem FindItem(SerializedInventory inventory, NativeItemReference reference)
        {
            var item = ItemAt(inventory, reference.SlotIndex);
            return item != null && item.InstanceId == reference.InstanceId && item.TypeId == reference.TypeId && item.Amount == reference.Amount
                ? item
                : null;
        }

        /// <summary>Whole stacks only: a merge would leave one id standing for two items.</summary>
        private int FreePouchSlot(SerializedInventory pouch)
        {
            for (var i = 0; i < Capacity; i++)
            {
                if (ItemAt(pouch, i) == null)
                    return i;
            }
            return -1;
        }

        private static void PutInactive(SerializedInventory inventory, int index, SerializedItem item)
        {
            var copy = item.Clone();
            copy.ShouldBeActive = false;
            InventoryOperations.SetSlot(inventory, index, copy);
        }

        private string NameOf(SerializedItem item)
        {
            var name = _catalog.FindItem(item.TypeId)?.DisplayName;
            return string.IsNullOrEmpty(name) ? item.TypeId : name;
        }
    }
}
