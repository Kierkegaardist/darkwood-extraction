using System;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Presentation
{
    internal static class MainMenuHooks
    {
        internal static void ShowOnTitle(MainMenu menu, string note)
        {
            // MainMenu doubles as the in-game pause menu; the dossier belongs to the title only.
            if (PluginServices.Presentation == null || ExtractionMainMenuOverlay.IsPauseMenu(menu))
                return;
            try
            {
                PluginServices.Presentation.ShowMainMenuOverlay(PluginServices.SaveIsolationVerified, note);
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[MainMenu] Overlay failed: " + ex);
            }
        }
    }

    [HarmonyPatch(typeof(MainMenu), "Start", new Type[0])]
    internal static class MainMenuStartPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            MainMenuHooks.ShowOnTitle(__instance, null);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "open", new[] { typeof(bool) })]
    internal static class MainMenuOpenPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            MainMenuHooks.ShowOnTitle(__instance, null);
        }
    }

    [HarmonyPatch(typeof(MainMenu), "displayProfilesMenu", new Type[0])]
    internal static class MainMenuProfilesPatch
    {
        private static bool Prefix(MainMenu __instance)
        {
            // Without a dossier to fall back on, blocking would leave a dead title screen.
            if (PluginServices.Presentation == null)
                return true;

            // Callers hide the title page first, so put it back instead of leaving a blank screen.
            if (__instance.profilesMenu != null)
                __instance.profilesMenu.SetActive(false);
            if (__instance.gameProfileAdvanced != null)
                __instance.gameProfileAdvanced.SetActive(false);
            if (__instance.newVerBox != null)
                __instance.newVerBox.SetActive(false);
            if (__instance.Menu0 != null)
                __instance.Menu0.SetActive(true);
            MainMenuHooks.ShowOnTitle(__instance, "VANILLA PROFILES ARE SEALED WHILE EXTRACTION IS INSTALLED. DISABLE THE PLUGIN TO PLAY THEM.");
            return false;
        }
    }
}
