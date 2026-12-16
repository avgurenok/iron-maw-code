using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Thin cartoon ink lines on the world (silhouettes and creases), from the camera depth only.
    /// Runs after the skybox, before transparents and Volumetric Fog 2 (event 450), so fog veils far lines and
    /// particles stay clean. One full-screen triangle at 270p that multiplies cameraColor in place (no copy).
    /// Shader: Hidden/IRON MAW/Ink Edges Fullscreen (math and thresholds documented there).
    /// </summary>
    public partial class InkEdgesRendererFeature : ScriptableRendererFeature
    {
        /// <summary>
        /// Live pierce materials that also draw in the opaque pass (SignalYellow coat, ForgottenAppearance): while > 0, a
        /// second ink pass runs right after FogPierce on their marked pixels only (the pierce draw covers the first pass's
        /// lines). 0 = no extra cost.
        /// </summary>
        [Unity.Scripting.LifecycleManagement.AutoStaticsCleanup]
        public static int PierceInkUsers;

        [Tooltip("Second ink pass for pierce-marked pixels: right after FogPierceRendererFeature (AfterRenderingTransparents + 2).")]
        [SerializeField] private RenderPassEvent _pierceEvent = RenderPassEvent.AfterRenderingTransparents + 3;

        [Tooltip("Hidden/IRON MAW/Ink Edges Fullscreen. The reference also ships the shader in the build.")]
        [SerializeField] private Shader _shader;

        [SerializeField] private RenderPassEvent _event = RenderPassEvent.AfterRenderingSkybox;

        [Tooltip("Also draw in Scene View (native editor pixels, so lines look thinner than in the game).")]
        [SerializeField] private bool _applyInSceneView;

        [Header("Ink")]
        [Tooltip("Ink on lit surfaces (sRGB): dark navy.")]
        [SerializeField] private Color _inkColor = new(0.04f, 0.05f, 0.11f, 1f);
        [Tooltip("Rim tint on dim surfaces (sRGB): the line turns slightly LIGHTER than the surface, scaled by the " +
                 "brightest neighbor, so pitch black stays pitch black.")]
        [SerializeField] private Color _glowColor = new(0.45f, 0.6f, 1f, 1f);
        [Tooltip("Rim lift per unit of neighbor luma (sRGB).")]
        [SerializeField, Range(0f, 2f)] private float _glowGain = 0.45f;
        [Tooltip("Rim lift cap (sRGB).")]
        [SerializeField, Range(0f, 0.3f)] private float _glowMax = 0.06f;
        [Tooltip("Surface luma (sRGB) where the line turns from rim (x and below) to dark ink (y and above).")]
        [SerializeField] private Vector2 _darkToLit = new(0.015f, 0.07f);
        [Tooltip("Perceptual: 0.88 = a full-strength line leaves 12% of the surface brightness on screen.")]
        [SerializeField, Range(0f, 1f)] private float _opacity = 0.88f;

        [Header("Detection (relative Laplacian of 1/depth)")]
        [Tooltip("Convex crease / silhouette: line starts at x, full at y.")]
        [SerializeField] private Vector2 _convexRange = new(0.009f, 0.028f);
        [Tooltip("Weight of mild convex creases (box edges) vs silhouettes.")]
        [SerializeField, Range(0f, 1f)] private float _creaseWeight = 0.45f;
        [Tooltip("Concave crease (wall meets floor): starts at x, full at y.")]
        [SerializeField] private Vector2 _concaveRange = new(0.007f, 0.024f);
        [SerializeField, Range(0f, 1f)] private float _concaveWeight = 0.5f;
        [Tooltip("Above this a jump counts as a silhouette: full weight on the near side, none on the far side.")]
        [SerializeField, Min(0.01f)] private float _silhouetteLevel = 0.15f;
        [Tooltip("Second silhouette pixel, grown inward on the front object (never on the background: VF2 fog would veil it " +
                 "grey): 0 = 1 px outlines, 1 = 2 px contours (inner creases stay 1 px).")]
        [SerializeField, Range(0f, 1f)] private float _silhouetteOuter = 1f;
        [Tooltip("Geometric crease by the real face angle, as bend = 1 - cos: x = start (0.18 ~ 35 deg), y = full (0.5 = 60 deg). " +
                 "Catches 90 deg corners the screen-space Laplacian misses when one face is frontal.")]
        [SerializeField] private Vector2 _creaseAngle = new(0.3f, 0.65f);

        [Header("Foliage (PSX Lit _InkFoliage)")]
        [Tooltip("Contour of foliage against anything that is not foliage. Leaf-on-leaf edges are always dropped.")]
        [SerializeField, Range(0f, 1f)] private float _foliageContour = 0.6f;
        [Tooltip("Outer (2 px) ring of a foliage silhouette on the background.")]
        [SerializeField, Range(0f, 1f)] private float _foliageRing = 0f;

        [Header("Distance and breakup")]
        [SerializeField, Min(0f)] private float _fadeStart = 10f;
        [SerializeField, Min(0.1f)] private float _fadeEnd = 42f;
        [Tooltip("World-space noise cell, m. Lines open gaps where the noise is low.")]
        [SerializeField, Min(0.05f)] private float _breakupCell = 0.6f;
        [Tooltip("0 = solid lines, 0.5 = about half the line length missing.")]
        [SerializeField, Range(0f, 0.9f)] private float _breakupAmount = 0.33f;
        [SerializeField, Range(0.01f, 0.5f)] private float _breakupSoftness = 0.15f;

        [System.NonSerialized] private Material _material;
        [System.NonSerialized] private InkPass _pass;
        [System.NonSerialized] private Material _pierceMaterial;
        [System.NonSerialized] private InkPass _piercePass;

        public override void Create()
        {
            // URP reruns Create() on every inspector edit WITHOUT Dispose(); otherwise each tweak leaks a material.
            CoreUtils.Destroy(_material);
            CoreUtils.Destroy(_pierceMaterial);
            _material = null;
            _pierceMaterial = null;
            _pass = null;
            _piercePass = null;

            if (_shader == null)
            {
                Debug.LogWarning("[InkEdgesRendererFeature] Shader not assigned - pass disabled.", this);
                return;
            }

            _material = CoreUtils.CreateEngineMaterial(_shader);
            _pass = new InkPass(_material, "IRON MAW Ink Edges") { renderPassEvent = _event };
            _pierceMaterial = CoreUtils.CreateEngineMaterial(_shader);
            _piercePass = new InkPass(_pierceMaterial, "IRON MAW Ink Edges (Fog Pierce)") { renderPassEvent = _pierceEvent };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null) return;

            ref CameraData cameraData = ref renderingData.cameraData;
            CameraType cameraType = cameraData.cameraType;
            if (cameraType != CameraType.Game && !(cameraType == CameraType.SceneView && _applyInSceneView)) return;
            if (cameraData.renderType != CameraRenderType.Base) return;

            if (Application.isPlaying && ServiceLocator.TryResolve(out IGameStateReadService gameState)
                && gameState.CurrentState == GameState.MainMenu) return;

            // Cheat overrides live only in Play Mode; edit mode always shows the asset values.
            if (!Application.isPlaying) InkEdgesDebug.Reset();
            if (InkEdgesDebug.Disabled) return;
            if (!GraphicsFallback.CanDrawDecorative(_material)) return;

            // Convex end keeps its ratio to the start when a cheat moves the start.
            float convexStart = InkEdgesDebug.ConvexStart ?? _convexRange.x;
            float convexEnd = Mathf.Max(_convexRange.y * convexStart / Mathf.Max(_convexRange.x, 1e-5f), convexStart + 1e-4f);
            float fadeEnd = InkEdgesDebug.FadeEnd ?? _fadeEnd;
            float cell = Mathf.Max(InkEdgesDebug.BreakupCell ?? _breakupCell, 0.05f);

            _material.SetVector(ShaderIds.InkColor, new Vector4(_inkColor.r, _inkColor.g, _inkColor.b, InkEdgesDebug.Opacity ?? _opacity));
            _material.SetVector(ShaderIds.Convex, new Vector4(convexStart, convexEnd, InkEdgesDebug.CreaseWeight ?? _creaseWeight, 0f));
            _material.SetVector(ShaderIds.Concave, new Vector4(_concaveRange.x, Mathf.Max(_concaveRange.y, _concaveRange.x + 1e-4f),
                InkEdgesDebug.ConcaveWeight ?? _concaveWeight, InkEdgesDebug.Silhouette ?? _silhouetteLevel));
            _material.SetVector(ShaderIds.Fade, new Vector4(_fadeStart, 1f / Mathf.Max(fadeEnd - _fadeStart, 0.1f), InkEdgesDebug.DebugMode,
                QualitySettings.activeColorSpace == ColorSpace.Linear ? 2.2f : 1f));
            _material.SetVector(ShaderIds.Breakup, new Vector4(1f / cell, InkEdgesDebug.BreakupAmount ?? _breakupAmount, _breakupSoftness,
                InkEdgesDebug.Outer ?? _silhouetteOuter));
            _material.SetVector(ShaderIds.Foliage, new Vector4(InkEdgesDebug.FoliageContour ?? _foliageContour, InkEdgesDebug.FoliageRing ?? _foliageRing, 0f, 0f));
            float angleStart = InkEdgesDebug.AngleStart ?? _creaseAngle.x;
            _material.SetVector(ShaderIds.Angle, new Vector4(angleStart, Mathf.Max(angleStart + (_creaseAngle.y - _creaseAngle.x), angleStart + 0.01f), 0f, 0f));
            _material.SetVector(ShaderIds.Glow, new Vector4(_glowColor.r, _glowColor.g, _glowColor.b, InkEdgesDebug.GlowGain ?? _glowGain));
            _material.SetVector(ShaderIds.GlowParams, new Vector4(InkEdgesDebug.GlowMax ?? _glowMax, _darkToLit.x,
                Mathf.Max(_darkToLit.y, _darkToLit.x + 0.01f), 0f));

            _material.SetFloat(ShaderIds.PierceOnly, 0f);
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
            renderer.EnqueuePass(_pass);

            if (PierceInkUsers > 0 && _piercePass != null)
            {
                _pierceMaterial.CopyPropertiesFromMaterial(_material);
                _pierceMaterial.SetFloat(ShaderIds.PierceOnly, 1f);
                _piercePass.ConfigureInput(ScriptableRenderPassInput.Depth);
                renderer.EnqueuePass(_piercePass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);
            CoreUtils.Destroy(_pierceMaterial);
            _material = null;
            _pierceMaterial = null;
            _pass = null;
            _piercePass = null;
        }

        private static class ShaderIds
        {
            public static readonly int InkColor = Shader.PropertyToID("_InkColor");
            public static readonly int Convex = Shader.PropertyToID("_InkConvex");
            public static readonly int Concave = Shader.PropertyToID("_InkConcave");
            public static readonly int Fade = Shader.PropertyToID("_InkFade");
            public static readonly int Breakup = Shader.PropertyToID("_InkBreakup");
            public static readonly int Texel = Shader.PropertyToID("_InkTexel");
            public static readonly int Foliage = Shader.PropertyToID("_InkFoliageParams");
            public static readonly int Angle = Shader.PropertyToID("_InkAngle");
            public static readonly int Glow = Shader.PropertyToID("_InkGlow");
            public static readonly int GlowParams = Shader.PropertyToID("_InkGlowParams");
            public static readonly int Scene = Shader.PropertyToID("_InkScene");
            public static readonly int PierceOnly = Shader.PropertyToID("_InkPierceOnly");
        }

        private class InkPass : ScriptableRenderPass
        {
            private readonly Material _material;

            private class PassData
            {
                public Material Material;
                public TextureHandle Depth;
                public Vector4 Texel;
                public TextureHandle Scene;
            }

            private readonly string _name;

            public InkPass(Material material, string name)
            {
                _material = material;
                _name = name;
                profilingSampler = new ProfilingSampler(name);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                TextureHandle depth = resourceData.cameraDepthTexture;
                TextureHandle color = resourceData.activeColorTexture;
                if (!depth.IsValid() || !color.IsValid()) return;

                TextureDesc depthDesc = renderGraph.GetTextureDesc(depth);
                int w = Mathf.Max(depthDesc.width, 1);
                int h = Mathf.Max(depthDesc.height, 1);

                // The line color depends on the surface under it, so read a copy (one 270p blit).
                TextureDesc sceneDesc = renderGraph.GetTextureDesc(color);
                sceneDesc.name = "_InkScene";
                sceneDesc.clearBuffer = false;
                TextureHandle scene = renderGraph.CreateTexture(sceneDesc);
                renderGraph.AddBlitPass(color, scene, Vector2.one, Vector2.zero, passName: _name + " Scene Copy");

                using IRasterRenderGraphBuilder builder = renderGraph.AddRasterRenderPass(_name, out PassData passData, profilingSampler);
                passData.Material = _material;
                passData.Depth = depth;
                passData.Scene = scene;
                passData.Texel = new Vector4(1f / w, 1f / h, w, h);

                builder.UseTexture(depth);
                builder.UseTexture(scene);
                builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext ctx) =>
                {
                    data.Material.SetVector(ShaderIds.Texel, data.Texel);
                    data.Material.SetTexture(ShaderIds.Scene, data.Scene);
                    Blitter.BlitTexture(ctx.cmd, data.Depth, new Vector4(1f, 1f, 0f, 0f), data.Material, 0);
                });
            }
        }
    }
}
