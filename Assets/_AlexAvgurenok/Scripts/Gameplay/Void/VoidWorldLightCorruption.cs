using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Degrades a physical Light's color toward a corrupted red as the void approaches — for
    /// any light with an actual world position (locomotive headlight, hand lamps). Measures
    /// its OWN distance to VoidHorizon.WorldPosition every frame off nothing but
    /// transform.position, so it works identically whether the light is held, mid-throw, or
    /// sitting abandoned on the floor — no ownership state, no player lookup at all. 🕯️
    ///
    /// Tints Light.color directly (NOT colorTemperature) — Kelvin follows the physical
    /// blackbody curve, where a low value like 1500K reads as warm yellow-orange (candlelight),
    /// never a clean red. A direct color tint has no such physical constraint, so _corruptedColor
    /// can be set to whatever red the art direction actually wants.
    ///
    /// VoidHorizon reference is resolved via RuntimeRegistry subscription, not a scene-wired
    /// field — lamps exist before the void spawns (session start), so each must pick the
    /// horizon up the moment it appears rather than requiring manual wiring per instance.
    ///
    /// Every instance flickers on its OWN randomized frequency/amplitude/phase (seeded from
    /// GetInstanceID, deterministic across runs) — identical flicker across lights would read
    /// as one screen-wide post effect, not each fixture independently failing.
    ///
    /// Onset starts at VoidHorizon.AwarenessRadius, full corruption at VoidHorizon.PullStartRadius
    /// — read directly off the horizon each frame, so widening AwarenessRadius later needs no
    /// change here.
    ///
    /// _smoothedT exponentially chases the raw remapped distance (frame-rate independent, via
    /// 1 - exp(-k*dt)) BEFORE the Perlin flicker rides on top — the raw signal alone spikes hard
    /// when the player sprints toward/away from the void, which read as harsh strobing rather
    /// than intentional flicker. Flicker now rides on the smoothed base instead of the raw one.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class VoidWorldLightCorruption : MonoBehaviour
    {
        [Header("Color")]
        [Tooltip("Light's own color at zero corruption — usually just its current inspector color, not necessarily pure white.")]
        [SerializeField] private Color _healthyColor = new(0.85f, 0.92f, 1f, 1f);

        [Tooltip("Fully corrupted tint. Set this to the actual red the art direction wants — no blackbody constraint here.")]
        [SerializeField] private Color _corruptedColor = new(0.35f, 0f, 0.05f, 1f);

        [Header("Per-Instance Flicker Randomization")]
        [Tooltip("Base drift speed range — actual value is randomized once per instance, not shared.")]
        [SerializeField] private Vector2 _frequencyRange = new(2.5f, 4f);

        [Tooltip("How far the noise can push the corruption value off its true reading, each way.")]
        [SerializeField] private Vector2 _amplitudeRange = new(0.1f, 0.2f);

        [Tooltip("Frequency multiplier at full corruption (1 = no speedup). Flicker quickens as " +
                 "the void gets closer — reads as rising panic, not just static intensity.")]
        [SerializeField] private float _maxFrequencyMultiplier = 2f;

        [Header("Smoothing")]
        [Tooltip("How fast the base corruption value chases the raw distance reading. Higher = " +
                 "snappier but more prone to strobing on fast movement; lower = smoother but laggier.")]
        [SerializeField] private float _smoothingSpeed = 3f;

        private Light _light;
        private VoidHorizon _voidHorizon;
        private IDisposable _horizonSubscription;

        private float _seed;
        private float _instanceFrequency;
        private float _instanceAmplitude;
        private float _smoothedT;
        private bool _smoothedTInitialized;

        private void Awake()
        {
            _light = GetComponent<Light>();
            _light.useColorTemperature = false;

            // Deterministic per-instance rand — same character every session, no flaky repro.
            var rng = new System.Random(GetEntityId().GetHashCode());
            _seed = (float)rng.NextDouble() * 1000f;
            _instanceFrequency = Mathf.Lerp(_frequencyRange.x, _frequencyRange.y, (float)rng.NextDouble());
            _instanceAmplitude = Mathf.Lerp(_amplitudeRange.x, _amplitudeRange.y, (float)rng.NextDouble());
        }

        private void Start()
        {
            _horizonSubscription = ServiceLocator.Resolve<IRuntimeRegistry>().Slot<VoidHorizon>().Bind(horizon => { _voidHorizon = horizon; return () => _voidHorizon = null; });
        }

        private void OnDestroy() => _horizonSubscription?.Dispose();

        private void Update()
        {
            if (_voidHorizon == null) return;

            float distance = _voidHorizon.PerceiveFrom(transform.position);
            float remapped = Mathf.Clamp01(Mathf.InverseLerp(
                _voidHorizon.AwarenessRadius, _voidHorizon.PullStartRadius, distance));

            // Snap on the very first frame — no false ramp-in from 0 when a light spawns already deep in the zone.
            if (!_smoothedTInitialized) { _smoothedT = remapped; _smoothedTInitialized = true; }
            float smoothingFactor = 1f - Mathf.Exp(-_smoothingSpeed * Time.deltaTime);
            _smoothedT = Mathf.Lerp(_smoothedT, remapped, smoothingFactor);

            float speedup = 1f + (_maxFrequencyMultiplier - 1f) * _smoothedT;
            float noise = Mathf.PerlinNoise(Time.time * _instanceFrequency * speedup, _seed);
            // Amplitude scales WITH _smoothedT — at 0 (far from the void) this must be an exact
            // zero offset, not just "usually small". A constant amplitude here was the bug:
            // Perlin noise never rests at exactly 0.5, so a flat ±amplitude kept nudging noisyT
            // off zero even at full distance, reading as flicker that never truly stops.
            float offset = (noise - 0.5f) * 2f * _instanceAmplitude * _smoothedT;
            float noisyT = Mathf.Clamp01(_smoothedT + offset);

            _light.color = Color.Lerp(_healthyColor, _corruptedColor, noisyT);
        }
    }
}