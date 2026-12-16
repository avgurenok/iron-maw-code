using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The vignette drawn by DitherRendererFeature at game resolution (posterized + Bayer). The profile's URP Vignette
    /// stays as the authoring/data slot but is inactive (URP would draw a smooth native gradient);
    /// GlobalVolumeCompositor publishes the combined values here every frame it owns the volume.
    /// </summary>
    public static partial class PixelVignette
    {
        [AutoStaticsCleanup] public static float Intensity { get; private set; }
        [AutoStaticsCleanup] public static Color Color { get; private set; } = Color.black;
        [AutoStaticsCleanup] public static float Smoothness { get; private set; } = 0.45f;
        [AutoStaticsCleanup] public static Vector2 Center { get; private set; } = new(0.5f, 0.5f);
        [AutoStaticsCleanup] public static bool Rounded { get; private set; }

        public static void Set(float intensity, Color color, float smoothness, Vector2 center, bool rounded)
        {
            Intensity = Mathf.Clamp01(intensity);
            Color = color;
            Smoothness = smoothness;
            Center = center;
            Rounded = rounded;
        }
    }
}
