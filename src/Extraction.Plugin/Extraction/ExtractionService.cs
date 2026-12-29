using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using DarkwoodExtraction.Domain.Campaign;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Darkwood.Inventory;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Extraction
{
    using Character = global::Character;
    using Core = global::Core;
    using Inventory = global::Inventory;
    using MapElement = global::MapElement;
    using Player = global::Player;
    using WorldGrid = global::WorldGrid;

    /// <summary>
    /// Places the raid's field radios (two to four) and runs the transmit countdown. The radios stand in different
    /// sector chunks and each one, once placed, has a standing spot that is walkable, reachable from the spawn without
    /// leaving the sector, and in clear view of the radio. Setup accepts fewer radios than the raid asks for when the
    /// sector has no room, but never fewer than two. One more exit, the shortcut, passes the same
    /// checks and costs a consumable to use. Setup still succeeds without it, but <see cref="MandatoryShortcutPlaced"/>
    /// then tells the coordinator to call off a raid that promised one.
    /// </summary>
    public sealed class ExtractionService : IExtractionService
    {
        private const string RadioPrefabPath = "Prefabs/Furnitures/Cottage/radio";
        private const int SeedSalt = 0x2E87AC1D;
        private const int MinRadios = 2;
        private const int MaxRadios = 4;
        private const int CandidatesPerChunk = 16;

        // Large sectors offer plenty of positions already; fewer per chunk keeps the total under a hundred.
        private const int LargeSectorChunks = 9;
        private const int CandidatesPerLargeSectorChunk = 8;
        private const int AttemptsPerChunk = 60;

        /// <summary>Id of the shortcut exit, also its owner name in the landmark registry.</summary>
        private const string ShortcutId = "shortcut_extract";
        private const int ShortcutSeedSalt = 0x51F0A3C7;
        private const int ShortcutAttemptsPerLandmark = 40;
        private const int ShortcutCandidatesPerLandmark = 8;
        private const int ShortcutSpotsPerRound = 2;
        private const float ShortcutZoneGap = 60f;

        // Fallback for sectors where no landmark has room: open ground anywhere in the sector.
        private const int ShortcutFallbackSeedSalt = 0x3D19B64F;
        private const int FallbackAttemptsPerChunk = 80;
        private const int FallbackCandidatesPerChunk = 12;
        private const float FallbackMinRadioDistance = 600f;
        private const float FallbackMinSpawnDistance = 500f;
        private const int MaxFallbackPathChecks = 40;
        private const int MaxFallbackPlacements = 40;
        private const float SpawnInset = -120f;

        private const string FlareType = "flare";
        private const string GasolineType = "gasoline";
        private const float MinGasolineFraction = 0.5f;

        // Hard limits for one setup, so world generation never stalls. The shortcut has its own budget and can
        // never use up the checks of the field radios. The radio budget grows with the number of radios.
        private const int PathChecksPerTarget = 16;
        private const int PlacementsPerTarget = 14;
        private const int MaxShortcutPathChecks = 16;
        private const int MaxShortcutPlacements = 16;
        private const int MaxPathChecksPerRadio = 2;

        // Search limits per relax step: branches followed from the first and from every later radio, positions one
        // chunk may offer before the others get a turn, and search steps in all.
        private const int FirstRadioBranches = 8;
        private const int NextRadioBranches = 6;
        private const int RadioSpotsPerRound = 2;
        private const int SearchStepsPerTarget = 40;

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
        private static readonly string[] RadioIds = { "extract_a", "extract_b", "extract_c", "extract_d" };
        private static readonly float[] StandRings = { 0.7f, 0.95f };

        private sealed class Candidate
        {
            public Vector3 Position;
            public int Chunk;
            public float SpawnDistance;
            public float SpawnBearing;
            public bool NearEdge;
            public bool Checked;
            public float PathLength;

            /// <summary>Shortcut only: the landmark it stands near.</summary>
            public string LandmarkId;

            /// <summary>How well the spot suits, and its turn among its neighbours. Only valid while sorting.</summary>
            public float Score;
            public int Round;

            /// <summary>The placed radio; only set once it passed every check.</summary>
            public ExtractSite Site;
        }

        /// <summary>One attempt to place a number of radios at one relax step.</summary>
        private sealed class RadioSearch
        {
            public RaidDefinition Raid;
            public Vector3 Spawn;
            public PlacementStats Stats;
            public List<List<Candidate>> Chunks;
            public int TargetCount;
            public float MinDistance;
            public float MinSeparation;
            public int StepsLeft;
            public readonly List<Candidate> Placed = new List<Candidate>();
        }

        private sealed class PlacementStats
        {
            private readonly int _maxPathChecks;
            private readonly int _maxPlacements;

            public PlacementStats(int maxPathChecks, int maxPlacements)
            {
                _maxPathChecks = maxPathChecks;
                _maxPlacements = maxPlacements;
            }

            public int PathChecks;
            public int Placements;
            public int Accepted;
            public int Rejected;

            public bool PathsExhausted { get { return PathChecks >= _maxPathChecks; } }
            public bool Exhausted { get { return PathsExhausted || Placements >= _maxPlacements; } }
        }

        private sealed class ExtractSite
        {
            public ExtractionPointInfo Info;
            public Vector3 Position;
            public GameObject Radio;
            public MapElement Pin;
            public SignalBeacon Beacon;
            public bool Verified;
        }

        private readonly IDiagnosticsService _diagnostics;
        private readonly List<ExtractSite> _sites = new List<ExtractSite>();
        private readonly List<ExtractionPointInfo> _points = new List<ExtractionPointInfo>();

        private ISectorContainment _sector;
        private SectorLayout _layout;
        private RaidDefinition _raid;
        private ExtractSite _active;
        private AudioObject _signalLoop;
        private string _signalLoopId;
        private AudioObject _signalOneShot;
        private string _signalOneShotId;
        /// <summary>What the running shortcut signal burns: "flare", "gasoline" or empty for a standard radio.</summary>
        private string _activeShortcutItem = string.Empty;
        private long _sessionId;
        private float _alertTimer;
        private float _activeDuration;

        public ExtractionService(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public ExtractionPhase Phase { get; private set; }
        public string ActivePointName { get { return _active != null ? _active.Info.DisplayName : string.Empty; } }

        /// <summary>Kind of the running signal. Survives completion, until the next signal or Cleanup.</summary>
        public ExtractionPointKind ActivePointKind { get; private set; }
        public string ActiveShortcutItem { get { return _activeShortcutItem ?? string.Empty; } }

        /// <summary>
        /// True when the raid's shortcut exit is placed and verified, or when the raid does not have one.
        /// </summary>
        public bool MandatoryShortcutPlaced { get; private set; }

        public float RemainingSeconds { get; private set; }
        public IReadOnlyList<ExtractionPointInfo> Points { get { return _points; } }

        public float Progress01
        {
            get
            {
                if (Phase == ExtractionPhase.Completed)
                    return 1f;
                if (Phase != ExtractionPhase.Signalling || _activeDuration <= 0f)
                    return 0f;
                return Mathf.Clamp01(1f - RemainingSeconds / _activeDuration);
            }
        }

        public bool SetupExtractsForSession(long sessionGenerationId, RaidDefinition raid, int worldSeed, ISectorContainment sector, out string error)
        {
            Cleanup();
            error = null;

            if (raid == null || sector == null || !sector.IsInitialized)
            {
                error = "Extraction setup needs a raid definition and an initialised sector.";
                return false;
            }

            // The coordinator has already moved the player to the raid spawn.
            Vector3 spawn;
            if (!RaidWorldUtil.TryGetPlayerPosition(out spawn) || !sector.IsPointInSector(spawn.x, spawn.z))
            {
                error = "Extraction setup needs the player at a spawn point inside the sector.";
                return false;
            }

            _layout = SectorLayout.Capture(raid, out error);
            if (_layout == null)
                return false;

            _sector = sector;
            _raid = raid;
            _sessionId = sessionGenerationId;

            int targetCount = raid.RequiredExtractionCount;
            if (targetCount < MinRadios || targetCount > MaxRadios)
            {
                error = "The raid asks for " + targetCount + " extraction radios, but only " + MinRadios + " to " + MaxRadios + " are supported.";
                _diagnostics?.RecordCheck("extracts", "reachable_exits", false, error);
                Cleanup();
                return false;
            }

            int seed = worldSeed ^ SeedSalt;
            Stopwatch stopwatch = Stopwatch.StartNew();
            PlacementStats stats = new PlacementStats(PathChecksPerTarget * targetCount, PlacementsPerTarget * targetCount);
            int candidateCount = 0;
            List<Candidate> radios = null;
            List<ExtractSite> radioSites = new List<ExtractSite>();
            try
            {
                bool placed;
                using (new UnityRandomScope(seed))
                {
                    List<Candidate> candidates = GatherCandidates(spawn, new System.Random(seed));
                    candidateCount = candidates.Count;
                    placed = TryPlaceRadios(raid, spawn, targetCount, candidates, stats, out radios);
                }

                if (placed)
                {
                    foreach (Candidate radio in radios)
                        radioSites.Add(radio.Site);
                    DiscardSitesExcept(radioSites);

                    bool[] usedCardinals = new bool[4];
                    for (int i = 0; i < radios.Count; i++)
                    {
                        int cardinal = TakeCardinal(spawn, radios[i].Position, usedCardinals);
                        FinishSite(radioSites[i], RadioIds[i], CardinalName(cardinal));
                    }
                }
                else
                {
                    error = "Could not place " + Math.Min(MinRadios, targetCount) + " reachable extraction radios inside " + raid.DisplayName + " (" + candidateCount + " candidate positions).";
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
                _diagnostics?.RecordCheck("extracts", "reachable_exits", false, error);
                Cleanup();
                return false;
            }

            _diagnostics?.RecordCheck("extracts", "reachable_exits", true, DescribeRadios(radios, targetCount));

            SetupShortcut(raid, spawn, worldSeed ^ ShortcutSeedSalt, radioSites);
            UpdateNavigation();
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

            bool isShortcut = site.Info.Kind == ExtractionPointKind.ConditionalShortcut;
            string consumedType = string.Empty;
            if (isShortcut && !TryConsumeShortcutItem(out consumedType))
                return;

            _active = site;
            _activeShortcutItem = consumedType;
            _active.Info.IsActiveSignal = true;
            ActivePointKind = site.Info.Kind;
            float baseDuration = isShortcut ? _raid.ShortcutExtract.DurationSeconds : _raid.ExtractionDurationSeconds;
            _activeDuration = ResolveHoldDuration(baseDuration, PluginServices.Coordinator?.CurrentProfile);
            RemainingSeconds = _activeDuration;
            _alertTimer = 0f;
            Phase = ExtractionPhase.Signalling;

            if (site.Beacon != null)
                site.Beacon.SetSignalling(true);
            StartSignalCues(site.Position, isShortcut);
            PulseAlert();
            _diagnostics?.LogInfo("Extraction: signalling from " + site.Info.DisplayName + ".");
        }

        public void CancelExtraction(string reason)
        {
            if (Phase != ExtractionPhase.Signalling)
                return;

            _diagnostics?.LogInfo("Extraction: cancelled (" + reason + ").");
            bool wasShortcut = ActivePointKind == ExtractionPointKind.ConditionalShortcut;
            StopSignal();
            Phase = ExtractionPhase.Idle;
            RemainingSeconds = 0f;
            ActivePointKind = ExtractionPointKind.StandardRadio;
            RaidWorldUtil.Say(wasShortcut ? "Signal lost. Item spent." : "Signal lost.");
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
                if (_active.Info.Kind == ExtractionPointKind.StandardRadio)
                    PlaySignalOneShot(_active.Position, 0.5f, "radio_break_01");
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
            DiscardSitesExcept(null);
            _points.Clear();
            _raid = null;
            _sector = null;
            _layout = null;
            _sessionId = 0;
            _alertTimer = 0f;
            _activeDuration = 0f;
            ActivePointKind = ExtractionPointKind.StandardRadio;
            MandatoryShortcutPlaced = false;
            RemainingSeconds = 0f;
            Phase = ExtractionPhase.Idle;
        }

        // ---- Placement ----

        private List<Candidate> GatherCandidates(Vector3 spawn, System.Random rng)
        {
            int perChunk = _layout.Chunks.Count >= LargeSectorChunks ? CandidatesPerLargeSectorChunk : CandidatesPerChunk;
            List<Candidate> candidates = new List<Candidate>();
            // Radios stand in different chunks. Where there is only one, its four sides count as such.
            bool bySide = _layout.Chunks.Count == 1;
            int parts = bySide ? 4 : _layout.Chunks.Count;
            for (int chunk = 0; chunk < parts; chunk++)
            {
                SectorRect rect = _layout.Chunks[bySide ? 0 : chunk];
                int accepted = 0;
                for (int attempt = 0; attempt < AttemptsPerChunk && accepted < perChunk; attempt++)
                {
                    // Two thirds near chunk edges, away from the big location in the middle of each chunk.
                    bool nearEdge = bySide || attempt % 3 != 2;
                    Vector3 probe = nearEdge
                        ? _layout.RandomEdgePoint(rng, rect, bySide ? chunk : rng.Next(4))
                        : _layout.RandomInteriorPoint(rng, rect);

                    Vector3 position;
                    if (!_layout.TrySnapToWalkable(probe, true, out position))
                        continue;
                    // Snapping can wander into a neighbour; the chunk index has to stay truthful.
                    if (!rect.Contains(position.x, position.z, 0f) || (bySide && SideOf(rect, position) != chunk) || !Core.canWalkFromTo(spawn, position))
                        continue;

                    candidates.Add(new Candidate
                    {
                        Position = position,
                        Chunk = chunk,
                        NearEdge = nearEdge,
                        SpawnBearing = RaidWorldUtil.Bearing(spawn, position),
                        SpawnDistance = RaidWorldUtil.FlatDistance(spawn, position)
                    });
                    accepted++;
                }
            }

            return candidates;
        }

        /// <summary>The closest side, numbered as in <see cref="SectorLayout.RandomEdgePoint"/>.</summary>
        private static int SideOf(SectorRect rect, Vector3 at)
        {
            float x = at.x - rect.CenterX, z = at.z - rect.CenterZ;
            return Mathf.Abs(x) > Mathf.Abs(z) ? x < 0f ? 0 : 1 : z < 0f ? 2 : 3;
        }

        /// <summary>
        /// Places as many verified radios as asked for. When the sector has no room for all of them it settles for
        /// fewer, down to two. Radios that were verified along the way are reused, so settling costs few extra checks.
        /// </summary>
        private bool TryPlaceRadios(
            RaidDefinition raid, Vector3 spawn, int targetCount, List<Candidate> candidates, PlacementStats stats, out List<Candidate> placed)
        {
            List<List<Candidate>> chunks = GroupByChunk(candidates);
            int minRequired = Math.Min(MinRadios, targetCount);
            for (int count = targetCount; count >= minRequired; count--)
            {
                // Distinct chunks are never negotiable, so more radios than chunks cannot work.
                if (chunks.Count < count)
                    continue;

                foreach (float relax in RelaxSteps)
                {
                    RadioSearch search = new RadioSearch
                    {
                        Raid = raid,
                        Spawn = spawn,
                        Stats = stats,
                        Chunks = chunks,
                        TargetCount = count,
                        MinDistance = raid.MinExtractDistanceFromSpawn * relax,
                        MinSeparation = raid.MinExtractSeparation * relax,
                        StepsLeft = SearchStepsPerTarget * count
                    };
                    if (!PlaceNextRadio(search))
                        continue;

                    placed = search.Placed;
                    if (relax < 1f)
                        _diagnostics?.LogWarning("Extraction: sector geometry forced radio distances down to " + (int)(relax * 100f) + "%.");
                    if (count < targetCount)
                        _diagnostics?.LogWarning("Extraction: only " + count + " of " + targetCount + " radios could be placed in "
                            + raid.DisplayName + "; the raid continues with " + count + ".");
                    return true;
                }
            }

            placed = null;
            return false;
        }

        /// <summary>One list per chunk that has any candidates, best candidate first.</summary>
        private static List<List<Candidate>> GroupByChunk(List<Candidate> candidates)
        {
            SortedDictionary<int, List<Candidate>> byChunk = new SortedDictionary<int, List<Candidate>>();
            foreach (Candidate candidate in candidates)
            {
                List<Candidate> list;
                if (!byChunk.TryGetValue(candidate.Chunk, out list))
                    byChunk[candidate.Chunk] = list = new List<Candidate>();
                list.Add(candidate);
            }

            foreach (List<Candidate> list in byChunk.Values)
                list.Sort((x, y) => BaseScore(y).CompareTo(BaseScore(x)));
            return new List<List<Candidate>>(byChunk.Values);
        }

        /// <summary>Distance is capped so the radios stay a real choice rather than always sitting in the far corners.</summary>
        private static float BaseScore(Candidate candidate)
        {
            return Mathf.Min(candidate.SpawnDistance, 6000f) + (candidate.NearEdge ? 600f : 0f);
        }

        /// <summary>Adds radios to the search until it has enough. Takes its own radio back when the rest do not fit.</summary>
        private bool PlaceNextRadio(RadioSearch search)
        {
            int depth = search.Placed.Count;
            if (depth == search.TargetCount)
                return true;
            if (search.StepsLeft-- <= 0)
                return false;

            // A rejected position is never checked again, so only the branches that hold up count here;
            // the placement budget limits the rejections.
            int branches = depth == 0 ? FirstRadioBranches : NextRadioBranches;
            foreach (Candidate candidate in RankNextRadio(search))
            {
                if (branches == 0 || search.StepsLeft <= 0)
                    return false;

                // Distances are cheap and radios are not: skip a position that leaves no room for the others.
                search.Placed.Add(candidate);
                if (HasRoomForRest(search) && IsPlaced(search.Raid, search.Spawn, candidate, search.Stats, ExtractionPointKind.StandardRadio))
                {
                    branches--;
                    if (PlaceNextRadio(search))
                        return true;
                }

                search.Placed.RemoveAt(depth);
            }

            return false;
        }

        /// <summary>Everything that fits next to the radios placed so far, best first, with the chunks taking turns.</summary>
        private static List<Candidate> RankNextRadio(RadioSearch search)
        {
            List<Candidate> ranked = new List<Candidate>();
            foreach (List<Candidate> chunk in search.Chunks)
            {
                List<Candidate> fitting = new List<Candidate>();
                foreach (Candidate candidate in chunk)
                {
                    if (!Fits(search, candidate))
                        continue;
                    candidate.Score = ScoreNextRadio(search.Placed, candidate);
                    fitting.Add(candidate);
                }

                // Neighbours tend to fail for the same reason; one blocked chunk must not use up the budget.
                fitting.Sort((x, y) => y.Score.CompareTo(x.Score));
                for (int i = 0; i < fitting.Count; i++)
                    fitting[i].Round = i / RadioSpotsPerRound;
                ranked.AddRange(fitting);
            }

            ranked.Sort((x, y) => x.Round != y.Round ? x.Round.CompareTo(y.Round) : y.Score.CompareTo(x.Score));
            return ranked;
        }

        private static float ScoreNextRadio(List<Candidate> placed, Candidate candidate)
        {
            if (placed.Count == 0)
                return BaseScore(candidate);

            float distance = float.MaxValue;
            float angle = 180f;
            foreach (Candidate other in placed)
            {
                distance = Mathf.Min(distance, RaidWorldUtil.FlatDistance(candidate.Position, other.Position));
                angle = Mathf.Min(angle, Mathf.Abs(Mathf.DeltaAngle(candidate.SpawnBearing, other.SpawnBearing)));
            }

            return distance * 1.2f + angle * 12f + Mathf.Min(candidate.SpawnDistance, 6000f) * 0.5f + (candidate.NearEdge ? 600f : 0f);
        }

        /// <summary>Whether the candidate may join the placed radios, going by distances and earlier checks only.</summary>
        private static bool Fits(RadioSearch search, Candidate candidate)
        {
            if (candidate.SpawnDistance < search.MinDistance || (candidate.Checked ? candidate.Site == null : search.Stats.Exhausted))
                return false;
            foreach (Candidate other in search.Placed)
            {
                if (other.Chunk == candidate.Chunk || RaidWorldUtil.FlatDistance(other.Position, candidate.Position) < search.MinSeparation)
                    return false;
            }

            return true;
        }

        /// <summary>Whether enough other chunks still have a fitting position. Exact for the last radio, a quick filter before that.</summary>
        private static bool HasRoomForRest(RadioSearch search)
        {
            int missing = search.TargetCount - search.Placed.Count;
            foreach (List<Candidate> chunk in search.Chunks)
            {
                if (missing <= 0)
                    break;
                if (chunk.Exists(candidate => Fits(search, candidate)))
                    missing--;
            }

            return missing <= 0;
        }

        private static string DescribeRadios(List<Candidate> radios, int targetCount)
        {
            float separation = float.MaxValue;
            List<string> parts = new List<string>();
            for (int i = 0; i < radios.Count; i++)
            {
                parts.Add(string.Format("{0} path {1:0}", radios[i].Site.Info.DisplayName, radios[i].PathLength));
                for (int j = i + 1; j < radios.Count; j++)
                    separation = Mathf.Min(separation, RaidWorldUtil.FlatDistance(radios[i].Position, radios[j].Position));
            }

            return string.Format("{0}/{1} standard radios placed: {2}; min separation {3:0}",
                radios.Count, targetCount, string.Join(", ", parts.ToArray()), separation);
        }

        /// <summary>Places a radio at the candidate and verifies it, once. A radio that fails is removed again at once.</summary>
        private bool IsPlaced(RaidDefinition raid, Vector3 spawn, Candidate candidate, PlacementStats stats, ExtractionPointKind kind)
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
                    site = PlaceRadio(candidate.Position, kind);
                    Physics.SyncTransforms();
                    valid = TryFindStandingSpot(raid, spawn, site, stats, out candidate.PathLength);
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
        private bool TryFindStandingSpot(
            RaidDefinition raid, Vector3 spawn, ExtractSite site, PlacementStats stats, out float pathLength)
        {
            pathLength = 0f;
            // Close enough that even a path ending a full tolerance short of the spot still ends inside the zone.
            float radius = raid.ExtractionZoneRadius;
            float maxDistance = Mathf.Min(radius * StandZoneFraction, Mathf.Max(radius - SectorLayout.PathEndTolerance, radius * 0.5f));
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

                    if (!_sector.IsPointInSector(spot.x, spot.z) || _layout.IsInForbiddenLocation(spot.x, spot.z)
                        || !Core.isPointWalkable(spot) || !Core.canSpawnHere(spot, StandCheckRadius, false)
                        || !HasClearSight(spot, site.Radio))
                        continue;

                    if (pathChecks >= MaxPathChecksPerRadio || stats.PathsExhausted)
                        return false;
                    pathChecks++;
                    stats.PathChecks++;
                    if (_sector.ValidatePathStaysInSector(spawn.x, spawn.z, spot.x, spot.z, out pathLength))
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
        private ExtractSite PlaceRadio(Vector3 position, ExtractionPointKind kind)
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
                    Kind = kind,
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

            MakeSelectable(site, id, displayName);
            if (site.Info.Kind == ExtractionPointKind.ConditionalShortcut)
                site.Beacon = SignalBeacon.Attach(site.Radio, new Color(0.95f, 0.3f, 0.12f, 1f), 480f, 1.4f, 3.4f, 0.7f);
            else
                site.Beacon = SignalBeacon.Attach(site.Radio, new Color(0.72f, 0.85f, 0.38f, 1f), 420f, 1.1f, 1.6f, 0.25f);
            site.Pin = RaidWorldUtil.AddMapPin(site.Radio, displayName);

            // Last, so the HUD only ever lists exits that work.
            _points.Add(site.Info);
        }

        internal static float ResolveHoldDuration(float baseSeconds, CampaignProfile profile)
        {
            float delta = PluginServices.OvenPerks?.ResolveModifiers(profile).ExtractionDurationDeltaSeconds ?? 0f;
            return Mathf.Max(1.5f, baseSeconds + delta);
        }

        private void MakeSelectable(ExtractSite site, string id, string displayName)
        {
            if (site.Info.Kind == ExtractionPointKind.ConditionalShortcut)
            {
                float hold = ResolveHoldDuration(_raid.ShortcutExtract.DurationSeconds, PluginServices.Coordinator?.CurrentProfile);
                string prompt = "SIGNAL SHORTCUT (" + JoinConsumables(_raid.ShortcutExtract, "/") + " \u2014 "
                    + hold.ToString("0.#", CultureInfo.InvariantCulture) + "s)";
                RaidWorldUtil.MakeInteractable(site.Radio, displayName, InteractionKind.ShortcutExtract, id, _sessionId, prompt);
                return;
            }

            RaidWorldUtil.MakeInteractable(site.Radio, displayName, InteractionKind.ExtractionRadio, id, _sessionId, "TRANSMIT EXTRACT SIGNAL");
        }

        private void DiscardSitesExcept(ICollection<ExtractSite> keep)
        {
            for (int i = _sites.Count - 1; i >= 0; i--)
            {
                ExtractSite site = _sites[i];
                if (keep != null && keep.Contains(site))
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

        /// <summary>Claims a direction no other radio has: the main one, else the lesser one, else the closest one left.</summary>
        private static int TakeCardinal(Vector3 from, Vector3 to, bool[] used)
        {
            int cardinal = PrimaryCardinal(from, to);
            if (used[cardinal])
                cardinal = SecondaryCardinal(from, to);
            if (used[cardinal])
            {
                float[] alignment = { to.z - from.z, to.x - from.x, from.z - to.z, from.x - to.x };
                cardinal = -1;
                for (int i = 0; i < used.Length; i++)
                {
                    if (!used[i] && (cardinal < 0 || alignment[i] > alignment[cardinal]))
                        cardinal = i;
                }
            }

            used[cardinal] = true;
            return cardinal;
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

        // ---- Shortcut placement ----

        /// <summary>
        /// Adds the paid extra exit: near a landmark if possible, otherwise on open ground. Failure is logged and
        /// leaves <see cref="MandatoryShortcutPlaced"/> false, on which the coordinator refunds the deployment.
        /// </summary>
        private void SetupShortcut(RaidDefinition raid, Vector3 spawn, int seed, IReadOnlyList<ExtractSite> standardSites)
        {
            ShortcutExtractConfig config = raid.ShortcutExtract;
            if (config == null || !config.Enabled)
            {
                MandatoryShortcutPlaced = true;
                return;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            PlacementStats stats = new PlacementStats(MaxShortcutPathChecks, MaxShortcutPlacements);
            Candidate chosen = null;
            string failure = null;
            try
            {
                if (JoinConsumables(config, "/").Length == 0 || config.DurationSeconds <= 0f)
                {
                    failure = "raids.json gives it no accepted consumables or no duration";
                }
                else
                {
                    List<Candidate> candidates;
                    using (new UnityRandomScope(seed))
                    {
                        candidates = GatherShortcutCandidates(raid, spawn, standardSites, new System.Random(seed));
                        chosen = PlaceFirstShortcut(raid, spawn, candidates, stats);
                    }

                    if (chosen == null)
                    {
                        string landmarkFailure = string.Format("none of {0} spots near landmarks passed ({1} placed, {2} path checks)",
                            candidates.Count, stats.Placements, stats.PathChecks);
                        _diagnostics?.LogWarning("Extraction: shortcut: " + landmarkFailure + "; trying open ground.");

                        // Its own budget: the landmarks may have used up theirs.
                        stats = new PlacementStats(MaxFallbackPathChecks, MaxFallbackPlacements);
                        int fallbackSeed = seed ^ ShortcutFallbackSeedSalt;
                        using (new UnityRandomScope(fallbackSeed))
                        {
                            candidates = GatherFallbackCandidates(raid, spawn, standardSites, new System.Random(fallbackSeed));
                            chosen = PlaceFirstShortcut(raid, spawn, candidates, stats);
                        }

                        if (chosen == null)
                            failure = landmarkFailure + string.Format(", and none of {0} on open ground ({1} placed, {2} path checks)",
                                candidates.Count, stats.Placements, stats.PathChecks);
                    }

                    if (chosen != null)
                    {
                        chosen.Site.Info.RequiresConsumable = true;
                        chosen.Site.Info.RequirementSummary = JoinConsumables(config, " OR ");
                        FinishSite(chosen.Site, ShortcutId, config.DisplayName);
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }

            stopwatch.Stop();
            _diagnostics?.RecordTiming("shortcut_placement", (float)stopwatch.Elapsed.TotalSeconds);
            if (failure != null)
            {
                DiscardSitesExcept(new List<ExtractSite>(standardSites));
                _diagnostics?.LogError("Extraction: the shortcut exit could not be placed: " + failure + ".");
                _diagnostics?.RecordCheck("extracts", "shortcut_exit", false, failure);
                return;
            }

            MandatoryShortcutPlaced = true;
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            if (reservations != null && chosen.LandmarkId != null && !reservations.TryReserve(chosen.LandmarkId, ShortcutId))
                _diagnostics?.LogWarning("Extraction: landmark " + chosen.LandmarkId + " could not be reserved for the shortcut.");

            _diagnostics?.RecordCheck("extracts", "shortcut_exit", true, string.Format(
                "{0}, path {1:0}, {2} path checks, {3} ms",
                chosen.LandmarkId != null ? "near " + chosen.LandmarkId : "on open ground", chosen.PathLength, stats.PathChecks, stopwatch.ElapsedMilliseconds));
        }

        private static float DistanceToNearest(IReadOnlyList<ExtractSite> sites, Vector3 position)
        {
            float nearest = float.MaxValue;
            for (int i = 0; i < sites.Count; i++)
                nearest = Mathf.Min(nearest, RaidWorldUtil.FlatDistance(position, sites[i].Position));
            return nearest;
        }

        private Candidate PlaceFirstShortcut(RaidDefinition raid, Vector3 spawn, List<Candidate> candidates, PlacementStats stats)
        {
            foreach (Candidate candidate in candidates)
            {
                if (stats.Exhausted)
                    break;
                if (IsPlaced(raid, spawn, candidate, stats, ExtractionPointKind.ConditionalShortcut))
                    return candidate;
            }

            return null;
        }

        /// <summary>Spots anywhere in the sector, away from the spawn and all radios. The chunks take turns.</summary>
        private List<Candidate> GatherFallbackCandidates(RaidDefinition raid, Vector3 spawn, IReadOnlyList<ExtractSite> standardSites, System.Random rng)
        {
            float minSeparation = Mathf.Max(FallbackMinRadioDistance, raid.ExtractionZoneRadius * 2f + ShortcutZoneGap);
            List<Candidate> candidates = new List<Candidate>();
            for (int chunk = 0; chunk < _layout.Chunks.Count; chunk++)
            {
                List<Candidate> found = new List<Candidate>();
                for (int attempt = 0; attempt < FallbackAttemptsPerChunk && found.Count < FallbackCandidatesPerChunk; attempt++)
                {
                    Vector3 probe = attempt % 2 == 0
                        ? _layout.RandomInteriorPoint(rng, _layout.Chunks[chunk])
                        : _layout.RandomEdgePoint(rng, _layout.Chunks[chunk], rng.Next(4));

                    // Unsealed locations are allowed in the second half, for chunks that are mostly built up.
                    Vector3 position;
                    if (!_layout.TrySnapToWalkable(probe, attempt < FallbackAttemptsPerChunk / 2, out position)
                        || !RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SpawnInset))
                        continue;

                    float spawnDistance = RaidWorldUtil.FlatDistance(spawn, position);
                    float separation = DistanceToNearest(standardSites, position);
                    if (spawnDistance < FallbackMinSpawnDistance || separation < minSeparation || !Core.canWalkFromTo(spawn, position))
                        continue;

                    found.Add(new Candidate
                    {
                        Position = position,
                        Chunk = chunk,
                        SpawnDistance = spawnDistance,
                        Score = Mathf.Min(separation, 3000f) + Mathf.Min(spawnDistance, 3000f) * 0.5f
                    });
                }

                found.Sort((x, y) => y.Score.CompareTo(x.Score));
                for (int i = 0; i < found.Count; i++)
                    found[i].Round = i;
                candidates.AddRange(found);
            }

            candidates.Sort((x, y) => x.Round != y.Round ? x.Round.CompareTo(y.Round) : y.Score.CompareTo(x.Score));
            return candidates;
        }

        /// <summary>
        /// Spots on the outskirts of landmarks, best first. They may share a chunk with a radio, because small
        /// sectors have few chunks, but the signal zones never overlap.
        /// </summary>
        private List<Candidate> GatherShortcutCandidates(RaidDefinition raid, Vector3 spawn, IReadOnlyList<ExtractSite> standardSites, System.Random rng)
        {
            ILandmarkReservationRegistry reservations = PluginServices.Reservations;
            float reach = Mathf.Max(150f, raid.ShortcutExtract.MaxDistanceFromLandmark);
            float minSeparation = raid.ExtractionZoneRadius * 2f + ShortcutZoneGap;
            float wantedSeparation = Mathf.Max(minSeparation, raid.MinExtractSeparation * 0.5f);
            float minSpawnDistance = raid.MinExtractDistanceFromSpawn * 0.4f;

            List<Candidate> candidates = new List<Candidate>();
            foreach (SectorLocation landmark in _layout.Locations)
            {
                if (!landmark.IsLandmark || (reservations != null && reservations.IsReserved(landmark.Id)))
                    continue;

                float landmarkScore = LandmarkScore(raid, landmark);
                SectorRect bounds = landmark.Bounds;
                if (!landmark.HasBounds)
                    bounds = new SectorRect { MinX = landmark.Position.x, MaxX = landmark.Position.x, MinZ = landmark.Position.z, MaxZ = landmark.Position.z };

                int accepted = 0;
                for (int attempt = 0; attempt < ShortcutAttemptsPerLandmark && accepted < ShortcutCandidatesPerLandmark; attempt++)
                {
                    Vector3 position;
                    if (!_layout.TrySnapToWalkable(RandomPointAround(rng, bounds, reach), true, out position)
                        || !RaidWorldUtil.IsValidSpawnPosition(_sector, position.x, position.z, SpawnInset))
                        continue;

                    float spawnDistance = RaidWorldUtil.FlatDistance(spawn, position);
                    float separation = DistanceToNearest(standardSites, position);
                    float landmarkDistance = bounds.DistanceTo(position.x, position.z);
                    if (landmarkDistance > reach || spawnDistance < minSpawnDistance || separation < minSeparation
                        || !Core.canWalkFromTo(spawn, position))
                        continue;

                    candidates.Add(new Candidate
                    {
                        Position = position,
                        SpawnDistance = spawnDistance,
                        LandmarkId = landmark.Id,
                        Score = landmarkScore
                            + Mathf.Min(separation, wantedSeparation) / wantedSeparation * 1500f
                            + Mathf.Min(spawnDistance, raid.MinExtractDistanceFromSpawn) * 0.3f
                            - landmarkDistance * 0.5f
                    });
                    accepted++;
                }
            }

            // Take turns between landmarks, so one cramped place cannot use up the whole check budget.
            candidates.Sort((x, y) => y.Score.CompareTo(x.Score));
            Dictionary<string, int> taken = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Candidate candidate in candidates)
            {
                int count;
                taken.TryGetValue(candidate.LandmarkId, out count);
                candidate.Round = count / ShortcutSpotsPerRound;
                taken[candidate.LandmarkId] = count + 1;
            }

            candidates.Sort((x, y) => x.Round != y.Round ? x.Round.CompareTo(y.Round) : y.Score.CompareTo(x.Score));
            return candidates;
        }

        /// <summary>Big sites hold the best loot. The boss's own haunts come last, so he keeps one to live in.</summary>
        private static float LandmarkScore(RaidDefinition raid, SectorLocation landmark)
        {
            float score = landmark.Id.StartsWith("big_", StringComparison.OrdinalIgnoreCase) ? 800f : 0f;
            HvtBossConfig boss = raid.HvtBoss;
            if (boss != null && boss.Enabled && boss.PreferredLandmarks != null
                && boss.PreferredLandmarks.Exists(name => string.Equals(name, landmark.Id, StringComparison.OrdinalIgnoreCase)))
                score -= 1000f;
            return score;
        }

        private static Vector3 RandomPointAround(System.Random rng, SectorRect bounds, float reach)
        {
            float gap = RaidWorldUtil.Range(rng, 80f, reach * 0.9f);
            float x = RaidWorldUtil.Range(rng, bounds.MinX, bounds.MaxX);
            float z = RaidWorldUtil.Range(rng, bounds.MinZ, bounds.MaxZ);
            switch (rng.Next(4))
            {
                case 0: return new Vector3(bounds.MinX - gap, 0f, z);
                case 1: return new Vector3(bounds.MaxX + gap, 0f, z);
                case 2: return new Vector3(x, 0f, bounds.MinZ - gap);
                default: return new Vector3(x, 0f, bounds.MaxZ + gap);
            }
        }

        private static string JoinConsumables(ShortcutExtractConfig config, string separator)
        {
            List<string> names = new List<string>();
            if (config.AcceptedConsumables != null)
            {
                foreach (string type in config.AcceptedConsumables)
                {
                    if (!string.IsNullOrEmpty(type))
                        names.Add(type.ToUpperInvariant());
                }
            }

            return string.Join(separator, names.ToArray());
        }

        // ---- Shortcut cost ----

        /// <summary>
        /// Takes one owned consumable from the player and reports which: "flare", "gasoline", or empty when nothing was
        /// spent. Issued recovery gear never counts.
        /// </summary>
        private bool TryConsumeShortcutItem(out string consumedType)
        {
            consumedType = string.Empty;

            // A gamepad pick-up is a copy of an item still in its slot; put it back so spending cannot duplicate it.
            if (PluginServices.InventoryBridge != null)
                PluginServices.InventoryBridge.ResolveCursorHeldItem();

            bool onlyLowGasoline;
            InvItemClass item = FindShortcutItem(out onlyLowGasoline);
            if (item == null)
            {
                RaidWorldUtil.Say(onlyLowGasoline
                    ? "GASOLINE CAN TOO EMPTY (<50%) \u2014 NEED FLARE OR HALF-FULL GAS CAN"
                    : "REQUIRES " + JoinConsumables(_raid.ShortcutExtract, " OR ") + " (NON-ISSUED)");
                return false;
            }

            string type = item.type;
            int before = item.amount;
            try
            {
                // The native call also empties the slot, its icon and the player's hands when the stack runs out.
                item.removeAmount(1);
            }
            catch (Exception ex)
            {
                _diagnostics?.LogError("Extraction: updating the inventory after spending " + type + " failed: " + ex.Message);
                if (item.amount >= before)
                    return false;
                // The unit is already gone; do not leave an empty stack behind.
                if (item.amount <= 0)
                    item.clear();
            }

            _diagnostics?.LogInfo("Extraction: spent 1 " + type + " on the shortcut signal.");
            consumedType = type.ToLowerInvariant();
            return true;
        }

        /// <summary>In the configured order of types; within a type, items that are switched on or in hand go last.</summary>
        private InvItemClass FindShortcutItem(out bool onlyLowGasoline)
        {
            onlyLowGasoline = false;
            Player player = Player.Instance;
            List<string> accepted = _raid.ShortcutExtract.AcceptedConsumables;
            if (player == null || accepted == null)
                return null;

            foreach (string type in accepted)
            {
                InvItemClass inUse = null;
                foreach (Inventory inventory in new[] { player.Inventory, player.Hotbar })
                {
                    if (inventory == null || string.IsNullOrEmpty(type))
                        continue;
                    foreach (InvItemClass item in inventory.getAllItems(type))
                    {
                        if (item.isRecipe || item.amount < 1 || ProvenanceTracker.IsIssued(item))
                            continue;
                        if (IsLowGasoline(item))
                        {
                            onlyLowGasoline = true;
                            continue;
                        }

                        if (!item.activated && !ReferenceEquals(item, player.currentItem))
                            return item;
                        inUse = inUse ?? item;
                    }
                }

                if (inUse != null)
                    return inUse;
            }

            return null;
        }

        /// <summary>Under half full. A negative durability means "not tracked" and counts as full.</summary>
        private static bool IsLowGasoline(InvItemClass item)
        {
            if (!string.Equals(item.type, GasolineType, StringComparison.OrdinalIgnoreCase) || item.durability < 0f)
                return false;
            // Durability runs from 0 to the item's own maximum, not necessarily to 100.
            float full = 100f;
            if (item.baseClass != null)
            {
                if (!item.baseClass.hasDurability)
                    return false;
                if (item.baseClass.maxDurability > 0f)
                    full = item.baseClass.maxDurability;
            }

            return item.durability < full * MinGasolineFraction;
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
            if (_active == null || _raid == null)
                return;

            float radius = _raid.ExtractionAlertRadius;
            if (_active.Info.Kind == ExtractionPointKind.ConditionalShortcut)
                radius *= _raid.ShortcutExtract.AlertRadiusMultiplier;
            Character.alertInArea(_active.Position, radius, true, 1f, false);
        }

        private void StopSignal()
        {
            ExtractSite site = _active;
            bool wasFlare = _activeShortcutItem == FlareType;
            _active = null;
            _activeShortcutItem = string.Empty;

            StopAudio(ref _signalLoop, ref _signalLoopId);
            StopAudio(ref _signalOneShot, ref _signalOneShotId);
            if (site == null)
                return;

            site.Info.IsActiveSignal = false;
            if (site.Beacon != null)
                site.Beacon.SetSignalling(false);
            // Plays out on its own; it is short and marks the end of the signal.
            if (wasFlare)
                RaidWorldUtil.PlayFirstValid(site.Position, 0.7f, "flare_burnout");
        }

        private void StartSignalCues(Vector3 position, bool isShortcut)
        {
            if (!isShortcut)
            {
                RaidWorldUtil.Say("Radio on. Hold position.");
                PlaySignalLoop(position, 0.6f, "radio_revers", "radio_message_01", "radio_01");
            }
            else if (_activeShortcutItem == FlareType)
            {
                RaidWorldUtil.Say("Flare lit. Hold position.");
                PlaySignalOneShot(position, 0.8f, "flare_ignite");
                PlaySignalLoop(position, 0.6f, "flare_loop");
            }
            else
            {
                RaidWorldUtil.Say("Signal lit. Hold position.");
                PlaySignalOneShot(position, 0.8f, "fire_ignite_01");
                PlaySignalLoop(position, 0.6f, "fire_loop_01");
            }
        }

        private void PlaySignalLoop(Vector3 position, float volume, params string[] audioIds)
        {
            StopAudio(ref _signalLoop, ref _signalLoopId);
            _signalLoop = RaidWorldUtil.PlayFirstValid(position, volume, audioIds);
            _signalLoopId = _signalLoop != null ? _signalLoop.audioID : null;
        }

        private void PlaySignalOneShot(Vector3 position, float volume, string audioId)
        {
            StopAudio(ref _signalOneShot, ref _signalOneShotId);
            _signalOneShot = RaidWorldUtil.PlayFirstValid(position, volume, audioId);
            _signalOneShotId = audioId;
        }

        /// <summary>Audio objects are pooled: one that finished may by now be playing somebody else's sound.</summary>
        private static void StopAudio(ref AudioObject audio, ref string audioId)
        {
            AudioObject playing = audio;
            string expectedId = audioId;
            audio = null;
            audioId = null;
            try
            {
                if (playing != null && playing.audioID == expectedId && playing.IsPlaying())
                    playing.Stop(0.4f);
            }
            catch (Exception)
            {
                // The audio pool may already be gone during a scene change.
            }
        }
    }
}
