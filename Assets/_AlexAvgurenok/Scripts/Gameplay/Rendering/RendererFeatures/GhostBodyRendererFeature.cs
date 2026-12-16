using System.Collections.Generic;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws ghost bodies (PlayerBodyDamageView moves them to the GhostBody layer, which is excluded from the prepass,
    /// opaque and transparent masks of Web_Renderer) right after post-processing, so the ghost's black-and-white grade
    /// never reaches them: other ghosts keep their own hair color. Depth-tested against the camera depth, so walls
    /// still hide them. URP records custom passes below AfterRenderingPostProcessing BEFORE its post pass, so the event
    /// must be at least that; it is the base of <see cref="AfterPostOrder"/>: the vignette, HUD and dither follow it.
    /// Enqueued only while the local player is a ghost and only for game cameras: zero cost otherwise.
    /// Unlit materials only make sense here (no lights, fog or grade apply after post).
    /// </summary>
    public class GhostBodyRendererFeature : ScriptableRendererFeature
    {
        [Tooltip("Layer(s) this feature draws: exactly GhostBody, set by IRON MAW/Player/Setup Ghost.")]
        [SerializeField] private LayerMask _layerMask;

        [Tooltip("At least AfterRenderingPostProcessing: anything earlier is recorded before URP's post pass and gets graded.")]
        [SerializeField] private RenderPassEvent _passEvent = RenderPassEvent.AfterRenderingPostProcessing;

        [System.NonSerialized] private GhostBodyPass _pass;

        public override void Create() => _pass = new GhostBodyPass { renderPassEvent = _passEvent };

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_layerMask.value == 0 || !PlayerGhost.LocalIsGhost) return;
            if (renderingData.cameraData.cameraType != CameraType.Game) return;
            _pass.LayerMask = _layerMask;
            renderer.EnqueuePass(_pass);
        }

        // Lazy: ShaderTagId(string) may not run in a ScriptableObject field initializer.
        [NoAutoStaticsCleanup]
        private static List<ShaderTagId> _shaderTagIds;
        private static List<ShaderTagId> ShaderTagIds => _shaderTagIds ??= new List<ShaderTagId>
        {
            new ShaderTagId("UniversalForwardOnly"),
            new ShaderTagId("UniversalForward"),
            new ShaderTagId("SRPDefaultUnlit"),
        };

        private class PassData
        {
            public RendererListHandle RendererList;
            public Matrix4x4 View;
            public Matrix4x4 Projection;
        }

        private class GhostBodyPass : ScriptableRenderPass
        {
            public LayerMask LayerMask;

            public GhostBodyPass() => profilingSampler = new ProfilingSampler("Ghost Bodies (post-grade)");

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                // The scene's depth: after post the active depth may be the back buffer's, which holds nothing.
                TextureHandle depth = resources.cameraDepth.IsValid() ? resources.cameraDepth : resources.activeDepthTexture;
                if (!resources.activeColorTexture.IsValid() || !depth.IsValid()) return;

                using var builder = renderGraph.AddRasterRenderPass<PassData>("Ghost Bodies (post-grade)", out PassData passData, profilingSampler);

                var filtering = new FilteringSettings(RenderQueueRange.all, LayerMask);
                DrawingSettings drawing = RenderingUtils.CreateDrawingSettings(
                    ShaderTagIds, renderingData, cameraData, lightData, cameraData.defaultOpaqueSortFlags);
                var listParams = new RendererListParams(renderingData.cullResults, drawing, filtering);
                passData.RendererList = renderGraph.CreateRendererList(listParams);
                if (!passData.RendererList.IsValid()) return;

                // Post-processing leaves full-screen matrices bound: put the camera's back. The game camera always
                // renders into a texture (the 270p target or the intermediate), so the projection is the flipped one.
                passData.View = cameraData.GetViewMatrix();
                passData.Projection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true);

                builder.AllowGlobalStateModification(true);
                builder.UseRendererList(passData.RendererList);
                builder.SetRenderAttachment(resources.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    RenderingUtils.SetViewAndProjectionMatrices(context.cmd, data.View, data.Projection, false);
                    context.cmd.DrawRendererList(data.RendererList);
                });
            }
        }
    }
}
