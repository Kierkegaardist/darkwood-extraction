using System;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>Keeps vanilla story transitions from pulling the player out of an extraction session.</summary>
    public static class TransitionContainmentPatches
    {
        private const float MessageSeconds = 4f;

        private static void Report(string what)
        {
            PluginServices.Diagnostics?.LogInfo("[Containment] Blocked " + what + ".");
        }

        [HarmonyPatch(typeof(Controller), "generateChapter", new[] { typeof(int), typeof(bool), typeof(bool) })]
        internal static class GenerateChapterPatch
        {
            private static bool Prefix(int _chapterId)
            {
                if (!PluginServices.IsInExtractionMode)
                    return true;
                var session = DarkwoodWorldSession.Active;
                if (session != null && session.IsLoading)
                    return true;
                Report("chapter transition to " + _chapterId);
                return false;
            }
        }

        [HarmonyPatch(typeof(OutsideLocations), "transportToLocation", new[] { typeof(string), typeof(bool) })]
        internal static class TransportPatch
        {
            private static bool Prefix(string locationName)
            {
                if (!PluginServices.IsInExtractionMode)
                    return true;
                Report("transport to " + locationName);
                RestorePlayerControl();
                return false;
            }

            /// <summary>prepareLocation() blacks out the screen and forbids inputs before it calls transportToLocation().</summary>
            private static void RestorePlayerControl()
            {
                try
                {
                    var player = Player.Instance;
                    if (player == null)
                        return;

                    var phase = PluginServices.Coordinator?.Phase;
                    if (phase != Domain.Raids.SessionPhase.InRaid && phase != Domain.Raids.SessionPhase.Hideout)
                        return;

                    if (Singleton<WorldGrid>.Instance != null)
                        Singleton<WorldGrid>.Instance.refreshPosition(player.transform.position, true, true);
                    if (Singleton<UI>.Instance != null)
                    {
                        var clear = new UnityEngine.Color(0f, 0f, 0f, 0f);
                        Singleton<UI>.Instance.loadingScreen.SetActive(false);
                        Singleton<UI>.Instance.tweenBlackScreen(clear, 0.5f);
                        Singleton<UI>.Instance.tweenBlackScreenTop(clear, 0.5f);
                    }
                    var dreams = Singleton<Dreams>.Instance;
                    if (dreams != null)
                    {
                        dreams.dreamPrepared = false;
                        dreams.wantToDream = false;
                    }
                    if (Singleton<OutsideLocations>.Instance != null)
                        Singleton<OutsideLocations>.Instance.loading = false;
                    AudioController.UnpauseAll(1f);
                    Core.showGameCursor();
                    if (player.alive && !player.dying)
                        Core.forbidInputs = false;

                    Core.displayMessage("...no signal past this point. Stay in the sector.", player.transform, MessageSeconds);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogWarning("[Containment] Could not restore control: " + ex.Message);
                }
            }
        }

        [HarmonyPatch(typeof(Dreams), "startDreaming", new Type[0])]
        internal static class StartDreamingPatch
        {
            private static bool Prefix()
            {
                if (!PluginServices.IsInExtractionMode)
                    return true;
                Report("dream");
                return false;
            }
        }

        [HarmonyPatch(typeof(Controller), "useTimeSkip", new Type[0])]
        internal static class UseTimeSkipPatch
        {
            private static bool Prefix()
            {
                if (!PluginServices.IsInExtractionMode)
                    return true;
                Report("time skip");
                return false;
            }
        }
    }
}
