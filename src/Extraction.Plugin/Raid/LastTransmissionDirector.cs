using System;
using System.Collections.Generic;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Economy;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Domain.Services;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Raid
{
    using Character = global::Character;
    using CharacterSpawner = global::CharacterSpawner;
    using Core = global::Core;
    using Inventory = global::Inventory;
    using MapElement = global::MapElement;
    using Player = global::Player;

    /// <summary>
    /// Mid-raid temptation: a guarded high-value crate, placed far from the exits on purpose. Some raids get a second
    /// one, announced a while after the first.
    /// </summary>
    public sealed class LastTransmissionDirector : ILastTransmissionService
    {
        private const string CratePrefabPath = "Prefabs/Loot_Containers/_Locations/LootContainer_MetalCrate_big_2A";
        private const string CacheTargetId = "last_transmission_cache";
        private const float BannerSeconds = 10f;
        private const float MinGuardDistanceFromPlayer = 900f;
        private const string ReservationOwner = "last_transmission";
        private const string GuardIdPrefix = "transmission/";
        private const int LootSeedOffset = 777;
        private const int RngSalt = 0x6C617374;
        private const string HvtOwner = "hvt";
        private const int KeySeedSalt = 0x4C544B59;

        /// <summary>However good the radio is, the player has to spend some time in the sector first.</summary>
        private const float EarliestTriggerSeconds = 60f;

        /// <summary>Counted from the moment the previous cache is really placed, which retries can delay.</summary>
        private const float SecondDropGapSeconds = 150f;

        /// <summary>Keeps the second cache, and its guards, clear of the first.</summary>
        private const float DropSeparation = 1200f;

        private const float RetryDelaySeconds = 5f;
        private const int RetriesBeforeClearings = 3;
        private const int MaxCacheFailures = 5;

        // Last resort when no landmark works: open ground, still well away from the player and the exits.
        private const string ClearingName = "UNMARKED CLEARING";
        private const float SpawnInset = -120f;
        private const float MinClearingDistanceFromPlayer = 900f;
        private const float MinSearchRadius = 5000f;
        private const float DefaultSectorSpan = 6000f;
        private const float SearchRadiusSpanFactor = 0.65f;
        private const float MinClearingDistanceFromExtracts = 450f;
        private const int ClearingAttempts = 200;
        private const int ClearingCandidates = 8;
        private const float MinGuardSpacing = 60f;

        // Preferred distance from the player first; closer landmarks only when nothing further works.
        private static readonly float[] MinLandmarkDistances = { 2200f, 1500f, 900f };

        private sealed class Landmark
        {
            public string Name;
            public string Id;
            public Vector3 Position;
            public float Score;

            /// <summary>Open ground rather than a landmark; it has no id to reserve.</summary>
            public bool IsClearing;
        }

        /// <summary>
        /// Can the player get there? From where the player stands, or from an exit: close to a wall or in a closed room the
        /// player may be off the ground that paths know, and then nothing would be reachable from there.
        /// </summary>
        private sealed class Trial
        {
            public Landmark Landmark;
            public Vector3 Position;
            public Queue<Vector3> Starts = new Queue<Vector3>();
            public BiomeRaidSector.WayQuery Query;
        }

        /// <summary>One cache with its own schedule, ids and random streams. The first keeps the values of a single-drop raid.</summary>
        private sealed class TransmissionDrop
        {
            public readonly int Index;
            public readonly string TargetId;
            public readonly string Owner;
            public readonly string GuardPrefix;

            /// <summary>Mixed into every seed; 0 for the first drop.</summary>
            public readonly int SeedMix;
            public readonly System.Random Rng;
            public readonly float TriggerAtSeconds;
            public readonly TransmissionState State = new TransmissionState();
            public readonly Queue<Landmark> Candidates = new Queue<Landmark>();
            public readonly List<Character> Guards = new List<Character>();

            public bool CandidatesBuilt;
            public int RetryCount;
            public float NextRetryAt;
            public int CacheFailures;

            /// <summary>The spot whose ways are being looked at, over several frames.</summary>
            public Trial Trial;

            /// <summary>Given up for this raid.</summary>
            public bool Finished;
            public float PlacedAtSeconds;

            /// <summary>Set even when another system holds the landmark's reservation. Empty in a clearing.</summary>
            public string LandmarkId = string.Empty;
            public GameObject Cache;
            public Vector3 CachePosition;

            /// <summary>Empty when the guards belong to no faction.</summary>
            public string GuardFactionId = string.Empty;
            public Inventory CacheInventory;
            public MapElement Pin;

            public TransmissionDrop(int index, int worldSeed, float triggerAtSeconds)
            {
                Index = index;
                TargetId = index == 0 ? CacheTargetId : CacheTargetId + "_" + index;
                Owner = index == 0 ? ReservationOwner : ReservationOwner + "_" + index;
                GuardPrefix = index == 0 ? GuardIdPrefix : GuardIdPrefix + index + "/";
                SeedMix = unchecked(index * (int)0x9E3779B9);
                Rng = new System.Random(worldSeed ^ RngSalt ^ SeedMix);
                TriggerAtSeconds = triggerAtSeconds;
            }
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<TransmissionDrop> _drops = new List<TransmissionDrop>();
        private readonly List<TransmissionState> _states = new List<TransmissionState>();

        private RaidDefinition _raid;
        private ISectorContainment _sector;
        private IExtractionService _extracts;
        private ILootService _loot;
        private long _sessionId;
        private int _worldSeed;

        public LastTransmissionDirector(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
            State = new TransmissionState();
        }

        /// <summary>The first drop.</summary>
        public TransmissionState State { get; private set; }

        public IReadOnlyList<TransmissionState> GetAllStates()
        {
            return _states;
        }

        /// <summary>How far from the player the cache search looks. Grows with the sector.</summary>
        private float MaxSearchRadius
        {
            get { return Mathf.Max(MinSearchRadius, (_sector != null ? _sector.SectorSpan : DefaultSectorSpan) * SearchRadiusSpanFactor); }
        }

        public void InitializeForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, IExtractionService extracts, ILootService loot)
        {
            Cleanup();
            _sessionId = sessionGenerationId;
            _raid = raid;
            _worldSeed = worldSeed;
            _sector = sector;
            _extracts = extracts;
            _loot = loot;
            if (raid == null)
                return;

            float lead = ResolveRadioLeadSeconds();
            RaidConditionDefinition condition = (PluginServices.Coordinator as RaidCoordinator)?.ActiveCondition;
            int count = condition != null && condition.DoubleTransmission ? 2 : 1;
            for (int i = 0; i < count; i++)
            {
                float triggerAt = Mathf.Max(EarliestTriggerSeconds, raid.LastTransmissionTriggerElapsedSeconds + i * SecondDropGapSeconds - lead);
                TransmissionDrop drop = new TransmissionDrop(i, worldSeed, triggerAt);
                drop.State.SecondsUntilTrigger = triggerAt;
                _drops.Add(drop);
                _states.Add(drop.State);
            }

            State = _drops[0].State;
        }

        /// <summary>How much earlier the Field Radio upgrade picks up every signal.</summary>
        private float ResolveRadioLeadSeconds()
        {
            float lead = 0f;
            try
            {
                IRaidCoordinator coordinator = PluginServices.Coordinator;
                if (coordinator != null && coordinator.CurrentProfile != null)
                {
                    lead = Mathf.Max(0f, CapacityPlanResolver.Resolve(coordinator.CurrentProfile, PluginServices.Catalog).LastTransmissionLeadSeconds);
                    float perkLead = PluginServices.OvenPerks?.ResolveModifiers(coordinator.CurrentProfile).LastTransmissionLeadBonusSeconds ?? 0f;
                    lead += Mathf.Max(0f, perkLead);
                }
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Last Transmission: reading the radio upgrade failed: " + ex.Message);
            }

            return lead;
        }

        public void Tick(long sessionGenerationId, float elapsedRaidSeconds, float deltaTime)
        {
            if (sessionGenerationId != _sessionId || _raid == null)
                return;

            foreach (TransmissionDrop drop in _drops)
                TickDrop(drop, elapsedRaidSeconds, deltaTime);
        }

        private void TickDrop(TransmissionDrop drop, float elapsedRaidSeconds, float deltaTime)
        {
            if (drop.State.Triggered)
            {
                drop.State.BannerRemainingSeconds = Mathf.Max(0f, drop.State.BannerRemainingSeconds - deltaTime);
                UpdateNavigation(drop);
                return;
            }

            float triggerAt = drop.TriggerAtSeconds;
            TransmissionDrop previous = drop.Index > 0 ? _drops[drop.Index - 1] : null;
            if (previous != null && previous.State.Triggered)
                triggerAt = Mathf.Max(triggerAt, previous.PlacedAtSeconds + SecondDropGapSeconds);
            drop.State.SecondsUntilTrigger = Mathf.Max(0f, triggerAt - elapsedRaidSeconds);

            // While the previous one is still looking for a spot, the gap has not even started.
            if (previous != null && !previous.State.Triggered && !previous.Finished)
                return;
            if (drop.Finished || elapsedRaidSeconds < triggerAt || elapsedRaidSeconds < drop.NextRetryAt || !RaidWorldUtil.IsPlayerAlive())
                return;

            // Paths are measured from the player, so from outside the sector every landmark would be rejected.
            Vector3 position;
            if (_sector != null && RaidWorldUtil.TryGetPlayerPosition(out position) && !_sector.IsPointInSector(position.x, position.z))
                return;

            if (drop.Trial != null)
            {
                TickTrial(drop, elapsedRaidSeconds);
                return;
            }

            if (!drop.CandidatesBuilt)
            {
                BuildCandidates(drop);
                drop.CandidatesBuilt = true;
            }

            if (drop.Candidates.Count == 0)
            {
                // The player may be next to the only free landmark. Try again from wherever they are then.
                drop.RetryCount++;
                drop.NextRetryAt = elapsedRaidSeconds + RetryDelaySeconds;
                drop.CandidatesBuilt = false;
                if (drop.RetryCount == 1 || drop.RetryCount == RetriesBeforeClearings + 1)
                    _diagnostics?.RecordCheck(drop.Owner, "cache_placed", false,
                        "no reachable spot yet, attempt " + drop.RetryCount + "; retrying every " + (int)RetryDelaySeconds + "s");
                return;
            }

            BeginTrial(drop, drop.Candidates.Dequeue());
        }

        public void OnCacheInteracted(long sessionGenerationId, string targetId)
        {
            if (sessionGenerationId != _sessionId)
                return;
            TransmissionDrop drop = _drops.Find(d => string.Equals(targetId, d.TargetId, StringComparison.Ordinal));
            if (drop == null || !drop.State.Triggered)
                return;

            Player player = Player.Instance;
            if (player == null || !RaidWorldUtil.IsPlayerAlive())
                return;

            Inventory inventory = drop.Cache != null ? drop.Cache.GetComponent<Inventory>() : null;
            if (inventory == null)
            {
                _diagnostics?.LogError("Last Transmission: the cache has no Inventory to open.");
                return;
            }

            drop.CacheInventory = inventory;
            if (inventory.open)
                return;

            // Same sequence as Item.openInventory.
            try
            {
                player.initiateOpenCloseInventory(inventory);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Last Transmission: opening the cache failed: " + ex.Message);
                // Inventory.show sets this first; left on, it would block every later attempt.
                inventory.open = false;
                return;
            }

            if (!inventory.open)
                return;
            RaidWorldUtil.Caption(inventory, "CACHE");

            if (!string.IsNullOrEmpty(drop.GuardFactionId))
            {
                EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
                if (encounters != null
                    && encounters.GetLiveStance(drop.GuardFactionId) == FactionStance.Neutral
                    && drop.Guards.Exists(g => g != null && g.alive && !g.dying))
                    encounters.ProvokeFaction(drop.GuardFactionId, "CACHE RAIDED", drop.CachePosition, 900f);
            }

            if (!drop.State.Looted)
            {
                drop.State.Looted = true;
                _diagnostics?.LogInfo("Last Transmission: cache opened.");
                if (PluginServices.Coordinator != null)
                    PluginServices.Coordinator.NotifyLastTransmissionLooted(sessionGenerationId, drop.TargetId);
            }

            drop.CacheInventory.RefreshingItems = true;
            RaidWorldUtil.PlayFirstValid(drop.CachePosition, 1f, "open_drawer");
            player.deselectObject(true);
        }

        public void Cleanup()
        {
            foreach (TransmissionDrop drop in _drops)
            {
                RemoveCache(drop);
                foreach (Character guard in drop.Guards)
                {
                    if (guard != null)
                        UnityEngine.Object.Destroy(guard.gameObject);
                }
            }

            _drops.Clear();
            _states.Clear();
            _raid = null;
            _sector = null;
            _extracts = null;
            _loot = null;
            _sessionId = 0;
            State = new TransmissionState();
        }

        private static void RemoveCache(TransmissionDrop drop)
        {
            RaidWorldUtil.RemoveMapPin(drop.Pin);
            if (drop.Cache != null)
                UnityEngine.Object.Destroy(drop.Cache);
            drop.Pin = null;
            drop.Cache = null;
            drop.CacheInventory = null;
        }

        private void BuildCandidates(TransmissionDrop drop)
        {
            Vector3 player;
            if (_sector == null || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            Dictionary<Vector3, string> ids = MapLandmarkIds();
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            string bossLandmark = encounters != null ? encounters.HvtLandmarkId : string.Empty;
            List<Landmark> shared = new List<Landmark>();
            HashSet<Vector3> seen = new HashSet<Vector3>();
            foreach (float minDistance in MinLandmarkDistances)
            {
                List<(string Name, float X, float Y, float Z)> found;
                if (!_sector.TryGetDistantLandmarkPositions(player.x, player.z, minDistance, out found))
                    continue;

                List<Landmark> tier = new List<Landmark>();
                foreach ((string Name, float X, float Y, float Z) entry in found)
                {
                    Vector3 position = new Vector3(entry.X, entry.Y, entry.Z);
                    if (!seen.Add(position) || IsExcluded(drop, position))
                        continue;

                    string id;
                    if (!ids.TryGetValue(position, out id))
                        id = entry.Name;
                    // Checked here because the registry names another owner when the first cache shares a landmark.
                    if (_drops.Exists(d => d != drop && string.Equals(d.LandmarkId, id, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    Landmark landmark = new Landmark { Name = entry.Name, Id = id, Position = position, Score = Inconvenience(position, player) };
                    // The boss can live at a landmark that is reserved for the shortcut exit.
                    if (bossLandmark.Length > 0 && string.Equals(id, bossLandmark, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (reservations == null || !reservations.IsReserved(id))
                        tier.Add(landmark);
                    // Reserving again only succeeds for the current owner, so this asks whether the boss holds it.
                    else if (!reservations.TryReserve(id, HvtOwner))
                        shared.Add(landmark);
                }

                tier.Sort((a, b) => b.Score.CompareTo(a.Score));
                foreach (Landmark landmark in tier)
                    drop.Candidates.Enqueue(landmark);
            }

            // In a small sector, sharing with the shortcut exit beats having no cache. The boss's landmark stays off limits.
            foreach (Landmark landmark in shared)
                drop.Candidates.Enqueue(landmark);

            if (drop.RetryCount >= RetriesBeforeClearings)
                AddClearings(drop, player);
        }

        private void AddClearings(TransmissionDrop drop, Vector3 player)
        {
            int added = 0;
            float maxRadius = MaxSearchRadius;
            for (int attempt = 0; attempt < ClearingAttempts && added < ClearingCandidates; attempt++)
            {
                float angle = RaidWorldUtil.Range(drop.Rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(drop.Rng, MinClearingDistanceFromPlayer, maxRadius);
                Vector3 position = new Vector3(player.x + Mathf.Cos(angle) * radius, 0f, player.z + Mathf.Sin(angle) * radius);
                if (!IsClearingAllowed(drop, position, player) || !Core.isPointWalkable(position) || !Core.canSpawnHere(position))
                    continue;

                drop.Candidates.Enqueue(new Landmark { Name = ClearingName, Id = string.Empty, Position = position, IsClearing = true });
                added++;
            }
        }

        private bool IsClearingAllowed(TransmissionDrop drop, Vector3 position, Vector3 player)
        {
            return RaidWorldUtil.FlatDistance(position, player) >= MinClearingDistanceFromPlayer
                && _sector.IsPointInCoreSector(position.x, position.z, SpawnInset)
                && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SpawnInset)
                && NearestExtractDistance(position) >= MinClearingDistanceFromExtracts
                && !IsExcluded(drop, position);
        }

        /// <summary>True on ground another system keeps for itself, such as the surroundings of the vault or of the other cache.</summary>
        private static bool IsExcluded(TransmissionDrop drop, Vector3 position)
        {
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            return reservations != null && reservations.IsExcluded(position.x, position.z, drop.Owner);
        }

        /// <summary>The sector lists landmarks by localised name, but reservations use their ids. Positions link the two.</summary>
        private Dictionary<Vector3, string> MapLandmarkIds()
        {
            Dictionary<Vector3, string> ids = new Dictionary<Vector3, string>();
            foreach (string id in _sector.GetAllLandmarkNames())
            {
                float x, y, z;
                if (_sector.TryGetLandmarkPosition(id, out x, out y, out z))
                    ids[new Vector3(x, y, z)] = id;
            }

            return ids;
        }

        /// <summary>Higher when the nearest exit is far from the cache; distance from the player counts less.</summary>
        private float Inconvenience(Vector3 position, Vector3 player)
        {
            float nearestExtract = NearestExtractDistance(position);
            if (float.IsInfinity(nearestExtract))
                nearestExtract = 0f;
            return nearestExtract + Mathf.Min(RaidWorldUtil.FlatDistance(position, player), MaxSearchRadius) * 0.4f;
        }

        /// <summary>Infinite when the raid has no exits.</summary>
        private float NearestExtractDistance(Vector3 position)
        {
            float nearest = float.PositiveInfinity;
            if (_extracts != null)
            {
                foreach (ExtractionPointInfo point in _extracts.Points)
                    nearest = Mathf.Min(nearest, RaidWorldUtil.FlatDistance(position, new Vector3(point.WorldX, 0f, point.WorldZ)));
            }

            return nearest;
        }

        private void BeginTrial(TransmissionDrop drop, Landmark landmark)
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            Vector3 position;
            using (new UnityRandomScope(_worldSeed ^ drop.Candidates.Count ^ (drop.RetryCount << 8) ^ drop.SeedMix))
                position = Core.getWalkablePointAround(new Vector3(landmark.Position.x, 0f, landmark.Position.z));

            if (position == Vector3.zero
                // A landmark can sit in a border skirt; the cache never does.
                || !_sector.IsPointInCoreSector(position.x, position.z)
                || !RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z)
                // Snapping to walkable ground can move the spot, also into an exclusion.
                || IsExcluded(drop, position)
                || (landmark.IsClearing && !IsClearingAllowed(drop, position, player)))
                return;

            Trial trial = new Trial { Landmark = landmark, Position = position };
            trial.Starts.Enqueue(new Vector3(player.x, 0f, player.z));
            if (_extracts != null)
            {
                foreach (ExtractionPointInfo exit in _extracts.Points)
                {
                    if (exit != null)
                        trial.Starts.Enqueue(new Vector3(exit.WorldX, 0f, exit.WorldZ));
                }
            }

            drop.Trial = trial;
        }

        private void TickTrial(TransmissionDrop drop, float elapsedRaidSeconds)
        {
            Trial trial = drop.Trial;
            BiomeRaidSector sector = _sector as BiomeRaidSector;
            if (trial.Query == null)
            {
                if (sector == null || trial.Starts.Count == 0)
                {
                    drop.Trial = null;
                    return;
                }

                trial.Query = sector.BeginFindPath(trial.Starts.Dequeue(), new Vector3(trial.Position.x, 0f, trial.Position.z));
            }

            if (!trial.Query.Poll())
                return;
            if (!trial.Query.Found)
            {
                trial.Query = null;
                return;
            }

            drop.Trial = null;
            Vector3 player;
            if (RaidWorldUtil.TryGetPlayerPosition(out player))
                PlaceAt(drop, trial.Landmark, trial.Position, player, trial.Query.Length, elapsedRaidSeconds);
        }

        private void PlaceAt(TransmissionDrop drop, Landmark landmark, Vector3 position, Vector3 player, float pathLength, float elapsedRaidSeconds)
        {
            try
            {
                SpawnCache(drop, position);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Last Transmission: placing the cache failed: " + ex.Message);
                RemoveCache(drop);
                // A broken prefab or loot table fails everywhere; do not log that error for the rest of the raid.
                if (++drop.CacheFailures >= MaxCacheFailures)
                {
                    drop.Finished = true;
                    _diagnostics?.RecordCheck(drop.Owner, "cache_placed", false, "creating the cache keeps failing");
                }

                return;
            }

            drop.LandmarkId = landmark.IsClearing ? string.Empty : landmark.Id;
            drop.PlacedAtSeconds = elapsedRaidSeconds;
            if (!landmark.IsClearing)
                PluginServices.Reservations?.TryReserve(landmark.Id, drop.Owner);
            if (_drops.Count > 1)
                PluginServices.Reservations?.AddExclusion(drop.CachePosition.x, drop.CachePosition.z, DropSeparation, drop.Owner);
            drop.State.SecondsUntilTrigger = 0f;
            drop.State.Triggered = true;
            drop.State.LandmarkName = landmark.Name;
            drop.State.WorldX = drop.CachePosition.x;
            drop.State.WorldZ = drop.CachePosition.z;
            drop.State.BannerRemainingSeconds = BannerSeconds;
            drop.State.Message = "RADIO INTERCEPT: CACHE SIGNAL " + (_drops.Count > 1 ? (char)('A' + drop.Index) + " AT " : "AT ") + landmark.Name.ToUpperInvariant();
            UpdateNavigation(drop);

            int guards = SpawnGuards(drop, player);
            (PluginServices.Encounters as EncounterDirector)?.AddRadioSite(new PatrolWalker.RadioSite
            {
                Position = drop.CachePosition,
                Cache = drop.CacheInventory,
                Guards = drop.Guards,
                GuardFactionId = drop.GuardFactionId,
                IsLooted = () => drop.State.Looted,
                IsTaken = () => drop.State.TakenBy.Length > 0,
                OnInbound = groups => PluginServices.Coordinator?.NotifyContractToast("RADIO CACHE: " + groups + " INBOUND"),
                OnTaken = group =>
                {
                    drop.State.TakenBy = group;
                    PluginServices.Coordinator?.NotifyContractToast("RADIO CACHE LOOTED: " + group);
                }
            });
            RaidWorldUtil.PlayFirstValid(player, 0.5f, "radio_message_01_end");
            _diagnostics?.RecordCheck(drop.Owner, "cache_placed", true,
                landmark.Name + ", path " + (int)pathLength + ", guards " + guards);
        }

        private void SpawnCache(TransmissionDrop drop, Vector3 position)
        {
            drop.CachePosition = Core.getYPos(position, PosType.objects, false);
            bool usedFallback;
            drop.Cache = RaidWorldUtil.SpawnPrefab(CratePrefabPath, drop.CachePosition, "LastTransmissionCache", new Vector3(90f, 60f, 60f), out usedFallback);
            if (usedFallback)
                _diagnostics?.LogWarning("Last Transmission: crate prefab missing, using a placeholder.");

            drop.CacheInventory = drop.Cache.GetComponent<Inventory>();
            if (drop.CacheInventory == null)
            {
                drop.CacheInventory = drop.Cache.AddComponent<Inventory>();
                drop.CacheInventory.invType = Inventory.InvType.itemInv;
            }

            drop.CacheInventory.removeWhenEmpty = false;

            // The loot service stops the prefab's own roll once it has something to replace it with.
            if (_loot != null)
                _loot.PopulateCacheInventory(drop.CacheInventory, _raid.LastTransmissionLootTierId, unchecked((_worldSeed + LootSeedOffset) ^ drop.SeedMix));
            TryAddKey(drop);

            RaidWorldUtil.MakeInteractable(drop.Cache, "RADIO CACHE", InteractionKind.LastTransmissionCache, drop.TargetId, _sessionId, "OPEN RADIO CACHE");
            SignalBeacon.Attach(drop.Cache, new Color(0.86f, 0.48f, 0.16f, 1f), 480f, 1.4f, 3.2f, 0.7f);
            drop.Pin = RaidWorldUtil.AddMapPin(drop.Cache, drop.Index == 0 ? "RADIO CACHE" : "RADIO CACHE " + (char)('A' + drop.Index));
        }

        /// <summary>
        /// Rolls for this sector's vault key on its own random stream, on top of the ordinary cache loot. The stream
        /// starts over on every placement attempt, so a retry gives the same answer.
        /// </summary>
        private void TryAddKey(TransmissionDrop drop)
        {
            KeyDropConfig keys = _raid.KeyDrops;
            if (keys == null || string.IsNullOrEmpty(keys.OwnSectorKeyTypeId)
                || new System.Random(_worldSeed ^ KeySeedSalt ^ drop.SeedMix).NextDouble() >= keys.LastTransmissionOwnKeyChance)
                return;

            try
            {
                if (LootService.TryPlaceSingleItem(drop.CacheInventory, keys.OwnSectorKeyTypeId, true))
                    _diagnostics?.LogInfo("Last Transmission: the cache holds '" + keys.OwnSectorKeyTypeId + "'.");
                else
                    _diagnostics?.LogWarning("Last Transmission: key '" + keys.OwnSectorKeyTypeId + "' could not be placed.");
            }
            catch (Exception ex)
            {
                _diagnostics?.LogWarning("Last Transmission: adding the key failed: " + ex.Message);
            }
        }

        private int SpawnGuards(TransmissionDrop drop, Vector3 player)
        {
            CharacterSpawner spawner = CharacterSpawner.Instance;
            List<string> types = _raid.LastTransmissionGuards;
            if (spawner == null || types == null || types.Count == 0)
                return 0;

            int wanted = Math.Min(types.Count, 1 + drop.Rng.Next(2));
            // Mixed guards (a dog and a villager) would attack each other, so they all join one side.
            bool groupIsHuman = false;
            for (int i = 0; i < wanted; i++)
                groupIsHuman |= RaidEncounterIdentity.IsHumanPrefab(types[i]);

            EncounterDirector encounters = PluginServices.Encounters as EncounterDirector;
            string homeFaction = groupIsHuman ? FactionStandingPolicy.HomeFactionForSector(_raid.SectorId, PluginServices.Catalog) : string.Empty;

            int spawned = 0;
            for (int i = 0; i < wanted; i++)
            {
                Vector3 position;
                if (!TryFindGuardPosition(drop, player, out position))
                    continue;

                string model = types[i];
                Person person;
                if (!RaidPeople.TryCast(homeFaction, ref model, false, out person))
                    continue;
                Character guard = EncounterDirector.SpawnStationed(drop.Cache, position, model, _diagnostics);
                if (guard == null)
                    continue;

                drop.Guards.Add(guard);
                bool isHuman = RaidEncounterIdentity.IsHumanPrefab(types[i]);
                if (groupIsHuman && !string.IsNullOrEmpty(homeFaction))
                {
                    drop.GuardFactionId = homeFaction;
                    FactionCombatAdapter.ConfigureFactionMember(guard, isHuman, homeFaction, encounters != null && encounters.IsFactionHostile(homeFaction));
                    encounters?.RegisterFactionCharacter(guard);
                }
                else
                {
                    FactionCombatAdapter.ConfigureGroupMember(guard, isHuman, groupIsHuman);
                }
                RaidEncounterIdentity identity = RaidEncounterIdentity.Attach(
                    guard, _sessionId, drop.TargetId, drop.GuardPrefix + i, EncounterOrigin.TransmissionGuard,
                    EncounterLootPolicy.AllowSalvageAndCorpse, RaidEncounterIdentity.CategoryForPrefab(types[i]),
                    isHuman ? "scav_drop" : "mutant_drop", homeFaction);
                RaidPeople.Enlist(guard, identity, person);
                spawned++;
            }

            return spawned;
        }

        /// <summary>Guards spawned this frame are not in the physics scene yet, so canSpawnHere cannot see them.</summary>
        private static bool IsClearOfGuards(TransmissionDrop drop, Vector3 position)
        {
            foreach (Character guard in drop.Guards)
            {
                if (guard != null && RaidWorldUtil.FlatDistance(position, guard.transform.position) < MinGuardSpacing)
                    return false;
            }

            return true;
        }

        /// <summary>At least 180 from the crate. False when there is no such spot; the guard is then left out.</summary>
        private bool TryFindGuardPosition(TransmissionDrop drop, Vector3 player, out Vector3 position)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                float angle = RaidWorldUtil.Range(drop.Rng, 0f, Mathf.PI * 2f);
                float radius = RaidWorldUtil.Range(drop.Rng, 180f, 450f);
                position = new Vector3(
                    drop.CachePosition.x + Mathf.Cos(angle) * radius,
                    Core.getYpos(PosType.character, false),
                    drop.CachePosition.z + Mathf.Sin(angle) * radius);

                if (RaidWorldUtil.FlatDistance(position, player) >= MinGuardDistanceFromPlayer
                    && _sector.IsPointInCoreSector(position.x, position.z, SpawnInset)
                    && RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z)
                    && IsClearOfGuards(drop, position)
                    && Core.isPointWalkable(position)
                    && Core.canSpawnHere(position)
                    && Core.canWalkFromTo(position, drop.CachePosition))
                    return true;
            }

            position = Vector3.zero;
            return false;
        }

        private static void UpdateNavigation(TransmissionDrop drop)
        {
            Vector3 player;
            if (!RaidWorldUtil.TryGetPlayerPosition(out player))
                return;
            drop.State.DistanceFromPlayer = RaidWorldUtil.FlatDistance(player, drop.CachePosition);
            drop.State.BearingDegrees = RaidWorldUtil.Bearing(player, drop.CachePosition);
        }
    }
}
