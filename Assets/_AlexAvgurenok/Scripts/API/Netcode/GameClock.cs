using Unity.Scripting.LifecycleManagement;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Game clock: Time.timeScale plus a server time that respects it.
    ///
    /// NGO advances NetworkManager.ServerTime with unscaled time, so ServerTime timers (station dwell, legs,
    /// Persecutor phases) ignore Time.timeScale. They need ServerNow(): ServerTime stretched by the current scale,
    /// which equals ServerTime at scale 1.
    ///
    /// Only ApplyScale sets the scale (Bootstrapper, every frame, from DevLaunchSettingsSO.TimeScale). Without a running
    /// network the anchor is zero, so host and clients with the same asset agree. Changing scale mid-session re-anchors
    /// without a jump, but anchors are per machine and clients may drift by a fraction of a second. Dev only, acceptable.
    /// </summary>
    public static partial class GameClock
    {
        // Above the default 1/3 s: at x32 and 30 FPS a frame is ~1 game second, and a 0.333 cap would silently
        // limit speed-up to ~x10. Dividing by 30 keeps the speed-up holding down to 30 FPS.
        private const float DEFAULT_MAX_DELTA_TIME = 1f / 3f;
        private const float MIN_HELD_FPS = 30f;

        [AutoStaticsCleanup]
        private static float _scale = 1f;
        [AutoStaticsCleanup]
        private static double _anchorServer;
        [AutoStaticsCleanup]
        private static double _anchorGame;

        public static float Scale => _scale;

        /// <summary>Cheat scale (TimeCheats) over DevLaunchSettingsSO.TimeScale; 0 = no override. Local only.</summary>
        [AutoStaticsCleanup]
        public static float CheatScaleOverride { get; set; }

        public static void ApplyScale(float scale)
        {
            NetworkManager nm = NetworkManager.Singleton;
            bool running = nm != null && nm.IsListening;

            if (!running)
            {
                _anchorServer = 0d;
                _anchorGame = 0d;
            }

            if (Mathf.Approximately(scale, _scale) && Mathf.Approximately(Time.timeScale, scale)) return;

            if (running)
            {
                double server = nm.ServerTime.Time;
                _anchorGame += (server - _anchorServer) * _scale;
                _anchorServer = server;
            }

            _scale = scale;
            Time.timeScale = scale;
            Time.maximumDeltaTime = Mathf.Max(DEFAULT_MAX_DELTA_TIME, scale / MIN_HELD_FPS);
        }

        /// <summary>Server time in game seconds. Without a network, Time.timeAsDouble (already scaled).</summary>
        public static double ServerNow(NetworkManager nm)
        {
            if (nm == null || !nm.IsListening) return Time.timeAsDouble;
            return _anchorGame + (nm.ServerTime.Time - _anchorServer) * _scale;
        }
    }
}
