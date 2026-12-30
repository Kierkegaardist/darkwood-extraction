using System;
using System.Collections.Generic;
using System.Linq;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace DarkwoodExtraction.Plugin.Hideout
{
    /// <summary>
    /// Runs one siege of the hideout: dusk, attack waves, generator fuel, checkpoints and the victory call.
    /// It never writes to the campaign. The coordinator reads the totals here, which stay valid until
    /// <see cref="StopAndCleanup"/>.
    /// </summary>
    public sealed class HideoutSiegeDirector : IHideoutSiegeDirector
    {
        private const string LogTag = "[Siege] ";

        private const float ScavengerDuration = 100f;
        private const float SwarmDuration = 110f;
        private const float SpawnCutoffBeforeEnd = 15f;

        private const float SpawnSpacingSeconds = 0.5f;
        private const float SpawnRetrySeconds = 2f;
        private const int MaxSpawnRetries = 6;
        private const int PositionAttempts = 24;
        private const float SpawnMinDistance = 750f;
        private const float SpawnMaxDistance = 1150f;
        // From the outermost walls, whatever the size of the house.
        private const float SpawnMinMargin = 450f;
        private const float SpawnMaxMargin = 850f;
        private const float SpawnLateralJitter = 180f;
        private const float PreferredPlayerDistance = 700f;
        private const float MinimumPlayerDistance = 450f;

        private const float FirstWatchSeconds = 1f;
        private const float WatchIntervalSeconds = 4f;
        private const float StallDistance = 15f;
        private const float PassReach = 110f;
        private const float PassSeconds = 3f;
        private const float FixtureReach = 200f;
        private const float BarricadeReach = 170f;
        private const float FarBarricadeReach = 600f;
        private const int RousesBeforeBarricade = 2;
        private const float BarricadeFightSeconds = 6f;

        private const float SecondsPerFuelUnit = 5f;
        private const float CheckpointIntervalSeconds = 25f;
        private const float BannerSeconds = 4f;
        private const float AlertPollSeconds = 0.5f;

        private const int BannerNone = 0;
        private const int BannerUnderAttack = SiegeAlertSeverity.UnderAttack; // 1
        private const int BannerWave = 2; // also power and the start of the siege
        private const int BannerBarricadeDown = SiegeAlertSeverity.BarricadeDown; // 3
        private const int BannerBreach = SiegeAlertSeverity.Breach; // 4

        private const int MorningMinute = 540;
        // Still day for Core.isDay (night starts at 1100), so no native night logic wakes up.
        private const int DuskMinute = 1065;
        private const float DuskRampSeconds = 6f;
        private const float DuskStepSeconds = 0.1f;

        private const float FallbackYardHalfExtent = 1300f;
        /// <summary>Beyond this overshoot the player was moved by something other than walking.</summary>
        private const float NudgeLimit = 100f;

        private const string Breacher = SiegePlanner.Breacher;
        private const float BreacherStrength = 1.25f;
        private const string Gunman = ArmedScavConfigurator.GunmanPrefab;
        private const string PackDog = SiegePlanner.PackDog;
        private const float HulkSize = 1.35f;
        private const float HulkHealth = 2.4f;
        private const float HulkDamage = 1.25f;
        private const float CueSeconds = 3.5f;
        private const float CueDistance = 500f;
        private const float GunsHoldDistance = 210f;
        private const float WreckReach = 1100f;
        /// <summary>A mutated dog does 10.</summary>
        private const int DogDoorDamage = 7;
        private const float WaitDistance = 150f;
        private const float LeaderToughness = 1.6f;
        private const float FleeSeconds = 6f;
        private const float FleeDistance = 1500f;
        private static readonly string[] Raiders = { SiegePlanner.Pitchfork, SiegePlanner.Torch };

        private sealed class PendingSpawn
        {
            public string Prefab;
            public bool IsLeader;
            public bool IsIntruder;
            /// <summary>None: each comes from the next side.</summary>
            public OpeningFacing Side;
            public int Retries;
            public float NotBefore;
        }

        private const int MaxTraces = 24;

        /// <summary>A man of the faction, as he is in the campaign.</summary>
        private sealed class CrewMan
        {
            public Person Person;
            public Character Character;
            public bool Dead;
            public bool Hurt;
        }

        private const float HurtBelow = 0.6f;
        /// <summary>Who has not come yet.</summary>
        private List<Person> _crewLeft = new List<Person>();
        private readonly List<CrewMan> _crew = new List<CrewMan>();

        /// <summary>Adds what became of the attackers. Null stays null: nothing was captured.</summary>
        internal List<PersonFate> WithCrew(List<PersonFate> own)
        {
            if (_crew.Count == 0)
                return own;
            List<PersonFate> all = own != null ? new List<PersonFate>(own) : new List<PersonFate>();
            foreach (CrewMan man in _crew)
            {
                if (!man.Dead && man.Character != null)
                    man.Hurt = man.Character.health < man.Character.maxHealth * HurtBelow;
                if (man.Dead || man.Hurt)
                    all.Add(new PersonFate { PersonId = man.Person.Id, Dead = man.Dead, Wounded = !man.Dead });
            }

            return all;
        }

        private sealed class Hostile
        {
            public Character Character;
            public CrewMan Man;
            public bool IsLeader;
            public Vector3 LastPosition;
            public float NextWatchAt;
            /// <summary>How often in a row it had to be sent after the player again.</summary>
            public int Roused;
            public bool HasBeenInside;
            /// <summary>Furniture he climbs over, and until when.</summary>
            public readonly List<Collider> Passed = new List<Collider>();
            public float PassUntil;
            /// <summary>A gunman who shoots from outside until then.</summary>
            public float HoldUntil;
            /// <summary>Which of the closest windows is his.</summary>
            public int Place;
            /// <summary>He goes for a barricade first.</summary>
            public bool IsWrecker;
        }

        private readonly IDiagnosticsService _diagnostics;
        private SiegePlan _plan = new SiegePlan();
        private readonly HashSet<SiegeWave> _heard = new HashSet<SiegeWave>();
        private int _nextCut;
        /// <summary>The attackers have cut the power until then. 0: they have not.</summary>
        private float _cutUntil;
        private readonly List<PendingSpawn> _pendingSpawns = new List<PendingSpawn>();
        private readonly List<Hostile> _hostiles = new List<Hostile>();
        private readonly List<HideoutMessRecord> _traces = new List<HideoutMessRecord>();
        private readonly List<Character> _activeHostileCharacters = new List<Character>();
        private readonly List<TrackedOpening> _trackedOpenings = new List<TrackedOpening>();
        private readonly List<OpeningFacing> _occupiedSides = new List<OpeningFacing>();
        private readonly List<Transform> _openingTransforms = new List<Transform>();
        private int _nextSpawnSide;

        private bool _active;
        /// <summary>Their leader is dead and they run.</summary>
        private bool _broken;
        private float _brokenFor;
        private bool _victoryNotified;
        private long _sessionId;
        private SiegeKind _kind;
        private string _attackerFactionId = string.Empty;
        /// <summary>Whose colors the human attackers wear. Also set when the siege was announced for no faction.</summary>
        private string _crewFactionId = string.Empty;
        private int _threatTier = 1;
        private System.Random _rng;
        private int _nextWave;
        private bool _waveSpawning;
        private int _nextSpawnNumber;
        private float _nextSpawnAt;
        private int _lostHostiles;
        private float _lastCheckpointAt;

        private bool _standalone;
        private Rect _yard;
        private Vector3 _lastInsidePosition;

        private bool _duskOwned;
        private float _duskElapsed;
        private float _duskStepTimer;

        private bool _lightsOn;
        private bool _blackout;
        private int _fuelReserved;
        private int _fuelConsumed;
        private int _totalFuelAtStart;
        private float _fuelTimer;
        private float _secondsPerUnit = SecondsPerFuelUnit;

        private string _bannerText = string.Empty;
        private float _bannerRemaining;
        private int _bannerPriority;
        private float _alertPollTimer;

        public HideoutSiegeDirector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
            HudSnapshot = new SiegeHudSnapshot();
        }

        public bool IsSiegeActive
        {
            get { return _active; }
        }

        internal SiegeSecurity Security { get; } = new SiegeSecurity();

        public int ActiveHostileCount
        {
            get { return _hostiles.Count; }
        }

        public int EnemiesDefeated { get; private set; }

        public int FuelConsumed
        {
            get { return _fuelConsumed; }
        }

        public float ElapsedSeconds { get; private set; }
        public float TotalDurationSeconds { get; private set; }
        public SiegeHudSnapshot HudSnapshot { get; private set; }

        private int MaxActiveHostiles
        {
            get { return 3 + _threatTier * 2 + _plan.ExtraActive; }
        }

        private float SpawnCutoff
        {
            get { return TotalDurationSeconds - SpawnCutoffBeforeEnd; }
        }

        public bool StartSiege(long sessionGenerationId, ActiveSiegeLedger ledger, CampaignProfile profile, out string error)
        {
            StopAndCleanup();

            var player = Player.Instance;
            if (ledger == null || profile == null)
                error = "The siege has no ledger or profile.";
            else if (ledger.Kind != SiegeKind.ScavengerRaid && ledger.Kind != SiegeKind.NightfallSwarm)
                error = "Unknown siege kind '" + ledger.Kind + "'.";
            else if (player == null || !RaidWorldUtil.IsPlayerAlive())
                error = "There is no living player to defend the hideout.";
            else if (CharacterSpawner.Instance == null || Controller.Instance == null)
                error = "The hideout scene is not ready.";
            else
                error = string.Empty;
            if (error.Length > 0)
                return false;

            _sessionId = sessionGenerationId;
            _kind = ledger.Kind;
            _attackerFactionId = _kind == SiegeKind.ScavengerRaid ? (ledger.AttackerFactionId ?? string.Empty) : string.Empty;
            _crewFactionId = FactionStandingPolicy.PickSiegeCrew(profile, _attackerFactionId, ledger.Seed);
            _crewLeft = profile.Population != null ? BasePolicy.SiegeCrew(profile, _crewFactionId) : new List<Person>();
            _crew.Clear();
            _threatTier = Mathf.Clamp(ledger.ThreatTier, 1, 3);
            _rng = new System.Random(ledger.Seed ^ 0x53494547);
            TotalDurationSeconds = _kind == SiegeKind.ScavengerRaid ? ScavengerDuration : SwarmDuration;

            _totalFuelAtStart = profile.Hideout != null ? Math.Max(0, profile.Hideout.GeneratorFuelUnits) : 0;
            _fuelReserved = Math.Max(0, ledger.FuelReserved);
            _lightsOn = ledger.GeneratorOnAtStart;
            float drain = 1f;
            Guard("fuel drain perk", () =>
            {
                var modifiers = PluginServices.OvenPerks?.ResolveModifiers(profile);
                if (modifiers != null)
                    drain = modifiers.SiegeFuelDrainMultiplier;
            });
            Guard("devices", () => drain *= 1f + HideoutBuildPolicy.DeviceFuelPercent(PluginServices.Catalog?.Furniture, profile) / 100f);
            _secondsPerUnit = SecondsPerFuelUnit / (drain > 0.01f ? drain : 1f);

            // Darkwood's hideout scene comes with an invisible player, whom nobody can attack.
            player.setInvisible(false);
            ChooseGround(player);
            Guard("security", () => Security.Begin(_lightsOn));
            BuildWaves(profile);
            AnswerHelp(DiplomacyPolicy.SiegeHelp(profile, _kind).Count);
            if (profile.Population != null)
                KeepToCrew(BasePolicy.SiegeSize(_crewLeft.Count));
            // After the waves: it draws from the same random numbers, and a seed must keep its attackers.
            Guard("tracked openings", () => PopulateTrackedOpenings(profile));
            Guard("siege alert baseline", () => PluginServices.Fortifications?.ResetSiegeAlertBaseline());
            Guard("barricades", () =>
            {
                PluginServices.Furniture?.Barricades.ResetAlerts();
                PluginServices.Furniture?.Barricades.Rescan(null);
            });

            _duskOwned = true;
            _active = true;
            var attacker = _kind == SiegeKind.ScavengerRaid ? FactionStandingPolicy.Find(_attackerFactionId) : null;
            ShowBanner(_kind == SiegeKind.ScavengerRaid
                ? (attacker != null ? attacker.DisplayName + " OUTSIDE" : "SCAVENGERS OUTSIDE")
                : "SWARM OUTSIDE");
            UpdateHud();
            _diagnostics?.LogInfo(LogTag + _kind + " tier " + _threatTier + " started, standalone=" + _standalone
                + ", plan " + _plan.Id + ", attackers of " + _crewFactionId + ", generator " + (_lightsOn ? "on" : "off") + ", fuel reserve " + _fuelReserved + "/" + _totalFuelAtStart
                + ", " + _trackedOpenings.Count + " openings across " + _occupiedSides.Count + " sides.");
            return true;
        }

        public bool OwnsHostile(object characterComponent)
        {
            return _active && FindHostile(characterComponent) >= 0;
        }

        /// <summary>Counts a real death once. Despawns never come through here.</summary>
        public void NotifyHostileDefeated(object characterComponent)
        {
            if (!_active)
                return;
            int index = FindHostile(characterComponent);
            if (index < 0)
                return;
            Guard("trace", () => Leave(HideoutMessPolicy.Blood, _hostiles[index].Character.transform.position));
            bool wasLeader = _hostiles[index].IsLeader;
            if (_hostiles[index].Man != null)
                _hostiles[index].Man.Dead = true;
            _hostiles.RemoveAt(index);
            EnemiesDefeated++;
            if (wasLeader && !_broken)
                Guard("flight", BreakOff);
        }

        /// <summary>Blood and mud that will have to be cleaned up. Settlement decides how much of it stays.</summary>
        internal List<HideoutMessRecord> SnapshotTraces()
        {
            // Blood first, in case there is too much.
            return _traces.OrderBy(t => t.Kind == HideoutMessPolicy.Blood ? 0 : 1).ToList();
        }

        private static float InTile(float at)
        {
            var middle = (HideoutPlanGrid.ToWorld(HideoutPlanGrid.ToCell(at)) + HideoutPlanGrid.ToWorld(HideoutPlanGrid.ToCell(at) + 1)) / 2f;
            return Mathf.Clamp(at, middle - 10f, middle + 10f);
        }

        private void Leave(string kind, Vector3 at)
        {
            var view = PluginServices.StructureView;
            var looks = PluginServices.Catalog?.Mess?.Find(kind)?.Looks.Count ?? 0;
            if (looks == 0 || _traces.Count >= MaxTraces || view == null || !view.IsActive || !view.Grid.HasFloor(HideoutPlanGrid.ToCell(at.x), HideoutPlanGrid.ToCell(at.z)))
                return;
            // Marks in a doorway or at a window would mostly lie under the wall.
            at.x = InTile(at.x);
            at.z = InTile(at.z);
            _traces.Add(new HideoutMessRecord
            {
                Id = "trace/" + (_traces.Count + 1), Kind = kind, X = Mathf.Round(at.x), Z = Mathf.Round(at.z),
                Yaw = Mathf.Floor(RaidWorldUtil.Range(_rng, 0f, 360f)), Look = _rng.Next(looks)
            });
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (sessionGenerationId != _sessionId)
                return;
            // HideoutController does not tick during a siege, so the clock is held here. It stays held between
            // the victory and the cleanup, and also while the game is paused.
            HoldClock();
            if (!_active)
                return;

            if (deltaTime > 0f && !Core.Paused && Time.timeScale > 0f && !_victoryNotified)
                Advance(deltaTime);
            // A victory may have made the coordinator stop this siege already.
            if (_active)
                UpdateHud();
        }

        /// <summary>Removes the surviving attackers without loot. The totals and the dusk stay.</summary>
        public void StopForVictory()
        {
            _active = false;
            _pendingSpawns.Clear();
            DestroyHostiles();
            HudSnapshot = new SiegeHudSnapshot();
        }

        public void StopAndCleanup()
        {
            _active = false;
            Security.End();
            DestroyHostiles();

            if (_blackout || _cutUntil > 0f)
                RefreshGenerator(PluginServices.Coordinator?.CurrentProfile);
            // A late cleanup must not turn back the clock of a raid.
            if (_duskOwned && !PluginServices.IsInExtractionRun)
                Guard("morning light", () => SetClock(MorningMinute));

            _plan = new SiegePlan();
            _heard.Clear();
            _nextCut = 0;
            _cutUntil = 0f;
            _pendingSpawns.Clear();
            _traces.Clear();
            _trackedOpenings.Clear();
            _occupiedSides.Clear();
            _openingTransforms.Clear();
            _nextSpawnSide = 0;
            _broken = false;
            _brokenFor = 0f;
            _victoryNotified = false;
            _sessionId = 0;
            _kind = SiegeKind.None;
            _attackerFactionId = string.Empty;
            _crewFactionId = string.Empty;
            _threatTier = 1;
            _rng = null;
            _nextWave = 0;
            _waveSpawning = false;
            _nextSpawnNumber = 0;
            _nextSpawnAt = 0f;
            _lostHostiles = 0;
            _lastCheckpointAt = 0f;
            _standalone = false;
            _duskOwned = false;
            _duskElapsed = 0f;
            _duskStepTimer = 0f;
            _lightsOn = false;
            _blackout = false;
            _fuelReserved = 0;
            _fuelConsumed = 0;
            _totalFuelAtStart = 0;
            _fuelTimer = 0f;
            _secondsPerUnit = SecondsPerFuelUnit;
            _bannerText = string.Empty;
            _bannerRemaining = 0f;
            _bannerPriority = BannerNone;
            _alertPollTimer = 0f;
            EnemiesDefeated = 0;
            ElapsedSeconds = 0f;
            TotalDurationSeconds = 0f;
            HudSnapshot = new SiegeHudSnapshot();
        }

        private void Advance(float deltaTime)
        {
            Guard("dusk", () => RampDusk(deltaTime));
            PruneHostiles();
            // The dead neither win nor burn fuel; the coordinator settles the defeat.
            if (!RaidWorldUtil.IsPlayerAlive())
                return;

            ElapsedSeconds = Mathf.Min(TotalDurationSeconds, ElapsedSeconds + deltaTime);
            _bannerRemaining = Mathf.Max(0f, _bannerRemaining - deltaTime);
            if (_bannerRemaining <= 0f)
                _bannerPriority = BannerNone;

            Guard("yard", ContainPlayer);
            BurnFuel(deltaTime);
            if (_broken)
            {
                _brokenFor += deltaTime;
            }
            else
            {
                Announce();
                LaunchWaves();
                Guard("power", CutPower);
                SpawnNext();
                WatchHostiles();
            }
            Guard("security", () =>
            {
                Security.Tick(deltaTime, _lightsOn, GetActiveHostileCharacters());
                if (Security.TakeReport(out var report))
                    ShowBanner(report, BannerUnderAttack);
            });
            PollAlerts(deltaTime);

            if (IsWon())
            {
                Guard("traps", Security.SetAllTraps);
                _victoryNotified = true;
                _diagnostics?.LogInfo(LogTag + "Held after " + Mathf.RoundToInt(ElapsedSeconds) + "s, defeated "
                    + EnemiesDefeated + ", lost track of " + _lostHostiles + ", fuel burned " + _fuelConsumed + ".");
                PluginServices.Coordinator?.NotifySiegeVictory(_sessionId);
                return;
            }

            bool waveFinished = _waveSpawning && _pendingSpawns.Count == 0;
            if (waveFinished)
                _waveSpawning = false;
            if (waveFinished || ElapsedSeconds - _lastCheckpointAt >= CheckpointIntervalSeconds)
                Checkpoint();
        }

        private bool IsWon()
        {
            if (ElapsedSeconds >= TotalDurationSeconds || _broken && _brokenFor >= FleeSeconds)
                return true;
            // Without a single kill the yard is only empty because spawning failed; that has to be waited out.
            return _nextWave >= _plan.Waves.Count && _pendingSpawns.Count == 0 && _hostiles.Count == 0 && EnemiesDefeated > 0;
        }

        // ---- light and clock -------------------------------------------------------------

        private void HoldClock()
        {
            if (!_duskOwned)
                return;
            var controller = Controller.Instance;
            if (controller != null && controller.DoUpdateTime)
                controller.DoUpdateTime = false;
        }

        private void RampDusk(float deltaTime)
        {
            var controller = Controller.Instance;
            if (controller == null)
                return;
            _duskElapsed += deltaTime;
            _duskStepTimer -= deltaTime;
            if (_duskStepTimer > 0f)
                return;
            _duskStepTimer = DuskStepSeconds;

            int minute = Mathf.RoundToInt(Mathf.Lerp(MorningMinute, DuskMinute, _duskElapsed / DuskRampSeconds));
            if (controller.CurrentTime != minute)
                SetClock(minute);
        }

        /// <summary>refreshTime would run the native day and night events; this only changes the light.</summary>
        private static void SetClock(int minute)
        {
            var controller = Controller.Instance;
            if (controller == null)
                return;
            controller.DoUpdateTime = false;
            controller.CurrentTime = minute;
            controller.refreshTimeNoLogic();
        }

        // ---- fuel ------------------------------------------------------------------------

        private void BurnFuel(float deltaTime)
        {
            if (!_lightsOn)
                return;
            if (_fuelConsumed < _fuelReserved)
            {
                _fuelTimer += deltaTime;
                while (_fuelTimer >= _secondsPerUnit && _fuelConsumed < _fuelReserved)
                {
                    _fuelTimer -= _secondsPerUnit;
                    _fuelConsumed++;
                }
            }
            if (_fuelConsumed < _fuelReserved || _totalFuelAtStart - _fuelConsumed > 0)
                return;

            _lightsOn = false;
            _blackout = true;
            ApplyBlackout();
            ShowBanner("GENERATOR EMPTY");
            _diagnostics?.LogInfo(LogTag + "Generator ran dry at " + Mathf.RoundToInt(ElapsedSeconds) + "s.");
        }

        /// <summary>The projection draws whatever profile it is given, so it gets a copy with an empty tank.</summary>
        private void ApplyBlackout()
        {
            var profile = PluginServices.Coordinator?.CurrentProfile?.Clone();
            if (profile == null)
                return;
            if (profile.Hideout == null)
                profile.Hideout = new HideoutState();
            profile.Hideout.GeneratorFuelUnits = 0;
            profile.Hideout.GeneratorOn = false;
            RefreshGenerator(profile);
        }

        private void RefreshGenerator(CampaignProfile profile)
        {
            if (profile != null)
                Guard("generator visuals", () => PluginServices.HideoutProjection?.RefreshGeneratorVisuals(profile));
        }

        // ---- checkpoints -----------------------------------------------------------------

        private void Checkpoint()
        {
            _lastCheckpointAt = ElapsedSeconds;
            var coordinator = PluginServices.Coordinator;
            if (coordinator == null)
                return;
            Guard("checkpoint", () =>
            {
                // Null means "not captured", which is what a missing service must report: empty would mean "all gone".
                var forts = PluginServices.Fortifications;
                var fortifications = forts != null && forts.BoundFixtureCount > 0 ? forts.SnapshotCurrentState(coordinator.CurrentProfile) : null;
                var traps = PluginServices.Traps?.SnapshotCurrentState();
                coordinator.RequestCheckpointSiege(fortifications, traps, _fuelConsumed, ElapsedSeconds, EnemiesDefeated,
                    PluginServices.Furniture?.SnapshotBarricades(), WithCrew(PluginServices.Team?.SnapshotFates()), SnapshotTraces());
            });
            // The profile still has its fuel, so a refresh caused by the checkpoint would light the lamps again.
            if (_active && (_blackout || _cutUntil > 0f))
                ApplyBlackout();
        }

        // ---- waves -----------------------------------------------------------------------

        private void BuildWaves(CampaignProfile profile)
        {
            string id = SiegePlanner.Choose(profile, _kind, _crewFactionId, _attackerFactionId, _rng.Next());
            _plan = SiegePlanner.Build(id, _kind, _threatTier, profile.CompletedSieges.Count == 0, _rng);
            foreach (var wave in _plan.Waves)
                wave.StartsAt += Security.HeadStart;
            for (int i = 0; i < _plan.PowerCuts.Count; i++)
                _plan.PowerCuts[i] += Security.HeadStart;
        }

        /// <summary>
        /// The sides a wave comes from, another one each time. Null when it comes from all of them.
        /// </summary>
        private List<OpeningFacing> SidesOf(int wave)
        {
            int sides = _standalone ? _plan.Waves[wave].Sides : 0;
            if (sides == 0 || sides >= _occupiedSides.Count)
                return null;
            var result = new List<OpeningFacing>();
            for (int i = 0; i < sides; i++)
                result.Add(_occupiedSides[(wave + i) % _occupiedSides.Count]);
            return result;
        }

        /// <summary>Without the one who leads them, the others run for it.</summary>
        private void BreakOff()
        {
            _broken = true;
            _pendingSpawns.Clear();
            ShowBanner("LEADER KILLED: ATTACKERS FLEE", BannerBreach);
            _diagnostics?.LogInfo(LogTag + "Leader dead at " + Mathf.RoundToInt(ElapsedSeconds) + "s, " + _hostiles.Count + " run.");
            var player = Player.Instance;
            foreach (var hostile in _hostiles)
            {
                var character = hostile.Character;
                if (character == null || !character.alive || character.dying || player == null || character.faction == Faction.mutant)
                    continue;
                var here = character.transform.position;
                var enemy = player.transform.position;
                character.relentlessPursuit = false;
                character.dontMove = false;
                character.aggressiveness = Aggressiveness.flee;
                character.runAway(enemy);
                // Outwards from the house. Straight away from the player may lead deeper into it.
                var middle = _standalone ? new Vector3(_yard.center.x, here.y, _yard.center.y) : enemy;
                var away = here - middle;
                away.y = 0f;
                var spot = Core.getWalkablePointAround(here + away.normalized * FleeDistance);
                if (spot == Vector3.zero || character.AIpath == null || character.behaviour != Character.Behaviour.escaping)
                    continue;
                character.AIpath.canSearch = true;
                character.AIpath.setTarget(spot);
                character.AIpath.SearchPath();
            }
        }

        /// <summary>The enemy knows who stands behind the player: for each man that helps him, one more comes. The first wave is as ever.</summary>
        private void AnswerHelp(int helpers)
        {
            var rng = new System.Random(helpers + _plan.Waves.Count);
            for (int i = 0; i < helpers && _plan.Waves.Count > 1; i++)
                _plan.Waves.Where(w => !w.Intruders).ElementAt(1 + i % (_plan.Waves.Count(w => !w.Intruders) - 1)).Units.Add(Raiders[rng.Next(Raiders.Length)]);
        }

        /// <summary>Nobody comes whom the faction does not have. Dogs and mutants are not counted.</summary>
        private void KeepToCrew(int most)
        {
            if (_kind != SiegeKind.ScavengerRaid)
                return;
            int[] keep = BasePolicy.TrimWaves(_plan.Waves.Select(w => w.Units.Count(SiegePlanner.IsMan)), most);
            for (int i = _plan.Waves.Count - 1; i >= 0; i--)
            {
                var units = _plan.Waves[i].Units;
                while (units.Count(SiegePlanner.IsMan) > keep[i])
                {
                    int raider = units.FindLastIndex(p => Raiders.Contains(p));
                    units.RemoveAt(raider > 0 ? raider : units.FindLastIndex(SiegePlanner.IsMan));
                }
                if (units.Count == 0)
                    _plan.Waves.RemoveAt(i);
            }
        }

        /// <summary>What is on its way can be heard, from where it will come.</summary>
        private void Announce()
        {
            for (int i = _nextWave; i < _plan.Waves.Count; i++)
            {
                var wave = _plan.Waves[i];
                if (ElapsedSeconds < wave.StartsAt - CueSeconds)
                    break;
                if (wave.Cue.Length == 0 || !_heard.Add(wave))
                    continue;
                var player = Player.Instance;
                var sides = SidesOf(i);
                if (player == null)
                    continue;
                var towards = sides != null ? PointOnSide(sides[0]) - player.transform.position : Vector3.forward;
                towards.y = 0f;
                RaidWorldUtil.PlayFirstValid(player.transform.position + towards.normalized * CueDistance, 1f, SoundsOf(wave.Cue));
            }
        }

        private static string[] SoundsOf(string cue)
        {
            switch (cue)
            {
                case SiegePlanner.CueDogs: return new[] { "dog_howl", "dog_bark" };
                case SiegePlanner.CueSwampers: return new[] { "swamper_aggressive", "swamper_prepare" };
                case SiegePlanner.CueSpiders: return new[] { "spider_splats" };
                default: return new[] { "chomper_crackScream" };
            }
        }

        /// <summary>The lights go out for a moment, as long as one of the men is there to do it. Devices go on: they have batteries.</summary>
        private void CutPower()
        {
            if (_cutUntil > 0f && ElapsedSeconds >= _cutUntil)
            {
                _cutUntil = 0f;
                if (_lightsOn)
                    RefreshGenerator(PluginServices.Coordinator?.CurrentProfile);
            }
            if (_nextCut >= _plan.PowerCuts.Count || ElapsedSeconds < _plan.PowerCuts[_nextCut])
                return;
            _nextCut++;
            var player = Player.Instance;
            if (!_lightsOn || player == null || !_hostiles.Any(h => h.Man != null && !h.Man.Dead))
                return;
            _cutUntil = ElapsedSeconds + SiegePlanner.PowerCutSeconds;
            RaidWorldUtil.PlayFirstValid(player.transform.position, 1f, "sparks_01", "lamp_buzz", "light_buzz");
            ApplyBlackout();
            ShowBanner("POWER CUT: " + Mathf.RoundToInt(SiegePlanner.PowerCutSeconds) + " S", BannerBarricadeDown);
        }

        private void LaunchWaves()
        {
            while (_nextWave < _plan.Waves.Count && ElapsedSeconds >= _plan.Waves[_nextWave].StartsAt)
            {
                var wave = _plan.Waves[_nextWave++];
                var sides = SidesOf(_nextWave - 1);
                int men = 0;
                for (int i = 0; i < wave.Units.Count; i++)
                {
                    var spawn = new PendingSpawn { Prefab = wave.Units[i], IsLeader = wave.HasLeader && i == 0, IsIntruder = wave.Intruders };
                    if (sides != null)
                        spawn.Side = spawn.Prefab == PackDog && wave.Units.Exists(SiegePlanner.IsMan)
                            ? _occupiedSides[(_occupiedSides.IndexOf(sides[0]) + 1) % _occupiedSides.Count] : sides[men++ % sides.Count];
                    _pendingSpawns.Add(spawn);
                }
                _waveSpawning = true;
                Guard("alarm", Security.OnWave);
                string from = sides != null ? ": " + string.Join(" + ", sides.Select(s => s.ToString().ToUpperInvariant()))
                    : _occupiedSides.Count > 1 ? ": ALL SIDES" : string.Empty;
                if (!wave.Silent && !wave.Intruders && (_nextWave > 1 || from.Length > 0))
                    ShowBanner((_nextWave == _plan.Waves.Count ? "FINAL WAVE" + (wave.HasLeader ? " + LEADER" : string.Empty) : "WAVE " + _nextWave) + from);
                _diagnostics?.LogInfo(LogTag + "Wave " + _nextWave + "/" + _plan.Waves.Count + " at "
                    + Mathf.RoundToInt(ElapsedSeconds) + "s with " + wave.Units.Count + " attackers.");
            }
        }

        private void SpawnNext()
        {
            if (_pendingSpawns.Count == 0)
                return;
            if (ElapsedSeconds >= SpawnCutoff)
            {
                _pendingSpawns.Clear();
                return;
            }
            if (ElapsedSeconds < _nextSpawnAt)
                return;

            // The leader comes however many are there already: with him dead, it is over for all of them.
            int index = _pendingSpawns.FindIndex(spawn => spawn.IsLeader && ElapsedSeconds >= spawn.NotBefore);
            if (index < 0 && _hostiles.Count >= MaxActiveHostiles)
                return;
            if (index < 0)
                index = _pendingSpawns.FindIndex(spawn => ElapsedSeconds >= spawn.NotBefore);
            if (index < 0)
                return;
            _nextSpawnAt = ElapsedSeconds + SpawnSpacingSeconds;

            var pending = _pendingSpawns[index];
            if (TrySpawn(pending))
            {
                _pendingSpawns.RemoveAt(index);
            }
            else if (pending.Retries >= MaxSpawnRetries)
            {
                _pendingSpawns.RemoveAt(index);
                _diagnostics?.LogWarning(LogTag + "Gave up on a " + pending.Prefab + " after " + MaxSpawnRetries + " retries.");
            }
            else
            {
                pending.Retries++;
                pending.NotBefore = ElapsedSeconds + SpawnRetrySeconds;
            }
        }

        private bool TrySpawn(PendingSpawn spawn)
        {
            string prefab = spawn.Prefab == SiegePlanner.Hulk ? SiegePlanner.BlackChomper : spawn.Prefab;
            var player = Player.Instance;
            var spawner = CharacterSpawner.Instance;
            Vector3 position;
            if (player == null || spawner == null)
                return false;

            Character character = null;
            try
            {
                if (!TryFindSpawnPosition(player.transform.position, spawn.Side, out position))
                    return false;
                Person person = RaidEncounterIdentity.IsHumanPrefab(prefab)
                    ? PeopleRoster.Pick(_crewLeft, _crewFactionId, prefab, true, _rng) ?? PeopleRoster.Pick(_crewLeft, _crewFactionId, prefab, false, _rng) : null;
                if (person != null)
                    prefab = person.Model;
                float distance = Mathf.Max(1f, RaidWorldUtil.FlatDistance(player.transform.position, position));
                // With a non-zero offset Darkwood spawns at offset * distance in world space, not relative to the player.
                // Never nocturnal: Character.checkStuff deletes nocturnal characters in daylight, and dusk is still day.
                character = spawner.spawnCharacterAround(
                    player.gameObject, position / distance, distance, prefab, false, true, true, false);
                if (character == null)
                    return false;
                Configure(character, prefab, spawn);
                CrewMan man = null;
                if (person != null)
                {
                    _crewLeft.Remove(person);
                    man = new CrewMan { Person = person, Character = character };
                    _crew.Add(man);
                    character.GetComponent<RaidEncounterIdentity>().Person = person;
                }

                _hostiles.Add(new Hostile
                {
                    Man = man,
                    Character = character,
                    IsLeader = spawn.IsLeader,
                    LastPosition = character.transform.position,
                    NextWatchAt = ElapsedSeconds + FirstWatchSeconds,
                    HoldUntil = _plan.GunsHoldSeconds > 0f && spawn.Prefab == Gunman && !spawn.IsLeader ? ElapsedSeconds + _plan.GunsHoldSeconds : 0f,
                    Place = _nextSpawnNumber,
                    IsWrecker = _plan.Wreckers && SiegePlanner.IsMan(spawn.Prefab) && spawn.Prefab != Gunman && !spawn.IsLeader
                });
                _nextSpawnSide++;
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning(LogTag + "Spawning '" + prefab + "' failed: " + ex.Message);
                // Half-configured attackers would be untracked, lootable and never counted.
                if (character != null)
                    DestroySilently(character);
                return false;
            }
        }

        private void Configure(Character character, string prefab, PendingSpawn spawn)
        {
            bool isLeader = spawn.IsLeader;
            // One side per siege, so the attackers do not fight each other or the merchant.
            bool isHuman = RaidEncounterIdentity.IsHumanPrefab(prefab);
            // Whatever comes with men belongs to them, but for the mutants that only happen to come by.
            bool isCrew = _kind == SiegeKind.ScavengerRaid && !spawn.IsIntruder;
            if (isCrew)
                FactionCombatAdapter.ConfigureFactionMember(character, isHuman, _crewFactionId, true);
            else
                FactionCombatAdapter.ConfigureMutant(character);
            if (prefab == Gunman)
                ArmedScavConfigurator.TryArm(character, _diagnostics, null, isLeader ? ArmsPolicy.Officer : 0, UnityEngine.Random.Range(0, int.MaxValue), isCrew ? _crewFactionId : string.Empty);
            else if (prefab == Breacher)
                ArmedScavConfigurator.ApplyStatMultipliers(character, BreacherStrength, BreacherStrength);
            if (spawn.Prefab == SiegePlanner.Hulk)
            {
                ArmedScavConfigurator.ApplyStatMultipliers(character, HulkHealth, HulkDamage);
                character.transform.localScale *= HulkSize;
            }
            float toughness = isHuman ? _plan.Toughness * (isLeader ? LeaderToughness : 1f) : 1f;
            if (toughness > 1f)
                ArmedScavConfigurator.ApplyStatMultipliers(character, toughness, 1f);

            // The game's animals turn round as soon as they are after a player who is at home.
            character.afraidOfHideout = false;
            character.wantToDespawn = false;
            if (!isHuman)
            {
                character.cowardiness = Cowardiness.never;
                // To a dog closed doors are walls: it finds no way and stands where it came.
                if (!character.canAttackDoor)
                {
                    character.canAttackDoor = true;
                    character.seekerType = character.canJump ? Character.SeekerType.attackBarricades : Character.SeekerType.attackBarricadesNoJump;
                    character.initSeekerType();
                }
                // Without this it bites a door for hours, with no effect.
                foreach (var bite in character.sensorTypes)
                {
                    if (!bite.isRanged && bite.barricadeDamage == 0)
                        bite.barricadeDamage = DogDoorDamage;
                }
                if (character.aggressiveness != Aggressiveness.attackOnSight)
                    character.aggressiveness = Aggressiveness.attackOnSight;
                character.aggressive = true;
            }

            // A territorial character walks home once it is 1300 from its spawn point.
            character.territorial = false;
            // DenyAll strips every native drop; the reward comes from the ledger's manifest.
            RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                character, _sessionId, "siege", "siege/" + _nextSpawnNumber++, EncounterOrigin.NightPursuit,
                EncounterLootPolicy.DenyAll, RaidEncounterIdentity.CategoryForPrefab(prefab), string.Empty,
                isCrew ? _crewFactionId : string.Empty);
            identity.KillCreditEligible = false;
            identity.IsRenegade = isCrew;
            identity.IsLeader = isLeader;
            character.attackPlayer();
        }

        internal IReadOnlyList<Character> GetActiveHostileCharacters()
        {
            _activeHostileCharacters.Clear();
            for (int i = 0; i < _hostiles.Count; i++)
            {
                Character ch = _hostiles[i].Character;
                if (ch != null && ch.alive && !ch.dying)
                    _activeHostileCharacters.Add(ch);
            }
            return _activeHostileCharacters;
        }

        private void ChooseGround(Player player)
        {
            var position = player.transform.position;
            var view = PluginServices.StructureView;
            var yard = view != null && view.IsActive ? view.Bounds(HideoutStructureView.WalkMargin) : new Rect();
            _standalone = Contains(yard, position);
            _lastInsidePosition = position;
            if (_standalone)
            {
                _yard = yard;
                return;
            }
            _yard = Rect.MinMaxRect(
                position.x - FallbackYardHalfExtent, position.z - FallbackYardHalfExtent,
                position.x + FallbackYardHalfExtent, position.z + FallbackYardHalfExtent);
        }

        /// <summary>The ways into the house, the sides they are on in random order, and their objects in the scene.</summary>
        private void PopulateTrackedOpenings(CampaignProfile profile)
        {
            var audit = HideoutOpeningPolicy.Analyze(PluginServices.Catalog?.Furniture, profile);
            _trackedOpenings.AddRange(audit.Openings.Where(o => o.IsEffectiveExterior && o.Placement == OpeningPlacement.MainPerimeter));
            if (_trackedOpenings.Count == 0)
                _trackedOpenings.AddRange(audit.Openings.Where(o => o.IsEffectiveExterior));

            _occupiedSides.AddRange(_trackedOpenings.Select(o => o.Facing).Where(f => f != OpeningFacing.None).Distinct());
            // Sides that are open only through gaps in the wall.
            foreach (var stats in audit.MainSides.Values)
            {
                if (stats.EffectiveOpenings > 0 && stats.Facing != OpeningFacing.None && !_occupiedSides.Contains(stats.Facing))
                    _occupiedSides.Add(stats.Facing);
            }
            for (int i = _occupiedSides.Count - 1; i > 0; i--)
            {
                int other = _rng.Next(i + 1);
                var side = _occupiedSides[i];
                _occupiedSides[i] = _occupiedSides[other];
                _occupiedSides[other] = side;
            }
            _nextSpawnSide = 0;

            var ids = new HashSet<string>(_trackedOpenings.Select(o => o.FixtureId));
            // Includes objects that the world grid has switched off, but not prefabs.
            foreach (var door in Resources.FindObjectsOfTypeAll<Door>())
            {
                if (door != null && door.gameObject.scene.IsValid() && ids.Contains(HideoutFortificationService.BuildId(door)))
                    _openingTransforms.Add(door.transform);
            }
            foreach (var window in Resources.FindObjectsOfTypeAll<Window>())
            {
                if (window != null && window.gameObject.scene.IsValid() && ids.Contains(HideoutFortificationService.BuildId(window)))
                    _openingTransforms.Add(window.transform);
            }
        }

        /// <summary>Null for a side with nothing but gaps.</summary>
        private TrackedOpening RandomOpeningOn(OpeningFacing side)
        {
            int count = 0;
            for (int i = 0; i < _trackedOpenings.Count; i++)
            {
                if (_trackedOpenings[i].Facing == side)
                    count++;
            }
            int pick = _rng.Next(count);
            for (int i = 0; i < _trackedOpenings.Count; i++)
            {
                if (_trackedOpenings[i].Facing == side && pick-- == 0)
                    return _trackedOpenings[i];
            }
            return null;
        }

        private Vector3 PointOutside(TrackedOpening opening)
        {
            float outward = RaidWorldUtil.Range(_rng, SpawnMinMargin, SpawnMaxMargin);
            float lateral = RaidWorldUtil.Range(_rng, -SpawnLateralJitter, SpawnLateralJitter);
            return new Vector3(
                opening.WorldX + opening.OutX * outward - opening.OutZ * lateral, 0f,
                opening.WorldZ + opening.OutZ * outward + opening.OutX * lateral);
        }

        private Vector3 PointOnSide(OpeningFacing side)
        {
            var opening = RandomOpeningOn(side);
            if (opening != null)
                return PointOutside(opening);
            var area = PluginServices.StructureView.Bounds(RaidWorldUtil.Range(_rng, SpawnMinMargin, SpawnMaxMargin));
            switch (side)
            {
                case OpeningFacing.North:
                    return new Vector3(RaidWorldUtil.Range(_rng, area.xMin, area.xMax), 0f, area.yMax);
                case OpeningFacing.South:
                    return new Vector3(RaidWorldUtil.Range(_rng, area.xMin, area.xMax), 0f, area.yMin);
                case OpeningFacing.East:
                    return new Vector3(area.xMax, 0f, RaidWorldUtil.Range(_rng, area.yMin, area.yMax));
                case OpeningFacing.West:
                    return new Vector3(area.xMin, 0f, RaidWorldUtil.Range(_rng, area.yMin, area.yMax));
                default:
                    return PointAround(area);
            }
        }

        private bool TryFindSpawnPosition(Vector3 playerPosition, OpeningFacing wanted, out Vector3 position)
        {
            bool bySide = _standalone && _occupiedSides.Count > 0;
            bool fixedSide = bySide && wanted != OpeningFacing.None;
            var side = fixedSide ? wanted : bySide ? _occupiedSides[_nextSpawnSide % _occupiedSides.Count] : OpeningFacing.None;
            for (int attempt = 0; attempt < PositionAttempts; attempt++)
            {
                bool picky = attempt < PositionAttempts / 2;
                // Both halves try the side: with every door closed, nothing passes the picky one.
                if (bySide && (attempt < PositionAttempts / (fixedSide ? 2 : 3) || !picky && attempt < PositionAttempts * 3 / 4))
                {
                    position = PointOnSide(side);
                }
                else if (bySide && picky && _trackedOpenings.Count > 0)
                {
                    position = PointOutside(_trackedOpenings[_rng.Next(_trackedOpenings.Count)]);
                }
                else if (_standalone)
                {
                    position = PointAround(PluginServices.StructureView.Bounds(RaidWorldUtil.Range(_rng, SpawnMinMargin, SpawnMaxMargin)));
                }
                else
                {
                    float radians = RaidWorldUtil.Range(_rng, 0f, Mathf.PI * 2f);
                    float distance = RaidWorldUtil.Range(_rng, SpawnMinDistance, SpawnMaxDistance);
                    position = playerPosition + new Vector3(Mathf.Sin(radians), 0f, Mathf.Cos(radians)) * distance;
                }
                position.y = Core.getYpos(PosType.character, false);

                // The first half of the attempts looks for ideal ground, the second half takes what is acceptable:
                // closed doors can make a barricaded player unreachable for the path grid.
                float minimum = picky ? PreferredPlayerDistance : MinimumPlayerDistance;
                if (RaidWorldUtil.FlatDistance(position, playerPosition) < minimum
                    || !Core.isPointWalkable(position)
                    || IsIndoors(position)
                    || !Core.canSpawnHere(position)
                    || (picky && !Core.canWalkFromTo(position, playerPosition)))
                    continue;
                return true;
            }
            position = Vector3.zero;
            return false;
        }

        /// <summary>Anywhere on the edge of the area, long sides more often.</summary>
        private Vector3 PointAround(Rect area)
        {
            float at = RaidWorldUtil.Range(_rng, 0f, 2f * (area.width + area.height));
            bool far = at > area.width + area.height;
            if (far)
                at -= area.width + area.height;
            return at < area.width
                ? new Vector3(area.xMin + at, 0f, far ? area.yMax : area.yMin)
                : new Vector3(far ? area.xMax : area.xMin, 0f, area.yMin + at - area.width);
        }

        // ---- attackers -------------------------------------------------------------------

        private int FindHostile(object characterComponent)
        {
            if (characterComponent == null)
                return -1;
            for (int i = 0; i < _hostiles.Count; i++)
            {
                if (ReferenceEquals(_hostiles[i].Character, characterComponent))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// Real deaths leave the list in <see cref="NotifyHostileDefeated"/>. Whatever else is gone was despawned
        /// by the game (temporary characters more than 3500 from the player) and counts as lost, not defeated.
        /// </summary>
        private void PruneHostiles()
        {
            for (int i = _hostiles.Count - 1; i >= 0; i--)
            {
                var character = _hostiles[i].Character;
                if (character != null && character.alive)
                    continue;
                _hostiles.RemoveAt(i);
                _lostHostiles++;
            }
        }

        /// <summary>What stands behind a window would hold him in it for good, so he climbs over that too. Barricades still stop him.</summary>
        private void PassFurniture(Hostile hostile)
        {
            var character = hostile.Character;
            if (hostile.Passed.Count > 0)
            {
                if (character.jumping)
                    hostile.PassUntil = Mathf.Max(hostile.PassUntil, ElapsedSeconds + PassSeconds * 0.5f);
                if (ElapsedSeconds < hostile.PassUntil)
                    return;
                SetPassing(hostile, false);
            }

            if (!character.jumping && hostile.Roused <= RousesBeforeBarricade)
                return;
            foreach (var body in Physics.OverlapSphere(character.transform.position, PassReach, 1 << LayerMask.NameToLayer("Furniture"), QueryTriggerInteraction.Ignore))
            {
                var item = body.GetComponentInParent<Item>();
                if (item != null && body.GetComponentInParent<Window>() == null && body.GetComponentInParent<Door>() == null && PluginServices.Furniture?.Barricades.Owns(item) != true)
                    hostile.Passed.Add(body);
            }

            if (hostile.Passed.Count == 0)
                return;
            hostile.PassUntil = ElapsedSeconds + PassSeconds;
            SetPassing(hostile, true);
        }

        private static void SetPassing(Hostile hostile, bool passes)
        {
            var own = hostile.Character.GetComponentsInChildren<Collider>();
            foreach (var other in hostile.Passed)
            {
                foreach (var body in own)
                {
                    if (other != null && other.enabled && body.enabled)
                        Physics.IgnoreCollision(body, other, passes);
                }
            }

            if (!passes)
                hostile.Passed.Clear();
        }

        private void WatchHostiles()
        {
            foreach (var hostile in _hostiles)
            {
                if (hostile.Character != null && hostile.Character.alive)
                    PassFurniture(hostile);
            }

            for (int i = _hostiles.Count - 1; i >= 0; i--)
            {
                var hostile = _hostiles[i];
                if (ElapsedSeconds < hostile.NextWatchAt)
                    continue;
                hostile.NextWatchAt = ElapsedSeconds + WatchIntervalSeconds;
                var character = hostile.Character;
                if (character == null || !character.alive)
                    continue;

                var position = character.transform.position;
                bool stalled = RaidWorldUtil.FlatDistance(position, hostile.LastPosition) < StallDistance;
                hostile.LastPosition = position;
                if (!hostile.HasBeenInside && IsIndoors(position))
                {
                    hostile.HasBeenInside = true;
                    Leave(HideoutMessPolicy.Mud, position);
                }
                if (hostile.IsWrecker && TryWreck(hostile) || TryHold(hostile))
                    continue;
                // After a failed path the game may send an attacker back to its waypoints: moving, but not attacking.
                bool distracted = character.target == null || character.behaviour != Character.Behaviour.chasingTarget;
                if (!stalled && !distracted || IsBusy(character))
                {
                    hostile.Roused = 0;
                    continue;
                }
                hostile.Roused++;
                WatchStalled(hostile, stalled);
            }
        }

        /// <summary>Once, right after he has come: the nearest barricade of the house, whatever the player does.</summary>
        private bool TryWreck(Hostile hostile)
        {
            hostile.IsWrecker = false;
            var character = hostile.Character;
            var barricade = PluginServices.Furniture?.Barricades.FindNearest(character.transform.position, WreckReach);
            var goal = barricade != null ? barricade.transform : null;
            if (goal == null)
            {
                foreach (var opening in _openingTransforms)
                {
                    if (opening != null && opening.gameObject.activeInHierarchy && IsBreakable(opening) && (goal == null
                        || RaidWorldUtil.FlatDistance(opening.position, character.transform.position) < RaidWorldUtil.FlatDistance(goal.position, character.transform.position)))
                        goal = opening;
                }
            }
            if (goal == null)
                return false;
            character.attack(goal.gameObject);
            return true;
        }

        /// <summary>He comes up to the house, stays there and shoots at whoever he sees. After that he comes in like the others.</summary>
        private bool TryHold(Hostile hostile)
        {
            if (hostile.HoldUntil <= 0f || hostile.HasBeenInside)
                return false;
            var character = hostile.Character;
            if (ElapsedSeconds >= hostile.HoldUntil)
            {
                hostile.HoldUntil = 0f;
                Rouse(character);
                return true;
            }
            var player = Player.Instance;
            var position = character.transform.position;
            // Whoever has the player in front of him fights.
            if (player == null || !IsIndoors(player.transform.position) || character.attacking)
                return false;
            // The ways in closest to the player, not all of them at the same one.
            var near = _trackedOpenings.OrderBy(o => RaidWorldUtil.FlatDistance(new Vector3(o.WorldX, 0f, o.WorldZ), player.transform.position)).Take(3).ToList();
            for (int i = 0; i < near.Count; i++)
            {
                var opening = near[(hostile.Place + i) % near.Count];
                var spot = new Vector3(opening.WorldX + opening.OutX * GunsHoldDistance, position.y, opening.WorldZ + opening.OutZ * GunsHoldDistance);
                if (!Core.isPointWalkable(spot))
                    continue;
                if (RaidWorldUtil.FlatDistance(spot, position) > WaitDistance)
                {
                    character.dontMove = false;
                    character.goToPos(spot, Character.Behaviour.running);
                }
                else
                {
                    character.dontMove = true;
                }
                return true;
            }
            return false;
        }

        /// <summary>Not through Guard, which would allocate a closure for every attacker.</summary>
        private void WatchStalled(Hostile hostile, bool stalled)
        {
            try
            {
                if (!TryBreakDoor(hostile, stalled) && !TryBreakBarricade(hostile, stalled) && !TryWaitAtOpening(hostile, stalled) && !TryGuideToOpening(hostile))
                    Rouse(hostile.Character);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + "stall watchdog failed: " + ex.Message);
            }
        }

        /// <summary>A gunman stops as soon as the player is in range, even with a closed door between them.</summary>
        private static bool TryBreakDoor(Hostile hostile, bool stalled)
        {
            var character = hostile.Character;
            var player = Player.Instance;
            if (!stalled || !hostile.HasBeenInside || !character.canAttackDoor || player == null)
                return false;
            var from = character.transform.position;
            var way = player.transform.position - from;
            way.y = 0f;
            Transform nearest = null;
            float nearestDistance = float.MaxValue;
            foreach (var hit in Physics.RaycastAll(from, way.normalized, way.magnitude, ~0, QueryTriggerInteraction.Ignore))
            {
                var door = hit.collider.GetComponentInParent<Door>();
                if (door == null || hit.distance >= nearestDistance || !IsBreakable(door.transform))
                    continue;
                nearest = door.transform;
                nearestDistance = hit.distance;
            }
            if (nearest == null)
                return false;
            character.dontMove = false;
            if (character.AIpath != null)
                character.AIpath.canSearch = true;
            character.attack(nearest.gameObject);
            return true;
        }

        /// <summary>
        /// For an attacker who gets no further: the barricade in its way, and after a few tries also one further off,
        /// as it may have no path to the player at all.
        /// </summary>
        private static bool TryBreakBarricade(Hostile hostile, bool stalled)
        {
            var character = hostile.Character;
            if (!character.canAttackDoor)
                return false;
            var stuck = hostile.Roused > RousesBeforeBarricade;
            if (!stalled && !stuck)
                return false;
            var barricade = PluginServices.Furniture?.Barricades.FindNearest(character.transform.position, stuck ? FarBarricadeReach : BarricadeReach);
            if (barricade == null)
                return false;
            // Every other time the player again, in case the barricade cannot be reached either.
            if (stuck && hostile.Roused % 2 == 0)
                return false;
            character.dontMove = false;
            if (character.AIpath != null)
                character.AIpath.canSearch = true;
            character.attack(barricade.gameObject);
            return true;
        }

        /// <summary>Dogs can do nothing about a closed door. Until there is a way in, they come up to the nearest one.</summary>
        private bool TryWaitAtOpening(Hostile hostile, bool stalled)
        {
            var character = hostile.Character;
            if (character.canAttackDoor || hostile.HasBeenInside)
                return false;
            // Core.canWalkFromTo knows nothing of doors, but whoever has no path stands still.
            bool onTheWay = character.behaviour == Character.Behaviour.running;
            if (!stalled || onTheWay)
                return onTheWay && !stalled;
            var position = character.transform.position;
            var best = Vector3.zero;
            float nearest = float.MaxValue;
            foreach (var opening in _trackedOpenings)
            {
                var spot = new Vector3(opening.WorldX + opening.OutX * WaitDistance, position.y, opening.WorldZ + opening.OutZ * WaitDistance);
                float distance = RaidWorldUtil.FlatDistance(spot, position);
                if (distance >= nearest || !Core.isPointWalkable(spot))
                    continue;
                best = spot;
                nearest = distance;
            }
            if (nearest == float.MaxValue || nearest <= WaitDistance)
                return false;
            character.dontMove = false;
            if (character.AIpath != null)
                character.AIpath.canSearch = true;
            if (nearest > WaitDistance)
                character.goToPos(best, Character.Behaviour.running);
            return true;
        }

        /// <summary>Every other try, an attacker stuck outside breaks through the nearest way in that it is not already at.</summary>
        private bool TryGuideToOpening(Hostile hostile)
        {
            if (hostile.HasBeenInside || hostile.Roused < RousesBeforeBarricade || hostile.Roused % 2 != 1 || _openingTransforms.Count == 0)
                return false;
            var character = hostile.Character;
            if (!character.canAttackDoor)
                return false;

            var position = character.transform.position;
            Transform nearest = null;
            float nearestDistance = float.MaxValue;
            for (int i = 0; i < _openingTransforms.Count; i++)
            {
                var opening = _openingTransforms[i];
                if (opening == null || !opening.gameObject.activeInHierarchy)
                    continue;
                // Attackers do no damage to closed metal doors, so one must not hide the other ways in.
                var door = opening.GetComponent<Door>();
                if (door != null && door.type == Door.Type.metal && !door.opened && !door.destroyed)
                    continue;
                float distance = RaidWorldUtil.FlatDistance(opening.position, position);
                if (distance <= FixtureReach || distance >= nearestDistance)
                    continue;
                nearest = opening;
                nearestDistance = distance;
            }
            // The game drops an open window or a destroyed door as a target at once, and the way to the player is free there.
            if (nearest == null || !IsBreakable(nearest))
                return false;

            character.dontMove = false;
            if (character.AIpath != null)
                character.AIpath.canSearch = true;
            // Not AIpath.setTarget alone: a chasing character resets that to its own target on every frame.
            character.attack(nearest.gameObject);
            return true;
        }

        private static bool IsBreakable(Transform opening)
        {
            var window = opening.GetComponent<Window>();
            if (window != null)
                return window.barricaded;
            var door = opening.GetComponent<Door>();
            // Attackers do no damage to metal doors.
            return door != null && !door.destroyed && door.type != Door.Type.metal && (door.barricaded || !door.opened);
        }

        /// <summary>Whoever was busy with it goes on to the player at once.</summary>
        internal void OnBarricadeDown(Transform barricade)
        {
            foreach (var hostile in _hostiles)
            {
                var character = hostile.Character;
                if (character == null || !character.alive || character.target != barricade)
                    continue;
                hostile.Roused = 0;
                Guard("barricade down", () => Rouse(character));
            }
        }

        private static bool IsIndoors(Vector3 at)
        {
            var view = PluginServices.StructureView;
            return view != null && view.IsActive && view.Grid.HasFloor(HideoutPlanGrid.ToCell(at.x), HideoutPlanGrid.ToCell(at.z));
        }

        private static bool IsBusy(Character character)
        {
            if (character.attacking || character.recoveringFromAttack || character.inBearTrap || character.jumping)
                return true;
            var target = character.target;
            if (PluginServices.Furniture != null && PluginServices.Furniture.Barricades.WasHitWithin(target, BarricadeFightSeconds))
                return true;
            // Breaking through a door or window: between two blows it stands still.
            return target != null
                && (target.GetComponent<Door>() != null || target.GetComponent<Window>() != null)
                && RaidWorldUtil.FlatDistance(target.position, character.transform.position) <= FixtureReach;
        }

        private static void Rouse(Character character)
        {
            // Character.onPathFailed sets dontMove when its waypoints run out, and nothing else clears it.
            character.dontMove = false;
            if (character.AIpath != null)
                character.AIpath.canSearch = true;
            character.attackPlayer();
        }

        private void DestroyHostiles()
        {
            foreach (var hostile in _hostiles)
            {
                if (hostile.Character != null)
                    DestroySilently(hostile.Character);
            }
            if (_hostiles.Count > 0 || _duskOwned)
                Guard("projectiles", ArmedScavConfigurator.Cleanup);
            _hostiles.Clear();
        }

        /// <summary>Character.removeMe() would kill first, which leaves a body and death effects behind.</summary>
        private void DestroySilently(Character character)
        {
            Guard("attacker removal", () =>
            {
                character.removeFromPlayerAttackers();
                character.removeCheckingOutFromLocation();
                CharacterSpawner.Instance?.spawnedCharacters?.Remove(character.gameObject);
            });
            character.gameObject.SetActive(false);
            UObject.Destroy(character.gameObject);
        }

        // ---- player ----------------------------------------------------------------------

        /// <summary>Holds the player at the yard edge, without the deploy briefing the peaceful hideout opens there.</summary>
        private void ContainPlayer()
        {
            var player = Player.Instance;
            var position = player.transform.position;
            if (Contains(_yard, position))
            {
                _lastInsidePosition = position;
                return;
            }

            var edge = new Vector3(
                Mathf.Clamp(position.x, _yard.xMin, _yard.xMax), position.y, Mathf.Clamp(position.z, _yard.yMin, _yard.yMax));
            if (RaidWorldUtil.FlatDistance(position, edge) <= NudgeLimit)
            {
                // teleportTo also snaps the camera, which would jitter on every step against the edge.
                player.transform.position = edge;
                return;
            }
            var spot = new Vector3(_lastInsidePosition.x, position.y, _lastInsidePosition.z);
            player.teleportTo(spot, player.transform.rotation);
            WorldGrid.Instance?.refreshPosition(spot, true, true);
        }

        /// <summary>The rectangles lie on the ground: their y axis is the world's z axis.</summary>
        private static bool Contains(Rect area, Vector3 point)
        {
            return point.x >= area.xMin && point.x <= area.xMax && point.z >= area.yMin && point.z <= area.yMax;
        }

        // ---- presentation ----------------------------------------------------------------

        private void PollAlerts(float deltaTime)
        {
            _alertPollTimer += deltaTime;
            if (_alertPollTimer < AlertPollSeconds)
                return;
            _alertPollTimer = 0f;
            Guard("siege alerts", () =>
            {
                var alert = string.Empty;
                var severity = 0;
                PluginServices.Fortifications?.PollSiegeAlerts(out alert, out severity);
                // Both are always read, so that neither reports old news later.
                if (PluginServices.Furniture != null && PluginServices.Furniture.Barricades.PollAlerts(out var barricadeAlert, out var barricadeSeverity)
                    && barricadeSeverity > severity)
                {
                    alert = barricadeAlert;
                    severity = barricadeSeverity;
                }
                if (severity <= 0)
                    return;
                bool isBreach = severity >= BannerBreach;
                ShowBanner(alert, isBreach ? BannerBreach : severity >= BannerBarricadeDown ? BannerBarricadeDown : BannerUnderAttack);
                var player = Player.Instance;
                if (isBreach && player != null)
                    RaidWorldUtil.PlayFirstValid(player.transform.position, 1f, "megaphone_start_1", "hammer_barricade");
            });
        }

        private void ShowBanner(string text)
        {
            ShowBanner(text, BannerWave);
        }

        /// <summary>A banner on screen only gives way to one that is at least as important.</summary>
        private void ShowBanner(string text, int priority)
        {
            if (_bannerRemaining > 0f && priority < _bannerPriority)
                return;
            _bannerText = text;
            _bannerRemaining = BannerSeconds;
            _bannerPriority = priority;
        }

        private void UpdateHud()
        {
            var hud = HudSnapshot;
            hud.Active = _active;
            hud.Kind = _kind;
            hud.AttackerFactionId = _attackerFactionId;
            hud.ThreatTier = _threatTier;
            hud.RemainingSeconds = Mathf.Max(0f, TotalDurationSeconds - ElapsedSeconds);
            hud.TotalDurationSeconds = TotalDurationSeconds;
            hud.ActiveHostiles = _hostiles.Count;
            hud.EnemiesDefeated = EnemiesDefeated;
            hud.WaveIndex = _nextWave;
            hud.TotalWaves = _plan.Waves.Count;
            hud.GeneratorOn = _lightsOn && _cutUntil <= 0f;
            hud.RemainingFuelUnits = Math.Max(0, _totalFuelAtStart - _fuelConsumed);
            hud.WarningBannerText = _bannerRemaining > 0f ? _bannerText : string.Empty;
            hud.WarningBannerRemainingSeconds = _bannerRemaining;
        }

        private void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError(LogTag + what + " failed: " + ex.Message);
            }
        }
    }
}
