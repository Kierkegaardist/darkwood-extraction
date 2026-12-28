using System;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Raid
{
    using CharacterSpawnPoint = global::CharacterSpawnPoint;
    using HidingPlace = global::HidingPlace;

    /// <summary>Whatever the sweep has missed or could not see: no native spawn may bring back what was removed.</summary>
    internal static class NativeSpawnPatches
    {
        private static bool Allows(UnityEngine.Component source, global::CharacterType type)
        {
            NativeEncounterStripper stripper = NativeEncounterStripper.Current;
            return !PluginServices.IsInExtractionRun || stripper == null || source == null || !stripper.BlocksSpawn(source.transform, type);
        }

        [HarmonyPatch(typeof(CharacterSpawnPoint), "actuallySpawn", new Type[0])]
        internal static class SpawnPointPatch
        {
            private static bool Prefix(CharacterSpawnPoint __instance)
            {
                return Allows(__instance, __instance.type);
            }
        }

        [HarmonyPatch(typeof(HidingPlace), "OnEnable", new Type[0])]
        internal static class HidingPlacePatch
        {
            private static bool Prefix(HidingPlace __instance)
            {
                return Allows(__instance, __instance.characterType);
            }
        }
    }
}
