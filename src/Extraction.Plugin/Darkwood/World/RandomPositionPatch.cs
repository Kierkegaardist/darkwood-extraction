using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>
    /// The game looks for a place in the open around a character by calling itself with a smaller circle until one is found.
    /// Well inside a house there is none, and it ran out of stack, which closed the game. This one gives up and takes the last place.
    /// </summary>
    [HarmonyPatch(typeof(Core), "randomPosAround", new[] { typeof(Vector3), typeof(float), typeof(float), typeof(bool), typeof(bool) })]
    internal static class RandomPositionPatch
    {
        private const int MaxTries = 60;
        private const int OutdoorMask = 2;

        [HarmonyPrefix]
        private static bool Prefix(Vector3 pos, float minRadius, float maxRadius, bool canBeInside, bool mustBeInsideGraph, ref Vector3 __result)
        {
            if (canBeInside)
                return true;
            Vector3 found = pos;
            for (int i = 0; i < MaxTries; i++)
            {
                found = pos + Core.RandomOnUnitCircle3(Random.Range(minRadius, maxRadius), 0f);
                if (!Physics.Raycast(new Ray(found, Vector3.down), 200f, OutdoorMask))
                    break;
                minRadius *= 0.9f;
                maxRadius *= 0.9f;
            }

            __result = found;
            if (mustBeInsideGraph && AstarPath.active != null)
            {
                var node = AstarPath.active.GetNearest(found, Singleton<Controller>.Instance.pathNoneConstraint).node;
                if (node != null)
                    __result = (Vector3)node.position;
            }

            return false;
        }
    }
}
