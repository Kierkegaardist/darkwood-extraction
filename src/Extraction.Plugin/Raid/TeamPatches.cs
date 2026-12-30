using System;
using System.Collections.Generic;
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

        /// <summary>
        /// Darkwood finds a way around walls and then smooths it, which pulls it right through the ends of walls and the
        /// frames of doors. Where that happens, his men take the way as it was found, straightened and clear of walls.
        /// </summary>
        [HarmonyPatch(typeof(global::AIPath), "OnPathComplete", new[] { typeof(Pathfinding.Path) })]
        internal static class WayAroundWallsPatch
        {
            /// <summary>The nodes of the map are up to 16 away from a wall.</summary>
            private const float Shoulder = 14f;
            private const float Body = 20f, Clear = 27f;
            private static readonly Collider[] Near = new Collider[8];

            private static void Prefix(global::AIPath __instance, Pathfinding.Path _p)
            {
                if (TeamMate.All.Count == 0 || _p == null || _p.error || _p.vectorPath == null || _p.path == null || _p.path.Count < 2 || TeamMate.Of(__instance) == null)
                    return;
                float y = __instance.transform.position.y;
                List<Vector3> smooth = _p.vectorPath;
                bool touches = false;
                for (int i = 1; i < smooth.Count && !touches; i++)
                    touches = IsBlocked(At(smooth[i - 1], y), At(smooth[i], y), Shoulder, WallMask);
                if (!touches)
                    return;

                Vector3 end = At(smooth[smooth.Count - 1], y);
                List<Vector3> found = _p.path.ConvertAll(node => OffWalls(At((Vector3)node.position, y)));
                if (!IsBlocked(found[found.Count - 1], end, 0f, WallMask))
                    found.Add(end);
                Pathfinding.GridGraph grid = AstarPath.active != null && AstarPath.active.astarData != null ? AstarPath.active.astarData.gridGraph : null;
                int solid = WallMask | (grid != null ? (int)grid.collision.mask : 0);
                Vector3 here = At(__instance.transform.position, y);
                List<Vector3> way = new List<Vector3> { here };
                Vector3 off = OffWalls(here);
                if (off != here)
                    way.Add(here = off);
                for (int at = 0; at < found.Count; at++)
                {
                    // As far as he can walk straight on, else to the next point.
                    while (at + 1 < found.Count && !IsBlocked(here, found[at + 1], Body, solid))
                        at++;
                    here = found[at];
                    way.Add(here);
                }

                _p.vectorPath = way;
            }

            private static Vector3 At(Vector3 point, float y)
            {
                return new Vector3(point.x, y, point.z);
            }

            private static Vector3 OffWalls(Vector3 point)
            {
                for (int round = 0; round < 2; round++)
                {
                    Vector3 push = Vector3.zero;
                    int count = Physics.OverlapSphereNonAlloc(point, Clear, Near, WallMask, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 away = point - Near[i].bounds.ClosestPoint(point);
                        away.y = 0f;
                        float distance = away.magnitude;
                        if (distance > 0.1f && distance < Clear)
                            push += away / distance * (Clear - distance);
                    }

                    if (push == Vector3.zero || IsBlocked(point, point + push, 0f, WallMask))
                        break;
                    point += push;
                }

                return point;
            }
        }

        private const int WallMask = EncounterDirector.WallLayerMask;

        private static bool IsBlocked(Vector3 from, Vector3 to, float width, int mask)
        {
            Vector3 way = to - from;
            float length = way.magnitude;
            RaycastHit hit;
            // A sweep does not see a wall it touches at its start, so the line itself is checked too.
            return length > 0.5f && (Physics.Raycast(from, way / length, out hit, length, mask, QueryTriggerInteraction.Ignore)
                || (width > 0f && Physics.SphereCast(from, width, way / length, out hit, length, mask, QueryTriggerInteraction.Ignore)));
        }

        /// <summary>Darkwood's walkers drop every point closer than 70 and head for the next. His men do so only once nothing stands before it.</summary>
        [HarmonyPatch(typeof(global::AIPath), "CalculateVelocity", new[] { typeof(Vector3) })]
        internal static class NoShortcutPatch
        {
            private const float NativeReach = 70f, CornerReach = 16f, Body = 18f;

            private static void Prefix(global::AIPath __instance, Vector3 currentPosition, Pathfinding.Path ___path, ref int ___currentWaypointIndex)
            {
                if (TeamMate.All.Count == 0 || TeamMate.Of(__instance) == null)
                    return;
                __instance.pickNextWaypointDist = CornerReach;
                List<Vector3> way = ___path != null ? ___path.vectorPath : null;
                if (way == null || way.Count < 3)
                    return;
                int last = way.Count - 1, at = Mathf.Clamp(___currentWaypointIndex, 1, last);
                while (at < last && RaidWorldUtil.FlatDistance(currentPosition, way[at]) < NativeReach
                    && !IsBlocked(currentPosition, new Vector3(way[at + 1].x, currentPosition.y, way[at + 1].z), Body, WallMask))
                    at++;
                ___currentWaypointIndex = at;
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
