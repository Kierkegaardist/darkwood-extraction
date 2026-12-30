using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>The parts on the weapons of men, enemies and team alike, and what they do besides changing its values.</summary>
    internal sealed class FittedParts : MonoBehaviour
    {
        private static readonly List<WeaponPart> None = new List<WeaponPart>();

        private readonly Dictionary<string, int> _uses = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>What is on the weapon in his hands and not worn out.</summary>
        internal static List<WeaponPart> On(Character man, bool melee)
        {
            if (man == null)
                return None;
            TeamMate mate = TeamMate.Of(man);
            TeamWeapon given = mate == null ? null : melee ? mate.Melee : mate.Weapon;
            OwnWeapon own = given == null ? man.GetComponent<OwnWeapon>() : null;
            IEnumerable<WeaponPart> parts = given != null ? given.PartsOn : own != null ? own.Parts : null;
            if (parts == null || !parts.Any())
                return None;
            FittedParts used = man.GetComponent<FittedParts>();
            return parts.Where(p => p.Shots <= 0 || (used != null ? used.Count(p) : 0) < (own != null ? own.LeftOf(p) : p.Shots)).ToList();
        }

        /// <summary>One shot or hit. The weapons of the team do not wear, but such a part does its work only so often per raid.</summary>
        internal static void Use(Character man, List<WeaponPart> parts)
        {
            foreach (WeaponPart part in parts)
            {
                if (part.Shots <= 0)
                    continue;
                FittedParts used = man.GetComponent<FittedParts>();
                if (used == null)
                    used = man.gameObject.AddComponent<FittedParts>();
                used._uses[part.PartId] = used.Count(part) + 1;
            }
        }

        internal static bool AnyUsed(Character man)
        {
            return man != null && man.GetComponent<FittedParts>() != null;
        }

        internal int Count(WeaponPart part)
        {
            int count;
            return _uses.TryGetValue(part.PartId, out count) ? count : 0;
        }

        internal static void OnBlow(Character man, global::CharBase victim)
        {
            List<WeaponPart> parts = On(man, true);
            if (parts.Count == 0)
                return;
            Player player = victim as Player;
            Character other = victim as Character;
            if (player != null)
                PlayerWounds.Add(player, parts);
            else if (other != null && other.alive && other.health > 0f && other.npc == null && !other.invulnerable)
                Wounds.Add(other, parts, false, false);
            Use(man, parts);
        }

        /// <summary>The parts of this weapon that can be seen on a man, or an empty text.</summary>
        internal static string Shown(string library, IEnumerable<WeaponPart> parts)
        {
            if (library == null || parts == null || !parts.Any())
                return string.Empty;
            string shown = WeaponPartArt.ShownInHand(library, WeaponBuilds.LookOf(parts));
            return WeaponPartArt.Has(library, shown) ? shown : string.Empty;
        }
    }

    /// <summary>What the parts on an enemy's weapon leave behind on the player. Half of what they do to others.</summary>
    internal sealed class PlayerWounds : MonoBehaviour
    {
        private const float TickSeconds = 1f, Share = 0.5f;

        internal float BleedLeft, SlowLeft;
        private float _bleed, _slow = 1f, _nextTick;
        private Player _player;

        internal static void Add(Player player, List<WeaponPart> parts)
        {
            WeaponPart cut = parts.FirstOrDefault(p => p.Bleed > 0f), wire = parts.FirstOrDefault(p => p.SlowSeconds > 0f);
            if (cut == null && wire == null || !player.alive)
                return;
            PlayerWounds wounds = player.GetComponent<PlayerWounds>();
            if (wounds == null)
            {
                wounds = player.gameObject.AddComponent<PlayerWounds>();
                wounds._player = player;
                wounds._nextTick = Time.time + TickSeconds;
            }

            if (cut != null)
            {
                wounds._bleed = cut.Bleed * Share;
                wounds.BleedLeft = cut.BleedSeconds;
            }

            if (wire == null || player.speedModifier < 1f && wounds.SlowLeft <= 0f)
                return;
            wounds._slow = 1f - (1f - wire.Slow) * Share;
            wounds.SlowLeft = wire.SlowSeconds;
            player.speedModifier = wounds._slow;
        }

        /// <summary>A dressed wound does not bleed.</summary>
        internal static void Dress(Player player)
        {
            PlayerWounds wounds = player != null ? player.GetComponent<PlayerWounds>() : null;
            if (wounds != null)
                wounds.BleedLeft = 0f;
        }

        private void Update()
        {
            if (_player == null || !_player.alive || BleedLeft <= 0f && SlowLeft <= 0f || !PluginServices.IsInExtractionRun && !PluginServices.IsInSiege)
            {
                Destroy(this);
                return;
            }

            if (SlowLeft > 0f && (SlowLeft -= Time.deltaTime) <= 0f)
                Free();
            if (BleedLeft <= 0f || Time.time < _nextTick)
                return;
            _nextTick = Time.time + TickSeconds;
            BleedLeft -= TickSeconds;
            Core.AddPrefab(_player.inWater ? "FX/Bloodsplats/Shotsplat" : "FX/Bloodsplats/Shotsplat_stay", transform.position, Quaternion.Euler(90f, UnityEngine.Random.Range(0f, 360f), 0f), null);
            _player.getHit(_bleed * TickSeconds, null, false, false, false, false);
        }

        private void Free()
        {
            if (_player != null && _player.speedModifier == _slow)
                _player.speedModifier = 1f;
        }

        private void OnDestroy()
        {
            if (SlowLeft > 0f)
                Free();
        }
    }

    /// <summary>Bandages stop the game's own bleeding; ours goes with it.</summary>
    [HarmonyLib.HarmonyPatch(typeof(global::CharBase), "stopBleeding", new Type[0])]
    internal static class DressedWoundPatch
    {
        private static void Postfix(global::CharBase __instance)
        {
            PlayerWounds.Dress(__instance as Player);
        }
    }
}
