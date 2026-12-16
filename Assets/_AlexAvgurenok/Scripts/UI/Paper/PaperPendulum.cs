using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Something hanging from its pivot (a coat on a hanger, a boot pair by the laces, a tag on a string): a damped
    /// spring on the Z angle plus a faint idle drift. Kick it on hover/click; Lean sets the angle it settles at.
    /// Owns the local Z rotation of its transform outright (unscaled time), so keep it off PaperSway objects.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class PaperPendulum : MonoBehaviour
    {
        [Tooltip("Spring stiffness (1/s²): higher swings faster.")]
        [SerializeField, Min(1f)] private float _stiffness = 60f;
        [Tooltip("Damping (1/s): higher stops sooner.")]
        [SerializeField, Min(0f)] private float _damping = 3.2f;
        [Tooltip("Idle drift amplitude, degrees.")]
        [SerializeField, Min(0f)] private float _idleAmplitude = 0.8f;
        [SerializeField, Min(0.5f)] private float _idlePeriod = 4.5f;
        [Tooltip("Angle it settles at, degrees (+ = the bottom swings right). Lean() changes it at runtime.")]
        [SerializeField] private float _restAngle;
        [Tooltip("Hard limit, degrees.")]
        [SerializeField, Min(1f)] private float _maxAngle = 24f;

        private float _angle, _velocity, _lean, _phase;

        public float Angle => _angle;

        private void Awake()
        {
            _phase = Random.value * 10f;
            _lean = _restAngle;
        }

        private void OnEnable()
        {
            _angle = _lean;
            _velocity = 0f;
            Apply();
        }

        /// <summary>Adds angular velocity, degrees per second (sign = direction).</summary>
        public void Kick(float degreesPerSecond) => _velocity += degreesPerSecond;

        /// <summary>Extra rest angle on top of the built one (a selected piece leans toward the receipt).</summary>
        public void Lean(float degrees) => _lean = _restAngle + degrees;

        private void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
            float accel = -_stiffness * (_angle - _lean) - _damping * _velocity;
            _velocity += accel * dt;
            _angle = Mathf.Clamp(_angle + _velocity * dt, -_maxAngle, _maxAngle);
            Apply();
        }

        private void Apply()
        {
            float idle = _idleAmplitude * Mathf.Sin((Time.unscaledTime + _phase) * (Mathf.PI * 2f / _idlePeriod));
            transform.localRotation = Quaternion.Euler(0f, 0f, _angle + idle);
        }
    }
}
