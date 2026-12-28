using System;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Presentation
{
    // InputScript.Update is empty in this build; the whole input pump lives in LateUpdate.
    [HarmonyPatch(typeof(InputScript), "LateUpdate", new Type[0])]
    internal static class InputScriptLateUpdatePatch
    {
        private static bool Prefix(ref bool ___lmbDown, ref bool ___clicked)
        {
            var gate = InputGate.Current;
            if (gate == null)
                return true;
            gate.Tick();
            // The button can be let go while the wheel has the mouse. The game must not take it for a long click later.
            if (CommandWheel.HoldsMouse)
                ___lmbDown = ___clicked = false;
            return !CommandWheel.HoldsPad && !CommandWheel.HoldsMouse && !gate.ShouldSuppressNativeInput();
        }
    }

    /// <summary>Consumes the chords of LB and the D-pad before native hotbar scrolling sees Dpad Vertical.</summary>
    [HarmonyPatch(typeof(InputScript), "getDpadControls", new Type[0])]
    internal static class InputScriptGetDpadControlsPatch
    {
        private static bool Prefix()
        {
            var presentation = RaidPresentationController.Current;
            return presentation == null || !presentation.TryHandleSecureCasePadChord() && !presentation.OwnsPadChord;
        }
    }

    [HarmonyPatch(typeof(Controller), "Update", new Type[0])]
    internal static class ControllerUpdatePatch
    {
        private static void Prefix()
        {
            InputGate.Current?.AbsorbTimedUnlock();
        }
    }

    // Under a combat-vulnerable modal only these three calls inside Player.Update are skipped. Stamina, animation,
    // damage and everything else in it keep running. This is what the native methods do under Core.ForbidInputs.

    [HarmonyPatch(typeof(Player), "FindInput", new Type[0])]
    internal static class PlayerFindInputPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (InputGate.Placing && !CombatVulnerableInput.HoldsBackPlayer && !Core.ForbidInputs)
            {
                Hideout.PlacementWalk.Read(__instance);
                return false;
            }
            return !CombatVulnerableInput.HoldsBackPlayer;
        }

        /// <summary>Pressed under the open wheel, the special attack would wait for its end.</summary>
        private static void Postfix(Player __instance)
        {
            if (CommandWheel.HoldsMouse)
                __instance.wantToSpecialAttack = false;
        }
    }

    /// <summary>Not under the open wheel.</summary>
    [HarmonyPatch(typeof(Player), "tryInitiateSpecialAttack", new Type[0])]
    internal static class PlayerSpecialAttackPatch
    {
        private static bool Prefix()
        {
            return !CommandWheel.HoldsMouse;
        }
    }

    [HarmonyPatch(typeof(Player), "FindInputController", new Type[0])]
    internal static class PlayerFindInputControllerPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (InputGate.Placing && !CombatVulnerableInput.HoldsBackPlayer && !Core.ForbidInputs)
            {
                Hideout.PlacementWalk.Read(__instance);
                return false;
            }
            return !CombatVulnerableInput.HoldsBackPlayer;
        }
    }

    [HarmonyPatch(typeof(Player), "ProcessMovement", new Type[0])]
    internal static class PlayerProcessMovementPatch
    {
        private static bool Prefix(Player __instance)
        {
            if (!CombatVulnerableInput.HoldsBackPlayer)
                return true;
            // The one thing the native method still does when input is forbidden.
            if (__instance.shadow != null)
                __instance.shadow.transform.eulerAngles = new Vector3(90f, 0f, 0f);
            return false;
        }
    }

    internal static class CombatVulnerableInput
    {
        public static bool HoldsBackPlayer
        {
            get
            {
                var gate = InputGate.Current;
                return CommandWheel.HoldsPad || gate != null && gate.IsCombatVulnerableActive;
            }
        }
    }

    // ---- damage closes the pouch and breaks vault channels -----------------------------------

    /// <summary>getHit(float) only forwards to this overload, so patching both would report each hit twice.</summary>
    [HarmonyPatch(typeof(Player), "getHit", new[]
    {
        typeof(float), typeof(Transform), typeof(bool), typeof(bool), typeof(bool),
        typeof(bool), typeof(bool), typeof(bool), typeof(bool)
    })]
    internal static class PlayerGetHitPatch
    {
        private static void Prefix(Player __instance, ref float damage, Transform attackerTransform, out PlayerDamageWatch __state)
        {
            damage = Hideout.HideoutBarricades.Reduce(damage, __instance.transform, attackerTransform);
            __state = PlayerDamageWatch.Before(__instance);
        }

        private static void Postfix(Player __instance, float damage, PlayerDamageWatch __state)
        {
            __state.After(__instance, damage);
        }
    }

    [HarmonyPatch(typeof(Player), "getHitByShadow", new[] { typeof(float) })]
    internal static class PlayerGetHitByShadowPatch
    {
        private static void Prefix(Player __instance, out PlayerDamageWatch __state)
        {
            __state = PlayerDamageWatch.Before(__instance);
        }

        private static void Postfix(Player __instance, float damage, PlayerDamageWatch __state)
        {
            __state.After(__instance, damage);
        }
    }

    internal struct PlayerDamageWatch
    {
        private bool _canBeHurt;
        private float _health;

        /// <summary>Has to run before the hit: a killing blow forbids input and marks the player as dying.</summary>
        public static PlayerDamageWatch Before(Player player)
        {
            return new PlayerDamageWatch
            {
                // The same conditions under which the native methods return at once.
                _canBeHurt = player.alive && !player.dying && !player.endingSleep && !player.invulnerable && !Core.ForbidInputs,
                _health = player.Health
            };
        }

        public void After(Player player, float damage)
        {
            if (!PluginServices.IsInExtractionRun || Player.Instance != player)
                return;
            // A fully blocked hit costs no health but still interrupts.
            if (!(_canBeHurt && damage > 0f) && player.Health >= _health)
                return;
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            var generation = coordinator.SessionGenerationId;
            Notify(() => PluginServices.SecurePouch?.OnPlayerDamaged(generation));
            Notify(() => PluginServices.Vaults?.OnPlayerDamaged(generation));
            Notify(() => coordinator.NotifyPlayerDamaged(generation));
        }

        /// <summary>Runs inside the native hit, which a failure here must not cut short.</summary>
        private static void Notify(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                PluginServices.Diagnostics?.LogError("[InputGate] Damage notification failed: " + ex);
            }
        }
    }
}
