using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using InvItem = global::InvItem;
    using InvItemClass = global::InvItemClass;
    using InvSlot = global::InvSlot;
    using ItemsDatabase = global::ItemsDatabase;
    using Location = global::Location;
    using NPC = global::NPC;

    /// <summary>Marks a container already filled by the extraction loot tables in a given session.</summary>
    public sealed class LootPopulatedMarker : MonoBehaviour
    {
        public long SessionGenerationId;
    }

    /// <summary>Replaces Darkwood's container rolls with the weighted tiers from content/loot.json.</summary>
    public sealed class LootService : ILootService
    {
        private const int SeedSalt = 0x51F07E57;

        /// <summary>Also covers containers a player can reach during the boundary grace period.</summary>
        private const float SweepMargin = 1500f;

        private const string DefaultStandardTierId = "forest_standard";
        private const string DefaultHighValueTierId = "forest_high_value";

        private readonly ContentCatalog _catalog;
        private readonly IDiagnosticsService _diagnostics;
        private readonly HashSet<string> _reportedUnknownItems = new HashSet<string>(StringComparer.Ordinal);

        private System.Random _rng;
        private long _sessionId;
        private int _worldSeed;
        private int _populatedCount;
        private string _standardTierId = DefaultStandardTierId;
        private string _highValueTierId = DefaultHighValueTierId;

        public LootService(ContentCatalog catalog, IDiagnosticsService diagnostics)
        {
            _catalog = catalog;
            _diagnostics = diagnostics;
        }

        public void InitializeForSession(long sessionGenerationId, int worldSeed)
        {
            _sessionId = sessionGenerationId;
            _worldSeed = worldSeed;
            _rng = new System.Random(worldSeed ^ SeedSalt);
            _populatedCount = 0;
            _reportedUnknownItems.Clear();

            // The sweep below fills containers for good, so the sector's tiers have to be known by now.
            ISectorContainment sector = PluginServices.SectorContainment;
            if (sector != null && sector.IsInitialized && sector.ActiveRaid != null)
                ConfigureForSector(sector.ActiveRaid);
            PopulateAlreadyRolledContainers();
        }

        /// <summary>Selects the sector's container tiers. A tier missing from the loot table falls back to the forest one.</summary>
        public void ConfigureForSector(RaidDefinition raid)
        {
            _standardTierId = ResolveTierId(raid != null ? raid.StandardLootTierId : null, DefaultStandardTierId);
            _highValueTierId = ResolveTierId(raid != null ? raid.HighValueLootTierId : null, DefaultHighValueTierId);
        }

        private string ResolveTierId(string wanted, string fallback)
        {
            if (string.IsNullOrEmpty(wanted))
                return fallback;
            if (FindTier(wanted) != null)
                return wanted;
            _diagnostics?.LogWarning("Loot: unknown container tier '" + wanted + "', using '" + fallback + "'.");
            return fallback;
        }

        public void PopulateContainer(object inventoryRandomComponent)
        {
            InventoryRandom source = inventoryRandomComponent as InventoryRandom;
            if (source == null || _rng == null || PluginServices.IsInExtractionHideout)
                return;

            try
            {
                RaidEncounterIdentity identity = source.GetComponentInParent<RaidEncounterIdentity>();
                if (identity != null && identity.LootPolicy == EncounterLootPolicy.DenyAll)
                {
                    identity.RemoveNativeLoot();
                    return;
                }

                if (IsPopulated(source.gameObject))
                    return;

                Inventory inventory = source.GetComponent<Inventory>();
                if (inventory == null || inventory.slots == null || inventory.slots.Count == 0)
                    return;
                if (inventory.invType != Inventory.InvType.itemInv && inventory.invType != Inventory.InvType.deathDrop)
                    return;

                // Corpses keep their native drops: night waves are endless, so rolling loot on them would be farmable.
                // Disabled randomizers are containers Darkwood deliberately leaves alone.
                if (source.disabled || source.GetComponent<NPC>() != null || source.GetComponent<Character>() != null)
                    return;
                if (IsInsidePlayerBase(source.transform))
                    return;

                LootTierConfig tier = PickContainerTier();
                if (tier == null)
                    return;

                // Checked before anything is touched: without replacements the native loot stays.
                List<LootEntryConfig> pool;
                if (!TryBuildPool(tier, out pool))
                    return;

                Mark(source.gameObject);
                inventory.clear();
                Fill(inventory, tier, pool, _rng, false);
                _populatedCount++;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Loot: could not fill container '" + source.name + "': " + ex.Message);
            }
        }

        public void PopulateCacheInventory(object inventoryComponent, string tierId, int seedOffset)
        {
            Inventory inventory = inventoryComponent as Inventory;
            if (inventory == null)
            {
                _diagnostics?.LogError("Loot: cache has no Inventory component.");
                return;
            }

            LootTierConfig tier = FindTier(tierId);
            if (tier == null)
            {
                _diagnostics?.LogError("Loot: unknown cache tier '" + tierId + "'.");
                return;
            }

            // Checked before anything is touched: without replacements the crate keeps its native roll.
            List<LootEntryConfig> pool;
            if (!TryBuildPool(tier, out pool))
            {
                _diagnostics?.RecordCheck("loot", "cache_filled", false, "no valid items for " + tierId);
                return;
            }

            // The crate prefab rolls its own loot one frame after spawning; stop that before filling it.
            InventoryRandom native = inventory.GetComponent<InventoryRandom>();
            if (native != null)
            {
                native.disabled = true;
                native.spawnedItems = true;
            }

            Mark(inventory.gameObject);
            inventory.init();
            inventory.clear();
            System.Random rng = new System.Random(unchecked((_worldSeed ^ SeedSalt) + seedOffset));
            int placed = Fill(inventory, tier, pool, rng, true);
            _diagnostics?.RecordCheck("loot", "cache_filled", placed > 0, placed + " stacks from " + tierId);
        }

        public void Cleanup()
        {
            if (_rng != null)
                _diagnostics?.LogInfo("Loot: filled " + _populatedCount + " containers this session.");
            _rng = null;
            _sessionId = 0;
            _worldSeed = 0;
            _populatedCount = 0;
            _standardTierId = DefaultStandardTierId;
            _highValueTierId = DefaultHighValueTierId;
        }

        /// <summary>
        /// The coordinator starts this service once the world exists, by which time world generation has already
        /// rolled most containers natively. This replaces those rolls. Requires an initialised sector and only
        /// touches containers in or near it, so it can never reach the hideout stash. Sorted by position to keep the result deterministic.
        /// </summary>
        private void PopulateAlreadyRolledContainers()
        {
            ISectorContainment sector = PluginServices.SectorContainment;
            if (!PluginServices.IsInExtractionRun || PluginServices.IsInExtractionHideout || sector == null || !sector.IsInitialized)
                return;

            List<InventoryRandom> rolled = new List<InventoryRandom>();
            foreach (InventoryRandom source in Resources.FindObjectsOfTypeAll<InventoryRandom>())
            {
                if (source == null || !source.spawnedItems || !source.gameObject.scene.IsValid())
                    continue;
                Vector3 position = source.transform.position;
                if (sector.IsPointInSector(position.x, position.z, SweepMargin))
                    rolled.Add(source);
            }

            rolled.Sort((a, b) =>
            {
                Vector3 pa = a.transform.position;
                Vector3 pb = b.transform.position;
                int byX = pa.x.CompareTo(pb.x);
                if (byX != 0)
                    return byX;
                int byZ = pa.z.CompareTo(pb.z);
                return byZ != 0 ? byZ : string.CompareOrdinal(a.name, b.name);
            });

            foreach (InventoryRandom source in rolled)
                PopulateContainer(source);
        }

        private bool IsPopulated(GameObject go)
        {
            LootPopulatedMarker marker = go.GetComponent<LootPopulatedMarker>();
            return marker != null && marker.SessionGenerationId == _sessionId;
        }

        private void Mark(GameObject go)
        {
            LootPopulatedMarker marker = go.GetComponent<LootPopulatedMarker>();
            if (marker == null)
                marker = go.AddComponent<LootPopulatedMarker>();
            marker.SessionGenerationId = _sessionId;
        }

        private static bool IsInsidePlayerBase(Transform transform)
        {
            // GetComponentInParent skips inactive parents, and distant locations are inactive.
            for (Transform current = transform; current != null; current = current.parent)
            {
                Location location = current.GetComponent<Location>();
                if (location != null && location.playerBase)
                    return true;
            }

            return false;
        }

        private LootTierConfig PickContainerTier()
        {
            LootTableConfig table = _catalog != null ? _catalog.Loot : null;
            if (table == null)
                return null;

            int standard = Math.Max(0, table.StandardContainerWeight);
            int high = Math.Max(0, table.HighValueContainerWeight);
            bool pickHigh = standard + high > 0 && _rng.Next(standard + high) >= standard;
            return FindTier(pickHigh ? _highValueTierId : _standardTierId) ?? FindTier(_standardTierId);
        }

        private LootTierConfig FindTier(string tierId)
        {
            if (_catalog == null || _catalog.Loot == null || _catalog.Loot.Tiers == null)
                return null;
            foreach (LootTierConfig tier in _catalog.Loot.Tiers)
            {
                if (tier != null && string.Equals(tier.TierId, tierId, StringComparison.Ordinal))
                    return tier;
            }

            return null;
        }

        /// <summary>Collects the tier's items that exist in this build. False when the database is not ready or none do.</summary>
        private bool TryBuildPool(LootTierConfig tier, out List<LootEntryConfig> pool)
        {
            pool = new List<LootEntryConfig>();
            ItemsDatabase database = ItemsDatabase.Instance;
            if (database == null || database.itemsDict == null || database.itemsDict.Count == 0)
            {
                _diagnostics?.LogWarning("Loot: ItemsDatabase is not ready.");
                return false;
            }

            if (tier.Entries == null)
                return false;

            foreach (LootEntryConfig entry in tier.Entries)
            {
                if (entry == null || entry.Weight <= 0 || string.IsNullOrEmpty(entry.TypeId))
                    continue;
                if (database.hasItem(entry.TypeId))
                    pool.Add(entry);
                else if (_reportedUnknownItems.Add(entry.TypeId))
                    _diagnostics?.LogWarning("Loot: item '" + entry.TypeId + "' does not exist in this Darkwood build.");
            }

            return pool.Count > 0;
        }

        /// <summary>Drawing from the pool without replacement keeps one container from holding the same item twice.</summary>
        private static int Fill(Inventory inventory, LootTierConfig tier, List<LootEntryConfig> pool, System.Random rng, bool growToFit)
        {
            ItemsDatabase database = ItemsDatabase.Instance;
            int minRolls = Math.Max(0, tier.MinRolls);
            int rolls = rng.Next(minRolls, Math.Max(minRolls, tier.MaxRolls) + 1);
            int placed = 0;
            for (int i = 0; i < rolls && pool.Count > 0; i++)
            {
                InvSlot slot = inventory.getNextFreeSlot();
                if (slot == null)
                {
                    if (!growToFit)
                        break;
                    slot = inventory.addSlot();
                }

                LootEntryConfig entry = DrawWeighted(pool, rng);
                pool.Remove(entry);
                if (CreateItem(slot, entry, database, rng))
                    placed++;
            }

            return placed;
        }

        private static LootEntryConfig DrawWeighted(List<LootEntryConfig> pool, System.Random rng)
        {
            int total = 0;
            foreach (LootEntryConfig entry in pool)
                total += entry.Weight;

            int roll = rng.Next(total);
            foreach (LootEntryConfig entry in pool)
            {
                roll -= entry.Weight;
                if (roll < 0)
                    return entry;
            }

            return pool[pool.Count - 1];
        }

        private static bool CreateItem(InvSlot slot, LootEntryConfig entry, ItemsDatabase database, System.Random rng)
        {
            InvItem definition = database.getItem(entry.TypeId, false);
            if (definition == null)
                return false;

            // Always draw all three values so the random stream does not depend on item definitions.
            int amount = rng.Next(entry.MinAmount, Math.Max(entry.MinAmount, entry.MaxAmount) + 1);
            int ammo = rng.Next(entry.MinAmmo, Math.Max(entry.MinAmmo, entry.MaxAmmo) + 1);
            float fraction = Mathf.Clamp01(RaidWorldUtil.Range(rng, entry.MinDurabilityFraction, entry.MaxDurabilityFraction));

            amount = definition.stackable ? Mathf.Clamp(amount, 1, Math.Max(1, definition.maxAmount)) : 1;

            slot.itemIsRecipe = false;
            InvItemClass item = slot.createItem(entry.TypeId, amount, fraction);
            if (item == null || item.baseClass == null)
                return false;

            // createItem reads "amount" as ammo for firearms, so set every value explicitly.
            item.amount = amount;
            if (definition.hasAmmo)
                item.ammo = Mathf.Clamp(ammo, 0, definition.clipSize);
            item.durability = definition.hasDurability ? definition.maxDurability * fraction : definition.maxDurability;
            // Containers can be rolled before Inventory.Start has linked their slots.
            if (slot.inventory != null)
                item.refresh();
            return true;
        }

        // ---- M3.0 stubs (implemented in M3-C) --------------------------------------------

        public List<SerializedItem> RollRewardManifest(
            string tierId, IReadOnlyList<VaultGuaranteedDropSpec> guaranteedItems, int seedOffset)
        {
            return new List<SerializedItem>();
        }

        public LootPopulationResult MaterializeManifest(
            object inventoryComponent, IReadOnlyList<SerializedItem> manifest)
        {
            return new LootPopulationResult { Error = "Not implemented yet." };
        }
    }
}
