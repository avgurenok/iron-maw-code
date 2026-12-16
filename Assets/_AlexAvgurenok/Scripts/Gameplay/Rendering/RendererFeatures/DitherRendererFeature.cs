using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Ordered (Bayer) dither plus color quantization in one full-screen blit; URP port of the HDRP
    /// DitherCustomPass with the same parameters and math.
    /// Runs after post-processing, in display space, inside the game camera's 270p RT, so one dither
    /// cell equals one game pixel; RetroPresenter point-upscales it. Cost: one full-screen triangle and
    /// no copy back, since resourceData.cameraColor is swapped to the new texture.
    /// The pixel vignette is a separate blit (only while it shows) before the HUD canvas, the dither after it
    /// (<see cref="AfterPostOrder"/>): the vignette never covers the HUD, the dither reaches it.
    /// Strength comes from IDitherFxService.CurrentIntensity (0..1), mapped to Max..Min color levels.
    /// </summary>
    public class DitherRendererFeature : ScriptableRendererFeature
    {
        private const int DitherShaderPass = 0;
        private const int VignetteShaderPass = 1;

        [Tooltip("Hidden/IRON MAW/Dither Fullscreen. The reference from the renderer asset also " +
                 "guarantees the shader ships in the build.")]
        [SerializeField] private Shader _shader;

        [Tooltip("Also draw in Scene View. There is no 360p target there, so the pattern uses native " +
                 "editor pixels; only useful for debugging color.")]
        [SerializeField] private bool _applyInSceneView;

        [Header("Quantization")]
        [SerializeField, Min(2)] private int _maxColorLevels = 24;
        [SerializeField, Min(2)] private int _minColorLevels = 5;

        [Tooltip("Color levels multiplier for a ghost's black-and-white view. Gray has R=G=B stepping on the same " +
                 "thresholds, so the pattern adds up into luminance grain three times stronger than in color.")]
        [SerializeField, Min(1f)] private float _ghostLevelsMultiplier = 2f;

        [Tooltip("Quantize in sRGB (display) space. Off means linear: shadows break into wide " +
                 "bands and the pattern becomes visible.")]
        [SerializeField] private bool _perceptualQuantize = true;

        [Tooltip("Shadow toe end (display value 0..1). Below it the quantization steps shrink smoothly toward " +
                 "black, so a faint fog veil over a dark scene does not become a screen-wide checker. 0 = off.")]
        [SerializeField, Range(0f, 0.5f)] private float _shadowToe = 0.25f;

        [Tooltip("How many times finer the step is at pure black than the stock step (1 = off).")]
        [SerializeField, Range(1f, 8f)] private float _shadowSplit = 4f;

        [Header("Pattern")]
        [Tooltip("0 = pure Bayer (regular grid), 1 = pure noise (sand). 0.3-0.5 reads as analog grain.")]
        [SerializeField, Range(0f, 1f)] private float _noiseMix = 0.45f;

        [Tooltip("Threshold strength. Below 1 the pattern is less visible but banding returns.")]
        [SerializeField, Range(0.4f, 1.5f)] private float _ditherAmplitude = 1f;

        [Tooltip("Near-gray pixels flip R, G and B together instead of one channel alone (kills isolated green " +
                 "specks). 0 = independent channels. Costs at most a quarter step of hue error near gray.")]
        [SerializeField, Range(0f, 1f)] private float _chromaLock = 0.7f;

        [Tooltip("Pattern reshuffle rate in Hz. 0 = static. 10-14 reads as film grain, 30+ as a signal fault.")]
        [SerializeField, Min(0f)] private float _patternFramesPerSecond = 12f;

        [Tooltip("8x8 gives smoother gradients but reads as a coarse grid at 360p.")]
        [SerializeField] private bool _useBayer8;

        [Header("Scanlines")]
        [Tooltip("Keep off with pixelated rendering: at 360p one line is 2+ screen pixels.")]
        [SerializeField] private bool _enableScanlines;
        [SerializeField, Range(0f, 1f)] private float _scanlineIntensity = 0.25f;
        [SerializeField, Min(2f)] private float _scanlinePeriod = 2f;

        [Header("Pixel vignette (values from PixelVignette)")]
        [Tooltip("Hard bands between clear and full vignette; Bayer fills each step. Fewer = chunkier edge.")]
        [SerializeField, Range(2, 16)] private int _vignetteSteps = 5;
        [Tooltip("Clear radius at intensity 0 (1 = edge midpoints, 1.41 = corners).")]
        [SerializeField, Range(1f, 2f)] private float _vignetteClearRadius = 1.45f;
        [Tooltip("Falloff ring width at smoothness 0 and 1.")]
        [SerializeField, Min(0.05f)] private float _vignetteWidthMin = 0.25f;
        [SerializeField, Min(0.05f)] private float _vignetteWidthMax = 1.1f;

        [System.NonSerialized] private Material _material;
        [System.NonSerialized] private BlitPass _pass;
        [System.NonSerialized] private BlitPass _vignettePass;

        public override void Create()
        {
            // URP reruns Create() on every inspector edit WITHOUT Dispose(); otherwise each tweak leaks a material.
            CoreUtils.Destroy(_material);
            _material = null;
            _pass = null;
            _vignettePass = null;

            if (_shader == null)
            {
                Debug.LogWarning("[DitherRendererFeature] Shader not assigned — pass disabled.", this);
                return;
            }

            _material = CoreUtils.CreateEngineMaterial(_shader);
            // Intermediate texture: otherwise post-processing may write straight to the back buffer, which can't be read mid-frame.
            _pass = new BlitPass(_material, DitherShaderPass, "IRON MAW Dither", "_IronMawDitherColor")
            {
                renderPassEvent = AfterPostOrder.Dither,
                requiresIntermediateTexture = true
            };
            _vignettePass = new BlitPass(_material, VignetteShaderPass, "IRON MAW Pixel Vignette", "_IronMawVignetteColor")
            {
                renderPassEvent = AfterPostOrder.Vignette,
                requiresIntermediateTexture = true
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null) return;

            ref CameraData cameraData = ref renderingData.cameraData;
            CameraType cameraType = cameraData.cameraType;
            if (cameraType != CameraType.Game && !(cameraType == CameraType.SceneView && _applyInSceneView)) return;

            // Last camera in the stack only: swapping cameraColor mid-stack would break the handoff to later cameras.
            if (!cameraData.resolveFinalTarget) return;

            // Main menu is paper UI at native resolution: no dither there.
            if (Application.isPlaying && ServiceLocator.TryResolve(out IGameStateReadService gameState)
                && gameState.CurrentState == GameState.MainMenu) return;

            // No-decorations tier or unsupported shader: skip silently (GraphicsFallback logs it once).
            if (!GraphicsFallback.CanDrawDecorative(_material)) return;

            int levelsMinusOne = Mathf.Max(ResolveColorLevels() - 1, 1);
            _material.SetFloat(ShaderIds.LevelsMinusOne, levelsMinusOne);
            _material.SetFloat(ShaderIds.InvLevelsMinusOne, 1f / levelsMinusOne);
            _material.SetFloat(ShaderIds.UseBayer8, _useBayer8 ? 1f : 0f);
            _material.SetFloat(ShaderIds.NoiseMix, _noiseMix);
            _material.SetFloat(ShaderIds.DitherAmplitude, _ditherAmplitude);
            _material.SetFloat(ShaderIds.ChromaLock, _chromaLock);
            _material.SetFloat(ShaderIds.PerceptualQuantize, _perceptualQuantize ? 1f : 0f);
            _material.SetVector(ShaderIds.ShadowSteps, ShadowSteps(levelsMinusOne));
            _material.SetVector(ShaderIds.PatternOffset, ComputePatternOffset());
            _material.SetFloat(ShaderIds.EnableScanlines, _enableScanlines ? 1f : 0f);
            _material.SetFloat(ShaderIds.ScanlineIntensity, _scanlineIntensity);
            _material.SetFloat(ShaderIds.InvScanlinePeriod, 1f / Mathf.Max(2f, _scanlinePeriod));

            if (SetVignette(cameraData.camera.aspect)) renderer.EnqueuePass(_vignettePass);
            renderer.EnqueuePass(_pass);
        }

        /// <returns>True while the vignette shows at all.</returns>
        private bool SetVignette(float aspect)
        {
            // Outside Play Mode nobody publishes: no vignette.
            float intensity = Application.isPlaying ? PixelVignette.Intensity : 0f;
            bool visible = intensity > 0.001f;
            // Intensity moves the clear radius inward: 0 = beyond the corners, 1 = the center.
            // Smoothness widens the falloff ring.
            float start = Mathf.Lerp(_vignetteClearRadius, 0f, intensity);
            float width = Mathf.Lerp(_vignetteWidthMin, _vignetteWidthMax, PixelVignette.Smoothness);
            Vector2 c = PixelVignette.Center;
            _material.SetVector(ShaderIds.PixelVignetteParams,
                new Vector4(c.x, c.y, start, visible ? 1f / width : 0f));
            Color color = PixelVignette.Color; // passed as a raw vector: the shader blends in sRGB
            _material.SetVector(ShaderIds.PixelVignetteColor,
                new Vector4(color.r, color.g, color.b, PixelVignette.Rounded ? aspect : 1f));
            _material.SetFloat(ShaderIds.PixelVignetteSteps, _vignetteSteps);
            return visible;
        }

        // TryResolve every frame, not Lazy<T>: a service registered after the first frame would be cached
        // as missing forever. Outside Play Mode there is no service, so intensity is 0 (MaxColorLevels).
        private int ResolveColorLevels()
        {
            // The death view and a ghost ignore gameplay corruption (void dread): base dither only.
            bool ghost = PlayerGhost.LocalIsGhost;
            float intensity = !ghost && !PlayerDeathCamera.IsActive && ServiceLocator.TryResolve(out IDitherFxService svc)
                ? svc.CurrentIntensity
                : 0f;
            int levels = Mathf.RoundToInt(Mathf.Lerp(_maxColorLevels, _minColorLevels, Mathf.Clamp01(intensity)));
            // Watching through living eyes the picture is in color again: their levels.
            return ghost && !PlayerGhost.LocalIsSpectating ? Mathf.RoundToInt(levels * _ghostLevelsMultiplier) : levels;
        }

        // Integer pattern offset updated at the film rate; irrational multipliers keep it from visibly looping.
        // z wraps at 1024 because the shader feeds it into a hash, and an ever-growing float32 loses its
        // fractional bits (the hash collapsed to 0 after ~80 s). See Hash21 in the shader for precision notes.
        private Vector4 ComputePatternOffset()
        {
            if (_patternFramesPerSecond <= 0f) return Vector4.zero;

            float filmFrame = Mathf.Floor(Time.unscaledTime * _patternFramesPerSecond);
            float x = Mathf.Floor(Frac(filmFrame * 0.7548776662f) * 64f);
            float y = Mathf.Floor(Frac(filmFrame * 0.5698402909f) * 64f);
            // z stays tiny: the hash input must remain small or fp32 frac() loses bits (see shader).
            return new Vector4(x, y, filmFrame % 64f, 0f);
        }

        private static float Frac(float value) => value - Mathf.Floor(value);

        // Shadow toe curve u = k v + c v^2 / 2 on [0, t] (slope k at black, 1 at t), then v + (w - t).
        // t is snapped so the shift w - t = t (k - 1) / 2 is a whole number of steps: levels above the toe
        // and white stay exactly the stock ones.
        private Vector4 ShadowSteps(int levelsMinusOne)
        {
            float k = _shadowSplit;
            if (_shadowToe <= 0.001f || k <= 1.001f) return Vector4.zero;
            float shiftSteps = Mathf.Max(1f, Mathf.Round(_shadowToe * (k - 1f) * 0.5f * levelsMinusOne));
            float t = 2f * shiftSteps / (levelsMinusOne * (k - 1f));
            if (t > 0.6f) return Vector4.zero; // split too weak for even one whole step at these levels
            return new Vector4(t, k, (1f - k) / t, t * (1f + k) * 0.5f);
        }

        private static class ShaderIds
        {
            public static readonly int LevelsMinusOne = Shader.PropertyToID("_LevelsMinusOne");
            public static readonly int InvLevelsMinusOne = Shader.PropertyToID("_InvLevelsMinusOne");
            public static readonly int UseBayer8 = Shader.PropertyToID("_UseBayer8");
            public static readonly int NoiseMix = Shader.PropertyToID("_NoiseMix");
            public static readonly int DitherAmplitude = Shader.PropertyToID("_DitherAmplitude");
            public static readonly int PerceptualQuantize = Shader.PropertyToID("_PerceptualQuantize");
            public static readonly int ChromaLock = Shader.PropertyToID("_ChromaLock");
            public static readonly int ShadowSteps = Shader.PropertyToID("_ShadowSteps");
            public static readonly int PatternOffset =Shader.PropertyToID("_PatternOffset");
            public static readonly int EnableScanlines = Shader.PropertyToID("_EnableScanlines");
            public static readonly int ScanlineIntensity = Shader.PropertyToID("_ScanlineIntensity");
            public static readonly int InvScanlinePeriod = Shader.PropertyToID("_InvScanlinePeriod");
            public static readonly int PixelVignetteParams = Shader.PropertyToID("_PixelVignetteParams");
            public static readonly int PixelVignetteColor = Shader.PropertyToID("_PixelVignetteColor");
            public static readonly int PixelVignetteSteps = Shader.PropertyToID("_PixelVignetteSteps");
        }

        /// <summary>One shader pass of the dither material as a full-screen blit into a fresh texture, swapped in as cameraColor.</summary>
        private class BlitPass : ScriptableRenderPass
        {
            private readonly Material _material;
            private readonly int _shaderPass;
            private readonly string _passName;
            private readonly string _textureName;
            private bool _backBufferWarningLogged;

            public BlitPass(Material material, int shaderPass, string passName, string textureName)
            {
                _material = material;
                _shaderPass = shaderPass;
                _passName = passName;
                _textureName = textureName;
                profilingSampler = new ProfilingSampler(passName);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

                // requiresIntermediateTexture should prevent this, but another feature may have switched to the back buffer.
                if (resourceData.isActiveTargetBackBuffer)
                {
                    if (!_backBufferWarningLogged)
                    {
                        _backBufferWarningLogged = true;
                        Debug.LogWarning($"[DitherRendererFeature] Active color target is the back buffer — {_passName} skipped.");
                    }
                    return;
                }

                TextureHandle source = resourceData.activeColorTexture;

                // Descriptor copied from the source so format, size and dynamic scale match exactly.
                TextureDesc desc = renderGraph.GetTextureDesc(source);
                desc.name = _textureName;
                desc.clearBuffer = false;
                TextureHandle destination = renderGraph.CreateTexture(desc);

                var blitParams = new RenderGraphUtils.BlitMaterialParameters(source, destination, _material, _shaderPass);
                renderGraph.AddBlitPass(blitParams, _passName);

                // Swap instead of copying back: everything downstream reads the dithered frame.
                resourceData.cameraColor = destination;
            }
        }
    }
}
