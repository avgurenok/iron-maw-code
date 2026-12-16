using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local-machine owl threat against the LOCAL player: an owl diving at us reports its body position every frame;
    /// the HUD arc reads it live (never a snapshot) and <see cref="Intensity"/> drives the heartbeat and its vignette.
    /// Intensity rises fast with closeness and decays slowly after the strike. Ticked by PlayerHealth (local owner).
    /// </summary>
    public static partial class OwlThreat
    {
        private const float ReportTimeout = 0.15f;
        private const float FarDistance = 45f;
        private const float NearDistance = 3f;
        private const float MinActiveIntensity = 0.6f;
        private const float RiseSpeed = 3f;
        private const float DecaySeconds = 2.5f; // e-folding time of the after-strike calm-down

        [AutoStaticsCleanup] private static float _reportedAt = -999f;
        [AutoStaticsCleanup] private static Vector3 _source;
        [AutoStaticsCleanup] private static float _intensity;

        /// <summary>An owl is diving at the local player right now.</summary>
        public static bool IsActive => Time.time - _reportedAt <= ReportTimeout;

        /// <summary>Last reported owl body position (world).</summary>
        public static Vector3 Source => _source;

        /// <summary>0..1 heart rate boost: closeness during an attack, slowly fading after it.</summary>
        public static float Intensity => _intensity;

        public static void Report(Vector3 owlBody)
        {
            _source = owlBody;
            _reportedAt = Time.time;
        }

        /// <summary>Once per frame, by the local HUD.</summary>
        public static void Tick(Vector3 listener, float dt)
        {
            if (IsActive)
            {
                float near = Mathf.InverseLerp(FarDistance, NearDistance, Vector3.Distance(listener, _source));
                float target = Mathf.Lerp(MinActiveIntensity, 1f, near * near);
                _intensity = Mathf.MoveTowards(_intensity, target, RiseSpeed * dt);
            }
            else
            {
                _intensity *= Mathf.Exp(-dt / DecaySeconds);
                if (_intensity < 0.01f) _intensity = 0f;
            }
        }
    }
}
