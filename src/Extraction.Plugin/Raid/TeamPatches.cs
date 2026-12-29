using System;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharBase = global::CharBase;
    using MeleeSensor = global::MeleeSensor;

    /// <summary>
    /// Keeps the peace between the player and his men. Darkwood lets a swing hit whoever stands in the way, and
    /// whoever bumps into the player attacks him.
    /// </summary>
    internal static class TeamPatches
    {
        [HarmonyPatch(typeof(MeleeSensor), "OnTriggerEnter", new[] { typeof(Collider) })]
        internal static class MeleeSensorPatch
        {
            private static bool Prefix(MeleeSensor __instance, Collider _collider)
            {
                return _collider == null || !PictureBlow.Decides(__instance, _collider) && MayHit(__instance.attackerTransform, _collider);
            }

            internal static bool MayHit(Transform attacker, Component struck)
            {
                if (TeamMate.All.Count == 0 || attacker == null || !TeamMate.IsOwnSide(attacker))
                    return true;
                if (TeamMate.IsOwnSide(struck))
                    return false;
                // His swing also stops short of whoever has nothing to do with it.
                TeamMate mate = TeamMate.Of(attacker);
                Character other = mate != null ? struck.GetComponentInParent<Character>() : null;
                return other == null || FactionCombatAdapter.IsEnemy(mate.Character, other);
            }
        }

        [HarmonyPatch(typeof(Character), "attackCharacter", new[] { typeof(Transform) })]
        internal static class AttackCharacterPatch
        {
            private static bool Prefix(Character __instance, Transform destTransform)
            {
                return TeamMate.Of(__instance) == null || !TeamMate.IsOwnSide(destTransform);
            }
        }

        [HarmonyPatch(typeof(Character), "reactToCharacter", new[] { typeof(Character), typeof(Transform), typeof(bool) })]
        internal static class ReactToCharacterPatch
        {
            private static bool Prefix(Character __instance, Transform attackerTransform, bool aggressively)
            {
                // Darkwood takes every touch by the player for an attack. Whoever is at peace with him only minds a blow.
                if (!aggressively && !__instance.attacksFaction(global::Faction.player) && __instance.GetComponent<RaidEncounterIdentity>() != null)
                    return false;
                return TeamMate.Of(__instance) == null || !TeamMate.IsOwnSide(attackerTransform);
            }
        }

        /// <summary>Darkwood's people stop for every sharp turn. His men run a curve, else they fall behind.</summary>
        [HarmonyPatch(typeof(Character), "startTurningLeft")]
        internal static class StartTurningLeftPatch
        {
            private static bool Prefix(Character __instance)
            {
                return !OnTheMove(__instance);
            }
        }

        [HarmonyPatch(typeof(Character), "startTurningRight")]
        internal static class StartTurningRightPatch
        {
            private static bool Prefix(Character __instance)
            {
                return !OnTheMove(__instance);
            }
        }

        private static bool OnTheMove(Character character)
        {
            return (character.behaviour == Character.Behaviour.running || character.behaviour == Character.Behaviour.walking
                || character.behaviour == Character.Behaviour.chasingTarget) && TeamMate.Of(character) != null;
        }

        /// <summary>
        /// His friends in the line of fire do not keep him from shooting: his bullets pass them. In a siege everyone
        /// with a gun shoots over sandbags and the like.
        /// </summary>
        [HarmonyPatch(typeof(Character), "canAttackTarget")]
        internal static class CanAttackTargetPatch
        {
            private const int SightMask = 18925569;
            private static readonly RaycastHit[] Hits = new RaycastHit[32];

            private static void Postfix(Character __instance, ref bool __result)
            {
                if (__result && TeamMate.All.Count > 0 && TeamMate.Of(__instance)?.IsDucking == true)
                {
                    __result = false;
                    return;
                }

                if (__result || TeamMate.All.Count == 0 && !PluginServices.IsInSiege || !__instance.hasRangedAttack || __instance.target == null)
                    return;
                TeamMate mate = TeamMate.Of(__instance);
                if (mate == null ? !PluginServices.IsInSiege : !mate.AimsGun || mate.IsDucking)
                    return;
                Vector3 way = __instance.target.position - __instance.transform.position;
                if (way.magnitude < __instance.wantToRangedAttackDistance && Vector3.Angle(way, __instance.transform.up) < __instance.fieldOfViewRange)
                    __result = HasLineOfFire(__instance, __instance.target) || mate != null && TeamDirector.Suppresses(mate) && TeamDirector.HasLane(mate, __instance.target);
            }

            /// <summary>What Darkwood asks before every attack, but neither friends nor low barricades count.</summary>
            internal static bool HasLineOfFire(Character shooter, Transform target)
            {
                Vector3 here = shooter.transform.position;
                Vector3 way = target.position - here;
                int count = Physics.RaycastNonAlloc(here, way, Hits, way.magnitude + 60f, SightMask);
                Transform first = null;
                bool isMate = TeamMate.Of(shooter) != null;
                float closest = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    if (Hits[i].distance >= closest || isMate && TeamMate.IsOwnSide(Hits[i].transform)
                        || PluginServices.Furniture != null && PluginServices.Furniture.IsLow(Hits[i].transform))
                        continue;
                    closest = Hits[i].distance;
                    first = Hits[i].transform;
                }

                return first == target;
            }
        }

        /// <summary>
        /// An alert names whoever caused it. For one of the player's men that is no enemy, but the enemy he fights is.
        /// </summary>
        internal static bool Redirect(Character character, ref Transform target)
        {
            if (TeamMate.Of(character) == null || !TeamMate.IsOwnSide(target))
                return true;
            TeamMate caller = TeamMate.Of(target);
            CharBase enemy = caller != null && caller.Character != null && caller.Character.target != null
                ? caller.Character.target.GetComponent<CharBase>() : null;
            if (enemy == null || !enemy.alive || !FactionCombatAdapter.IsEnemy(character, enemy))
                return false;
            target = enemy.transform;
            return true;
        }
    }
}
