using System;
using System.Collections.Generic;
using System.Text;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DarkwoodExtraction.Plugin.Presentation
{
    /// <summary>
    /// Contents of the secure case. In the hideout every move is immediate; in a raid it starts a channel that
    /// moving, damage or closing the case interrupts, and the sheet stands beside the player instead of over them.
    /// </summary>
    internal sealed class SecurePouchPanel
    {
        private const float Width = 780f;
        private const float Height = 900f;
        private const float RowHeight = 54f;
        private const float PollSeconds = 0.2f;

        private readonly RectTransform _root;
        private readonly Text _mode;
        private readonly Text _slotHeading;
        private readonly Text _carryHeading;
        private readonly RectTransform _slots;
        private readonly RectTransform _carried;
        private readonly GameObject _channel;
        private readonly Text _channelText;
        private readonly RectTransform _channelBar;
        private readonly Text _idleHint;
        private readonly Text _status;
        private readonly GameObject _close;

        private bool _raid;
        private bool _channelWasActive;
        private PouchTransferKind _channelKind;
        private string _pouchAtChannelStart = string.Empty;
        private string _shown;
        private float _nextPoll;

        internal SecurePouchPanel(Transform parent, Action onClose)
        {
            _root = SovietUiStyle.CreateDocumentCard("SecurePouch", parent, new Vector2(Width, Height), "SECURE CASE", "FORM 44\nSURVIVES THE BEARER");

            _mode = SovietUiStyle.CreateText("Mode", _root, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            _mode.verticalOverflow = VerticalWrapMode.Truncate;
            // The raid line only just fits; a wrapped second half would be cut off.
            _mode.resizeTextForBestFit = true;
            _mode.resizeTextMinSize = 11;
            _mode.resizeTextMaxSize = 16;
            SovietUiStyle.TopLeft(_mode.rectTransform, 40f, 90f, Width - 80f, 24f);
            var rule = SovietUiStyle.CreatePanel("Restriction", _root, SovietUiStyle.Blood, false);
            SovietUiStyle.TopLeft(rule.rectTransform, 40f, 120f, Width - 80f, 34f);
            SovietUiStyle.CreateFrame("Rule", rule.transform, SovietUiStyle.Alpha(SovietUiStyle.BloodBright, 0.7f));
            var ruleText = SovietUiStyle.CreateText("Text", rule.transform, "NO FIREARMS, MELEE, TORCH, OR ISSUED GEAR", 18, SovietUiStyle.Bone, TextAnchor.MiddleCenter, FontStyle.Bold);
            SovietUiStyle.FitText(ruleText, 12);
            SovietUiStyle.Stretch(ruleText.rectTransform, 8f, 0f, 8f, 0f);

            _slotHeading = SovietUiStyle.CreateHeading("SlotHeading", _root, string.Empty, 20, SovietUiStyle.Ember, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_slotHeading.rectTransform, 40f, 166f, Width - 80f, 28f);
            _slots = SovietUiStyle.CreateScrollArea("Slots", _root, 40f, 198f, Width - 80f, 2f * RowHeight + 15f, 3f);

            _carryHeading = SovietUiStyle.CreateHeading("CarryHeading", _root, string.Empty, 20, SovietUiStyle.Bone, TextAnchor.MiddleLeft);
            SovietUiStyle.TopLeft(_carryHeading.rectTransform, 40f, 334f, Width - 80f, 28f);
            _carried = SovietUiStyle.CreateScrollArea("Carried", _root, 40f, 366f, Width - 80f, 330f, 3f);

            var channel = SovietUiStyle.CreatePanel("Channel", _root, SovietUiStyle.SurfaceDeep, false);
            SovietUiStyle.TopLeft(channel.rectTransform, 40f, 708f, Width - 80f, 92f);
            _channel = channel.gameObject;
            SovietUiStyle.CreateFrame("Rule", channel.transform, SovietUiStyle.BorderMid);
            _channelText = SovietUiStyle.CreateText("Text", channel.transform, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_channelText, 11);
            SovietUiStyle.TopLeft(_channelText.rectTransform, 12f, 6f, Width - 104f, 24f);
            _channelBar = SovietUiStyle.CreateProgressBar("Bar", channel.transform, SovietUiStyle.SurfaceRow, SovietUiStyle.Ember);
            SovietUiStyle.TopLeft(_channelBar, 12f, 32f, Width - 104f, 24f);
            var warning = SovietUiStyle.CreateText("Warning", channel.transform, "MOVE OR ESC TO CANCEL — VULNERABLE TO ATTACK", 17, SovietUiStyle.BloodBright, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(warning, 12);
            SovietUiStyle.TopLeft(warning.rectTransform, 12f, 62f, Width - 104f, 24f);

            _idleHint = SovietUiStyle.CreateText("Hint", _root, string.Empty, 16, SovietUiStyle.Ash, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_idleHint, 12);
            SovietUiStyle.TopLeft(_idleHint.rectTransform, 40f, 708f, Width - 80f, 92f);

            _status = SovietUiStyle.CreateText("Status", _root, string.Empty, 17, SovietUiStyle.Bone, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(_status, 11);
            SovietUiStyle.TopLeft(_status.rectTransform, 40f, 812f, 490f, 48f);
            var close = SovietUiStyle.CreateButton("Close", _root, "[CLOSE]", 19, SovietUiStyle.SurfaceRow, SovietUiStyle.Bone, onClose);
            SovietUiStyle.TopLeft((RectTransform)close.transform, Width - 230f, 812f, 190f, 48f);
            _close = close.gameObject;
            _root.gameObject.SetActive(false);
        }

        internal bool IsVisible
        {
            get { return _root.gameObject.activeSelf; }
        }

        internal GameObject FirstSelected
        {
            get { return _close; }
        }

        internal void Show(bool inRaid)
        {
            _raid = inRaid;
            _shown = null;
            _channelWasActive = false;
            // Off-centre in a raid: the player has to see what is coming.
            SovietUiStyle.Anchor(_root, new Vector2(inRaid ? 1f : 0.5f, 0.5f), new Vector2(inRaid ? -34f : 0f, 0f), new Vector2(Width, Height));
            _mode.text = inRaid ? "FIELD USE \u2014 SURVIVES DEATH (ABANDON RETURNS ONLY UNTOUCHED DEPLOYED ITEMS)" : "HIDEOUT — TRANSFERS ARE IMMEDIATE";
            _idleHint.text = inRaid
                ? "DEPOSIT TAKES 2s, WITHDRAWAL 1s. STAND STILL.\nMOVE OR ESC TO CANCEL — VULNERABLE TO ATTACK"
                : "THE CASE IS CARRIED INTO EVERY RAID.\nSURVIVES DEATH. ON ABANDON, ONLY UNTOUCHED DEPLOYED ITEMS RETURN.";
            SetStatus(string.Empty, true);
            _root.gameObject.SetActive(true);
            Refresh();
            UpdateChannel();
        }

        /// <summary>Also interrupts a running transfer: nobody can pack a closed case.</summary>
        internal void Hide()
        {
            if (!IsVisible)
                return;
            _root.gameObject.SetActive(false);
            if (!_raid)
                return;
            try
            {
                var service = PluginServices.SecurePouch;
                if (service != null && service.IsChannelActive)
                    service.CancelChannel("The secure case was closed.");
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[SecurePouch] Cancelling the transfer failed: " + ex);
            }
        }

        internal void RefreshIfOpen()
        {
            if (IsVisible)
                Refresh();
        }

        /// <summary>Follows the running transfer, and items that move without this panel, such as ammunition being spent.</summary>
        internal void Tick()
        {
            if (!IsVisible)
                return;
            try
            {
                UpdateChannel();
                if (Time.unscaledTime >= _nextPoll)
                    Refresh();
            }
            catch (Exception ex)
            {
                _nextPoll = Time.unscaledTime + 2f; // do not flood the log every frame
                SetStatus("CASE UNAVAILABLE", false);
                PluginServices.Diagnostics?.LogError("[SecurePouch] Refresh failed: " + ex);
            }
        }

        // ---- shared readouts -------------------------------------------------------------

        /// <summary>Slots the campaign has paid for, before a raid freezes them.</summary>
        internal static int PlannedCapacity(CampaignProfile profile)
        {
            int balance = PluginServices.Catalog?.Balance != null ? PluginServices.Catalog.Balance.SecurePouchCapacity : 1;
            var plan = profile != null ? PluginServices.Upgrades?.ResolveCapacityPlan(profile) : null;
            return Mathf.Max(1, plan != null ? plan.SecurePouchSlots : balance);
        }

        internal static int UsedSlots(SerializedInventory pouch)
        {
            int used = 0;
            foreach (var item in InventoryOperations.EnumerateItems(pouch))
                used++;
            return used;
        }

        // ---- contents --------------------------------------------------------------------

        private SerializedInventory Pouch()
        {
            var snapshot = PluginServices.SecurePouch?.CurrentSnapshot;
            if (snapshot == null && !_raid)
                snapshot = PluginServices.Coordinator?.CurrentProfile?.SecurePouch;
            return snapshot ?? SerializedInventory.Empty(1);
        }

        private int Capacity(SerializedInventory pouch)
        {
            var service = PluginServices.SecurePouch;
            int capacity = _raid ? (service != null ? service.Capacity : pouch.Capacity) : PlannedCapacity(PluginServices.Coordinator?.CurrentProfile);
            // An item in a slot beyond the capacity must stay reachable.
            return Mathf.Max(1, Mathf.Max(capacity, CapacityPlanResolver.RequiredSlots(pouch)));
        }

        private void Refresh()
        {
            _nextPoll = Time.unscaledTime + PollSeconds;
            var pouch = Pouch();
            int capacity = Capacity(pouch);
            var carried = PluginServices.InventoryBridge?.ListCarryableItems(!_raid) ?? new List<NativeItemReference>();
            var service = PluginServices.SecurePouch;
            bool busy = service == null || service.IsFrozen || service.IsChannelActive;

            // Rebuilding destroys the button under the pointer, so it only happens when something changed.
            string signature = Signature(pouch, capacity, carried, busy);
            if (signature == _shown)
                return;
            _shown = signature;

            int used = UsedSlots(pouch);
            _slotHeading.text = "PROTECTED SLOTS: " + used + "/" + capacity;
            SovietUiStyle.Clear(_slots);
            for (int i = 0; i < capacity; i++)
                AddSlotRow(i, ItemAt(pouch, i), !busy);

            _carryHeading.text = _raid ? "BACKPACK & HOTBAR" : "STASH, BACKPACK & HOTBAR";
            SovietUiStyle.Clear(_carried);
            var live = LiveItems();
            int count = 0;
            foreach (var reference in carried)
            {
                if (reference == null || string.IsNullOrEmpty(reference.TypeId))
                    continue;
                AddCarriedRow(reference, live, used < capacity, !busy);
                count++;
            }
            if (count == 0)
                AddText(SovietUiStyle.CreateRow(_carried, RowHeight, Color.clear), "— NOTHING TO STORE —", 18, SovietUiStyle.Ash, 12f, 14f, 620f, 26f);
            SelectForPad();
        }

        private static string Signature(SerializedInventory pouch, int capacity, IReadOnlyList<NativeItemReference> carried, bool busy)
        {
            var text = new StringBuilder(PouchSignature(pouch)).Append('#').Append(capacity).Append(busy ? "!" : "-");
            foreach (var item in carried)
            {
                if (item != null)
                    text.Append('|').Append(item.ContainerKind).Append(item.SlotIndex).Append(':').Append(item.InstanceId).Append(':')
                        .Append(item.TypeId).Append('x').Append(item.Amount);
            }
            return text.ToString();
        }

        private static string PouchSignature(SerializedInventory pouch)
        {
            var text = new StringBuilder();
            foreach (var slot in pouch.Slots ?? new List<SerializedSlot>())
            {
                if (slot != null && !InventoryOperations.IsEmpty(slot.Item))
                    text.Append(slot.Index).Append(':').Append(slot.Item.InstanceId).Append('x').Append(slot.Item.Amount).Append(';');
            }
            return text.ToString();
        }

        private static SerializedItem ItemAt(SerializedInventory pouch, int index)
        {
            foreach (var slot in pouch.Slots ?? new List<SerializedSlot>())
            {
                if (slot != null && slot.Index == index && !InventoryOperations.IsEmpty(slot.Item))
                    return slot.Item;
            }
            return null;
        }

        /// <summary>Full records of the live items by id. A reference alone says nothing about wear or issued gear.</summary>
        private Dictionary<string, SerializedItem> LiveItems()
        {
            var result = new Dictionary<string, SerializedItem>(StringComparer.Ordinal);
            var bridge = PluginServices.InventoryBridge;
            if (bridge == null)
                return result;
            try
            {
                var items = _raid
                    ? InventoryOperations.EnumerateItems(bridge.CaptureRaidLoadout())
                    : InventoryOperations.EnumerateItems(bridge.CaptureHomeInventory());
                foreach (var item in items)
                {
                    if (!string.IsNullOrEmpty(item.InstanceId))
                        result[item.InstanceId] = item;
                }
            }
            catch (InvalidOperationException ex)
            {
                // The transfer itself checks eligibility again, so the list may still be shown.
                PluginServices.Diagnostics?.LogWarning("[SecurePouch] Item details are unavailable: " + ex.Message);
            }
            return result;
        }

        private void AddSlotRow(int index, SerializedItem item, bool enabled)
        {
            var row = SovietUiStyle.CreateRow(_slots, RowHeight, item != null ? SovietUiStyle.Alpha(SovietUiStyle.Moss, 0.5f) : SovietUiStyle.Alpha(SovietUiStyle.SurfaceRow, 0.35f));
            if (item == null)
            {
                AddText(row, "SLOT " + (index + 1) + " — EMPTY", 18, SovietUiStyle.Ash, 12f, 14f, 480f, 26f);
                return;
            }
            AddText(row, Title(item.TypeId, item.Amount), 18, SovietUiStyle.Bone, 12f, 5f, 480f, 24f);
            AddText(row, "SLOT " + (index + 1) + "  " + ItemText.Category(item.TypeId) + ItemText.Condition(item), 14, SovietUiStyle.Ash, 12f, 30f, 480f, 20f);
            AddButton(row, "[WITHDRAW]", SovietUiStyle.Blood, enabled, () => Withdraw(index));
        }

        private void AddCarriedRow(NativeItemReference reference, Dictionary<string, SerializedItem> live, bool hasRoom, bool enabled)
        {
            SerializedItem item;
            if (string.IsNullOrEmpty(reference.InstanceId) || !live.TryGetValue(reference.InstanceId, out item))
                item = new SerializedItem { InstanceId = reference.InstanceId, TypeId = reference.TypeId, Amount = reference.Amount };
            string reason = string.Empty;
            var service = PluginServices.SecurePouch;
            bool allowed = service != null
                ? service.CanStore(item, reference, out reason)
                : SecurePouchEligibilityPolicy.CanStore(item, PluginServices.Catalog, reference, out reason);

            var row = SovietUiStyle.CreateRow(_carried, RowHeight, SovietUiStyle.RowTint);
            AddText(row, Title(reference.TypeId, reference.Amount), 18, allowed ? SovietUiStyle.Bone : SovietUiStyle.Ash, 12f, 5f, 480f, 24f);
            string detail = (reference.ContainerKind ?? string.Empty).ToUpperInvariant() + "  "
                + (allowed ? ItemText.Category(reference.TypeId) + ItemText.Condition(item) : reason);
            AddText(row, detail, 14, allowed ? SovietUiStyle.Ash : SovietUiStyle.BloodBright, 12f, 30f, allowed ? 480f : 640f, 20f);
            if (allowed)
                AddButton(row, hasRoom ? "[DEPOSIT]" : "[CASE FULL]", SovietUiStyle.Moss, enabled && hasRoom, () => Deposit(reference));
        }

        private static string Title(string typeId, int amount)
        {
            return ItemText.Name(typeId).ToUpperInvariant() + (amount > 1 ? " x" + amount : string.Empty);
        }

        private static void AddText(RectTransform row, string content, int size, Color color, float x, float y, float width, float height)
        {
            var text = SovietUiStyle.CreateText("Text", row, content, size, color, TextAnchor.MiddleLeft, FontStyle.Bold);
            SovietUiStyle.FitText(text, 11);
            SovietUiStyle.TopLeft(text.rectTransform, x, y, width, height);
        }

        private static void AddButton(RectTransform row, string label, Color fill, bool enabled, Action onClick)
        {
            var button = SovietUiStyle.CreateButton("Action", row, label, 17, fill, SovietUiStyle.Bone, onClick);
            SovietUiStyle.TopLeft((RectTransform)button.transform, 510f, 7f, 154f, 40f);
            button.interactable = enabled;
        }

        /// <summary>Rebuilt rows may have held the gamepad selection.</summary>
        private void SelectForPad()
        {
            var events = UnityEngine.EventSystems.EventSystem.current;
            if (UiInput.ControllerMode && events != null)
                events.SetSelectedGameObject(_close);
        }

        // ---- transfers -------------------------------------------------------------------

        private void Deposit(NativeItemReference reference)
        {
            string name = ItemText.Name(reference.TypeId).ToUpperInvariant();
            if (_raid)
                BeginChannel((service, session) => { string error; return service.TryBeginRaidDeposit(session, reference, out error) ? null : Refusal(error); });
            else
                Transfer(c => c.RequestHideoutPouchDeposit(reference), name + " SECURED", "DEPOSIT REFUSED");
        }

        private void Withdraw(int slotIndex)
        {
            if (_raid)
                BeginChannel((service, session) => { string error; return service.TryBeginRaidWithdraw(session, slotIndex, out error) ? null : Refusal(error); });
            else
                Transfer(c => c.RequestHideoutPouchWithdraw(slotIndex), "ITEM WITHDRAWN", "WITHDRAWAL REFUSED");
        }

        private static string Refusal(string error)
        {
            return string.IsNullOrEmpty(error) ? "TRANSFER REFUSED" : error;
        }

        /// <summary>Starts a raid transfer. <paramref name="begin"/> returns the reason for a refusal, or null.</summary>
        private void BeginChannel(Func<ISecurePouchService, long, string> begin)
        {
            var service = PluginServices.SecurePouch;
            var coordinator = PluginServices.Coordinator;
            if (service == null || coordinator == null)
                return;
            try
            {
                string before = PouchSignature(Pouch());
                string error = begin(service, coordinator.SessionGenerationId);
                if (error != null)
                {
                    SetStatus(error.ToUpperInvariant(), false);
                }
                else
                {
                    _pouchAtChannelStart = before;
                    _channelWasActive = true;
                    _channelKind = service.ActiveChannelKind;
                    SetStatus(string.Empty, true);
                }
                UpdateChannel();
                Refresh();
            }
            catch (Exception ex)
            {
                ReportFailure(ex);
            }
        }

        /// <summary>The coordinator returns nothing, so success is read from the case: its contents have to change.</summary>
        private void Transfer(Action<IRaidCoordinator> request, string success, string refused)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            try
            {
                string before = PouchSignature(Pouch());
                request(coordinator);
                bool changed = PouchSignature(Pouch()) != before;
                string error = coordinator.LastError;
                bool ok = changed && string.IsNullOrEmpty(error);
                SetStatus(ok ? success : string.IsNullOrEmpty(error) ? refused : error.ToUpperInvariant(), ok);
                Refresh();
            }
            catch (Exception ex)
            {
                ReportFailure(ex);
            }
        }

        private void UpdateChannel()
        {
            var service = PluginServices.SecurePouch;
            bool active = _raid && service != null && service.IsChannelActive;
            if (_channel.activeSelf != active)
                _channel.SetActive(active);
            if (_idleHint.gameObject.activeSelf == active)
                _idleHint.gameObject.SetActive(!active);

            if (active)
            {
                if (!_channelWasActive)
                    _pouchAtChannelStart = PouchSignature(Pouch());
                _channelWasActive = true;
                _channelKind = service.ActiveChannelKind;
                string label = string.IsNullOrEmpty(service.ActiveChannelLabel)
                    ? (_channelKind == PouchTransferKind.Withdraw ? "WITHDRAWING" : "SECURING ITEM")
                    : service.ActiveChannelLabel.ToUpperInvariant();
                _channelText.text = label + "  " + Mathf.Max(0f, service.ChannelRemainingSeconds).ToString("0.0") + "s";
                SovietUiStyle.SetProgress(_channelBar, service.ChannelProgress01);
            }
            else if (_channelWasActive)
            {
                _channelWasActive = false;
                bool done = PouchSignature(Pouch()) != _pouchAtChannelStart;
                SetStatus(!done ? "TRANSFER INTERRUPTED" : _channelKind == PouchTransferKind.Withdraw ? "ITEM WITHDRAWN" : "ITEM SECURED", done);
                _nextPoll = 0f;
            }
        }

        private void ReportFailure(Exception ex)
        {
            SetStatus(("TRANSFER FAILED: " + ex.Message).ToUpperInvariant(), false);
            PluginServices.Diagnostics?.LogError("[SecurePouch] Transfer failed: " + ex);
        }

        private void SetStatus(string text, bool ok)
        {
            _status.color = ok ? SovietUiStyle.MossBright : SovietUiStyle.BloodBright;
            _status.text = text;
        }
    }
}
