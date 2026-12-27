using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Plugin.Runtime;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>
    /// Ordinary mushrooms are food in this mode: they stack, keep, and give no experience. The game's own definitions outlive scenes,
    /// so they are put back for the base game.
    /// </summary>
    internal static class EdibleMushrooms
    {
        private sealed class Before
        {
            public InvItem Item;
            public bool Stackable;
            public int MaxAmount;
            public bool HasDurability;
            public bool IsExpItem;
            public bool Useable;
        }

        private static readonly List<Before> Changed = new List<Before>();

        /// <summary>Safe to repeat.</summary>
        public static void Apply()
        {
            var database = ItemsDatabase.Instance;
            if (database == null || Changed.Count > 0)
                return;
            foreach (var entry in PluginServices.Catalog.Items.Items.Where(i => i.Category == "food" && database.hasItem(i.TypeId)))
            {
                var item = database.getItem(entry.TypeId, false);
                if (!item.isExpItem)
                    continue;
                Changed.Add(new Before { Item = item, Stackable = item.stackable, MaxAmount = item.maxAmount, HasDurability = item.hasDurability, IsExpItem = item.isExpItem, Useable = item.useable });
                item.stackable = true;
                item.maxAmount = entry.MaxStack;
                item.hasDurability = false;
                item.isExpItem = false;
                item.useable = false;
            }
        }

        public static void Restore()
        {
            foreach (var before in Changed.Where(b => b.Item != null))
            {
                before.Item.stackable = before.Stackable;
                before.Item.maxAmount = before.MaxAmount;
                before.Item.hasDurability = before.HasDurability;
                before.Item.isExpItem = before.IsExpItem;
                before.Item.useable = before.Useable;
            }
            Changed.Clear();
        }
    }
}
