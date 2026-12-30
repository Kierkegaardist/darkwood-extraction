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
    /// <summary>Shots make the player's gun dirty, and a dirty gun jams. The reload button clears it.</summary>
    internal static class GunJams
    {
        internal const float ClearSeconds = 1f;
        private const float CueSeconds = 1f, ClickPause = 0.3f, JamVolume = 1f, JamPitch = 0.7f;
        private const string Swamp = "swamp";

        private static readonly ConditionalWeakTable<InvItemClass, object> Jammed = new ConditionalWeakTable<InvItemClass, object>();
        private static InvItemClass _clearing, _lastFired;
        private static float _clearedAt, _lastShotAt = -999f, _lastClickAt, _cueUntil;

        internal static bool IsJammed(InvItemClass gun)
        {
            object mark;
            return gun != null && Jammed.TryGetValue(gun, out mark);
        }

        internal static bool IsClearing(InvItemClass gun)
        {
            return gun != null && gun == _clearing;
        }

        internal static bool IsClearing(Player player)
        {
            return _clearing != null && player.currentItem == _clearing;
        }

        /// <summary>For the sign at the crosshair.</summary>
        internal static bool ShowsCue(Player player)
        {
            return Time.time < _cueUntil && player != null && player.currentItem != _clearing && IsJammed(player.currentItem);
        }

        internal static int DirtOf(InvItemClass gun)
        {
            return gun == null || gun.upgrades == null ? 0 : GunCondition.DirtOf(gun.upgrades.Where(u => u != null).Select(u => u.name));
        }

        internal static void SetDirt(InvItemClass gun, int dirt)
        {
            gun.upgrades.RemoveAll(u => u != null && GunCondition.Is(u.name));
            if (dirt > 0)
                gun.upgrades.Add(WeaponBuilds.UpgradeFor(GunCondition.IdOf(dirt)));
        }

        private static List<WeaponPart> PartsOf(InvItemClass gun)
        {
            WeaponBuilds.Build build = WeaponBuilds.Of(gun);
            return build != null ? build.Parts : null;
        }

        private static bool Applies(Player player)
        {
            return player != null && player == Player.Instance && PluginServices.IsInExtractionMode && !InvItemClass.isNull(player.currentItem) && player.currentItem.baseClass.isFirearm
                && GunCondition.IsGun(PluginServices.Catalog, player.currentItem.type);
        }

        /// <summary>Whether the shot goes off.</summary>
        internal static bool MayFire(Player player)
        {
            if (!Applies(player))
                return true;
            InvItemClass gun = player.currentItem;
            bool rested = gun != _lastFired || Time.time - _lastShotAt >= GunCondition.PauseSeconds;
            if (IsJammed(gun))
            {
                if (Time.time - _lastClickAt < ClickPause)
                    return false;
                _lastClickAt = Time.time;
                _cueUntil = Time.time + CueSeconds;
                AudioController.Play(gun.baseClass.emptyClipSound);
                return false;
            }

            if (rested || UnityEngine.Random.value >= GunCondition.JamChance(DirtOf(gun), PartsOf(gun)))
                return true;
            Jammed.Add(gun, gun);
            _lastShotAt = _lastClickAt = Time.time;
            _cueUntil = Time.time + CueSeconds;
            PlayJam(gun.baseClass, player.transform);
            return false;
        }

        /// <summary>The empty click of the gun, deeper, and its bolt halfway.</summary>
        internal static void PlayJam(InvItem gun, Transform at)
        {
            foreach (string id in new[] { gun.emptyClipSound, "lever_metal_01" })
            {
                AudioObject sound = AudioController.IsValidAudioID(id) ? AudioController.Play(id, at, JamVolume) : null;
                if (sound != null)
                    sound.pitch = JamPitch;
            }
        }

        internal static void AfterShot(Player player)
        {
            if (!Applies(player))
                return;
            InvItemClass gun = player.currentItem;
            _lastFired = gun;
            _lastShotAt = Time.time;
            bool wet = player.inWater || string.Equals(PluginServices.SectorContainment?.ActiveRaid?.SectorId, Swamp, StringComparison.OrdinalIgnoreCase);
            int dirt = DirtOf(gun), now = GunCondition.AfterShot(dirt, PartsOf(gun), wet, UnityEngine.Random.value);
            if (now != dirt)
                SetDirt(gun, now);
        }

        /// <summary>The same hands as for a reload, but nothing goes in.</summary>
        internal static bool TryClear(Player player)
        {
            if (!Applies(player) || !IsJammed(player.currentItem))
                return false;
            if (player.performingAction || player.running || player.reloading || player.hidingItem || player.aimingReturn || player.switchingItem || player.dragging || player.gettingHit)
                return true;
            InvItem gun = player.currentItem.baseClass;
            player.cursor.doAction("Close", "Crosshair");
            player.attacking = false;
            player.aiming = true;
            player.reloading = true;
            if (gun.ammoReloadType == InvItem.AmmoReloadType.single)
                player.reloadingEnd = true;
            player.aimFinished = false;
            player.torsoAnimator.Resume();
            _clearing = player.currentItem;
            _clearedAt = Time.time + ClearSeconds * 0.85f;
            AudioController.Play(gun.reloadSound);
            return true;
        }

        internal static float PaceOf(tk2dSpriteAnimationClip clip)
        {
            return clip.fps > 0f ? Mathf.Max(0.1f, clip.frames.Length / clip.fps / ClearSeconds) : 1f;
        }

        internal static void Tick(Player player)
        {
            if (_clearing == null)
                return;
            if (player.currentItem == _clearing && Time.time >= _clearedAt && !player.gettingHit && player.alive)
                Jammed.Remove(_clearing);
            else if (player.currentItem == _clearing && player.reloading && player.alive)
                return;
            // The rest of the movement runs at its own pace and must not load the gun: see ReloadPatch.
            if (!player.reloading || player.currentItem != _clearing)
                _clearing = null;
        }

        [HarmonyPatch(typeof(Player), "reload", new Type[0])]
        internal static class ButtonPatch
        {
            private static bool Prefix(Player __instance)
            {
                return __instance.Inventory.open || !TryClear(__instance);
            }
        }

        [HarmonyPatch(typeof(InvItemClass), "reload", new Type[0])]
        [HarmonyPriority(Priority.First)]
        internal static class NoRoundsPatch
        {
            private static bool Prefix(InvItemClass __instance)
            {
                return !IsClearing(__instance);
            }
        }
    }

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
