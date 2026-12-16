using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws every material of the "IRON MAW/PSX Lit Fog Pierce" shader right AFTER Volumetric Fog 2 (which runs after
    /// the transparents), so those surfaces read through the haze at any distance while staying plain opaque (Owl face,
    /// Hunter) and the black core of the Persecutor's head (BlackHole.shader's "Core" pass; its lens pass runs BEFORE this feature, at 501: the lens warps a frame copy and must not see the core).
    /// The shader's only color pass is tagged FogPierce, so the regular opaque pass skips it; other submeshes
    /// of the same renderer (the Owl body) are drawn and fogged as usual. Depth-tested against the camera depth, so
    /// walls and the train still hide them; runs before post-processing, so the grade and dither still apply.
    /// An empty list costs one empty renderer list.
    /// </summary>
    public class FogPierceRendererFeature : ScriptableRendererFeature
    {
        [Tooltip("Must be later than Volumetric Fog 2's event, or the fog covers the surfaces.")]
        [SerializeField] private RenderPassEvent _passEvent = RenderPassEvent.AfterRenderingTransparents + 2;

        [System.NonSerialized] private FogPiercePass _pass;

        public override void Create() => _pass = new FogPiercePass { renderPassEvent = _passEvent };

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraType type = renderingData.cameraData.cameraType;
            if (type != CameraType.Game && type != CameraType.SceneView) return;
            renderer.EnqueuePass(_pass);
        }

        // Lazy: ShaderTagId(string) may not run in a ScriptableObject field initializer.
        [NoAutoStaticsCleanup]
        private static List<ShaderTagId> _shaderTagIds;
        private static List<ShaderTagId> ShaderTagIds => _shaderTagIds ??= new List<ShaderTagId> { new ShaderTagId("FogPierce") };

        private class PassData
        {
            public RendererListHandle RendererList;
        }

        private class FogPiercePass : ScriptableRenderPass
        {
            public FogPiercePass() => profilingSampler = new ProfilingSampler("Fog Pierce (after fog)");

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                if (!resources.activeColorTexture.IsValid() || !resources.activeDepthTexture.IsValid()) return;

                using var builder = renderGraph.AddRasterRenderPass<PassData>("Fog Pierce (after fog)", out PassData passData, profilingSampler);

                var filtering = new FilteringSettings(RenderQueueRange.all, ~0);
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(
                    ShaderTagIds, renderingData, cameraData, lightData, cameraData.defaultOpaqueSortFlags);
                var listParams = new RendererListParams(renderingData.cullResults, drawing, filtering);
                passData.RendererList = renderGraph.CreateRendererList(listParams);
                if (!passData.RendererList.IsValid()) return;

                builder.UseRendererList(passData.RendererList);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                    context.cmd.DrawRendererList(data.RendererList));
            }
        }
    }
}
