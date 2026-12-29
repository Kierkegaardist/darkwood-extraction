using System;
using System.Collections;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using Player = global::Player;

    /// <summary>Plays the boss's own moves and the fight it rolled for this raid. Sleeps with the boss while the world grid hides it.</summary>
    internal sealed class HvtBehaviorController : MonoBehaviour
    {
        private const float CallIntervalSeconds = 15f;
        private const float CallRadius = 1200f;
        private const float EnrageHealthFraction = 0.5f;
        private const float EnrageSpeedBonus = 2f;
        private const float EnragedLeapInterval = 3f;
        private const string LeapAttackName = "skok";

        // The Wolfman's sheet has Shooting_Start, _Loop and _End, which the game plays for any "custom animation".
        private const string ShootingClip = "Shooting";
        private const float MinRifleDistance = 260f;
        private const float MaxRifleDistance = 680f;
        private const float AimSeconds = 0.75f;
        private const float ShotSeconds = 0.13f;
        private const int ShotsPerBurst = 5;
        private const float FirstBurstDelay = 2f;
        private const float BurstPauseSeconds = 7f;
        private const int RifleDamage = 8;
        private const float RifleSpreadDegrees = 6f;
        private const float TurnDegreesPerSecond = 220f;

        /// <summary>Between two moves the game's own AI fights.</summary>
        private const float MoveGapSeconds = 1.6f;
        /// <summary>The share of his health it takes to stagger him, so that nobody can hold him in place with a pistol.</summary>
        private const float PoiseShare = 0.14f;
        private const float MostTrappedSeconds = 3f;
        /// <summary>Left alone for this long he recovers.</summary>
        private const float RestSeconds = 20f;
        private const float RestSharePerSecond = 0.01f;

        private readonly List<BossMove> _moves = new List<BossMove>();
        private BossBody _body;
        private BossFight _state;
        private BossMove _move;
        private IEnumerator _steps;
        private float _nextMoveAt;
        private bool _hardened;
        private float _staggerBelow;
        private bool _wasStaggered;
        private float _huntedAt;
        private float _trappedAt = -1f;

        private readonly List<float> _summonsLeft = new List<float>();
        private Character _boss;
        private HvtFightConfig _fight;
        private EncounterDirector _director;
        private IDiagnosticsService _diagnostics;
        private bool _enrages;
        private float _nextCallTime;
        private float _nextBurstTime;
        private bool _hunting;
        private bool _shooting;
        private int _shotsLeft;
        private float _nextShotTime;

        /// <summary>The name of the move he is in the middle of, for tests.</summary>
        internal string CurrentMove { get { return _move == null ? string.Empty : _move.GetType().Name; } }

        public void Initialize(Character boss, HvtBossConfig config, EncounterDirector director, IDiagnosticsService diagnostics)
        {
            HvtFightConfig fight = config.Fight;
            _boss = boss;
            _fight = fight;
            _director = director;
            _diagnostics = diagnostics;
            _enrages = fight.Has(HvtFightConfig.Enrage);
            if (fight.SummonAtHealth != null)
                _summonsLeft.AddRange(fight.SummonAtHealth);
            boss.chaseSpeed *= fight.SpeedMultiplier;
            // The Sow never staggers, by nature.
            _hardened = !boss.dontGetInterrupted;
            boss.afraidOfGunshots = false;
            _huntedAt = -1f;

            _body = new BossBody(boss, config.DamageMultiplier);
            _state = new BossFight(_body, config, director);
            foreach (string trait in config.Traits)
            {
                foreach (BossMove move in MovesOf(trait))
                {
                    move.Join(_state);
                    _moves.Add(move);
                }
            }
        }

        private static IEnumerable<BossMove> MovesOf(string trait)
        {
            switch (trait)
            {
                case HvtBossConfig.PackTrait: return new BossMove[] { new SicMove(), new RecallMove(), new ChargeMove() };
                case HvtBossConfig.TrapsTrait: return new BossMove[] { new TrapsMove(), new FirebombMove() };
                case HvtBossConfig.AmbushTrait: return new BossMove[] { new AmbushMove(), new ScentMove() };
                case HvtBossConfig.FilthTrait: return new BossMove[] { new SquealMove(), new MuckMove() };
                case HvtBossConfig.StalkTrait: return new BossMove[] { new ShriekMove(), new CircleMove() };
                case HvtBossConfig.BurrowTrait: return new BossMove[] { new BurrowMove() };
                case HvtBossConfig.BroodTrait: return new BossMove[] { new EggsMove(), new SwapMove(), new DartMove() };
                default: return new BossMove[0];
            }
        }

        private void Update()
        {
            if (_boss == null || _fight == null)
                return;
            if (!_boss.alive || _boss.dying)
            {
                if (_move != null)
                    EndMove();
                return;
            }

            bool hunting = IsHuntingPlayer();
            _state.Look();
            TickPoise();
            TickMoves();
            if (hunting && !_hunting)
                _nextBurstTime = Mathf.Max(_nextBurstTime, Time.time + FirstBurstDelay);
            _hunting = hunting;
            if (hunting && Time.time >= _nextCallTime)
                Call();
            if (_fight.Has(HvtFightConfig.Rifle))
                TickRifle();

            // Health is still 0 until Character.init has run.
            if (_boss.Health <= 0f || _boss.maxHealth <= 0f)
                return;
            float health = _boss.Health / _boss.maxHealth;
            if (_enrages && health <= EnrageHealthFraction && !_body.Held)
            {
                _enrages = false;
                Enrage();
            }

            // One hard hit past several of them brings only one group.
            int due = _summonsLeft.FindAll(mark => health <= mark).Count;
            if (due > 0)
            {
                _summonsLeft.RemoveAll(mark => health <= mark);
                int came = _director.SummonAllies(_fight);
                _diagnostics?.LogInfo("Encounters: " + _boss.name + " called " + came + "/" + _fight.SummonCount + ".");
            }
        }

        private void OnDisable()
        {
            StopShooting();
            if (_move != null)
                EndMove();
        }

        private void OnDestroy()
        {
            foreach (BossMove move in _moves)
                move.Leave();
        }

        // ---- His own moves ----

        private void TickMoves()
        {
            bool hunts = _state.Prey != null;
            if (hunts)
            {
                if (_huntedAt < 0f)
                {
                    foreach (BossMove move in _moves)
                        move.Rouse();
                }

                _huntedAt = Time.time;
                foreach (BossMove move in _moves)
                    move.Watch();
            }
            else if (_huntedAt >= 0f && Time.time - _huntedAt > RestSeconds)
            {
                _huntedAt = -1f;
            }

            if (!hunts && _huntedAt < 0f && _boss.Health > 0f && _boss.Health < _boss.maxHealth)
                _boss.Health = Mathf.Min(_boss.maxHealth, _boss.Health + _boss.maxHealth * RestSharePerSecond * Time.deltaTime);

            if (_move != null)
            {
                _body.Keep();
                if (_boss.inBearTrap || _boss.gettingHit && _move.Breakable)
                {
                    EndMove();
                    return;
                }

                bool more = false;
                try
                {
                    more = _steps.MoveNext();
                }
                catch (Exception ex)
                {
                    // He must get his body back, whatever went wrong.
                    _diagnostics?.LogWarning("Encounters: " + CurrentMove + " failed: " + ex.Message);
                    _moves.Remove(_move);
                }

                if (!more)
                    EndMove();
                return;
            }

            if (!hunts || _shooting || Time.time < _nextMoveAt || !_body.IsFree)
                return;
            foreach (BossMove move in _moves)
            {
                if (Time.time < move.ReadyAt || !move.Wants())
                    continue;
                _move = move;
                _steps = move.Run();
                return;
            }
        }

        private void EndMove()
        {
            BossMove move = _move;
            _move = null;
            _steps = null;
            move.Breakable = false;
            move.ReadyAt = Time.time + move.Cooldown;
            _nextMoveAt = Time.time + MoveGapSeconds;
            _body.Release();
        }

        /// <summary>He only staggers after a good deal of damage, or when a blow lands in the middle of a warning.</summary>
        private void TickPoise()
        {
            if (_boss.Health <= 0f || _boss.maxHealth <= 0f)
                return;
            if (_hardened)
            {
                if (_boss.gettingHit && !_wasStaggered || _staggerBelow <= 0f)
                    _staggerBelow = _boss.Health - _boss.maxHealth * PoiseShare;
                _wasStaggered = _boss.gettingHit;
                _boss.dontGetInterrupted = !(_boss.Health <= _staggerBelow || _move != null && _move.Breakable);
            }

            // A trap holds him, but not for good.
            if (!_boss.inBearTrap && !_boss.immobilised)
                _trappedAt = -1f;
            else if (_trappedAt < 0f)
                _trappedAt = Time.time;
            else if (Time.time - _trappedAt > MostTrappedSeconds && !_boss.endingInBearTrap)
                FreeFromTrap();
        }

        private void FreeFromTrap()
        {
            _boss.startingInBearTrap = false;
            _boss.endingInBearTrap = _boss.inBearTrap;
            if (_boss.effects != null)
                _boss.effects.deleteThisTypeOfEffect(CharacterEffectType.immobilise);
            _boss.immobilised = false;
        }

        private bool IsHuntingPlayer()
        {
            return _boss.target != null && _boss.target.GetComponent<Player>() != null;
        }

        private void Call()
        {
            bool pack = _fight.Has(HvtFightConfig.CallPack);
            if (!pack && !_fight.Has(HvtFightConfig.CallSwamp))
                return;
            _nextCallTime = Time.time + CallIntervalSeconds;
            if (pack)
                RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "dog_howl");
            else
                RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "swamper_aggressive", "swamper_prepare");
            // The howl also wakes sleepers.
            AlertAllies(pack);
        }

        private void AlertAllies(bool isAggressiveAction)
        {
            // Finds active characters only; the ones the world grid put to sleep are too far away anyway.
            foreach (Character ally in FindObjectsOfType<Character>())
            {
                if (ally == _boss || !ally.alive || ally.dying || ally.faction != _boss.faction
                    || RaidWorldUtil.FlatDistance(ally.transform.position, _boss.transform.position) > CallRadius)
                    continue;
                // Patrols of a merchant's faction decide for themselves whether the player is an enemy.
                RaidEncounterIdentity identity = ally.GetComponent<RaidEncounterIdentity>();
                if (identity == null || identity.IsRenegade || string.IsNullOrEmpty(identity.FactionId))
                    ally.beAlerted(_boss.target, isAggressiveAction);
            }
        }

        private void Enrage()
        {
            if (_boss.name.IndexOf("Chomper", StringComparison.OrdinalIgnoreCase) >= 0)
                RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "chomper_crackScream");
            else
                RaidWorldUtil.PlayFirstValid(_boss.transform.position, 1f, "wolfman_idle");
            _boss.chaseSpeed += EnrageSpeedBonus;

            // A copy with the same order, so no list shared with other characters changes.
            List<Character.Attack> attacks = ArmedScavConfigurator.CloneAttacks(_boss);
            foreach (Character.Attack attack in attacks)
            {
                if (string.Equals(attack.name, LeapAttackName, StringComparison.OrdinalIgnoreCase))
                    attack.attackInterval = Mathf.Min(attack.attackInterval, EnragedLeapInterval);
            }

            _boss.attacks = attacks;
        }

        // ---- Rifle ----

        private void TickRifle()
        {
            if (_shooting)
            {
                // Any hit that staggers him, and his own claws, end the burst. So does the game when he changes his mind.
                if (!_boss.playingCustomAni || _boss.gettingHit || _boss.attacking || _boss.inBearTrap || !_hunting)
                {
                    StopShooting();
                    return;
                }

                Turn();
                if (Time.time < _nextShotTime)
                    return;
                if (_shotsLeft == 0)
                {
                    StopShooting();
                    return;
                }

                _boss.startingCustomAni = false;
                _shotsLeft--;
                _nextShotTime = Time.time + ShotSeconds;
                ArmedScavConfigurator.Shoot(_boss, _boss.target, RifleDamage, RifleSpreadDegrees, _diagnostics);
                return;
            }

            if (!_hunting || _move != null || Time.time < _nextBurstTime || _boss.playingCustomAni || _boss.gettingHit || _boss.attacking
                || _boss.inBearTrap || _boss.jumping || _boss.inWater)
                return;
            float distance = RaidWorldUtil.FlatDistance(_boss.transform.position, _boss.target.position);
            if (distance < MinRifleDistance || distance > MaxRifleDistance
                || Physics.Linecast(_boss.transform.position, _boss.target.position, EncounterDirector.WallLayerMask))
                return;

            _shooting = true;
            _shotsLeft = ShotsPerBurst;
            _nextShotTime = Time.time + AimSeconds;
            _boss.customAni = ShootingClip;
            _boss.hasCustomAnimStartEndAnims = true;
            _boss.startingCustomAni = true;
            _boss.endingCustomAni = false;
            _boss.playingCustomAni = true;
        }

        private void Turn()
        {
            Vector3 aim = _boss.target.position - _boss.transform.position;
            aim.y = 0f;
            if (aim == Vector3.zero)
                return;
            float yaw = Mathf.MoveTowardsAngle(
                _boss.transform.eulerAngles.y, Quaternion.LookRotation(aim).eulerAngles.y, TurnDegreesPerSecond * Time.deltaTime);
            _boss.transform.rotation = Quaternion.Euler(90f, yaw, 0f);
        }

        /// <summary>Standing still is part of the animation, so it must never be left running.</summary>
        private void StopShooting()
        {
            if (!_shooting)
                return;
            _shooting = false;
            _nextBurstTime = Time.time + BurstPauseSeconds;
            if (_boss == null)
                return;
            _boss.playingCustomAni = false;
            _boss.startingCustomAni = false;
            _boss.endingCustomAni = false;
            _boss.hasCustomAnimStartEndAnims = false;
            _boss.customAni = string.Empty;
        }
    }
}
