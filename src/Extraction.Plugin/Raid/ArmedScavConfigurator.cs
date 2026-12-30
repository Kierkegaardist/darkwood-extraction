using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Bullet = global::Bullet;
    using Character = global::Character;
    using CharBase = global::CharBase;
    using FastProjectile = global::FastProjectile;
    using MoveMe = global::MoveMe;

    /// <summary>Gives a plain Villager (or a rock-throwing Redneck02) a pistol or a shotgun, and scales boss stats. Only touches the given instance.</summary>
    public static class ArmedScavConfigurator
    {
        public const string PistolArchetype = "pistol";
        public const string ShotgunArchetype = "shotgun";

        private const string PlainPistol = "weapon_pistol_01_pellet";
        private const string PlainShotgun = "weapon_shotgun_03_singleShot";

        private const string BulletPrefabPath = "Prefabs/FX/BulletPistol";

        /// <summary>The one villager whose animations include drawing and firing a pistol.</summary>
        public const string GunmanPrefab = "Villager";

        // A gunman fights like the Redneck02 he stands in for, so only his looks differ.
        private const float GunmanHealth = 30f;
        internal const int GunmanFistDamage = 10;
        private const float GunmanSightSeconds = 3.5f;
        private const string GunSensorName = "extraction_gun";
        private const float GunClipFps = 15f;
        private const int GunAimHoldFrames = 4;
        private const int GunLowerHoldFrames = 3;
        /// <summary>From the middle of a gunman to the end of his barrel.</summary>
        private const float GunmanBarrelLength = 60f;
        // The event number of Character.checkFrameTrigger that fires the sensor named by the frame.
        private const int FireSensorEvent = 997;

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
        private static tk2dSpriteAnimation _gunmanSource;
        private static WeaponLook _gunmanLook;
        private static readonly Dictionary<string, WeaponLook> GunLooks = new Dictionary<string, WeaponLook>(StringComparer.OrdinalIgnoreCase);
        private static string _shotClip;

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

            bool shotgun = string.Equals(archetype, ShotgunArchetype, StringComparison.OrdinalIgnoreCase);
            GameObject template = GetBulletTemplate(shotgun, diagnostics);
            if (template == null)
                return false;

            TryMakeGunman(character);
            Character.SensorType ranged = null;
            List<Character.SensorType> sensors = CloneSensors(character);
            foreach (Character.SensorType sensor in sensors)
            {
                if (sensor.isRanged && ranged == null)
                    ranged = sensor;
            }

            // The others have melee sensors and animations only; they stay the group's melee fighters.
            if (ranged == null)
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

        /// <summary>Gives an enemy a gun fit for his level: 0 to 2, or ArmsPolicy.Boss.</summary>
        /// <param name="seed">The same man always has the same gun.</param>
        internal static bool TryArm(Character character, IDiagnosticsService diagnostics, string archetype, int level, int seed, string factionId = "")
        {
            bool shotgun = string.Equals(archetype, ShotgunArchetype, StringComparison.OrdinalIgnoreCase);
            if (!TryArm(character, diagnostics, archetype))
                return false;
            EnemyGun gun = ArmsPolicy.Pick(PluginServices.Catalog?.Arms, shotgun, level, new System.Random(seed));
            List<string> upgrades = gun == null ? null : PartsFor(gun.TypeId, level, factionId, seed);
            List<WeaponPart> parts = WeaponPartPolicy.PartsOf(PluginServices.Catalog?.WeaponParts, upgrades);
            if (gun != null)
            {
                gun = ArmsPolicy.With(gun, parts, PluginServices.Catalog.FindItem(gun.TypeId)?.MaxAmmo ?? 0);
                foreach (Character.SensorType sensor in character.sensorTypes)
                {
                    if (sensor.isRanged)
                        sensor.damage = gun.Damage;
                }

                foreach (Character.Attack attack in character.attacks)
                {
                    if (attack.minAttackDistance <= 0)
                        continue;
                    attack.minAttackDistance = gun.MinRange;
                    attack.maxAttackDistance = gun.Range;
                    attack.recoverTime = gun.Recover;
                    attack.attackInterval = gun.Interval;
                }

                character.wantToRangedAttackDistance = gun.Range;
                character.accuracy = gun.Spread;
                character.farViewDistance = Math.Max(character.farViewDistance, gun.Range + 80);
            }

            string typeId = gun != null ? gun.TypeId : shotgun ? PlainShotgun : PlainPistol;
            OwnWeapon.Mark(character, typeId, gun != null ? gun.Burst : 1, upgrades);
            ArmsConfig arms = PluginServices.Catalog?.Arms;
            if (arms != null)
                ManGunJam.Give(character, GunCondition.DirtAt(arms.MinDurability + (arms.MaxDurability - arms.MinDurability) * new System.Random(seed ^ DirtSalt).NextDouble()));
            Hold(character, typeId, parts);
            HeldWeapon.Attach(character);
            return true;
        }

        private const int PartsSalt = 0x5041, DirtSalt = 0x4454;

        internal static List<string> PartsFor(string typeId, int level, string factionId, int seed)
        {
            return ArmsPolicy.PickParts(PluginServices.Catalog?.Arms, PluginServices.Catalog?.WeaponParts, typeId, level, factionId, new System.Random(seed ^ PartsSalt));
        }

        /// <summary>
        /// Gives a teammate the weapon the player handed him, with its own damage, range and rhythm. Null leaves him
        /// his fists.
        /// </summary>
        internal static void Equip(Character character, TeamWeapon weapon, bool loaded, IDiagnosticsService diagnostics)
        {
            if (weapon != null && weapon.IsGun && loaded
                && TryArm(character, diagnostics, weapon.Shotgun ? ShotgunArchetype : PistolArchetype))
            {
                foreach (Character.SensorType sensor in character.sensorTypes)
                {
                    if (sensor.isRanged)
                        sensor.damage = weapon.Damage;
                }

                foreach (Character.Attack attack in character.attacks)
                {
                    if (attack.minAttackDistance <= 0)
                    {
                        // Otherwise he would as soon punch as shoot.
                        attack.maxAttackDistance = Math.Min(attack.maxAttackDistance, weapon.MinRange + 5);
                        continue;
                    }
                    attack.minAttackDistance = weapon.MinRange;
                    attack.maxAttackDistance = weapon.Range;
                    attack.recoverTime = weapon.Recover;
                    attack.attackInterval = weapon.Interval;
                }

                character.accuracy = weapon.Spread;
                character.wantToRangedAttackDistance = weapon.Range;
                character.farViewDistance = Math.Max(character.farViewDistance, weapon.Range + 80);
                character.nearViewDistance = Math.Max(character.nearViewDistance, weapon.Range);
                character.skirmisher = true;
                character.skirmishDistance = weapon.MinRange + 80f;
                Hold(character, weapon.TypeId, weapon.PartsOn);
                HeldWeapon.Attach(character);
                return;
            }

            if (weapon != null && !weapon.IsGun && MeleeArms.Knows(weapon.TypeId) && MeleeArms.Arm(character, weapon.TypeId, weapon.Damage, weapon.PartsOn))
                return;

            List<Character.SensorType> sensors = CloneSensors(character);
            foreach (Character.SensorType sensor in sensors)
            {
                if (!sensor.isRanged)
                    sensor.damage = weapon == null || weapon.IsGun ? GunmanFistDamage : weapon.Damage;
            }

            character.sensorTypes = sensors;
        }

        /// <summary>A blow kept him from firing: the shot he had begun does not count.</summary>
        internal static void ReturnShot(Character character)
        {
            foreach (Character.Attack.Interval interval in character.attackIntervals)
            {
                if (interval.name == GunSensorName)
                    interval.lastTimeAttacked = -999f;
            }
        }

        /// <summary>Out of ammo: he goes on with his fists.</summary>
        internal static void PutGunAway(Character character)
        {
            if (character == null)
                return;
            int reach = 0;
            foreach (Character.Attack attack in character.attacks)
            {
                if (attack.minAttackDistance > 0)
                    attack.disabled = true;
                else
                    reach = Math.Max(reach, attack.maxAttackDistance);
            }

            character.hasRangedAttack = false;
            character.wantToAttackDistance = reach;
            character.skirmisher = false;
        }

        /// <summary>
        /// Darkwood never gave the Villager's pistol animations an attack. This adds one as his next "AttackN",
        /// so the game's own AI turns him, draws, fires and recovers. False for every other model.
        /// </summary>
        private static bool TryMakeGunman(Character character)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            tk2dSpriteAnimation source = animator != null ? animator.Library : null;
            if (source == null || IsGunman(animator) || character.attacks == null || character.hasRangedAttack)
                return false;
            tk2dSpriteAnimationClip aim = source.GetClipByName("PistolAim");
            tk2dSpriteAnimationClip fire = source.GetClipByName("PistolFire");
            string clipName = "Attack" + (character.attacks.Count + 1);
            if (aim == null || aim.Empty || fire == null || fire.Empty || source.GetClipByName(clipName) != null)
                return false;

            if (_gunmanLook == null || _gunmanSource != source)
                BuildGunmanAnimations(source, aim, fire, clipName);
            animator.Library = _gunmanLook.Armed;

            List<Character.SensorType> sensors = CloneSensors(character);
            foreach (Character.SensorType fists in sensors)
                fists.damage = GunmanFistDamage;
            sensors.Add(new Character.SensorType { name = GunSensorName, isRanged = true });
            character.sensorTypes = sensors;

            // TryArm sets the distances and times for the chosen weapon.
            List<Character.Attack> attacks = CloneAttacks(character);
            attacks.Add(new Character.Attack
            {
                name = GunSensorName,
                intervalType = GunSensorName,
                minAttackDistance = MinShotDistance,
                maxAttackDistance = MaxShotDistance,
                dontMove = true,
                alignWithTarget = true
            });
            character.attacks = attacks;
            // Prefabs bring these along, and an attack without one is never chosen.
            character.attackIntervals.Add(new Character.Attack.Interval { name = GunSensorName, lastTimeAttacked = -999f });

            character.maxHealth = GunmanHealth;
            character.enemyInSightCounterTarget = GunmanSightSeconds;
            return true;
        }

        /// <summary>Kept for the whole session: characters of an ended raid may still be playing it.</summary>
        private static void BuildGunmanAnimations(
            tk2dSpriteAnimation source, tk2dSpriteAnimationClip aim, tk2dSpriteAnimationClip fire, string clipName)
        {
            List<tk2dSpriteAnimationFrame> frames = new List<tk2dSpriteAnimationFrame>();
            foreach (tk2dSpriteAnimationFrame frame in aim.frames)
                frames.Add(CopyLook(frame));
            for (int i = 0; i < GunAimHoldFrames; i++)
                frames.Add(CopyLook(aim.frames[aim.frames.Length - 1]));

            // Darkwood's own attacks also stop turning one frame before the hit.
            SetEvent(frames[frames.Count - 1], "StopRotating", 0);
            int shot = frames.Count;
            foreach (tk2dSpriteAnimationFrame frame in fire.frames)
                frames.Add(CopyLook(frame));
            SetEvent(frames[shot], GunSensorName, FireSensorEvent);
            for (int i = 0; i < GunLowerHoldFrames; i++)
                frames.Add(CopyLook(fire.frames[fire.frames.Length - 1]));

            tk2dSpriteAnimationClip clip = new tk2dSpriteAnimationClip
            {
                name = clipName,
                fps = GunClipFps,
                wrapMode = tk2dSpriteAnimationClip.WrapMode.Once,
                frames = frames.ToArray()
            };
            // Added at the end, because animators also look clips up by number.
            List<tk2dSpriteAnimationClip> empty = new List<tk2dSpriteAnimationClip>(source.clips) { clip };
            _gunmanLook = WeaponLook.Create(null, empty.ConvertAll(one => WeaponLook.Suited(one, "long", aim.frames[0].spriteCollection)).ToArray(), empty.ToArray());
            _gunmanLook.Native = source.name;
            _gunmanSource = source;
            _shotClip = clipName;
        }

        /// <summary>He holds this gun the way the player does.</summary>
        private static void Hold(Character character, string typeId, IEnumerable<WeaponPart> parts)
        {
            tk2dSpriteAnimator animator = character.GetComponent<tk2dSpriteAnimator>();
            if (!IsGunman(animator))
                return;
            WeaponLook look;
            string shown = FittedParts.Shown(MenArt.NameFor(typeId), parts), key = typeId + "+" + shown;
            if (!GunLooks.TryGetValue(key, out look))
                GunLooks[key] = look = WeaponLook.CreateMen(typeId, shown, null, _gunmanSource, _gunmanLook.Empty.clips, "long", null, _shotClip);
            if (look != null)
                animator.Library = look.Armed;
        }

        private static tk2dSpriteAnimationFrame CopyLook(tk2dSpriteAnimationFrame source)
        {
            tk2dSpriteAnimationFrame frame = new tk2dSpriteAnimationFrame();
            frame.CopyFrom(source, false);
            return frame;
        }

        internal static void SetEvent(tk2dSpriteAnimationFrame frame, string info, int number)
        {
            frame.triggerEvent = true;
            frame.eventInfo = info;
            frame.eventInt = number;
        }

        /// <summary>He plays the pictures of a man with a gun.</summary>
        internal static bool IsGunman(tk2dSpriteAnimator animator)
        {
            WeaponLook look = WeaponLook.Of(animator);
            return look != null && look.Melee == null;
        }

        /// <summary>Where the muzzle flash belongs, x to the shooter's right and y ahead of him. Zero for models without a visible gun.</summary>
        internal static Vector2 Muzzle(Character shooter)
        {
            tk2dSpriteAnimator animator = shooter != null ? shooter.GetComponent<tk2dSpriteAnimator>() : null;
            if (animator == null || !IsGunman(animator))
                return Vector2.zero;
            float[] end = MenArt.MuzzleOf(WeaponLook.Of(animator).Men, WeaponLook.Of(animator).Shown);
            if (end != null)
                return Vector2.Scale(new Vector2(end[0], end[1]), animator.Sprite.scale) * shooter.transform.lossyScale.y;
            HeldWeapon gun = shooter.GetComponent<HeldWeapon>();
            return new Vector2(0f, Mathf.Max(GunmanBarrelLength, gun != null ? gun.Muzzle : 0f));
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

        /// <summary>One pistol bullet from a character without a ranged attack of its own.</summary>
        internal static bool Shoot(Character shooter, Transform target, int damage, float spreadDegrees, IDiagnosticsService diagnostics)
        {
            GameObject template = shooter != null && target != null ? GetBulletTemplate(false, diagnostics) : null;
            if (template == null)
                return false;
            Vector3 aim = target.position - shooter.transform.position;
            aim.y = 0f;
            if (aim == Vector3.zero)
                return false;
            float yaw = Quaternion.LookRotation(aim).eulerAngles.y + UnityEngine.Random.Range(-spreadDegrees, spreadDegrees);
            GameObject clone = UnityEngine.Object.Instantiate(template, shooter.transform.position + new Vector3(0f, 2f, 0f), Quaternion.Euler(90f, yaw, 0f));
            // The bullet reads both in its Start, a moment from now.
            Bullet bullet = clone.GetComponent<Bullet>();
            bullet.objectThatSpawnedMe = shooter.transform;
            bullet.damage = damage;
            Collider mine = shooter.GetComponent<Collider>();
            if (mine != null)
                Physics.IgnoreCollision(clone.GetComponent<Collider>(), mine);
            return true;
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
                    diagnostics?.LogWarning("Encounters: " + BulletPrefabPath + " is missing or incomplete; armed scavs stay without guns.");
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

        /// <summary>Multiplies what he does with his hands, or how far his shots stray.</summary>
        internal static void ScaleSkill(Character character, float meleeDamage, float spread)
        {
            List<Character.SensorType> sensors = CloneSensors(character);
            foreach (Character.SensorType sensor in sensors)
            {
                if (!sensor.isRanged)
                    sensor.damage = Mathf.RoundToInt(sensor.damage * meleeDamage);
            }

            character.sensorTypes = sensors;
            character.accuracy *= spread;
        }

        internal static List<Character.SensorType> CloneSensors(Character character)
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
        private const float LagSeconds = 0.3f;
        private const float MaxLagDegrees = 14f;
        private const string MuzzleFlashPrefab = "FX/Muzzle/PistolFlash";
        private const float MuzzleFlashSeconds = 1f;
        private const float PinSeconds = 0.9f;
        private const float PinExtraSeconds = 1f;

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
        private List<WeaponPart> _parts;
        /// <summary>Set when one of the player's own men fired it.</summary>
        private TeamMate _mate;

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

            List<WeaponPart> parts = FittedParts.On(shooter, false);
            bool quiet = parts.Exists(p => p.Quiet);
            float volume, pitch;
            WeaponPartPolicy.ShotSound(parts, out volume, out pitch);
            _parts = parts;
            string shot = ShotSound(shooter);
            if (IsShotgun)
                Pitch(RaidWorldUtil.PlayFirstValid(transform.position, volume, shot, "shotgun_8_shot", "shotgun_shot_01"), pitch);
            else
                Pitch(RaidWorldUtil.PlayFirstValid(transform.position, volume, shot, "gun_shot_small_caliber_01", "gun_shot_small_caliber_02_outside"), pitch);
            if (!quiet)
                ShowMuzzleFlash();
            EncounterDirector.ReportGunfire(transform.position, WeaponPartPolicy.Factor(parts, p => p.Noise));
            FittedParts.Use(shooter, parts);
            _mate = TeamMate.Of(shooter);
            _mate?.OnShot();
            OwnWeapon own = shooter != null && (_mate == null || _mate.Weapon == null) ? shooter.GetComponent<OwnWeapon>() : null;
            own?.OnShot(_bullet != null ? _bullet.damage : 0);
            ManGunJam.AfterShot(shooter, parts, _mate != null && _mate.Weapon != null ? _mate.Weapon.TypeId : own != null ? own.TypeId : null);

            Lag(shooter);
            if (PelletCount > 1 && _bullet != null)
                FirePellets(shooter);
            SetDirection();
            if (_mate == null)
                TeamDirector.OnEnemyShot(shooter, transform.position, _direction);
            GunmanCover.OnShot(_shooter, transform.position, _direction, _mate != null && TeamDirector.Suppresses(_mate) ? _mate.Weapon.Interval + PinExtraSeconds : PinSeconds);
        }

        private static void Pitch(AudioObject sound, float pitch)
        {
            if (sound != null && pitch != 1f)
                sound.pitch = pitch;
        }

        /// <summary>The sound of the gun in his hands, unless Darkwood has only a loop for it. Never null.</summary>
        private static string ShotSound(Character shooter)
        {
            TeamMate mate = TeamMate.Of(shooter);
            string type = mate != null && mate.Weapon != null ? mate.Weapon.TypeId : OwnWeapon.TypeOf(shooter);
            ItemsDatabase items = ItemsDatabase.Instance;
            InvItem item = type != null && items != null && items.hasItem(type) ? items.getItem(type, false) : null;
            if (item == null || !item.isFirearm || string.IsNullOrEmpty(item.attackSound) || !AudioController.IsValidAudioID(item.attackSound))
                return string.Empty;
            return AudioController.GetAudioItem(item.attackSound).Loop == AudioItem.LoopMode.DoNotLoop ? item.attackSound : string.Empty;
        }

        /// <summary>Whoever crosses his sights fast is harder to hit, all the more so from close by.</summary>
        private void Lag(Character shooter)
        {
            Rigidbody body = shooter != null && shooter.target != null ? shooter.target.GetComponentInParent<Rigidbody>() : null;
            if (body == null)
                return;
            Vector3 way = body.position - shooter.transform.position;
            way.y = 0f;
            Vector3 speed = body.velocity;
            speed.y = 0f;
            float distance = way.magnitude;
            if (distance < 1f)
                return;
            float across = Vector3.Cross(way / distance, speed).magnitude / distance * Mathf.Rad2Deg;
            float lag = Mathf.Min(MaxLagDegrees, across * LagSeconds);
            transform.rotation = Quaternion.Euler(0f, UnityEngine.Random.Range(-lag, lag), 0f) * transform.rotation;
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
                pellet._mate = _mate;
                pellet._parts = _parts;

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
                Vector2 end = ArmedScavConfigurator.Muzzle(_shooterChar);
                Vector3 muzzle = transform.position + transform.right * end.x + transform.up * end.y;
                GameObject flash = global::Core.AddPrefab(MuzzleFlashPrefab, muzzle, transform.rotation, null, true);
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
            CharBase victim = VictimOf(other);
            if (victim == null || !victim.alive || (_hasShooterFaction && victim.faction == _shooterFaction))
                return false;
            // Neutral or friendly faction allies never deal friendly-fire bullet damage to the player.
            if (victim.faction == Faction.player && _shooterChar != null && !_shooterChar.attacksFaction(Faction.player))
                return false;
            // The player's men do not start fights by accident.
            Character bystander = _mate != null ? victim as Character : null;
            if (bystander != null && _shooterChar != null && !FactionCombatAdapter.IsEnemy(_shooterChar, bystander) && _shooterChar.target != bystander.transform)
                return false;
            return true;
        }

        private static CharBase VictimOf(Collider other)
        {
            CharBase victim = other.GetComponent<CharBase>();
            return victim == null && other.transform.parent != null ? other.transform.parent.GetComponent<CharBase>() : victim;
        }

        private void Impact(Collider other, Vector3 point)
        {
            // Spent first: if a hit effect throws, the next step must not deal the damage again.
            _spent = true;
            try
            {
                // Darkwood's own way to a character ends in an error: it asks for a splash of blood that is not there.
                CharBase victim = other.gameObject.layer == 11 || other.gameObject.layer == 21 ? VictimOf(other) : null;
                if (victim != null)
                    victim.getHit(_bullet.damage * WeaponPartPolicy.DamageAt(_parts, _travelled + Vector3.Distance(transform.position, point)), _bullet.objectThatSpawnedMe, CanCutInHalf: false, byPlayer: false, canInterrupt: true);
                else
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
