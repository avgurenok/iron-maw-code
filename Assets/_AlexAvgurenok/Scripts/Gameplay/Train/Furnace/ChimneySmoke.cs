using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Chimney smoke driven by the firebox: a steady plume plus chuff puffs on every quarter turn of the
    /// driving wheels. Intensity = draft (throttle notch) x boiler pressure. STOP with a live fire still
    /// smokes lightly; a dead boiler (pressure 0) emits nothing.
    ///
    /// Throttle and pressure are server-written NetworkVariables, so this stays a plain local
    /// MonoBehaviour on every peer. Simulates in world space: the plume trails behind the moving train.
    /// </summary>
    [RequireComponent(typeof(ParticleSystem))]
    public class ChimneySmoke : MonoBehaviour
    {
        [Header("Refs")]
        [SerializeField, RequiredValue] private TrainPressureSystem _pressure;
        [Tooltip("Optional: chuff puffs follow its driving wheels. Without it the plume is steady only.")]
        [SerializeField] private LocomotiveRunningGear _runningGear;
        [Tooltip("Bogie whose wheel angle times the chuffs (BogieMid = first driving set).")]
        [SerializeField] private int _chuffBogie = 1;

        [Header("Intensity")]
        [Tooltip("Share of full smoke at STOP (throttle -1) with a live fire. MAX (+1) = 1.")]
        [SerializeField, Range(0f, 1f)] private float _stopShare = 0.2f;
        [Tooltip("Pressure factor at an almost empty boiler; a full boiler gives 1.")]
        [SerializeField, Range(0f, 1f)] private float _lowPressureShare = 0.35f;
        [Tooltip("How fast the plume follows lever and pressure changes, 1/s.")]
        [SerializeField] private float _response = 1.5f;

        [Header("Steady Plume")]
        [SerializeField] private float _maxRate = 60f;
        [Tooltip("Start speed and size multipliers at zero and full intensity.")]
        [SerializeField] private Vector2 _speedScale = new(0.45f, 1.3f);
        [SerializeField] private Vector2 _sizeScale = new(0.7f, 1.25f);

        [Header("Chuffs")]
        [Tooltip("Puffs per driving wheel revolution: two double-acting cylinders = 4.")]
        [SerializeField] private int _chuffsPerRevolution = 4;
        [Tooltip("Particles per puff at zero and full intensity.")]
        [SerializeField] private Vector2Int _puffParticles = new(2, 7);
        [Tooltip("Extra start speed multiplier of a puff over the steady plume.")]
        [SerializeField] private float _puffSpeedBoost = 1.6f;

        private ParticleSystem _particles;
        private float _baseSpeed, _baseSize;
        private float _intensity;
        private float _lastWheelAngle;
        private float _chuffAccumulator;

        /// <summary>Smoothed 0..1 smoke intensity this frame.</summary>
        public float Intensity => _intensity;

        private void Awake()
        {
            _particles = GetComponent<ParticleSystem>();
            ParticleSystem.MainModule main = _particles.main;
            _baseSpeed = main.startSpeedMultiplier;
            _baseSize = main.startSizeMultiplier;
        }

        private void OnEnable()
        {
            _intensity = TargetIntensity();
            if (HasChuffBogie) _lastWheelAngle = _runningGear.GetBogieAngle(_chuffBogie);
        }

        private bool HasChuffBogie => _runningGear != null && _chuffBogie >= 0 && _chuffBogie < _runningGear.BogieCount;

        private float TargetIntensity()
        {
            if (_pressure == null || _pressure.CurrentPressure <= 0f) return 0f;

            float draft = Mathf.InverseLerp(-1f, 1f, _pressure.NormalizedThrottle);
            float fill = Mathf.Clamp01(_pressure.CurrentPressure / Mathf.Max(1f, _pressure.MaxPressure));
            return Mathf.Lerp(_stopShare, 1f, draft) * Mathf.Lerp(_lowPressureShare, 1f, fill);
        }

        private void Update()
        {
            float target = TargetIntensity();
            // A dead fire cuts the plume at once; everything else eases.
            _intensity = target <= 0f ? 0f : Mathf.Lerp(_intensity, target, 1f - Mathf.Exp(-_response * Time.deltaTime));

            ParticleSystem.MainModule main = _particles.main;
            float speed = _baseSpeed * Mathf.Lerp(_speedScale.x, _speedScale.y, _intensity);
            main.startSpeedMultiplier = speed;
            main.startSizeMultiplier = _baseSize * Mathf.Lerp(_sizeScale.x, _sizeScale.y, _intensity);

            ParticleSystem.EmissionModule emission = _particles.emission;
            emission.rateOverTimeMultiplier = _maxRate * _intensity;

            TickChuffs(main, speed);
        }

        private void TickChuffs(ParticleSystem.MainModule main, float steadySpeed)
        {
            if (!HasChuffBogie || _chuffsPerRevolution <= 0) return;

            float angle = _runningGear.GetBogieAngle(_chuffBogie);
            _chuffAccumulator += Mathf.Abs(Mathf.DeltaAngle(_lastWheelAngle, angle));
            _lastWheelAngle = angle;

            float step = 360f / _chuffsPerRevolution;
            if (_chuffAccumulator < step) return;

            // Teleports and very fast frames collapse into one puff instead of a fountain.
            _chuffAccumulator %= step;
            if (_intensity <= 0f) return;

            main.startSpeedMultiplier = steadySpeed * _puffSpeedBoost;
            _particles.Emit(Mathf.RoundToInt(Mathf.Lerp(_puffParticles.x, _puffParticles.y, _intensity)));
            main.startSpeedMultiplier = steadySpeed;
        }
    }
}
