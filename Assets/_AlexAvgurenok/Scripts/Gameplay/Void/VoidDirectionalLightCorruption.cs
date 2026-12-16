using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Degrades the scene's directional light toward a corrupted red as the void closes in —
    /// the one light that reads the LOCAL PLAYER'S VoidExposureState.DistanceToVoid rather than
    /// its own world position. A directional light has no meaningful "position" of its own —
    /// it's the sky itself, so it makes sense for it to track what the player is experiencing,
    /// not where a lamp object happens to sit. 🕯️
    ///
    /// Tints Light.color directly (NOT colorTemperature) — Kelvin follows the physical
    /// blackbody curve, where a low value like 1500K reads as warm yellow-orange (candlelight),
    /// never a clean red. A direct color tint has no such physical constraint, so _corruptedColor
    /// can be set to whatever red the art direction actually wants.
    ///
    /// Both VoidHorizon and VoidExposureState references are resolved via RuntimeRegistry
    /// subscription, not scene-wired fields — this light exists in the scene before either the
    /// void or the local player have spawned (player spawn especially can lag well behind scene
    /// load), so it must pick each up the moment it appears rather than requiring wiring that
    /// would be null at Start.
    ///
    /// Flicker onset starts at VoidHorizon.AwarenessRadius, reaches full corruption at
    /// VoidHorizon.PullStartRadius — read directly off the horizon each frame, so widening
    /// AwarenessRadius later (to start the dread earlier) needs no change here at all.
    ///
    /// _smoothedT exponentially chases the raw remapped distance (frame-rate independent, via
    /// 1 - exp(-k*dt)) BEFORE the Perlin flicker rides on top — the raw signal alone spikes hard
    /// when the player sprints toward/away from the void, which read as harsh strobing rather
    /// than intentional flicker. Flicker now rides on the smoothed base instead of the raw one.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class VoidDirectionalLightCorruption : MonoBehaviour
    {
        [Header("Color")]
        [Tooltip("Light's own color at zero corruption — usually just its current inspector color, not necessarily pure white.")]
        [SerializeField] private Color _healthyColor = new(0.85f, 0.92f, 1f, 1f);

        [Tooltip("Fully corrupted tint. Set this to the actual red the art direction wants — no blackbody constraint here.")]
        [SerializeField] private Color _corruptedColor = new(0.35f, 0f, 0.05f, 1f);

        [Header("Flicker")]
        [Tooltip("Drift speed for the Perlin noise layer — organic wander, not a clean sine wave.")]
        [SerializeField] private float _flickerFrequency = 3f;

        [Tooltip("How far the noise can push the corruption value off its true reading, each way.")]
        [SerializeField] private float _flickerAmplitude = 0.15f;

        [Tooltip("Frequency multiplier at full corruption (1 = no speedup). Flicker quickens as " +
                 "the void gets closer — reads as rising panic, not just static intensity.")]
        [SerializeField] private float _maxFrequencyMultiplier = 2f;

        [Header("Smoothing")]
        [Tooltip("How fast the base corruption value chases the raw distance reading. Higher = " +
                 "snappier but more prone to strobing on fast movement; lower = smoother but laggier.")]
        [SerializeField] private float _smoothingSpeed = 3f;

        private Light _light;

        private VoidHorizon _voidHorizon;
        private VoidExposureState _localPlayerExposure;
        private IDisposable _horizonSubscription;
        private IDisposable _exposureSubscription;

        private const float Seed = 0f; // single instance — no cross-light desync to worry about

        private float _smoothedT;
        private bool _smoothedTInitialized;

        private void Awake()
        {
            _light = GetComponent<Light>();
            _light.useColorTemperature = false;
        }

        private void Start()
        {
            var registry = ServiceLocator.Resolve<IRuntimeRegistry>();

            _horizonSubscription = registry.Slot<VoidHorizon>().Bind(horizon => { _voidHorizon = horizon; return () => _voidHorizon = null; });

            // Only one VoidExposureState is ever registered per client (local player's own),
            // so the first add is always the right one — no owner/identity check needed here.
            _exposureSubscription = registry.Slot<VoidExposureState>().Bind(exposure => { _localPlayerExposure = exposure; return () => _localPlayerExposure = null; });
        }

        private void OnDestroy()
        {
            _horizonSubscription?.Dispose();
            _exposureSubscription?.Dispose();
        }

        private void Update()
        {
            // No monster: the healthy color, still tinted by the leg condition's weather.
            if (_voidHorizon == null || _localPlayerExposure == null)
            {
                _light.color = _healthyColor * WeatherOverrides.SunTintOrWhite;
                return;
            }

            // A ghost is beyond the void's reach: the light stays calm however close it drifts.
            float remapped = PlayerGhost.LocalIsGhost ? 0f : Mathf.Clamp01(Mathf.InverseLerp(
                _voidHorizon.AwarenessRadius, _voidHorizon.PullStartRadius, _voidHorizon.Perceive(_localPlayerExposure.DistanceToVoid)));

            // Snap on the very first frame — no false ramp-in from 0 when the player spawns already deep in the zone.
            if (!_smoothedTInitialized) { _smoothedT = remapped; _smoothedTInitialized = true; }
            float smoothingFactor = 1f - Mathf.Exp(-_smoothingSpeed * Time.deltaTime);
            _smoothedT = Mathf.Lerp(_smoothedT, remapped, smoothingFactor);

            float speedup = 1f + (_maxFrequencyMultiplier - 1f) * _smoothedT;
            float noise = Mathf.PerlinNoise(Time.time * _flickerFrequency * speedup, Seed);
            // Amplitude scales WITH _smoothedT — at 0 (far from the void) this must be an exact
            // zero offset, not just "usually small". A constant amplitude here was the bug:
            // Perlin noise never rests at exactly 0.5, so a flat ±amplitude kept nudging noisyT
            // off zero even at full distance, reading as flicker that never truly stops.
            float offset = (noise - 0.5f) * 2f * _flickerAmplitude * _smoothedT;
            float noisyT = Mathf.Clamp01(_smoothedT + offset);

            _light.color = Color.Lerp(_healthyColor * WeatherOverrides.SunTintOrWhite, _corruptedColor, noisyT);
        }
    }
}