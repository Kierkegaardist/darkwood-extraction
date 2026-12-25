using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Bullet = global::Bullet;
    using Character = global::Character;
    using CharBase = global::CharBase;
    using FastProjectile = global::FastProjectile;
    using MoveMe = global::MoveMe;

    /// <summary>Gives a rock-throwing Redneck02 a pistol, and scales boss stats. Only touches the given instance.</summary>
    public static class ArmedScavConfigurator
    {
        private const string BulletPrefabPath = "Prefabs/FX/BulletPistol";

        // Redneck02 throws rocks for 15 damage at 150-400 range with a 2 second recovery.
        private const int BulletDamage = 16;
        private const int MinShotDistance = 120;
        private const int MaxShotDistance = 520;
        private const float ShotRecoverSeconds = 1.4f;
        private const float ShotIntervalSeconds = 2.8f;
        private const float SpreadDegrees = 5f;
        private const int FarView = 600;
        private const int NearView = 350;

        private static readonly List<GameObject> LiveBullets = new List<GameObject>();
        private static GameObject _nursery;
        private static GameObject _bulletTemplate;
        private static bool _missingReported;

        /// <summary>False when the character has no ranged attack, or when it keeps its rocks.</summary>
        public static bool TryArm(Character character, IDiagnosticsService diagnostics)
        {
            if (character == null)
                return false;

            Character.SensorType ranged = null;
            List<Character.SensorType> sensors = CloneSensors(character);
            foreach (Character.SensorType sensor in sensors)
            {
                if (sensor.isRanged && ranged == null)
                    ranged = sensor;
            }

            // The plain Redneck has melee sensors and animations only; it stays the group's melee fighter.
            if (ranged == null)
                return false;

            GameObject template = GetBulletTemplate(diagnostics);
            if (template == null)
                return false;

            ranged.sensor = template;
            ranged.damage = Math.Max(ranged.damage, BulletDamage);
            character.sensorTypes = sensors;

            // Order matters: attack N plays the animation "AttackN", whose frame event names the sensor to fire.
            List<Character.Attack> attacks = CloneAttacks(character);
            Character.Attack shot = null;
            foreach (Character.Attack attack in attacks)
            {
                if (attack.minAttackDistance > 0 && (shot == null || attack.maxAttackDistance > shot.maxAttackDistance))
                    shot = attack;
            }

            if (shot != null)
            {
                shot.minAttackDistance = MinShotDistance;
                shot.maxAttackDistance = MaxShotDistance;
                shot.recoverTime = ShotRecoverSeconds;
                shot.attackInterval = ShotIntervalSeconds;
                character.wantToRangedAttackDistance = MaxShotDistance;
            }

            character.attacks = attacks;
            character.hasRangedAttack = true;
            character.accuracy = SpreadDegrees;
            character.farViewDistance = Math.Max(character.farViewDistance, FarView);
            character.nearViewDistance = Math.Max(character.nearViewDistance, NearView);
            return true;
        }

        /// <summary>
        /// Scales health and every attack. Call after <see cref="TryArm"/> so the bullet damage is scaled too.
        /// strengthModifier is not used: it only affects melee, and status effects reset it to 1.
        /// </summary>
        public static void ApplyStatMultipliers(Character ch, float healthMult, float damageMult)
        {
            if (ch == null)
                return;

            if (healthMult > 0f)
            {
                ch.maxHealth *= healthMult;
                ch.preDeathMaxHealth *= healthMult;
                // Still 0 right after spawning; Character.init fills it from maxHealth.
                ch.Health *= healthMult;
            }

            if (damageMult > 0f)
            {
                List<Character.SensorType> sensors = CloneSensors(ch);
                foreach (Character.SensorType sensor in sensors)
                {
                    sensor.damage = Mathf.RoundToInt(sensor.damage * damageMult);
                    sensor.barricadeDamage = Mathf.RoundToInt(sensor.barricadeDamage * damageMult);
                }

                ch.sensorTypes = sensors;
                ch.aroundMeDamage = Mathf.RoundToInt(ch.aroundMeDamage * damageMult);
            }
        }

        public static void Cleanup()
        {
            foreach (GameObject bullet in LiveBullets)
            {
                if (bullet != null)
                    UnityEngine.Object.Destroy(bullet);
            }

            LiveBullets.Clear();
            if (_nursery != null)
                UnityEngine.Object.Destroy(_nursery);
            _nursery = null;
            _bulletTemplate = null;
            _missingReported = false;
        }

        internal static void Track(GameObject bullet)
        {
            LiveBullets.Add(bullet);
        }

        internal static void Untrack(GameObject bullet)
        {
            LiveBullets.Remove(bullet);
        }

        /// <summary>
        /// BulletPistol cannot be used as shipped. Its Rigidbody is kinematic, so the force from MoveMe never moves it;
        /// its lifetime only starts through the pool, which Character.rangedAttack bypasses; and FastProjectile would
        /// hit the shooter's own HitCollider child. The template swaps those for <see cref="ScavBullet"/>.
        /// It sits under an inactive parent, so it stays dormant while its clones start active.
        /// </summary>
        private static GameObject GetBulletTemplate(IDiagnosticsService diagnostics)
        {
            if (_bulletTemplate != null)
                return _bulletTemplate;

            GameObject prefab = Resources.Load(BulletPrefabPath) as GameObject;
            if (prefab == null || prefab.GetComponent<Bullet>() == null || prefab.GetComponent<Collider>() == null)
            {
                if (!_missingReported)
                    diagnostics?.LogWarning("Encounters: " + BulletPrefabPath + " is missing or incomplete; armed scavs keep throwing rocks.");
                _missingReported = true;
                return null;
            }

            if (_nursery == null)
            {
                _nursery = new GameObject("ExtractionProjectileNursery");
                _nursery.SetActive(false);
            }

            GameObject template = UnityEngine.Object.Instantiate(prefab, _nursery.transform);
            template.name = "BulletPistol";
            MoveMe mover = template.GetComponent<MoveMe>();
            if (mover != null)
                UnityEngine.Object.DestroyImmediate(mover);
            FastProjectile sweep = template.GetComponent<FastProjectile>();
            if (sweep != null)
                sweep.active = false;
            template.AddComponent<ScavBullet>();
            _bulletTemplate = template;
            return template;
        }

        private static List<Character.SensorType> CloneSensors(Character character)
        {
            List<Character.SensorType> copy = new List<Character.SensorType>();
            if (character.sensorTypes == null)
                return copy;
            foreach (Character.SensorType sensor in character.sensorTypes)
            {
                // Darkwood's copy constructor forgets throwStrength.
                if (sensor != null)
                    copy.Add(new Character.SensorType(sensor) { throwStrength = sensor.throwStrength });
            }

            return copy;
        }

        private static List<Character.Attack> CloneAttacks(Character character)
        {
            List<Character.Attack> copy = new List<Character.Attack>();
            if (character.attacks == null)
                return copy;
            foreach (Character.Attack attack in character.attacks)
            {
                // Darkwood's copy constructor forgets intervalType.
                if (attack != null)
                    copy.Add(new Character.Attack(attack) { intervalType = attack.intervalType });
            }

            return copy;
        }
    }

    /// <summary>
    /// Flies a pistol bullet in a straight line, sweeping each physics step so it cannot pass through anything.
    /// The hit itself is still Darkwood's Bullet.onCollide.
    /// </summary>
    public sealed class ScavBullet : MonoBehaviour
    {
        private const float Speed = 2600f;
        private const float MaxTravel = 800f;

        /// <summary>The layers FastProjectile sweeps: 0, 11, 15, 21 and 24.</summary>
        private const int HitMask = 18909185;

        private static readonly RaycastHit[] Hits = new RaycastHit[32];
        private static readonly IComparer<RaycastHit> ByDistance =
            Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

        private Bullet _bullet;
        private Vector3 _direction;
        private Transform _shooter;
        private bool _hasShooterFaction;
        private Faction _shooterFaction;
        private float _travelled;
        private bool _spent;

        // Character.rangedAttack has set the position and the shooter by the time Start runs.
        private void Start()
        {
            ArmedScavConfigurator.Track(gameObject);
            _bullet = GetComponent<Bullet>();
            _direction = transform.up;
            _direction.y = 0f;
            _direction.Normalize();

            _shooter = _bullet != null ? _bullet.objectThatSpawnedMe : null;
            Character shooter = _shooter != null ? _shooter.GetComponent<Character>() : null;
            if (shooter != null)
            {
                _hasShooterFaction = true;
                _shooterFaction = shooter.faction;
            }

            RaidWorldUtil.PlayFirstValid(transform.position, 1f, "gun_shot_small_caliber_01", "gun_shot_small_caliber_02_outside");
        }

        private void FixedUpdate()
        {
            if (_spent)
                return;
            if (_bullet == null || _direction == Vector3.zero || _travelled >= MaxTravel)
            {
                Remove();
                return;
            }

            float step = Speed * Time.fixedDeltaTime;
            // The last sweep is cut short, so no bullet hits anything beyond MaxTravel.
            float move = Mathf.Min(step, Mathf.Max(0f, MaxTravel - _travelled));
            int count = Physics.RaycastNonAlloc(transform.position, _direction, Hits, move, HitMask);
            Array.Sort(Hits, 0, count, ByDistance);
            for (int i = 0; i < count; i++)
            {
                if (Blocks(Hits[i].collider))
                {
                    Impact(Hits[i].collider, Hits[i].point);
                    return;
                }
            }

            transform.position += _direction * move;
            _travelled += move;
        }

        private void OnDestroy()
        {
            ArmedScavConfigurator.Untrack(gameObject);
        }

        private bool Blocks(Collider other)
        {
            if (other == null || (_shooter != null && other.transform.IsChildOf(_shooter)))
                return false;

            int layer = other.gameObject.layer;
            if (layer == 0 || layer == 15)
                return !other.isTrigger;
            if (layer != 11 && layer != 21)
                return false;

            // Same lookup as Bullet.onCollide: the character or its HitCollider child.
            CharBase victim = other.GetComponent<CharBase>();
            if (victim == null && other.transform.parent != null)
                victim = other.transform.parent.GetComponent<CharBase>();
            return victim != null && victim.alive && !(_hasShooterFaction && victim.faction == _shooterFaction);
        }

        private void Impact(Collider other, Vector3 point)
        {
            // Spent first: if a hit effect throws, the next step must not deal the damage again.
            _spent = true;
            try
            {
                _bullet.onCollide(other, point);
            }
            finally
            {
                Remove();
            }
        }

        private void Remove()
        {
            _spent = true;
            Destroy(gameObject);
        }
    }
}
