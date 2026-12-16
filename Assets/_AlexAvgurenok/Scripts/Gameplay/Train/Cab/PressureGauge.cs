using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cab "thermometer": the boiler pressure dial showing CurrentPressure. Jitters when the boiler is dying
    /// or pinned past the scale with the relief valve open. Presentation only: reads server NetworkVariables
    /// and prefab constants, so it behaves the same on host and clients.
    /// </summary>
    public class PressureGauge : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Empty: found in parents or via the registry.")]
        [SerializeField] private TrainPressureSystem _pressureSystem;

        [Header("Needle")]
        [SerializeField] private GaugeNeedle _needle = new();

        [Header("Critical Zone Jitter")]
        [Tooltip("Pressure below which the needle shakes (boiler dying).")]
        [SerializeField] private float _jitterThreshold = 30f;
        [Tooltip("Jitter amplitude (degrees) near zero; fades out toward the threshold.")]
        [SerializeField, Range(0f, 10f)] private float _jitterAmplitude = 3f;
        [Tooltip("Jitter frequency, Hz.")]
        [SerializeField, Range(0.2f, 20f)] private float _jitterFrequency = 1.6f;

        [Header("Overheat")]
        [Tooltip("Jitter amplitude (degrees) at the stop while the relief valve is open.")]
        [SerializeField, Range(0f, 5f)] private float _overheatJitterAmplitude = 1.2f;
        [SerializeField, Range(1f, 30f)] private float _overheatJitterFrequency = 14f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _pressureSystemSubscription;
        private float _noiseSeed;
        private bool _snapped;

        private void Awake()
        {
            _needle.Bind(transform, 0f);
            _noiseSeed = UnityEngine.Random.value * 100f;
        }

        private void Start()
        {
            if (_pressureSystem == null) _pressureSystem = GetComponentInParent<TrainPressureSystem>();
            if (_pressureSystem != null) return;

            // Subscribe (not TryGetFirst) resolves regardless of whether the pressure system has spawned yet.
            _pressureSystemSubscription = _registry.Value.Slot<TrainPressureSystem>().Bind(pressure =>
            {
                _pressureSystem = pressure;
                _snapped = false;
                return () => _pressureSystem = null;
            });
        }

        private void OnDestroy() => _pressureSystemSubscription?.Dispose();

        private void Update()
        {
            if (_pressureSystem == null || !_pressureSystem.IsSpawned) return;

            float pressure = _pressureSystem.CurrentPressure;
            float fraction = pressure / Mathf.Max(0.01f, _pressureSystem.MaxPressure);

            // Snap on the first valid frame so late joiners don't watch the needle wind up from zero.
            if (!_snapped)
            {
                _needle.Snap(fraction);
                _snapped = true;
                return;
            }

            _needle.Tick(fraction, Jitter(pressure), Time.deltaTime);
        }

        private float Jitter(float pressure)
        {
            if (_pressureSystem.IsReliefValveOpen)
                return Noise(_overheatJitterFrequency) * _overheatJitterAmplitude;

            // A dead boiler doesn't shake; the needle just rests at zero.
            if (pressure <= 0f || pressure >= _jitterThreshold) return 0f;

            float severity = 1f - pressure / _jitterThreshold;
            return Noise(_jitterFrequency) * _jitterAmplitude * severity;
        }

        private float Noise(float frequency) =>
            Mathf.PerlinNoise(_noiseSeed, Time.time * frequency) * 2f - 1f;
    }
}
