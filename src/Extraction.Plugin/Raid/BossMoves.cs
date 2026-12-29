using System.Collections;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Raids;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharBase = global::CharBase;
    using Player = global::Player;

    /// <summary>What a boss's moves know about the fight.</summary>
    internal sealed class BossFight
    {
        internal const float AllyRadius = 1400f;

        private float _alliesCountedAt = -10f;
        private readonly List<Character> _allies = new List<Character>();

        internal BossFight(BossBody body, HvtBossConfig config, EncounterDirector director)
        {
            Body = body;
            Config = config;
            Director = director;
            Rng = new System.Random(body.Boss.GetInstanceID());
        }

        internal BossBody Body { get; }
        internal HvtBossConfig Config { get; }
        internal EncounterDirector Director { get; }
        internal System.Random Rng { get; }

        /// <summary>The player or one of his men. Null while he hunts nobody.</summary>
        internal CharBase Prey { get; private set; }
        internal Vector3 LastSeen { get; private set; }
        internal float LastSeenAt { get; private set; }
        internal bool Sees { get; private set; }
        internal float Distance { get; private set; }
        internal float Health { get; private set; }
        /// <summary>Since when the prey has hardly moved.</summary>
        internal float PreyStillSince { get; private set; }
        /// <summary>How the prey is moving, smoothed over a few frames.</summary>
        internal Vector3 PreyVelocity { get; private set; }
        private Vector3 _preyStoodAt;
        private Vector3 _preyWas;

        internal void Look()
        {
            Character boss = Body.Boss;
            CharBase prey = boss.target != null ? boss.target.GetComponent<CharBase>() : null;
            if (prey != null && (!prey.alive || !(prey is Player) && TeamMate.Of(prey) == null))
                prey = null;
            if (prey != Prey)
            {
                Prey = prey;
                LastSeenAt = Time.time;
                PreyStillSince = Time.time;
                if (prey != null)
                    LastSeen = _preyStoodAt = _preyWas = prey.transform.position;
                PreyVelocity = Vector3.zero;
            }

            Health = boss.maxHealth > 0f && boss.Health > 0f ? boss.Health / boss.maxHealth : 1f;
            if (Prey == null)
            {
                Sees = false;
                return;
            }

            Vector3 at = Prey.transform.position;
            if (Time.deltaTime > 0f)
            {
                Vector3 now = Vector3.ClampMagnitude((at - _preyWas) / Time.deltaTime, 300f);
                now.y = 0f;
                PreyVelocity = Vector3.Lerp(PreyVelocity, now, 1f - Mathf.Exp(-8f * Time.deltaTime));
                _preyWas = at;
            }

            Distance = RaidWorldUtil.FlatDistance(at, Body.Position);
            Sees = !Physics.Linecast(Body.Position, at, EncounterDirector.WallLayerMask);
            if (Sees)
            {
                LastSeen = at;
                LastSeenAt = Time.time;
            }

            if (RaidWorldUtil.FlatDistance(at, _preyStoodAt) > 70f)
            {
                _preyStoodAt = at;
                PreyStillSince = Time.time;
            }
        }

        /// <summary>Where the prey will be if it keeps going the way it goes.</summary>
        internal Vector3 PreyIn(float seconds)
        {
            return Prey.transform.position + PreyVelocity * seconds;
        }

        /// <summary>0 when the prey looks straight at him, 180 when it turns its back.</summary>
        internal float PreyAngle()
        {
            Vector3 facing = Prey.transform.up;
            Vector3 way = Body.Position - Prey.transform.position;
            facing.y = way.y = 0f;
            return Vector3.Angle(facing, way);
        }

        /// <summary>His own guards and helpers that are still up.</summary>
        internal List<Character> Allies()
        {
            if (Time.time - _alliesCountedAt > 0.5f)
            {
                _alliesCountedAt = Time.time;
                _allies.Clear();
                foreach (Character one in Object.FindObjectsOfType<Character>())
                {
                    if (one == Body.Boss || one.faction != Body.Boss.faction || RaidWorldUtil.FlatDistance(one.transform.position, Body.Position) > AllyRadius)
                        continue;
                    RaidEncounterIdentity identity = one.GetComponent<RaidEncounterIdentity>();
                    // The spider's own doubles carry no tag of the mod.
                    if (identity != null ? identity.Origin == EncounterOrigin.HvtGuard : one.name.StartsWith("HumanSpiderMinion", System.StringComparison.OrdinalIgnoreCase))
                        _allies.Add(one);
                }
            }

            _allies.RemoveAll(one => one == null || !one.alive || one.dying);
            return _allies;
        }

        internal float Range(float from, float to)
        {
            return Mathf.Lerp(from, to, (float)Rng.NextDouble());
        }

        /// <summary>A free spot around a point that lies within the given turn of a direction.</summary>
        internal bool TrySpot(Vector3 around, Vector3 direction, float turn, float near, float far, out Vector3 spot)
        {
            for (int i = 0; i < 24; i++)
            {
                spot = around + Quaternion.Euler(0f, Range(-turn, turn), 0f) * direction * Range(near, far);
                if (Core.isPointWalkable(spot) && Core.canWalkFromTo(spot, around))
                    return true;
            }

            spot = Vector3.zero;
            return false;
        }

        internal static void Shake(Vector3 at, float strength)
        {
            Player player = Player.Instance;
            CamMain camera = Singleton<CamMain>.Instance;
            if (player != null && camera != null && RaidWorldUtil.FlatDistance(player.transform.position, at) < 700f)
                camera.shake(0.4f, strength);
        }

        /// <summary>The player cannot run for a moment. His men get off lightly.</summary>
        internal static void Slow(CharBase victim, float seconds, float speed)
        {
            Player player = victim as Player;
            if (player != null && player.effects != null)
                player.effects.activate(CharacterEffectType.speed, seconds, speed);
        }
    }

    /// <summary>One thing only this boss does: a warning, the deed, and an opening.</summary>
    internal abstract class BossMove
    {
        protected BossFight Fight { get; private set; }
        protected BossBody Body { get { return Fight.Body; } }
        internal float ReadyAt { get; set; }
        /// <summary>A blow that staggers him ends the move here.</summary>
        internal bool Breakable { get; set; }
        internal abstract float Cooldown { get; }
        protected virtual float FirstDelay { get { return 3f; } }

        internal void Join(BossFight fight)
        {
            Fight = fight;
            Setup();
        }

        /// <summary>The fight has begun.</summary>
        internal void Rouse()
        {
            ReadyAt = Mathf.Max(ReadyAt, Time.time + FirstDelay);
        }

        protected virtual void Setup()
        {
        }

        /// <summary>Every frame of the fight, also during other moves.</summary>
        internal virtual void Watch()
        {
        }

        internal abstract bool Wants();

        /// <summary>One frame per step. The body is given back when it ends.</summary>
        internal abstract IEnumerator Run();

        /// <summary>The boss is gone, dead or out of the raid.</summary>
        internal virtual void Leave()
        {
        }

        protected IEnumerator Wait(float seconds, float turn)
        {
            float until = Time.time + seconds;
            while (Time.time < until)
            {
                if (turn > 0f && Fight.Prey != null)
                    Body.Turn(Fight.Prey.transform.position, turn);
                yield return null;
            }
        }

        protected void Sound(params string[] ids)
        {
            RaidWorldUtil.PlayFirstValid(Body.Position, 1f, ids);
        }
    }

    /// <summary>He does it once at each of several shares of his health.</summary>
    internal abstract class MarkedMove : BossMove
    {
        private readonly List<float> _marks = new List<float>();

        protected MarkedMove(params float[] marks)
        {
            _marks.AddRange(marks);
        }

        internal override float Cooldown { get { return 6f; } }
        protected override float FirstDelay { get { return 0f; } }

        protected bool IsDue()
        {
            return _marks.Exists(mark => Fight.Health <= mark);
        }

        /// <summary>One hard hit past several marks counts once.</summary>
        protected void Spend()
        {
            _marks.RemoveAll(mark => Fight.Health <= mark);
        }
    }

    // ---- The Packmaster ----

    /// <summary>Runs at the prey in a straight line. Whatever is solid stops him, and hurts him more than it.</summary>
    internal sealed class ChargeMove : BossMove
    {
        private const float WindUp = 0.6f;
        private const float RunSeconds = 1.2f;
        private const float RunSpeed = 480f;
        private const float TurnWhileRunning = 80f;
        private const float Damage = 20f;
        private const float StunSeconds = 2.2f;
        private const float TwiceBelow = 0.7f;

        private bool _isOver;

        internal override float Cooldown { get { return 6f; } }

        internal override bool Wants()
        {
            return Fight.Sees && Fight.Distance > 160f && Fight.Distance < 480f;
        }

        internal override IEnumerator Run()
        {
            // Badly hurt, he turns round and comes a second time.
            int runs = Fight.Health < TwiceBelow ? 2 : 1;
            for (int i = 0; i < runs; i++)
            {
                _isOver = false;
                IEnumerator once = Once(i == 0 ? WindUp : WindUp * 0.7f);
                while (once.MoveNext())
                    yield return null;
                if (_isOver || Fight.Prey == null)
                    break;
            }

            if (_isOver)
                yield break;
            Breakable = true;
            Body.Pose("Idle");
            IEnumerator breath = Wait(0.7f, 0f);
            while (breath.MoveNext())
                yield return null;
        }

        private IEnumerator Once(float windUp)
        {
            Sound("redneck_kuba_01_growl", "redneck_growl");
            Body.Hold("DefensiveStart");
            Breakable = true;
            // He runs at where the prey is heading. Whoever changes direction in time is missed.
            float ready = Time.time + windUp;
            while (Time.time < ready)
            {
                if (Fight.Prey != null)
                    Body.Turn(Fight.PreyIn(Fight.Distance / RunSpeed), 420f);
                yield return null;
            }

            Breakable = false;

            Sound("woosh_02");
            Body.Pose("Run");
            Body.NewBlow();
            float until = Time.time + RunSeconds;
            while (Time.time < until)
            {
                if (Fight.Prey != null)
                    Body.Turn(Fight.PreyIn(Fight.Distance / RunSpeed), TurnWhileRunning);
                Vector3 forward = Body.Forward;
                if (Body.Strike(Body.Position + forward * 35f, 55f, Damage))
                {
                    BossFight.Shake(Body.Position, 20f);
                    break;
                }

                if (!Body.Step(forward, RunSpeed))
                {
                    _isOver = true;
                    Sound("hit_ground", "door_hit");
                    BossFight.Shake(Body.Position, 14f);
                    Breakable = true;
                    Body.Pose("Hit2");
                    IEnumerator stun = Wait(StunSeconds, 0f);
                    while (stun.MoveNext())
                        yield return null;
                    yield break;
                }

                yield return null;
            }
        }
    }

    /// <summary>While his dogs live he sends them ahead, all at once, and stays behind them.</summary>
    internal sealed class SicMove : BossMove
    {
        internal override float Cooldown { get { return 9f; } }
        protected override float FirstDelay { get { return 1.5f; } }

        internal override void Watch()
        {
            Body.Boss.skirmisher = Fight.Allies().Count >= 2;
            Body.Boss.skirmishDistance = 230f;
        }

        internal override bool Wants()
        {
            return Fight.Allies().Count > 0;
        }

        internal override IEnumerator Run()
        {
            Sound("redneck_kuba_01_agressive", "redneck_growl");
            Body.Hold("DefensiveStart");
            Breakable = true;
            IEnumerator shout = Wait(0.7f, 240f);
            while (shout.MoveNext())
                yield return null;
            if (Fight.Prey == null)
                yield break;
            foreach (Character dog in Fight.Allies())
            {
                dog.attackCharacter(Fight.Prey.transform);
                Rush.On(dog, 2.1f, 5f);
                RaidWorldUtil.PlayFirstValid(dog.transform.position, 1f, "dog_bark");
            }
        }
    }

    /// <summary>His dogs are dead: he howls for more. A blow in time shuts him up.</summary>
    internal sealed class RecallMove : BossMove
    {
        private const int Times = 2;
        private const int Dogs = 2;
        private int _done;

        internal override float Cooldown { get { return 12f; } }
        protected override float FirstDelay { get { return 5f; } }

        internal override bool Wants()
        {
            return _done < Times && Fight.Distance > 140f && Fight.Allies().Count == 0;
        }

        internal override IEnumerator Run()
        {
            Sound("dog_howl");
            Body.Hold("DefensiveLoop");
            Breakable = true;
            IEnumerator howl = Wait(1.7f, 120f);
            while (howl.MoveNext())
                yield return null;
            _done++;
            Fight.Director.SummonAllies(new[] { "Dog" }, Dogs);
        }
    }

    // ---- The Poacher Captain ----

    /// <summary>Bear traps around his camp, and one between him and whoever comes close.</summary>
    internal sealed class TrapsMove : BossMove
    {
        private const string TrapPrefab = "Traps/beartrap_ongrass";
        private const int CampTraps = 4;
        private const int MostLive = 7;
        private const int MostPlaced = 9;
        private readonly List<GameObject> _traps = new List<GameObject>();
        private int _placed;

        internal override float Cooldown { get { return 7f; } }
        protected override float FirstDelay { get { return 2f; } }

        protected override void Setup()
        {
            Body.Boss.doesNotTriggerTraps = true;
            float start = Fight.Range(0f, 360f);
            for (int i = 0; i < CampTraps; i++)
            {
                Vector3 spot;
                if (Fight.TrySpot(Body.Position, Quaternion.Euler(0f, start + i * 360f / CampTraps, 0f) * Vector3.forward, 25f, 170f, 270f, out spot))
                    Place(spot);
            }
        }

        internal override void Watch()
        {
            foreach (Character man in Fight.Allies())
                man.doesNotTriggerTraps = true;
        }

        internal override bool Wants()
        {
            _traps.RemoveAll(trap => trap == null || !IsSet(trap));
            return Fight.Sees && Fight.Distance > 140f && Fight.Distance < 330f && _traps.Count < MostLive && _placed < MostPlaced;
        }

        internal override IEnumerator Run()
        {
            Vector3 way = Fight.Prey.transform.position - Body.Position;
            way.y = 0f;
            Body.Hold("Idle");
            Breakable = true;
            IEnumerator stoop = Wait(0.4f, 300f);
            while (stoop.MoveNext())
                yield return null;
            Vector3 spot = Body.Position + way.normalized * 45f;
            if (Core.isPointWalkable(spot))
                Place(spot);

            // Backs off with his eyes on the prey, so that the trap lies between them.
            Breakable = false;
            Body.Pose("Walk");
            float until = Time.time + 0.9f;
            while (Time.time < until && Fight.Prey != null)
            {
                Vector3 prey = Fight.Prey.transform.position;
                Body.Turn(prey, 300f);
                Vector3 back = Body.Position - prey;
                back.y = 0f;
                if (!Body.Step(back.normalized, 190f))
                    yield break;
                yield return null;
            }
        }

        internal override void Leave()
        {
            foreach (GameObject trap in _traps)
            {
                if (trap != null)
                    Object.Destroy(trap);
            }

            _traps.Clear();
        }

        private void Place(Vector3 spot)
        {
            GameObject trap = Core.AddPrefab(TrapPrefab, Core.getYPos(spot, PosType.items1, false), Quaternion.Euler(90f, Fight.Range(0f, 360f), 0f), null, true);
            if (trap == null)
                return;
            trap.AddComponent<BossTrap>();
            _placed++;
            _traps.Add(trap);
            RaidWorldUtil.PlayFirstValid(spot, 0.8f, "beartrap_use");
        }

        private static bool IsSet(GameObject trap)
        {
            global::Trigger trigger = trap.GetComponent<global::Trigger>();
            return trigger != null && !trigger.triggered;
        }
    }

    /// <summary>Whoever hides from him or stands still is smoked out. Badly hurt, he also throws ahead of a runner.</summary>
    internal sealed class FirebombMove : BossMove
    {
        private const string BottlePrefab = "Items/Molotov";
        private const float Damage = 16f;
        private const float ThrowsFreelyBelow = 0.6f;

        internal override float Cooldown { get { return 9f; } }
        protected override float FirstDelay { get { return 5f; } }

        protected override void Setup()
        {
            // He knows how far to stay from his own fire.
            Body.Boss.fireImmunity = true;
        }

        internal override bool Wants()
        {
            float distance = RaidWorldUtil.FlatDistance(Fight.LastSeen, Body.Position);
            if (distance < 170f || distance > 430f)
                return false;
            return !Fight.Sees ? Time.time - Fight.LastSeenAt > 2f : Fight.Health < ThrowsFreelyBelow || Time.time - Fight.PreyStillSince > 3f;
        }

        internal override IEnumerator Run()
        {
            Sound("molotov_aim");
            Vector3 target = Fight.Sees ? Fight.PreyIn(1f) : Fight.LastSeen;
            Body.Hold(Body.Has("IdleAggressive") ? "IdleAggressive" : "Idle");
            Breakable = true;
            float until = Time.time + 0.8f;
            while (Time.time < until)
            {
                Body.Turn(target, 360f);
                yield return null;
            }

            Throw(target);
            IEnumerator breath = Wait(0.5f, 0f);
            while (breath.MoveNext())
                yield return null;
        }

        private void Throw(Vector3 target)
        {
            GameObject bottle = Core.AddPrefab(BottlePrefab, Body.Position + new Vector3(0f, 2f, 0f), Quaternion.Euler(90f, Body.Boss.transform.eulerAngles.y, 0f), null, true);
            if (bottle == null)
                return;
            Collider mine = Body.Boss.GetComponent<Collider>();
            Collider its = bottle.GetComponent<Collider>();
            if (mine != null && its != null)
                Physics.IgnoreCollision(its, mine);
            Vector3 way = target - Body.Position;
            way.y = 0f;
            float distance = way.magnitude;
            Rigidbody rigid = bottle.GetComponent<Rigidbody>();
            rigid.drag = 2f;
            rigid.velocity = way * 2.5f;
            rigid.AddTorque(0f, 225000f, 0f);
            global::ThrownItem thrown = bottle.GetComponent<global::ThrownItem>();
            thrown.landTarget = target;
            thrown.thrown = true;
            thrown.objectThatSpawnedMe = Body.Boss.transform;
            thrown.setFallSpeed(distance);
            global::Explodes blast = bottle.GetComponent<global::Explodes>();
            if (blast != null)
            {
                blast.objectThatSpawnedMe = Body.Boss.transform;
                blast.damage = Damage * Body.DamageMultiplier;
            }

            Sound("woosh_01");
        }
    }

    // ---- The Wolfman ----

    /// <summary>Breaks off, is gone in the dark, and comes from behind. The growl tells from where.</summary>
    internal sealed class AmbushMove : MarkedMove
    {
        internal AmbushMove() : base(0.72f, 0.45f, 0.2f)
        {
        }

        internal override bool Wants()
        {
            return IsDue() && Fight.Prey != null;
        }

        internal override IEnumerator Run()
        {
            Spend();
            Sound("wolfman_idle");
            Body.Hold("Run");
            float until = Time.time + 1f;
            while (Time.time < until && Fight.Prey != null)
            {
                Vector3 away = Body.Position - Fight.Prey.transform.position;
                away.y = 0f;
                away.Normalize();
                bool moved = false;
                foreach (float turn in new[] { 0f, 35f, -35f, 70f, -70f, 100f, -100f })
                {
                    Vector3 way = Quaternion.Euler(0f, turn, 0f) * away;
                    if (!Body.Step(way, 430f))
                        continue;
                    Body.Turn(Body.Position + way * 100f, 720f);
                    moved = true;
                    break;
                }

                if (!moved)
                    break;
                yield return null;
            }

            Body.Hide(true);
            IEnumerator dark = Wait(1.4f, 0f);
            while (dark.MoveNext())
                yield return null;
            if (Fight.Prey == null)
                yield break;

            Vector3 back = -Fight.Prey.transform.up;
            back.y = 0f;
            Vector3 spot;
            if (Fight.TrySpot(Fight.Prey.transform.position, back.normalized, 45f, 300f, 390f, out spot)
                || Fight.TrySpot(Fight.Prey.transform.position, back.normalized, 180f, 260f, 420f, out spot))
                Body.Place(spot);
            Sound("wolfman_idle");
            IEnumerator growl = Wait(0.7f, 0f);
            while (growl.MoveNext())
                yield return null;
            if (Fight.Prey == null)
                yield break;
            Body.Turn(Fight.Prey.transform.position, 100000f);
            Body.Hide(false);
            Body.Release();
            Body.Boss.attackCharacter(Fight.Prey.transform);
            Rush.On(Body.Boss, 1.5f, 3f);
        }
    }

    /// <summary>He smells blood: faster for as long as the player is badly hurt.</summary>
    internal sealed class ScentMove : BossMove
    {
        private const float Below = 0.5f;
        private const float Above = 0.62f;
        private const float Factor = 1.3f;
        private float _extra;

        internal override float Cooldown { get { return 1f; } }

        internal override void Watch()
        {
            Player player = Fight.Prey as Player;
            float health = player != null && player.maxHealth > 0f ? player.health / player.maxHealth : 1f;
            if (_extra <= 0f && health < Below)
            {
                Sound("wolfman_idle");
                _extra = Body.Boss.chaseSpeed * (Factor - 1f);
                Body.Boss.chaseSpeed += _extra;
            }
            else if (_extra > 0f && health > Above)
            {
                Body.Boss.chaseSpeed -= _extra;
                _extra = 0f;
            }
        }

        internal override bool Wants()
        {
            return false;
        }

        internal override IEnumerator Run()
        {
            yield break;
        }
    }

    // ---- The Sow ----

    /// <summary>She cannot walk. Her squeal knocks the wind out of everybody who does not get away from her in time.</summary>
    internal sealed class SquealMove : BossMove
    {
        private const float Radius = 380f;
        private const float Damage = 9f;

        internal override float Cooldown { get { return 10f; } }

        internal override bool Wants()
        {
            return Fight.Distance < Radius;
        }

        internal override IEnumerator Run()
        {
            Sound("pig_big_mutant_aggressive");
            Body.Hold("DefensiveLoop");
            IEnumerator breath = Wait(1.3f, 90f);
            while (breath.MoveNext())
            {
                BossFight.Shake(Body.Position, 2f);
                yield return null;
            }

            Sound("pig_big_mutant_leverMaxPower_01", "pig_big_mutant_aggressive");
            BossFight.Shake(Body.Position, 30f);
            Body.NewBlow();
            Player player = Fight.Prey as Player;
            if (player != null && Fight.Distance < Radius)
            {
                player.stamina = Mathf.Max(0f, player.stamina - 60f);
                BossFight.Slow(player, 2.5f, 0.6f);
            }

            Body.Strike(Body.Position, Radius, Damage);
        }
    }

    /// <summary>Whoever shoots her from afar does not get to stand still: the ground goes bad under him.</summary>
    internal sealed class MuckMove : BossMove
    {
        private const float Damage = 9f;
        private const float Radius = 66f;
        private const float Delay = 0.85f;
        private const int Bursts = 3;

        internal override float Cooldown { get { return 7.5f; } }

        internal override bool Wants()
        {
            return Fight.Distance > 230f && Fight.Distance < 900f;
        }

        internal override IEnumerator Run()
        {
            Sound("pig_big_mutant_idle");
            Body.Hold("DefensiveLoop");
            // It follows him: one burst ahead of him and one beside him, several times over.
            for (int i = 0; i < Bursts && Fight.Prey != null; i++)
            {
                Vector3 ahead = Fight.PreyIn(Delay);
                Vector3 beside = Quaternion.Euler(0f, Fight.Range(0f, 360f), 0f) * Vector3.forward * Radius * 1.8f;
                BossGround.Eruption(ahead, Radius, Damage * Body.DamageMultiplier, Delay, Body.Boss);
                BossGround.Eruption(ahead + beside, Radius, Damage * Body.DamageMultiplier, Delay, Body.Boss);
                IEnumerator heave = Wait(0.55f, 60f);
                while (heave.MoveNext())
                    yield return null;
            }
        }
    }

    // ---- The Alpha Stalker ----

    /// <summary>As long as he is watched he circles. He comes the moment the prey looks away, or when he has had enough.</summary>
    internal sealed class CircleMove : BossMove
    {
        private const float Radius = 290f;
        private const float Speed = 290f;

        internal override float Cooldown { get { return 7f; } }

        internal override bool Wants()
        {
            return Fight.Sees && Fight.Distance > 190f && Fight.Distance < 480f && Fight.PreyAngle() < 70f;
        }

        internal override IEnumerator Run()
        {
            Sound("chomper_idle_growl");
            Body.Hold("Run");
            float side = Fight.Rng.Next(2) == 0 ? 1f : -1f;
            float until = Time.time + Fight.Range(2.2f, 4.2f);
            float turned = -10f;
            while (Time.time < until && Fight.Prey != null)
            {
                if (Fight.PreyAngle() > 85f || Fight.Distance < 130f)
                    break;
                Vector3 way = Body.Position - Fight.Prey.transform.position;
                way.y = 0f;
                float off = Mathf.Clamp((way.magnitude - Radius) / 100f, -1f, 1f);
                Vector3 along = Quaternion.Euler(0f, side * (90f + off * 45f), 0f) * way.normalized;
                if (Body.Step(along, Speed))
                {
                    Body.Turn(Body.Position + along * 100f, 540f);
                }
                else
                {
                    if (Time.time - turned < 0.5f)
                        break;
                    turned = Time.time;
                    side = -side;
                }

                yield return null;
            }

            if (Fight.Prey == null)
                yield break;
            Sound("chomper_growl");
            Body.Release();
            foreach (Character.Attack.Interval interval in Body.Boss.attackIntervals)
                interval.lastTimeAttacked = -999f;
            Body.Boss.attackCharacter(Fight.Prey.transform);
            Rush.On(Body.Boss, 1.45f, 2.6f);
        }
    }

    /// <summary>A shriek that brings another one out of the woods. It can be cut short.</summary>
    internal sealed class ShriekMove : MarkedMove
    {
        internal ShriekMove() : base(0.66f, 0.33f)
        {
        }

        internal override bool Wants()
        {
            return IsDue();
        }

        internal override IEnumerator Run()
        {
            Spend();
            Sound("chomper_crackScream");
            Body.Hold("Shout");
            Breakable = true;
            IEnumerator scream = Wait(1.8f, 180f);
            while (scream.MoveNext())
            {
                BossFight.Shake(Body.Position, 4f);
                yield return null;
            }

            if (Fight.Prey != null && Fight.Distance < 330f)
                BossFight.Slow(Fight.Prey, 1.8f, 0.7f);
            if (Fight.Config.GuardCount > 0)
                Fight.Director.SummonAllies(new[] { "ChomperRed" }, 1);
        }
    }

    // ---- The Drowned ----

    /// <summary>Sinks into the ground and comes up under the prey. The veins in the ground show where.</summary>
    internal sealed class BurrowMove : BossMove
    {
        private const float Damage = 24f;
        private const float Radius = 105f;
        private const float RiseSeconds = 1f;

        internal override float Cooldown { get { return 10f; } }

        internal override bool Wants()
        {
            return Fight.Distance > 150f && Fight.Distance < 900f;
        }

        internal override IEnumerator Run()
        {
            Sound("swamper_vanish");
            Body.Hold("dummy_submerge");
            IEnumerator sink = Wait(0.5f, 0f);
            while (sink.MoveNext())
                yield return null;
            Body.Hide(true);

            Vector3 from = Body.Position;
            float start = Time.time;
            float nextRipple = 0f;
            float travel = Mathf.Clamp(Fight.Distance / 380f, 0.7f, 1.6f);
            while (Time.time < start + travel && Fight.Prey != null)
            {
                if (Time.time > nextRipple)
                {
                    nextRipple = Time.time + 0.16f;
                    BossGround.Trail(Vector3.Lerp(from, Fight.Prey.transform.position, (Time.time - start) / travel));
                }

                yield return null;
            }

            if (Fight.Prey == null)
                yield break;
            Vector3 mark = Fight.Prey.transform.position;
            if (!Core.isPointWalkable(mark) && !Fight.TrySpot(mark, Vector3.forward, 180f, 40f, 120f, out mark))
                yield break;
            RaidWorldUtil.PlayFirstValid(mark, 1f, "swamper_prepare");
            BossGround.Eruption(mark, Radius, 0f, RiseSeconds, null);
            IEnumerator rise = Wait(RiseSeconds, 0f);
            while (rise.MoveNext())
                yield return null;

            Body.Place(mark);
            if (Fight.Prey != null)
                Body.Turn(Fight.Prey.transform.position, 100000f);
            Body.Hide(false);
            Body.Pose("dummy_emerge");
            Sound("swamper_jump", "swamper_splash");
            BossFight.Shake(mark, 12f);
            Body.NewBlow();
            if (Body.Strike(mark, Radius, Damage))
                BossFight.Slow(Fight.Prey, 1.6f, 0.7f);
            IEnumerator emerge = Wait(0.3f, 0f);
            while (emerge.MoveNext())
                yield return null;
            Breakable = true;
            Body.Pose("Idle");
            IEnumerator breath = Wait(0.8f, 90f);
            while (breath.MoveNext())
                yield return null;
        }
    }

    // ---- The Human Spider ----

    /// <summary>Lays eggs that hatch unless somebody smashes them first.</summary>
    internal sealed class EggsMove : MarkedMove
    {
        private const int Eggs = 2;
        private readonly List<BossEgg> _eggs = new List<BossEgg>();

        internal EggsMove() : base(0.88f, 0.6f, 0.35f)
        {
        }

        internal override bool Wants()
        {
            return IsDue() && Fight.Allies().Count < 3;
        }

        internal override IEnumerator Run()
        {
            Spend();
            Sound("spider_layEggs");
            Body.Hold("Shout");
            Breakable = true;
            IEnumerator strain = Wait(0.9f, 0f);
            while (strain.MoveNext())
                yield return null;
            for (int i = 0; i < Eggs; i++)
            {
                Vector3 spot;
                if (Fight.TrySpot(Body.Position, Quaternion.Euler(0f, i * 180f, 0f) * Body.Boss.transform.right, 40f, 70f, 130f, out spot))
                {
                    BossEgg egg = BossEgg.Lay(spot, Fight.Director);
                    if (egg != null)
                        _eggs.Add(egg);
                }
            }
        }

        internal override void Leave()
        {
            foreach (BossEgg egg in _eggs)
            {
                if (egg != null)
                    Object.Destroy(egg.gameObject);
            }

            _eggs.Clear();
        }
    }

    /// <summary>A short crouch, then it darts across the room and holds on for a moment.</summary>
    internal sealed class DartMove : BossMove
    {
        private const float Speed = 640f;
        private const float Damage = 17f;

        internal override float Cooldown { get { return 4.5f; } }

        internal override bool Wants()
        {
            return Fight.Sees && Fight.Distance > 150f && Fight.Distance < 430f;
        }

        internal override IEnumerator Run()
        {
            Sound("humanspider_prehand", "humanspider_growl");
            Body.Hold("Idle");
            Breakable = true;
            IEnumerator crouch = Wait(0.45f, 540f);
            while (crouch.MoveNext())
                yield return null;
            Breakable = false;

            Sound("humanspider_hand");
            Body.Pose("Run");
            Body.NewBlow();
            Vector3 way = Body.Forward;
            float until = Time.time + Mathf.Clamp(Fight.Distance / Speed + 0.12f, 0.3f, 0.75f);
            while (Time.time < until && Body.Step(way, Speed))
            {
                if (Body.Strike(Body.Position + way * 30f, 45f, Damage))
                {
                    BossFight.Slow(Fight.Prey, 1.3f, 0.6f);
                    BossFight.Shake(Body.Position, 14f);
                    break;
                }

                yield return null;
            }

            Body.Pose("Idle");
            IEnumerator breath = Wait(0.35f, 200f);
            while (breath.MoveNext())
                yield return null;
        }
    }

    /// <summary>Badly hit, it changes places with one of its brood.</summary>
    internal sealed class SwapMove : BossMove
    {
        private const float Pain = 0.05f;
        private const string Splat = "FX/Splats/splat_egg_medium_01_play";
        private float _healthBefore = 1f;
        private float _measuredAt;
        private bool _hurt;

        internal override float Cooldown { get { return 7f; } }

        internal override void Watch()
        {
            if (Time.time - _measuredAt < 1f)
            {
                _hurt |= _healthBefore - Fight.Health > Pain;
                return;
            }

            _hurt = _healthBefore - Fight.Health > Pain;
            _healthBefore = Fight.Health;
            _measuredAt = Time.time;
        }

        internal override bool Wants()
        {
            return _hurt && Fight.Allies().Count > 0;
        }

        internal override IEnumerator Run()
        {
            _hurt = false;
            List<Character> brood = Fight.Allies();
            Character other = brood[Fight.Rng.Next(brood.Count)];
            Vector3 mine = Body.Position;
            Vector3 its = other.transform.position;
            Core.AddPrefab(Splat, Core.getYPos(mine, PosType.low1, false), Quaternion.Euler(90f, 0f, 0f), null, true);
            Core.AddPrefab(Splat, Core.getYPos(its, PosType.low1, false), Quaternion.Euler(90f, 0f, 0f), null, true);
            Sound("humanspider_outOfFOV", "humanspider_growl");
            Body.Place(its);
            other.teleport(new Vector3(mine.x, other.transform.position.y, mine.z));
            yield return null;
        }
    }
}
