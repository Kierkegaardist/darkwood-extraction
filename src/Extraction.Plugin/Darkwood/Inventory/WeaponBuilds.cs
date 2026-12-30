using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Darkwood.Inventory
{
    /// <summary>
    /// Weapons with fitted parts. The game reads all values of a weapon off its kind, so a weapon with parts gets a
    /// kind of its own: a copy with other values, shared by all weapons with the same parts.
    /// </summary>
    internal static class WeaponBuilds
    {
        internal sealed class Build
        {
            public string TypeId;
            /// <summary>The parts by name, in a fixed order: what the picture depends on.</summary>
            public string Look;
            public List<WeaponPart> Parts;
            public InvItem Class;
            /// <summary>The game's own set of animations, which <see cref="Class"/> names with the look behind it.</summary>
            public string Library;
        }

        internal const char LookMark = '+';

        private static readonly Dictionary<string, Build> Builds = new Dictionary<string, Build>(StringComparer.Ordinal);
        private static readonly Dictionary<InvItem, Build> ByClass = new Dictionary<InvItem, Build>();
        private static readonly Dictionary<string, ItemUpgrade> Upgrades = new Dictionary<string, ItemUpgrade>(StringComparer.Ordinal);
        private static readonly Dictionary<string, InvItem> Loose = new Dictionary<string, InvItem>(StringComparer.Ordinal);

        private static WeaponPartsConfig Config
        {
            get { return PluginServices.Catalog?.WeaponParts; }
        }

        /// <summary>Null for a weapon as the game made it.</summary>
        internal static Build Of(InvItemClass item)
        {
            Build build;
            return item != null && item.baseClass != null && ByClass.TryGetValue(item.baseClass, out build) ? build : null;
        }

        /// <summary>Gives the item the values of the parts it carries. Call it whenever they change.</summary>
        internal static void Refresh(InvItemClass item)
        {
            if (item == null || item.baseClass == null || item.isRecipe)
                return;
            Build old = Of(item);
            List<WeaponPart> parts = WeaponPartPolicy.PartsOf(Config, item.upgrades.Where(u => u != null).Select(u => u.name))
                .Where(p => WeaponPartPolicy.Fits(p, item.type)).OrderBy(p => p.PartId, StringComparer.Ordinal).ToList();
            if (parts.Count == 0)
            {
                if (old != null)
                    item.baseClass = ItemsDatabase.Instance.getItem(item.type, false);
                return;
            }

            string look = LookOf(parts);
            if (old != null && old.TypeId == item.type && old.Look == look)
                return;
            Build build;
            if (!Builds.TryGetValue(item.type + LookMark + look, out build) || build.Class == null)
                build = Make(item.type, look, parts);
            item.baseClass = build.Class;
            item.ammo = Mathf.Min(item.ammo, build.Class.clipSize);
        }

        /// <summary>The parts by name, in the order of the alphabet.</summary>
        internal static string LookOf(IEnumerable<WeaponPart> parts)
        {
            return string.Join(LookMark.ToString(), parts.Select(p => p.PartId).OrderBy(id => id, StringComparer.Ordinal).ToArray());
        }

        private static Build Make(string typeId, string look, List<WeaponPart> parts)
        {
            InvItem native = ItemsDatabase.Instance.getItem(typeId, false), copy = CopyOf(native);
            copy.damage = Mathf.Max(1, Mathf.RoundToInt(native.damage * WeaponPartPolicy.Factor(parts, p => p.Damage)));
            float spread = WeaponPartPolicy.Factor(parts, p => p.Spread);
            copy.minAim = native.minAim * spread;
            copy.maxAim = native.maxAim * spread;
            copy.handling = native.handling * WeaponPartPolicy.Factor(parts, p => p.Handling);
            copy.recoilAmount = native.recoilAmount * WeaponPartPolicy.Factor(parts, p => p.Recoil);
            copy.attackSoundRange = native.attackSoundRange * WeaponPartPolicy.Factor(parts, p => p.Noise);
            copy.clipSize = WeaponPartPolicy.ClipOf(typeId, parts, native.clipSize);
            copy.fireRate = native.fireRate / WeaponPartPolicy.Factor(parts, p => p.Rate);
            copy.aimFOV = native.aimFOV * WeaponPartPolicy.Factor(parts, p => p.Fov);
            if (native.isMelee)
                Melee(native, copy, parts);
            float zoom = WeaponPartPolicy.Factor(parts, p => p.Zoom);
            if (zoom != 1f)
                copy.zoom = (native.zoom > 0f ? native.zoom : 1f) * zoom;
            if (parts.Any(p => p.Quiet))
            {
                copy.noMuzzleFlash = true;
                copy.muzzlePrefab = null;
            }

            Build build = new Build { TypeId = typeId, Look = look, Parts = parts, Class = copy, Library = native.aniLibrary };
            string shown = WeaponPartArt.ShownInHand(native.aniLibrary, look);
            float[] muzzle = WeaponPartArt.MuzzleShiftOf(native.aniLibrary, shown);
            if (muzzle != null)
                copy.muzzleOffset = native.muzzleOffset + new Vector3(muzzle[0], muzzle[1], 0f) * WeaponPartArt.Magnified;
            if (WeaponPartArt.Has(native.aniLibrary, shown))
                copy.aniLibrary = native.aniLibrary + LookMark + shown;
            Builds[typeId + LookMark + look] = build;
            ByClass[copy] = build;
            return build;
        }

        private static void Melee(InvItem native, InvItem copy, List<WeaponPart> parts)
        {
            float damage = WeaponPartPolicy.Factor(parts, p => p.Damage), stamina = WeaponPartPolicy.Factor(parts, p => p.Stamina), wear = WeaponPartPolicy.Factor(parts, p => p.Wear);
            if (parts.Any(p => p.Burn > 0f))
                copy.emitterPositions = WeaponPartArt.TipsOf(native.aniLibrary, parts.Any(p => p.Reach > 1f)) ?? copy.emitterPositions;
            copy.specialDamage = Mathf.RoundToInt(native.specialDamage * damage);
            copy.barricadeDamage = Mathf.RoundToInt(native.barricadeDamage * damage);
            copy.specialBarricadeDamage = Mathf.RoundToInt(native.specialBarricadeDamage * damage);
            copy.staminaAttackDrain = native.staminaAttackDrain * stamina;
            copy.staminaSpecialAttackDrain = native.staminaSpecialAttackDrain * stamina;
            copy.damageDurabilityDrain = Mathf.RoundToInt(native.damageDurabilityDrain * wear);
            copy.specialDamageDurabilityDrain = Mathf.RoundToInt(native.specialDamageDurabilityDrain * wear);
            copy.barricadeDamageDurabilityDrain = Mathf.RoundToInt(native.barricadeDamageDurabilityDrain * wear);
            copy.specialBarricadeDamageDurabilityDrain = Mathf.RoundToInt(native.specialBarricadeDamageDurabilityDrain * wear);
        }

        private static InvItem CopyOf(InvItem native)
        {
            GameObject copy = UnityEngine.Object.Instantiate(native.gameObject);
            copy.name = native.gameObject.name;
            copy.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(copy);
            return copy.GetComponent<InvItem>();
        }

        /// <summary>What a fitted part is to the game: an upgrade that changes nothing by itself. Null for unknown parts.</summary>
        internal static ItemUpgrade UpgradeFor(string upgradeId)
        {
            ItemUpgrade upgrade;
            if (Upgrades.TryGetValue(upgradeId, out upgrade) && upgrade != null)
                return upgrade;
            if (!GunCondition.Is(upgradeId) && WeaponPartPolicy.Find(Config, WeaponPartPolicy.PartIdOf(upgradeId)) == null)
                return null;
            GameObject holder = new GameObject(upgradeId);
            holder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(holder);
            upgrade = holder.AddComponent<ItemUpgrade>();
            upgrade.damageModifier = upgrade.durabilityModifier = upgrade.staminaModifier = 1f;
            ItemTextOverrides.Name(upgradeId, NameOf(upgradeId));
            return Upgrades[upgradeId] = upgrade;
        }

        /// <summary>The names of all made so far, for a language just loaded.</summary>
        internal static void NameUpgrades()
        {
            foreach (string id in Upgrades.Keys)
                ItemTextOverrides.Name(id, NameOf(id));
        }

        /// <summary>On the card of the weapon.</summary>
        private static string NameOf(string upgradeId)
        {
            if (GunCondition.Is(upgradeId))
                return "CONDITION " + GunCondition.PercentOf(GunCondition.DirtOf(new[] { upgradeId })) + "%";
            WeaponPart part = WeaponPartPolicy.Find(Config, WeaponPartPolicy.PartIdOf(upgradeId));
            string name = part.DisplayName.ToUpperInvariant();
            if (part.Permanent)
                return name;
            int left = WeaponPartPolicy.ShotsLeft(part, upgradeId);
            return left > 0 && left < int.MaxValue ? name + "   " + left + (part.Light > 0 ? " S" : string.Empty) : name;
        }

        /// <summary>How fast this step is played with the weapon in hand.</summary>
        internal static float PaceOf(Player player, string clip)
        {
            bool isReload = clip.StartsWith("Reload", StringComparison.Ordinal), isAttack = clip.StartsWith("Fire", StringComparison.Ordinal);
            if (!isReload && !isAttack && clip != "Aim")
                return 1f;
            Build build = Of(player.currentItem);
            if (build != null && build.Class.isMelee)
                return isReload ? 1f : WeaponPartPolicy.Factor(build.Parts, p => p.Swing);
            return build == null || !isReload && clip != "Fire1" ? 1f : WeaponPartPolicy.Factor(build.Parts, p => clip == "Fire1" ? p.Rate : p.Reload);
        }

        // ---- loose parts ------------------------------------------------------------------

        private const string LooseLike = "pipe_metal";

        internal static void Register(ItemsDatabase database)
        {
            string path;
            if (Config == null || !database.itemsDict.TryGetValue(LooseLike, out path))
                return;
            foreach (WeaponPart part in Config.Parts)
            {
                if (part != null && !string.IsNullOrEmpty(part.ItemTypeId) && !database.itemsDict.ContainsKey(part.ItemTypeId))
                    database.itemsDict.Add(part.ItemTypeId, path);
            }
        }

        /// <summary>Null when this is not a loose part.</summary>
        internal static InvItem LooseItem(ItemsDatabase database, string typeId, bool instantiate)
        {
            WeaponPart part = WeaponPartPolicy.FindByItem(Config, typeId);
            if (part == null)
                return null;
            InvItem template;
            if (!Loose.TryGetValue(typeId, out template) || template == null)
            {
                template = CopyOf(database.getItem(LooseLike, false));
                template.gameObject.name = typeId;
                template.type = typeId;
                template.stackable = false;
                template.maxAmount = 1;
                Loose[typeId] = template;
            }

            if (!instantiate)
                return template;
            GameObject item = UnityEngine.Object.Instantiate(template.gameObject);
            item.SetActive(true);
            return item.GetComponent<InvItem>();
        }

        // ---- shooting ---------------------------------------------------------------------

        /// <summary>How loud the shot is that the player fires at this moment, 1 at any other time.</summary>
        internal static float ShotLoudness = 1f;

        internal static float LoudnessOf(InvItemClass gun)
        {
            Build build = Of(gun);
            return build != null ? WeaponPartPolicy.Factor(build.Parts, p => p.Noise) : 1f;
        }

        /// <summary>Counts one shot or hit on parts that wear.</summary>
        internal static void AfterUse(Player player, InvItemClass gun)
        {
            if (Of(gun) == null)
                return;
            for (int i = 0; i < gun.upgrades.Count; i++)
            {
                string id = gun.upgrades[i] != null ? gun.upgrades[i].name : null, left = WeaponPartPolicy.AfterShot(Config, id);
                if (left == id)
                    continue;
                if (left != null)
                {
                    gun.upgrades[i] = UpgradeFor(left);
                    continue;
                }

                Lose(player, gun, i--, " WORN OUT");
            }
        }

        internal static void TakeOff(Player player, InvItemClass weapon, Func<WeaponPart, bool> which, string news)
        {
            int at = weapon.upgrades.FindIndex(u => u != null && WeaponPartPolicy.PartsOf(Config, new[] { u.name }).Any(which));
            if (at >= 0)
                Lose(player, weapon, at, news);
        }

        private static void Lose(Player player, InvItemClass weapon, int at, string news)
        {
            string id = weapon.upgrades[at].name;
            weapon.upgrades.RemoveAt(at);
            Refresh(weapon);
            if (player.currentItem == weapon)
                player.switchAniLibrary(weapon.baseClass.aniLibrary);
            if (weapon.UIInvItem != null)
                weapon.setUISprite();
            PluginServices.Coordinator?.NotifyContractToast(WeaponPartPolicy.Find(Config, WeaponPartPolicy.PartIdOf(id)).DisplayName.ToUpperInvariant() + news);
        }

        /// <summary>The shot as its parts make it sound. False when they change nothing.</summary>
        internal static bool PlayShot(Player player, bool alone)
        {
            Build build = Of(player.currentItem);
            if (build == null || build.Class.isMelee || !AudioController.IsValidAudioID(build.Class.attackSound))
                return false;
            float volume, pitch;
            WeaponPartPolicy.ShotSound(build.Parts, out volume, out pitch);
            if (volume == 1f && pitch == 1f)
                return false;
            // The game keeps the last sound of his gun, to end it.
            AudioObject last = player.sounds.playedAO;
            if (alone && last != null && last.IsPlaying())
                last.Stop();
            AudioObject sound = player.sounds.playedAO = AudioController.Play(build.Class.attackSound, player.transform, volume);
            if (sound != null)
                sound.pitch = pitch;
            return true;
        }
    }

    [HarmonyPatch(typeof(Player), "ProcessAnims", new Type[0])]
    internal static class WeaponPartPacePatch
    {
        private static void Postfix(Player __instance)
        {
            if (__instance == Player.Instance)
            {
                OilFire.Tick(__instance);
                GunJams.Tick(__instance);
                GunLight.Tick(__instance);
            }

            tk2dSpriteAnimator torso = __instance.torsoAnimator;
            tk2dSpriteAnimationClip clip = torso != null ? torso.CurrentClip : null;
            if (clip == null || clip.name == null)
                return;
            float pace = GunJams.IsClearing(__instance) && clip.name.StartsWith("Reload", StringComparison.Ordinal) ? GunJams.PaceOf(clip) : WeaponBuilds.PaceOf(__instance, clip.name);
            if (pace != 1f)
                torso.ClipFps = clip.fps * pace;
        }
    }

    /// <summary>Walking opens the aim. Stocks and long barrels change by how much.</summary>
    [HarmonyPatch(typeof(Player), "get_DestAim", new Type[0])]
    internal static class WeaponPartWalkSpreadPatch
    {
        private static void Postfix(Player __instance, float ___destAim, ref float __result)
        {
            WeaponBuilds.Build build = __result > ___destAim ? WeaponBuilds.Of(__instance.currentItem) : null;
            if (build != null)
                __result = ___destAim + (__result - ___destAim) * WeaponPartPolicy.Factor(build.Parts, p => p.WalkSpread);
        }
    }

    /// <summary>With some stocks he walks faster while he aims, when he cannot run.</summary>
    [HarmonyPatch(typeof(Player), "getMoveSpeed", new Type[0])]
    internal static class WeaponPartWalkPatch
    {
        private static void Postfix(Player __instance, ref float ___moveSpeed)
        {
            WeaponBuilds.Build build = __instance.aiming && !__instance.aimingReturn && !__instance.running ? WeaponBuilds.Of(__instance.currentItem) : null;
            if (build != null)
                ___moveSpeed *= WeaponPartPolicy.Factor(build.Parts, p => p.AimWalk);
        }
    }

    [HarmonyPatch(typeof(ItemsDatabase), "populateDict", new Type[0])]
    internal static class WeaponPartRegisterPatch
    {
        private static void Postfix(ItemsDatabase __instance)
        {
            WeaponBuilds.Register(__instance);
        }
    }

    [HarmonyPatch(typeof(ItemsDatabase), "getItem", new[] { typeof(string), typeof(bool) })]
    internal static class WeaponPartGetItemPatch
    {
        private static bool Prefix(ItemsDatabase __instance, string type, bool instantiate, ref InvItem __result)
        {
            InvItem part = WeaponBuilds.LooseItem(__instance, type, instantiate);
            if (part == null)
                return true;
            __result = part;
            return false;
        }
    }

    [HarmonyPatch(typeof(ItemsDatabase), "getUpgrade", new[] { typeof(string) })]
    internal static class WeaponPartGetUpgradePatch
    {
        private static bool Prefix(string type, ref ItemUpgrade __result)
        {
            if (!WeaponPartPolicy.IsPart(type) && !GunCondition.Is(type))
                return true;
            __result = WeaponBuilds.UpgradeFor(type);
            return false;
        }
    }

    [HarmonyPatch(typeof(InvItemClass.SaveState), "loadValues", new[] { typeof(InvItemClass) })]
    internal static class WeaponPartLoadPatch
    {
        private static void Postfix(InvItemClass invItem)
        {
            WeaponBuilds.Refresh(invItem);
        }
    }

    [HarmonyPatch(typeof(InvItemClass), "addUpgrade", new[] { typeof(ItemUpgrade) })]
    internal static class WeaponPartAddPatch
    {
        private static void Postfix(InvItemClass __instance)
        {
            InvItem before = __instance.baseClass;
            WeaponBuilds.Refresh(__instance);
            if (__instance.baseClass != before)
                __instance.setUISprite();
        }
    }

    [HarmonyPatch(typeof(InvItemClass), "setUISprite", new Type[0])]
    internal static class WeaponPartIconPatch
    {
        private static void Prefix(InvItemClass __instance)
        {
            WeaponPartArt.NativeIcon(__instance.UIInvItem);
        }

        private static void Postfix(InvItemClass __instance)
        {
            WeaponPartArt.DrawIcon(__instance);
        }
    }

    [HarmonyPatch(typeof(Player), "switchAniLibrary", new[] { typeof(string) })]
    internal static class WeaponPartLibraryPatch
    {
        private static void Prefix(ref string aniName, out string __state)
        {
            __state = null;
            int mark = aniName != null ? aniName.IndexOf(WeaponBuilds.LookMark) : -1;
            if (mark < 0)
                return;
            __state = aniName.Substring(mark + 1);
            aniName = aniName.Substring(0, mark);
        }

        private static void Postfix(Player __instance, string aniName, string __state)
        {
            tk2dSpriteAnimation native = __instance.torsoAnimator.Library;
            // Other clothes have pictures of their own, without parts.
            if (__state == null || native == null || native.name != aniName)
                return;
            tk2dSpriteAnimation made = WeaponPartArt.LibraryFor(native, __state);
            if (made != null)
                __instance.torsoAnimator.Library = made;
        }
    }

    [HarmonyPatch(typeof(Player), "fireWeapon", new Type[0])]
    internal static class WeaponPartShotPatch
    {
        private static bool Prefix(Player __instance, out bool __state)
        {
            __state = GunJams.MayFire(__instance);
            if (__state)
                WeaponBuilds.ShotLoudness = WeaponBuilds.LoudnessOf(__instance.currentItem);
            return __state;
        }

        private static void Postfix(Player __instance, bool __state)
        {
            if (!__state || __instance != Player.Instance)
                return;
            GunJams.AfterShot(__instance);
            WeaponBuilds.AfterUse(__instance, __instance.currentItem);
        }

        private static Exception Finalizer(Exception __exception)
        {
            WeaponBuilds.ShotLoudness = 1f;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Player), "checkFrameTrigger")]
    internal static class WeaponPartSoundPatch
    {
        private static void Prefix(Player __instance, string eventInfo, ref int eventInt)
        {
            if ((eventInt == 999 || eventInt == 998) && eventInfo == "Attack1Sound" && WeaponBuilds.PlayShot(__instance, eventInt == 998))
                eventInt = 0;
        }
    }

    [HarmonyPatch(typeof(Character), "getHit", new[]
    {
        typeof(float), typeof(Transform), typeof(bool), typeof(bool),
        typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool)
    })]
    internal static class WeaponPartDistancePatch
    {
        private static void Prefix(Character __instance, ref float Damage)
        {
            WeaponBuilds.Build build = SkillCombatPatches.InPlayerBulletShot && Player.Instance != null ? WeaponBuilds.Of(Player.Instance.currentItem) : null;
            if (build != null && __instance != null)
                Damage *= WeaponPartPolicy.DamageAt(build.Parts, Raid.RaidWorldUtil.FlatDistance(__instance.transform.position, Player.Instance.transform.position));
        }

        private static void Postfix(Character __instance)
        {
            WeaponBuilds.Build build = SkillCombatPatches.InPlayerBulletShot && Player.Instance != null ? WeaponBuilds.Of(Player.Instance.currentItem) : null;
            float seconds = build != null ? build.Parts.Sum(p => p.Marks) : 0f;
            if (seconds > 0f && __instance != null && __instance.alive && __instance.health > 0f && __instance.npc == null)
                Raid.MarkedMen.Add(__instance, seconds);
        }
    }
}
