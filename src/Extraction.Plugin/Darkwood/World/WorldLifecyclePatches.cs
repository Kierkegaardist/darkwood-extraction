using System;
using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>Feeds native world-generation milestones to the active session's readiness barrier.</summary>
    public static class WorldLifecyclePatches
    {
        private static DarkwoodWorldSession LoadingSession
        {
            get
            {
                var session = DarkwoodWorldSession.Active;
                return session != null && session.IsLoadingChapter ? session : null;
            }
        }

        [HarmonyPatch(typeof(WorldGenerator), "generateWorld", new Type[0])]
        internal static class GenerateWorldPatch
        {
            /// <summary>Skips native generation when an enabled custom layout cannot be used, so the raid load fails.</summary>
            private static bool Prefix(WorldGenerator __instance)
            {
                var session = LoadingSession;
                if (session == null)
                    return true;
                SaveIsolationState.ApplyWritePolicy(Singleton<SaveManager>.Instance);
                session.MarkWorldGenerationStarted();
                PluginServices.Diagnostics?.LogInfo("[World] World generation started.");

                var raid = session.PendingRaid;
                if (raid == null || raid.MapLayout == null || !raid.MapLayout.Enabled)
                    return true;
                if (PluginServices.WorldLayout != null
                    && PluginServices.WorldLayout.TryPrepareCustomWorldGeneration(__instance, raid, session.WorldSeed))
                    return true;

                session.FailWorldGeneration("Custom map layout failed for " + raid.DisplayName + ".");
                return false;
            }
        }

        [HarmonyPatch(typeof(WorldGenerator), "onFinished", new Type[0])]
        internal static class OnFinishedPatch
        {
            private static void Postfix()
            {
                LoadingSession?.MarkWorldGenerationFinished();
            }
        }

        /// <summary>After generation the native game stays black for 2.5 + 4 + 3 s, for a chapter title that raids do not show.</summary>
        [HarmonyPatch(typeof(Controller), "coInvoke", new[] { typeof(Action), typeof(float), typeof(bool) })]
        internal static class ChapterTitleWaitPatch
        {
            private static void Prefix(ref float t, bool timeScaleDependent)
            {
                if (timeScaleDependent || t != 2.5f && t != 4f && t != 3f)
                    return;
                var session = LoadingSession;
                if (session != null && session.AwaitsActivation)
                    t = 0f;
            }
        }

        [HarmonyPatch(typeof(WorldGenerator), "activatePlayer", new Type[0])]
        internal static class ActivatePlayerPatch
        {
            private static void Prefix()
            {
                // The native method returns early unless inputs are forbidden, which would leave time frozen.
                if (LoadingSession == null)
                    return;
                Core.cantChangeForbidInputs = false;
                Core.forbidInputs = true;
            }

            private static void Postfix()
            {
                var session = LoadingSession;
                if (session == null)
                    return;
                session.MarkPlayerActivated();
                // From here the native game has given the player control, long before the raid is set up.
                (PluginServices.Coordinator as RaidCoordinator)?.HoldPlayerForDeployment();
            }
        }

        [HarmonyPatch(typeof(Core), "returnToMainMenu", new Type[0])]
        internal static class ReturnToMainMenuPatch
        {
            private static bool Prefix()
            {
                var coordinator = PluginServices.Coordinator as RaidCoordinator;
                return coordinator == null || coordinator.HandleNativeReturnToMainMenu();
            }
        }
    }
}
