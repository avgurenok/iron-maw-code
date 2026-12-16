using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cosmetic extra smoothing for a bogie's mesh on a separate child; reads TrainBogie and never
    /// writes back to it. Filters in TrainCarBody's local space: filtering world position lags a
    /// 20–30 m/s target by over a meter, while the co-moving offset is nearly constant, so lag stays
    /// in millimeters.
    /// </summary>
    [DefaultExecutionOrder(60)] // after TrainCarBody (-40) and TrainBogie (-50) in the same frame
    public class TrainBogieVisualDamper : MonoBehaviour
    {
        [Header("Source (read-only — never modified)")]
        [Tooltip("The logical bogie this mesh visually follows. Its own rotation/spring behavior is untouched.")]
        [SerializeField, RequiredValue] private TrainBogie _bogie;
        [Tooltip("Stable reference frame — car body's position/rotation define the co-moving space this filters within.")]
        [SerializeField, RequiredValue] private TrainCarBody _carBody;

        [Header("Extra Smoothing — Local Offset From Car Body")]
        [Tooltip("Lateral (X, across the train) smoothing speed. Higher = snappier, lower = smoother. 20-40 typical.")]
        [SerializeField] private float _lateralSmoothRate = 30f;
        [Tooltip("Vertical (Y) smoothing speed.")]
        [SerializeField] private float _verticalSmoothRate = 30f;
        [Tooltip(
            "Forward/backward (Z, along the train — the reported jitter axis) smoothing speed. " +
            "Kept separately adjustable and defaults LOWER than lateral/vertical — this is the " +
            "axis that needs the heavier filter.")]
        [SerializeField] private float _forwardSmoothRate = 12f;

        [Header("Extra Smoothing — Rotation")]
        [Tooltip("Rotation smoothing speed applied on top of TrainBogie's own rotation, in the same co-moving frame.")]
        [SerializeField] private float _rotationSmoothRate = 20f;

        // Bogie offset in TrainCarBody's frame, filtered per axis.
        private Vector3 _smoothedLocalOffset;
        private Quaternion _smoothedLocalRotation = Quaternion.identity;
        private bool _initialized;

        private void Start()
        {
            if (_bogie == null || _carBody == null)
            {
                Debug.LogError($"[TrainBogieVisualDamper] '{name}': missing bogie or car body reference.", this);
                return;
            }

            // Common mis-wire after duplicating a car: the damper still points at the original car's body.
            TrainCarBody ownCar = GetComponentInParent<TrainCarBody>();
            if (ownCar != null && ownCar != _carBody)
            {
                Debug.LogError(
                    $"[TrainBogieVisualDamper] '{name}': references '{_carBody.name}' but lives under " +
                    $"'{ownCar.name}'. Re-wire _carBody to this car's own body.", this);
            }

            _smoothedLocalOffset = WorldToCarBodyLocal(_bogie.SmoothedPosition);
            _smoothedLocalRotation = WorldToCarBodyLocalRotation(_bogie.SmoothedRotation);
            _initialized = true;
        }

        /// <summary>
        /// Converts the bogie pose into the car-body frame, filters per axis (heaviest on Z), and writes
        /// only this mesh's transform.
        /// </summary>
        private void Update()
        {
            if (!_initialized) return;

            Vector3 targetLocalOffset = WorldToCarBodyLocal(_bogie.SmoothedPosition);
            Quaternion targetLocalRotation = WorldToCarBodyLocalRotation(_bogie.SmoothedRotation);

            float dt = Time.deltaTime;
            _smoothedLocalOffset.x = Mathf.Lerp(_smoothedLocalOffset.x, targetLocalOffset.x, TrainSpringMath.ExpSmoothFactor(_lateralSmoothRate, dt));
            _smoothedLocalOffset.y = Mathf.Lerp(_smoothedLocalOffset.y, targetLocalOffset.y, TrainSpringMath.ExpSmoothFactor(_verticalSmoothRate, dt));
            _smoothedLocalOffset.z = Mathf.Lerp(_smoothedLocalOffset.z, targetLocalOffset.z, TrainSpringMath.ExpSmoothFactor(_forwardSmoothRate, dt));

            _smoothedLocalRotation = Quaternion.Slerp(_smoothedLocalRotation, targetLocalRotation,
                TrainSpringMath.ExpSmoothFactor(_rotationSmoothRate, dt));

            transform.position = _carBody.transform.TransformPoint(_smoothedLocalOffset);
            transform.rotation = _carBody.transform.rotation * _smoothedLocalRotation;
        }

        private Vector3 WorldToCarBodyLocal(Vector3 worldPos)
            => _carBody.transform.InverseTransformPoint(worldPos);

        private Quaternion WorldToCarBodyLocalRotation(Quaternion worldRot)
            => Quaternion.Inverse(_carBody.transform.rotation) * worldRot;
    }
}