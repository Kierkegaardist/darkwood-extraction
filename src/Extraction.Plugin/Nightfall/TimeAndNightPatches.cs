using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Nightfall
{
    using CamMain = global::CamMain;
    using CharacterSpawner = global::CharacterSpawner;
    using Controller = global::Controller;

    /// <summary>Tells the raid clock about native time refreshes it did not start itself.</summary>
    [HarmonyPatch(typeof(Controller), "refreshTime", new[] { typeof(bool) })]
    internal static class ControllerRefreshTimePatch
    {
        private static void Postfix(Controller __instance)
        {
            if (PluginServices.IsInExtractionRun)
                PluginServices.RaidClock?.OnNativeRefreshTime(__instance.CurrentTime, (int)__instance.nightTime);
        }
    }

    /// <summary>Darkwood rebuilds the ambient curve at nightfall, among others, so the raid's tint has to follow each time.</summary>
    [HarmonyPatch(typeof(CamMain), "setAmbientColors", new System.Type[0])]
    internal static class CamMainSetAmbientColorsPatch
    {
        private static void Postfix(CamMain __instance)
        {
            if (PluginServices.IsInExtractionRun)
                RaidAtmosphereController.TintAmbientColors(__instance);
        }
    }

    /// <summary>The vanilla spawner only works around hideouts; NightfallDirector replaces it during raids.</summary>
    [HarmonyPatch(typeof(CharacterSpawner), "spawnNightChar", new System.Type[0])]
    internal static class CharacterSpawnerSpawnNightCharPatch
    {
        private static bool Prefix()
        {
            return !PluginServices.IsInExtractionRun;
        }
    }
}
