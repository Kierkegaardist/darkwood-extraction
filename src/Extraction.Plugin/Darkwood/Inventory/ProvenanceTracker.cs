using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Plugin.Runtime;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    public sealed class ItemMetadata
    {
        public string InstanceId { get; set; } = string.Empty;
        public ItemOrigin Origin { get; set; }
        public string IssuedKitId { get; set; } = string.Empty;
    }

    /// <summary>
    /// Remembers identity and origin of live native items without touching the native class. Entries vanish with
    /// the item, so nothing has to be cleaned up.
    /// </summary>
    public static class ProvenanceTracker
    {
        private static readonly ConditionalWeakTable<InvItemClass, ItemMetadata> Table = new ConditionalWeakTable<InvItemClass, ItemMetadata>();

        public static bool TryGet(InvItemClass item, out ItemMetadata metadata)
        {
            metadata = null;
            return item != null && Table.TryGetValue(item, out metadata);
        }

        /// <summary>Items nobody tagged are raid finds during a raid and ordinary property otherwise.</summary>
        public static ItemMetadata GetOrCreate(InvItemClass item)
        {
            return Table.GetValue(item, _ => new ItemMetadata
            {
                InstanceId = NewId(),
                Origin = PluginServices.IsInExtractionRun ? ItemOrigin.FoundInRaid : ItemOrigin.Standard
            });
        }

        /// <summary>Gives an item its identity before it is copied, so that the copy is recognisable as the same item.</summary>
        public static void EnsureTracked(InvItemClass item)
        {
            if (!InvItemClass.isNull(item))
                GetOrCreate(item);
        }

        /// <summary>Gives the rest of a split stack its own identity; the part that moved keeps the old one.</summary>
        public static void AssignNewId(InvItemClass item)
        {
            if (!InvItemClass.isNull(item))
                GetOrCreate(item).InstanceId = NewId();
        }

        public static bool IsSameInstance(InvItemClass a, InvItemClass b)
        {
            return ReferenceEquals(a, b)
                || (TryGet(a, out var first) && TryGet(b, out var second)
                    && string.Equals(first.InstanceId, second.InstanceId, StringComparison.Ordinal));
        }

        public static void Set(InvItemClass item, string instanceId, ItemOrigin origin, string issuedKitId)
        {
            if (item == null)
                return;
            Table.Remove(item);
            Table.Add(item, new ItemMetadata
            {
                InstanceId = string.IsNullOrEmpty(instanceId) ? NewId() : instanceId,
                Origin = origin,
                IssuedKitId = issuedKitId ?? string.Empty
            });
        }

        public static void Copy(InvItemClass source, InvItemClass destination)
        {
            if (destination != null && !ReferenceEquals(source, destination) && TryGet(source, out var metadata))
                Set(destination, metadata.InstanceId, metadata.Origin, metadata.IssuedKitId);
        }

        public static bool IsIssued(InvItemClass item)
        {
            return TryGet(item, out var metadata) && metadata.Origin == ItemOrigin.IssuedRecovery;
        }

        /// <summary>True when two stacks may share a slot: both owned, or both from the same issued kit.</summary>
        public static bool CanMerge(InvItemClass a, InvItemClass b)
        {
            return string.Equals(IssuedKit(a), IssuedKit(b), StringComparison.Ordinal);
        }

        /// <summary>Kit id of an issued item, or null for anything the player owns.</summary>
        public static string IssuedKit(InvItemClass item)
        {
            return IsIssued(item) ? GetOrCreate(item).IssuedKitId : null;
        }

        /// <summary>Splitting a stack copies its id, so give the second holder a new one.</summary>
        public static void EnsureUniqueId(ItemMetadata metadata, ISet<string> usedIds)
        {
            while (string.IsNullOrEmpty(metadata.InstanceId) || !usedIds.Add(metadata.InstanceId))
                metadata.InstanceId = NewId();
        }

        private static string NewId()
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
