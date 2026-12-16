using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Drives the furnace mouth's emission via MaterialPropertyBlock (never writes the shared material).
    /// Layers an always-on Perlin flicker over a pressure-driven base level that sinks toward
    /// _minIntensityFraction at zero pressure, so a dead boiler still reads as a dying ember.
    /// TrainPressureSystem is resolved via RuntimeRegistry because Furnace.prefab cannot reference
    /// the outer Train.prefab directly.
    /// </summary>
    [RequireComponent(typeof(Renderer))]
    public class FurnaceGlowController : MonoBehaviour
    {
        [Header("Pressure Dimming")]
        [Tooltip("Pressure above which the furnace burns at full Idle brightness. Below it, the glow dims toward the minimum at Dead.")]
        [SerializeField] private float _dimStartThreshold = 30f;

        [Tooltip("Minimum fraction of the material's Idle emission intensity with a fully dead boiler. 1/35 ≈ 0.0286 (3500 → 100).")]
        [SerializeField, Range(0f, 1f)] private float _minIntensityFraction = 1f / 35f;

        [Header("Flicker (always on)")]
        [SerializeField] private float _flickerSpeed = 3f;
        [Tooltip("Fraction of the current base brightness the flicker can swing it up or down.")]
        [SerializeField, Range(0f, 0.5f)] private float _flickerAmplitude = 0.12f;

        private Renderer _renderer;
        private MaterialPropertyBlock _propertyBlock;
        private Color _idleEmissiveColor;
        private float _flickerSeed;

        private TrainPressureSystem _pressure;
        private IDisposable _pressureSubscription;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private static readonly int EmissiveColorId = Shader.PropertyToID("_EmissionColor");

        private void Awake()
        {
            _renderer = GetComponent<Renderer>();
            _propertyBlock = new MaterialPropertyBlock();

            // The material's baked emission is "100% Idle"; read once, never written back.
            _idleEmissiveColor = _renderer.sharedMaterial.GetColor(EmissiveColorId);
            _flickerSeed = UnityEngine.Random.Range(0f, 1000f);
        }

        private void Start()
        {
            _pressureSubscription = _registry.Value.Slot<TrainPressureSystem>().Bind(pressure => { _pressure = pressure; return () => _pressure = null; });
        }

        private void OnDestroy() => _pressureSubscription?.Dispose();

        private void Update()
        {
            float pressure = _pressure != null ? _pressure.CurrentPressure : _dimStartThreshold;
            float t = _dimStartThreshold > 0f ? Mathf.Clamp01(pressure / _dimStartThreshold) : 1f;
            float baseFraction = Mathf.Lerp(_minIntensityFraction, 1f, t);

            float noise = Mathf.PerlinNoise(Time.time * _flickerSpeed, _flickerSeed);
            float flicker = 1f + (noise - 0.5f) * 2f * _flickerAmplitude;

            Color emissive = _idleEmissiveColor * (baseFraction * flicker);

            _renderer.GetPropertyBlock(_propertyBlock);
            // SetColor would sRGB->linear convert an already-linear HDR value and shift the hue;
            // SetVector passes it through untouched.
            // https://issuetracker.unity3d.com/issues/materialpropertyblock-setcolor-ignores-hdr-colors-when-color-space-is-set-to-linear
            _propertyBlock.SetVector(EmissiveColorId, emissive);
            _renderer.SetPropertyBlock(_propertyBlock);
        }
    }
}
