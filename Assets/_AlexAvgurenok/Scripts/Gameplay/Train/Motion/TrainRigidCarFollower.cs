using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Drives a single rigid car (the Locomotive model) along TrainPath. Front and rear bogies sit on
    /// the path centerline, the root lies on the chord between them and faces along it, like a real
    /// body on two trucks; bogie pivots separately turn to the local tangent.
    /// The root moves via transform; TrainAuthority's kinematic Rigidbody syncs to it in FixedUpdate.
    /// Bogie offsets come from their prefab positions (root local Z), so nothing needs re-measuring.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    [RequireComponent(typeof(TrainAuthority))]
    public class TrainRigidCarFollower : MonoBehaviour
    {
        [Header("Bogies (pivots in the model)")]
        [SerializeField, RequiredValue] private Transform _frontBogie;
        [SerializeField, RequiredValue] private Transform _rearBogie;
        [Tooltip("Extra bogies in between; they only turn to the tangent.")]
        [SerializeField] private Transform[] _extraBogies = System.Array.Empty<Transform>();

        [Header("Height")]
        [Tooltip("Root lift above the path centerline, m. The centerline sits at tile ground level while " +
                 "wheels must rest on the rail head; this is its height (see RailTileSetSO.RailTopHeight).")]
        [SerializeField] private float _railHeight = 0.2f;

        private TrainAuthority _train;

        private float _frontLocalZ;
        private float _rearLocalZ;
        private float[] _extraLocalZ;

        private Quaternion _frontLocalRotation;
        private Quaternion _rearLocalRotation;
        private Quaternion[] _extraLocalRotations;

        private bool _isReady;

        private void Awake() => _train = GetComponent<TrainAuthority>();

        private void Start()
        {
            if (_train.Path == null || _frontBogie == null || _rearBogie == null)
            {
                Debug.LogError($"[{nameof(TrainRigidCarFollower)}] '{name}': path or bogies missing — train will not follow the rails.", this);
                return;
            }

            _frontLocalZ = transform.InverseTransformPoint(_frontBogie.position).z;
            _rearLocalZ = transform.InverseTransformPoint(_rearBogie.position).z;
            _frontLocalRotation = _frontBogie.localRotation;
            _rearLocalRotation = _rearBogie.localRotation;

            _extraLocalZ = new float[_extraBogies.Length];
            _extraLocalRotations = new Quaternion[_extraBogies.Length];
            for (int i = 0; i < _extraBogies.Length; i++)
            {
                if (_extraBogies[i] == null) continue;
                _extraLocalZ[i] = transform.InverseTransformPoint(_extraBogies[i].position).z;
                _extraLocalRotations[i] = _extraBogies[i].localRotation;
            }

            if (Mathf.Abs(_frontLocalZ - _rearLocalZ) < 0.5f)
            {
                Debug.LogError($"[{nameof(TrainRigidCarFollower)}] '{name}': front/rear bogies are {Mathf.Abs(_frontLocalZ - _rearLocalZ):F2} m apart — need a real wheelbase.", this);
                return;
            }

            _isReady = true;
            Follow();
        }

        // Not LateUpdate: riders sync to anchors in Update and need this frame's pose. Runs after TrainAuthority (-600).
        private void Update()
        {
            if (_isReady) Follow();
        }

        private void Follow()
        {
            TrainPath path = _train.Path;
            float sign = _train.DirectionSign;

            // Before network spawn CurrentPathOffset is unseeded; stay at the scene placement.
            double origin = _train.IsSpawned ? _train.CurrentPathOffsetD : _train.OriginPathOffset;

            double frontOffset = origin + _frontLocalZ * sign;
            double rearOffset = origin + _rearLocalZ * sign;

            Vector3 front = path.GetPosition(frontOffset);
            Vector3 rear = path.GetPosition(rearOffset);
            Vector3 chord = front - rear;
            if (chord.sqrMagnitude < 0.0001f) return;

            Vector3 up = Vector3.Slerp(path.GetRotation(frontOffset) * Vector3.up,
                                       path.GetRotation(rearOffset) * Vector3.up, 0.5f);
            Quaternion rotation = Quaternion.LookRotation(chord, up);

            // The root (local Z = 0) sits on the chord in proportion to its place between the bogies.
            float t = -_rearLocalZ / (_frontLocalZ - _rearLocalZ);
            Vector3 position = Vector3.LerpUnclamped(rear, front, t) + rotation * Vector3.up * _railHeight;

            transform.SetPositionAndRotation(position, rotation);

            AlignBogie(_frontBogie, _frontLocalRotation, path, frontOffset, sign);
            AlignBogie(_rearBogie, _rearLocalRotation, path, rearOffset, sign);
            for (int i = 0; i < _extraBogies.Length; i++)
            {
                if (_extraBogies[i] != null)
                {
                    AlignBogie(_extraBogies[i], _extraLocalRotations[i], path, origin + _extraLocalZ[i] * sign, sign);
                }
            }
        }

        /// <summary>Turns the bogie to the path tangent at its point (rotation only; position comes from the body).</summary>
        private void AlignBogie(Transform bogie, Quaternion authoredLocalRotation, TrainPath path, double offset, float sign)
        {
            Quaternion tangent = path.GetRotation(offset);
            if (sign < 0f) tangent *= Quaternion.Euler(0f, 180f, 0f);

            Transform parent = bogie.parent;
            Quaternion parentRotation = parent != null ? parent.rotation : Quaternion.identity;
            // authoredLocalRotation is the pivot's prefab pose relative to its parent on straight track.
            bogie.rotation = tangent * Quaternion.Inverse(transform.rotation) * parentRotation * authoredLocalRotation;
        }
    }
}
