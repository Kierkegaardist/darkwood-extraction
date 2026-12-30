using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Puts a knife, a sickle, a stick, an axe or a shovel into the hands of the plain villager, with a swing of its
    /// own. Darkwood has men with a board, a torch and a pitchfork itself.
    /// </summary>
    internal static class MeleeArms
    {
        private const string ModelPath = "Prefabs/Characters/";
        // The event numbers of Character.checkFrameTrigger.
        private const int SoundEvent = 999;
        private const int SensorEvent = 997;

        private static readonly Dictionary<string, WeaponLook> Looks = new Dictionary<string, WeaponLook>(StringComparer.OrdinalIgnoreCase);

        /// <summary>He holds this weapon on the body of the plain villager.</summary>
        internal static bool Knows(string typeId)
        {
            HeldWeaponArt art = HeldWeaponArt.Load();
            string picture = art != null ? art.PictureOf(typeId) : null;
            return picture != null && art.Swings.ContainsKey(picture) && StatsOf(typeId) != null;
        }

        private static EnemyMelee StatsOf(string typeId)
        {
            return ArmsPolicy.FindMelee(PluginServices.Catalog?.Arms, typeId);
        }

        /// <summary>Gives an enemy the weapon. False when he keeps what he has.</summary>
        internal static bool Arm(Character character, string typeId, List<string> upgrades)
        {
            List<WeaponPart> parts = WeaponPartPolicy.PartsOf(PluginServices.Catalog?.WeaponParts, upgrades);
            if (!Knows(typeId) || !Arm(character, typeId, ArmsPolicy.With(StatsOf(typeId), parts).Damage, parts))
                return false;
            OwnWeapon.Mark(character, typeId, 1, upgrades);
            return true;
        }

        internal static bool Arm(Character character, string typeId, int damage, IEnumerable<WeaponPart> parts)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            WeaponLook look = animator != null ? LookOf(typeId, animator.Library, parts) : null;
            if (look == null)
                return false;
            List<Character.Attack> attacks = ArmedScavConfigurator.CloneAttacks(character);
            List<Character.SensorType> sensors = ArmedScavConfigurator.CloneSensors(character);
            character.wantToAttackDistance = Fit(typeId, damage, attacks, sensors, parts);
            character.attacks = attacks;
            character.sensorTypes = sensors;
            animator.Library = look.Armed;
            HeldWeapon.Attach(character);
            return true;
        }

        /// <summary>Speed, reach and damage of the weapon for the villager's own blows. Returns the reach.</summary>
        internal static int Fit(string typeId, int damage, List<Character.Attack> attacks, List<Character.SensorType> sensors, IEnumerable<WeaponPart> parts)
        {
            List<WeaponPart> fitted = new List<WeaponPart>(parts);
            EnemyMelee stats = ArmsPolicy.With(StatsOf(typeId), fitted);
            // What is longer than an arm hits as far as Darkwood's man with the board.
            GameObject board = stats.Long ? Resources.Load(ModelPath + PeopleRoster.PlankModel) as GameObject : null;
            Character.SensorType reach = board != null ? board.GetComponent<Character>().sensorTypes[0] : null;
            foreach (Character.SensorType sensor in sensors)
            {
                if (sensor.isRanged)
                    continue;
                sensor.damage = damage;
                if (reach != null)
                    sensor.sensor = reach.sensor;
            }

            int reachOfPicture = PictureBlow.ReachOf(MenArt.NameFor(typeId), WeaponPartPolicy.Factor(fitted, p => p.Reach));
            foreach (Character.Attack attack in attacks)
            {
                attack.maxAttackDistance = reachOfPicture > 0 ? Math.Min(stats.Reach, reachOfPicture) : stats.Reach;
                attack.recoverTime = stats.Recover;
            }

            return reachOfPicture > 0 ? Math.Min(stats.Reach, reachOfPicture) : stats.Reach;
        }

        /// <summary>Null for any body but the plain villager's.</summary>
        internal static WeaponLook LookOf(string typeId, tk2dSpriteAnimation source, IEnumerable<WeaponPart> parts)
        {
            WeaponLook look;
            string shown = FittedParts.Shown(MenArt.NameFor(typeId), parts), key = typeId + "+" + shown;
            if (Looks.TryGetValue(key, out look))
                return look;
            HeldWeaponArt art = HeldWeaponArt.Load();
            tk2dSpriteAnimationClip aim = source != null ? source.GetClipByName("PistolAim") : null;
            tk2dSpriteAnimationClip fists = source != null ? source.GetClipByName("Attack1") : null;
            string picture = art != null ? art.PictureOf(typeId) : null;
            HeldWeaponArt.Swing swing;
            if (aim == null || aim.Empty || fists == null || fists.Empty || picture == null || !art.Swings.TryGetValue(picture, out swing))
                return null;
            string sensor = null;
            foreach (tk2dSpriteAnimationFrame frame in fists.frames)
            {
                if (frame.triggerEvent && frame.eventInt == SensorEvent)
                    sensor = frame.eventInfo;
            }

            look = WeaponLook.CreateMen(typeId, shown, typeId, source, source.clips, art.GroupOf(picture), sensor, null);
            if (look != null)
                return Looks[key] = look;
            tk2dSpriteCollectionData sheet = aim.frames[0].spriteCollection;
            tk2dSpriteAnimationClip[] clips = new tk2dSpriteAnimationClip[source.clips.Length];
            List<tk2dSpriteAnimationClip> blows = new List<tk2dSpriteAnimationClip>();
            for (int i = 0; i < clips.Length; i++)
            {
                tk2dSpriteAnimationClip clip = source.clips[i];
                if (clip != null && (clip.name == "Attack1" || clip.name == "Attack2"))
                {
                    clip = Blow(clip.name, swing, sheet, sensor);
                    if (clip == null)
                        return null;
                    blows.Add(clip);
                }
                else
                {
                    clip = WeaponLook.Suited(clip, art.GroupOf(picture), sheet);
                }

                clips[i] = clip;
            }

            look = WeaponLook.Create(typeId, clips, source.clips);
            look.Native = source.name;
            foreach (tk2dSpriteAnimationClip blow in blows)
                look.Steps[blow] = swing.Steps;
            return Looks[key] = look;
        }

        private static tk2dSpriteAnimationClip Blow(string name, HeldWeaponArt.Swing swing, tk2dSpriteCollectionData sheet, string sensor)
        {
            tk2dSpriteAnimationFrame[] frames = new tk2dSpriteAnimationFrame[swing.Steps.Count];
            for (int i = 0; i < frames.Length; i++)
            {
                frames[i] = new tk2dSpriteAnimationFrame();
                if (!WeaponLook.SetPicture(frames[i], sheet, (string)swing.Steps[i][0]))
                    return null;
            }

            // As in the blows with a board.
            ArmedScavConfigurator.SetEvent(frames[swing.Hit - 3], "human_growl_attack", SoundEvent);
            ArmedScavConfigurator.SetEvent(frames[swing.Hit - 1], "woosh_01", SoundEvent);
            ArmedScavConfigurator.SetEvent(frames[swing.Hit], sensor, SensorEvent);
            return new tk2dSpriteAnimationClip { name = name, fps = swing.Fps, wrapMode = tk2dSpriteAnimationClip.WrapMode.Once, frames = frames };
        }
    }
}
