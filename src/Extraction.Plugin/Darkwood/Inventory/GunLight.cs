using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Presentation;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>The light on a gun: on while he aims, as long as the battery lasts. Others notice it.</summary>
    internal static class GunLight
    {
        private const string Battery = "battery9v", Lamp = "flashlight";
        private const float NoticePause = 1.5f, NoticeRange = 420f, NoticeVolume = 0.5f;
        /// <summary>The part keeps at least one second, or it would read as new.</summary>
        private const int Empty = 1;
        /// <summary>The flashlight goes out when it points at something far away (0.3). A gun is aimed far.</summary>
        private const float MostDim = 0.18f;

        private static readonly AccessTools.FieldRef<Player, Light2D> Beam = AccessTools.FieldRefAccess<Player, Light2D>("Flashlight");
        private static bool _on;
        private static float _spent, _nextNotice;

        internal static bool IsOn
        {
            get { return _on; }
        }

        internal static void Tick(Player player)
        {
            InvItemClass gun = player.currentItem;
            bool wants = player.alive && !InvItemClass.isNull(gun) && player.aiming && !player.aimingReturn && !player.performingAction && (PluginServices.IsInExtractionRun || PluginServices.IsInSiege || PluginServices.IsInExtractionMode);
            int at = wants && WeaponBuilds.Of(gun) != null ? gun.upgrades.FindIndex(u => u != null && Part(u.name) != null) : -1;
            if (at < 0 || !HasPower(player, gun, at))
            {
                Switch(player, false);
                return;
            }

            Switch(player, true);
            Aim(player);
            _spent += Time.deltaTime;
            if (_spent >= 1f)
            {
                _spent -= 1f;
                WeaponPart part = Part(gun.upgrades[at].name);
                gun.upgrades[at] = WeaponBuilds.UpgradeFor(WeaponPartPolicy.UpgradeIdOf(part, Mathf.Max(Empty, WeaponPartPolicy.ShotsLeft(part, gun.upgrades[at].name) - 1)));
            }

            if (Time.time < _nextNotice || player.invisible || !PluginServices.IsInExtractionRun && !PluginServices.IsInSiege)
                return;
            _nextNotice = Time.time + NoticePause;
            Character.alertInArea(player.transform.position, NoticeRange, false, NoticeVolume);
        }

        private static WeaponPart Part(string upgradeId)
        {
            WeaponPart part = WeaponPartPolicy.IsPart(upgradeId) ? WeaponPartPolicy.Find(PluginServices.Catalog?.WeaponParts, WeaponPartPolicy.PartIdOf(upgradeId)) : null;
            return part != null && part.Light > 0 ? part : null;
        }

        /// <summary>An empty one takes a battery he has on him.</summary>
        private static bool HasPower(Player player, InvItemClass gun, int at)
        {
            WeaponPart part = Part(gun.upgrades[at].name);
            if (WeaponPartPolicy.ShotsLeft(part, gun.upgrades[at].name) > Empty)
                return true;
            InvItemClass battery = player.Inventory.getItemInPlayer(Battery);
            if (InvItemClass.isNull(battery))
                return false;
            battery.removeAmount(1);
            gun.upgrades[at] = WeaponBuilds.UpgradeFor(WeaponPartPolicy.UpgradeIdOf(part));
            return true;
        }

        private static void Switch(Player player, bool on)
        {
            if (on == _on)
                return;
            _on = on;
            // The lamp in his hand has the same beam.
            if (!on && !InvItemClass.isNull(player.currentItem) && player.currentItem.baseClass.isFlashlight && player.currentItem.activated)
                return;
            Light2D beam = Beam(player);
            if (beam == null)
                return;
            InvItem lamp = ItemsDatabase.Instance.getItem(Lamp, false);
            string sound = on ? lamp.activateSound : lamp.deactivateSound;
            if (!string.IsNullOrEmpty(sound) && AudioController.IsValidAudioID(sound))
                AudioController.Play(sound, player.transform);
            if (on)
                Aim(player);
            beam.gameObject.SetActive(on);
            player.flashlightCollider.gameObject.SetActive(on);
            if (!on)
                beam.unlightGraphNodes();
        }

        /// <summary>As the game does it for the flashlight.</summary>
        private static void Aim(Player player)
        {
            Light2D beam = Beam(player);
            float strength = Mathf.Max(1f, ItemsDatabase.Instance.getItem(Lamp, false).flashlightStrength);
            float way = player.distanceToCursor();
            float far = Globals.Instance.controllerMode ? Mathf.Clamp(way * 3f, 200f, 400f) : way, dim = Mathf.Min(far / strength, MostDim), size = Mathf.Clamp(far, 100f, 1000f);
            beam.LightColor = new Color(0.3f, 0.3f, 0.3f, 0f) - new Color(dim, dim, dim, 0f);
            beam.LightRadius = Mathf.Clamp(far * 2.5f, 300f, 3000f);
            player.flashlightCollider.size = new Vector3(size, size, 100f);
            player.flashlightCollider.transform.localPosition = new Vector3(0f, size, 0f);
        }
    }
}
