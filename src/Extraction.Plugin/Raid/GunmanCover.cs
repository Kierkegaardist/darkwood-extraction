using System.Collections.Generic;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using CharBase = global::CharBase;
    using Character = global::Character;

    /// <summary>
    /// A gunman of the other side in a fight with someone who has a gun too: he loads behind a tree or a corner and steps
    /// out for a few shots; a hit or a near miss sends him back at once. Whoever comes close, or cannot be hit from there, draws him out for good.
    /// </summary>
    internal sealed class GunmanCover : MonoBehaviour
    {
        /// <summary>The others stand and fire as they always did.</summary>
        private const float Share = 0.75f;
        private const float ThinkSeconds = 0.1f;
        private const float SearchSeconds = 2f;
        private const float PauseSeconds = 5f;
        private const float CheckSeconds = 0.8f;
        private const float IdleSeconds = 4f;
        private const float LeadSeconds = 0.45f;
        private const float LoadSeconds = 2.4f;
        private const float LoadSpread = 1.6f;
        private const float HitPauseSeconds = 6f;
        private const int MostTries = 3;
        private const float PinWidth = 75f;
        private const float PinReach = 800f;
        private const float MostPinned = 10f;
        private const float BraveSeconds = 5f;
        private const float MindSeconds = 4f;
        private const int FewestShots = 2;
        private const int MostShots = 3;
        private const float Near = 12f;
        private const float Speed = 110f;
        private const float TurnSpeed = 420f;

        private static readonly List<GunmanCover> All = new List<GunmanCover>();

        private Character _character;
        private RaidEncounterIdentity _identity;
        private Rigidbody _body;
        private Transform _foe;
        private Vector3 _hidden;
        private Vector3 _open;
        private Vector3 _way;
        private float _movesUntil;
        private float _nextThinkAt;
        private float _nextSearchAt;
        private float _nextCheckAt;
        private float _since;
        private float _loadsUntil;
        private float _nextFlinchAt;
        private float _lastShotAt;
        private float _health;
        private int _shotsLeft;
        private int _tries;
        private Character.Attack.Interval _gun;
        private float _pinnedSince;
        private float _pinnedUntil;
        private float _braveUntil;
        private Transform _minds;
        private float _mindsUntil;
        private bool _stops;

        /// <summary>He fights from cover now.</summary>
        internal bool IsCovering
        {
            get { return _foe != null; }
        }

        internal static void Arm(Character character, Domain.Contracts.IDiagnosticsService diagnostics, string archetype, int level, int seed, string factionId = "")
        {
            if (!ArmedScavConfigurator.TryArm(character, diagnostics, archetype, level, seed, factionId))
                return;
            Attach(character);
        }

        private static void Attach(Character character)
        {
            if (character == null || !character.hasRangedAttack || character.GetComponent<GunmanCover>() != null || Random.value >= Share)
                return;
            character.gameObject.AddComponent<GunmanCover>();
        }

        private void Awake()
        {
            _character = GetComponent<Character>();
            _body = GetComponent<Rigidbody>();
            All.Add(this);
        }

        private void OnDestroy()
        {
            All.Remove(this);
        }

        private void OnDisable()
        {
            Leave(0f);
        }

        private void Update()
        {
            if (_character.alive)
                Stick();
            if (Time.time >= _nextThinkAt)
            {
                _nextThinkAt = Time.time + ThinkSeconds;
                Think();
            }

            // The game lets go of it whenever an animation ends.
            if (_foe != null)
                _character.dontMoveTemporary = _stops = true;
            else if (_stops)
                _character.dontMoveTemporary = _stops = false;
        }

        private void Think()
        {
            Character.Attack.Interval gun = null;
            Character.Attack shot = null;
            if (CanCover())
                FindGun(out shot, out gun);
            Transform target = shot != null ? _character.target : null;
            Vector3 here = transform.position;
            if (target == null || !HasGun(target) || RaidWorldUtil.FlatDistance(here, target.position) < CoverSpots.MinDistance)
            {
                if (_foe != null)
                    Leave(0f);
                return;
            }

            if (Time.time < _movesUntil || _character.attacking)
                return;
            Vector3 enemy = target.position;
            if (_foe != target || Time.time >= _nextCheckAt && !CoverSpots.IsGood(enemy, _hidden, _open, shot.maxAttackDistance))
            {
                Leave(0f);
                if (Time.time < _nextSearchAt)
                    return;
                _nextSearchAt = Time.time + SearchSeconds;
                if (!CoverSpots.TryFind(here, enemy, shot.maxAttackDistance, IsFree, out _hidden, out _open))
                    return;
                _foe = target;
                _gun = gun;
                _since = Time.time;
                _lastShotAt = gun.lastTimeAttacked;
                _health = _character.health;
                _shotsLeft = Random.Range(FewestShots, MostShots + 1);
            }

            if (Time.time >= _nextCheckAt)
                _nextCheckAt = Time.time + CheckSeconds;
            if (gun.lastTimeAttacked > _lastShotAt)
            {
                _lastShotAt = gun.lastTimeAttacked;
                _shotsLeft--;
            }

            bool isHit = _character.health < _health && Time.time >= _nextFlinchAt;
            _health = _character.health;
            if (isHit)
                _nextFlinchAt = Time.time + HitPauseSeconds;
            if ((_shotsLeft <= 0 || isHit) && Time.time >= _loadsUntil)
            {
                _loadsUntil = Time.time + LoadSeconds + Random.value * LoadSpread;
                _shotsLeft = Random.Range(FewestShots, MostShots + 1);
                // Darkwood holds his next shot back until then.
                gun.interval = Mathf.Max(gun.interval, _loadsUntil - gun.lastTimeAttacked);
            }

            bool loads = Time.time < _loadsUntil - LeadSeconds;
            Vector3 to = loads ? _hidden : _open;
            if (RaidWorldUtil.FlatDistance(here, to) > Near)
            {
                if (!CoverSpots.IsStraightWay(here, to))
                    to = loads ? _open : _hidden;
                Vector3 way = to - here;
                way.y = 0f;
                if (way.magnitude <= Near || ++_tries > MostTries || !CoverSpots.IsStraightWay(here, to))
                {
                    Leave(PauseSeconds);
                    return;
                }

                _way = way.normalized;
                _movesUntil = Time.time + way.magnitude / Speed;
                return;
            }

            _tries = 0;
            if (!loads && Time.time - Mathf.Max(gun.lastTimeAttacked + gun.interval, _since) > IdleSeconds)
                Leave(PauseSeconds);
        }

        /// <summary>Whoever hears it pass keeps his head down for a while.</summary>
        internal static void OnShot(Transform shooter, Vector3 from, Vector3 way, float seconds)
        {
            if (All.Count == 0 || shooter == null)
                return;
            way.y = 0f;
            way.Normalize();
            CharBase one = shooter.GetComponent<CharBase>();
            foreach (GunmanCover man in All)
            {
                if (man.transform == shooter || !man._character.alive || man._character.target == null || one != null && !man._character.attacksFaction(one.faction))
                    continue;
                Vector3 to = man.transform.position - from;
                to.y = 0f;
                float along = Vector3.Dot(to, way);
                if (along > 0f && along < PinReach && (to - way * along).magnitude < PinWidth)
                {
                    man.Mind(shooter);
                    man.Pin(seconds);
                }
            }
        }

        /// <summary>He minds whoever fires at him, unless someone else is upon him.</summary>
        private void Mind(Transform shooter)
        {
            Transform target = _character.target;
            if (target == shooter)
                _mindsUntil = Time.time + MindSeconds;
            if (target == shooter || _foe != null && Time.time < _mindsUntil && _minds != shooter || !CanCover() || RaidWorldUtil.FlatDistance(transform.position, target.position) < CoverSpots.MinDistance)
                return;
            Leave(0f);
            _nextSearchAt = 0f;
            _minds = shooter;
            _mindsUntil = Time.time + MindSeconds;
            Stick();
        }

        /// <summary>Darkwood would have him turn to someone else several times a second.</summary>
        private void Stick()
        {
            Transform one = _foe != null ? _foe : Time.time < _mindsUntil ? _minds : null;
            Transform target = _character.target;
            if (one == null || target == one || target == null || RaidWorldUtil.FlatDistance(transform.position, target.position) < CoverSpots.MinDistance)
                return;
            CharBase body = one.GetComponent<CharBase>();
            if (body == null || !body.alive || body.invisible)
                return;
            _character.target = one;
            _character.superTarget = one;
        }

        /// <summary>Nobody can be kept down for good: after a while he risks a few shots.</summary>
        private void Pin(float seconds)
        {
            if (_gun == null)
                FindGun(out _, out _gun);
            if (_gun == null || Time.time < _braveUntil)
                return;
            if (Time.time > _pinnedUntil)
                _pinnedSince = Time.time;
            if (Time.time - _pinnedSince > MostPinned)
            {
                _braveUntil = Time.time + BraveSeconds;
                return;
            }

            _pinnedUntil = Time.time + seconds;
            _loadsUntil = Mathf.Max(_loadsUntil, _pinnedUntil + LeadSeconds);
            _gun.interval = Mathf.Max(_gun.interval, _loadsUntil - _gun.lastTimeAttacked);
        }

        private bool CanCover()
        {
            if (_character == null || !_character.alive || _character.dying || _character.target == null || _character.inBearTrap || !_character.hasRangedAttack
                || _character.behaviour != Character.Behaviour.chasingTarget || TeamMate.Of(this) != null)
                return false;
            if (_identity == null)
                _identity = GetComponent<RaidEncounterIdentity>();
            return _identity == null || !_identity.Wounded;
        }

        private void FindGun(out Character.Attack shot, out Character.Attack.Interval interval)
        {
            shot = null;
            interval = null;
            foreach (Character.Attack attack in _character.attacks)
            {
                if (attack.minAttackDistance > 0 && (shot == null || attack.maxAttackDistance > shot.maxAttackDistance))
                    shot = attack;
            }

            if (shot != null)
            {
                string type = string.IsNullOrEmpty(shot.intervalType) ? shot.name : shot.intervalType;
                interval = _character.attackIntervals.Find(one => one.name == type);
            }

            if (interval == null)
                shot = null;
        }

        /// <summary>Against an axe he had better keep his distance than stand behind a tree.</summary>
        private static bool HasGun(Transform target)
        {
            Player player = Player.Instance;
            if (player != null && target == player.transform)
                return !global::InvItemClass.isNull(player.currentItem) && player.currentItem.baseClass != null && player.currentItem.baseClass.isFirearm;
            Character other = target.GetComponent<Character>();
            return other != null && other.alive && other.hasRangedAttack;
        }

        private bool IsFree(Vector3 spot)
        {
            foreach (GunmanCover other in All)
            {
                if (other != this && other != null && (other._foe != null && RaidWorldUtil.FlatDistance(other._hidden, spot) < CoverSpots.BodyRadius * 2f
                    || RaidWorldUtil.FlatDistance(other.transform.position, spot) < CoverSpots.BodyRadius * 2f))
                    return false;
            }

            return true;
        }

        private void Leave(float pause)
        {
            _foe = null;
            _tries = 0;
            _movesUntil = 0f;
            _nextSearchAt = Mathf.Max(_nextSearchAt, Time.time + pause);
        }

        private void FixedUpdate()
        {
            if (_foe == null || _body == null || Time.time >= _movesUntil || _character.attacking || _character.gettingHit)
                return;
            _body.velocity = new Vector3(_way.x * Speed, _body.velocity.y, _way.z * Speed);
        }

        // After Darkwood's own turning: he keeps his eyes on the enemy.
        private void LateUpdate()
        {
            if (_foe == null || _character.dontRotate || Time.timeScale <= 0f)
                return;
            Vector3 way = _foe.position - transform.position;
            way.y = 0f;
            if (way.sqrMagnitude < 1f)
                return;
            Quaternion rotation = Quaternion.Euler(90f, Mathf.MoveTowardsAngle(transform.eulerAngles.y, Mathf.Atan2(way.x, way.z) * Mathf.Rad2Deg, TurnSpeed * Time.deltaTime), 0f);
            transform.rotation = rotation;
            if (_body != null)
                _body.rotation = rotation;
        }
    }
}
