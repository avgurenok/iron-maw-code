namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One independent contributor to the local player's camera distortion (shake/lean/FOV
    /// pull-in). Implementors stay fully independent of each other — VoidDreadCameraFX doesn't
    /// know Adrenalin exists and vice versa. CameraEffectsCompositor is the only thing that
    /// sums them and hands PlayerCameraController one final number per channel.
    /// </summary>
    public interface ICameraEffectSource
    {
        UnityEngine.Vector3 ShakeOffset { get; }
        float LeanRollDegrees { get; }
        /// <summary>Horizontal degrees at 16:9 (see CameraFov).</summary>
        float FOVDeltaDegrees { get; }
    }
}