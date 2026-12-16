using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local-machine hunter threat against the LOCAL prey: a TrailHunter reports its body each frame while within its
    /// heartbeat range. <see cref="Intensity"/> (0.4 at the range edge, 1 at contact, sqrt: strong early) races the shared
    /// heartbeat and vignette via <see cref="ThreatHeartbeat"/>. Ticked by PlayerHealth (local owner).
    /// </summary>
    public static partial class HunterThreat
    {
        private const float ReportTimeout = 0.15f;
        private const float NearDistance = 1f;
        private const float MinActiveIntensity = 0.4f; // audible from the very edge of the range
        private const float RiseSpeed = 1.5f;
        private const float DecaySeconds = 1.5f; // e-folding time once the hunter is gone or out of range

        [AutoStaticsCleanup] private static float _reportedAt = -999f;
        [AutoStaticsCleanup] private static Vector3 _source;
        [AutoStaticsCleanup] private static float _farDistance = 35f;
        [AutoStaticsCleanup] private static float _intensity;

        public static bool IsActive => Time.time - _reportedAt <= ReportTimeout;
        public static float Intensity => _intensity;

        public static void Report(Vector3 hunterBody, float heartbeatRange)
        {
            _source = hunterBody;
            _farDistance = Mathf.Max(NearDistance + 1f, heartbeatRange);
            _reportedAt = Time.time;
        }

        /// <summary>Once per frame, by the local owner.</summary>
        public static void Tick(Vector3 listener, float dt)
        {
            if (IsActive)
            {
                float near = Mathf.InverseLerp(_farDistance, NearDistance, Vector3.Distance(listener, _source));
                _intensity = Mathf.MoveTowards(_intensity, Mathf.Lerp(MinActiveIntensity, 1f, Mathf.Sqrt(near)), RiseSpeed * dt);
            }
            else
            {
                _intensity *= Mathf.Exp(-dt / DecaySeconds);
                if (_intensity < 0.01f) _intensity = 0f;
            }
        }
    }
}
