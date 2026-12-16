using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cigarette smoke: the tip stream and the exhale bursts of one cigarette through a shared SmokePuffSystem
    /// (look and physics in Settings/Smoke/SmokePuff_Cigarette.asset, the same setup frosty breath uses). Only the
    /// stream rates are the cigarette's own. Cosmetic and local.
    /// The tip's own motion (measured in the simulation space, smoothed over the 12 Hz pose steps) goes into every
    /// particle as inherited velocity, and a moving tip lays its particles along the path it travelled plus a few
    /// per meter, so a walking smoker leaves a continuous trail instead of a dotted line.
    /// Runs after PlayerBodyAnimator (500) and FirstPersonBody (510): on observers the body animator seats the item in
    /// the hand in ITS LateUpdate; read earlier, the tip sits at the replicated viewmodel pose in front of the head.
    /// </summary>
    [DefaultExecutionOrder(600)]
    public class CigaretteSmokeFx : MonoBehaviour
    {
        [SerializeField, RequiredValue] private SmokePuffProfileSO _profile;
        [Tooltip("Glowing tip the stream rises from.")]
        [SerializeField, RequiredValue] private Transform _tip;

        [Header("Tip stream")]
        [SerializeField, Min(0f)] private float _smokingRate = 60f;
        [SerializeField, Min(0f)] private float _idleRate = 22f;
        [Tooltip("Extra particles per second at the peak of a draw (the tip flares).")]
        [SerializeField, Min(0f)] private float _drawBoostRate = 60f;
        [Tooltip("Extra particles per meter the lit tip travels (relative to the ridden car): keeps a walking trail solid.")]
        [SerializeField, Min(0f)] private float _trailPerMeter = 35f;

        [Header("Tip motion")]
        [Tooltip("Smoothing of the measured tip velocity (s): the held pose moves in 12 Hz steps.")]
        [SerializeField, Min(0.01f)] private float _velocitySmoothing = 0.12f;
        [Tooltip("A tip jump longer than this in one frame (teleport, origin shift, space change) is not motion.")]
        [SerializeField, Min(0.1f)] private float _maxStepMeters = 1f;

        public enum StreamMode { Off, Idle, Smoking }

        private SmokePuffSystem _system;
        private float _accumulator;
        private StreamMode _mode;
        private float _drawBoost;

        // Tip tracking in the simulation space (the ridden car's anchor, or world).
        private Transform _space;
        private bool _hasLastTip;
        private Vector3 _lastTipLocal;
        private Vector3 _velocityLocal;

        private void Awake() => _system = new SmokePuffSystem(_profile, name);

        private void OnDestroy() => _system?.Dispose();

        /// <summary>Simulation frame: the ridden car's anchor, or null for world space.</summary>
        public void SetSpace(Transform space)
        {
            if (space != _space) ResetTracking();
            _space = space;
            _system?.SetSpace(space);
        }

        /// <param name="drawBoost01">0..1: how hard the smoker is drawing right now.</param>
        public void SetStream(StreamMode mode, float drawBoost01 = 0f)
        {
            _mode = mode;
            _drawBoost = Mathf.Clamp01(drawBoost01);
        }

        /// <summary>The tip's smoothed velocity in world axes (m/s, relative to the ridden car).</summary>
        public Vector3 TipVelocity => _space != null ? _space.TransformDirection(_velocityLocal) : _velocityLocal;

        private void ResetTracking()
        {
            _hasLastTip = false;
            _velocityLocal = Vector3.zero;
        }

        private void LateUpdate()
        {
            if (_system == null || !_system.IsAlive || _tip == null) return;
            float dt = Time.deltaTime;
            _system.Tick(dt);

            Vector3 tip = _tip.position;
            Vector3 tipLocal = _space != null ? _space.InverseTransformPoint(tip) : tip;
            Vector3 stepLocal = _hasLastTip ? tipLocal - _lastTipLocal : Vector3.zero;
            if (stepLocal.magnitude > _maxStepMeters)
            {
                ResetTracking();
                stepLocal = Vector3.zero;
            }
            Vector3 from = tip - (_space != null ? _space.TransformVector(stepLocal) : stepLocal);
            if (dt > 0f)
            {
                Vector3 frameVelocity = _hasLastTip ? stepLocal / dt : Vector3.zero;
                _velocityLocal = Vector3.Lerp(_velocityLocal, frameVelocity, 1f - Mathf.Exp(-dt / _velocitySmoothing));
            }
            _lastTipLocal = tipLocal;
            _hasLastTip = true;

            float rate = _mode switch
            {
                StreamMode.Smoking => _smokingRate + _drawBoostRate * _drawBoost,
                StreamMode.Idle => _idleRate,
                _ => 0f,
            };
            if (rate <= 0f)
            {
                _accumulator = 0f;
                return;
            }
            _accumulator += rate * dt + _trailPerMeter * stepLocal.magnitude;
            int count = (int)_accumulator;
            if (count <= 0) return;
            _accumulator -= count;
            Vector3 velocity = TipVelocity;
            // Spread over the segment the tip travelled this frame, oldest first.
            for (int i = 0; i < count; i++)
                _system.Stream(Vector3.Lerp(from, tip, (i + Random.value) / count), velocity);
        }

        /// <summary>A breath out of the mouth along <paramref name="direction"/> (world): a fast cone that fills the air.
        /// <paramref name="sourceVelocity"/>: how the smoker moves (world m/s).</summary>
        public void Exhale(Vector3 position, Vector3 direction, Vector3 sourceVelocity = default) =>
            _system?.Exhale(position, direction, 1f, sourceVelocity);
    }
}
