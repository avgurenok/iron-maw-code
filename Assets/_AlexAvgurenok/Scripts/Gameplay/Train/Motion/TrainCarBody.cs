using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A train car's body. Positions itself between its front/rear load-bearing bogies plus the
    /// authored _localBodyOffset; position is unsmoothed, rotation gets a light spring against
    /// snapping at sharp rail joints.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public class TrainCarBody : MonoBehaviour
    {
        [Header("Load-Bearing Bogies")]
        [Tooltip("Frontmost bogie of this car (must have IsLoadBearing = true).")]
        [SerializeField, RequiredValue] private TrainBogie _frontBogie;
        [Tooltip("Rearmost bogie of this car (must have IsLoadBearing = true).")]
        [SerializeField, RequiredValue] private TrainBogie _rearBogie;

        [Header("Body Lift")]
        [Tooltip("Vertical offset added above the bogie line, so the nose/tail doesn't dip into terrain on sharp slopes.")]
        [SerializeField] private float _bodyLift = 0.15f;

        [Header("Spring Smoothing")]
        [Tooltip(
            "Rotation only — position is NOT smoothed at all (see Update comment): the body's " +
            "position is a direct geometric readout of its already-smooth bogies every frame, " +
            "so it never trails behind or overshoots them at any speed.")]
        [SerializeField] private float _rotationSpringRate = 5f;

        private Vector3 _smoothedPosition;
        private Quaternion _smoothedRotation = Quaternion.identity;

        /// <summary>
        /// Local-space offset from the bogie midpoint to the scene placement, preserving intentional
        /// off-center bodies. Local so it turns with the car through curves.
        /// </summary>
        private Vector3 _localBodyOffset;

        private void Start()
        {
            ValidateBogieConfiguration();

            Vector3 originalScenePosition = transform.position;

            (Vector3 targetPos, Quaternion targetRot) = ComputeTargetFromBogies();
            _localBodyOffset = Quaternion.Inverse(targetRot) * (originalScenePosition - targetPos);

            _smoothedPosition = targetPos + targetRot * _localBodyOffset;
            _smoothedRotation = targetRot;
        }

        /// <summary>
        /// Front and rear bogies with the same offset sample one path point and collapse the body.
        /// </summary>
        private void ValidateBogieConfiguration()
        {
            if (_frontBogie == null || _rearBogie == null) return;

            if (Mathf.Approximately(_frontBogie.OffsetFromTrainAuthority, _rearBogie.OffsetFromTrainAuthority))
            {
                Debug.LogError(
                    $"[TrainCarBody] '{name}': front and rear bogie both have " +
                    $"OffsetFromTrainAuthority = {_frontBogie.OffsetFromTrainAuthority}. " +
                    "They must differ (front's offset should be smaller/more-negative than rear's, " +
                    "matching where each bogie actually sits along the path) or this car body " +
                    "collapses to a single point. Set _offsetFromTrainAuthority in the inspector " +
                    "on each TrainBogie — see its tooltip for how to measure the correct value.", this);
            }
        }

        /// <summary>
        /// Position is a direct readout of the already-smooth bogies; extra smoothing only added lag or
        /// overshoot at speed. Rotation is lightly smoothed.
        /// </summary>
        private void Update()
        {
            if (_frontBogie == null || _rearBogie == null) return;

            (Vector3 targetPos, Quaternion targetRot) = ComputeTargetFromBogies();

            float rotT = TrainSpringMath.ExpSmoothFactor(_rotationSpringRate, Time.deltaTime);

            _smoothedRotation = Quaternion.Slerp(_smoothedRotation, targetRot, rotT);
            _smoothedPosition = targetPos + _smoothedRotation * _localBodyOffset;

            transform.SetPositionAndRotation(_smoothedPosition, _smoothedRotation);
        }

        /// <summary>
        /// Body sits at the midpoint between its two load-bearing bogies, lifted slightly,
        /// facing the direction from rear to front — exact real-world chassis geometry.
        /// </summary>
        private (Vector3, Quaternion) ComputeTargetFromBogies()
        {
            // RailPosition excludes the bogie's wheel height offset so it never affects body lift.
            Vector3 frontPos = _frontBogie.RailPosition;
            Vector3 rearPos = _rearBogie.RailPosition;

            Vector3 midpoint = (frontPos + rearPos) * 0.5f;
            Vector3 forward = (frontPos - rearPos).normalized;

            Vector3 up = Vector3.Slerp(_frontBogie.SmoothedRotation * Vector3.up,
                                        _rearBogie.SmoothedRotation * Vector3.up, 0.5f);

            Quaternion rotation = forward.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(forward, up)
                : transform.rotation;

            Vector3 liftedPosition = midpoint + rotation * Vector3.up * _bodyLift;
            return (liftedPosition, rotation);
        }
    }
}