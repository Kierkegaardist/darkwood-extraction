using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using MeleeSensor = global::MeleeSensor;

    /// <summary>
    /// A blow that hits exactly what its picture touches (content/hits.json), step by step. Darkwood itself puts a box in front
    /// of the attacker, whatever he swings. That box is still there for doors, windows and furniture.
    /// </summary>
    internal sealed class PictureBlow : MonoBehaviour
    {
        private const int SensorEvent = 997;
        /// <summary>The layers of the living: themselves and their hit colliders.</summary>
        private const int LivingMask = 1 << 11 | 1 << 21;
        /// <summary>What the player's shoulders fill, in world units. His collider is wider.</summary>
        private const float PlayerRadius = 20f;
        private const int AheadDegrees = 21;
        /// <summary>He swings when the target is this far within reach.</summary>
        private const float Margin = 4f;

        private static readonly Collider[] Near = new Collider[64];
        private static readonly HashSet<MeleeSensor> ForThings = new HashSet<MeleeSensor>();
        private static Dictionary<string, Dictionary<string, List<List<int[]>>>> _shapes;
        private static bool _spawning;

        private Character _attacker;
        private tk2dSpriteAnimator _animator;
        private tk2dSpriteAnimationClip _clip;
        private List<List<int[]>> _steps;
        private int _start;
        /// <summary>By a longer or shorter handle.</summary>
        private float _farther = 1f;
        private int _next;
        private Character.SensorType _blow;
        private MeleeSensor _sensor;
        private readonly HashSet<Component> _struck = new HashSet<Component>();
        private readonly HashSet<string> _fitted = new HashSet<string>();

        private static Dictionary<string, Dictionary<string, List<List<int[]>>>> Shapes
        {
            get
            {
                if (_shapes != null)
                    return _shapes;
                try
                {
                    _shapes = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, List<List<int[]>>>>>(
                        File.ReadAllText(Path.Combine(PluginServices.PluginDirectory, "content", "hits.json")));
                }
                catch (Exception ex)
                {
                    PluginServices.Diagnostics?.LogWarning("Encounters: hits.json is unusable, blows stay Darkwood's: " + ex.Message);
                }

                return _shapes = _shapes ?? new Dictionary<string, Dictionary<string, List<List<int[]>>>>();
            }
        }

        /// <summary>How far away the middle of a man may be to be hit by all blows of these animations. 0 if unknown.</summary>
        internal static int ReachOf(string animations, float farther = 1f)
        {
            Dictionary<string, List<List<int[]>>> blows;
            if (animations == null || !Shapes.TryGetValue(animations, out blows))
                return 0;
            return blows.Values.Min(steps => WorldReach(steps, 2f * farther, PlayerRadius));
        }

        private static int WorldReach(IEnumerable<List<int[]>> steps, float scale, float radius)
        {
            return Mathf.FloorToInt(BlowShape.ReachAhead(steps.Cast<IList<int[]>>(), AheadDegrees) * scale + radius - Margin);
        }

        /// <summary>The living are left to the picture, everything else to the box.</summary>
        internal static bool Decides(MeleeSensor sensor, Collider struck)
        {
            return ForThings.Contains(sensor) && struck.GetComponentInParent<global::CharBase>() != null;
        }

        private static bool TryBegin(Character attacker, Character.SensorType blow)
        {
            tk2dSpriteAnimator animator = attacker.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimationClip clip = animator != null ? animator.CurrentClip : null;
            if (clip == null || clip.Empty || blow.sensor == null)
                return false;
            WeaponLook look = WeaponLook.Of(animator);
            string name = look == null ? animator.Library.name : look.Men != null && MenArt.Owns(clip.frames[0].spriteCollection) ? look.Men : look.Native;
            Dictionary<string, List<List<int[]>>> blows;
            if (name == null || !Shapes.TryGetValue(name, out blows))
                return false;
            // The animator may have run past the step it reports.
            int start = Mathf.Min(animator.CurrentFrame, clip.frames.Length - 1);
            while (start >= 0 && !(clip.frames[start].triggerEvent && clip.frames[start].eventInt == SensorEvent && clip.frames[start].eventInfo == blow.name))
                start--;
            List<List<int[]>> steps;
            if (start < 0 || !blows.TryGetValue(clip.name + ":" + start, out steps))
                return false;
            PictureBlow own = attacker.GetComponent<PictureBlow>();
            if (own == null)
                own = attacker.gameObject.AddComponent<PictureBlow>();
            own._attacker = attacker;
            own._animator = animator;
            own._clip = clip;
            own._steps = steps;
            own._farther = WeaponPartPolicy.Factor(FittedParts.On(attacker, true), p => p.Reach);
            own._start = start;
            own._next = 0;
            own._blow = blow;
            GameObject box = blow.sensor as GameObject;
            own._sensor = box != null ? box.GetComponent<MeleeSensor>() : null;
            own._struck.Clear();
            own.FitDistance(blows);
            own.enabled = true;
            return true;
        }

        /// <summary>From now on he only swings at what this blow can reach.</summary>
        private void FitDistance(Dictionary<string, List<List<int[]>>> blows)
        {
            int number;
            if (!_fitted.Add(_clip.name) || !_clip.name.StartsWith("Attack", StringComparison.Ordinal) || !int.TryParse(_clip.name.Substring(6), out number)
                || _attacker.attacks == null || number < 1 || number > _attacker.attacks.Count)
                return;
            // A leap carries him there.
            for (int i = 0; i <= _start; i++)
            {
                tk2dSpriteAnimationFrame frame = _clip.frames[i];
                if (frame.triggerEvent && (frame.eventInfo == "Move" || frame.eventInfo == "PushRelative" || frame.eventInfo == "Teleport") && frame.eventFloat > 0f)
                    return;
            }

            float scale = Mathf.Abs(_animator.Sprite.scale.y * transform.lossyScale.y);
            int reach = WorldReach(blows.Where(one => one.Key.StartsWith(_clip.name + ":", StringComparison.Ordinal)).SelectMany(one => one.Value), scale * _farther, PlayerRadius);
            Character.Attack attack = _attacker.attacks[number - 1];
            // One that is hemmed in keeps what it has: it does not walk up to anybody.
            if (reach <= PlayerRadius * 2f || reach >= attack.maxAttackDistance || reach <= attack.minAttackDistance)
                return;
            attack.maxAttackDistance = reach;
            int longest = _attacker.attacks.Where(one => one.minAttackDistance <= 0).Select(one => one.maxAttackDistance).DefaultIfEmpty(reach).Max();
            _attacker.wantToAttackDistance = Math.Min(_attacker.wantToAttackDistance, longest);
        }

        private void LateUpdate()
        {
            if (_steps == null)
            {
                enabled = false;
                return;
            }

            int now = _animator != null && _attacker != null && _attacker.alive && !_attacker.gettingHit && _animator.CurrentClip == _clip ? _animator.CurrentFrame - _start : -1;
            if (now < 0)
            {
                _steps = null;
                return;
            }

            // Every step that has been on screen since, the present one for as long as it is.
            for (int step = _next; step <= now && step < _steps.Count; step++)
                Sweep(_steps[step]);
            _next = Math.Max(_next, now);
            if (now >= _steps.Count)
                _steps = null;
        }

        private void Sweep(List<int[]> sweep)
        {
            if (sweep.Count == 0)
                return;
            Vector3 scale = _animator.Sprite.scale;
            float size = Mathf.Abs(scale.y * transform.lossyScale.y) * _farther;
            int count = Physics.OverlapSphereNonAlloc(transform.position, sweep.Max(slice => slice[2]) * size + PlayerRadius, Near, LivingMask, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                global::CharBase victim = Near[i].GetComponentInParent<global::CharBase>();
                if (victim == null || victim.transform == transform || !victim.alive && !(victim is Character) || _struck.Contains(victim))
                    continue;
                Vector3 from, to;
                float radius;
                Outline(victim, out from, out to, out radius);
                Vector2 a = OnPicture(from, scale), b = OnPicture(to, scale);
                if (!BlowShape.Touches(sweep, a.x, a.y, b.x, b.y, radius / size))
                    continue;
                if (_sensor != null && !_sensor.doesNotNeedLineOfSight && !global::Core.canSeeAttack(transform, Near[i].transform))
                    continue;
                if (!TeamPatches.MeleeSensorPatch.MayHit(transform, Near[i]))
                    continue;
                _struck.Add(victim);
                Hurt(victim);
                if (_steps == null)
                    return;
            }
        }

        private Vector2 OnPicture(Vector3 place, Vector3 scale)
        {
            Vector3 local = transform.InverseTransformPoint(place);
            return new Vector2(local.x / scale.x, local.y / scale.y) / _farther;
        }

        /// <summary>What there is of him to see from above: a line with a radius.</summary>
        private static void Outline(global::CharBase victim, out Vector3 from, out Vector3 to, out float radius)
        {
            Transform place = victim.transform;
            from = to = place.position;
            radius = PlayerRadius;
            CapsuleCollider body = victim is Character ? victim.GetComponent<CapsuleCollider>() : null;
            if (body == null)
                return;
            Vector3 size = place.lossyScale;
            radius = Mathf.Max(body.radius * Mathf.Abs(size.x), 1f);
            Vector3 axis = body.direction == 0 ? place.right : body.direction == 1 ? place.up : place.forward;
            float half = Mathf.Max(0f, body.height * 0.5f * Mathf.Abs(size.y) - radius);
            Vector3 middle = place.TransformPoint(body.center);
            from = middle - axis * half;
            to = middle + axis * half;
        }

        /// <summary>As Darkwood's own box does it.</summary>
        private void Hurt(global::CharBase victim)
        {
            int damage = (int)(_blow.damage * _attacker.strengthModifier);
            Player player = victim as Player;
            Character other = victim as Character;
            if (player != null)
            {
                if (_sensor != null && _sensor.shadowSensor)
                    player.getHitByShadow(_blow.damage);
                else
                    player.getHit(damage);
            }
            else if (other != null)
            {
                if (other.ethereal || !other.alive && !(other.hasPreDeath && other.health > 0f) || other.isUnderwater || other.isUnderground
                    || other.flier != null && other.flier.inFlight && !other.flier.diving || !_attacker.attacksFaction(other.faction))
                    return;
                other.getHit(damage, transform, _attacker.canCutInHalf, false, true);
            }

            // Not for those he does not fight: they are only in the way.
            FittedParts.OnBlow(_attacker, victim);
            if (_sensor == null || _sensor.effects == null)
                return;
            foreach (InvItemEffect effect in _sensor.effects)
            {
                if (effect == null)
                    continue;
                if (player != null)
                    player.effects.activate(effect);
                else if (other != null)
                    other.effects.activate(effect);
            }
        }

        [HarmonyPatch(typeof(Character), "melee", new[] { typeof(Character.SensorType) })]
        internal static class MeleePatch
        {
            private static void Prefix(Character __instance, Character.SensorType _sensorType)
            {
                try
                {
                    _spawning = PluginServices.Coordinator?.CurrentProfile != null && TryBegin(__instance, _sensorType);
                }
                catch (Exception ex)
                {
                    _spawning = false;
                    PluginServices.Diagnostics?.LogWarning("Encounters: a blow of " + __instance.name + " stays Darkwood's: " + ex.Message);
                }
            }

            private static void Finalizer()
            {
                _spawning = false;
            }
        }

        [HarmonyPatch(typeof(MeleeSensor), "OnSpawned", new Type[0])]
        internal static class SensorPatch
        {
            private static void Postfix(MeleeSensor __instance)
            {
                if (_spawning)
                    ForThings.Add(__instance);
                else
                    ForThings.Remove(__instance);
            }
        }
    }
}
