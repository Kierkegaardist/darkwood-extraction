using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Runtime
{
    /// <summary>
    /// Keeps the native death animation but replaces everything after it: no respawn, dropped body,
    /// skill penalty, skipped day or autosave.
    /// </summary>
    public static class DeathInterceptionPatches
    {
        private const float MinimumFadeSeconds = 0.25f;

        private static float _fatalHitAt;
        private static long _fatalHitGeneration = -1;

        [HarmonyPatch(typeof(Player), "die", new Type[0])]
        internal static class DiePatch
        {
            private static void Postfix(Player __instance)
            {
                if (__instance == null || __instance != Player.Instance)
                    return;
                var coordinator = PluginServices.Coordinator;
                if (coordinator == null || !PluginServices.SuppressNativeDeathConsequences)
                    return;

                if (_fatalHitGeneration != coordinator.SessionGenerationId)
                {
                    _fatalHitGeneration = coordinator.SessionGenerationId;
                    _fatalHitAt = Time.realtimeSinceStartup;
                }
                if (PluginServices.IsInExtractionRun || PluginServices.IsInSiege)
                    coordinator.NotifyPlayerDying(coordinator.SessionGenerationId);
            }
        }

        [HarmonyPatch(typeof(Player), "onDeath", new Type[0])]
        internal static class OnDeathPatch
        {
            private static bool Prefix(Player __instance, ref IEnumerator __result)
            {
                if (!PluginServices.SuppressNativeDeathConsequences)
                    return true;
                __result = HandleRaidDeath(__instance);
                return false;
            }
        }

        private static IEnumerator HandleRaidDeath(Player player)
        {
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                yield break;

            var generation = coordinator.SessionGenerationId;
            var delay = Mathf.Max(0f, PluginServices.Catalog.Balance.DeathSettlementDelaySeconds);
            var started = _fatalHitGeneration == generation ? _fatalHitAt : Time.realtimeSinceStartup;
            var remaining = Mathf.Max(0f, started + delay - Time.realtimeSinceStartup);

            // Same corpse state as the native handler; clearing "dying" stops it from being started again.
            player.torsoAnimator.Stop();
            player.alive = false;
            player.dying = false;
            if (Singleton<UI>.Instance != null)
            {
                Singleton<UI>.Instance.tweenBlackScreen(
                    new Color(0f, 0f, 0f, 1f), Mathf.Max(MinimumFadeSeconds, remaining));
            }

            while (Time.realtimeSinceStartup < started + delay)
                yield return null;

            // Raid and siege settle here. Without either the player died in the peaceful hideout, which the
            // coordinator reloads. Not conditional on the flags: they may change during the fade.
            coordinator.NotifyPlayerDeathReadyToSettle(generation);
        }
    }
}
