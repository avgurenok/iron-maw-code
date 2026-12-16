using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local-only station music. Arrival schedules one random Music Pool track 8-40 s later (first arrival always,
    /// later ones only 6-9 min after the previous track ended); departure always fades it out slowly.
    /// Run start (loading screen end -> Playing, also after a restart) counts as an arrival when the train is at a station.
    /// Driven by the replicated StationPhase, so every machine (host and clients) runs it on its own.
    /// </summary>
    [Serializable]
    public sealed class StationMusicScheduler
    {
        [SerializeField, Min(0f)] private float _minCooldownSeconds = 360f;
        [SerializeField, Min(0f)] private float _maxCooldownSeconds = 540f;

        [Tooltip("Run start at a station: the first track waits this long so the player can settle in.")]
        [SerializeField, Min(0f)] private float _runStartDelaySeconds = 40f;

        [Tooltip("Arrival with the cooldown over: the track starts after a random delay in this range.")]
        [SerializeField, Min(0f)] private float _minArrivalDelaySeconds = 8f;
        [SerializeField, Min(0f)] private float _maxArrivalDelaySeconds = 40f;

        [Tooltip("Departure fade-out length.")]
        [SerializeField, Min(0f)] private float _departureFadeSeconds = 10f;

        private const float LoadingRetrySeconds = 3f;

        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private readonly Lazy<IGameStateReadService> _gameState = new(() => ServiceLocator.Resolve<IGameStateReadService>());

        private Func<StationPhase> _currentPhase;
        private GameState _lastState;
        private bool _hasPlayed;
        private bool _playing;
        private float _trackEnd;   // unscaled time the last track ended (or will end)
        private float _cooldown;
        private float _pendingStartAt = -1f; // unscaled time of the delayed run-start track, -1 = none

        public void Bind(Func<StationPhase> currentPhase)
        {
            _currentPhase = currentPhase;
            _lastState = _gameState.Value.CurrentState;
            _gameState.Value.OnGameStateChanged += HandleGameState;
        }

        public void Unbind()
        {
            if (_currentPhase == null) return;
            _currentPhase = null;
            if (_gameState.IsValueCreated) _gameState.Value.OnGameStateChanged -= HandleGameState;
            Reset();
        }

        // Loading screen end (first start comes from MainMenu, restart from Loading) is a run start; leaving the pause menu is not.
        private void HandleGameState(GameState state)
        {
            GameState previous = _lastState;
            _lastState = state;
            if (state != GameState.Playing || previous is GameState.Playing or GameState.PauseMenu || _currentPhase == null) return;

            Reset();
            if (_currentPhase() != StationPhase.Cruising) _pendingStartAt = Time.unscaledTime + _runStartDelaySeconds;
        }

        /// <summary>Every frame on every machine: fires a delayed track (run start, or cooldown ending at a station).</summary>
        public void Tick()
        {
            if (_pendingStartAt < 0f || Time.unscaledTime < _pendingStartAt) return;
            _pendingStartAt = -1f;
            TryPlay();
        }

        public void HandlePhase(StationPhase phase)
        {
            switch (phase)
            {
                case StationPhase.Arriving: ScheduleArrival(); break;
                // Fade starts as the exit gate opens, so the track is gone by the time the leg begins.
                case StationPhase.Departing:
                case StationPhase.Cruising: _pendingStartAt = -1f; Stop(_departureFadeSeconds); break;
            }
        }

        public void Stop() => Stop(-1f);

        // fadeSeconds < 0: the default short fade.
        private void Stop(float fadeSeconds)
        {
            if (!_playing) return;
            _playing = false;
            _trackEnd = Mathf.Min(_trackEnd, Time.unscaledTime);
            if (fadeSeconds < 0f) _audio.Value.FadeOutMusic();
            else _audio.Value.FadeOutMusic(fadeSeconds);
        }

        // Ready now -> random delay; still on cooldown -> TryPlay defers to the cooldown end.
        private void ScheduleArrival()
        {
            float now = Time.unscaledTime;
            if (_playing && now < _trackEnd) return;
            if (_hasPlayed && now < _trackEnd + _cooldown) { TryPlay(); return; }

            float delay = UnityEngine.Random.Range(_minArrivalDelaySeconds, Mathf.Max(_minArrivalDelaySeconds, _maxArrivalDelaySeconds));
            _pendingStartAt = now + delay;
            Debug.Log($"[StationMusic] Arrival: track in {delay:F0} s.");
        }

        public void Reset()
        {
            _pendingStartAt = -1f;
            Stop();
            _hasPlayed = false;
        }

        private void TryPlay()
        {
            float now = Time.unscaledTime;
            if (_playing && now < _trackEnd) return;
            if (_hasPlayed && now < _trackEnd + _cooldown)
            {
                // Still at the station when the cooldown runs out: play then (Cruising cancels it).
                _pendingStartAt = _trackEnd + _cooldown;
                Debug.Log($"[StationMusic] Deferred: cooldown, {_pendingStartAt - now:F0} s left " +
                          $"(last track ended {now - _trackEnd:F0} s ago, cooldown {_cooldown:F0} s).");
                return;
            }

            float length = _audio.Value.PlayRandomPoolMusic();
            if (length <= 0f)
            {
                // The Addressable track is still downloading: try again shortly (departure cancels it).
                if (_audio.Value.IsPoolMusicLoading) _pendingStartAt = now + LoadingRetrySeconds;
                return;
            }
            Debug.Log($"[StationMusic] Playing a {length:F0} s track.");

            _hasPlayed = true;
            _playing = true;
            _trackEnd = now + length;
            _cooldown = UnityEngine.Random.Range(_minCooldownSeconds, Mathf.Max(_minCooldownSeconds, _maxCooldownSeconds));
        }
    }
}
