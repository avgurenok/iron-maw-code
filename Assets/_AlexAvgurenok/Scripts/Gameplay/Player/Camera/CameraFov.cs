using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Horizontal-FOV authoring. Designer values are horizontal degrees at 16:9; Camera.fieldOfView is vertical.
    /// Wider screens get Hor+ (vertical held at the 16:9 value), narrower ones (tall browser windows) keep the
    /// horizontal value, so the view never collapses into a tube.
    /// </summary>
    public static class CameraFov
    {
        public const float ReferenceAspect = 16f / 9f;

        public static float EffectiveAspect(Camera camera) => Mathf.Min(camera.aspect, ReferenceAspect);

        public static float HorizontalToVertical(float horizontalDegrees, float aspect) =>
            2f * Mathf.Atan(Mathf.Tan(horizontalDegrees * 0.5f * Mathf.Deg2Rad) / aspect) * Mathf.Rad2Deg;

        public static float VerticalToHorizontal(float verticalDegrees, float aspect) =>
            2f * Mathf.Atan(Mathf.Tan(verticalDegrees * 0.5f * Mathf.Deg2Rad) * aspect) * Mathf.Rad2Deg;

        /// <summary>Vertical fieldOfView for this camera's current aspect.</summary>
        public static float ToCameraVertical(Camera camera, float horizontalDegrees) =>
            HorizontalToVertical(horizontalDegrees, EffectiveAspect(camera));

        /// <summary>The camera's current FOV in authoring (horizontal) degrees.</summary>
        public static float CurrentHorizontal(Camera camera) =>
            VerticalToHorizontal(camera.fieldOfView, EffectiveAspect(camera));
    }
}
