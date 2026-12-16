using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Core
{
    /// <summary>
    /// Detects actual GPU capabilities and quietly disables what this card can't do. Tier/VRAM/shader
    /// level detection is the hook for quality degradation on integrated/old GPUs (GT 640 floor) and
    /// a future volumetric fog asset.
    ///
    /// Initialized FIRST and explicitly in Bootstrapper.Awake(): the mipmap limit applies to textures
    /// at load time, so it must be set before game scenes load.
    /// </summary>
    public sealed class GraphicsCapabilityService : IGraphicsCapabilityService, IInitializable, IDisposable
    {
        // URP Forward+ needs shader level 45 (SM 4.5) for compute-driven light clustering.
        private const int MinShaderLevel = 45;

        // Conservative floor for frame buffers + texture cache at 1080p. Revisit once a fog asset sets a real budget.
        private const int MinimalVramMB = 3072;
        private const int ReducedVramMB = 6144;

        // Halves texture size (memory /4) on Minimal only; a visible change, so it is always reported in the log.
        private const int MinimalMipmapLimit = 1;

        public bool IsInitialized { get; private set; }

        public GraphicsCapabilityTier Tier { get; private set; } = GraphicsCapabilityTier.Full;
        // Rough heuristic (compute + VRAM) for whether a volumetric fog/lighting asset can run.
        public bool SupportsVolumetricFog { get; private set; } = true;
        public bool SupportsVariableRateShading { get; private set; } = true;
        public bool SupportsDecorativeFullscreenPasses { get; private set; } = true;
        public int VideoMemoryMB { get; private set; }
        public int ShaderLevel { get; private set; }

        public void Initialize()
        {
            if (IsInitialized) return; // Bootstrapper calls this explicitly and via InitializeAllIfInitializable
            IsInitialized = true;

            Probe();
            ApplyFallbacks();

            Debug.Log(BuildReport());
        }

        private void Probe()
        {
            VideoMemoryMB = SystemInfo.graphicsMemorySize;
            ShaderLevel = SystemInfo.graphicsShaderLevel;

            SupportsVolumetricFog = SystemInfo.supportsComputeShaders &&
                                     (VideoMemoryMB <= 0 || VideoMemoryMB >= MinimalVramMB);

            SupportsVariableRateShading = ShadingRateInfo.supportsPerImageTile;

#if UNITY_WEBGL && !UNITY_EDITOR
            // In the browser these signals are placeholders (no compute, level 35, fixed 512 MB VRAM)
            // and would rate an RTX 3060 Ti as Minimal. Reduced means "we know nothing about the device".
            bool belowFloor = false;
            bool tight = true;
#else
            bool belowFloor =
                !SystemInfo.supportsComputeShaders ||
                ShaderLevel < MinShaderLevel ||
                (VideoMemoryMB > 0 && VideoMemoryMB < MinimalVramMB);

            bool tight =
                (VideoMemoryMB > 0 && VideoMemoryMB < ReducedVramMB) ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11;
#endif

            Tier = belowFloor ? GraphicsCapabilityTier.Minimal
                 : tight ? GraphicsCapabilityTier.Reduced
                 : GraphicsCapabilityTier.Full;

            SupportsDecorativeFullscreenPasses = Tier != GraphicsCapabilityTier.Minimal;
        }

        private void ApplyFallbacks()
        {
            GraphicsFallback.DecorativePassesAllowed = SupportsDecorativeFullscreenPasses;

            if (Tier == GraphicsCapabilityTier.Minimal)
            {
                QualitySettings.globalTextureMipmapLimit =
                    Math.Max(QualitySettings.globalTextureMipmapLimit, MinimalMipmapLimit);
            }
        }

        // Delegates to GraphicsFallback rather than keeping a second cache: passes call the static
        // directly from the render thread, and two caches could give two different answers.
        public bool IsUsable(Shader shader) => GraphicsFallback.IsShaderUsable(shader);

        public bool IsUsable(Material material) => GraphicsFallback.IsMaterialUsable(material);

        public string BuildReport()
        {
            var builder = new StringBuilder();

            builder.AppendLine(); // Log prefix (time, tag) stays on its own line, the block starts clean.
            builder.AppendLine("┌── GRAPHICS CAPABILITY ───────────────────────────────────────");
            builder.AppendLine($"│ tier       : {Tier}");
            builder.AppendLine($"│ gpu        : {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceVendor})");
            builder.AppendLine($"│ api        : {SystemInfo.graphicsDeviceType}   driver: {SystemInfo.graphicsDeviceVersion}");
            builder.AppendLine($"│ vram       : {VideoMemoryMB} MB   shader level: {ShaderLevel}");
#if UNITY_WEBGL && !UNITY_EDITOR
            builder.AppendLine("│ (web: VRAM / shader level / compute are browser placeholders, not the real GPU)");
#endif
            builder.AppendLine("│");
            builder.AppendLine("│ CAPABILITIES");
            builder.AppendLine($"│   volumetric fog : {Describe(SupportsVolumetricFog)}  (compute + VRAM floor, for a future fog asset)");
            builder.AppendLine($"│   VRS            : {Describe(SupportsVariableRateShading)}");
            builder.AppendLine($"│   compute        : {Describe(SystemInfo.supportsComputeShaders)}");
            builder.AppendLine("│");
            builder.AppendLine("│ FALLBACKS APPLIED");

            bool anyApplied = false;

            if (!SupportsVolumetricFog)
            {
                anyApplied = true;
                builder.AppendLine("│   volumetric fog: GPU below the fog asset floor (compute/VRAM), keep it off");
            }

            if (!SupportsDecorativeFullscreenPasses)
            {
                anyApplied = true;
                builder.AppendLine("│   decorative passes OFF: dither / scanlines / glitch");
            }

            if (Tier == GraphicsCapabilityTier.Minimal)
            {
                anyApplied = true;
                builder.AppendLine($"│   mipmap limit {QualitySettings.globalTextureMipmapLimit}: textures half size, memory /4 (softer image)");
            }

            if (!anyApplied)
                builder.AppendLine("│   none: hardware meets project requirements");

            if (!SupportsVariableRateShading)
                builder.AppendLine("│   [info] VRS unavailable on this hardware");

            builder.Append("└──────────────────────────────────────────────────────────────");
            return builder.ToString();
        }

        private static string Describe(bool supported) => supported ? "yes" : "NO ";

        public void Dispose()
        {
        }
    }
}
