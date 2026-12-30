using System;
using System.Collections;
using System.Diagnostics;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    using Core = global::Core;
    using Dreams = global::Dreams;
    using Location = global::Location;
    using OutsideLocations = global::OutsideLocations;
    using Player = global::Player;
    using SaveableObject = global::SaveableObject;

    /// <summary>
    /// Darkwood wakes a landmark over 30 frames with the same number of objects in each. Some objects take over 10 ms, a
    /// humming mushroom for one, and several of them in one frame are a hitch. In a raid a frame also ends when its time is up.
    /// </summary>
    [HarmonyPatch(typeof(Location), "activateOverTime")]
    internal static class LandmarkWakePatch
    {
        private const int Frames = 30;
        private const double MillisecondsPerFrame = 4.0;

        private static readonly Action<Location, bool> OnActivated =
            AccessTools.MethodDelegate<Action<Location, bool>>(AccessTools.Method(typeof(Location), "OnActivated", new[] { typeof(bool) }));

        [HarmonyPrefix]
        private static bool Prefix(Location __instance, bool active, bool runEnterEvents, ref IEnumerator __result)
        {
            if (!PluginServices.IsInExtractionRun || OnActivated == null)
                return true;
            __result = Wake(__instance, active, runEnterEvents);
            return false;
        }

        /// <summary>Everything but the pace is as in the game's own version.</summary>
        private static IEnumerator Wake(Location location, bool active, bool runEnterEvents)
        {
            if (active)
                location.activatingOverTime = true;
            location.activateCharacters(active);
            yield return 0;
            yield return 0;
            bool atOnce = Core.loadingGame || location.isOutsideLocation || Singleton<Dreams>.Instance.dreamPrepared || Player.Instance.endingSleep
                || Singleton<OutsideLocations>.Instance.returningToWorld || Player.Instance.firstPlay || !Player.Instance.alive;
            int perFrame = atOnce ? int.MaxValue : location.objects.Count / Frames + 1;
            int done = 0;
            Stopwatch watch = Stopwatch.StartNew();
            for (int i = 0; i < location.objects.Count; i++)
            {
                GameObject one = location.objects[i];
                if (one != null)
                {
                    SaveableObject saveable = one.GetComponent<SaveableObject>();
                    one.SetActive(active);
                    if (saveable != null)
                        saveable.Active = active;
                }

                if (++done < perFrame && (atOnce || watch.Elapsed.TotalMilliseconds < MillisecondsPerFrame))
                    continue;
                yield return 0;
                done = 0;
                watch.Restart();
            }

            yield return 0;
            if (active)
            {
                location.finishedLoading = true;
                OnActivated(location, runEnterEvents);
            }
            else
            {
                location.finishedLoading = false;
            }

            location.activatingOverTime = false;
        }
    }
}
