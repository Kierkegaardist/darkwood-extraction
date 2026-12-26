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

    /// <summary>Gives a rock-throwing Redneck02 a pistol or a shotgun, and scales boss stats. Only touches the given instance.</summary>
    public static class ArmedScavConfigurator
    {
        public const string PistolArchetype = "pistol";
        public const string ShotgunArchetype = "shotgun";

        private const string BulletPrefabPath = "Prefabs/FX/BulletPistol";

        // Redneck02 throws rocks for 15 damage at 150-400 range with a 2 second recovery.
        private const int BulletDamage = 16;
        private const int MinShotDistance = 120;
        private const int MaxShotDistance = 520;
        private const float ShotRecoverSeconds = 1.4f;
        private const float ShotIntervalSeconds = 2.8f;
        private const float SpreadDegrees = 5f;

        // Four pellets, so a point-blank burst is worth 28 and a grazing one 7.
        private const int ShotgunPelletDamage = 7;
        private const int ShotgunMinShotDistance = 80;
        private const int ShotgunMaxShotDistance = 400;
        private const float ShotgunShotRecoverSeconds = 1.6f;
        private const float ShotgunShotIntervalSeconds = 3.6f;
        private const float ShotgunSpreadDegrees = 6f;
        private const int ShotgunPelletCount = 4;
        private const float ShotgunPelletSpreadDegrees = 10f;
        private const float ShotgunMaxTravel = 550f;

        private const int FarView = 600;
        private const int NearView = 350;

        private static readonly List<GameObject> LiveBullets = new List<GameObject>();
        private static GameObject _nursery;
        private static GameObject _bulletTemplate;
        private static GameObject _shotgunTemplate;
        private static bool _missingReported;

        /// <summary>False when the character has no ranged attack, or when it keeps its rocks.</summary>
        public static bool TryArm(Character character, IDiagnosticsService diagnostics)
        {
            return TryArm(character, diagnostics, PistolArchetype);
        }

        /// <summary>As above, with a chosen weapon. Anything but "shotgun" means a pistol.</summary>
        public static bool TryArm(Character character, IDiagnosticsService diagnostics, string archetype)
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

            bool shotgun = string.Equals(archetype, ShotgunArchetype, StringComparison.OrdinalIgnoreCase);
            GameObject template = GetBulletTemplate(shotgun, diagnostics);
            if (template == null)
                return false;

            ranged.sensor = template;
            // Per pellet, and below the native rock's 15, so it has to replace that value.
            ranged.damage = shotgun ? ShotgunPelletDamage : Math.Max(ranged.damage, BulletDamage);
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
                shot.minAttackDistance = shotgun ? ShotgunMinShotDistance : MinShotDistance;
                shot.maxAttackDistance = shotgun ? ShotgunMaxShotDistance : MaxShotDistance;
                shot.recoverTime = shotgun ? ShotgunShotRecoverSeconds : ShotRecoverSeconds;
                shot.attackInterval = shotgun ? ShotgunShotIntervalSeconds : ShotIntervalSeconds;
                character.wantToRangedAttackDistance = shot.maxAttackDistance;
            }

            character.attacks = attacks;
            character.hasRangedAttack = true;
            character.accuracy = shotgun ? ShotgunSpreadDegrees : SpreadDegrees;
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
            _shotgunTemplate = null;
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

        /// <summary>The template extra pellets are cloned from. Null once the raid has been cleaned up.</summary>
        internal static GameObject GetShotgunTemplate()
        {
            return _shotgunTemplate;
        }

        /// <summary>
        /// BulletPistol cannot be used as shipped. Its Rigidbody is kinematic, so the force from MoveMe never moves it;
        /// its lifetime only starts through the pool, which Character.rangedAttack bypasses; and FastProjectile would
        /// hit the shooter's own HitCollider child. The template swaps those for <see cref="ScavBullet"/>.
        /// It sits under an inactive parent, so it stays dormant while its clones start active.
        /// </summary>
        private static GameObject GetBulletTemplate(bool shotgun, IDiagnosticsService diagnostics)
        {
            GameObject existing = shotgun ? _shotgunTemplate : _bulletTemplate;
            if (existing != null)
                return existing;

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
            template.name = shotgun ? "BulletShotgunPellet" : "BulletPistol";
            MoveMe mover = template.GetComponent<MoveMe>();
            if (mover != null)
                UnityEngine.Object.DestroyImmediate(mover);
            FastProjectile sweep = template.GetComponent<FastProjectile>();
            if (sweep != null)
                sweep.active = false;
            ScavBullet flight = template.AddComponent<ScavBullet>();
            if (shotgun)
            {
                flight.IsShotgun = true;
                flight.PelletCount = ShotgunPelletCount;
                flight.PelletSpreadDegrees = ShotgunPelletSpreadDegrees;
                flight.MaxTravelOverride = ShotgunMaxTravel;
                _shotgunTemplate = template;
            }
            else
            {
                _bulletTemplate = template;
            }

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

        internal static List<Character.Attack> CloneAttacks(Character character)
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
    /// Flies a pistol bullet or shotgun pellet in a straight line, sweeping each physics step so it cannot pass through anything.
    /// The hit itself is still Darkwood's Bullet.onCollide.
    /// </summary>
    public sealed class ScavBullet : MonoBehaviour
    {
        private const float Speed = 2600f;
        private const float DefaultMaxTravel = 800f;
        private const string MuzzleFlashPrefab = "FX/Muzzle/PistolFlash";
        private const float MuzzleFlashSeconds = 1f;

        /// <summary>The layers FastProjectile sweeps: 0, 11, 15, 21 and 24.</summary>
        private const int HitMask = 18909185;

        private static readonly RaycastHit[] Hits = new RaycastHit[32];
        private static readonly IComparer<RaycastHit> ByDistance =
            Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance));

        // Set on the template. Public, so Instantiate copies them to every clone.
        public int PelletCount = 1;
        public float PelletSpreadDegrees;
        /// <summary>0 keeps the default range.</summary>
        public float MaxTravelOverride;
        public bool IsShotgun;

        /// <summary>Set by the lead pellet right after cloning, before Start: a child never fires more pellets.</summary>
        private bool _isChildPellet;
        private Bullet _bullet;
        private Vector3 _direction;
        private Transform _shooter;
        private Character _shooterChar;
        private bool _hasShooterFaction;
        private Faction _shooterFaction;
        private float _travelled;
        private bool _spent;

        private float MaxTravel
        {
            get { return MaxTravelOverride > 0f ? MaxTravelOverride : DefaultMaxTravel; }
        }

        // Character.rangedAttack has set the position and the shooter by the time Start runs.
        private void Start()
        {
            if (!_isChildPellet)
                ArmedScavConfigurator.Track(gameObject);
            _bullet = GetComponent<Bullet>();
            if (_isChildPellet)
            {
                // The lead pellet has already handed over the shooter, the damage and the rotation.
                SetDirection();
                return;
            }

            _shooter = _bullet != null ? _bullet.objectThatSpawnedMe : null;
            Character shooter = _shooter != null ? _shooter.GetComponent<Character>() : null;
            _shooterChar = shooter;
            if (shooter != null)
            {
                _hasShooterFaction = true;
                _shooterFaction = shooter.faction;
            }

            if (IsShotgun)
                RaidWorldUtil.PlayFirstValid(transform.position, 1f, "shotgun_8_shot", "shotgun_shot_01");
            else
                RaidWorldUtil.PlayFirstValid(transform.position, 1f, "gun_shot_small_caliber_01", "gun_shot_small_caliber_02_outside");
            ShowMuzzleFlash();

            if (PelletCount > 1 && _bullet != null)
                FirePellets(shooter);
            SetDirection();
        }

        private void SetDirection()
        {
            _direction = transform.up;
            _direction.y = 0f;
            _direction.Normalize();
        }

        /// <summary>Fans the whole burst evenly around the aimed line. The lead pellet takes the first place itself.</summary>
        private void FirePellets(Character shooter)
        {
            GameObject template = ArmedScavConfigurator.GetShotgunTemplate();
            if (template == null)
                return;

            Quaternion aim = transform.rotation;
            Collider shooterCollider = shooter != null ? shooter.GetComponent<Collider>() : null;
            for (int i = 1; i < PelletCount; i++)
            {
                GameObject clone = Instantiate(template, transform.position, PelletRotation(aim, i));
                ScavBullet pellet = clone.GetComponent<ScavBullet>();
                pellet._isChildPellet = true;
                ArmedScavConfigurator.Track(clone);
                pellet._shooter = _shooter;
                pellet._shooterChar = _shooterChar;
                pellet._hasShooterFaction = _hasShooterFaction;
                pellet._shooterFaction = _shooterFaction;

                Bullet bullet = clone.GetComponent<Bullet>();
                bullet.objectThatSpawnedMe = _bullet.objectThatSpawnedMe;
                bullet.damage = _bullet.damage;
                // As Character.rangedAttack does for the lead pellet.
                Collider collider = clone.GetComponent<Collider>();
                if (collider != null && shooterCollider != null)
                    Physics.IgnoreCollision(collider, shooterCollider);
            }

            transform.rotation = PelletRotation(aim, 0);
        }

        private Quaternion PelletRotation(Quaternion aim, int index)
        {
            float yaw = Mathf.Lerp(-PelletSpreadDegrees, PelletSpreadDegrees, index / (float)(PelletCount - 1));
            return Quaternion.Euler(0f, yaw, 0f) * aim;
        }

        private void ShowMuzzleFlash()
        {
            try
            {
                GameObject flash = global::Core.AddPrefab(MuzzleFlashPrefab, transform.position, transform.rotation, null, true);
                if (flash != null)
                    Destroy(flash, MuzzleFlashSeconds);
            }
            catch (Exception)
            {
                // Only a decoration.
            }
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

            // Pellets of one burst start on the same spot and must not stop each other.
            if (other.GetComponent<ScavBullet>() != null)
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
            if (victim == null || !victim.alive || (_hasShooterFaction && victim.faction == _shooterFaction))
                return false;
            // Neutral or friendly faction allies never deal friendly-fire bullet damage to the player.
            if (victim.faction == Faction.player && _shooterChar != null && !_shooterChar.attacksFaction(Faction.player))
                return false;
            return true;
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
