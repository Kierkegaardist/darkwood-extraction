using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Plugin.Hideout;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Core = global::Core;
    using Item = global::Item;
    using Map = global::Map;
    using MapElement = global::MapElement;
    using Player = global::Player;

    /// <summary>
    /// Several Darkwood helpers (Core.getWalkablePointAround and friends) draw from UnityEngine.Random.
    /// This scope seeds it for repeatable results and restores the previous stream afterwards.
    /// </summary>
    internal struct UnityRandomScope : IDisposable
    {
        private readonly UnityEngine.Random.State _previous;

        public UnityRandomScope(int seed)
        {
            _previous = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
        }

        public void Dispose()
        {
            UnityEngine.Random.state = _previous;
        }
    }

    internal static class RaidWorldUtil
    {
        private const float InteractionRadius = 45f;

        public static bool TryGetPlayerPosition(out Vector3 position)
        {
            position = Vector3.zero;
            Player player = Player.Instance;
            if (player == null)
                return false;
            position = player.transform.position;
            return true;
        }

        public static bool IsPlayerAlive()
        {
            Player player = Player.Instance;
            return player != null && player.alive && !player.dying;
        }

        /// <summary>
        /// True where the mod may place enemies, exits and caches: inside the sector and outside every sealed or
        /// hidden location. Walkability is a separate check.
        /// </summary>
        internal static bool IsValidSpawnPosition(ISectorContainment sector, float x, float z, float margin = 0f)
        {
            if (sector == null)
                return false;
            BiomeRaidSector biome = sector as BiomeRaidSector;
            return biome != null ? biome.IsPointValidSpawn(x, z, margin) : sector.IsPointInSector(x, z, margin);
        }

        public static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Compass bearing: 0 = north (+Z, top of the map), 90 = east (+X).</summary>
        public static float Bearing(Vector3 from, Vector3 to)
        {
            float degrees = Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;
            return degrees < 0f ? degrees + 360f : degrees;
        }

        /// <summary>The words above an open container. The game leaves a placeholder there when it does not know the thing.</summary>
        public static void Caption(global::Inventory inventory, string words)
        {
            if (inventory == null || inventory.thisLabel == null || inventory.thisLabel.leftText == null)
                return;
            inventory.thisLabel.leftText.text = words;
            inventory.thisLabel.leftText.Commit();
        }

        /// <summary>Shows a short line over the player, the way Darkwood shows its own thoughts.</summary>
        public static void Say(string message, float longevity = 4f)
        {
            try
            {
                Player player = Player.Instance;
                if (player != null && !string.IsNullOrEmpty(message))
                    Core.displayMessage(message, player.transform, longevity);
            }
            catch (Exception)
            {
                // Purely cosmetic; the HUD carries the same information.
            }
        }

        /// <summary>Plays the first audio id that exists. Returns null when none does.</summary>
        public static AudioObject PlayFirstValid(Vector3 position, float volume, params string[] audioIds)
        {
            try
            {
                foreach (string id in audioIds)
                {
                    if (AudioController.IsValidAudioID(id))
                        return AudioController.Play(id, position, null, volume);
                }
            }
            catch (Exception)
            {
                // Audio is optional.
            }

            return null;
        }

        public static GameObject SpawnPrefab(string resourcePath, Vector3 position, string fallbackName, Vector3 fallbackSize, out bool usedFallback)
        {
            UnityEngine.Object prefab = Resources.Load(resourcePath);
            if (prefab is GameObject)
            {
                usedFallback = false;
                return Core.AddPrefab(prefab, position, Quaternion.Euler(90f, 0f, 0f), null, true);
            }

            usedFallback = true;
            GameObject primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
            primitive.name = fallbackName;
            primitive.transform.position = position;
            primitive.transform.localScale = fallbackSize;
            return primitive;
        }

        /// <summary>Null when he is dead or has no maximum yet.</summary>
        public static float? HealthShareOf(Player player)
        {
            return player != null && player.alive && player.maxHealth > 0f && player.health > 0f
                ? Domain.Services.HealthPolicy.Clamp(player.health / player.maxHealth)
                : (float?)null;
        }

        /// <summary>Makes an object selectable with the cursor and tags it for the mod's interaction hook.</summary>
        public static ExtractionInteractable MakeInteractable(
            GameObject go,
            string displayName,
            Domain.Raids.InteractionKind kind,
            string targetId,
            long sessionGenerationId,
            string prompt)
        {
            // On a person: without a body of its own the pointer finds the body of the man and nothing to click on.
            if (go.GetComponent<Rigidbody>() == null && go.GetComponentInParent<Rigidbody>() != null)
                go.AddComponent<Rigidbody>().isKinematic = true;
            ExtractionInteractable interactable = ExtractionInteractable.EnsureSelectableProxy(
                go, kind, targetId, sessionGenerationId.ToString(System.Globalization.CultureInfo.InvariantCulture), prompt, InteractionRadius);

            // Keep the native item inert: no on/off switch, no fire, no lock between the player and the mod's hook.
            Item item = go.GetComponent<Item>();
            item.name = displayName;
            item.switchable = false;
            item.burnable = false;
            item.destroyToAccessInventory = false;
            item.disarmTime = 0f;
            return interactable;
        }

        /// <summary>
        /// Pins an object on the native map. Map.initialize has already run once the world exists, so
        /// MapElement.Start would queue the pin and never show it; initialize() registers it directly.
        /// The pin sits on a child so it does not pick up the host's sprite name. The icon is one of the map's own,
        /// without its "_M"; without one, or with an unknown one, it is a plain ring.
        /// </summary>
        public static MapElement AddMapPin(GameObject host, string label, string icon = null)
        {
            if (Singleton<Map>.Instance == null)
                return null;

            GameObject pin = new GameObject("ExtractionMapPin");
            pin.transform.SetParent(host.transform, true);
            pin.transform.position = host.transform.position;

            MapElement element = pin.AddComponent<MapElement>();
            element.dontInitialize = true;
            element.nameOverride = label;
            element.spriteOverride = icon;
            element.alwaysAssignToWorldMap = true;
            element.selectable = true;
            element.isOnMap = true;
            element.yOffset = 12f;
            element.initialize();
            return element;
        }

        public static void RemoveMapPin(MapElement element)
        {
            if (!ReferenceEquals(element, null) && Singleton<Map>.Instance != null)
                Singleton<Map>.Instance.removeElement(element);
        }

        public static void Shuffle<T>(IList<T> list, System.Random rng)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                T swap = list[i];
                list[i] = list[j];
                list[j] = swap;
            }
        }

        public static float Range(System.Random rng, float min, float max)
        {
            return min + (float)rng.NextDouble() * (max - min);
        }
    }
}
