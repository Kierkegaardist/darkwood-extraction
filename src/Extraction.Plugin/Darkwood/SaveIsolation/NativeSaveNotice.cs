using System;
using DarkwoodExtraction.Plugin.Runtime;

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
}
