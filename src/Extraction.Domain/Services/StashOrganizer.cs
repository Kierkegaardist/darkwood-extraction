using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;

namespace DarkwoodExtraction.Domain.Services
{
    /// <summary>Tidies a stash without losing anything about the items in it.</summary>
    public static class StashOrganizer
    {
        /// <summary>
        /// Works on a copy: tops up stacks that <see cref="InventoryOperations.CanMerge"/> allows to merge, then sorts
        /// everything into the first slots. Unknown items and stacks already over their limit are moved, never merged.
        /// </summary>
        public static StashSortResult SortAndMerge(SerializedInventory stash, ContentCatalog catalog)
        {
            if (stash == null) throw new ArgumentNullException(nameof(stash));
            if (catalog == null) throw new ArgumentNullException(nameof(catalog));

            var sorted = stash.Clone();
            var slots = Sort(sorted.Slots.Where(s => !InventoryOperations.IsEmpty(s.Item)), catalog);
            var before = slots.Count;

            // In sorted order, so the old slots do not decide which stacks survive. Merging changes amounts, hence the second sort.
            var changed = Merge(slots, catalog);
            sorted.Slots = Sort(slots.Where(s => !InventoryOperations.IsEmpty(s.Item)), catalog);
            for (var i = 0; i < sorted.Slots.Count; i++)
            {
                changed |= sorted.Slots[i].Index != i;
                sorted.Slots[i].Index = i;
            }

            RequireConserved(InventoryOperations.EnumerateItems(stash), InventoryOperations.EnumerateItems(sorted));
            return new StashSortResult { Changed = changed, StacksBefore = before, StacksAfter = sorted.Slots.Count, Stash = sorted };
        }

        private static List<SerializedSlot> Sort(IEnumerable<SerializedSlot> slots, ContentCatalog catalog)
        {
            return slots
                .OrderBy(s => string.IsNullOrEmpty(catalog.FindItem(s.Item.TypeId)?.Category))
                .ThenBy(s => catalog.FindItem(s.Item.TypeId)?.Category ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => catalog.FindItem(s.Item.TypeId)?.DisplayName ?? s.Item.TypeId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Item.TypeId, StringComparer.Ordinal)
                .ThenByDescending(s => DurabilityRank(s.Item))
                .ThenByDescending(s => s.Item.Ammo)
                .ThenByDescending(s => s.Item.Amount)
                .ThenBy(s => s.Item.InstanceId, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>Earlier stacks are filled from later ones, which end up with an amount of zero once they are used up.</summary>
        private static bool Merge(List<SerializedSlot> slots, ContentCatalog catalog)
        {
            var merged = false;
            for (var i = 0; i < slots.Count; i++)
            {
                var target = slots[i].Item;
                var maxStack = catalog.FindItem(target.TypeId)?.MaxStack ?? 0;
                for (var j = i + 1; j < slots.Count && target.Amount < maxStack; j++)
                {
                    var source = slots[j].Item;
                    // Empty stacks, including a target that was itself used up, never merge.
                    if (source.Amount > maxStack || !InventoryOperations.CanMerge(target, source))
                        continue;
                    var moved = Math.Min(source.Amount, maxStack - target.Amount);
                    target.Amount += moved;
                    source.Amount -= moved;
                    merged = true;
                }
            }
            return merged;
        }

        /// <summary>A negative durability means full, so it ranks above every measured one.</summary>
        internal static float DurabilityRank(SerializedItem item)
        {
            return item.Durability < 0f ? float.MaxValue : item.Durability;
        }

        /// <summary>Throws unless both sides hold the same number of units of every type, origin and issued kit.</summary>
        internal static void RequireConserved(IEnumerable<SerializedItem> before, IEnumerable<SerializedItem> after)
        {
            var expected = Totals(before);
            var actual = Totals(after);
            if (expected.Count != actual.Count || expected.Any(e => !actual.TryGetValue(e.Key, out var amount) || amount != e.Value))
                throw new InvalidOperationException("Rearranging the inventory would have changed what it holds. Nothing was saved.");
        }

        private static Dictionary<(string, ItemOrigin, string), long> Totals(IEnumerable<SerializedItem> items)
        {
            return items.GroupBy(i => (i.TypeId, i.Origin, i.IssuedKitId ?? string.Empty)).ToDictionary(g => g.Key, g => g.Sum(i => (long)i.Amount));
        }
    }
}
