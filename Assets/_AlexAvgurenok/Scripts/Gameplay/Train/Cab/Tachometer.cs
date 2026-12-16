using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cab speedometer. Sits on the needle mesh itself; its model pose is mid-scale and needle angles are relative to it.
    /// Polls CurrentSpeed every frame (already smoothed on host and client) and adds ride vibration that grows with speed.
    /// </summary>
    public class Tachometer : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("Empty: found in parents or via the registry.")]
        [SerializeField] private TrainAuthority _trainAuthority;

        [Header("Needle")]
        [SerializeField] private GaugeNeedle _needle = new();

        [Header("Scale")]
        [Tooltip("Speed (m/s) at the end of the scale. 0 uses TrainAuthority.MaxSpeed.")]
        [SerializeField, Min(0f)] private float _maxSpeedOverride;

        [Header("Ride Vibration")]
        [Tooltip("Vibration amplitude (degrees) at full speed.")]
        [SerializeField, Range(0f, 5f)] private float _vibrationAmplitude = 0.8f;
        [Tooltip("Vibration frequency, Hz.")]
        [SerializeField, Range(1f, 30f)] private float _vibrationFrequency = 11f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _authoritySubscription;
        private float _noiseSeed;

        private void Awake()
        {
            _needle.Bind(transform, 0f);
            _noiseSeed = UnityEngine.Random.value * 100f;
        }

        private void Start()
        {
            if (_trainAuthority == null) _trainAuthority = GetComponentInParent<TrainAuthority>();
            if (_trainAuthority != null) return;

            // Registry instead of FindAnyObjectByType, which scans the whole scene and hitches.
            _authoritySubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _trainAuthority = train; return () => _trainAuthority = null; });
        }

        private void OnDestroy() => _authoritySubscription?.Dispose();

        private void Update()
        {
            // NetworkVariables aren't synced before spawn, so CurrentSpeed is wrong; keep the needle at zero.
            float speed = _trainAuthority != null && _trainAuthority.IsSpawned
                ? Mathf.Max(0f, _trainAuthority.CurrentSpeed)
                : 0f;

            float fraction = speed / MaxSpeed();
            _needle.Tick(fraction, Vibration(fraction), Time.deltaTime);
        }

        private float MaxSpeed()
        {
            if (_maxSpeedOverride > 0f) return _maxSpeedOverride;
            return _trainAuthority != null ? Mathf.Max(0.01f, _trainAuthority.MaxSpeed) : 1f;
        }

        // Perlin rather than sine: a sine reads as a metronome, noise reads as shaking.
        private float Vibration(float fraction)
        {
            if (_vibrationAmplitude <= 0f || fraction <= 0f) return 0f;
            float noise = Mathf.PerlinNoise(_noiseSeed, Time.time * _vibrationFrequency) * 2f - 1f;
            return noise * _vibrationAmplitude * Mathf.Clamp01(fraction);
        }
    }
}
