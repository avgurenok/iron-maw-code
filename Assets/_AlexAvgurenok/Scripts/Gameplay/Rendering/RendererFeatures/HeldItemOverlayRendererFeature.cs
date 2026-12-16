using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws items on the overlay layer (HeldItemClipDetector moves a renderer there when it clips
    /// into geometry) with two passes, replacing the regular opaque pass for that layer, which is
    /// excluded from m_OpaqueLayerMask/m_TransparentLayerMask on Web_Renderer and PC_Renderer:
    ///   1) Honest: normal LessEqual depth test, so self-occlusion stays correct; marks winning pixels with StencilBit.
    ///   2) Patch: stencil NotEqual StencilBit, ZTest Always, ZWrite off; draws only where a wall hides the item.
    /// A single ZTest Always/Greater pass breaks self-occlusion on any non-convex mesh: after the honest
    /// pass the depth buffer holds the item's own near face, so its far faces look "occluded" too. Only
    /// the stencil tells "hidden by a wall" from "hidden by its own near face".
    /// Patch runs before post-processing so grading applies to it. Self-occlusion inside fully hidden
    /// regions is imperfect, an accepted limit of the technique.
    /// Both passes are skipped while HeldItemClipDetector.ActiveOverlayCount is zero, i.e. most frames.
    /// Lighting is unchanged since the material is unchanged.
    /// </summary>
    public class HeldItemOverlayRendererFeature : ScriptableRendererFeature
    {
        // URP StencilUsage reserves bits [0,3] for user code; unused elsewhere here (ForwardPlus, not Deferred).
        private const int StencilBit = 1 << 3;

        [Tooltip("Layer(s) this feature draws. In this project exactly HeldItem_Overlay, the same " +
                 "index as HeldItemCameraSetup.OverlayLayer.")]
        [SerializeField] private LayerMask _overlayLayerMask;

        [SerializeField] private RenderPassEvent _honestPassEvent = RenderPassEvent.AfterRenderingOpaques;
        [SerializeField] private RenderPassEvent _patchPassEvent = RenderPassEvent.AfterRenderingTransparents;

        private HonestPass _honestPass;
        private PatchPass _patchPass;

        public override void Create()
        {
            _honestPass = new HonestPass(_overlayLayerMask) { renderPassEvent = _honestPassEvent };
            _patchPass = new PatchPass(_overlayLayerMask) { renderPassEvent = _patchPassEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_overlayLayerMask.value == 0) return;
            if (HeldItemClipDetector.ActiveOverlayCount <= 0) return;

            renderer.EnqueuePass(_honestPass);
            renderer.EnqueuePass(_patchPass);
        }

        // Lazy, not a field initializer: ShaderTagId(string) calls Shader.TagToID, which Unity forbids
        // in ScriptableObject constructors/field initializers.
        [NoAutoStaticsCleanup]
        private static List<ShaderTagId> _shaderTagIds;
        private static List<ShaderTagId> ShaderTagIds => _shaderTagIds ??= new List<ShaderTagId>
        {
            new ShaderTagId("UniversalForwardOnly"),
            new ShaderTagId("UniversalForward"),
            new ShaderTagId("SRPDefaultUnlit"),
        };

        private class DrawPassData
        {
            public RendererListHandle RendererList;
        }

        private static RendererListHandle BuildRendererList(RenderGraph renderGraph, ContextContainer frameData,
            LayerMask layerMask, RenderStateBlock stateBlock, SortingCriteria sortingCriteria)
        {
            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();

            FilteringSettings filteringSettings = new(RenderQueueRange.all, layerMask);
            DrawingSettings drawingSettings = RenderingUtils.CreateDrawingSettings(
                ShaderTagIds, renderingData, cameraData, lightData, sortingCriteria);

            NativeArray<ShaderTagId> tagValues = new(1, Allocator.Temp);
            tagValues[0] = ShaderTagId.none;
            NativeArray<RenderStateBlock> stateBlocks = new(1, Allocator.Temp);
            stateBlocks[0] = stateBlock;

            RendererListParams listParams = new(renderingData.cullResults, drawingSettings, filteringSettings)
            {
                tagValues = tagValues,
                stateBlocks = stateBlocks,
                isPassTagName = false
            };
            return renderGraph.CreateRendererList(listParams);
        }

        /// <summary>Honest depth test plus a stencil mark on winning pixels.</summary>
        private class HonestPass : ScriptableRenderPass
        {
            private readonly LayerMask _layerMask;
            private readonly RenderStateBlock _markState;

            public HonestPass(LayerMask layerMask)
            {
                _layerMask = layerMask;
                profilingSampler = new ProfilingSampler("HeldItem Overlay (Honest)");

                // Depth state comes from the material; stencil Always/Replace marks pixels that won the depth test.
                var stencilState = new StencilState(true,
                    0x00, (byte)StencilBit,
                    CompareFunction.Always, StencilOp.Replace, StencilOp.Keep, StencilOp.Keep,
                    CompareFunction.Always, StencilOp.Replace, StencilOp.Keep, StencilOp.Keep);

                _markState = new RenderStateBlock(RenderStateMask.Stencil)
                {
                    stencilState = stencilState,
                    stencilReference = StencilBit
                };
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();

                using var builder = renderGraph.AddRasterRenderPass<DrawPassData>("HeldItem Overlay (Honest)", out DrawPassData passData, profilingSampler);

                passData.RendererList = BuildRendererList(renderGraph, frameData, _layerMask, _markState, cameraData.defaultOpaqueSortFlags);
                if (!passData.RendererList.IsValid())
                    return;

                builder.UseAllGlobalTextures(true);
                builder.UseRendererList(passData.RendererList);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.ReadWrite);

                builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(data.RendererList);
                });
            }
        }

        /// <summary>Draws over the scene only where Honest marked nothing (occluded by something else).</summary>
        private class PatchPass : ScriptableRenderPass
        {
            private readonly LayerMask _layerMask;
            private readonly RenderStateBlock _patchState;

            public PatchPass(LayerMask layerMask)
            {
                _layerMask = layerMask;
                profilingSampler = new ProfilingSampler("HeldItem Overlay (Patch)");

                var stencilState = new StencilState(true,
                    (byte)StencilBit, 0x00,
                    CompareFunction.NotEqual, StencilOp.Keep, StencilOp.Keep, StencilOp.Keep,
                    CompareFunction.NotEqual, StencilOp.Keep, StencilOp.Keep, StencilOp.Keep);

                _patchState = new RenderStateBlock(RenderStateMask.Depth | RenderStateMask.Stencil)
                {
                    depthState = new DepthState(false, CompareFunction.Always),
                    stencilState = stencilState,
                    stencilReference = StencilBit
                };
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

                using var builder = renderGraph.AddRasterRenderPass<DrawPassData>("HeldItem Overlay (Patch)", out DrawPassData passData, profilingSampler);

                passData.RendererList = BuildRendererList(renderGraph, frameData, _layerMask, _patchState, SortingCriteria.CommonTransparent);

                if (!passData.RendererList.IsValid())
                    return;

                builder.UseAllGlobalTextures(true);
                builder.UseRendererList(passData.RendererList);
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0);
                // ZWrite off: the patch is physically behind what's in the buffer, so writing its depth would be wrong.
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Read);

                builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(data.RendererList);
                });
            }
        }
    }
}
