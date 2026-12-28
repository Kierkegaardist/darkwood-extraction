using System;
using System.Collections;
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
                    if (phase != Domain.Raids.SessionPhase.InRaid
                        && phase != Domain.Raids.SessionPhase.Hideout
                        && phase != Domain.Raids.SessionPhase.InSiege)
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

        /// <summary>Stands in for a blocked coroutine; StartCoroutine() must never be handed null.</summary>
        private static IEnumerator EmptyCoroutine()
        {
            yield break;
        }

        // Chapter titles. World generation shows these too, so they appear at every raid load.

        [HarmonyPatch(typeof(UI), "showChapter1Text", new Type[0])]
        internal static class ShowChapter1TextPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(UI), "showChapter2Text", new Type[0])]
        internal static class ShowChapter2TextPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(UI), "showPrologueText", new Type[0])]
        internal static class ShowPrologueTextPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(UI), "showEpilogueText", new Type[0])]
        internal static class ShowEpilogueTextPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        // Story monologues, area triggers and campaign barks.

        [HarmonyPatch(typeof(GameEvent), "fire", new[] { typeof(UnityEngine.GameObject) })]
        internal static class GameEventFirePatch
        {
            private static bool Prefix(GameEvent __instance, UnityEngine.GameObject thisGO, ref IEnumerator __result)
            {
                if (!PluginServices.IsInExtractionMode || __instance == null)
                    return true;

                if (PluginServices.IsInExtractionRun && thisGO != null
                    && Raid.NativeEncounterStripper.Current?.BlocksSpawn(thisGO.transform, __instance) == true)
                {
                    Report("native spawn at " + thisGO.name);
                    __result = EmptyCoroutine();
                    return false;
                }

                switch (__instance.type)
                {
                    case GameEvent.Type.displayMessage:
                    case GameEvent.Type.unlockAchievement:
                        break; // frequent and harmless, so not logged
                    case GameEvent.Type.openDialogue:
                    case GameEvent.Type.startDream:
                    case GameEvent.Type.endDream:
                        Report("story event " + __instance.type);
                        break;
                    case GameEvent.Type.transportPlayerToObject:
                        // It blacks out the screen and locks input before it moves the player. The hideout keeps its own.
                        if (!PluginServices.IsInExtractionRun)
                            return true;
                        Report("story event " + __instance.type);
                        break;
                    // transportToOutsideLocation must reach TransportPatch so RestorePlayerControl() clears any blackout/input lock.
                    default:
                        return true;
                }

                __result = EmptyCoroutine();
                return false;
            }
        }

        /// <summary>Not only events unlock them. What happens in here must not reach the player's Steam profile.</summary>
        [HarmonyPatch(typeof(Core), "unlockAchievement", new[] { typeof(string) })]
        internal static class UnlockAchievementPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(DisplayMessage), "init", new Type[0])]
        internal static class DisplayMessageInitPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(Examinable), "examine", new Type[0])]
        internal static class ExaminePatch
        {
            private static bool Prefix(Examinable __instance)
            {
                if (!PluginServices.IsInExtractionMode)
                    return true;
                // Item.activate() only examines until this is set, so without it the object could never be opened.
                __instance.examined = true;
                return false;
            }
        }

        [HarmonyPatch(typeof(QuestRandomizer), "onPlayerEnter", new Type[0])]
        internal static class QuestRandomizerEnterPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(QuestRandomizer), "checkContents", new Type[0])]
        internal static class QuestRandomizerCheckPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        [HarmonyPatch(typeof(Location), "spawnPorter", new Type[0])]
        internal static class SpawnPorterPatch
        {
            private static bool Prefix()
            {
                return !PluginServices.IsInExtractionMode;
            }
        }

        /// <summary>Drops only the vanilla nightfall barks; every other player message is gameplay feedback or ours.</summary>
        [HarmonyPatch(typeof(Player), "displayMessage", new[] { typeof(string), typeof(bool), typeof(bool) })]
        internal static class PlayerNightBarkPatch
        {
            private static bool Prefix(string __0, ref CharacterMessage __result)
            {
                if (!PluginServices.IsInExtractionMode || string.IsNullOrEmpty(__0))
                    return true;
                if (!IsText(__0, "Playermsg_nightComing") && !IsText(__0, "Playermsg_nightMustLightOven"))
                    return true;
                __result = null; // Controller.refreshTime() discards it
                return false;
            }

            /// <summary>Looked up on each call so that a language change needs no handling.</summary>
            private static bool IsText(string message, string key)
            {
                try
                {
                    return string.Equals(message, Language.Get(key, "UI"), StringComparison.Ordinal);
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }

        /// <summary>Per-chunk Biome clones have distinct object references; sync before WhereAmI checks so the biome banner never repeats at chunk seams.</summary>
        [HarmonyPatch(typeof(WhereAmI), "checkWhereAmI", new Type[0])]
        internal static class WhereAmIBiomeClonePatch
        {
            private static void Prefix(WhereAmI __instance)
            {
                if (!PluginServices.IsInExtractionRun || __instance == null || __instance.currentInfoBiome == null)
                    return;
                var player = Player.Instance;
                if (player == null || player._transform == null)
                    return;
                var chunk = WorldChunk.getChunkAtPos(player._transform.position, false);
                if (chunk != null && !chunk.isBorderChunk && chunk.biome != null
                    && chunk.biome != __instance.currentInfoBiome
                    && chunk.biome.type == __instance.currentInfoBiome.type)
                {
                    __instance.currentInfoBiome = chunk.biome;
                }
            }
        }
    }
}
