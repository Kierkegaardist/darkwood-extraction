using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Darkwood.SaveIsolation
{
    /// <summary>
    /// Blocks native save writes whenever <see cref="SaveIsolationState.WritesBlocked"/> is set. It has its own
    /// Harmony id, is installed before the redirects and is never removed, so a failure in the redirect patches
    /// cannot leave the game writing to unverified paths.
    /// </summary>
    internal static class EmergencyWriteGuard
    {
        internal const string HarmonyId = "com.darkwood.extraction.emergencywriteguard";

        private static readonly HashSet<string> Logged = new HashSet<string>();

        /// <summary>True only when every native disk mutator is covered.</summary>
        internal static bool Installed { get; private set; }

        internal static bool Install()
        {
            var harmony = new Harmony(HarmonyId);
            var failed = new List<string>();

            // Save() must still run so that it raises onSaved; dontSave makes it return before any file access.
            TryPatch(harmony, "Save", nameof(SavePrefix), failed);
            foreach (var name in SaveIsolationPatches.WriteMethodNames.Concat(new[] { "MoveDirectoriesToNewVersion" }))
                TryPatch(harmony, name, nameof(MutatorPrefix), failed);

            Installed = failed.Count == 0;
            PluginServices.Diagnostics?.RecordCheck("save-isolation", "emergency write guard", Installed,
                Installed ? HarmonyId : "not covered: " + string.Join("; ", failed.ToArray()));
            return Installed;
        }

        private static void TryPatch(Harmony harmony, string methodName, string prefixName, List<string> failed)
        {
            try
            {
                var target = AccessTools.Method(typeof(SaveManager), methodName);
                if (target == null)
                    throw new MissingMethodException("SaveManager", methodName);
                harmony.Patch(target, new HarmonyMethod(AccessTools.Method(typeof(EmergencyWriteGuard), prefixName)));
            }
            catch (Exception ex)
            {
                failed.Add(methodName + " (" + ex.Message + ")");
            }
        }

        private static void SavePrefix(SaveManager __instance)
        {
            if (SaveIsolationState.WritesBlocked)
                __instance.dontSave = true;
        }

        private static bool MutatorPrefix(MethodBase __originalMethod)
        {
            if (!SaveIsolationState.WritesBlocked)
                return true;
            if (Logged.Add(__originalMethod.Name))
                PluginServices.Diagnostics?.LogWarning(
                    "[SaveIsolation] Emergency guard blocks SaveManager." + __originalMethod.Name + ".");
            return false;
        }
    }
}
