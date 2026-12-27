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
    /// Sole owner of the live secure pouch. Main thread only. At home every transfer is one campaign write. In a
    /// raid the pouch lives here, and the campaign keeps a floor of deployed items that survive a crash. An item
    /// leaves that floor on disk before it leaves the pouch, so a crash can lose it but never duplicate it.
    /// </summary>
    public sealed class RaidSecurePouch : ISecurePouchService
    {
        private const int MaxCapacity = 2;
        private const float DepositSeconds = 2f;
        private const float WithdrawSeconds = 1f;
        private const float DamageCooldownSeconds = 3f;
        private const float MaxChannelDrift = 8f;
        private const float HealthEpsilon = 0.001f;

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

        private NativeItemReference _depositSource;
        private int _withdrawSlotIndex = -1;
        private string _withdrawInstanceId = string.Empty;
        private float _channelDuration;
        private float _channelElapsed;
        private Vector3 _channelStart;

        // The time is up, but damage and cancel input later in the same frame still win. See ResolvePendingCompletion.
        private bool _pendingCompletion;

        // The highest health seen since the last hit, so that slow damage adds up instead of slipping under the epsilon.
        private float _lastHealth;
        private float _lastDamageTime = float.NegativeInfinity;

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
        public PouchTransferKind ActiveChannelKind { get; private set; }
        public string ActiveChannelLabel { get; private set; } = string.Empty;

        public bool IsChannelActive
        {
            get { return ActiveChannelKind != PouchTransferKind.None; }
        }

        public float ChannelProgress01
        {
            get { return IsChannelActive ? Mathf.Clamp01(_channelElapsed / _channelDuration) : 0f; }
        }

        public float ChannelRemainingSeconds
        {
            get { return IsChannelActive ? Mathf.Max(0f, _channelDuration - _channelElapsed) : 0f; }
        }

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
            ClearChannel();
            _mode = mode;
            _sessionId = sessionId;
            Capacity = Mathf.Clamp(capacity, 1, MaxCapacity);
            IsFrozen = false;
            _lastDamageTime = float.NegativeInfinity;
            _lastHealth = Player.Instance != null ? Player.Instance.Health : 0f;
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
            CancelChannel("the raid is over");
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
                    return Transfer.Refuse("The secure pouch is full.");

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
                    return Transfer.Refuse("That pouch slot is empty.");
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
                return Fail("The secure pouch is not available right now.");
            if (IsFrozen)
                return Fail("The secure pouch is locked.");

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

        // ---- raid channels ---------------------------------------------------------------

        public bool TryBeginRaidDeposit(long sessionGenerationId, NativeItemReference source, out string error)
        {
            if (!CanBeginChannel(sessionGenerationId, out error) || !CheckDeposit(source, out var fresh, out var item, out error))
                return false;
            _depositSource = fresh;
            var channelMult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.PouchChannelMultiplier ?? 1f;
            StartChannel(PouchTransferKind.Deposit, Mathf.Max(0.35f, DepositSeconds * channelMult), "SECURING " + NameOf(item).ToUpperInvariant());
            return true;
        }

        public bool TryBeginRaidWithdraw(long sessionGenerationId, int pouchSlotIndex, out string error)
        {
            if (!CanBeginChannel(sessionGenerationId, out error))
                return false;
            var item = ItemAt(_livePouch, pouchSlotIndex);
            if (item == null)
            {
                error = "That pouch slot is empty.";
                return false;
            }
            if (!_bridge.TryFindEmptyCarrySlot(false, out _, out _))
            {
                error = "You have no free slot for it.";
                return false;
            }
            _withdrawSlotIndex = pouchSlotIndex;
            _withdrawInstanceId = item.InstanceId;
            var channelMult = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.PouchChannelMultiplier ?? 1f;
            StartChannel(PouchTransferKind.Withdraw, Mathf.Max(0.35f, WithdrawSeconds * channelMult), "TAKING OUT " + NameOf(item).ToUpperInvariant());
            return true;
        }

        private bool CanBeginChannel(long sessionGenerationId, out string error)
        {
            if (IsChannelActive)
                error = "Already moving an item.";
            else if (!IsRaidUsable(sessionGenerationId, out error))
                return false;
            else if (PluginServices.Vaults != null && PluginServices.Vaults.IsUnlockChannelActive)
                error = "You are busy with the vault.";
            else if (Time.time - _lastDamageTime < DamageCooldownSeconds)
                error = "You were just hit.";
            else if (!IsModalOpen())
                error = "Open the secure pouch first.";
            return string.IsNullOrEmpty(error);
        }

        /// <summary>Everything that has to hold at the start of a channel and again when it completes.</summary>
        private bool IsRaidUsable(long sessionGenerationId, out string error)
        {
            var player = Player.Instance;
            if (!IsLiveRaid(sessionGenerationId))
                error = "The secure pouch is not available right now.";
            else if (IsFrozen)
                error = "The secure pouch is locked.";
            else if (player == null || !player.alive || player.dying)
                error = "You cannot do that now.";
            else if (IsExtracting())
                error = "You are extracting.";
            else if ((player.Inventory != null && player.Inventory.open) || player.openedItemInventory != null)
                error = "Close your inventory first.";
            else if (!_bridge.IsInventoryStateStable(out var unstable))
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

        private static bool IsExtracting()
        {
            return PluginServices.Extracts != null && PluginServices.Extracts.Phase != ExtractionPhase.Idle;
        }

        /// <summary>False as well while an exclusive modal, such as the pause menu, covers the pouch.</summary>
        private static bool IsModalOpen()
        {
            var gate = PluginServices.InputGate;
            return gate != null && gate.IsModalActive && gate.IsCombatVulnerableActive;
        }

        private void StartChannel(PouchTransferKind kind, float seconds, string label)
        {
            ActiveChannelKind = kind;
            ActiveChannelLabel = label;
            _channelDuration = seconds;
            _channelElapsed = 0f;
            _channelStart = Player.Instance.transform.position;
            _lastHealth = Player.Instance.Health;
        }

        public void CancelChannel(string reason)
        {
            if (!IsChannelActive)
                return;
            _diagnostics.LogInfo($"[Pouch] {ActiveChannelKind} cancelled: {reason}");
            ClearChannel();
        }

        private void ClearChannel()
        {
            ActiveChannelKind = PouchTransferKind.None;
            ActiveChannelLabel = string.Empty;
            _channelElapsed = 0f;
            _channelDuration = 0f;
            _pendingCompletion = false;
            _depositSource = null;
            _withdrawSlotIndex = -1;
            _withdrawInstanceId = string.Empty;
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (_mode != Mode.Raid || IsFrozen)
                return;
            if (!IsLiveRaid(sessionGenerationId))
            {
                CancelChannel("the session ended");
                return;
            }

            var player = Player.Instance;
            if (player == null || !player.alive || player.dying)
            {
                CancelChannel("the player is down");
                ClosePouchModal();
                return;
            }
            // Covers damage that does not go through getHit, such as bleeding.
            if (IsHurt(player))
                OnPlayerDamaged(sessionGenerationId);
            else if (player.Health > _lastHealth)
                _lastHealth = player.Health;

            if (IsCancelPressed() && (IsChannelActive || IsPouchModalOpen()))
            {
                CancelChannel("cancelled by the player");
                ClosePouchModal();
            }

            // Asked only while this is the pouch's to answer, so that a vault channel can see it otherwise.
            if ((IsChannelActive || IsPouchModalOpen()) && InputGate.Current != null && InputGate.Current.ConsumeMovementCancelIntent())
            {
                CancelChannel("the player moved");
                ClosePouchModal();
            }

            if (!IsChannelActive)
                return;
            if (HasDrifted(player))
                CancelChannel("the player moved");
            else if (IsExtracting())
                CancelChannel("extraction started");
            else if (!IsModalOpen())
                CancelChannel("the pouch was closed");
            if (!IsChannelActive)
                return;

            _channelElapsed += deltaTime;
            if (_channelElapsed >= _channelDuration)
                _pendingCompletion = true;
        }

        /// <summary>
        /// Runs in LateUpdate, once this frame's combat has landed: a hit or a cancel on the last frame of a channel
        /// beats its completion.
        /// </summary>
        public void ResolvePendingCompletion(long sessionGenerationId)
        {
            if (!_pendingCompletion)
                return;

            var player = Player.Instance;
            if (!IsLiveRaid(sessionGenerationId) || IsFrozen)
            {
                CancelChannel("the session ended");
                return;
            }
            if (player == null || !player.alive || player.dying)
            {
                CancelChannel("the player is down");
                ClosePouchModal();
                return;
            }
            if (IsHurt(player))
            {
                OnPlayerDamaged(sessionGenerationId);
                return;
            }
            if (IsExtracting())
            {
                CancelChannel("extraction started");
                return;
            }
            if (!IsModalOpen())
            {
                CancelChannel("the pouch was closed");
                return;
            }
            var moved = InputGate.Current != null && InputGate.Current.ConsumeMovementCancelIntent();
            if (moved || HasDrifted(player) || IsCancelPressed())
            {
                CancelChannel("cancelled by the player");
                ClosePouchModal();
                return;
            }
            CompleteChannel(sessionGenerationId);
        }

        private bool IsHurt(Player player)
        {
            return player.Health < _lastHealth - HealthEpsilon;
        }

        private bool HasDrifted(Player player)
        {
            var drift = player.transform.position - _channelStart;
            drift.y = 0f;
            return drift.magnitude > MaxChannelDrift;
        }

        private static bool IsCancelPressed()
        {
            return Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.V) || UiInput.PadDown("B");
        }

        public void OnPlayerDamaged(long sessionGenerationId)
        {
            if (_mode != Mode.Raid || sessionGenerationId != _sessionId)
                return;
            _lastDamageTime = Time.time;
            if (Player.Instance != null)
                _lastHealth = Player.Instance.Health; // or Tick would report the same hit again
            CancelChannel("the player was hit");
            ClosePouchModal();
            InputGate.Current?.ReleaseMovementForDamageInterrupt();
        }

        private static bool IsPouchModalOpen()
        {
            return IsModalOpen() && PluginServices.InputGate.CurrentOwner.IndexOf("pouch", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ClosePouchModal()
        {
            PluginServices.Presentation?.HideSecurePouch();
        }

        // ---- raid commits ----------------------------------------------------------------

        /// <summary>Runs from start to end within one call; nothing may be put off to a later frame.</summary>
        private void CompleteChannel(long sessionGenerationId)
        {
            var kind = ActiveChannelKind;
            var source = _depositSource;
            var slotIndex = _withdrawSlotIndex;
            var instanceId = _withdrawInstanceId;
            ClearChannel();

            string error;
            try
            {
                if (IsRaidUsable(sessionGenerationId, out error)
                    && (kind == PouchTransferKind.Deposit ? CommitDeposit(source, out error) : CommitWithdraw(slotIndex, instanceId, out error)))
                    return;
            }
            catch (Exception ex)
            {
                _diagnostics.LogError($"[Pouch] {kind} failed: {ex}");
                error = "The item could not be moved.";
            }
            _diagnostics.LogWarning($"[Pouch] {kind} not completed: {error}");
            PluginServices.Coordinator?.NotifyContractToast(error);
        }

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

        private bool CommitWithdraw(int slotIndex, string instanceId, out string error)
        {
            var item = ItemAt(_livePouch, slotIndex);
            if (item == null || item.InstanceId != instanceId)
            {
                error = "That item is no longer in the pouch.";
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
            error = "The raid checkpoint could not be saved. The item stays in the pouch.";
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
                error = "The secure pouch is not available right now.";
                return false;
            }
            if (IsFrozen)
            {
                error = "The secure pouch is locked.";
                return false;
            }
            if (!TryFindKeyInPouch(keyTypeId, out var slotIndex, out var key))
            {
                error = "The key is not in the secure pouch.";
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
                error = "The secure pouch is full.";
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
