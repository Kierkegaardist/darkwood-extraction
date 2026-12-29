using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>A bear trap a boss has set. It is meant for the player and his men, nobody else sets it off.</summary>
    internal sealed class BossTrap : MonoBehaviour
    {
    }

    [HarmonyPatch(typeof(global::Trigger), "checkCollision", new[] { typeof(Collider) })]
    internal static class BearTrapPatch
    {
        private const string CaughtClip = "BeartrapStart";

        private static bool Prefix(global::Trigger __instance, Collider other)
        {
            if (!__instance.isBearTrap || other == null || __instance.GetComponent<BossTrap>() == null)
                return true;
            Character character = other.GetComponent<Character>();
            return character == null || TeamMate.Of(character) != null;
        }

        /// <summary>
        /// Pigs and others have no pictures for being caught. Darkwood would look for them every frame and never let go.
        /// They are hurt and held like everybody else, for as long as the trap's own effect lasts.
        /// </summary>
        private static void Postfix(global::Trigger __instance, Collider other)
        {
            Character character = __instance.isBearTrap && other != null ? other.GetComponent<Character>() : null;
            if (character == null || !character.inBearTrap)
                return;
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            if (animator == null || animator.Library == null || animator.Library.GetClipByName(CaughtClip) != null)
                return;
            character.inBearTrap = false;
            character.startingInBearTrap = false;
        }
    }
}
