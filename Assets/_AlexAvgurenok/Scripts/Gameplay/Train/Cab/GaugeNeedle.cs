using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Dial needle driven by a damped spring around one local axis, applied on top of the mesh's model rotation.
    /// Angle 0 is the pose the artist set (FBX children carry their own localRotation, so it is never overwritten).
    /// The spring follows slow drift smoothly, overshoots on jumps, and bounces off end stops.
    /// </summary>
    [Serializable]
    public class GaugeNeedle
    {
        [Tooltip("Rotation axis in the needle's LOCAL space (dial normal).")]
        [SerializeField] private Vector3 _localAxis = Vector3.up;
        [Tooltip("Angle (degrees) from the model pose at the start of the scale.")]
        [SerializeField] private float _minAngle = -55f;
        [Tooltip("Angle (degrees) from the model pose at the end of the scale.")]
        [SerializeField] private float _maxAngle = 55f;

        [Header("Spring")]
        [Tooltip("Natural frequency of the spring, Hz. Higher is snappier.")]
        [SerializeField, Range(0.3f, 10f)] private float _frequency = 2.5f;
        [Tooltip("Damping ratio: <1 overshoots and settles, 1 has no overshoot.")]
        [SerializeField, Range(0.05f, 1.5f)] private float _dampingRatio = 0.7f;
        [Tooltip("Fraction of velocity kept when bouncing off a stop (0 sticks).")]
        [SerializeField, Range(0f, 0.9f)] private float _stopBounce = 0.3f;

        // The spring is unstable at large dt (FPS drops, background tab on web), so big frames are substepped.
        private const float MaxStep = 1f / 30f;

        private Transform _needle;
        private Quaternion _restRotation;
        private float _angle;
        private float _velocity;

        public float MinAngle => _minAngle;
        public float MaxAngle => _maxAngle;

        /// <summary>Stores the model pose as zero and snaps the needle to fraction without animation.</summary>
        public void Bind(Transform needle, float fraction)
        {
            _needle = needle;
            _restRotation = needle.localRotation;
            Snap(fraction);
        }

        public void Snap(float fraction)
        {
            _angle = FractionToAngle(fraction);
            _velocity = 0f;
            Apply(0f);
        }

        /// <summary>
        /// Drives the needle toward fraction (0..1 of the scale). jitterDegrees is a cosmetic offset on top
        /// of the spring; it doesn't affect the physics or the stops.
        /// </summary>
        public void Tick(float fraction, float jitterDegrees, float deltaTime)
        {
            if (_needle == null) return;

            float target = FractionToAngle(fraction);
            float omega = 2f * Mathf.PI * _frequency;
            float stiffness = omega * omega;
            float damping = 2f * _dampingRatio * omega;

            float remaining = Mathf.Max(0f, deltaTime);
            while (remaining > 0f)
            {
                float dt = Mathf.Min(remaining, MaxStep);
                remaining -= dt;

                // Semi-implicit Euler: velocity first, then angle; stable at our frequencies.
                _velocity += (stiffness * (target - _angle) - damping * _velocity) * dt;
                _angle += _velocity * dt;
                ClampToStops();
            }

            Apply(jitterDegrees);
        }

        public void Restore()
        {
            if (_needle != null) _needle.localRotation = _restRotation;
        }

        private float FractionToAngle(float fraction) =>
            Mathf.Lerp(_minAngle, _maxAngle, Mathf.Clamp01(fraction));

        private void ClampToStops()
        {
            float low = Mathf.Min(_minAngle, _maxAngle);
            float high = Mathf.Max(_minAngle, _maxAngle);

            if (_angle < low) { _angle = low; if (_velocity < 0f) _velocity = -_velocity * _stopBounce; }
            else if (_angle > high) { _angle = high; if (_velocity > 0f) _velocity = -_velocity * _stopBounce; }
        }

        private void Apply(float jitterDegrees) =>
            _needle.localRotation = _restRotation * Quaternion.AngleAxis(_angle + jitterDegrees, _localAxis);
    }
}
