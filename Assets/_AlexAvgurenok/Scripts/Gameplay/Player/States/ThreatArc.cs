using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local-machine feed for the HUD threat arc (<see cref="ThreatArcIndicator"/>). Any threat aimed at the LOCAL
    /// player calls <see cref="Report"/> every frame it should be shown; the arc fades out once reports stop.
    /// Among reports within the same frame the highest priority wins (ties: latest).
    /// </summary>
    public static partial class ThreatArc
    {
        private const float ReportTimeout = 0.15f;

        [AutoStaticsCleanup] private static float _reportedAt = -999f;
        [AutoStaticsCleanup] private static int _reportedFrame = -1;
        [AutoStaticsCleanup] private static int _priority;
        [AutoStaticsCleanup] private static Vector3 _source;
        [AutoStaticsCleanup] private static float _strength = 1f;

        public static bool IsActive => Time.time - _reportedAt <= ReportTimeout;

        /// <summary>World position the arc points at (bearing on the ground plane).</summary>
        public static Vector3 Source => _source;

        /// <summary>0..1 arc opacity multiplier.</summary>
        public static float Strength => _strength;

        /// <param name="source">Threat body position, live.</param>
        /// <param name="priority">Higher wins when several threats report in one frame.</param>
        /// <param name="strength">0..1 arc opacity.</param>
        public static void Report(Vector3 source, int priority = 0, float strength = 1f)
        {
            int frame = Time.frameCount;
            if (frame == _reportedFrame && priority < _priority) return;
            _reportedFrame = frame;
            _reportedAt = Time.time;
            _priority = priority;
            _source = source;
            _strength = Mathf.Clamp01(strength);
        }
    }
}
