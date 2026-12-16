using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Publishes the REAL sizes of this camera's shadow atlases to PSX Lit (_PSX_ShadowAtlasSizes:
    /// xy = main light, zw = additional lights), right after URP renders them, so the shader can snap
    /// shadow lookups to texel centres (hard, pixel-stepped shadow edges).
    ///
    /// Why a renderer feature and not something simpler (each of these was tried and broke):
    ///  • GetDimensions() in the shader: on WebGL it becomes a second plain sampler2D on the shadowmap
    ///    next to the sampler2DShadow, and WebGL rejects every PSX draw call (objects invisible).
    ///  • URP's _MainLightShadowmapSize / _AdditionalShadowmapSize: URP only fills them when soft
    ///    shadows are supported. Ours are hard, so they are 0 and PSX stopped receiving shadows.
    ///  • Reading the global shadowmap textures once per frame from C#: with several cameras per frame
    ///    the last one (UI, previews) leaves URP's 4x4 empty shadowmap bound, so the sizes came out 4x4.
    ///  • Sizes from the URP asset: the additional-lights atlas is trimmed per frame to the used slices.
    /// A missing atlas (no shadows this camera) publishes 0, and the shader then skips the snap.
    /// </summary>
    public sealed class PSXShadowAtlasSizeFeature : ScriptableRendererFeature
    {
        private sealed class Pass : ScriptableRenderPass
        {
            private static readonly int SizesId = Shader.PropertyToID("_PSX_ShadowAtlasSizes");

            private sealed class PassData
            {
                public TextureHandle Main;
                public TextureHandle Additional;
            }

            public Pass() => renderPassEvent = RenderPassEvent.AfterRenderingShadows;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();

                using var builder = renderGraph.AddUnsafePass<PassData>("PSX Shadow Atlas Sizes", out PassData data);
                data.Main = resources.mainShadowsTexture;
                data.Additional = resources.additionalShadowsTexture;
                if (data.Main.IsValid()) builder.UseTexture(data.Main);
                if (data.Additional.IsValid()) builder.UseTexture(data.Additional);

                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext context) =>
                {
                    var sizes = Vector4.zero;
                    if (d.Main.IsValid())
                    {
                        RTHandle main = d.Main;
                        if (main?.rt != null) { sizes.x = main.rt.width; sizes.y = main.rt.height; }
                    }
                    if (d.Additional.IsValid())
                    {
                        RTHandle additional = d.Additional;
                        if (additional?.rt != null) { sizes.z = additional.rt.width; sizes.w = additional.rt.height; }
                    }
                    context.cmd.SetGlobalVector(SizesId, sizes);
                });
            }
        }

        private Pass _pass;

        public override void Create() => _pass = new Pass();

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData) =>
            renderer.EnqueuePass(_pass);
    }
}
