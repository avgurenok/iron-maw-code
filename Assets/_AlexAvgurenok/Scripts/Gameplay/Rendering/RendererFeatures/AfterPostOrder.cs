using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Fixed order of the passes after URP post-processing. URP sorts passes by event, so offsets on one base event pin
    /// the order no matter where each feature sits in Web_Renderer's list:
    /// ghost bodies (base, GhostBodyRendererFeature) -> pixel vignette -> HUD canvas -> dither/quantize.
    /// The HUD lands above the world, the screen effects and the vignette, and still goes through the 270p dither.
    /// Nothing may be recorded below the base event: URP records it before its own post pass and it gets graded.
    /// </summary>
    public static class AfterPostOrder
    {
        public const RenderPassEvent Base = RenderPassEvent.AfterRenderingPostProcessing;
        public const RenderPassEvent Vignette = Base + 1;
        public const RenderPassEvent Hud = Base + 2;
        public const RenderPassEvent Dither = Base + 3;
    }
}
