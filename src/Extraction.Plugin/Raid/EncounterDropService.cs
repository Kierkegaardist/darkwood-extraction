using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Inventory;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;
    using Inventory = global::Inventory;
    using InventoryRandom = global::InventoryRandom;
    using SaveableObject = global::SaveableObject;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Drops native backpacks filled from the loot tables. They open through Darkwood's own Item.activate,
    /// which raids do not block.
    /// </summary>
    public sealed class EncounterDropService : IRaidDropService
    {
        private const string PouchPrefabPath = "Prefabs/Additional_Items/Cottage/backpack_01";

        /// <summary>Darkwood's own name for a dead man, in every language.</summary>
        private const string FallenLabel = "dead_body";

        /// <summary>Default plus wall layers, so a pouch never lands on the far side of a wall.</summary>
        private const int WallMask = (1 << 0) | (1 << 15);

        private static readonly float[] DropRadii = { 45f, 70f, 100f };

        private readonly ILootService _lootService;
        private readonly IDiagnosticsService _diagnostics;
        private readonly List<GameObject> _spawnedPouches = new List<GameObject>();
        private readonly HashSet<string> _handledSpawns = new HashSet<string>(StringComparer.Ordinal);
        private GameObject _nursery;
        private string _lastPouchSpawnId = string.Empty;
        private Inventory _lastPouchInventory;
        /// <summary>The last one is a dead man himself, not a backpack.</summary>
        private bool _lastIsBody;
        private readonly Dictionary<string, Inventory> _pouches = new Dictionary<string, Inventory>(StringComparer.Ordinal);

        public EncounterDropService(ILootService lootService, IDiagnosticsService diagnostics)
        {
            _lootService = lootService;
            _diagnostics = diagnostics;
        }

        public bool SpawnSalvagePouch(long sessionGenerationId, string spawnId, string tierId, float worldX, float worldY, float worldZ)
        {
            return !string.IsNullOrEmpty(tierId) && SpawnPouch(sessionGenerationId, spawnId, tierId, null, worldX, worldY, worldZ);
        }

        /// <summary>Animals carry no backpack: the loot is in the body, which opens like any other corpse.</summary>
        internal bool FillBody(long sessionGenerationId, string spawnId, string tierId, global::Character body)
        {
            Inventory inventory = body != null ? body.inventory : null;
            if (_lootService == null || inventory == null || body.notSelectableWhenDead || string.IsNullOrEmpty(spawnId)
                || !_handledSpawns.Add(sessionGenerationId + "/" + spawnId))
                return false;
            // What Darkwood put there is enough.
            if (inventory.getAllItems().Count > 0)
            {
                _pouches[spawnId] = inventory;
                return true;
            }

            int placed = 0;
            foreach (SerializedItem item in _lootService.RollRewardManifest(tierId, null, StableHash(spawnId)))
            {
                if (LootService.TryPlaceItem(inventory, item, true))
                    placed++;
            }

            if (placed == 0)
                return false;
            _pouches[spawnId] = inventory;
            _diagnostics?.LogInfo("Drops: " + placed + " stacks (" + tierId + ") in the body of " + spawnId + ".");
            return true;
        }

        /// <summary>
        /// Everything a dead man had on him is in his body, which opens with as many slots as a backpack even when there
        /// is nothing in it. False when his body cannot be opened.
        /// </summary>
        internal bool FillPerson(string spawnId, global::Character body, IEnumerable<SerializedItem> items)
        {
            Inventory inventory = body != null ? body.inventory : null;
            if (inventory == null || string.IsNullOrEmpty(spawnId) || body.notSelectableWhenDead || body.removeColliderOnDeath
                || body.dontSwitchColliderTriggerOnDeath || body.cuttingInHalf || body.GetComponent<global::Selectable>() == null)
                return false;
            inventory.init();
            int placed = Place(inventory, items);
            LootService.WidenToBody(inventory);
            Remember(spawnId, inventory, true);
            _diagnostics?.LogInfo("Drops: " + placed + " stacks in the body of " + spawnId + ", " + inventory.slots.Count + " slots.");
            return true;
        }

        /// <summary>
        /// Something to search where a fallen man lies. His body is only a picture, so this lies on it unseen, and it is
        /// there even when he has nothing left.
        /// </summary>
        internal bool SpawnFallen(long sessionGenerationId, string spawnId, List<SerializedItem> items, Vector3 at)
        {
            return SpawnPouch(sessionGenerationId, spawnId, "fallen", items ?? new List<SerializedItem>(), at.x, at.y, at.z, true);
        }

        /// <summary>The same things together in one stack, as far as it goes.</summary>
        private static int Place(Inventory inventory, IEnumerable<SerializedItem> items)
        {
            SerializedInventory merged = new SerializedInventory { Capacity = 200 };
            foreach (SerializedItem item in items)
                InventoryOperations.AddItem(merged, item, PluginServices.Catalog);
            int placed = 0;
            foreach (SerializedItem item in InventoryOperations.EnumerateItems(merged))
            {
                if (LootService.TryPlaceItem(inventory, item, true))
                    placed++;
            }

            return placed;
        }

        private void Remember(string spawnId, Inventory inventory, bool isBody)
        {
            _lastPouchSpawnId = spawnId;
            _lastPouchInventory = inventory;
            _lastIsBody = isBody;
            _pouches[spawnId] = inventory;
        }

        private bool Grown(bool placed)
        {
            if (placed && _lastIsBody)
                LootService.WidenToBody(_lastPouchInventory);
            return placed;
        }

        /// <summary>A pouch with exactly these items: what one of the player's men had on him.</summary>
        internal bool SpawnGearPouch(long sessionGenerationId, string spawnId, List<SerializedItem> items, Vector3 at)
        {
            return items != null && items.Count > 0 && SpawnPouch(sessionGenerationId, spawnId, "gear", items, at.x, at.y, at.z);
        }

        private bool SpawnPouch(long sessionGenerationId, string spawnId, string tierId, List<SerializedItem> items, float worldX, float worldY, float worldZ,
            bool isBody = false)
        {
            if (_lootService == null || string.IsNullOrEmpty(spawnId)
                || !_handledSpawns.Add(sessionGenerationId + "/" + spawnId))
                return false;

            GameObject pouch = null;
            try
            {
                GameObject prefab = Resources.Load<GameObject>(PouchPrefabPath);
                if (prefab == null)
                {
                    _diagnostics?.LogError("Drops: " + PouchPrefabPath + " is missing.");
                    return false;
                }

                // Under an inactive parent nothing wakes up, so the native loot roll can be stopped before it is queued.
                if (_nursery == null)
                {
                    _nursery = new GameObject("ExtractionDropNursery");
                    _nursery.SetActive(false);
                }

                pouch = UnityEngine.Object.Instantiate(prefab, _nursery.transform);
                pouch.name = "ExtractionSalvagePouch";
                foreach (InventoryRandom roll in pouch.GetComponentsInChildren<InventoryRandom>(true))
                {
                    roll.disabled = true;
                    roll.spawnedItems = true;
                    roll.enabled = false;
                }

                foreach (SaveableObject saveable in pouch.GetComponentsInChildren<SaveableObject>(true))
                    saveable.dontSave = true;

                Inventory inventory = pouch.GetComponent<Inventory>();
                if (inventory == null)
                    throw new InvalidOperationException("the backpack prefab has no Inventory");
                inventory.init();
                inventory.clear();
                if (items == null)
                    _lootService.PopulateCacheInventory(inventory, tierId, StableHash(spawnId));
                else
                    Place(inventory, items);
                if (isBody)
                    MakeBody(pouch, inventory);
                else if (inventory.getAllItems().Count == 0)
                {
                    UnityEngine.Object.Destroy(pouch);
                    _diagnostics?.LogWarning("Drops: tier '" + tierId + "' produced nothing for " + spawnId + ".");
                    return false;
                }

                Vector3 death = new Vector3(worldX, worldY, worldZ);
                pouch.transform.position = Core.getYPos(isBody ? death : FindDropSpot(death, spawnId), PosType.objects, false);
                pouch.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                _spawnedPouches.Add(pouch);
                pouch.transform.SetParent(null, true);

                // Lets the world grid hide the pouch with the rest of its surroundings.
                if (Singleton<WorldGrid>.Instance != null)
                    Singleton<WorldGrid>.Instance.registerToNode(pouch, WorldGrid.Cullable.Type.normal);
                Remember(spawnId, inventory, isBody);
                _diagnostics?.LogInfo("Drops: salvage pouch (" + tierId + ") for " + spawnId + ".");
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Drops: salvage pouch for " + spawnId + " failed: " + ex.Message);
                if (pouch != null)
                {
                    _spawnedPouches.Remove(pouch);
                    UnityEngine.Object.Destroy(pouch);
                }

                return false;
            }
        }

        private static void MakeBody(GameObject pouch, Inventory inventory)
        {
            pouch.name = "ExtractionFallen";
            foreach (Renderer renderer in pouch.GetComponentsInChildren<Renderer>(true))
                renderer.enabled = false;
            global::Item item = pouch.GetComponent<global::Item>();
            if (item != null)
                item.name = FallenLabel;
            // It must not vanish from the body once it has been emptied.
            inventory.removeWhenEmpty = false;
            LootService.WidenToBody(inventory);
        }

        internal void AddPouches(List<Inventory> into, Vector3 point, float radius)
        {
            foreach (Inventory inventory in _pouches.Values)
            {
                if (inventory != null && !inventory.open && RaidWorldUtil.FlatDistance(inventory.transform.position, point) <= radius && inventory.getAllItems().Count > 0)
                    into.Add(inventory);
            }
        }

        /// <summary>What this enemy dropped. Null when it dropped nothing or the pouch is gone.</summary>
        internal Inventory FindPouch(string spawnId)
        {
            Inventory pouch;
            return _pouches.TryGetValue(spawnId, out pouch) && pouch != null ? pouch : null;
        }

        /// <summary>One more thing in what this enemy leaves, or beside him when he leaves nothing.</summary>
        internal bool AddToRemains(long sessionGenerationId, string spawnId, SerializedItem item, Vector3 at)
        {
            Inventory inventory;
            return _pouches.TryGetValue(spawnId, out inventory) && inventory != null && LootService.TryPlaceItem(inventory, item, true)
                || SpawnPouch(sessionGenerationId, spawnId + "/part", "gear", new List<SerializedItem> { item }, at.x, at.y, at.z);
        }

        /// <summary>
        /// Adds one unit of an item to the pouch just spawned for this enemy, after its ordinary loot was rolled.
        /// False when that pouch does not exist or the item could not be created.
        /// </summary>
        internal bool TryAddBonusItemToLastPouch(string spawnId, string typeId)
        {
            if (string.IsNullOrEmpty(spawnId) || string.IsNullOrEmpty(typeId) || _lastPouchInventory == null
                || !string.Equals(spawnId, _lastPouchSpawnId, StringComparison.Ordinal))
                return false;

            try
            {
                // Pouches grow to fit their roll, so a full one gets one more slot.
                return Grown(LootService.TryPlaceSingleItem(_lastPouchInventory, typeId, true));
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Drops: adding '" + typeId + "' to the pouch of " + spawnId + " failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Adds a rolled item (preserving stack size, durability, and ammo) to the pouch just spawned for this enemy.
        /// </summary>
        internal bool TryAddBonusItemToLastPouch(string spawnId, SerializedItem item)
        {
            if (string.IsNullOrEmpty(spawnId) || item == null || string.IsNullOrEmpty(item.TypeId) || _lastPouchInventory == null
                || !string.Equals(spawnId, _lastPouchSpawnId, StringComparison.Ordinal))
                return false;

            try
            {
                return Grown(LootService.TryPlaceItem(_lastPouchInventory, item, true));
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Drops: adding '" + item.TypeId + "' to the pouch of " + spawnId + " failed: " + ex.Message);
                return false;
            }
        }

        public void Cleanup()
        {
            _lastPouchSpawnId = string.Empty;
            _lastPouchInventory = null;
            foreach (GameObject pouch in _spawnedPouches)
            {
                if (pouch != null)
                    UnityEngine.Object.Destroy(pouch);
            }

            _spawnedPouches.Clear();
            _pouches.Clear();
            _handledSpawns.Clear();
            if (_nursery != null)
                UnityEngine.Object.Destroy(_nursery);
            _nursery = null;
        }

        /// <summary>Beside the corpse, so both stay clickable. Falls back to the corpse, which was reachable by definition.</summary>
        private static Vector3 FindDropSpot(Vector3 death, string spawnId)
        {
            if (AstarPath.active == null)
                return death;

            float start = (StableHash(spawnId) & 0xFF) / 255f * Mathf.PI * 2f;
            foreach (float radius in DropRadii)
            {
                for (int i = 0; i < 8; i++)
                {
                    float angle = start + i * Mathf.PI / 4f;
                    Vector3 spot = death + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                    if (Core.isPointWalkable(spot)
                        && Core.canSpawnHere(spot, 15f)
                        && Core.canWalkFromTo(death, spot)
                        && !Physics.Linecast(death, spot, WallMask, QueryTriggerInteraction.Ignore))
                        return spot;
                }
            }

            return death;
        }

        /// <summary>string.GetHashCode differs between runtimes; loot has to follow from the seed alone.</summary>
        internal static int StableHash(string text)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char c in text)
                    hash = (hash ^ c) * 16777619;
                return hash;
            }
        }
    }
}
