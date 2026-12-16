using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Marks a car's volume as a moving reference frame: any 3D SFX started inside rides along with
    /// the car instead of staying at its world spawn point. Put it on the car root; callers don't know about it.
    /// </summary>
    [DisallowMultipleComponent]
    public class AudioMotionFrameVolume : MonoBehaviour, IAudioMotionFrame
    {
        [Header("Hull Volume (local space)")]
        [SerializeField] private Vector3 _localCenter = Vector3.zero;
        [SerializeField] private Vector3 _localSize = new(3f, 4f, 20f);

        [Header("Padding (per axis, meters)")]
        [Tooltip("X: across the tracks, covers the footboard and shoulder but NOT a person running beside the train. " +
                 "Y: steps below and half a step above the roof. " +
                 "Z: along the tracks, half the coupling gap plus buffers. Padded boxes " +
                 "of adjacent cars must visibly overlap in the gizmo.")]
        [SerializeField] private Vector3 _padding = new(0.6f, 1.0f, 1.5f);

        private IAudioMotionFrameService _frameService;

        public Transform Root => transform;

        private void Awake() => ServiceLocator.TryResolve(out _frameService);

        private void OnEnable() => _frameService?.RegisterMotionFrame(this);

        private void OnDisable() => _frameService?.UnregisterMotionFrame(this);

        // Chebyshev distance in normalized box space: exactly 1.0 is the outer face of the padding.
        public bool TryGetContainmentScore(Vector3 worldPosition, out float score)
        {
            score = float.MaxValue;

            Vector3 delta = transform.InverseTransformPoint(worldPosition) - _localCenter;
            Vector3 half = _localSize * 0.5f + _padding;

            float normalized = Mathf.Max(
                Mathf.Abs(delta.x) / Mathf.Max(0.001f, half.x),
                Mathf.Max(
                    Mathf.Abs(delta.y) / Mathf.Max(0.001f, half.y),
                    Mathf.Abs(delta.z) / Mathf.Max(0.001f, half.z)));

            if (normalized > 1f) return false;

            score = normalized;
            return true;
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;

            Gizmos.color = new Color(0.35f, 0.9f, 1f, 0.9f);
            Gizmos.DrawWireCube(_localCenter, _localSize);

            Gizmos.color = new Color(0.35f, 0.9f, 1f, 0.3f);
            Gizmos.DrawWireCube(_localCenter, _localSize + _padding * 2f);
        }
    }
}
