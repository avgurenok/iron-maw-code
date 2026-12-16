using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Restores HDR on the Scene view camera after switching Draw Mode back to Shaded.
    /// SceneView only re-copies allowHDR from a main camera, and in edit mode we have none
    /// (the player camera spawns at runtime, see <see cref="Avgurenok.API.MainCameraTag"/>),
    /// so the flag sticks at false: LDR clips above 1.0, killing Bloom and skewing tonemapping.
    /// URP reads allowHDR after beginCameraRendering, so the fix lands in the same frame.
    /// </summary>
    [InitializeOnLoad]
    internal static class SceneViewHdrKeeper
    {
        static SceneViewHdrKeeper()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.SceneView || camera.allowHDR) return;

            // The rendering camera is not necessarily lastActiveSceneView's, so find its owner.
            foreach (SceneView view in SceneView.sceneViews)
            {
                if (view.camera != camera) continue;
                if (view.sceneLighting && SupportsHdr(view.cameraMode.drawMode)) camera.allowHDR = true;
                return;
            }
        }

        // Mirrors internal SceneView.DoesCameraDrawModeSupportHDR. Unlit is Textured with
        // sceneLighting = false, so lighting is checked separately by the caller.
        private static bool SupportsHdr(DrawCameraMode mode) =>
            mode == DrawCameraMode.Textured || mode == DrawCameraMode.TexturedWire;
    }
}
