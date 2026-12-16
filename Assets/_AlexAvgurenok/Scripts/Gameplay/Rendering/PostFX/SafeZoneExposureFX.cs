using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Slight exposure lift while the LOCAL player is in the Safe proximity tier near the train. Fades out over
    /// a band ending at the Warning tier start (TrainProximityConfig.Tiers[0].MinDistance; Safe is the implicit tier below it), so Warning and beyond
    /// keep the profile look untouched. Only ExposureEvDelta is non-neutral. Owner only; ghosts are skipped by the
    /// compositor (not an IGhostVolumeEffectSource).
    /// </summary>
    [DefaultExecutionOrder(130)]
    public class SafeZoneExposureFX : MonoBehaviour, IGlobalVolumeEffectSource
    {
        private const float FallbackWarnStart = 50f;

        [Tooltip("EV added at full strength (deep inside the Safe tier).")]
        [SerializeField, Range(0f, 1.5f)] private float _safeExposureEv = 0.5f;
        [Tooltip("The lift fades out over this many meters before the Warning tier start.")]
        [SerializeField, Min(0.1f)] private float _fadeBandMeters = 8f;
        [Tooltip("Max change of the delta, EV per second (no pop on tier crossings).")]
        [SerializeField, Min(0.01f)] private float _evPerSecond = 0.5f;

        /// <summary>Live override of the Safe EV for render.safeev (null = serialized value). Reset on every Play enter.</summary>
        [NoAutoStaticsCleanup] public static float? EvOverride;
        /// <summary>The registered local instance, for the cheat readout.</summary>
        [NoAutoStaticsCleanup] public static SafeZoneExposureFX Local;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            EvOverride = null;
            Local = null;
        }

        public float ExposureEvDelta { get; private set; }
        public float LensDistortionDelta => 0f;
        public float TemperatureDelta => 0f;
        public float TintDelta => 0f;
        public float SaturationDelta => 0f;
        public float ContrastDelta => 0f;
        public float FogAttenuationMultiplier => 1f;

        public float LastDistance { get; private set; }

        private PlayerComponentsContainer _player;
        private GlobalVolumeCompositor _compositor;
        private bool _registered;


        private void Update()
        {
            if (!ResolveLocal())
            {
                ExposureEvDelta = 0f;
                return;
            }

            float target = 0f;
            bool alive = _player.Health == null || !_player.Health.IsDead;
            if (alive && _player.TrainProximity != null)
            {
                float warn = WarnStart();
                float d = _player.TrainProximity.DistanceMeters;
                LastDistance = d;
                float ev = EvOverride ?? _safeExposureEv;
                target = ev * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(warn - _fadeBandMeters, warn, d)));
            }
            ExposureEvDelta = Mathf.MoveTowards(ExposureEvDelta, target, _evPerSecond * Time.unscaledDeltaTime);
        }

        private float WarnStart()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                && registry.TryGetFirst(out ITrainProximityService svc) && svc.Config != null && svc.Config.Tiers.Count > 0)
                return svc.Config.Tiers[0].MinDistance;
            return FallbackWarnStart;
        }

        private void OnDisable() => Teardown();
        private void OnDestroy() => Teardown();

        private bool ResolveLocal()
        {
            if (_player == null) _player = PlayerComponentsContainer.Of(this);
            if (_player == null || !_player.IsSpawned || !_player.IsOwner || !_player.IsLocalPlayer) return false;

            if (_compositor == null) _compositor = _player.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (!_registered && _compositor != null)
            {
                _compositor.Register(this);
                _registered = true;
                Local = this;
            }
            return true;
        }

        private void Teardown()
        {
            if (_registered && _compositor != null) _compositor.Unregister(this);
            _registered = false;
            if (Local == this) Local = null;
            ExposureEvDelta = 0f;
        }
    }
}
