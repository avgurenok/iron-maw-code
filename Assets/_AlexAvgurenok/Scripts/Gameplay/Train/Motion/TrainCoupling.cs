using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cosmetic coupling between two cars; samples the rail at its own offset every frame.
    /// Like TrainBogie, horizontal position and rotation are set directly and only the vertical springs.
    /// </summary>
    [DefaultExecutionOrder(-30)]
    public class TrainCoupling : MonoBehaviour
    {
        [Header("Rail Source")]
        [Tooltip("Auto-resolved from parents if left empty — same self-sufficient lookup TrainBogie uses.")]
        [SerializeField] private TrainAuthority _train;

        [Header("Path Sampling")]
        [Tooltip(
            "Auto-computed once in Start() from this object's prefab-placed world position, " +
            "projected onto TrainPath. No manual measurement needed — just place the coupling " +
            "where it visually belongs between the two cars, and leave this alone.")]
        [SerializeField] private float _offsetFromTrainAuthority;

        [Header("Vertical Spring Only")]
        [Tooltip("⚠️ Currently inert: the spring target is a constant, so this converges on frame 1 and does nothing. Kept for a future real vertical filter.")]
        [SerializeField] private float _verticalSpringRate = 16f;

        private Vector3 _railPosition;
        private float _smoothedHeight;
        private Quaternion _rotation = Quaternion.identity;

        /// <summary>Rail-local correction from the smoothed spline to the scene placement (see TrainBogie).</summary>
        private Vector3 _localSplineCorrection;

        private void Awake()
        {
            if (_train == null) _train = GetComponentInParent<TrainAuthority>();

            if (_train == null)
            {
                Debug.LogError(
                    $"[TrainCoupling] TrainAuthority not found in hierarchy of '{name}'. " +
                    "This component must live under the train root.", this);
            }
        }

        /// <summary>
        /// Start, not Awake, so TrainPath's spline is built. Offset is scene geometry times
        /// DirectionSign, never CurrentPathOffset (unset until OnNetworkSpawn).
        /// </summary>
        private void Start()
        {
            if (_train == null || _train.Path == null) return;

            float couplingPathOffset = _train.Path.GetOffsetAtPosition(transform.position);
            float trainOriginPathOffset = _train.OriginPathOffset;
            _offsetFromTrainAuthority = (couplingPathOffset - trainOriginPathOffset) * _train.DirectionSign;

            Vector3 splineRailPos = _train.Path.GetPosition(couplingPathOffset);
            Quaternion splineRotation = _train.Path.GetRotation(couplingPathOffset);
            _localSplineCorrection = Quaternion.Inverse(splineRotation) * (transform.position - splineRailPos);

            // The real failure is a projection clamped to a path end; a large spline correction alone is expected.
            const float boundaryEpsilon = 0.5f;
            bool onStartBoundary = couplingPathOffset <= boundaryEpsilon;
            bool onEndBoundary = couplingPathOffset >= _train.Path.TotalLength - boundaryEpsilon;

            if (onStartBoundary || onEndBoundary)
            {
                Debug.LogError(
                    $"[TrainCoupling] '{name}': projected onto the path's {(onStartBoundary ? "START" : "END")} " +
                    $"boundary (offset={couplingPathOffset:F1}m of {_train.Path.TotalLength:F1}m total). " +
                    "This coupling almost certainly sits off the baked rail geometry — move the whole " +
                    "train further along the route.", this);
            }

            (_railPosition, _rotation) = SampleRailAtCurrentOffset();
            _smoothedHeight = 0f;
        }

        private void Update()
        {
            if (_train == null || _train.Path == null) return;

            (Vector3 targetPosition, Quaternion targetRotation) = SampleRailAtCurrentOffset();

            _railPosition = targetPosition;
            _rotation = targetRotation;

            float heightT = TrainSpringMath.ExpSmoothFactor(_verticalSpringRate, Time.deltaTime);
            _smoothedHeight = Mathf.Lerp(_smoothedHeight, 0f, heightT);

            transform.SetPositionAndRotation(_railPosition + _rotation * Vector3.up * _smoothedHeight, _rotation);
        }

        /// <summary>
        /// Samples at CurrentPathOffset + offset; the spline correction uses the current rail rotation.
        /// </summary>
        private (Vector3, Quaternion) SampleRailAtCurrentOffset()
        {
            double offset = _train.CurrentPathOffsetD + _offsetFromTrainAuthority;
            Quaternion rotation = _train.Path.GetRotation(offset);
            Vector3 railPosition = _train.Path.GetPosition(offset) + rotation * _localSplineCorrection;
            return (railPosition, rotation);
        }
    }
}