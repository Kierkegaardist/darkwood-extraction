using System;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Darkwood.SaveIsolation
{
    /// <summary>
    /// Tells the native UI about campaign saves. Native saves are blocked, so SaveManager.lastTimeSaved is never set
    /// and the exit box would show the time of day as the time since the last save. Writes nothing to disk.
    /// </summary>
    internal static class NativeSaveNotice
    {
        internal static void MarkSaved()
        {
            var saves = Singleton<SaveManager>.Instance;
            if (saves != null)
                saves.lastTimeSaved = DateTime.Now;
        }

        internal static void ShowIndicator()
        {
            var ui = Singleton<UI>.Instance;
            if (ui == null || ui.savingIndicator == null || Singleton<Controller>.Instance == null)
            {
                PluginServices.Diagnostics?.LogWarning("[SaveIsolation] The saving indicator is not available in this scene.");
                return;
            }
            ui.showSavingIndicator();
            if (!ui.savingIndicator.activeInHierarchy)
                PluginServices.Diagnostics?.LogWarning("[SaveIsolation] The game did not show its saving indicator.");
        }
    }

    /// <summary>Leaving a raid or siege abandons it, so the time since the last save says nothing there.</summary>
    [HarmonyPatch(typeof(MainMenu), nameof(MainMenu.confirmBoxDisplayLoseProgressText))]
    internal static class ExitBoxAbandonPatch
    {
        private static void Postfix(MainMenu __instance)
        {
            string label = Label(PluginServices.Coordinator?.Phase);
            var title = label == null || __instance.confirmBox == null ? null : __instance.confirmBox.transform.Find("Title");
            var text = title == null ? null : title.GetComponent<tk2dTextMesh>();
            if (text != null)
                text.text = label;
        }

        private static string Label(SessionPhase? phase)
        {
            switch (phase)
            {
                case SessionPhase.InRaid: return "RAID WILL BE ABANDONED";
                case SessionPhase.InSiege: return "SIEGE WILL BE ABANDONED";
                default: return null;
            }
        }
    }
}
