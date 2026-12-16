using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One bogie of a train car; samples the rail position/rotation at its own path offset every frame.
    /// Horizontal position and rotation are set directly: all parts read the same CurrentPathOffset,
    /// and springing them would reintroduce drift between parts. Only the vertical component springs.
    /// Load-bearing (front/rear) bogies drive position and feed TrainCarBody; middle bogies only
    /// rotate (may hover on hills, an accepted trade-off).
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class TrainBogie : MonoBehaviour
    {
        [Header("Path Sampling")]
        [Tooltip(
            "Auto-computed once in Start() from this object's prefab-placed world position, " +
            "projected onto TrainPath. No manual measurement needed — just place the bogie " +
            "where it visually belongs on the rail in the prefab/scene, and leave this alone.")]
        [SerializeField] private float _offsetFromTrainAuthority;

        [Tooltip("If true, this bogie's world POSITION follows the rail (front/rear bogies only). If false, only rotation is applied — position is left as authored (may hover on hills).")]
        [SerializeField] private bool _isLoadBearing;

        [Tooltip(
            "Vertical offset (meters) added above the sampled rail centerline. Use this if wheels " +
            "sit slightly below the visible rail/tie surface — the extracted centerline anchors to " +
            "the rail mesh's own geometry, which may sit a bit lower than where a wheel should visually rest.")]
        [SerializeField] private float _heightOffset;

        [Header("Vertical Spring Only")]
        [Tooltip("⚠️ Currently inert: the spring target is a constant, so this converges on frame 1 and does nothing. Kept for a future real vertical filter.")]
        [SerializeField] private float _verticalSpringRate = 10f;

        private TrainAuthority _train;

        private Vector3 _railPosition;      // rail centerline, no height offset, no spring
        private float _smoothedHeight;      // spring-smoothed vertical component only
        private Quaternion _rotation = Quaternion.identity;

        /// <summary>
        /// Rail-local correction from the smoothed spline to where this object sits in the scene
        /// (TrainPath smooths control points, so the spline misses the real rail slightly). Local space
        /// so it turns with the rail through curves.
        /// </summary>
        private Vector3 _localSplineCorrection;

        /// <summary>
        /// This bogie's own visual position, INCLUDING _heightOffset — where its wheel mesh
        /// actually sits. Use this for anything about the wheel itself.
        /// </summary>
        public Vector3 SmoothedPosition => _railPosition + Vector3.up * _smoothedHeight;
        public Quaternion SmoothedRotation => _rotation;
        public bool IsLoadBearing => _isLoadBearing;
        public float OffsetFromTrainAuthority => _offsetFromTrainAuthority;

        /// <summary>
        /// The rail centerline point this bogie sits on, WITHOUT _heightOffset — TrainCarBody
        /// uses this to build the chassis line, so a wheel-mesh height tweak never leaks into
        /// how high the car body floats.
        /// </summary>
        public Vector3 RailPosition => _railPosition;

        private void Awake()
        {
            _train = GetComponentInParent<TrainAuthority>();

            if (_train == null)
            {
                Debug.LogError(
                    $"[TrainBogie] TrainAuthority not found in hierarchy of '{name}'. " +
                    "This component must be under the train root.", this);
            }
        }

        /// <summary>
        /// Start, not Awake, so TrainPath's spline is built. The offset is pure scene geometry times
        /// DirectionSign; never CurrentPathOffset, which is unset until OnNetworkSpawn (after Start).
        /// </summary>
        private void Start()
        {
            if (_train == null || _train.Path == null) return;

            float bogiePathOffset = _train.Path.GetOffsetAtPosition(transform.position);
            float trainOriginPathOffset = _train.OriginPathOffset;
            _offsetFromTrainAuthority = (bogiePathOffset - trainOriginPathOffset) * _train.DirectionSign;

            Vector3 splineRailPos = _train.Path.GetPosition(bogiePathOffset);
            Quaternion splineRotation = _train.Path.GetRotation(bogiePathOffset);
            _localSplineCorrection = Quaternion.Inverse(splineRotation) * (transform.position - splineRailPos);

            // The real failure is a projection clamped to a path end; a large spline correction alone is expected.
            const float boundaryEpsilon = 0.5f;
            bool onStartBoundary = bogiePathOffset <= boundaryEpsilon;
            bool onEndBoundary = bogiePathOffset >= _train.Path.TotalLength - boundaryEpsilon;

            if (onStartBoundary || onEndBoundary)
            {
                Debug.LogError(
                    $"[TrainBogie] '{name}': projected onto the path's {(onStartBoundary ? "START" : "END")} " +
                    $"boundary (offset={bogiePathOffset:F1}m of {_train.Path.TotalLength:F1}m total). " +
                    "This bogie almost certainly sits off the baked rail geometry — move the whole " +
                    "train further along the route.", this);
            }

            (Vector3 railPos, Quaternion rotation) = SampleRailAtCurrentOffset();
            _railPosition = railPos;
            _rotation = rotation;
            _smoothedHeight = _heightOffset;
        }

        private void Update()
        {
            if (_train == null || _train.Path == null) return;

            (Vector3 railTarget, Quaternion targetRotation) = SampleRailAtCurrentOffset();
            _rotation = targetRotation;

            if (_isLoadBearing)
            {
                _railPosition = railTarget;

                float heightT = TrainSpringMath.ExpSmoothFactor(_verticalSpringRate, Time.deltaTime);
                _smoothedHeight = Mathf.Lerp(_smoothedHeight, _heightOffset, heightT);

                transform.position = _railPosition + _rotation * Vector3.up * _smoothedHeight;
            }

            transform.rotation = _rotation;
        }

        /// <summary>
        /// Samples at CurrentPathOffset + _offsetFromTrainAuthority (a direct, sign-corrected distance),
        /// then applies the spline correction in the current rail rotation so it stays on track in curves.
        /// </summary>
        private (Vector3 railPosition, Quaternion rotation) SampleRailAtCurrentOffset()
        {
            double offset = _train.CurrentPathOffsetD + _offsetFromTrainAuthority;
            Quaternion rotation = _train.Path.GetRotation(offset);
            Vector3 railPosition = _train.Path.GetPosition(offset) + rotation * _localSplineCorrection;
            return (railPosition, rotation);
        }
    }
}