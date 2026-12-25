using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Darkwood.SaveIsolation
{
    /// <summary>
    /// Installs the save redirection. The container itself carries no [HarmonyPatch], and every nested patch
    /// class is listed in PatchTypes so the plugin's general patch pass can skip it.
    /// </summary>
    public static class SaveIsolationPatches
    {
        public const string HarmonyId = "com.darkwood.extraction.saveisolation";

        public static readonly Type[] PatchTypes =
        {
            typeof(BaseSaveDirectoryPatch),
            typeof(OldSaveDirectoryPatch),
            typeof(MoveDirectoriesPatch),
            typeof(AwakePatch),
            typeof(UpdateFilePathsPatch),
            typeof(SavePolicyPatch),
            typeof(WriteGuardPatch)
        };

        /// <summary>SaveManager methods that write, move or delete files and are not covered by dontSave.</summary>
        internal static readonly string[] WriteMethodNames =
        {
            "CreateDirectories", "saveProfilesFile", "saveChapterSave", "saveEmptyChapterSave",
            "saveStatic", "BackupOldVersionFiles", "backupFile", "copyFile", "deleteSave", "deleteSaves",
            "replaceLocalProfilesFile", "decryptSaves", "encryptDecryptedSaves"
        };

        public static bool IsIsolationPatchType(Type type)
        {
            return type != null && Array.IndexOf(PatchTypes, type) >= 0;
        }

        /// <summary>Installs and verifies every patch. A failure trips the kill switch and returns false.</summary>
        public static bool Install(Harmony harmony)
        {
            try
            {
                var targets = RequiredTargets();
                var missing = targets.Where(t => t.Value == null).Select(t => t.Key).ToArray();
                if (missing.Length > 0)
                    throw new MissingMethodException("SaveManager targets missing: " + string.Join(", ", missing));

                foreach (var type in PatchTypes)
                    harmony.CreateClassProcessor(type).Patch();

                foreach (var target in targets)
                {
                    var info = Harmony.GetPatchInfo(target.Value);
                    var owned = info != null && info.Owners.Contains(HarmonyId);
                    PluginServices.Diagnostics?.RecordCheck("save-isolation", "patched " + target.Key, owned, HarmonyId);
                    if (!owned)
                        throw new InvalidOperationException("Harmony did not patch " + target.Key);
                }

                return true;
            }
            catch (Exception ex)
            {
                SaveIsolationState.TripKillSwitch("Patch installation failed: " + ex.Message);
                // Nothing is unpatched: that would hand the game back unguarded writes. Whatever was redirected
                // stays redirected, and EmergencyWriteGuard blocks the rest.
                return false;
            }
        }

        private static Dictionary<string, MethodBase> RequiredTargets()
        {
            var type = typeof(SaveManager);
            var targets = new Dictionary<string, MethodBase>
            {
                { "get_baseSaveDirectory", AccessTools.PropertyGetter(type, "baseSaveDirectory") },
                { "get_oldSaveDirectory", AccessTools.PropertyGetter(type, "oldSaveDirectory") },
                { "MoveDirectoriesToNewVersion", AccessTools.Method(type, "MoveDirectoriesToNewVersion", Type.EmptyTypes) },
                { "Awake", AccessTools.Method(type, "Awake", Type.EmptyTypes) },
                { "updateFilePaths", AccessTools.Method(type, "updateFilePaths", Type.EmptyTypes) },
                { "Save", AccessTools.Method(type, "Save") }
            };
            foreach (var name in WriteMethodNames)
                targets[name] = AccessTools.Method(type, name);
            return targets;
        }

        private static void VerifyPath(string label, string path, List<string> leaks)
        {
            if (!SaveIsolationState.IsPathInsideExtractionRoot(path))
                leaks.Add(label + " -> '" + path + "'");
        }

        /// <summary>
        /// Resolves and checks a SaveManager's paths before it touches the disk. playerStateFile is a plain field
        /// that only updateFilePaths() fills in, so it is refreshed first.
        /// </summary>
        private static void ValidateBeforeDiskAccess(SaveManager manager)
        {
            if (manager == null || SaveIsolationState.KillSwitchTripped)
                return;
            try
            {
                manager.updateFilePaths();
                VerifyAllPaths(manager);
            }
            catch (Exception ex)
            {
                SaveIsolationState.TripKillSwitch("Path verification threw: " + ex.Message);
            }
        }

        /// <summary>Checks the live SaveManager right now and returns whether isolation still holds.</summary>
        internal static bool RevalidateLive()
        {
            ValidateBeforeDiskAccess(Singleton<SaveManager>.Instance);
            return SaveIsolationState.IsHealthy;
        }

        private static bool VerifyAllPaths(SaveManager manager)
        {
            var leaks = new List<string>();
            VerifyPath("baseSaveDirectory", manager.baseSaveDirectory, leaks);
            VerifyPath("oldSaveDirectory", manager.oldSaveDirectory, leaks);
            VerifyPath("localProfilesFile", manager.localProfilesFile, leaks);
            VerifyPath("playerStateFile", manager.playerStateFile, leaks);

            var profilesGetter = AccessTools.PropertyGetter(typeof(SaveManager), "profilesFile");
            if (profilesGetter == null)
                leaks.Add("profilesFile getter missing");
            else
                VerifyPath("profilesFile", profilesGetter.Invoke(manager, null) as string, leaks);

            // These are empty strings until a profile is selected.
            if (Core.currentProfile != null)
            {
                VerifyPath("dynamicFile", manager.dynamicFile, leaks);
                VerifyPath("staticFile", manager.staticFile, leaks);
                VerifyPath("localDynamicFile", manager.localDynamicFile, leaks);
                VerifyPath("localStaticFile", manager.localStaticFile, leaks);
                VerifyPath("localChapterSaveFile", manager.localChapterSaveFile, leaks);
            }

            if (leaks.Count == 0)
            {
                SaveIsolationState.MarkLivePathsValidated();
                return true;
            }

            SaveIsolationState.TripKillSwitch("Native save path leaked: " + string.Join("; ", leaks.ToArray()));
            return false;
        }

        [HarmonyPatch(typeof(SaveManager), "baseSaveDirectory", MethodType.Getter)]
        internal static class BaseSaveDirectoryPatch
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(ref string __result)
            {
                SaveIsolationState.MarkSavePathRead();
                __result = SaveIsolationState.NativeRoot;
                return false;
            }
        }

        [HarmonyPatch(typeof(SaveManager), "oldSaveDirectory", MethodType.Getter)]
        internal static class OldSaveDirectoryPatch
        {
            [HarmonyPriority(Priority.First)]
            private static bool Prefix(ref string __result)
            {
                SaveIsolationState.MarkSavePathRead();
                __result = SaveIsolationState.NativeRoot;
                return false;
            }
        }

        [HarmonyPatch(typeof(SaveManager), "MoveDirectoriesToNewVersion", new Type[0])]
        internal static class MoveDirectoriesPatch
        {
            private static bool Prefix()
            {
                PluginServices.Diagnostics?.LogInfo("[SaveIsolation] Skipped vanilla legacy save migration.");
                return false;
            }
        }

        [HarmonyPatch(typeof(SaveManager), "Awake", new Type[0])]
        internal static class AwakePatch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(SaveManager __instance)
            {
                SaveIsolationState.MarkSaveManagerObserved();
                try
                {
                    if (SaveIsolationState.InitializeEarly()
                        && !SaveIsolationState.IsPathInsideExtractionRoot(__instance.baseSaveDirectory))
                    {
                        SaveIsolationState.TripKillSwitch(
                            "baseSaveDirectory is not redirected: " + __instance.baseSaveDirectory);
                    }
                }
                catch (Exception ex)
                {
                    SaveIsolationState.TripKillSwitch("SaveManager.Awake check failed: " + ex.Message);
                }

                SaveIsolationState.ApplyWritePolicy(__instance);
            }

            private static void Postfix(SaveManager __instance)
            {
                // Awake does not always reach updateFilePaths(), so do not rely on that patch alone.
                ValidateBeforeDiskAccess(__instance);
                SaveIsolationState.ApplyWritePolicy(__instance);
            }
        }

        [HarmonyPatch(typeof(SaveManager), "updateFilePaths", new Type[0])]
        internal static class UpdateFilePathsPatch
        {
            private static void Postfix(SaveManager __instance)
            {
                try
                {
                    VerifyAllPaths(__instance);
                }
                catch (Exception ex)
                {
                    SaveIsolationState.TripKillSwitch("Path verification threw: " + ex.Message);
                }
            }
        }

        /// <summary>Checks the paths and re-asserts dontSave right before every native save; the original still raises onSaved.</summary>
        [HarmonyPatch(typeof(SaveManager), "Save")]
        internal static class SavePolicyPatch
        {
            private static void Prefix(SaveManager __instance)
            {
                ValidateBeforeDiskAccess(__instance);
                SaveIsolationState.ApplyWritePolicy(__instance);
            }
        }

        /// <summary>dontSave does not cover these file operations, so each one is checked, and blocked if necessary.</summary>
        [HarmonyPatch]
        internal static class WriteGuardPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                return WriteMethodNames.Select(n => (MethodBase)AccessTools.Method(typeof(SaveManager), n));
            }

            private static bool Prefix(SaveManager __instance, MethodBase __originalMethod)
            {
                ValidateBeforeDiskAccess(__instance);
                if (!SaveIsolationState.WritesBlocked)
                    return true;
                PluginServices.Diagnostics?.LogWarning(
                    "[SaveIsolation] Blocked SaveManager." + __originalMethod.Name + ".");
                return false;
            }
        }
    }
}
