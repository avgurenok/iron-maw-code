using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Global weather for "IRON MAW/PSX Lit" materials: wind (_PSX_WIND) and snow amount (_PSX_SNOW),
    /// plus the wind that PSXSnowfall follows. One per scene. Optional: shader defaults keep trees swaying in previews.
    /// <see cref="Storm"/> blends the Calm and Storm wind; VoidWeatherDirector drives it at runtime, the
    /// inspector slider previews it in Edit Mode.
    /// </summary>
    [ExecuteAlways]
    public class PSXWeather : MonoBehaviour
    {
        private static readonly int WindParamsId = Shader.PropertyToID("_PSX_WindParams");
        private static readonly int WindDirectionId = Shader.PropertyToID("_PSX_WindDirection");
        private static readonly int WindPhaseId = Shader.PropertyToID("_PSX_WindPhase");
        private static readonly int SnowParamsId = Shader.PropertyToID("_PSX_SnowParams");

        [Header("Wind")]
        [SerializeField, Range(0f, 360f), Tooltip("Wind direction in degrees clockwise from world +Z.")]
        private float _windYaw;

        [SerializeField, Range(0f, 3f), Tooltip("World-space wave scale: higher makes neighboring trees sway out of sync. " +
                                                "Not blended by Storm: changing it shifts the phase of far trees by hundreds of radians.")]
        private float _windScale = 0.5f;

        [SerializeField, Range(0f, 1f), Tooltip("0 = Calm, 1 = Storm. Set by VoidWeatherDirector in Play Mode.")]
        private float _storm;

        [Header("Calm (danger far)")]
        [SerializeField, Range(0f, 1f), Tooltip("Sway amplitude in meters.")]
        private float _calmAmplitude = 0.04f;

        [SerializeField, Range(0f, 10f), Tooltip("Wave speed.")]
        private float _calmSpeed = 1.5f;

        [SerializeField, Range(0f, 1f), Tooltip("Constant downwind lean as a fraction of amplitude.")]
        private float _calmLean = 0.1f;

        [Header("Storm (Void at the train)")]
        [SerializeField, Range(0f, 1f), Tooltip("Sway amplitude in meters.")]
        private float _stormAmplitude = 0.45f;

        [SerializeField, Range(0f, 10f), Tooltip("Wave speed.")]
        private float _stormSpeed = 7f;

        [SerializeField, Range(0f, 1f), Tooltip("Constant downwind lean as a fraction of amplitude.")]
        private float _stormLean = 1f;

        [Header("Snow")]
        [SerializeField, Range(0f, 2f), Tooltip("Multiplier on every material's Snow Amount. 0 removes all snow.")]
        private float _snowAmount = 1f;

        // Offset that keeps sin(t * speed + offset) continuous while speed changes (see PSXWindOffsetWS).
        private double _phaseOffset;
        private float _appliedSpeed = -1f;

        /// <summary>Storm intensity, 0 = calm, 1 = full storm.</summary>
        public float Storm
        {
            get => _storm;
            set => _storm = Mathf.Clamp01(value);
        }

        /// <summary>Wind direction in degrees clockwise from world +Z.</summary>
        public float WindYaw
        {
            get => _windYaw;
            set => _windYaw = Mathf.Repeat(value, 360f);
        }

        /// <summary>Horizontal world direction the wind blows toward.</summary>
        public Vector3 WindDirection => Quaternion.Euler(0f, _windYaw, 0f) * Vector3.forward;

        /// <summary>World snow amount multiplier (same as the Snow Amount field).</summary>
        public float SnowAmount
        {
            get => _snowAmount;
            set => _snowAmount = Mathf.Max(0f, value);
        }

        private void OnEnable()
        {
            _phaseOffset = 0d;
            _appliedSpeed = -1f;
            Apply();
        }

        private void OnValidate() => Apply();

        // Storm is changed from code without OnValidate, so write every frame (four cheap SetGlobals).
        private void Update() => Apply();

        // w = 0 makes the shader fall back to its defaults.
        private void OnDisable()
        {
            Shader.SetGlobalVector(WindParamsId, Vector4.zero);
            Shader.SetGlobalVector(WindPhaseId, Vector4.zero);
            Shader.SetGlobalVector(SnowParamsId, Vector4.zero);
        }

        private void Apply()
        {
            float speed = Mathf.Lerp(_calmSpeed, _stormSpeed, _storm);
            // Shader time is Time.time in Play Mode; in Edit Mode a slider jump is fine.
            if (Application.isPlaying && _appliedSpeed >= 0f)
                _phaseOffset += (double)(_appliedSpeed - speed) * Time.timeAsDouble;
            _appliedSpeed = speed;

            float amplitude = Mathf.Lerp(_calmAmplitude, _stormAmplitude, _storm);
            float lean = Mathf.Lerp(_calmLean, _stormLean, _storm);
            Vector3 direction = WindDirection;
            Shader.SetGlobalVector(WindParamsId, new Vector4(amplitude, speed, _windScale, 1f));
            Shader.SetGlobalVector(WindDirectionId, new Vector4(direction.x, 0f, direction.z, lean));
            Shader.SetGlobalVector(WindPhaseId, new Vector4((float)_phaseOffset, 0f, 0f, 0f));
            Shader.SetGlobalVector(SnowParamsId, new Vector4(_snowAmount, 0f, 0f, 1f));
        }
    }
}
