using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Takes the local camera off the head (PlayerCameraController.ViewOverride): mouse look, headbob and crouch height
    /// stop and CameraRoot is placed at the returned world pose. FOV and camera FX keep running.
    /// </summary>
    public interface ICameraViewOverride
    {
        /// <param name="pitchDegrees">View pitch (positive is down): kept so free look resumes from it.</param>
        bool TryGetView(out Pose view, out float pitchDegrees, out float fovDeltaDegrees);
    }
}
