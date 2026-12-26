using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Pure helpers over serialized inventories. Methods mutate only the inventory they are given.</summary>
    public static class InventoryOperations
    {
        public static bool IsEmpty(SerializedItem item)
        {
            return item == null || string.IsNullOrEmpty(item.TypeId) || item.Amount <= 0;
        }

        public static bool IsIssued(SerializedItem item)
        {
            return item != null && item.Origin == ItemOrigin.IssuedRecovery;
        }

        public static IEnumerable<SerializedItem> EnumerateItems(SerializedInventory inventory)
        {
            if (inventory?.Slots == null)
                yield break;
            foreach (var slot in inventory.Slots)
            {
                if (slot != null && !IsEmpty(slot.Item))
                    yield return slot.Item;
            }
        }

        public static IEnumerable<SerializedItem> EnumerateItems(LoadoutSnapshot loadout)
        {
            return loadout == null
                ? Enumerable.Empty<SerializedItem>()
                : EnumerateItems(loadout.Hotbar).Concat(EnumerateItems(loadout.PlayerInventory));
        }

        public static IEnumerable<SerializedItem> EnumerateItems(HomeInventorySnapshot home)
        {
            return home == null
                ? Enumerable.Empty<SerializedItem>()
                : EnumerateItems(home.Stash).Concat(EnumerateItems(home.PlayerInventory)).Concat(EnumerateItems(home.Hotbar));
        }

        /// <summary>Everything stored at home: stash, carried gear, secure pouch and overflow. A run's ledger is not included.</summary>
        public static IEnumerable<SerializedItem> EnumerateOwned(CampaignProfile profile)
        {
            return profile == null
                ? Enumerable.Empty<SerializedItem>()
                : EnumerateItems(profile.HomeInventory)
                    .Concat(EnumerateItems(profile.SecurePouch))
                    .Concat((profile.OverflowItems ?? new List<SerializedItem>()).Where(i => !IsEmpty(i)));
        }

        /// <summary>
        /// Items on their way back from the insurer. The player does not have them yet, so <see cref="EnumerateOwned"/>
        /// leaves them out, but nothing at home may take their instance ids.
        /// </summary>
        public static IEnumerable<SerializedItem> EnumerateReserved(CampaignProfile profile)
        {
            return (profile?.InsuranceDeliveries ?? new List<InsuranceDelivery>())
                .Where(d => d?.Items != null)
                .SelectMany(d => d.Items)
                .Where(i => i != null);
        }

        public static int CountItems(IEnumerable<SerializedItem> items, string typeId = null)
        {
            var total = 0;
            foreach (var item in items)
            {
                if (!IsEmpty(item) && (typeId == null || string.Equals(item.TypeId, typeId, StringComparison.Ordinal)))
                    total += item.Amount;
            }
            return total;
        }

        public static SerializedItem FindByInstanceId(HomeInventorySnapshot home, string instanceId)
        {
            return string.IsNullOrEmpty(instanceId)
                ? null
                : EnumerateItems(home).FirstOrDefault(i => string.Equals(i.InstanceId, instanceId, StringComparison.Ordinal));
        }

        public static int FindFreeSlot(SerializedInventory inventory, int preferredSlot = -1)
        {
            if (inventory == null)
                return -1;

            var used = new HashSet<int>();
            if (inventory.Slots != null)
            {
                foreach (var slot in inventory.Slots)
                {
                    if (slot != null && !IsEmpty(slot.Item))
                        used.Add(slot.Index);
                }
            }

            if (preferredSlot >= 0 && preferredSlot < inventory.Capacity && !used.Contains(preferredSlot))
                return preferredSlot;
            for (var i = 0; i < inventory.Capacity; i++)
            {
                if (!used.Contains(i))
                    return i;
            }
            return -1;
        }

        /// <summary>Stacks merge only when nothing observable is lost: same origin, same kit, no per-instance state.</summary>
        public static bool CanMerge(SerializedItem a, SerializedItem b)
        {
            if (IsEmpty(a) || IsEmpty(b))
                return false;
            return string.Equals(a.TypeId, b.TypeId, StringComparison.Ordinal)
                && a.Origin == b.Origin
                && string.Equals(a.IssuedKitId ?? string.Empty, b.IssuedKitId ?? string.Empty, StringComparison.Ordinal)
                && a.Durability.Equals(b.Durability)
                && IsPlain(a)
                && IsPlain(b);
        }

        private static bool IsPlain(SerializedItem item)
        {
            return !item.IsRecipe
                && item.Ammo == 0
                && (item.Modifiers == null || item.Modifiers.Count == 0)
                && (item.UpgradeIds == null || item.UpgradeIds.Count == 0);
        }

        /// <summary>
        /// Adds as much of <paramref name="item"/> as fits, topping up compatible stacks first.
        /// Returns the amount that did not fit. The argument itself is never modified.
        /// </summary>
        public static int AddItem(SerializedInventory inventory, SerializedItem item, ContentCatalog catalog, int preferredSlot = -1)
        {
            if (IsEmpty(item))
                return 0;
            if (inventory == null)
                return item.Amount;
            if (inventory.Slots == null)
                inventory.Slots = new List<SerializedSlot>();

            var maxStack = Math.Max(1, catalog?.FindItem(item.TypeId)?.MaxStack ?? 1);
            var remaining = item.Amount;

            if (maxStack > 1)
            {
                foreach (var existing in EnumerateItems(inventory).ToList())
                {
                    if (remaining == 0)
                        return 0;
                    if (existing.Amount >= maxStack || !CanMerge(existing, item))
                        continue;
                    var moved = Math.Min(remaining, maxStack - existing.Amount);
                    existing.Amount += moved;
                    remaining -= moved;
                }
            }

            var keepId = remaining == item.Amount;
            while (remaining > 0)
            {
                var index = FindFreeSlot(inventory, preferredSlot);
                if (index < 0)
                    break;
                var placed = item.Clone();
                if (!keepId || string.IsNullOrEmpty(placed.InstanceId))
                    placed.InstanceId = NewId();
                keepId = false;
                placed.Amount = Math.Min(remaining, maxStack);
                SetSlot(inventory, index, placed);
                remaining -= placed.Amount;
            }
            return remaining;
        }

        public static void SetSlot(SerializedInventory inventory, int index, SerializedItem item)
        {
            inventory.Slots.RemoveAll(s => s == null || s.Index == index);
            if (!IsEmpty(item))
                inventory.Slots.Add(new SerializedSlot { Index = index, Item = item });
            inventory.Slots.Sort((x, y) => x.Index.CompareTo(y.Index));
        }

        /// <summary>Removes exactly <paramref name="quantity"/> from the identified stack, or changes nothing and returns false.</summary>
        public static bool RemoveByInstanceId(SerializedInventory inventory, string instanceId, int quantity)
        {
            if (inventory?.Slots == null || string.IsNullOrEmpty(instanceId) || quantity <= 0)
                return false;
            foreach (var slot in inventory.Slots)
            {
                if (slot == null || IsEmpty(slot.Item) || !string.Equals(slot.Item.InstanceId, instanceId, StringComparison.Ordinal))
                    continue;
                if (slot.Item.Amount < quantity)
                    return false;
                slot.Item.Amount -= quantity;
                if (slot.Item.Amount == 0)
                    inventory.Slots.Remove(slot);
                return true;
            }
            return false;
        }

        public static bool RemoveByInstanceId(HomeInventorySnapshot home, string instanceId, int quantity)
        {
            return home != null
                && (RemoveByInstanceId(home.Stash, instanceId, quantity)
                    || RemoveByInstanceId(home.PlayerInventory, instanceId, quantity)
                    || RemoveByInstanceId(home.Hotbar, instanceId, quantity));
        }

        public static SerializedInventory Sanitize(SerializedInventory source, int fallbackCapacity)
        {
            return Sanitize(source, fallbackCapacity, new HashSet<string>(StringComparer.Ordinal));
        }

        /// <summary>
        /// Clones an inventory, dropping empty slots and repairing duplicate or out-of-range slot indexes and
        /// duplicate instance ids. Real items are relocated (growing capacity if needed), never discarded.
        /// </summary>
        public static SerializedInventory Sanitize(SerializedInventory source, int fallbackCapacity, ISet<string> usedIds)
        {
            var result = SerializedInventory.Empty(source != null && source.Capacity > 0 ? source.Capacity : fallbackCapacity);
            if (source?.Slots == null)
                return result;

            var usedSlots = new HashSet<int>();
            var displaced = new List<SerializedItem>();
            foreach (var slot in source.Slots)
            {
                if (slot == null || IsEmpty(slot.Item))
                    continue;
                var item = slot.Item.Clone();
                if (string.IsNullOrEmpty(item.InstanceId) || !usedIds.Add(item.InstanceId))
                {
                    item.InstanceId = NewId();
                    usedIds.Add(item.InstanceId);
                }

                if (slot.Index >= 0 && slot.Index < result.Capacity && usedSlots.Add(slot.Index))
                    result.Slots.Add(new SerializedSlot { Index = slot.Index, Item = item });
                else
                    displaced.Add(item);
            }

            foreach (var item in displaced)
                PlaceOrGrow(result, item);
            result.Slots.Sort((x, y) => x.Index.CompareTo(y.Index));
            return result;
        }

        public static HomeInventorySnapshot Sanitize(HomeInventorySnapshot source, BalanceConfig balance = null)
        {
            return Sanitize(source, balance, new HashSet<string>(StringComparer.Ordinal));
        }

        /// <summary>As above; instance ids already in <paramref name="ids"/> belong to items stored elsewhere and are not reused.</summary>
        public static HomeInventorySnapshot Sanitize(HomeInventorySnapshot source, BalanceConfig balance, ISet<string> ids)
        {
            var limits = balance ?? new BalanceConfig();
            var home = new HomeInventorySnapshot
            {
                Stash = Sanitize(source?.Stash, limits.StashCapacity, ids),
                PlayerInventory = Sanitize(source?.PlayerInventory, limits.PlayerInventoryCapacity, ids),
                Hotbar = Sanitize(source?.Hotbar, limits.HotbarCapacity, ids)
            };
            home.SelectedHotbarIndex = ClampSelected(source?.SelectedHotbarIndex ?? 0, home.Hotbar.Capacity);
            return home;
        }

        public static LoadoutSnapshot Sanitize(LoadoutSnapshot source, BalanceConfig balance = null)
        {
            return Sanitize(source, balance, new HashSet<string>(StringComparer.Ordinal));
        }

        /// <summary>As above; instance ids already in <paramref name="ids"/> belong to items stored elsewhere and are not reused.</summary>
        public static LoadoutSnapshot Sanitize(LoadoutSnapshot source, BalanceConfig balance, ISet<string> ids)
        {
            var limits = balance ?? new BalanceConfig();
            var loadout = new LoadoutSnapshot
            {
                PlayerInventory = Sanitize(source?.PlayerInventory, limits.PlayerInventoryCapacity, ids),
                Hotbar = Sanitize(source?.Hotbar, limits.HotbarCapacity, ids)
            };
            loadout.SelectedHotbarIndex = ClampSelected(source?.SelectedHotbarIndex ?? 0, loadout.Hotbar.Capacity);
            return loadout;
        }

        /// <summary>Puts a loadout back on the player at home. Items already carried are moved out of the way, not lost.</summary>
        public static HomeInventorySnapshot RestoreLoadout(HomeInventorySnapshot home, LoadoutSnapshot loadout)
        {
            var carried = EnumerateItems(home.PlayerInventory).Concat(EnumerateItems(home.Hotbar)).Select(i => i.Clone()).ToList();
            var result = Sanitize(new HomeInventorySnapshot
            {
                Stash = home.Stash,
                PlayerInventory = loadout?.PlayerInventory ?? SerializedInventory.Empty(home.PlayerInventory?.Capacity ?? 0),
                Hotbar = loadout?.Hotbar ?? SerializedInventory.Empty(home.Hotbar?.Capacity ?? 0),
                SelectedHotbarIndex = loadout?.SelectedHotbarIndex ?? 0
            });

            foreach (var item in carried)
            {
                var target = FindFreeSlot(result.PlayerInventory) >= 0 ? result.PlayerInventory
                    : FindFreeSlot(result.Hotbar) >= 0 ? result.Hotbar
                    : result.Stash;
                PlaceOrGrow(target, item);
            }
            return result;
        }

        /// <summary>
        /// Shrinks the carried inventories back to the given capacities. Items beyond them, such as one that was
        /// still on the cursor when a full backpack was extracted, go to a free backpack slot or else to the stash.
        /// </summary>
        public static void MoveOverflowToStash(HomeInventorySnapshot home, int backpackCapacity, int hotbarCapacity)
        {
            var overflow = CutTo(home.PlayerInventory, backpackCapacity);
            overflow.AddRange(CutTo(home.Hotbar, hotbarCapacity));
            foreach (var item in overflow)
                PlaceOrGrow(FindFreeSlot(home.PlayerInventory) >= 0 ? home.PlayerInventory : home.Stash, item);
            home.SelectedHotbarIndex = ClampSelected(home.SelectedHotbarIndex, home.Hotbar.Capacity);
        }

        private static List<SerializedItem> CutTo(SerializedInventory inventory, int capacity)
        {
            if (inventory.Capacity <= capacity)
                return new List<SerializedItem>();
            var cut = inventory.Slots.Where(s => s.Index >= capacity).ToList();
            foreach (var slot in cut)
                inventory.Slots.Remove(slot);
            inventory.Capacity = capacity;
            return cut.Select(s => s.Item).ToList();
        }

        public static SerializedItem CreateFromSpec(StarterItemSpec spec, ContentCatalog catalog, ItemOrigin origin, string kitId = "")
        {
            var entry = catalog?.FindItem(spec.TypeId);
            // -1 means "full" and is resolved against the native maximum by the inventory bridge, so a brand-new
            // item is pristine even where the native maximum differs from the catalog's nominal value.
            var durability = spec.DurabilityFraction >= 1f
                ? -1f
                : Math.Max(0f, spec.DurabilityFraction) * (entry?.NominalDurability ?? 100f);
            return new SerializedItem
            {
                InstanceId = NewId(),
                TypeId = spec.TypeId,
                Amount = Math.Max(1, spec.Amount),
                Ammo = Math.Max(0, spec.Ammo),
                Durability = durability,
                Origin = origin,
                IssuedKitId = kitId ?? string.Empty
            };
        }

        private static void PlaceOrGrow(SerializedInventory inventory, SerializedItem item)
        {
            var index = FindFreeSlot(inventory);
            if (index < 0)
                index = inventory.Capacity++;
            inventory.Slots.Add(new SerializedSlot { Index = index, Item = item });
        }

        private static int ClampSelected(int index, int capacity)
        {
            return index < 0 || index >= capacity ? 0 : index;
        }

        private static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
