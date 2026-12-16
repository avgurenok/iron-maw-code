using System.Threading;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Ties the headlight's intensity to boiler pressure: it always flickers, with a depth read from its
    /// own curve over normalized pressure (nearly steady when full, deep when low), independent of the
    /// zone thresholds. A dead boiler fades to black, reignition fades back in.
    ///
    /// Touches ONLY Light.intensity. VoidWorldLightCorruption on the same GameObject owns Light.color
    /// exclusively; keep the channels separate or the two scripts will race.
    ///
    /// Pressure state is NetworkVariable-backed, so OnZoneChanged fires on every peer and this stays a
    /// plain local MonoBehaviour.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class TrainHeadlightPressureFlicker : MonoBehaviour, IEmissiveLightSource
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainPressureSystem _pressure;

        [Header("Flicker")]
        [Tooltip("Perlin noise drift speed of the flicker.")]
        [SerializeField] private float _flickerFrequency = 5f;
        [Tooltip("Maximum intensity drop below base at flicker depth 1. 0.45 = down to roughly half.")]
        [SerializeField, Range(0f, 1f)] private float _flickerAmplitude = 0.45f;
        [Tooltip("Flicker depth (0..1, multiplies amplitude) by normalized pressure (X: 0 = empty, 1 = max).")]
        [SerializeField] private AnimationCurve _depthByPressure = new(
            new Keyframe(0f, 1f), new Keyframe(0.2f, 0.6f), new Keyframe(0.5f, 0.15f), new Keyframe(1f, 0.04f));

        [Header("Death / Revive")]
        [Tooltip("Seconds to fade the headlight to zero after the boiler dies.")]
        [SerializeField] private float _deathFadeDuration = 3f;
        [Tooltip("Seconds to fade the headlight back in after reignition.")]
        [SerializeField] private float _reviveFadeDuration = 2.5f;

        private Light _light;
        private float _baseIntensity;
        private float _flickerSeed;
        private float _envelope = 1f; // 0 = black (dead boiler), 1 = lit.
        private CancellationTokenSource _fadeCts;
        private bool _subscribed;
        private bool _snapPending;

        /// <summary>
        /// 0..1 multiplier actually applied to Light.intensity this frame (envelope × flicker). The single
        /// source of truth for VoidLightMaterialSync; inferring it from Light.intensity breaks on Awake order.
        /// </summary>
        public float CurrentBrightnessFactor { get; private set; } = 1f;

        private void Awake()
        {
            _light = GetComponent<Light>();
            _baseIntensity = _light.intensity;
            _flickerSeed = Random.Range(0f, 1000f);
        }

        private void OnEnable()
        {
            if (_pressure == null) return;

            _pressure.OnZoneChanged += HandleZoneChanged;
            _subscribed = true;

            // Snap to the current zone without a fade so the scene doesn't open on a dimming light.
            // A client may enable before the NetworkVariables sync (zone still reads Normal); the initial
            // sync fires no OnValueChanged, so re-snap once the pressure system is spawned.
            // Until then stay black: an unspawned system reads its constructor defaults (75 / Normal), which
            // would flash the lamp on a run that starts at zero pressure.
            _snapPending = !_pressure.IsSpawned;
            SnapEnvelopeToZone();
        }

        private void SnapEnvelopeToZone()
        {
            StopFade();
            _envelope = !_snapPending && _pressure.CurrentZone != PressureZone.Dead ? 1f : 0f;
        }

        private void OnDisable()
        {
            if (_subscribed && _pressure != null) _pressure.OnZoneChanged -= HandleZoneChanged;
            _subscribed = false;

            StopFade();
        }

        private void Update()
        {
            if (_snapPending && _pressure != null && _pressure.IsSpawned)
            {
                _snapPending = false;
                SnapEnvelopeToZone();
            }

            float normalized = _pressure != null && _pressure.MaxPressure > 0f
                ? Mathf.Clamp01(_pressure.CurrentPressure / _pressure.MaxPressure)
                : 1f;
            float depth = Mathf.Clamp01(_depthByPressure.Evaluate(normalized));
            float noise = Mathf.PerlinNoise(Time.time * _flickerFrequency, _flickerSeed);
            float flickerFactor = 1f - noise * _flickerAmplitude * depth;

            CurrentBrightnessFactor = _envelope * flickerFactor;
            _light.intensity = _baseIntensity * CurrentBrightnessFactor;
        }

        private void HandleZoneChanged(PressureZone zone)
        {
            // The host seeds the zone inside OnNetworkSpawn: that is the initial state, not a transition.
            if (_snapPending) return;
            if (zone == PressureZone.Dead) FadeEnvelopeAsync(0f, _deathFadeDuration).Forget();
            else if (_envelope < 0.999f) FadeEnvelopeAsync(1f, _reviveFadeDuration).Forget();
        }

        private async UniTaskVoid FadeEnvelopeAsync(float target, float duration)
        {
            StopFade();
            _fadeCts = new CancellationTokenSource();
            CancellationToken token = _fadeCts.Token;

            float start = _envelope;
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                if (token.IsCancellationRequested) return;

                _envelope = Mathf.Lerp(start, target, Mathf.Clamp01(elapsed / duration));
                await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
            }

            if (token.IsCancellationRequested) return;
            _envelope = target;
        }

        private void StopFade()
        {
            _fadeCts?.Cancel();
            _fadeCts?.Dispose();
            _fadeCts = null;
        }
    }
}
