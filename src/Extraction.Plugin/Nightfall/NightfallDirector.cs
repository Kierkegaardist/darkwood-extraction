using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Raid;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Nightfall
{
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using Core = global::Core;
    using Player = global::Player;

    /// <summary>Sends pursuers after nightfall: the configured waves first, then a recurring one.</summary>
    public sealed class NightfallDirector : IThreatDirector
    {
        private const float SpawnSpacingSeconds = 0.5f;
        private const float RetryDelaySeconds = 3f;
        private const int PositionAttempts = 24;
        /// <summary>From further away they do not find the way.</summary>
        private const float MaxSpawnDistance = 2300f;
        private const float SpawnInset = -120f;
        private const float OffspringSweepSeconds = 0.25f;

        /// <summary>Half-angle of the cone in front of the player where nothing may appear.</summary>
        private const float SightHalfAngle = 75f;

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<Character> _pursuers = new List<Character>();
        private readonly List<NightfallWaveConfig> _waves = new List<NightfallWaveConfig>();
        private readonly Queue<NightfallWaveConfig> _pending = new Queue<NightfallWaveConfig>();

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private System.Random _rng;
        private long _sessionId;
        private int _nextWave;
        private int _nextSpawnNumber;
        private float _offspringTimer;
        private float _nextRecurringAt;
        private float _spawnCooldown;
        private Player _wardedPlayer;
        private bool _previousIgnoreNightSickness;

        public NightfallDirector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public int ActivePursuerCount
        {
            get
            {
                PruneDead();
                return _pursuers.Count;
            }
        }

        public void InitializeForSession(long sessionGenerationId, RaidDefinition raid, ISectorContainment sector)
        {
            Cleanup();
            if (raid == null)
                return;

            _sessionId = sessionGenerationId;
            _raid = raid;
            _sector = sector;
            _rng = new System.Random(unchecked((int)sessionGenerationId * 397) ^ 0x4E494748);

            if (raid.NightfallWaves != null)
            {
                foreach (NightfallWaveConfig wave in raid.NightfallWaves)
                {
                    if (wave != null && wave.SpawnCount > 0 && wave.EnemyPrefabs != null && wave.EnemyPrefabs.Count > 0)
                        _waves.Add(wave);
                }
            }

            _waves.Sort((a, b) => a.TriggerSecondsAfterNight.CompareTo(b.TriggerSecondsAfterNight));
            _nextRecurringAt = _waves.Count > 0
                ? _waves[_waves.Count - 1].TriggerSecondsAfterNight + raid.RecurringPursuitIntervalSeconds
                : float.PositiveInfinity;
            WardAgainstNightWorms();
        }

        public void Tick(long sessionGenerationId, LightPhase lightPhase, float elapsedNightSeconds, float deltaTime)
        {
            // A paused frame must not start waves or work through queued spawns.
            if (deltaTime <= 0f || Core.Paused || Time.timeScale <= 0f)
                return;
            if (_raid == null || sessionGenerationId != _sessionId)
                return;

            WardAgainstNightWorms();
            if (lightPhase != LightPhase.Night || !RaidWorldUtil.IsPlayerAlive())
                return;

            _offspringTimer += deltaTime;
            if (_offspringTimer >= OffspringSweepSeconds)
            {
                _offspringTimer = 0f;
                DenyOffspringLoot();
            }

            while (_nextWave < _waves.Count && elapsedNightSeconds >= _waves[_nextWave].TriggerSecondsAfterNight)
            {
                _diagnostics?.LogInfo("Nightfall: wave " + (_nextWave + 1) + " at +" + (int)elapsedNightSeconds + "s.");
                Enqueue(_waves[_nextWave]);
                _nextWave++;
            }

            if (_nextWave >= _waves.Count && _raid.RecurringPursuitIntervalSeconds > 0f && elapsedNightSeconds >= _nextRecurringAt)
            {
                _nextRecurringAt = elapsedNightSeconds + _raid.RecurringPursuitIntervalSeconds;
                Enqueue(_waves[_waves.Count - 1]);
            }

            _spawnCooldown -= deltaTime;
            if (_pending.Count == 0 || _spawnCooldown > 0f || ActivePursuerCount >= _raid.MaxActivePursuers)
                return;

            if (TrySpawn(_pending.Peek()))
            {
                _pending.Dequeue();
                _spawnCooldown = SpawnSpacingSeconds;
            }
            else
            {
                _spawnCooldown = RetryDelaySeconds;
            }
        }

        public void Cleanup()
        {
            if (_wardedPlayer != null)
                _wardedPlayer.ignoreNightSickness = _previousIgnoreNightSickness;
            _wardedPlayer = null;

            _pursuers.Clear();
            _waves.Clear();
            _pending.Clear();
            _raid = null;
            _sector = null;
            _rng = null;
            _sessionId = 0;
            _nextWave = 0;
            _nextSpawnNumber = 0;
            _offspringTimer = 0f;
            _nextRecurringAt = float.PositiveInfinity;
            _spawnCooldown = 0f;
        }

        /// <summary>
        /// CharacterSpawner.waitToSpawnWorm sends an attacking NightWorm every 5 seconds to anyone outdoors at night,
        /// which would bury the configured waves. Player.ignoreNightSickness is Darkwood's own switch for it.
        /// </summary>
        private void WardAgainstNightWorms()
        {
            Player player = Player.Instance;
            if (player == null || ReferenceEquals(player, _wardedPlayer))
                return;
            _previousIgnoreNightSickness = player.ignoreNightSickness;
            player.ignoreNightSickness = true;
            _wardedPlayer = player;
        }

        /// <summary>
        /// Banshees release broods that Darkwood spawns itself. They get no loot and no kill credit, or one
        /// banshee per wave would be a farm. The Character.Awake patch already tags them on creation; this sweep
        /// catches whatever slips past it.
        /// </summary>
        private void DenyOffspringLoot()
        {
            CharacterSpawner spawner = CharacterSpawner.Instance;
            if (spawner == null)
                return;
            foreach (GameObject candidate in spawner.nocturnalCharacters)
            {
                Character character = candidate != null ? candidate.GetComponent<Character>() : null;
                if (character != null && character.GetComponent<RaidEncounterIdentity>() == null)
                    MarkPursuer(character, "night/offspring").KillCreditEligible = false;
            }
        }

        private RaidEncounterIdentity MarkPursuer(Character character, string encounterId)
        {
            // Attach strips all native loot for DenyAll: waves are endless, so any drop could be farmed.
            return RaidEncounterIdentity.Attach(
                character, _sessionId, encounterId, encounterId + "/" + _nextSpawnNumber++, EncounterOrigin.NightPursuit,
                EncounterLootPolicy.DenyAll, RaidEncounterIdentity.CategoryForPrefab(character.name), string.Empty);
        }

        private void Enqueue(NightfallWaveConfig wave)
        {
            // The backlog is capped so a long stand at the pursuer limit does not build an endless queue.
            for (int i = 0; i < wave.SpawnCount && _pending.Count < _raid.MaxActivePursuers; i++)
                _pending.Enqueue(wave);
        }

        private void PruneDead()
        {
            _pursuers.RemoveAll(pursuer => pursuer == null || !pursuer.alive);
        }

        private bool TrySpawn(NightfallWaveConfig wave)
        {
            Player player = Player.Instance;
            CharacterSpawner spawner = CharacterSpawner.Instance;
            Vector3 position;
            if (player == null || spawner == null || !TryFindSpawnPosition(player, wave, out position))
                return false;

            string prefabName = wave.EnemyPrefabs[_rng.Next(wave.EnemyPrefabs.Count)];
            try
            {
                float distance = Mathf.Max(1f, RaidWorldUtil.FlatDistance(player.transform.position, position));
                // With a non-zero offset Darkwood spawns at offset * distance in world space, not relative to the player.
                Character pursuer = spawner.spawnCharacterAround(
                    player.gameObject, position / distance, distance, prefabName, true, true, wave.RelentlessPursuit, false);
                if (pursuer == null)
                    return false;
                _pursuers.Add(pursuer);
                MarkPursuer(pursuer, "night/pursuit");
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Nightfall: spawning '" + prefabName + "' failed: " + ex.Message);
                return false;
            }
        }

        private bool TryFindSpawnPosition(Player player, NightfallWaveConfig wave, out Vector3 position)
        {
            Vector3 origin = player.transform.position;
            // Characters lie flat (90 degrees around X), so their local up axis is the way they face.
            Vector3 forward = player.transform.up;
            forward.y = 0f;
            float facing = RaidWorldUtil.Bearing(Vector3.zero, forward);
            float maxDistance = Mathf.Max(wave.MinSpawnDistance, wave.MaxSpawnDistance);
            // Nothing comes out of the ground between the houses of a base.
            SectorRect? walls = FactionCompound.Current?.Area;

            for (int attempt = 0; attempt < PositionAttempts; attempt++)
            {
                float bearing = facing + RaidWorldUtil.Range(_rng, SightHalfAngle, 360f - SightHalfAngle);
                float distance = RaidWorldUtil.Range(_rng, wave.MinSpawnDistance, maxDistance);
                float radians = bearing * Mathf.Deg2Rad;
                while (walls.HasValue && walls.Value.Contains(origin.x + Mathf.Sin(radians) * distance, origin.z + Mathf.Cos(radians) * distance, 0f))
                    distance += 200f;
                if (distance > MaxSpawnDistance)
                    continue;
                position = new Vector3(
                    origin.x + Mathf.Sin(radians) * distance,
                    Core.getYpos(PosType.character, false),
                    origin.z + Mathf.Cos(radians) * distance);

                if (RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SpawnInset)
                    && Core.isPointWalkable(position)
                    && Core.canSpawnHere(position)
                    && Core.canWalkFromTo(position, origin))
                    return true;
            }

            position = Vector3.zero;
            return false;
        }
    }
}
