using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Raid
{
    using InventoryRandom = global::InventoryRandom;

    /// <summary>
    /// randomize() calls spawnItems() itself, and Location.assignDifficulty calls spawnItems() directly.
    /// Whichever postfix runs first fills the container; LootPopulatedMarker makes the other a no-op.
    /// </summary>
    [HarmonyPatch(typeof(InventoryRandom), "randomize", new[] { typeof(bool) })]
    internal static class InventoryRandomRandomizePatch
    {
        private static void Postfix(InventoryRandom __instance)
        {
            LootPatchHelper.Populate(__instance);
        }
    }

    [HarmonyPatch(typeof(InventoryRandom), "spawnItems", new[] { typeof(bool) })]
    internal static class InventoryRandomSpawnItemsPatch
    {
        private static void Postfix(InventoryRandom __instance)
        {
            LootPatchHelper.Populate(__instance);
        }
    }

    internal static class LootPatchHelper
    {
        public static void Populate(InventoryRandom instance)
        {
            if (PluginServices.IsInExtractionRun && PluginServices.LootService != null)
                PluginServices.LootService.PopulateContainer(instance);
        }
    }
}
