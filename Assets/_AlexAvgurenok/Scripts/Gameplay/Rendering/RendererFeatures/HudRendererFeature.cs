using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws the local player's HUD canvas (HudCanvas, on the HUD layer, which Web_Renderer's prepass/opaque/transparent
    /// masks skip) after post-processing and the pixel vignette, right before the dither (<see cref="AfterPostOrder"/>):
    /// the HUD is part of the 270p frame and gets the dither, but never the color grade, and nothing in the world, no
    /// screen effect and no vignette covers it. No depth attachment, so walls and held items nearer than the canvas plane
    /// never hide it. Set up by IRON MAW/Player/Setup HUD.
    /// </summary>
    public class HudRendererFeature : ScriptableRendererFeature
    {
        [Tooltip("Exactly the HUD layer, set by IRON MAW/Player/Setup HUD.")]
        [SerializeField] private LayerMask _layerMask;

        [System.NonSerialized] private HudPass _pass;

        public override void Create() => _pass = new HudPass
        {
            renderPassEvent = AfterPostOrder.Hud,
            // A texture target keeps the flipped projection valid (see RecordRenderGraph).
            requiresIntermediateTexture = true
        };

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_layerMask.value == 0 || renderingData.cameraData.cameraType != CameraType.Game) return;
            _pass.LayerMask = _layerMask;
            renderer.EnqueuePass(_pass);
        }

        // Lazy: ShaderTagId(string) may not run in a ScriptableObject field initializer.
        [NoAutoStaticsCleanup]
        private static List<ShaderTagId> _shaderTagIds;
        private static List<ShaderTagId> ShaderTagIds => _shaderTagIds ??= new List<ShaderTagId>
        {
            new ShaderTagId("SRPDefaultUnlit"), // UI/Default has no LightMode
            new ShaderTagId("UniversalForwardOnly"),
            new ShaderTagId("UniversalForward"),
        };

        private class PassData
        {
            public RendererListHandle RendererList;
            public Matrix4x4 View;
            public Matrix4x4 Projection;
        }

        private class HudPass : ScriptableRenderPass
        {
            private const string PassName = "IRON MAW HUD";

            public LayerMask LayerMask;

            public HudPass() => profilingSampler = new ProfilingSampler(PassName);

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                if (resources.isActiveTargetBackBuffer || !resources.activeColorTexture.IsValid()) return;

                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                using var builder = renderGraph.AddRasterRenderPass<PassData>(PassName, out PassData passData, profilingSampler);

                var filtering = new FilteringSettings(RenderQueueRange.all, LayerMask);
                // Canvas sorting order first: the screen effects (< 0) stay under the HUD (>= 0).
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(
                    ShaderTagIds, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent);
                passData.RendererList = renderGraph.CreateRendererList(
                    new RendererListParams(renderingData.cullResults, drawing, filtering));
                if (!passData.RendererList.IsValid()) return;

                // Post-processing leaves full-screen matrices bound: put the camera's back. The target is always a
                // texture here (requiresIntermediateTexture), so the projection is the flipped one.
                passData.View = cameraData.GetViewMatrix();
                passData.Projection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true);

                builder.AllowGlobalStateModification(true);
                builder.UseRendererList(passData.RendererList);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    RenderingUtils.SetViewAndProjectionMatrices(context.cmd, data.View, data.Projection, false);
                    context.cmd.DrawRendererList(data.RendererList);
                });
            }
        }
    }
}
