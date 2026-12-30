using System;
using System.Collections;
using System.Diagnostics;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Darkwood.SaveIsolation;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DarkwoodExtraction.Plugin.Darkwood.World
{
    /// <summary>
    /// Loads the scenes an extraction session uses. Every load is tagged with a generation id;
    /// a routine whose id is no longer current stops without calling anyone back.
    /// </summary>
    public sealed class DarkwoodWorldSession : IWorldSession
    {
        public const string HideoutScene = "med_hideout_04";
        public const string ChapterScene = "chapter1";
        public const string MainMenuScene = "Darkwood";

        private const float HideoutTimeoutSeconds = 25f;
        private const float ChapterTimeoutSeconds = 120f;
        private const float MainMenuTimeoutSeconds = 30f;

        // onFinished() queues a two-frame callback, and activatePlayer() finishes in one delayed by up to 0.5s.
        private const float DeferredFinishGraceSeconds = 1f;
        private const int DeferredFinishGraceFrames = 5;
        private const int HideoutSettleFrames = 5;
        private const int IsolatedProfileId = 2;

        private readonly IDiagnosticsService _diagnostics;
        private readonly MonoBehaviour _runner;
        private readonly Stopwatch _loadWatch = new Stopwatch();
        private readonly Stopwatch _worldGenWatch = new Stopwatch();

        private Coroutine _activeRoutine;
        private string _expectedScene = string.Empty;
        private bool _sceneLoaded;
        private bool _worldGenFinishedSeen;
        private bool _activatePlayerSeen;
        private float _activatedAt;
        private int _activatedFrame;
        private int _worldSeed;
        private string _worldGenFailure;

        public DarkwoodWorldSession(IDiagnosticsService diagnostics, MonoBehaviour runner)
        {
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
            _runner = runner != null ? runner : throw new ArgumentNullException(nameof(runner));
            Active = this;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        /// <summary>The live session, for Harmony patches.</summary>
        internal static DarkwoodWorldSession Active { get; private set; }

        public long CurrentGenerationId { get; private set; }
        public bool UsingFallbackHideout { get; private set; }
        public float LastHideoutLoadSeconds { get; private set; }
        public float LastRaidLoadSeconds { get; private set; }

        /// <summary>The raid being generated. Null for every other load, including the chapter1 fallback hideout.</summary>
        internal RaidDefinition PendingRaid { get; private set; }

        internal int WorldSeed { get { return _worldSeed; } }

        /// <summary>True while this session is itself loading a scene.</summary>
        public bool IsLoading { get; private set; }

        /// <summary>True while waiting for chapter1 world generation started by this session.</summary>
        internal bool IsLoadingChapter
        {
            get { return IsLoading && _expectedScene == ChapterScene; }
        }

        /// <summary>The native game has not given the player control yet.</summary>
        internal bool AwaitsActivation
        {
            get { return !_activatePlayerSeen; }
        }

        private bool DeferredFinishGraceElapsed
        {
            get
            {
                return _activatePlayerSeen
                       && Time.realtimeSinceStartup - _activatedAt >= DeferredFinishGraceSeconds
                       && Time.frameCount - _activatedFrame >= DeferredFinishGraceFrames;
            }
        }

        public void LoadHideout(long generationId, Action onReady, Action<string> onFailed)
        {
            if (!TryBegin(generationId, onFailed))
                return;
            PendingRaid = null;
            UsingFallbackHideout = false;
            _activeRoutine = _runner.StartCoroutine(HideoutRoutine(generationId, onReady, onFailed));
        }

        /// <summary>Loads the chapter1 home directly, for when the preferred hideout loaded but could not be set up.</summary>
        internal void LoadFallbackHideout(long generationId, Action onReady, Action<string> onFailed)
        {
            if (!TryBegin(generationId, onFailed))
                return;
            _activeRoutine = _runner.StartCoroutine(FallbackHideoutRoutine(generationId, onReady, onFailed));
        }

        public void LoadRaid(long generationId, RaidDefinition raid, int worldSeed, Action onReady, Action<string> onFailed)
        {
            if (raid == null)
            {
                onFailed?.Invoke("No raid definition was supplied.");
                return;
            }
            if (!TryBegin(generationId, onFailed))
                return;
            _worldSeed = worldSeed;
            PendingRaid = raid;
            _activeRoutine = _runner.StartCoroutine(RaidRoutine(generationId, raid, onReady, onFailed));
        }

        public void ReturnToMainMenu(Action onComplete)
        {
            StopActiveRoutine();
            PendingRaid = null;
            CurrentGenerationId++;
            _activeRoutine = _runner.StartCoroutine(MainMenuRoutine(CurrentGenerationId, onComplete));
        }

        /// <summary>Invalidates any load in flight without starting another.</summary>
        public void CancelPendingLoad()
        {
            StopActiveRoutine();
            PendingRaid = null;
            _worldGenFailure = null;
            CurrentGenerationId++;
        }

        /// <summary>Makes the raid load in flight fail on its next frame instead of waiting for the timeout.</summary>
        internal void FailWorldGeneration(string reason)
        {
            _worldGenFailure = string.IsNullOrEmpty(reason) ? "Custom world layout failed." : reason;
            PendingRaid = null;
        }

        internal void MarkWorldGenerationStarted()
        {
            _worldGenWatch.Reset();
            _worldGenWatch.Start();
            // Frames rendered since LoadScene used an unpredictable amount of randomness, so seed again here.
            UnityEngine.Random.InitState(_worldSeed);
        }

        internal void MarkWorldGenerationFinished()
        {
            _worldGenFinishedSeen = true;
            _diagnostics.RecordTiming("raid.worldgen", (float)_worldGenWatch.Elapsed.TotalSeconds);
        }

        internal void MarkPlayerActivated()
        {
            if (_activatePlayerSeen)
                return;
            _activatePlayerSeen = true;
            _activatedAt = Time.realtimeSinceStartup;
            _activatedFrame = Time.frameCount;
        }

        /// <summary>Puts Core's static state where a vanilla scene transition would leave it.</summary>
        public static void NormalizeCoreState(bool toMainMenu, bool skipTutorial)
        {
            Time.timeScale = 1f;
            Core.coreStarted = false;
            Core.mainMenu = toMainMenu;
            Core.loadingGame = false;
            Core.loadedGame = false;
            Core.doLoadChapterSave = false;
            Core.skipTutorial = skipTutorial;
            Core.Paused = false;
            Core.EnteringDream = false;
            Core.cantChangeForbidInputs = false;
            // WorldGenerator.activatePlayer() does nothing unless inputs are forbidden when it runs.
            Core.forbidInputs = !toMainMenu;
            if (toMainMenu)
                Core.dontPlayIntroLogos = true;
            else
                AssignIsolatedProfile();
        }

        private static void AssignIsolatedProfile()
        {
            Core.currentProfile = new GameProfile(IsolatedProfileId, true, 1)
            {
                chapter = 1,
                skippedPrologue = true,
                dead = false,
                difficulty = GameProfile.Difficulty.normal
            };
        }

        private IEnumerator HideoutRoutine(long gen, Action onReady, Action<string> onFailed)
        {
            string error;
            if (!TryStartSceneLoad(HideoutScene, out error))
            {
                _diagnostics.LogWarning("[World] " + error + " Falling back to " + ChapterScene + ".");
            }
            else
            {
                var deadline = Time.realtimeSinceStartup + HideoutTimeoutSeconds;
                var ready = false;
                while (!ready && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                    if (!IsCurrent(gen))
                        yield break;
                    ready = IsHideoutSceneReady();
                }

                if (ready)
                {
                    for (var i = 0; i < HideoutSettleFrames; i++)
                        yield return null;
                    if (!IsCurrent(gen))
                        yield break;

                    if (TryRun(PrepareLoadedHideout, out error))
                    {
                        FinishHideout(onReady, onFailed);
                        yield break;
                    }
                    if (!SaveIsolationState.IsHealthy)
                    {
                        // Another scene would not be any safer.
                        Fail(onFailed, error);
                        yield break;
                    }
                }
                else
                {
                    error = "not ready after " + HideoutTimeoutSeconds + "s (" + DescribeReadiness() + ")";
                }

                _diagnostics.LogWarning("[World] " + HideoutScene + " failed: " + error
                                        + ". Falling back to " + ChapterScene + ".");
            }

            var fallback = FallbackHideoutRoutine(gen, onReady, onFailed);
            while (fallback.MoveNext())
                yield return fallback.Current;
        }

        private IEnumerator FallbackHideoutRoutine(long gen, Action onReady, Action<string> onFailed)
        {
            string error;
            PendingRaid = null;
            UsingFallbackHideout = true;
            _worldSeed = unchecked((int)(gen * 7919L) + 17);
            if (!TryStartSceneLoad(ChapterScene, out error))
            {
                Fail(onFailed, "Fallback hideout failed: " + error);
                yield break;
            }

            var fallbackDeadline = Time.realtimeSinceStartup + ChapterTimeoutSeconds;
            while (!IsChapterReady() && Time.realtimeSinceStartup < fallbackDeadline)
            {
                yield return null;
                if (!IsCurrent(gen))
                    yield break;
            }

            if (!IsChapterReady())
            {
                Fail(onFailed, "Fallback hideout timed out (" + DescribeReadiness() + ").");
                yield break;
            }

            FinishHideout(onReady, onFailed);
        }

        private IEnumerator RaidRoutine(long gen, RaidDefinition raid, Action onReady, Action<string> onFailed)
        {
            string error;
            _diagnostics.LogInfo("[World] Generating '" + raid.SectorId + "' with seed " + _worldSeed + ".");
            if (!TryStartSceneLoad(ChapterScene, out error))
            {
                Fail(onFailed, error);
                yield break;
            }

            var deadline = Time.realtimeSinceStartup + ChapterTimeoutSeconds;
            while (!IsChapterReady() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                if (!IsCurrent(gen))
                    yield break;
                if (!string.IsNullOrEmpty(_worldGenFailure))
                {
                    Fail(onFailed, _worldGenFailure);
                    yield break;
                }
            }

            if (!IsChapterReady())
            {
                Fail(onFailed, "World generation timed out (" + DescribeReadiness() + ").");
                yield break;
            }

            // Generation takes long enough for the startup check to have gone stale.
            if (!SaveIsolationPatches.RevalidateLive())
            {
                Fail(onFailed, "Save isolation failed: " + SaveIsolationState.FailureReason);
                yield break;
            }

            PendingRaid = null;
            LastRaidLoadSeconds = StopLoadWatch("raid.load");
            IsLoading = false;
            onReady?.Invoke();
        }

        private IEnumerator MainMenuRoutine(long gen, Action onComplete)
        {
            string error;
            if (!TryStartSceneLoad(MainMenuScene, out error))
                _diagnostics.LogError("[World] " + error);

            var deadline = Time.realtimeSinceStartup + MainMenuTimeoutSeconds;
            while (Time.realtimeSinceStartup < deadline
                   && !(_sceneLoaded && Singleton<MainMenu>.Instance != null))
            {
                yield return null;
                if (!IsCurrent(gen))
                    yield break;
            }

            if (!_sceneLoaded || Singleton<MainMenu>.Instance == null)
                _diagnostics.LogWarning("[World] Main menu was not ready in time.");

            StopLoadWatch("mainmenu.load");
            IsLoading = false;
            onComplete?.Invoke();
        }

        private bool TryBegin(long generationId, Action<string> onFailed)
        {
            if (generationId <= CurrentGenerationId)
            {
                onFailed?.Invoke("Stale session generation " + generationId + " (current " + CurrentGenerationId + ").");
                return false;
            }
            if (!SaveIsolationPatches.RevalidateLive())
            {
                onFailed?.Invoke("Save isolation is not verified.");
                return false;
            }

            StopActiveRoutine();
            CurrentGenerationId = generationId;
            return true;
        }

        private bool TryStartSceneLoad(string scene, out string error)
        {
            error = null;
            _worldGenFailure = null;
            if (!Application.CanStreamedLevelBeLoaded(scene))
            {
                error = "Scene '" + scene + "' is not in this build.";
                return false;
            }

            return TryRun(() =>
            {
                _expectedScene = scene;
                _sceneLoaded = false;
                _worldGenFinishedSeen = false;
                _activatePlayerSeen = false;
                IsLoading = true;
                _loadWatch.Reset();
                _loadWatch.Start();

                PluginServices.InputGate?.ResetForSceneChange();
                NormalizeCoreState(scene == MainMenuScene, true);
                UnityEngine.Random.InitState(_worldSeed);
                SceneManager.LoadScene(scene, LoadSceneMode.Single);
            }, out error);
        }

        /// <summary>Runs after the new scene's Awake calls and before Core.Start copies its serialized flags.</summary>
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!IsLoading || mode != LoadSceneMode.Single || scene.name != _expectedScene)
                return;

            _sceneLoaded = true;
            if (_expectedScene == MainMenuScene)
                return;

            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var core in root.GetComponentsInChildren<Core>(true))
                        DisableDeveloperFlags(core);
                }

                Core.debugMode = false;
                Core.debugKeys = false;
                Core.displayTestMessages = false;
                SaveIsolationState.ApplyWritePolicy(Singleton<SaveManager>.Instance);
            }
            catch (Exception ex)
            {
                _diagnostics.LogError("[World] Scene setup failed for " + scene.name + ": " + ex);
            }
        }

        private static void DisableDeveloperFlags(Core core)
        {
            core._MainMenu = false;
            core.DebugMode = false;
            core.DebugKeys = false;
            core.DisplayTestMessages = false;
            core.TestingDream = false;
            core.KnowAllRecipes = false;
            core.NoStaminaDrain = false;
        }

        private bool IsHideoutSceneReady()
        {
            return _sceneLoaded
                   && Core.coreStarted
                   && Player.Instance != null
                   && Singleton<Controller>.Instance != null
                   && Singleton<UI>.Instance != null
                   && UnityEngine.Object.FindObjectOfType<Workbench>() != null;
        }

        private bool IsChapterReady()
        {
            return _sceneLoaded
                   && _worldGenFinishedSeen
                   && Singleton<WorldGenerator>.Instance != null
                   && Core.worldGenFinished()
                   && Player.Instance != null
                   && DeferredFinishGraceElapsed;
        }

        private void PrepareLoadedHideout()
        {
            // Core.init() swaps in debug profile 4 for scenes without a WorldGenerator.
            AssignIsolatedProfile();
            var saves = Singleton<SaveManager>.Instance;
            if (saves == null)
                throw new InvalidOperationException("SaveManager is missing.");
            SaveIsolationState.ApplyWritePolicy(saves);
            if (!SaveIsolationPatches.RevalidateLive())
                throw new InvalidOperationException("Save isolation failed: " + SaveIsolationState.FailureReason);

            var ui = Singleton<UI>.Instance;
            HideIfPresent(ui.loadingScreen);
            HideIfPresent(ui.blackScreen);
            HideIfPresent(ui.blackScreenTop);
            // A fresh scene shows its empty paper until the UI has started.
            if (ui.journal != null && !ui.journal.opened)
            {
                HideIfPresent(ui.journal.note);
                HideIfPresent(ui.journal.gameObject);
            }

            Time.timeScale = 1f;
        }

        private static void HideIfPresent(GameObject target)
        {
            if (target != null)
                target.SetActive(false);
        }

        private void FinishHideout(Action onReady, Action<string> onFailed)
        {
            if (!SaveIsolationPatches.RevalidateLive())
            {
                Fail(onFailed, "Save isolation failed: " + SaveIsolationState.FailureReason);
                return;
            }

            LastHideoutLoadSeconds = StopLoadWatch(UsingFallbackHideout ? "hideout.load.fallback" : "hideout.load");
            IsLoading = false;
            onReady?.Invoke();
        }

        private void Fail(Action<string> onFailed, string reason)
        {
            PendingRaid = null;
            StopLoadWatch("load.failed");
            IsLoading = false;
            _diagnostics.LogError("[World] " + reason);
            onFailed?.Invoke(reason);
        }

        private float StopLoadWatch(string stage)
        {
            _loadWatch.Stop();
            var seconds = (float)_loadWatch.Elapsed.TotalSeconds;
            _diagnostics.RecordTiming(stage, seconds);
            return seconds;
        }

        private string DescribeReadiness()
        {
            return "scene=" + _sceneLoaded + ", core=" + Core.coreStarted + ", worldGen=" + _worldGenFinishedSeen
                   + ", player=" + (Player.Instance != null) + ", activated=" + _activatePlayerSeen;
        }

        private bool IsCurrent(long generationId)
        {
            return generationId == CurrentGenerationId;
        }

        private void StopActiveRoutine()
        {
            if (_activeRoutine != null)
                _runner.StopCoroutine(_activeRoutine);
            _activeRoutine = null;
            IsLoading = false;
        }

        private static bool TryRun(Action action, out string error)
        {
            try
            {
                action();
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
