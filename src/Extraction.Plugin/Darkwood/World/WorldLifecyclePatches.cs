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
            private static void Prefix()
            {
                var session = LoadingSession;
                if (session == null)
                    return;
                SaveIsolationState.ApplyWritePolicy(Singleton<SaveManager>.Instance);
                session.MarkWorldGenerationStarted();
                PluginServices.Diagnostics?.LogInfo("[World] World generation started.");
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
