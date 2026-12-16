using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single point PlayerCameraController reads for combined shake/lean/FOV distortion.
    /// Sums contributions from independent ICameraEffectSource components (VoidDreadCameraFX,
    /// future sources) without any of them knowing about each other.
    ///
    /// Sources register themselves in OnNetworkSpawn/Awake and unregister on despawn/destroy —
    /// this class holds no opinion on their lifetime, it only sums whatever is currently registered.
    /// Lives on the same rig as PlayerCameraController, local-player-only by construction (nothing
    /// here runs network logic, so no ownership gating is needed at this level).
    /// </summary>
    public class CameraEffectsCompositor : MonoBehaviour
    {
        private readonly List<ICameraEffectSource> _sources = new();

        public void Register(ICameraEffectSource source)
        {
            if (!_sources.Contains(source)) _sources.Add(source);
        }

        public void Unregister(ICameraEffectSource source) => _sources.Remove(source);

        public Vector3 CombinedShakeOffset()
        {
            Vector3 sum = Vector3.zero;
            foreach (var source in _sources) sum += source.ShakeOffset;
            return sum;
        }

        public float CombinedLeanRollDegrees()
        {
            float sum = 0f;
            foreach (var source in _sources) sum += source.LeanRollDegrees;
            return sum;
        }

        public float CombinedFOVDeltaDegrees()
        {
            float sum = 0f;
            foreach (var source in _sources) sum += source.FOVDeltaDegrees;
            return sum;
        }
    }
}