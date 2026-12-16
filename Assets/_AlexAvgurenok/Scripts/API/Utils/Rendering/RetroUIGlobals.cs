using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Feeds the retro overlay-UI shaders (Shaders/UI/RetroUI.cginc): overlay canvases have no camera, so
    /// _ScreenParams can't be trusted there. One RetroGrid pixel = screen height / RetroGrid.Height target pixels.
    /// </summary>
    public static class RetroUIGlobals
    {
        [NoAutoStaticsCleanup] private static readonly int ScreenId = Shader.PropertyToID("_RetroUIScreen");

        public static void Push(Vector2Int screen)
        {
            float pixelsPerGridPixel = screen.y / (float)RetroGrid.Height;
            Shader.SetGlobalVector(ScreenId, new Vector4(screen.x, screen.y, pixelsPerGridPixel, 0f));
        }

        /// <summary>False in edit mode: the shaders draw plain UI/Default and meshes need no retro margins.</summary>
        public static bool IsActive => Shader.GetGlobalVector(ScreenId).z > 0f;

        /// <summary>Shaders fall back to plain UI/Default output (edit mode).</summary>
        public static void Clear() => Shader.SetGlobalVector(ScreenId, Vector4.zero);
    }
}
