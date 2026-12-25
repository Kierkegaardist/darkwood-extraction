using System;
using DarkwoodExtraction.Domain.Contracts;
using DarkwoodExtraction.Domain.Raids;
using DarkwoodExtraction.Plugin.Raid;
using DarkwoodExtraction.Plugin.Runtime;
using UnityEngine;

namespace DarkwoodExtraction.Plugin.Nightfall
{
    using Controller = global::Controller;

    /// <summary>
    /// Owns raid time. Darkwood's own clock is stopped and driven minute by minute from the raid timer, because
    /// Controller.refreshTime only reacts to exact minutes: dusk, night lighting and night music would be missed by a jump.
    /// </summary>
    public sealed class RaidClock : IRaidClock
    {
        private const float NightSecondsPerMinute = 2f;

        // Native 1360 starts the "end of night" music and 1440 rolls into morning; the raid stays in deep night.
        private const int LatestNightMinute = 1340;

        // A minute whose full refresh keeps failing falls back to a lighting-only refresh, so night always comes.
        private const float RefreshRetrySeconds = 0.5f;
        private const int MaxRefreshAttempts = 5;

        private readonly IDiagnosticsService _diagnostics;

        private RaidDefinition _raid;
        private long _sessionId;
        private bool _running;
        private bool _applying;
        private bool _previousDoUpdateTime;
        private int _startMinute;
        private int _nightMinute;

        /// <summary>The last minute Darkwood accepted; never ahead of the native lighting.</summary>
        private int _currentMinute;
        private bool _nightApplied;
        private int _failedAttempts;
        private float _retryAtSeconds;
        private bool _twilightCue;
        private bool _amberCue;
        private bool _finalCue;
        private bool _refreshFailureLogged;

        public RaidClock(IDiagnosticsService diagnostics)
        {
            _diagnostics = diagnostics;
        }

        public float ElapsedSeconds { get; private set; }
        public LightPhase CurrentLightPhase { get; private set; }

        public float RemainingDaylightSeconds
        {
            get { return _raid == null ? 0f : Mathf.Max(0f, _raid.DaylightDurationSeconds - ElapsedSeconds); }
        }

        public float ElapsedNightSeconds
        {
            get { return _raid == null ? 0f : Mathf.Max(0f, ElapsedSeconds - _raid.DaylightDurationSeconds); }
        }

        public void StartRaidClock(long sessionGenerationId, RaidDefinition raid)
        {
            Stop();
            ElapsedSeconds = 0f;
            CurrentLightPhase = LightPhase.Day;
            _twilightCue = false;
            _amberCue = false;
            _finalCue = false;
            _refreshFailureLogged = false;
            _nightApplied = false;
            _failedAttempts = 0;
            _retryAtSeconds = 0f;

            Controller controller = Controller.Instance;
            if (raid == null || controller == null)
            {
                _diagnostics?.LogError("Raid clock: cannot start without a raid definition and a Controller.");
                return;
            }

            _raid = raid;
            _sessionId = sessionGenerationId;

            // Controller.nightTime is what refreshTime compares against, so it wins over the configured minute.
            _nightMinute = (int)controller.nightTime;
            if (_nightMinute != raid.NativeNightMinute)
                _diagnostics?.LogInfo("Raid clock: native night is minute " + _nightMinute + ", config says " + raid.NativeNightMinute + "; using the native value.");

            // dayTime - 1 to dayTime + 1 run the new-day logic (autosave, night cleanup, black screen), so start after it.
            _startMinute = Mathf.Max(raid.NativeDayStartMinute, (int)controller.dayTime + 2);
            if (_startMinute >= _nightMinute)
                _startMinute = _nightMinute - 1;
            _currentMinute = _startMinute;

            _previousDoUpdateTime = controller.DoUpdateTime;
            controller.DoUpdateTime = false;
            ApplyMinute(controller, _startMinute, false);
            _running = true;
        }

        public void Tick(long sessionGenerationId, float deltaTime)
        {
            if (!_running || sessionGenerationId != _sessionId || deltaTime <= 0f)
                return;

            ElapsedSeconds += deltaTime;
            SyncNativeClock();
            UpdateCues();
        }

        public void OnNativeRefreshTime(int nativeCurrentTime, int nativeNightTime)
        {
            if (!_running || _applying || nativeCurrentTime == _currentMinute)
                return;

            // Something else moved the native clock (time skip, day skip). The raid timer stays in charge.
            Controller controller = Controller.Instance;
            if (controller == null)
                return;
            controller.DoUpdateTime = false;
            ApplyMinute(controller, _currentMinute, false);
        }

        public void Stop()
        {
            if (_running)
            {
                Controller controller = Controller.Instance;
                if (controller != null)
                    controller.DoUpdateTime = _previousDoUpdateTime;
            }

            // Elapsed values stay readable for the debrief until the next StartRaidClock.
            _running = false;
        }

        private void SyncNativeClock()
        {
            Controller controller = Controller.Instance;
            if (controller == null)
                return;

            // Several native systems (death, status effects, scripted events) switch the clock back on.
            if (controller.DoUpdateTime)
                controller.DoUpdateTime = false;

            if (ElapsedSeconds < _retryAtSeconds)
                return;

            if (RemainingDaylightSeconds > 0f)
            {
                float progress = ElapsedSeconds / _raid.DaylightDurationSeconds;
                int target = Mathf.Min(_nightMinute - 1, _startMinute + (int)((_nightMinute - _startMinute) * progress));
                StepDaylightTo(controller, target);
                return;
            }

            if (!_nightApplied)
            {
                // The exact night minute with full logic: ambient colours, onNightStart, night scenario, music.
                if (StepDaylightTo(controller, _nightMinute - 1))
                    _nightApplied = ApplyMinute(controller, _nightMinute, true);
                return;
            }

            // Past nightfall only lighting and the clock face advance. Full refreshes would run
            // Darkwood's hideout night events on top of the raid's own threat director.
            int latest = Mathf.Max(_nightMinute, LatestNightMinute);
            int nightTarget = Mathf.Min(latest, _nightMinute + (int)(ElapsedNightSeconds / NightSecondsPerMinute));
            if (nightTarget > _currentMinute)
                ApplyMinute(controller, nightTarget, false);
        }

        /// <summary>False when a minute failed; the next sync resumes at that minute.</summary>
        private bool StepDaylightTo(Controller controller, int target)
        {
            while (_currentMinute < target)
            {
                if (!ApplyMinute(controller, _currentMinute + 1, true))
                    return false;
            }

            return true;
        }

        /// <summary>Moves the native clock. The minute only counts as reached once Darkwood's refresh has completed.</summary>
        private bool ApplyMinute(Controller controller, int minute, bool runLogic)
        {
            _applying = true;
            try
            {
                controller.CurrentTime = minute;
                bool fallback = runLogic && _failedAttempts >= MaxRefreshAttempts;
                if (runLogic && !fallback)
                    controller.refreshTime(false);
                else
                    controller.refreshTimeNoLogic();

                _currentMinute = minute;
                // After a fallback the next minute gets a single full try, so a lasting fault cannot stall the clock.
                _failedAttempts = fallback ? MaxRefreshAttempts - 1 : 0;
                return true;
            }
            catch (Exception ex)
            {
                if (!_refreshFailureLogged)
                    _diagnostics?.LogWarning("Raid clock: native refresh at minute " + minute + " failed: " + ex.Message);
                _refreshFailureLogged = true;
                _failedAttempts++;
                _retryAtSeconds = ElapsedSeconds + RefreshRetrySeconds;
                return false;
            }
            finally
            {
                _applying = false;
            }
        }

        private void UpdateCues()
        {
            float remaining = RemainingDaylightSeconds;
            if (!_twilightCue && remaining <= _raid.TwilightWarningSeconds)
            {
                _twilightCue = true;
                SetPhase(LightPhase.Twilight);
                RaidWorldUtil.Say("The light is going. Five minutes, maybe.");
            }

            if (!_amberCue && remaining <= _raid.AmberWarningSeconds)
            {
                _amberCue = true;
                RaidWorldUtil.Say("The light has gone amber. I should head for a radio.");
            }

            if (!_finalCue && remaining <= _raid.FinalWarningSeconds)
            {
                _finalCue = true;
                RaidWorldUtil.Say("My watch is ticking down. One minute of light.");
                Vector3 position;
                if (RaidWorldUtil.TryGetPlayerPosition(out position))
                    RaidWorldUtil.PlayFirstValid(position, 0.8f, "endOfNight_pre");
            }

            if (_nightApplied && CurrentLightPhase != LightPhase.Night)
            {
                SetPhase(LightPhase.Night);
                RaidWorldUtil.Say("Night. They are awake.");
            }
        }

        private void SetPhase(LightPhase phase)
        {
            CurrentLightPhase = phase;
            _diagnostics?.LogInfo("Raid clock: " + phase + " at " + (int)ElapsedSeconds + "s.");
            if (PluginServices.Coordinator != null)
                PluginServices.Coordinator.NotifyLightPhaseChanged(_sessionId, phase);
        }
    }
}
