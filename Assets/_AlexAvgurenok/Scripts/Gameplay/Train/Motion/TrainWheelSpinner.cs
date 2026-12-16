using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Spins one wheel mesh around local X by the distance its bogie actually traveled along the rail,
    /// which naturally accounts for curves. One instance per wheel mesh.
    /// </summary>
    [DefaultExecutionOrder(70)] // after TrainBogie (-50) has written this frame's RailPosition
    public class TrainWheelSpinner : MonoBehaviour
    {
        [Tooltip("The bogie this wheel belongs to — distance traveled is measured from its RailPosition.")]
        [SerializeField, RequiredValue] private TrainBogie _bogie;
        [Tooltip("Wheel diameter in Unity units (meters). Measured prototype value ≈ 3.05.")]
        [SerializeField] private float _wheelDiameter = 3.05f;

        private Vector3 _lastRailPosition;
        private bool _initialized;

        private void Start()
        {
            if (_bogie == null)
            {
                Debug.LogError($"[TrainWheelSpinner] '{name}': missing bogie reference.", this);
                return;
            }

            _lastRailPosition = _bogie.RailPosition;
            _initialized = true;
        }

        private void Update()
        {
            if (!_initialized) return;

            Vector3 railPosition = _bogie.RailPosition;
            float distance = WorldOrigin.IsJump(railPosition - _lastRailPosition) ? 0f : Vector3.Distance(railPosition, _lastRailPosition);
            _lastRailPosition = railPosition;

            if (distance <= 0f) return;

            float circumference = Mathf.PI * _wheelDiameter;
            float degreesThisFrame = distance / circumference * 360f;

            // X+ = forward, per the measured mesh convention — train doesn't reverse yet, so no sign flip needed.
            transform.Rotate(Vector3.right, degreesThisFrame, Space.Self);
        }
    }
}