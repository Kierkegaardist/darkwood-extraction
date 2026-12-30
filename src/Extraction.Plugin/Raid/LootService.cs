using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Core = global::Core;
    using CullableObject = global::CullableObject;
    using ExperienceMachine = global::ExperienceMachine;
    using Generator = global::Generator;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using InvItem = global::InvItem;
    using InvItemClass = global::InvItemClass;
    using InvSlot = global::InvSlot;
    using ItemsDatabase = global::ItemsDatabase;
    using Item = global::Item;
    using Location = global::Location;
    using Locked = global::Locked;
    using Lure = global::Lure;
    using Padlock = global::Padlock;
    using Trigger = global::Trigger;
    using NPC = global::NPC;
    using Saw = global::Saw;
    using Workbench = global::Workbench;
    using WorldGrid = global::WorldGrid;

    /// <summary>Marks a container already filled by the extraction loot tables in a given session.</summary>
    public sealed class LootPopulatedMarker : MonoBehaviour
    {
        public long SessionGenerationId;
    }

    /// <summary>Replaces Darkwood's container rolls with the weighted tiers from content/loot.json.</summary>
    public sealed class LootService : ILootService
    {
        private const int SeedSalt = 0x51F07E57;
        private const int KeyDropSeedSalt = 0x4B455953;
        private const int ManifestSeedSalt = 0x5641554C;
        private const int EnemyDropSeedSalt = 0x3D70B1;
        private const int FixedLootSeedSalt = 0x46495844;
        private const int EmptySeedSalt = 0x454D5054;
        private const int SalvageSeedSalt = 0x53414C56;
        private const int KindSeedSalt = 0x4B494E44;
        private const int ClearedSeedSalt = 0x434C5244;
        private const string DroppedItemPrefab = "Items/DroppedItem";

        /// <summary>A vault holds at most this many stacks.</summary>
        private const int ManifestCapacity = 8;

        /// <summary>Also covers containers a player can reach during the boundary grace period.</summary>
        private const float SweepMargin = 1500f;

        /// <summary>Containers this close to a hot-zone landmark belong to it, even when they are not its children.</summary>
        private const float HotZoneRadius = 900f;

        private const string DefaultStandardTierId = "forest_standard";
        private const string DefaultHighValueTierId = "forest_high_value";

        private readonly ContentCatalog _catalog;
        private readonly IDiagnosticsService _diagnostics;
        private readonly HashSet<string> _reportedUnknownItems = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _hotZoneIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Vector3> _hotZonePositions = new List<Vector3>();

        /// <summary>Containers of the world filled by this service. Never vaults, stashes, pouches or the hideout.</summary>
        private readonly List<Inventory> _filled = new List<Inventory>();

        /// <summary>Containers that were empty from the start. Whoever rests beside one may have been the one who emptied it.</summary>
        private readonly List<Inventory> _emptied = new List<Inventory>();

        private RaidDefinition _raid;
        private System.Random _rng;

        /// <summary>Separate from _rng, so key rolls never change what else a container holds.</summary>
        private System.Random _keyDropRng;
        private int _containerKeysDroppedThisRaid;
        private long _sessionId;
        private int _worldSeed;
        private int _populatedCount;
        private int _emptyCount;
        private int _salvageCount;
        private int _kindCount;
        private int _kindEmptyCount;
        private int _lateItemsPurged;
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
            _keyDropRng = new System.Random(worldSeed ^ KeyDropSeedSalt);
            _containerKeysDroppedThisRaid = 0;
            _populatedCount = 0;
            _emptyCount = 0;
            _salvageCount = 0;
            _kindCount = _kindEmptyCount = 0;
            _lateItemsPurged = 0;
            _filled.Clear();
            _emptied.Clear();
            _reportedUnknownItems.Clear();

            // The sweep below fills containers for good, so the sector's tiers have to be known by now.
            ISectorContainment sector = PluginServices.SectorContainment;
            if (sector != null && sector.IsInitialized && sector.ActiveRaid != null)
                ConfigureForSector(sector.ActiveRaid);
            if (_hotZonePositions.Count == 0)
                ResolveHotZonePositions();
            PopulateAlreadyRolledContainers();
            ReplaceFixedContent();
        }

        /// <summary>
        /// Selects the sector's container tiers and hot zones. A tier missing from the loot table falls back to the
        /// forest one.
        /// </summary>
        public void ConfigureForSector(RaidDefinition raid)
        {
            _standardTierId = ResolveTierId(raid != null ? raid.StandardLootTierId : null, DefaultStandardTierId);
            _highValueTierId = ResolveTierId(raid != null ? raid.HighValueLootTierId : null, DefaultHighValueTierId);

            _raid = raid;
            _hotZoneIds.Clear();
            if (raid != null && raid.HotZoneLandmarks != null)
            {
                foreach (string id in raid.HotZoneLandmarks)
                {
                    if (!string.IsNullOrEmpty(id))
                        _hotZoneIds.Add(id.Trim());
                }
            }

            ResolveHotZonePositions();
        }

        /// <summary>Some hot zones exist only in certain border variants, so a missing landmark is not an error.</summary>
        private void ResolveHotZonePositions()
        {
            _hotZonePositions.Clear();
            ISectorContainment sector = PluginServices.SectorContainment;
            if (sector == null || !sector.IsInitialized)
                return;

            foreach (string id in _hotZoneIds)
            {
                float x, y, z;
                if (sector.TryGetLandmarkPosition(id, out x, out y, out z))
                    _hotZonePositions.Add(new Vector3(x, y, z));
            }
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
                bool isCharacter = source.GetComponent<NPC>() != null || source.GetComponent<Character>() != null;
                if (isCharacter)
                    PurgeLateCharacter(inventory);
                if (source.disabled || isCharacter)
                    return;
                if (IsInsidePlayerBase(source.transform))
                    return;
                if (PluginServices.Vaults != null && PluginServices.Vaults.IsVaultInventory(inventory))
                    return;

                bool highValue, inHotZone;
                LootTierConfig tier = PickContainerTier(source.transform, _rng, out highValue, out inHotZone);
                if (tier == null)
                    return;

                // Checked before anything is touched: without replacements the native loot stays.
                List<LootEntryConfig> pool;
                if (!TryBuildPool(tier, out pool))
                    return;

                Mark(source.gameObject);
                inventory.clear();
                WidenIfBody(inventory);
                if (FillByKind(inventory))
                    return;
                if (_rng.NextDouble() < EmptyChanceAt(source.transform))
                {
                    if (FillWithSalvage(inventory))
                        return;
                    _emptyCount++;
                    _emptied.Add(inventory);
                    return;
                }

                Fill(inventory, tier, pool, _rng, false);
                _populatedCount++;
                _filled.Add(inventory);
                if (highValue && inventory.invType == Inventory.InvType.itemInv)
                    TryDropContainerKey(inventory, inHotZone);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Loot: could not fill container '" + source.name + "': " + ex.Message);
            }
        }

        /// <summary>The containers scavengers may empty: filled with ordinary raid loot, and open to anyone who walks up.</summary>
        internal List<Inventory> GetSearchableContainers()
        {
            List<Inventory> result = new List<Inventory>();
            foreach (Inventory inventory in _filled)
            {
                if (inventory != null && inventory.invType == Inventory.InvType.itemInv && !inventory.removeWhenEmpty
                    && IsOpenToAnyone(inventory) && inventory.getAllItems().Count > 0)
                    result.Add(inventory);
            }

            return result;
        }

        internal void AddSearchable(List<Inventory> into, Vector3 point, float radius)
        {
            foreach (Inventory inventory in _filled)
            {
                if (inventory != null && RaidWorldUtil.FlatDistance(inventory.transform.position, point) <= radius && inventory.invType == Inventory.InvType.itemInv
                    && !inventory.open && IsOpenToAnyone(inventory) && inventory.getAllItems().Count > 0)
                    into.Add(inventory);
            }
        }

        /// <summary>
        /// What a group that rested here has taken: each container that stood empty counts once, and only as long as the
        /// player has not looked into it. It follows from the raid's seed and the place.
        /// </summary>
        internal List<SerializedItem> TakeCleared(Vector3 at, float radius, out int places)
        {
            places = 0;
            List<SerializedItem> found = new List<SerializedItem>();
            if (_rng == null || _catalog == null || _catalog.Loot == null)
                return found;
            for (int i = _emptied.Count - 1; i >= 0; i--)
            {
                Inventory inventory = _emptied[i];
                if (inventory == null)
                {
                    _emptied.RemoveAt(i);
                    continue;
                }

                Vector3 here = inventory.transform.position;
                if (RaidWorldUtil.FlatDistance(here, at) > radius)
                    continue;
                _emptied.RemoveAt(i);
                Item item = inventory.GetComponent<Item>();
                if (inventory.open || inventory.invType != Inventory.InvType.itemInv || !IsOpenToAnyone(inventory) || item.searched)
                    continue;
                places++;
                int seed = unchecked(ClearedSeedSalt ^ Mathf.RoundToInt(here.x) * 73856093 ^ Mathf.RoundToInt(here.z) * 19349663);
                System.Random rng = new System.Random(_worldSeed ^ seed);
                if (rng.NextDouble() >= _catalog.Loot.ClearedContainerLootChance)
                    continue;
                LootTierConfig tier = PickContainerTier(inventory.transform, rng, out _, out _);
                if (tier != null)
                    found.AddRange(RollRewardManifest(tier.TierId, null, seed));
            }

            return found;
        }

        /// <summary>A dead man has as many slots as a backpack, whatever is left in them.</summary>
        internal static void WidenToBody(Inventory inventory)
        {
            int used = 0;
            foreach (InvSlot slot in inventory.slots)
            {
                if (slot != null && !InvItemClass.isNull(slot.invItem))
                    used++;
            }

            int wanted = Math.Max(RaidLootPolicy.SlotsOfBody(used), RaidLootPolicy.SlotsOfBody(inventory.slots.Count));
            inventory.maxColumns = RaidLootPolicy.BodyColumns;
            while (inventory.slots.Count < wanted)
                inventory.addSlot();
        }

        private static void WidenIfBody(Inventory inventory)
        {
            Item item = inventory.GetComponent<Item>();
            if (RaidLootPolicy.IsHumanBody(inventory.gameObject.name) || (item != null && RaidLootPolicy.IsHumanBody(item.name)))
                WidenToBody(inventory);
        }

        internal static List<KeyValuePair<InvSlot, SerializedItem>> Contents(Inventory inventory)
        {
            List<KeyValuePair<InvSlot, SerializedItem>> contents = new List<KeyValuePair<InvSlot, SerializedItem>>();
            foreach (InvSlot slot in inventory.slots)
            {
                if (slot != null && !InvItemClass.isNull(slot.invItem) && slot.invItem.baseClass != null && !slot.invItem.isRecipe)
                    contents.Add(new KeyValuePair<InvSlot, SerializedItem>(slot, DarkwoodInventoryBridge.SerializeLiveItem(slot.invItem)));
            }

            return contents;
        }

        private static bool IsOpenToAnyone(Inventory inventory)
        {
            Locked locked = inventory.GetComponent<Locked>();
            Padlock padlock = inventory.GetComponent<Padlock>();
            Item item = inventory.GetComponent<Item>();
            return (locked == null || !locked.locked)
                && (padlock == null || !padlock.locked)
                && inventory.GetComponent<Trigger>() == null
                && item != null && item.disarmTime <= 0f && !item.destroyToAccessInventory && item.shadowArmor == null;
        }

        /// <summary>Moves items out of a container, up to the given number of stacks.</summary>
        internal static int TakeItems(Inventory inventory, List<SerializedItem> into, int maxStacks)
        {
            int taken = 0;
            foreach (InvSlot slot in inventory.slots)
            {
                if (taken >= maxStacks)
                    break;
                if (slot == null || InvItemClass.isNull(slot.invItem) || slot.invItem.baseClass == null || slot.invItem.isRecipe)
                    continue;
                into.Add(DarkwoodInventoryBridge.SerializeLiveItem(slot.invItem));
                slot.removeItem();
                taken++;
            }

            return taken;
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
                _diagnostics?.LogInfo("Loot: filled " + _populatedCount + " containers this session, left " + _emptyCount + " empty; " + _lateItemsPurged + " non-catalog items removed from late characters.");
            _raid = null;
            _hotZoneIds.Clear();
            _hotZonePositions.Clear();
            _rng = null;
            _keyDropRng = null;
            _containerKeysDroppedThisRaid = 0;
            _sessionId = 0;
            _worldSeed = 0;
            _populatedCount = 0;
            _lateItemsPurged = 0;
            _filled.Clear();
            _emptied.Clear();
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

        // ---- Fixed native content ----

        /// <summary>
        /// Darkwood also types items straight into containers, corpses and loose pickups, the same ones every time.
        /// Runs once, before the mod places anything of its own, and draws from its own random stream.
        /// </summary>
        private void ReplaceFixedContent()
        {
            ISectorContainment sector = PluginServices.SectorContainment;
            LootTableConfig table = _catalog != null ? _catalog.Loot : null;
            if (!RaidLoreGuard.IsActive || sector == null || !sector.IsInitialized || table == null)
                return;

            RaidSceneProbe probe = new RaidSceneProbe();
            RaidLoreSweeper lore = new RaidLoreSweeper(_diagnostics);
            // Characters with a randomizer have already been purged on the way here.
            FixedLootCounts counts = new FixedLootCounts { NonCatalogRemoved = _lateItemsPurged };
            _lateItemsPurged = 0;
            try
            {
                lore.Sweep(sector, SweepMargin, _worldSeed, probe);
                System.Random rng = new System.Random(_worldSeed ^ FixedLootSeedSalt);
                foreach (Inventory inventory in RaidSceneProbe.FindInSector<Inventory>(sector, SweepMargin))
                {
                    try
                    {
                        ReplaceFixedContent(inventory, table, rng, probe, counts);
                    }
                    catch (Exception ex)
                    {
                        counts.Failed++;
                        _diagnostics?.LogWarning("Loot: could not replace the contents of '" + inventory.gameObject.name + "': " + ex.Message);
                    }
                }
            }
            catch (Exception ex)
            {
                counts.Failed++;
                _diagnostics?.LogWarning("Loot: fixed content sweep failed: " + ex);
            }

            int failed = counts.Failed + lore.Failures;
            _diagnostics?.RecordCheck("loot", "fixed_content", failed == 0,
                "notes_removed=" + lore.NotesRemoved + " notes_defused=" + lore.NotesDefused
                + " random_filled=" + _populatedCount + " random_empty=" + _emptyCount + " salvage=" + _salvageCount + " by_kind=" + _kindCount + " by_kind_empty=" + _kindEmptyCount + " rerolled=" + counts.Rerolled + " emptied=" + counts.Emptied
                + " empty_chance=" + EmptyChanceOfRaid(table).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " purged=" + counts.Purged + " ignored=" + counts.Ignored
                + " loose_removed=" + counts.LooseRemoved + " loose_replaced=" + counts.LooseReplaced
                + " noncatalog_removed=" + counts.NonCatalogRemoved
                + " mushrooms_removed=" + lore.MushroomsRemoved + " mushrooms_kept=" + lore.MushroomsKept + " failed=" + failed);
        }

        private sealed class FixedLootCounts
        {
            public int Rerolled, Emptied, Purged, Ignored, LooseRemoved, LooseReplaced, NonCatalogRemoved, Failed;
        }

        /// <summary>
        /// Every raid has its own chance around the sector's, and every place its own around the raid's. It follows from
        /// where the place is, so that containers filled later in the raid keep to it.
        /// </summary>
        private float EmptyChanceAt(Transform container)
        {
            LootTableConfig table = _catalog.Loot;
            float raidChance = EmptyChanceOfRaid(table);
            Transform place = null;
            for (Transform current = container; current != null; current = current.parent)
            {
                if (current.GetComponent<Location>() != null)
                    place = current;
            }

            if (place == null)
                return raidChance;
            int at = unchecked(Mathf.RoundToInt(place.position.x) * 73856093 ^ Mathf.RoundToInt(place.position.z) * 19349663);
            return RaidLootPolicy.PlaceEmptyChance(table, raidChance, new System.Random(_worldSeed ^ EmptySeedSalt ^ at));
        }

        /// <summary>
        /// Building material in a container that would stand empty. It has a seed of its own, from the place, so the other containers
        /// hold what they would without it.
        /// </summary>
        private bool FillWithSalvage(Inventory inventory)
        {
            LootTableConfig table = _catalog.Loot;
            if (inventory.invType != Inventory.InvType.itemInv || RaidLootPolicy.IsHumanBody(inventory.name))
                return false;
            Vector3 at = inventory.transform.position;
            System.Random rng = new System.Random(_worldSeed ^ SalvageSeedSalt ^ unchecked(Mathf.RoundToInt(at.x) * 73856093 ^ Mathf.RoundToInt(at.z) * 19349663));
            if (rng.NextDouble() >= RaidLootPolicy.SalvageChance(table, _raid != null ? _raid.SectorId : null))
                return false;
            LootTierConfig tier = FindTier(table.SalvageTierId);
            List<LootEntryConfig> pool;
            if (tier == null || !TryBuildPool(tier, out pool) || Fill(inventory, tier, pool, rng, false) == 0)
                return false;
            _salvageCount++;
            if (!RaidSceneProbe.IsDormant(inventory.transform))
                _filled.Add(inventory);
            return true;
        }

        /// <summary>
        /// A container that holds what it is made for, like a pile of logs. Nobody else empties it. It has a seed of its own as well.
        /// False if it is a container like any other.
        /// </summary>
        private bool FillByKind(Inventory inventory)
        {
            Item item = inventory.GetComponent<Item>();
            ContainerKindConfig kind = item != null ? RaidLootPolicy.KindOf(_catalog.Loot, item.name) : null;
            LootTierConfig tier = kind != null ? FindTier(kind.TierId) : null;
            List<LootEntryConfig> pool;
            if (tier == null || !TryBuildPool(tier, out pool))
                return false;
            Vector3 at = inventory.transform.position;
            System.Random rng = new System.Random(_worldSeed ^ KindSeedSalt ^ unchecked(Mathf.RoundToInt(at.x) * 73856093 ^ Mathf.RoundToInt(at.z) * 19349663));
            _kindCount++;
            if (rng.NextDouble() < kind.EmptyChance || Fill(inventory, tier, pool, rng, false) == 0)
                _kindEmptyCount++;
            return true;
        }

        private float EmptyChanceOfRaid(LootTableConfig table)
        {
            return RaidLootPolicy.Vary(RaidLootPolicy.ContainerEmptyChance(table, _raid != null ? _raid.SectorId : null),
                table.ContainerEmptyRaidSpread, new System.Random(_worldSeed ^ EmptySeedSalt));
        }

        private void ReplaceFixedContent(Inventory inventory, LootTableConfig table, System.Random rng, RaidSceneProbe probe, FixedLootCounts counts)
        {
            switch (RaidLootPolicy.ClassifyContainer(DescribeContainer(inventory)))
            {
                case RaidContainerAction.PurgeOnly:
                    counts.NonCatalogRemoved += RemoveNonCatalogItems(inventory);
                    counts.Purged++;
                    break;
                case RaidContainerAction.Reroll:
                    RerollFixedContainer(inventory, table, rng, counts);
                    break;
                case RaidContainerAction.LooseItem:
                    ReplaceLooseItem(inventory, table, rng, probe, counts);
                    break;
                default:
                    counts.Ignored++;
                    break;
            }
        }

        private RaidContainerFacts DescribeContainer(Inventory inventory)
        {
            GameObject go = inventory.gameObject;
            InventoryRandom randomizer = go.GetComponent<InventoryRandom>();
            Item item = go.GetComponent<Item>();
            RaidEncounterIdentity identity = RaidSceneProbe.FindInParents<RaidEncounterIdentity>(go.transform);
            return new RaidContainerFacts
            {
                Name = go.name,
                IsStandardInventory = IsStandardInventory(inventory),
                HasItemComponent = item != null,
                IsCharacter = IsCharacter(go.transform),
                IsTeammate = identity != null && identity.IsTeammate,
                HasTrigger = go.GetComponent<Trigger>() != null,
                HasLure = go.GetComponent<Lure>() != null,
                IsStation = go.GetComponent<Workbench>() != null || go.GetComponent<Saw>() != null
                    || go.GetComponent<Generator>() != null || go.GetComponent<ExperienceMachine>() != null,
                IsDroppedItem = item != null && item.isDroppedItem,
                IsInPlayerBase = IsInsidePlayerBase(go.transform),
                IsUnderEvents = RaidSceneProbe.IsUnderEvents(go.transform),
                IsPopulated = IsPopulated(go) || (PluginServices.Vaults != null && PluginServices.Vaults.IsVaultInventory(inventory)),
                HasEnabledRandomizer = randomizer != null && !randomizer.disabled
            };
        }

        private static bool IsStandardInventory(Inventory inventory)
        {
            return inventory.slots != null && inventory.slots.Count > 0
                && (inventory.invType == Inventory.InvType.itemInv || inventory.invType == Inventory.InvType.deathDrop);
        }

        private static bool IsCharacter(Transform transform)
        {
            return RaidSceneProbe.FindInParents<Character>(transform) != null || RaidSceneProbe.FindInParents<NPC>(transform) != null;
        }

        private void RerollFixedContainer(Inventory inventory, LootTableConfig table, System.Random rng, FixedLootCounts counts)
        {
            bool empty = rng.NextDouble() < EmptyChanceAt(inventory.transform);
            bool highValue, inHotZone;
            LootTierConfig tier = PickContainerTier(inventory.transform, rng, out highValue, out inHotZone);
            List<LootEntryConfig> pool;
            if (tier == null || !TryBuildPool(tier, out pool))
            {
                counts.NonCatalogRemoved += RemoveNonCatalogItems(inventory);
                counts.Purged++;
                return;
            }

            counts.NonCatalogRemoved += RemoveNonCatalogItems(inventory);
            StopNativeRoll(inventory);
            Mark(inventory.gameObject);
            inventory.clear();
            WidenIfBody(inventory);
            if (FillByKind(inventory))
            {
                counts.Rerolled++;
                return;
            }

            if (empty)
            {
                if (FillWithSalvage(inventory))
                    return;
                counts.Emptied++;
                if (!RaidSceneProbe.IsDormant(inventory.transform))
                    _emptied.Add(inventory);
                return;
            }

            Fill(inventory, tier, pool, rng, false);
            counts.Rerolled++;
            // Nobody may walk to a container that waits, invisible, for a story event.
            if (!RaidSceneProbe.IsDormant(inventory.transform))
                _filled.Add(inventory);
        }

        /// <summary>Some loose items have a picture of their own, so what replaces them is a new object.</summary>
        private void ReplaceLooseItem(Inventory inventory, LootTableConfig table, System.Random rng, RaidSceneProbe probe, FixedLootCounts counts)
        {
            GameObject go = inventory.gameObject;
            bool keep = rng.NextDouble() < table.LooseItemKeepChance;
            LootTierConfig tier = FindTier(_standardTierId);
            List<LootEntryConfig> pool;
            if (tier == null || !TryBuildPool(tier, out pool))
            {
                counts.NonCatalogRemoved += RemoveNonCatalogItems(inventory);
                counts.Purged++;
                return;
            }

            LootEntryConfig entry = DrawWeighted(pool, rng);
            counts.NonCatalogRemoved += RemoveNonCatalogItems(inventory);
            StopNativeRoll(inventory);
            if (probe.IsNeededByEvents(go))
            {
                Mark(go);
                inventory.clear();
                CreateItem(inventory.slots[0], entry, ItemsDatabase.Instance, rng);
                counts.LooseReplaced++;
                return;
            }

            // Drawn from its own seed, so an item that is not placed does not shift the containers after it.
            int itemSeed = rng.Next();
            if (keep && !RaidSceneProbe.IsDormant(go.transform)
                && SpawnLooseItem(go.transform, entry, new System.Random(itemSeed)))
                counts.LooseReplaced++;
            else
                counts.LooseRemoved++;
            _filled.Remove(inventory);
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
        }

        private bool SpawnLooseItem(Transform place, LootEntryConfig entry, System.Random rng)
        {
            GameObject dropped = Core.AddPrefab(DroppedItemPrefab, Core.getYPos(place.position, PosType.items1, false),
                Quaternion.Euler(90f, place.rotation.eulerAngles.y, 0f), Core.ItemContainer, true);
            Inventory inventory = dropped.GetComponent<Inventory>();
            InvSlot slot = inventory.slots[0];
            slot.inventory = inventory;
            if (!CreateItem(slot, entry, ItemsDatabase.Instance, rng))
            {
                UnityEngine.Object.Destroy(dropped);
                return false;
            }

            Mark(dropped);
            WorldGrid grid = Singleton<WorldGrid>.Instance;
            if (grid != null)
            {
                grid.registerToNode(dropped);
                // The grid shows it when the player comes near.
                CullableObject cullable = dropped.GetComponent<CullableObject>();
                if (cullable != null && cullable.node != null && !cullable.node.entered)
                    dropped.SetActive(false);
            }

            return true;
        }

        private static void StopNativeRoll(Inventory inventory)
        {
            InventoryRandom native = inventory.GetComponent<InventoryRandom>();
            if (native == null)
                return;
            native.disabled = true;
            native.spawnedItems = true;
        }

        /// <summary>For characters that appear during the raid. Their catalog items stay.</summary>
        internal void PurgeLateCharacter(Inventory inventory)
        {
            if (_rng == null || inventory == null || !IsStandardInventory(inventory) || !IsCharacter(inventory.transform)
                || RaidSceneProbe.IsUnderEvents(inventory.transform))
                return;
            RaidEncounterIdentity identity = RaidSceneProbe.FindInParents<RaidEncounterIdentity>(inventory.transform);
            if (identity == null || !identity.IsTeammate)
                _lateItemsPurged += RemoveNonCatalogItems(inventory);
        }

        private int RemoveNonCatalogItems(Inventory inventory)
        {
            int removed = 0;
            foreach (InvSlot slot in inventory.slots)
            {
                if (slot == null)
                    continue;
                // Until its inventory wakes up, a slot only has the item typed into the prefab.
                string typeId = !InvItemClass.isNull(slot.invItem) ? slot.invItem.type : slot.item != null ? slot.item.type : null;
                if (string.IsNullOrEmpty(typeId) || RaidLootPolicy.IsAllowedRaidItem(typeId, _catalog))
                    continue;
                slot.removeItem();
                removed++;
            }

            return removed;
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

        internal static bool IsInsidePlayerBase(Transform transform)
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

        /// <summary>True for a container that is part of a hot-zone landmark or stands close to one.</summary>
        private bool IsInHotZone(Transform sourceTransform)
        {
            if (_hotZoneIds.Count == 0 || sourceTransform == null)
                return false;

            // GetComponentInParent skips inactive parents, and distant locations are inactive.
            for (Transform current = sourceTransform; current != null; current = current.parent)
            {
                string objectName = StripCloneSuffix(current.name);
                // Grid objects can carry the landmark's name on a wrapper without a Location.
                if (_hotZoneIds.Contains(objectName))
                    return true;
                if (current.GetComponent<Location>() != null && _hotZoneIds.Contains(Core.getTrueLocationName(objectName)))
                    return true;
            }

            foreach (Vector3 position in _hotZonePositions)
            {
                if (RaidWorldUtil.FlatDistance(sourceTransform.position, position) <= HotZoneRadius)
                    return true;
            }

            return false;
        }

        private static string StripCloneSuffix(string name)
        {
            return name.Replace("(Clone)", string.Empty).Trim();
        }

        /// <param name="highValue">True when the high-value tier was drawn and exists.</param>
        /// <param name="inHotZone">Always false in a sector without hot zones.</param>
        private LootTierConfig PickContainerTier(Transform sourceTransform, System.Random rng, out bool highValue, out bool inHotZone)
        {
            highValue = false;
            inHotZone = false;
            LootTableConfig table = _catalog != null ? _catalog.Loot : null;
            if (table == null)
                return null;

            int perkBonus = PluginServices.OvenPerks?.ResolveModifiers(PluginServices.Coordinator?.CurrentProfile)?.BonusHighValueContainerWeight ?? 0;
            bool pickHigh;
            if (_hotZoneIds.Count > 0 && _raid != null)
            {
                inHotZone = IsInHotZone(sourceTransform);
                int highValueWeight = inHotZone ? _raid.HotZoneHighValueWeight : _raid.OutskirtsHighValueWeight;
                pickHigh = rng.Next(100) < Mathf.Clamp(highValueWeight + perkBonus, 0, 95);
            }
            else
            {
                int standard = Math.Max(0, table.StandardContainerWeight);
                int highValueWeight = Math.Max(0, table.HighValueContainerWeight);
                // The bonus comes out of the standard share: the total, and with it the seeded roll, stays the same.
                int total = standard + highValueWeight;
                pickHigh = total > 0 && rng.Next(total) >= total - Mathf.Clamp(highValueWeight + perkBonus, 0, 95);
            }

            LootTierConfig tier = pickHigh ? FindTier(_highValueTierId) : null;
            highValue = tier != null;
            return tier ?? FindTier(_standardTierId);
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
            int rolls = RaidLootPolicy.RollCount(tier, rng);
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
            if (definition.isFirearm)
                Darkwood.Inventory.GunJams.SetDirt(item, GunCondition.DirtAt(fraction));
            // Containers can be rolled before Inventory.Start has linked their slots.
            if (slot.inventory != null)
                item.refresh();
            return true;
        }

        // ---- Vault keys ----

        /// <summary>A small extra chance for this sector's key in a high-value container that still has room.</summary>
        private void TryDropContainerKey(Inventory inventory, bool inHotZone)
        {
            ISectorContainment sector = PluginServices.SectorContainment;
            RaidDefinition activeRaid = sector != null ? sector.ActiveRaid : null;
            KeyDropConfig keys = activeRaid != null ? activeRaid.KeyDrops : null;
            if (keys == null || _keyDropRng == null || string.IsNullOrEmpty(keys.OwnSectorKeyTypeId)
                || keys.HighValueContainerOwnKeyChance <= 0f || _containerKeysDroppedThisRaid >= keys.MaxContainerKeysPerRaid)
                return;

            float chance = keys.HighValueContainerOwnKeyChance
                * (inHotZone ? Mathf.Max(0f, activeRaid.HotZoneKeyChanceMultiplier) : 1f);
            if (_keyDropRng.NextDouble() < chance
                && TryPlaceSingleItem(inventory, keys.OwnSectorKeyTypeId, false))
            {
                _containerKeysDroppedThisRaid++;
                _diagnostics?.LogInfo("Loot: '" + keys.OwnSectorKeyTypeId + "' placed in container '" + inventory.name + "'.");
            }
        }

        /// <summary>Puts one unit of an item into a free slot, as a raid find.</summary>
        /// <param name="growIfFull">Adds a slot when there is no free one.</param>
        internal static bool TryPlaceSingleItem(Inventory inventory, string typeId, bool growIfFull)
        {
            return TryPlaceItem(inventory, new SerializedItem { TypeId = typeId, Amount = 1, Origin = ItemOrigin.FoundInRaid }, growIfFull);
        }

        /// <summary>Puts an item into a free slot with its own amount, durability, ammo and origin.</summary>
        /// <param name="growIfFull">Adds a slot when there is no free one.</param>
        public static bool TryPlaceItem(Inventory inventory, SerializedItem item, bool growIfFull = false)
        {
            ItemsDatabase database = ItemsDatabase.Instance;
            if (inventory == null || inventory.slots == null || database == null || item == null
                || string.IsNullOrEmpty(item.TypeId) || !database.hasItem(item.TypeId))
                return false;

            InvSlot slot = inventory.getNextFreeSlot();
            if (slot == null)
            {
                if (!growIfFull)
                    return false;
                slot = inventory.addSlot();
            }

            return PlaceSerialized(slot, item, database);
        }

        // ---- Enemies ----

        public bool RollEnemyDrop(string tierId, int seedOffset, out bool inBody)
        {
            LootTierConfig tier = string.IsNullOrEmpty(tierId) ? null : FindTier(tierId);
            inBody = tier != null && tier.InBody;
            return tier != null && RaidLootPolicy.EnemyDrops(
                tier, _catalog.Loot.EnemyDropRaidSpread,
                new System.Random(_worldSeed ^ EnemyDropSeedSalt ^ EncounterDropService.StableHash(tierId)),
                new System.Random(_worldSeed ^ EnemyDropSeedSalt ^ seedOffset));
        }

        public bool RollNightBonus(int seedOffset)
        {
            return _catalog != null && _catalog.Loot != null
                && new System.Random(_worldSeed ^ EnemyDropSeedSalt ^ seedOffset).NextDouble() < _catalog.Loot.NightBonusChance;
        }

        // ---- Reward manifests ----

        /// <summary>
        /// Rolls a vault's contents without touching the world. Everything except the instance ids follows from the
        /// world seed and <paramref name="seedOffset"/>. The seed is already mixed in here, so an offset that contains
        /// it as well would cancel it out.
        /// </summary>
        public List<SerializedItem> RollRewardManifest(
            string tierId, IReadOnlyList<VaultGuaranteedDropSpec> guaranteedItems, int seedOffset)
        {
            List<SerializedItem> manifest = new List<SerializedItem>();
            ItemsDatabase database = ItemsDatabase.Instance;
            if (database == null || database.itemsDict == null || database.itemsDict.Count == 0)
            {
                _diagnostics?.LogWarning("Loot: ItemsDatabase is not ready; no reward manifest.");
                return manifest;
            }

            System.Random rng = new System.Random(_worldSeed ^ ManifestSeedSalt ^ seedOffset);
            if (guaranteedItems != null)
            {
                foreach (VaultGuaranteedDropSpec spec in guaranteedItems)
                {
                    if (spec == null || string.IsNullOrEmpty(spec.TypeId))
                        continue;
                    if (!database.hasItem(spec.TypeId) || _catalog == null || _catalog.FindItem(spec.TypeId) == null)
                    {
                        _diagnostics?.LogWarning("Loot: guaranteed vault item '" + spec.TypeId + "' is unknown and was skipped.");
                        continue;
                    }

                    AddToManifest(manifest, database, rng, spec.TypeId, spec.MinAmount, spec.MaxAmount, spec.MinAmmo, spec.MaxAmmo,
                        spec.MinDurabilityFraction, spec.MaxDurabilityFraction, true);
                }
            }

            if (tierId == null)
                return manifest;
            LootTierConfig tier = FindTier(tierId);
            List<LootEntryConfig> pool;
            if (tier == null)
            {
                _diagnostics?.LogWarning("Loot: unknown vault tier '" + tierId + "'.");
            }
            else if (TryBuildPool(tier, out pool))
            {
                int rolls = RaidLootPolicy.RollCount(tier, rng);
                for (int i = 0; i < rolls && pool.Count > 0 && manifest.Count < ManifestCapacity; i++)
                {
                    LootEntryConfig entry = DrawWeighted(pool, rng);
                    pool.Remove(entry);
                    AddToManifest(manifest, database, rng, entry.TypeId, entry.MinAmount, entry.MaxAmount, entry.MinAmmo, entry.MaxAmmo,
                        entry.MinDurabilityFraction, entry.MaxDurabilityFraction, false);
                }
            }

            return manifest;
        }

        /// <param name="split">Spreads an amount above the native stack limit over several stacks instead of cutting it.</param>
        private void AddToManifest(
            List<SerializedItem> manifest, ItemsDatabase database, System.Random rng, string typeId, int minAmount, int maxAmount,
            int minAmmo, int maxAmmo, float minDurability, float maxDurability, bool split)
        {
            // Drawn before any check, so the random stream does not depend on item definitions.
            int amount = Math.Max(1, rng.Next(minAmount, Math.Max(minAmount, maxAmount) + 1));
            int ammo = rng.Next(minAmmo, Math.Max(minAmmo, maxAmmo) + 1);
            float fraction = Mathf.Clamp01(RaidWorldUtil.Range(rng, minDurability, maxDurability));

            InvItem definition = database.getItem(typeId, false);
            if (definition == null)
                return;

            int stackLimit = definition.stackable ? Math.Max(1, definition.maxAmount) : 1;
            do
            {
                if (manifest.Count >= ManifestCapacity)
                {
                    _diagnostics?.LogWarning("Loot: the vault is full; " + amount + "x '" + typeId + "' left out.");
                    return;
                }

                int stack = Math.Min(amount, stackLimit);
                manifest.Add(new SerializedItem
                {
                    InstanceId = Guid.NewGuid().ToString("N"),
                    TypeId = typeId,
                    Amount = stack,
                    Ammo = definition.hasAmmo ? Mathf.Clamp(ammo, 0, definition.clipSize) : 0,
                    Durability = definition.hasDurability ? definition.maxDurability * fraction : -1f,
                    Origin = ItemOrigin.FoundInRaid,
                    UpgradeIds = definition.isFirearm && fraction < 1f ? new List<string> { GunCondition.IdOf(GunCondition.DirtAt(fraction)) } : new List<string>()
                });
                amount -= stack;
            }
            while (split && amount > 0);
        }

        /// <summary>
        /// Replaces the inventory's contents with the manifest. Safe to repeat: every attempt starts from an empty
        /// inventory, so a retry after a partial failure never duplicates anything.
        /// </summary>
        public LootPopulationResult MaterializeManifest(
            object inventoryComponent, IReadOnlyList<SerializedItem> manifest)
        {
            Inventory inventory = inventoryComponent as Inventory;
            if (inventory == null)
                return new LootPopulationResult { Error = "No Inventory component." };
            if (manifest == null || manifest.Count == 0)
                return new LootPopulationResult { Error = "The reward manifest is empty." };

            LootPopulationResult result = new LootPopulationResult();
            try
            {
                ItemsDatabase database = ItemsDatabase.Instance;
                if (database == null)
                    return new LootPopulationResult { Error = "ItemsDatabase is not ready." };

                inventory.init();
                foreach (InvSlot slot in inventory.slots)
                    slot.inventory = inventory;
                inventory.clear();
                Mark(inventory.gameObject);

                foreach (SerializedItem item in manifest)
                {
                    try
                    {
                        if (item == null || string.IsNullOrEmpty(item.TypeId) || !database.hasItem(item.TypeId))
                            throw new InvalidOperationException("unknown item");
                        if (!PlaceSerialized(inventory.getNextFreeSlot() ?? inventory.addSlot(), item, database))
                            throw new InvalidOperationException("the game refused to create it");
                        result.PlacedCount++;
                    }
                    catch (Exception ex)
                    {
                        result.RejectedCount++;
                        result.Error = "'" + (item != null ? item.TypeId : "null") + "': " + ex.Message;
                        _diagnostics?.LogError("Loot: could not place vault item " + result.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                // Counts as rejected, so a half-filled inventory is never reported as a success.
                result.RejectedCount++;
                result.Error = ex.Message;
                _diagnostics?.LogError("Loot: filling the vault failed: " + ex);
            }

            return result;
        }

        private static bool PlaceSerialized(InvSlot slot, SerializedItem saved, ItemsDatabase database)
        {
            InvItem definition = database.getItem(saved.TypeId, false);
            if (slot == null || definition == null)
                return false;

            slot.itemIsRecipe = false;
            InvItemClass item = slot.createItem(saved.TypeId, saved.Amount, 1f);
            if (item == null || item.baseClass == null)
                return false;

            // createItem reads "amount" as ammo for firearms, so set every value explicitly.
            item.amount = definition.stackable ? Math.Max(1, saved.Amount) : 1;
            if (definition.hasAmmo)
                item.ammo = Mathf.Clamp(saved.Ammo, 0, definition.clipSize);
            item.durability = saved.Durability < 0f ? definition.maxDurability : saved.Durability;
            foreach (string id in saved.UpgradeIds ?? new List<string>())
            {
                ItemUpgrade upgrade = WeaponPartPolicy.IsPart(id) || GunCondition.Is(id) ? database.getUpgrade(id) : null;
                if (upgrade != null)
                    item.addUpgrade(upgrade);
            }
            ProvenanceTracker.Set(item, saved.InstanceId, saved.Origin, saved.IssuedKitId);
            // Containers can be rolled before Inventory.Start has linked their slots.
            if (slot.inventory != null)
                item.refresh();
            return true;
        }
    }
}
