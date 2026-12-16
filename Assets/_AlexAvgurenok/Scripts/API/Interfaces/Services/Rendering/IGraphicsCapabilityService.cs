using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Single source of truth for what this GPU can physically do. Created FIRST in Bootstrapper, because some
    /// decisions (mip limit, FrameSettings overrides) must happen before scenes load and before the first frame.
    ///
    /// Tier only controls how much decoration we allow. Technology decisions ("is volumetric fog possible at all")
    /// use the specific boolean flags, NOT the tier: a 24 GB card lacking a hardware feature must be refused
    /// just like a 2 GB Kepler.
    /// </summary>
    public interface IGraphicsCapabilityService : IService
    {
        GraphicsCapabilityTier Tier { get; }

        /// <summary>
        /// SystemInfo.supportsRenderTargetArrayIndexFromVertexShader. HDRP checks exactly this in
        /// FogVolumeAndVFXVoxelizationPass and spams LogError every frame on false instead of disabling fog.
        /// Always false before Maxwell (GTX 9xx).
        /// </summary>
        bool SupportsVolumetricFog { get; }

        /// <summary>VRS requires D3D12 + Turing or newer. Dead weight on the D3D11 fallback.</summary>
        bool SupportsVariableRateShading { get; }

        /// <summary>
        /// Whether purely decorative fullscreen passes (dither/scanlines/glitch) are allowed. Not on Minimal: they add
        /// fullscreen frame copies and their shaders are first to break on old drivers. Passes that carry gameplay
        /// information (interactable outlines, world marks) are NOT gated by this, or the game becomes unplayable.
        /// </summary>
        bool SupportsDecorativeFullscreenPasses { get; }

        int VideoMemoryMB { get; }
        int ShaderLevel { get; }

        /// <summary>The shader actually runs on this GPU. Cached.</summary>
        bool IsUsable(Shader shader);

        /// <summary>The material and its shader actually run on this GPU. Cached.</summary>
        bool IsUsable(Material material);

        /// <summary>Human-readable report, logged once at startup for diagnosing player logs.</summary>
        string BuildReport();
    }
}
