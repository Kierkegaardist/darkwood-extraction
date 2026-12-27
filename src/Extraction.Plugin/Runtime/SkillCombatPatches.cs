using System;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Plugin.Raid;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Runtime
{
    /// <summary>Applies Essence skill combat, recoil, damage taken, acid reflect, and bleed modifiers cleanly via Harmony.</summary>
    public static class SkillCombatPatches
    {
        private const float AcidReflectRange = 170f;
        internal static bool InPlayerBulletShot;
        private static bool _reflectingAcid;

        private static HideoutPerkModifiers GetModifiers()
        {
            if (!PluginServices.IsInExtractionMode)
                return null;
            var profile = PluginServices.Coordinator?.CurrentProfile;
            if (profile == null || PluginServices.OvenPerks == null)
                return null;
            return PluginServices.OvenPerks.ResolveModifiers(profile);
        }

        private static bool IsPlayerCurrentMelee(InvItemClass instance)
        {
            var player = Player.Instance;
            return player != null && ReferenceEquals(instance, player.currentItem)
                && instance.baseClass != null && instance.baseClass.isMelee;
        }

        [HarmonyPatch(typeof(InvItemClass), "getModdedDamage", new[] { typeof(int) })]
        internal static class MeleeDamagePatch
        {
            private static void Postfix(InvItemClass __instance, ref int __result)
            {
                if (__result <= 0 || !IsPlayerCurrentMelee(__instance))
                    return;
                var mods = GetModifiers();
                if (mods == null)
                    return;
                var adrenalineMult = PluginServices.ActiveSkills?.IsAdrenalineActive == true ? 1.20f : 1f;
                var mult = mods.MeleeDamageMultiplier * adrenalineMult;
                if (Mathf.Abs(mult - 1f) < 0.001f)
                    return;
                __result = Mathf.Max(1, Mathf.RoundToInt(__result * mult));
            }
        }

        [HarmonyPatch(typeof(InvItemClass), "getModdedStaminaDrain", new[] { typeof(float) })]
        internal static class MeleeStaminaPatch
        {
            private static void Postfix(InvItemClass __instance, ref float __result)
            {
                if (__result <= 0f || !IsPlayerCurrentMelee(__instance))
                    return;
                var mods = GetModifiers();
                if (mods == null || mods.MeleeStaminaMultiplier >= 0.999f)
                    return;
                __result *= mods.MeleeStaminaMultiplier;
            }
        }

        [HarmonyPatch(typeof(Player), "spawnBullet", new[] { typeof(float) })]
        internal static class SpawnBulletScopePatch
        {
            private static void Prefix()
            {
                InPlayerBulletShot = true;
            }

            private static Exception Finalizer(Exception __exception)
            {
                InPlayerBulletShot = false;
                return __exception;
            }
        }

        [HarmonyPatch(typeof(Player), "fireWeapon", new Type[0])]
        internal static class RecoilPatch
        {
            private static void Prefix(Player __instance, out float __state)
            {
                __state = __instance != null ? __instance.currentAim : 0f;
            }

            private static void Postfix(Player __instance, float __state)
            {
                if (__instance == null || __instance != Player.Instance)
                    return;
                var mods = GetModifiers();
                if (mods == null || mods.RecoilMultiplier >= 0.999f)
                    return;
                if (__instance.currentAim > __state)
                    __instance.currentAim = __state + (__instance.currentAim - __state) * mods.RecoilMultiplier;
            }
        }

        [HarmonyPatch(typeof(Character), "getHit", new[]
        {
            typeof(float), typeof(Transform), typeof(bool), typeof(bool),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)
        })]
        internal static class CharacterGetHitPatch
        {
            private static void Prefix(
                Character __instance,
                ref float Damage,
                Transform attackerTransform,
                bool byPlayer,
                out bool __state)
            {
                __state = __instance != null && __instance.alive && __instance.health > 0f;
                if (__instance == null || Damage <= 0f)
                    return;
                var player = Player.Instance;
                var fromPlayer = byPlayer || (attackerTransform != null && player != null && attackerTransform == player.transform);
                if (!fromPlayer || __instance.GetComponent<NPC>() != null)
                    return;
                var identity = __instance.GetComponent<RaidEncounterIdentity>();
                if (identity != null && identity.IsTeammate)
                    return;

                var mods = GetModifiers();
                if (mods == null)
                    return;

                if (InPlayerBulletShot && mods.FirearmDamageMultiplier > 1.001f)
                    Damage *= mods.FirearmDamageMultiplier;

                if (identity != null && string.Equals(identity.CategoryTag, RaidEncounterIdentity.ScavCategory, StringComparison.OrdinalIgnoreCase))
                {
                    if (mods.HumanDamageMultiplier > 1.001f)
                        Damage *= mods.HumanDamageMultiplier;
                }
                else
                {
                    if (mods.MutantDamageMultiplier > 1.001f)
                        Damage *= mods.MutantDamageMultiplier;
                }
            }

            private static void Postfix(
                Character __instance,
                Transform attackerTransform,
                bool byPlayer,
                bool normalHit,
                bool __state)
            {
                if (!__state || __instance == null || InPlayerBulletShot || _reflectingAcid || !normalHit)
                    return;
                if (__instance.alive && __instance.health > 0f)
                    return;
                var player = Player.Instance;
                if (player == null || !player.alive)
                    return;
                var fromPlayer = byPlayer || (attackerTransform != null && attackerTransform == player.transform);
                if (!fromPlayer || __instance.GetComponent<NPC>() != null)
                    return;
                var identity = __instance.GetComponent<RaidEncounterIdentity>();
                if (identity != null && identity.IsTeammate)
                    return;

                var mods = GetModifiers();
                if (mods != null && mods.MeleeKillStaminaRestore > 0f)
                    player.stamina = Mathf.Min(player.maxStamina, player.stamina + mods.MeleeKillStaminaRestore);
            }
        }

        [HarmonyPatch(typeof(Player), "getHit", new[]
        {
            typeof(float), typeof(Transform), typeof(bool), typeof(bool),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)
        })]
        internal static class PlayerGetHitPatch
        {
            private static void Prefix(Player __instance, ref float damage, bool normalHit)
            {
                if (!normalHit || damage <= 0f || __instance == null || __instance != Player.Instance)
                    return;
                var mods = GetModifiers();
                if (mods != null && mods.IncomingDamageMultiplier < 0.999f)
                    damage *= mods.IncomingDamageMultiplier;
            }

            private static void Postfix(Player __instance, Transform attackerTransform, bool normalHit)
            {
                if (!normalHit || _reflectingAcid || __instance == null || __instance != Player.Instance || attackerTransform == null)
                    return;
                var mods = GetModifiers();
                if (mods == null || mods.AcidBloodReflectDamage <= 0f)
                    return;

                var attacker = attackerTransform.GetComponent<Character>() ?? attackerTransform.GetComponentInParent<Character>();
                if (attacker == null || !attacker.alive || attacker.GetComponent<NPC>() != null)
                    return;
                var identity = attacker.GetComponent<RaidEncounterIdentity>();
                if (identity != null && identity.IsTeammate)
                    return;
                if (RaidWorldUtil.FlatDistance(attacker.transform.position, __instance.transform.position) > AcidReflectRange)
                    return;

                _reflectingAcid = true;
                try
                {
                    attacker.getHit(mods.AcidBloodReflectDamage, __instance.transform, false, true, false, false);
                    Core.AddPrefab("FX/Bloodsplats/Shotsplat_acid", __instance.transform.position, Quaternion.Euler(90f, UnityEngine.Random.Range(0f, 360f), 0f), null);
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogWarning("[ActiveSkills] Acid blood reflect failed: " + ex.Message);
                }
                finally
                {
                    _reflectingAcid = false;
                }
            }
        }

        [HarmonyPatch(typeof(CharBase), "startBleeding", new[] { typeof(float) })]
        internal static class BleedResistPatch
        {
            private static void Prefix(CharBase __instance, ref float strength)
            {
                if (strength <= 0f || __instance == null || !ReferenceEquals(__instance, Player.Instance))
                    return;
                var mods = GetModifiers();
                if (mods != null && mods.BleedDamageMultiplier < 0.999f)
                    strength *= mods.BleedDamageMultiplier;
            }
        }
    }
}
