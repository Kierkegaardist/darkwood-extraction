using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;

    /// <summary>
    /// Everything that makes one of Darkwood's people a gunman or a man with a pitchfork: his pictures, his attacks and
    /// what they do. The models share their clips, so a man can change from one to the other.
    /// </summary>
    internal sealed class WeaponStance
    {
        private const string ModelPath = "Prefabs/Characters/";
        private const string IdleClip = "Idle";
        private const string IntervalName = "extraction_melee";

        private tk2dSpriteAnimation _library;
        private List<Character.Attack> _attacks;
        private List<Character.SensorType> _sensors;
        private List<Character.Attack.Interval> _intervals;
        private bool _ranged;
        private bool _skirmisher;
        private int _reach;

        /// <summary>What he has in his hands now.</summary>
        internal static WeaponStance Of(Character character)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            return animator == null || animator.Library == null ? null : new WeaponStance
            {
                _library = animator.Library,
                _attacks = character.attacks,
                _sensors = character.sensorTypes,
                _intervals = character.attackIntervals,
                _ranged = character.hasRangedAttack,
                _skirmisher = character.skirmisher,
                _reach = character.wantToAttackDistance
            };
        }

        /// <summary>How that model fights hand to hand, with this damage. Null without such a model.</summary>
        internal static WeaponStance OfModel(string model, string typeId, int damage, IEnumerable<Domain.Services.WeaponPart> parts)
        {
            GameObject prefab = Resources.Load(ModelPath + model) as GameObject;
            Character source = prefab != null ? prefab.GetComponent<Character>() : null;
            tk2dSpriteAnimator animator = prefab != null ? prefab.GetComponent<tk2dSpriteAnimator>() : null;
            if (source == null || animator == null || animator.Library == null)
                return null;
            WeaponStance stance = new WeaponStance
            {
                _library = animator.Library,
                _attacks = ArmedScavConfigurator.CloneAttacks(source),
                _sensors = ArmedScavConfigurator.CloneSensors(source).FindAll(sensor => !sensor.isRanged),
                _intervals = new List<Character.Attack.Interval>()
            };
            foreach (Character.SensorType sensor in stance._sensors)
                sensor.damage = damage;
            if (MeleeArms.Knows(typeId))
            {
                WeaponLook look = MeleeArms.LookOf(typeId, stance._library, parts);
                if (look != null)
                {
                    MeleeArms.Fit(typeId, damage, stance._attacks, stance._sensors, parts);
                    stance._library = look.Armed;
                }
            }

            for (int i = 0; i < stance._attacks.Count; i++)
            {
                Character.Attack attack = stance._attacks[i];
                attack.intervalType = IntervalName + i;
                stance._intervals.Add(new Character.Attack.Interval { name = attack.intervalType, lastTimeAttacked = -999f });
                stance._reach = Math.Max(stance._reach, attack.maxAttackDistance);
            }

            return stance._attacks.Count == 0 || stance._sensors.Count == 0 ? null : stance;
        }

        /// <summary>He goes on with the step he was in.</summary>
        internal void Apply(Character character)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip before = animator.CurrentClip;
            animator.Library = _library;
            tk2dSpriteAnimationClip clip = before != null ? _library.GetClipByName(before.name) : null;
            if (clip == null || clip.Empty)
                clip = _library.GetClipByName(IdleClip);
            if (clip != null && !clip.Empty && clip != before)
                animator.Play(clip);
            // He was turning to strike with the other weapon: these hands do not know that blow, and he would never end it.
            character.turningToMatchTargetRotation = false;
            character.attacks = _attacks;
            character.sensorTypes = _sensors;
            character.attackIntervals = _intervals;
            character.hasRangedAttack = _ranged;
            character.skirmisher = _skirmisher;
            character.wantToAttackDistance = _reach;
        }
    }
}
