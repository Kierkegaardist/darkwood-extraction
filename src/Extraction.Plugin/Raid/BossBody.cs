using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharBase = global::CharBase;
    using Player = global::Player;

    /// <summary>
    /// Takes a boss out of the hands of the game's AI for the length of one move and gives it back afterwards. The pose
    /// is a "custom animation", for which the game itself makes a character stand still.
    /// </summary>
    internal sealed class BossBody
    {
        /// <summary>Walls, trees and standing things: what a running body cannot get through.</summary>
        private const int SolidMask = 1 | 1 << 14 | 1 << 15 | 1 << 24;
        private const int BodyMask = 1 << 11 | 1 << 21;
        private const float Skin = 6f;
        private const float PlayerRadius = 12f;

        private static readonly Collider[] Touched = new Collider[256];
        private static readonly RaycastHit[] Ahead = new RaycastHit[16];

        private readonly List<Renderer> _hidden = new List<Renderer>();
        private readonly List<CharBase> _struck = new List<CharBase>();
        private List<Character.Attack> _attacks;
        private string _clip;
        private bool _wasUnderwater;
        private bool _wasInvulnerable;
        private bool _wasEthereal;

        internal BossBody(Character boss, float damageMultiplier)
        {
            Boss = boss;
            DamageMultiplier = damageMultiplier;
        }

        internal Character Boss { get; }
        internal float DamageMultiplier { get; }
        internal bool Held { get { return _attacks != null; } }
        internal bool IsHidden { get; private set; }
        internal Vector3 Position { get { return Boss.transform.position; } }

        /// <summary>He is not in the middle of anything the game does with him.</summary>
        internal bool IsFree
        {
            get
            {
                return !Boss.attacking && !Boss.gettingHit && !Boss.recoveringFromHit && !Boss.jumping && !Boss.dodging && !Boss.inBearTrap
                    && !Boss.immobilised && !Boss.spawning && !Boss.eating && !Boss.sleeping && !Boss.wakingUp && !Boss.playingCustomAni && !IsDiving;
            }
        }

        private bool IsDiving
        {
            get
            {
                global::Underwater water = Boss.underwater;
                return water != null && (water.isUnderwater || water.waterSubmerging || water.waterEmerging || water.preparingToEmerge);
            }
        }

        internal bool Has(string clip)
        {
            tk2dSpriteAnimator animator = Boss.GetComponent<tk2dSpriteAnimator>();
            return animator != null && animator.Library != null && animator.Library.GetClipByName(clip) != null;
        }

        /// <summary>From here on he neither walks nor attacks by himself.</summary>
        internal void Hold(string clip)
        {
            if (!Held)
            {
                _attacks = Boss.attacks;
                _wasUnderwater = Boss.underwater != null && Boss.underwater.isUnderwater;
                Boss.attacks = new List<Character.Attack>();
            }

            Pose(clip);
        }

        internal void Pose(string clip)
        {
            _clip = Has(clip) ? clip : "Idle";
            Keep();
        }

        /// <summary>The game ends a custom animation whenever he is hit or changes his mind.</summary>
        internal void Keep()
        {
            if (!Held)
                return;
            Boss.customAni = _clip;
            Boss.hasCustomAnimStartEndAnims = false;
            Boss.startingCustomAni = false;
            Boss.endingCustomAni = false;
            Boss.playingCustomAni = true;
        }

        internal void Release()
        {
            if (Boss == null)
                return;
            Hide(false);
            if (!Held)
                return;
            Boss.attacks = _attacks;
            _attacks = null;
            Boss.playingCustomAni = false;
            Boss.customAni = string.Empty;
            // The pictures of diving also tell the game that he is under water, where he would wait for ever.
            if (Boss.underwater != null && Boss.underwater.isUnderwater != _wasUnderwater)
                Boss.underwater.setUnderwater(_wasUnderwater ? 1 : 0);
        }

        internal void Turn(Vector3 toward, float degreesPerSecond)
        {
            Vector3 aim = toward - Position;
            aim.y = 0f;
            if (aim == Vector3.zero)
                return;
            float yaw = Mathf.MoveTowardsAngle(Boss.transform.eulerAngles.y, Quaternion.LookRotation(aim).eulerAngles.y, degreesPerSecond * Time.deltaTime);
            Boss.transform.rotation = Quaternion.Euler(90f, yaw, 0f);
        }

        internal Vector3 Forward
        {
            get
            {
                Vector3 forward = Boss.transform.up;
                forward.y = 0f;
                return forward.normalized;
            }
        }

        /// <summary>Moves him this frame. False when something solid is in the way.</summary>
        internal bool Step(Vector3 direction, float speed)
        {
            float move = speed * Time.deltaTime;
            float radius = Mathf.Max(10f, Boss.colliderRadius * 0.8f);
            Vector3 from = Position;
            int count = Physics.SphereCastNonAlloc(from, radius, direction, Ahead, move + Skin, SolidMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (!Ahead[i].collider.transform.IsChildOf(Boss.transform) && Ahead[i].collider.GetComponentInParent<CharBase>() == null)
                    return false;
            }

            if (!Core.isPointWalkable(from + direction * (move + radius)))
                return false;
            Place(from + direction * move);
            return true;
        }

        internal void Place(Vector3 position)
        {
            position.y = Position.y;
            Boss.transform.position = position;
            if (Boss._rigidBody != null)
            {
                Boss._rigidBody.position = position;
                Boss._rigidBody.velocity = Vector3.zero;
            }
        }

        /// <summary>Out of sight and out of reach.</summary>
        internal void Hide(bool hide)
        {
            if (hide == IsHidden)
                return;
            IsHidden = hide;
            if (hide)
            {
                _wasInvulnerable = Boss.invulnerable;
                _wasEthereal = Boss.ethereal;
                Boss.invulnerable = true;
                Boss.ethereal = true;
                foreach (Renderer part in Boss.GetComponentsInChildren<Renderer>())
                {
                    if (!part.enabled)
                        continue;
                    part.enabled = false;
                    _hidden.Add(part);
                }

                return;
            }

            Boss.invulnerable = _wasInvulnerable;
            Boss.ethereal = _wasEthereal;
            foreach (Renderer part in _hidden)
            {
                if (part != null)
                    part.enabled = true;
            }

            _hidden.Clear();
        }

        /// <summary>A new blow: it may hurt everybody once more.</summary>
        internal void NewBlow()
        {
            _struck.Clear();
        }

        /// <summary>Hurts the player, his men and other enemies around the point, each once per blow. True when it met anybody.</summary>
        internal bool Strike(Vector3 center, float radius, float damage)
        {
            bool met = false;
            foreach (CharBase victim in Within(center, radius))
            {
                if (victim == Boss || _struck.Contains(victim) || !IsEnemy(victim))
                    continue;
                _struck.Add(victim);
                met = true;
                victim.getHit(Mathf.Round(damage * DamageMultiplier), Boss.transform, false, false, true);
            }

            return met;
        }

        /// <summary>Everybody alive in the circle, whatever height its middle is at.</summary>
        internal static List<CharBase> Within(Vector3 center, float radius)
        {
            var found = new List<CharBase>();
            center.y = Core.getYpos(PosType.character, false);
            Player player = Player.Instance;
            if (player != null && player.alive && RaidWorldUtil.FlatDistance(player.transform.position, center) < radius + PlayerRadius)
                found.Add(player);
            int count = Physics.OverlapSphereNonAlloc(center, radius, Touched, BodyMask);
            for (int i = 0; i < count; i++)
            {
                CharBase one = Touched[i].GetComponentInParent<CharBase>();
                if (one != null && one.alive && !found.Contains(one))
                    found.Add(one);
            }

            return found;
        }

        private bool IsEnemy(CharBase victim)
        {
            return victim is Player || TeamMate.Of(victim) != null || FactionCombatAdapter.IsEnemy(Boss, victim);
        }
    }

    /// <summary>Somebody runs faster for a moment. A second time prolongs it instead of adding up.</summary>
    internal sealed class Rush : MonoBehaviour
    {
        private Character _character;
        private float _extra;
        private float _until;

        internal static void On(Character character, float factor, float seconds)
        {
            if (character == null)
                return;
            Rush rush = character.GetComponent<Rush>();
            if (rush == null)
            {
                rush = character.gameObject.AddComponent<Rush>();
                rush._character = character;
            }

            rush.End();
            rush._extra = character.chaseSpeed * (factor - 1f);
            character.chaseSpeed += rush._extra;
            rush._until = Time.time + seconds;
        }

        private void Update()
        {
            if (_extra > 0f && Time.time >= _until)
                End();
        }

        private void End()
        {
            if (_character != null)
                _character.chaseSpeed -= _extra;
            _extra = 0f;
        }
    }
}
