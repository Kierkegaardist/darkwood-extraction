using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>What parts of a melee weapon do in a fight: its reach, what a hit leaves behind, and the wear of wraps.</summary>
    internal static class MeleeParts
    {
        private sealed class Blow
        {
            public InvItemClass Weapon;
            public WeaponBuilds.Build Build;
            public Vector3 Size;
            public bool WasFlaming;
            public bool Counted, Charged;
        }

        private static readonly Dictionary<MeleeSensor, Blow> Blows = new Dictionary<MeleeSensor, Blow>();
        private static WeaponBuilds.Build _swinging;
        private static MeleeSensor _spawned;
        private static Blow _landing;

        [HarmonyPatch(typeof(Player), "attack", new[] { typeof(float) })]
        internal static class SwingPatch
        {
            private static void Prefix(Player __instance)
            {
                _spawned = null;
                InvItemClass weapon = __instance.currentItem;
                WeaponBuilds.Build build = !InvItemClass.isNull(weapon) && weapon.baseClass.isMelee ? WeaponBuilds.Of(weapon) : null;
                _swinging = build;
                if (build != null && build.Parts.Any(p => p.Burn > 0f))
                    OilFire.Light(__instance, weapon, build);
            }

            private static void Postfix(Player __instance)
            {
                if (_swinging == null || _spawned == null)
                    return;
                Blow blow = Blows[_spawned] = new Blow
                {
                    Weapon = __instance.currentItem, Build = _swinging, Size = _spawned.transform.localScale, WasFlaming = _spawned.flaming, Charged = __instance.fullyLoadedAttack
                };
                // It reaches from the player outwards.
                _spawned.transform.localScale = Vector3.Scale(blow.Size, new Vector3(1f, WeaponPartPolicy.Factor(_swinging.Parts, p => p.Reach), 1f));
                _spawned.flaming |= OilFire.Burns(blow.Weapon);
                if (UnityEngine.Random.value < _swinging.Parts.Sum(p => p.Stagger))
                    _spawned.canInterrupt = true;
            }

            private static void Finalizer()
            {
                _swinging = null;
                _spawned = null;
            }
        }

        [HarmonyPatch(typeof(MeleeSensor), "OnSpawned", new Type[0])]
        internal static class SensorPatch
        {
            private static void Postfix(MeleeSensor __instance)
            {
                // Sensors are used again and again, by everybody with such a weapon.
                Blow last;
                if (Blows.TryGetValue(__instance, out last))
                {
                    __instance.transform.localScale = last.Size;
                    __instance.flaming = last.WasFlaming;
                    Blows.Remove(__instance);
                }

                if (_swinging != null)
                    _spawned = __instance;
            }
        }

        [HarmonyPatch(typeof(MeleeSensor), "OnTriggerEnter", new[] { typeof(Collider) })]
        internal static class LandingPatch
        {
            [HarmonyPriority(Priority.First)]
            private static void Prefix(MeleeSensor __instance)
            {
                Blows.TryGetValue(__instance, out _landing);
            }

            private static void Finalizer()
            {
                _landing = null;
            }
        }

        [HarmonyPatch(typeof(Character), "getHit", new[]
        {
            typeof(float), typeof(Transform), typeof(bool), typeof(bool),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)
        })]
        internal static class HitPatch
        {
            /// <summary>Half a turn away from him, less a bit.</summary>
            private const float BehindAngle = 110f;

            private static void Prefix(Character __instance, ref float Damage, bool byPlayer, bool normalHit)
            {
                if (_landing == null || !byPlayer || !normalHit || __instance == null || Player.Instance == null)
                    return;
                Vector3 way = Player.Instance.transform.position - __instance.transform.position, front = __instance.transform.up;
                way.y = front.y = 0f;
                if (Vector3.Angle(way, front) >= BehindAngle)
                    Damage *= WeaponPartPolicy.Factor(_landing.Build.Parts, p => p.Behind);
            }

            private static void Postfix(Character __instance, bool byPlayer, bool normalHit)
            {
                if (_landing == null || !byPlayer || !normalHit || __instance == null || !__instance.alive || __instance.health <= 0f || __instance.npc != null || __instance.invulnerable)
                    return;
                RaidEncounterIdentity identity = __instance.GetComponent<RaidEncounterIdentity>();
                if (identity != null && identity.IsTeammate)
                    return;
                Wounds.Add(__instance, _landing.Build.Parts, OilFire.Burns(_landing.Weapon));
                float down = _landing.Charged ? _landing.Build.Parts.Sum(p => p.Down) : 0f;
                if (down > 0f && Player.Instance != null)
                    KnockedDown.Add(__instance, down, __instance.transform.position - Player.Instance.transform.position);
            }
        }

        [HarmonyPatch(typeof(InvItemClass), "drainDurability", new[] { typeof(float) })]
        internal static class WearPatch
        {
            private static void Prefix(InvItemClass __instance)
            {
                if (_landing == null || _landing.Counted || _landing.Weapon != __instance)
                    return;
                _landing.Counted = true;
                WeaponBuilds.AfterUse(Player.Instance, __instance);
            }
        }
    }

    /// <summary>What a hit with a fitted weapon leaves behind on whoever it hit.</summary>
    internal sealed class Wounds : MonoBehaviour
    {
        private const float TickSeconds = 0.5f, BurnSeconds = 4f, PullSpeed = 260f, ArmLength = 45f, BossShare = 0.5f;
        private const int Solid = 1 | 1 << 14 | 1 << 15 | 1 << 24;
        private static readonly RaycastHit[] Ahead = new RaycastHit[16];

        internal float BleedLeft, BurnLeft, SlowLeft, PullLeft;
        private float _bleed, _burn, _slow = 1f, _nextTick;
        private bool _isBoss, _isDripping, _byPlayer = true;
        private Character _victim;

        internal static void Add(Character victim, List<WeaponPart> parts, bool burns, bool byPlayer = true)
        {
            WeaponPart cut = parts.FirstOrDefault(p => p.Bleed > 0f), wire = parts.FirstOrDefault(p => p.SlowSeconds > 0f), hook = byPlayer ? parts.FirstOrDefault(p => p.Pull > 0f) : null, fire = burns ? parts.FirstOrDefault(p => p.Burn > 0f) : null;
            if (cut == null && wire == null && hook == null && fire == null)
                return;
            Wounds wounds = victim.GetComponent<Wounds>();
            if (wounds == null)
            {
                wounds = victim.gameObject.AddComponent<Wounds>();
                wounds._victim = victim;
                wounds._nextTick = Time.time + TickSeconds;
                RaidEncounterIdentity identity = victim.GetComponent<RaidEncounterIdentity>();
                wounds._isBoss = identity != null && identity.BossId.Length > 0;
            }

            // Another hit starts it over and does not add to it.
            if (cut != null)
            {
                wounds._byPlayer = byPlayer;
                wounds._bleed = cut.Bleed;
                wounds.BleedLeft = cut.BleedSeconds;
            }

            if (wire != null)
            {
                wounds._slow = wounds._isBoss ? 1f - (1f - wire.Slow) * BossShare : wire.Slow;
                wounds.SlowLeft = wire.SlowSeconds;
                victim.speedModifier = wounds._slow;
            }

            if (hook != null && !wounds._isBoss && !victim.dontGetInterrupted && !victim.immobilised && !victim.inBearTrap)
                wounds.PullLeft = hook.Pull;
            if (fire == null || victim.fireImmunity)
                return;
            wounds._burn = fire.BurnDamage;
            wounds.BurnLeft = BurnSeconds;
            Burn flames = victim.GetComponent<Burn>();
            if (flames == null)
                victim.gameObject.AddComponent<Burn>().burnTime = BurnSeconds;
        }

        private void Update()
        {
            if (_victim == null || !_victim.alive || _victim.health <= 0f || BleedLeft <= 0f && BurnLeft <= 0f && SlowLeft <= 0f && PullLeft <= 0f)
            {
                Destroy(this);
                return;
            }

            if (PullLeft > 0f)
                Drag();
            if (SlowLeft > 0f && (SlowLeft -= Time.deltaTime) <= 0f)
                _victim.speedModifier = 1f;
            if (Time.time >= _nextTick)
            {
                _nextTick = Time.time + TickSeconds;
                float damage = 0f;
                if (BleedLeft > 0f)
                {
                    damage += _bleed * TickSeconds;
                    // Once a second, or he would leave a carpet.
                    if (_isDripping = !_isDripping)
                        Core.AddPrefab(_victim.inWater ? "FX/Bloodsplats/Shotsplat" : "FX/Bloodsplats/Shotsplat_stay", transform.position, Quaternion.Euler(90f, UnityEngine.Random.Range(0f, 360f), 0f), null);
                }

                if (BurnLeft > 0f)
                    damage += _burn * TickSeconds;
                BleedLeft -= TickSeconds;
                BurnLeft -= TickSeconds;
                // As the player's if it was his blow, so that the kill is his.
                if (damage > 0f)
                    _victim.getHit(damage, null, canCutInHalf: false, byPlayer: _byPlayer, canInterrupt: false, normalHit: false);
            }
        }

        private void Drag()
        {
            Player player = Player.Instance;
            if (player == null)
            {
                PullLeft = 0f;
                return;
            }

            Vector3 way = player.transform.position - transform.position;
            way.y = 0f;
            float move = Mathf.Min(PullSpeed * Time.deltaTime, PullLeft), radius = Mathf.Max(10f, _victim.colliderRadius * 0.8f);
            Vector3 to = way.normalized;
            if (way.magnitude - move < ArmLength || !Core.isPointWalkable(transform.position + to * (move + radius)))
            {
                PullLeft = 0f;
                return;
            }

            int count = Physics.SphereCastNonAlloc(transform.position, radius, to, Ahead, move + 6f, Solid, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (Ahead[i].collider.transform.IsChildOf(transform) || Ahead[i].collider.GetComponentInParent<CharBase>() != null)
                    continue;
                PullLeft = 0f;
                return;
            }

            PullLeft -= move;
            Vector3 position = transform.position + to * move;
            transform.position = position;
            if (_victim._rigidBody != null)
                _victim._rigidBody.position = position;
        }

        private void OnDestroy()
        {
            if (_victim != null && SlowLeft > 0f)
                _victim.speedModifier = 1f;
        }
    }

    /// <summary>The oil rag. The first swing away from home lights it, then it burns down and is gone.</summary>
    internal static class OilFire
    {
        private const string FireSound = "fire_loop_01";

        private static InvItemClass _weapon;
        private static Transform _flame;
        private static AudioObject _sound;
        private static float _until;

        internal static bool Burns(InvItemClass weapon)
        {
            return weapon != null && weapon == _weapon;
        }

        internal static void Light(Player player, InvItemClass weapon, WeaponBuilds.Build build)
        {
            if (_weapon != null || !PluginServices.IsInExtractionRun && !PluginServices.IsInSiege)
                return;
            _weapon = weapon;
            _until = Time.time + build.Parts.Sum(p => p.Burn);
            InvItem torch = ItemsDatabase.Instance.getItem("torch", false);
            player.removeItemEmitters();
            // The game moves both with the weapon and removes them when he puts it away.
            if (torch.lightEmitter != null)
                player.itemLightEmitter = Core.AddPrefab(torch.lightEmitter, Vector3.zero, Quaternion.Euler(90f, 0f, 0f), player.gameObject).transform;
            if (torch._particleEmitter != null)
                player.itemParticleEmitter = Core.AddPrefab(torch._particleEmitter, Vector3.zero, Quaternion.Euler(90f, 0f, 0f), player.gameObject).transform;
            _flame = player.itemParticleEmitter;
            _sound = AudioController.IsValidAudioID(FireSound) ? AudioController.Play(FireSound, player.transform) : null;
        }

        internal static void Tick(Player player)
        {
            if (_weapon == null || Time.time < _until && player.currentItem == _weapon && _flame != null && player.itemParticleEmitter == _flame && player.alive)
                return;
            InvItemClass weapon = _weapon;
            _weapon = null;
            if (_sound != null)
                _sound.Stop();
            _sound = null;
            if (player.itemParticleEmitter == _flame && _flame != null)
                player.removeItemEmitters();
            _flame = null;
            WeaponBuilds.TakeOff(player, weapon, p => p.Burn > 0f, " BURNT OUT");
        }
    }
}
