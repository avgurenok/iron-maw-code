using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Holds a procedural pose between retro ticks for systems that compute it every frame
    /// (sway, network interpolator): smoothing keeps running, but only the last tick's pose is shown.
    /// The pose is stored in <c>space</c> (CameraRoot for the viewmodel, player root for a remote
    /// held item), so the item moves smoothly with body/camera and only its own motion stutters.
    /// </summary>
    public struct RetroPoseHold
    {
        private Vector3 _position;
        private Quaternion _rotation;
        private bool _hasPose;

        /// <param name="space">null = local pose relative to the parent.</param>
        public void Apply(Transform target, Transform space, bool ticked)
        {
            if (ticked || !_hasPose)
            {
                Capture(target, space);
                return;
            }

            if (space == null)
            {
                target.SetLocalPositionAndRotation(_position, _rotation);
                return;
            }

            target.SetPositionAndRotation(space.TransformPoint(_position), space.rotation * _rotation);
        }

        public void Reset() => _hasPose = false;

        private void Capture(Transform target, Transform space)
        {
            if (space == null)
            {
                target.GetLocalPositionAndRotation(out _position, out _rotation);
            }
            else
            {
                _position = space.InverseTransformPoint(target.position);
                _rotation = Quaternion.Inverse(space.rotation) * target.rotation;
            }

            _hasPose = true;
        }
    }
}
