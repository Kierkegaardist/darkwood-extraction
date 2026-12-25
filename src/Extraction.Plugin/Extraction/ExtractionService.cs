using System;
using System.Collections.Generic;
using System.Diagnostics;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Extraction
{
    using Character = global::Character;
    using Core = global::Core;
    using MapElement = global::MapElement;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Places the raid's two field radios and runs the transmit countdown. Setup only succeeds when both radios
    /// stand in different forest chunks and each one, once placed, has a standing spot that is walkable, reachable from the
    /// spawn without leaving the sector, and in clear view of the radio.
    /// </summary>
    public sealed class ExtractionService : IExtractionService
    {
        private const string RadioPrefabPath = "Prefabs/Furnitures/Cottage/radio";
        private const int SeedSalt = 0x2E87AC1D;
        private const int CandidatesPerChunk = 16;
        private const int AttemptsPerChunk = 60;

        // Hard limits for one setup, shared by both radios, so world generation never stalls on them.
        private const int MaxPathChecks = 24;
        private const int MaxPlacements = 24;
        private const int MaxPathChecksPerRadio = 2;

        private const int StandAngles = 8;
        private const float StandCheckRadius = 20f;
        private const float StandZoneFraction = 0.75f;

        /// <summary>Layers Player.canSeeAtCursor treats as blocking: Default, Static and FOVBlocker.</summary>
        private const int SightBlockMask = 16809985;

        /// <summary>How far around a radio culled scenery is switched on while its surroundings are checked.</summary>
        private const float SceneryRadius = 400f;

        private const float AlertPulseSeconds = 3.5f;

        // Each step relaxes the configured distances; distinct chunks and valid paths are never relaxed.
        private static readonly float[] RelaxSteps = { 1f, 0.8f, 0.6f, 0.4f, 0.2f };
        private static readonly float[] StandRings = { 0.7f, 0.95f };

        private sealed class Candidate
        {
            public Vector3 Position;
            public int Chunk;
            public float SpawnDistance;
            public bool NearEdge;
            public bool Checked;
            public float PathLength;

            /// <summary>The placed radio; only set once it passed every check.</summary>
            public ExtractSite Site;
        }

        private struct CandidatePair
        {
            public Candidate A;
            public Candidate B;
            public float Score;
        }

        private sealed class PlacementStats
        {
            public int PathChecks;
            public int Placements;
            public int Accepted;
            public int Rejected;

            public bool Exhausted { get { return PathChecks >= MaxPathChecks || Placements >= MaxPlacements; } }
        }

        private sealed class ExtractSite
        {
            public ExtractionPointInfo Info;
            public Vector3 Position;
            public GameObject Radio;
            public MapElement Pin;
            public bool Verified;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<ExtractSite> _sites = new List<ExtractSite>();
        private readonly List<ExtractionPointInfo> _points = new List<ExtractionPointInfo>();

        private RaidDefinition _raid;
        private ExtractSite _active;
        private AudioObject _signalAudio;
        private long _sessionId;
        private float _alertTimer;

        public ExtractionService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public ExtractionPhase Phase { get; private set; }
        public string ActivePointName { get { return _active != null ? _active.Info.DisplayName : string.Empty; } }
        public float RemainingSeconds { get; private set; }
        public IReadOnlyList<ExtractionPointInfo> Points { get { return _points; } }

        public float Progress01
        {
            get
            {
                if (Phase == ExtractionPhase.Completed)
                    return 1f;
                if (Phase != ExtractionPhase.Signalling || _raid == null || _raid.ExtractionDurationSeconds <= 0f)
                    return 0f;
                return Mathf.Clamp01(1f - RemainingSeconds / _raid.ExtractionDurationSeconds);
            }
        }

        public bool SetupExtractsForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, out string error)
        {
            Cleanup();
            error = null;

            SilentForestSector forest = sector as SilentForestSector;
            if (raid == null || forest == null || !forest.IsInitialized)
            {
                error = "Extraction setup needs a raid definition and an initialised Silent Forest sector.";
                return false;
            }

            Vector3 spawn;
            if (forest.HasSpawnPoint)
                spawn = forest.SpawnPoint;
            else if (!RaidWorldUtil.TryGetPlayerPosition(out spawn))
            {
                error = "Extraction setup has no spawn point to measure from.";
                return false;
            }

            _raid = raid;
            _sessionId = sessionGenerationId;

            if (raid.RequiredExtractionCount > 2)
            {
                error = "The raid asks for " + raid.RequiredExtractionCount + " extraction radios, but only two can be placed.";
                _diagnostics?.RecordCheck("extracts", "two_reachable_exits", false, error);
                Cleanup();
                return false;
            }

            int seed = worldSeed ^ SeedSalt;
            Stopwatch stopwatch = Stopwatch.StartNew();
            PlacementStats stats = new PlacementStats();
            int candidateCount = 0;
            Candidate first = null;
            Candidate second = null;
            try
            {
                bool placed;
                using (new UnityRandomScope(seed))
                {
                    List<Candidate> candidates = GatherCandidates(forest, spawn, new System.Random(seed));
                    candidateCount = candidates.Count;
                    placed = TryPlacePair(forest, raid, spawn, candidates, stats, out first, out second);
                }

                if (placed)
                {
                    DiscardSitesExcept(first.Site, second.Site);

                    int firstCardinal = PrimaryCardinal(spawn, first.Position);
                    int secondCardinal = PrimaryCardinal(spawn, second.Position);
                    if (secondCardinal == firstCardinal)
                        secondCardinal = SecondaryCardinal(spawn, second.Position);

                    FinishSite(first.Site, "extract_a", CardinalName(firstCardinal));
                    FinishSite(second.Site, "extract_b", CardinalName(secondCardinal));
                }
                else
                {
                    error = "Could not place two reachable extraction radios inside the Silent Forest (" + candidateCount + " candidate positions).";
                }
            }
            catch (Exception ex)
            {
                error = "Creating the extraction radios failed: " + ex.Message;
                _diagnostics?.LogError(error);
            }

            stopwatch.Stop();
            _diagnostics?.RecordTiming("extract_placement", (float)stopwatch.Elapsed.TotalSeconds);
            _diagnostics?.LogInfo(string.Format(
                "Extraction: {0} candidates, {1} radios accepted, {2} rejected, {3} path checks, {4} ms.",
                candidateCount, stats.Accepted, stats.Rejected, stats.PathChecks, stopwatch.ElapsedMilliseconds));

            if (error != null)
            {
                _diagnostics?.RecordCheck("extracts", "two_reachable_exits", false, error);
                Cleanup();
                return false;
            }

            UpdateNavigation();
            _diagnostics?.RecordCheck("extracts", "two_reachable_exits", true, string.Format(
                "{0} path {1:0}, {2} path {3:0}, separation {4:0}",
                _points[0].DisplayName, first.PathLength, _points[1].DisplayName, second.PathLength,
                RaidWorldUtil.FlatDistance(first.Position, second.Position)));
            return true;
        }

        public void TryStartExtraction(long sessionGenerationId, string extractId)
        {
            if (sessionGenerationId != _sessionId || _raid == null || Phase != ExtractionPhase.Idle || !RaidWorldUtil.IsPlayerAlive())
                return;

            ExtractSite site = null;
            foreach (ExtractSite candidate in _sites)
            {
                if (string.Equals(candidate.Info.Id, extractId, StringComparison.Ordinal))
                    site = candidate;
            }

            if (site == null)
            {
                _diagnostics?.LogWarning("Extraction: unknown radio '" + extractId + "'.");
                return;
            }

            UpdateNavigation();
            if (!site.Info.PlayerInsideZone)
                return;

            _active = site;
            _active.Info.IsActiveSignal = true;
            RemainingSeconds = _raid.ExtractionDurationSeconds;
            _alertTimer = 0f;
            Phase = ExtractionPhase.Signalling;

            RaidWorldUtil.Say("*click* ...transmitting. They will hear this.");
            _signalAudio = RaidWorldUtil.PlayFirstValid(site.Position, 0.6f, "radio_revers", "radio_message_01", "radio_01");
            PulseAlert();
            _diagnostics?.LogInfo("Extraction: signalling from " + site.Info.DisplayName + ".");
        }

        public void CancelExtraction(string reason)
        {
            if (Phase != ExtractionPhase.Signalling)
                return;

            _diagnostics?.LogInfo("Extraction: cancelled (" + reason + ").");
            StopSignal();
            Phase = ExtractionPhase.Idle;
            RemainingSeconds = 0f;
            RaidWorldUtil.Say("Signal lost.");
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (sessionGenerationId != _sessionId || _raid == null)
                return;

            UpdateNavigation();
            if (Phase != ExtractionPhase.Signalling || _active == null || deltaTime <= 0f)
                return;

            // Taking damage and nightfall deliberately do not interrupt; dying and walking away do.
            if (!RaidWorldUtil.IsPlayerAlive())
            {
                CancelExtraction("OPERATIVE DOWN");
                return;
            }

            if (!_active.Info.PlayerInsideZone)
            {
                CancelExtraction("LEFT SIGNAL ZONE");
                return;
            }

            _alertTimer += deltaTime;
            if (_alertTimer >= AlertPulseSeconds)
            {
                _alertTimer -= AlertPulseSeconds;
                PulseAlert();
            }

            RemainingSeconds = Mathf.Max(0f, RemainingSeconds - deltaTime);
            if (RemainingSeconds > 0f)
                return;

            // Finish local state first: the coordinator may call Cleanup from inside this notification.
            string pointName = _active.Info.DisplayName;
            StopSignal();
            Phase = ExtractionPhase.Completed;
            _diagnostics?.LogInfo("Extraction: completed at " + pointName + ".");
            if (PluginServices.Coordinator != null)
                PluginServices.Coordinator.NotifyExtractionCompleted(sessionGenerationId, pointName);
        }

        public void Cleanup()
        {
            StopSignal();
            DiscardSitesExcept(null, null);
            _points.Clear();
            _raid = null;
            _sessionId = 0;
            _alertTimer = 0f;
            RemainingSeconds = 0f;
            Phase = ExtractionPhase.Idle;
        }

        // ---- Placement ----

        private static List<Candidate> GatherCandidates(SilentForestSector forest, Vector3 spawn, System.Random rng)
        {
            List<Candidate> candidates = new List<Candidate>();
            for (int chunk = 0; chunk < forest.Chunks.Count; chunk++)
            {
                int accepted = 0;
                for (int attempt = 0; attempt < AttemptsPerChunk && accepted < CandidatesPerChunk; attempt++)
                {
                    // Two thirds near chunk edges, away from the big location in the middle of each chunk.
                    bool nearEdge = attempt % 3 != 2;
                    Vector3 probe = nearEdge
                        ? forest.RandomEdgePoint(rng, forest.Chunks[chunk], rng.Next(4))
                        : forest.RandomInteriorPoint(rng, forest.Chunks[chunk]);

                    Vector3 position;
                    if (!forest.TrySnapToWalkable(probe, true, out position))
                        continue;
                    // Snapping can wander into a neighbour; the chunk index has to stay truthful.
                    if (!forest.Chunks[chunk].Contains(position.x, position.z, 0f) || !Core.canWalkFromTo(spawn, position))
                        continue;

                    candidates.Add(new Candidate
                    {
                        Position = position,
                        Chunk = chunk,
                        NearEdge = nearEdge,
                        SpawnDistance = RaidWorldUtil.FlatDistance(spawn, position)
                    });
                    accepted++;
                }
            }

            return candidates;
        }

        /// <summary>Works down the best-scoring pairs, placing and checking real radios until two of them hold up.</summary>
        private bool TryPlacePair(SilentForestSector forest, RaidDefinition raid, Vector3 spawn, List<Candidate> candidates, PlacementStats stats, out Candidate first, out Candidate second)
        {
            first = null;
            second = null;
            foreach (float relax in RelaxSteps)
            {
                float minDistance = raid.MinExtractDistanceFromSpawn * relax;
                float minSeparation = raid.MinExtractSeparation * relax;

                List<CandidatePair> pairs = new List<CandidatePair>();
                for (int i = 0; i < candidates.Count; i++)
                {
                    Candidate a = candidates[i];
                    if (a.SpawnDistance < minDistance)
                        continue;
                    for (int j = i + 1; j < candidates.Count; j++)
                    {
                        Candidate b = candidates[j];
                        if (a.Chunk == b.Chunk || b.SpawnDistance < minDistance)
                            continue;
                        float separation = RaidWorldUtil.FlatDistance(a.Position, b.Position);
                        if (separation >= minSeparation)
                            pairs.Add(new CandidatePair { A = a, B = b, Score = ScorePair(a, b, separation, spawn) });
                    }
                }

                pairs.Sort((x, y) => y.Score.CompareTo(x.Score));
                foreach (CandidatePair pair in pairs)
                {
                    if (stats.Exhausted && (!pair.A.Checked || !pair.B.Checked))
                        continue;
                    if (!IsPlaced(forest, raid, spawn, pair.A, stats) || !IsPlaced(forest, raid, spawn, pair.B, stats))
                        continue;

                    first = pair.A;
                    second = pair.B;
                    if (relax < 1f)
                        _diagnostics?.LogWarning("Extraction: sector geometry forced radio distances down to " + (int)(relax * 100f) + "%.");
                    return true;
                }
            }

            return false;
        }

        private static float ScorePair(Candidate a, Candidate b, float separation, Vector3 spawn)
        {
            float angle = Mathf.Abs(Mathf.DeltaAngle(RaidWorldUtil.Bearing(spawn, a.Position), RaidWorldUtil.Bearing(spawn, b.Position)));
            // Distances are capped so the radios stay a real choice rather than always sitting in the far corners.
            float score = Mathf.Min(a.SpawnDistance, 4500f) + Mathf.Min(b.SpawnDistance, 4500f);
            score += Mathf.Min(separation, 6000f) * 1.2f;
            score += angle * 12f;
            score += (a.NearEdge ? 600f : 0f) + (b.NearEdge ? 600f : 0f);
            return score;
        }

        /// <summary>Places a radio at the candidate and verifies it, once. A radio that fails is removed again at once.</summary>
        private bool IsPlaced(SilentForestSector forest, RaidDefinition raid, Vector3 spawn, Candidate candidate, PlacementStats stats)
        {
            if (candidate.Checked)
                return candidate.Site != null;
            if (stats.Exhausted)
                return false;

            candidate.Checked = true;
            stats.Placements++;
            List<GameObject> scenery = new List<GameObject>();
            ExtractSite site = null;
            bool valid = false;
            try
            {
                ShowScenery(candidate.Position, scenery);
                Physics.SyncTransforms();

                // The first check ran while this area was culled, so trees and rocks were invisible to it.
                if (Core.canSpawnHere(candidate.Position))
                {
                    site = PlaceRadio(candidate.Position);
                    Physics.SyncTransforms();
                    valid = TryFindStandingSpot(forest, raid, spawn, site, stats, out candidate.PathLength);
                }
            }
            catch (Exception ex)
            {
                valid = false;
                _diagnostics?.LogWarning("Extraction: checking a radio position failed: " + ex.Message);
            }
            finally
            {
                foreach (GameObject go in scenery)
                {
                    if (go != null)
                        go.SetActive(false);
                }
            }

            if (valid)
            {
                candidate.Site = site;
                stats.Accepted++;
                return true;
            }

            stats.Rejected++;
            // PlaceRadio registers its site before it can throw, so drop everything that no candidate owns.
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                if (!_sites[i].Verified)
                {
                    DestroySite(_sites[i]);
                    _sites.RemoveAt(i);
                }
            }

            return false;
        }

        /// <summary>
        /// Darkwood switches off scenery far from the player, and physics queries skip inactive colliders.
        /// This switches on the static objects around a point directly: WorldGrid.refreshPosition would also
        /// reveal map markers and enter locations. The caller switches everything in <paramref name="shown"/> off again.
        /// </summary>
        private static void ShowScenery(Vector3 center, List<GameObject> shown)
        {
            WorldGrid grid = WorldGrid.Instance;
            if (grid == null || grid.currentGrid == null || grid.currentGrid.nodes == null)
                return;

            float reach = grid.distance * 0.5f + SceneryRadius;
            foreach (WorldGrid.Node node in grid.currentGrid.nodes)
            {
                if (node == null || node.cullables == null
                    || Mathf.Abs(node.position.x - center.x) > reach || Mathf.Abs(node.position.y - center.z) > reach)
                    continue;

                // Objects that wake up for the first time may register themselves here, so go by index.
                for (int i = 0; i < node.cullables.Count; i++)
                {
                    WorldGrid.Cullable cullable = node.cullables[i];
                    if (cullable == null || cullable.isLocation || cullable.type == WorldGrid.Cullable.Type.moveable
                        || cullable.GO == null || cullable.GO.activeSelf)
                        continue;
                    shown.Add(cullable.GO);
                    cullable.GO.SetActive(true);
                }
            }
        }

        /// <summary>Finds a spot inside the signal zone where the player can stand, get to, and select the radio from.</summary>
        private static bool TryFindStandingSpot(
            SilentForestSector forest, RaidDefinition raid, Vector3 spawn, ExtractSite site, PlacementStats stats, out float pathLength)
        {
            pathLength = 0f;
            // Close enough that even a path ending a full tolerance short of the spot still ends inside the zone.
            float radius = raid.ExtractionZoneRadius;
            float maxDistance = Mathf.Min(radius * StandZoneFraction, Mathf.Max(radius - SilentForestSector.PathEndTolerance, radius * 0.5f));
            float towardsSpawn = Mathf.Atan2(spawn.z - site.Position.z, spawn.x - site.Position.x);
            int pathChecks = 0;

            foreach (float ring in StandRings)
            {
                for (int i = 0; i < StandAngles; i++)
                {
                    float angle = towardsSpawn + Mathf.PI * 2f * i / StandAngles;
                    Vector3 spot = new Vector3(
                        site.Position.x + Mathf.Cos(angle) * maxDistance * ring,
                        Core.getYpos(PosType.player, false),
                        site.Position.z + Mathf.Sin(angle) * maxDistance * ring);

                    if (!forest.IsPointInSector(spot.x, spot.z) || forest.IsInForbiddenLocation(spot.x, spot.z)
                        || !Core.isPointWalkable(spot) || !Core.canSpawnHere(spot, StandCheckRadius, false)
                        || !HasClearSight(spot, site.Radio))
                        continue;

                    if (pathChecks >= MaxPathChecksPerRadio || stats.PathChecks >= MaxPathChecks)
                        return false;
                    pathChecks++;
                    stats.PathChecks++;
                    if (forest.ValidatePathStaysInSector(spawn.x, spawn.z, spot.x, spot.z, out pathLength))
                    {
                        site.Verified = true;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Same level ray as Player.canSeeAtCursor, ignoring triggers and the radio itself.</summary>
        private static bool HasClearSight(Vector3 spot, GameObject radio)
        {
            Vector3 target = radio.transform.position;
            target.y = spot.y;
            Vector3 ray = target - spot;
            foreach (RaycastHit hit in Physics.RaycastAll(spot, ray.normalized, ray.magnitude, SightBlockMask, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider.transform.IsChildOf(radio.transform))
                    return false;
            }

            return true;
        }

        /// <summary>Creates a selectable radio without its final name; <see cref="FinishSite"/> adds that, the light and the map pin.</summary>
        private ExtractSite PlaceRadio(Vector3 position)
        {
            Vector3 radioPosition = Core.getYPos(position, PosType.objects, false);
            bool usedFallback;
            GameObject radio = RaidWorldUtil.SpawnPrefab(RadioPrefabPath, radioPosition, "ExtractionRadio", new Vector3(60f, 60f, 60f), out usedFallback);
            if (usedFallback)
                _diagnostics?.LogWarning("Extraction: radio prefab missing, using a placeholder.");

            ExtractSite site = new ExtractSite
            {
                Position = radioPosition,
                Radio = radio,
                Info = new ExtractionPointInfo
                {
                    WorldX = radioPosition.x,
                    WorldY = radioPosition.y,
                    WorldZ = radioPosition.z
                }
            };

            // Registered before decorating, so a failure below still gets cleaned up.
            _sites.Add(site);
            MakeSelectable(site, string.Empty, "RADIO");
            return site;
        }

        private void FinishSite(ExtractSite site, string id, string displayName)
        {
            site.Info.Id = id;
            site.Info.DisplayName = displayName;
            _points.Add(site.Info);

            MakeSelectable(site, id, displayName);
            SignalBeacon.Attach(site.Radio, new Color(0.72f, 0.85f, 0.38f, 1f), 420f, 1.1f, 1.6f, 0.25f);
            site.Pin = RaidWorldUtil.AddMapPin(site.Radio, displayName);
        }

        private void MakeSelectable(ExtractSite site, string id, string displayName)
        {
            RaidWorldUtil.MakeInteractable(site.Radio, displayName, InteractionKind.ExtractionRadio, id, _sessionId, "TRANSMIT EXTRACT SIGNAL");
        }

        private void DiscardSitesExcept(ExtractSite keepA, ExtractSite keepB)
        {
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                ExtractSite site = _sites[i];
                if (site == keepA || site == keepB)
                    continue;
                DestroySite(site);
                _sites.RemoveAt(i);
            }
        }

        private static void DestroySite(ExtractSite site)
        {
            RaidWorldUtil.RemoveMapPin(site.Pin);
            if (site.Radio == null)
                return;
            // Destroy waits for the end of the frame; an inactive radio is out of physics right away.
            site.Radio.SetActive(false);
            UnityEngine.Object.Destroy(site.Radio);
        }

        // 0 north (+Z), 1 east (+X), 2 south, 3 west.
        private static int PrimaryCardinal(Vector3 from, Vector3 to)
        {
            return Mathf.Abs(to.x - from.x) > Mathf.Abs(to.z - from.z) ? EastOrWest(from, to) : NorthOrSouth(from, to);
        }

        private static int SecondaryCardinal(Vector3 from, Vector3 to)
        {
            return Mathf.Abs(to.x - from.x) > Mathf.Abs(to.z - from.z) ? NorthOrSouth(from, to) : EastOrWest(from, to);
        }

        private static int EastOrWest(Vector3 from, Vector3 to)
        {
            return to.x >= from.x ? 1 : 3;
        }

        private static int NorthOrSouth(Vector3 from, Vector3 to)
        {
            return to.z >= from.z ? 0 : 2;
        }

        private static string CardinalName(int cardinal)
        {
            switch (cardinal)
            {
                case 0: return "NORTH RADIO POST";
                case 1: return "EAST SIGNAL BOX";
                case 2: return "SOUTH RELAY STATION";
                default: return "WEST CHECKPOINT";
            }
        }

        // ---- Runtime ----

        private void UpdateNavigation()
        {
            Vector3 player;
            if (_raid == null || !RaidWorldUtil.TryGetPlayerPosition(out player))
                return;

            foreach (ExtractSite site in _sites)
            {
                float distance = RaidWorldUtil.FlatDistance(player, site.Position);
                site.Info.DistanceFromPlayer = distance;
                site.Info.BearingDegrees = RaidWorldUtil.Bearing(player, site.Position);
                site.Info.PlayerInsideZone = distance <= _raid.ExtractionZoneRadius;
            }
        }

        private void PulseAlert()
        {
            if (_active != null && _raid != null)
                Character.alertInArea(_active.Position, _raid.ExtractionAlertRadius, true, 1f, false);
        }

        private void StopSignal()
        {
            if (_active != null)
                _active.Info.IsActiveSignal = false;
            _active = null;

            // A native radio clip may loop or outlast the transmission, so stop it explicitly.
            if (_signalAudio != null)
            {
                try
                {
                    _signalAudio.Stop(0.4f);
                }
                catch (Exception)
                {
                    // The audio pool may already be gone during a scene change.
                }
            }

            _signalAudio = null;
        }
    }
}
