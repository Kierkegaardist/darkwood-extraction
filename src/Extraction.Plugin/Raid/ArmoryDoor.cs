using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Door = global::Door;
    using Locked = global::Locked;

    /// <summary>The steel door of a base's armory. Nothing but the chief's key opens it: no shoulder, no blow, no explosion.</summary>
    internal sealed class ArmoryDoor : MonoBehaviour
    {
        internal const string PrefabPath = "Prefabs/Tiles/Door/Door1_pancerne_01";
        internal const string KeyType = "dwx_armory";
        private const string Label = "ARMORY";

        internal Door Door { get; private set; }

        internal bool IsLocked
        {
            get
            {
                Locked locked = GetComponent<Locked>();
                return locked != null && locked.locked;
            }
        }

        internal static ArmoryDoor Fit(GameObject go)
        {
            Door door = go.GetComponent<Door>();
            // The game's own hangs half open, with events of the place it was made for.
            door.opened = false;
            door.rot = 0f;
            foreach (global::EventTriggers triggers in go.GetComponents<global::EventTriggers>())
                DestroyImmediate(triggers);
            foreach (global::GameEvents events in go.GetComponents<global::GameEvents>())
                DestroyImmediate(events);
            door.unbarricadable = true;
            door.lockMe(KeyType);
            // A new part starts with no texts at all.
            Locked locked = go.GetComponent<Locked>();
            locked.tryToOpenMessage = string.Empty;
            ArmoryDoor armory = go.AddComponent<ArmoryDoor>();
            armory.Door = door;
            return armory;
        }

        internal static bool Is(Component part)
        {
            return part != null && part.GetComponent<ArmoryDoor>() != null;
        }

        [HarmonyPatch(typeof(Door), "setName")]
        internal static class NamePatch
        {
            private static void Postfix(Door __instance)
            {
                if (Is(__instance))
                    __instance.name = Label;
            }
        }

        [HarmonyPatch(typeof(Door), "getHit")]
        internal static class HitPatch
        {
            private static bool Prefix(Door __instance, bool normalHit)
            {
                if (!Is(__instance))
                    return true;
                if (normalHit)
                    AudioController.Play("door_hit_metal", __instance.transform);
                return false;
            }
        }

        /// <summary>The game looks for a key in the journal, where this one never is.</summary>
        [HarmonyPatch(typeof(Locked), "tryToOpenWithKey")]
        internal static class KeyPatch
        {
            private static bool Prefix(Locked __instance, ref bool __result)
            {
                if (!Is(__instance))
                    return true;
                // False lets the player push the door open in the same go, if it is open now.
                __result = false;
                if ((PluginServices.Encounters as EncounterDirector)?.TryUnlockArmory() == true)
                {
                    __instance.unlock();
                    AudioController.Play("door_lockpick", __instance.transform);
                }

                return false;
            }
        }

        /// <summary>The director has said what is missing.</summary>
        [HarmonyPatch(typeof(Player), "tryToOpenLockedObject")]
        internal static class RefusalPatch
        {
            private static bool Prefix(Player __instance)
            {
                Door door = __instance != null ? Door.getDoorScript(__instance.selectedObject) : null;
                if (!Is(door))
                    return true;
                AudioController.Play("door_locked", door.transform);
                return false;
            }
        }
    }
}
