using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Flickers one cabin lamp with boiler pressure: always, a little when full, hard when empty. The lamp
    /// never goes dark (the cabin light is baked; this only modulates the realtime lamp on top), so the
    /// brightness floor is 1 - amplitude. Touches only Light.intensity. One instance per lamp, each with
    /// its own noise seed so the lamps do not pulse in sync.
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class TrainInteriorLampPressureFlicker : MonoBehaviour, IEmissiveLightSource
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainPressureSystem _pressure;

        [Header("Flicker")]
        [Tooltip("Perlin noise drift speed of the flicker.")]
        [SerializeField] private float _flickerFrequency = 4f;
        [Tooltip("Maximum intensity drop below base at flicker depth 1. Below 1 so the lamp never fully dies.")]
        [SerializeField, Range(0f, 0.95f)] private float _flickerAmplitude = 0.7f;
        [Tooltip("Flicker depth (0..1, multiplies amplitude) by normalized pressure (X: 0 = empty, 1 = max).")]
        [SerializeField] private AnimationCurve _depthByPressure = new(
            new Keyframe(0f, 1f), new Keyframe(0.2f, 0.45f), new Keyframe(0.5f, 0.1f), new Keyframe(1f, 0.03f));

        private Light _light;
        private float _baseIntensity;
        private float _seed;

        public float CurrentBrightnessFactor { get; private set; } = 1f;

        private void Awake()
        {
            _light = GetComponent<Light>();
            _baseIntensity = _light.intensity;
            _seed = Random.Range(0f, 1000f);
        }

        private void Update()
        {
            float normalized = _pressure != null && _pressure.MaxPressure > 0f
                ? Mathf.Clamp01(_pressure.CurrentPressure / _pressure.MaxPressure)
                : 1f;
            float depth = Mathf.Clamp01(_depthByPressure.Evaluate(normalized));
            float noise = Mathf.PerlinNoise(Time.time * _flickerFrequency, _seed);
            CurrentBrightnessFactor = 1f - noise * _flickerAmplitude * depth;
            _light.intensity = _baseIntensity * CurrentBrightnessFactor;
        }
    }
}
