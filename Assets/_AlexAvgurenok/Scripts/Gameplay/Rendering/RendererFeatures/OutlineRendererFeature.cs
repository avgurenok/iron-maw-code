using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Both of the game's outline highlights in one feature and one fullscreen pass (URP port of the donor's
    /// two HDRP CustomPasses):
    ///   - distant world marks: items picked by <see cref="WorldMarkDirector"/>. Masked by CAMERA depth,
    ///     so nothing shows through walls; the system only gives back what darkness took away.
    ///   - aim target: the local player's <see cref="IInteractionPredictor"/> target. No depth test, white;
    ///     fades to dim gray when the action would fail (IBlockableInteractable), before the player presses E.
    ///
    /// One RG8 mask: R = marks (OutlineMask pass 0), G = aim (pass 1). The composite reads both in one
    /// sample and draws both outlines in a single fullscreen triangle, blended straight into camera color.
    ///
    /// Cost: zero when nothing is outlined (passes are not enqueued). Otherwise a CPU walk over at most
    /// 24 marks plus aim renderers (frustum test, 8-corner screen rect, no allocations), one unlit
    /// DrawRenderer per submesh into the mask, and a scissored fullscreen triangle with 9-17 point samples
    /// per pixel; worst case is a fraction of a millisecond even on a GT 640.
    ///
    /// Runs at BeforeRenderingPostProcessing after fog and volumetric light (last feature on Web_Renderer),
    /// so outlines cut through fog and get tonemapped/LUT-graded with the frame.
    /// Exception: Anomalous Remnant outlines go through a second instance of the pass BEFORE fog
    /// (<see cref="_anomalyPassEventOrder"/>), so fog swallows them with distance instead of letting them shine
    /// across half the map. A ghost keeps them in the main (unfogged, after-post) pass.
    /// Game camera only: the director's Tick follows its position, and Scene View would corrupt the mark set.
    /// </summary>
    public class OutlineRendererFeature : ScriptableRendererFeature
    {
        [Tooltip("Hidden/IRON MAW/Outline Mask. Referencing it from the renderer asset also pulls the shader into the build.")]
        [SerializeField] private Shader _maskShader;

        [Tooltip("Hidden/IRON MAW/Outline Composite.")]
        [SerializeField] private Shader _compositeShader;

        [SerializeField] private RenderPassEvent _passEvent = RenderPassEvent.BeforeRenderingPostProcessing;

        [Tooltip("Raw event order of the Anomalous Remnant outline pass. Must stay BELOW the Volumetric Fog 2 " +
                 "feature's order (500) so fog is laid over the outline and hides it with distance.")]
        [SerializeField] private int _anomalyPassEventOrder = 499;

        [Tooltip("8 neighbors instead of 4 per ring: outline keeps sharp corners. Off = nearly half the " +
                 "samples, silhouette corners read rounded. Shared by both outlines.")]
        [SerializeField] private bool _diagonals = true;

        [Header("World Marks (distant)")]
        [Tooltip("Distant mark color. Dimmer and colder than the aim outline: a hint on the horizon, " +
                 "not a pointer at what is already within reach.")]
        [ColorUsage(showAlpha: false, hdr: false)]
        [SerializeField] private Color _markColor = new(0.62f, 0.72f, 0.85f);

        [Tooltip("Thickness in GAME pixels (360p). Constant on screen on purpose: a distant 2-3 pixel " +
                 "piece of coal turns into a neat marker dot by itself, no icons needed.")]
        [SerializeField, Range(1, 3)] private int _markThicknessPx = 1;

        [Tooltip("Global multiplier over each mark's own alpha. The one knob for the system's overall " +
                 "intrusiveness. 0 = marks off.")]
        [SerializeField, Range(0f, 1f)] private float _markIntensity = 0.75f;

        [Header("Aim Target")]
        [ColorUsage(showAlpha: false, hdr: false)]
        [SerializeField] private Color _aimColor = Color.white;

        [Tooltip("Outline color while the target is visible but the action would fail (hands full, item frozen...).")]
        [ColorUsage(showAlpha: false, hdr: false)]
        [SerializeField] private Color _aimBlockedColor = new(0.34f, 0.34f, 0.37f);

        [Tooltip("Alpha multiplier for a blocked outline, so refusal reads dimmer, not just grayer.")]
        [SerializeField, Range(0f, 1f)] private float _aimBlockedAlpha = 0.55f;

        [Tooltip("Thickness in game pixels (360p).")]
        [SerializeField, Range(1, 3)] private int _aimThicknessPx = 2;

        [Tooltip("Fade in/out seconds when the target changes.")]
        [SerializeField, Min(0.02f)] private float _aimFadeDuration = 0.12f;

        [Tooltip("Seconds to fade to gray and back when blocking changes on the SAME target.")]
        [SerializeField, Min(0.02f)] private float _aimBlockedFadeDuration = 0.08f;

        // [NonSerialized] on all runtime state: domain reload serializes PRIVATE ScriptableObject fields too,
        // and a stale cached mask format once survived recompilation and silently killed the aim outline.
        [NonSerialized] private Material _maskMaterial;
        [NonSerialized] private Material _compositeMaterial;
        [NonSerialized] private OutlinePass _pass;
        [NonSerialized] private OutlinePass _anomalyPass;
        [NonSerialized] private GraphicsFormat _maskFormat = GraphicsFormat.None;
        [NonSerialized] private bool _maskFormatResolved;

        [NonSerialized] private WorldMarkDirector _director;
        [NonSerialized] private IInteractionPredictor _predictor;

        // Aim state is polled once per frame instead of subscribing to predictor events: the feature is an
        // asset that outlives Play Mode and is recreated on every inspector edit, so subscriptions would leak.
        [NonSerialized] private PredictedInteraction _aimTarget;
        [NonSerialized] private Renderer[] _aimRenderers = Array.Empty<Renderer>();
        [NonSerialized] private float _aimAlpha;
        [NonSerialized] private float _aimBlocked; // 0 = normal outline, 1 = blocked.
        [NonSerialized] private int _aimTickedOnFrame = -1;
        // Set while a held item's use target (syringe -> teammate) is drawn; forces the aim channel on.
        [NonSerialized] private bool _useTargetDrawn;

        // Filled in AddRenderPasses and read by the same camera's render func: URP records and executes
        // one camera's graph before moving to the next.
        private readonly List<SilhouetteDraw> _draws = new(64);
        // Anomalous Remnants drawn before fog (_anomalyPass); empty for a ghost, whose anomalies stay in _draws.
        private readonly List<SilhouetteDraw> _anomalyDraws = new(32);
        private readonly Plane[] _frustumPlanes = new Plane[6];

        private const int MarkMaskPass = 0;
        private const int AimMaskPass = 1;
        private const int AnomalyMaskPass = 2;
        private const int AnomalySlots = 8;

        // Anomalous Remnants (AnomalousRemnant): their own depth-tested channel, one color per curse type.
        [NonSerialized] private readonly Vector4[] _anomalyColors = new Vector4[AnomalySlots];
        [NonSerialized] private int _anomalyThickness; // Anomaly channel of the main pass (coffin, ghost's anomalies).
        [NonSerialized] private int _foggedAnomalyThickness; // Anomaly channel of _anomalyPass.

        private struct SilhouetteDraw
        {
            public Renderer Renderer;
            public int SubMesh;
            public int ShaderPass;
            public float Alpha;
            public float Snap;
            public float Slot;
        }

        public override void Create()
        {
            // URP calls Create() again on every inspector edit without Dispose(), so free the old materials.
            DestroyMaterials();
            _maskFormatResolved = false;

            if (_maskShader == null || _compositeShader == null)
            {
                Debug.LogWarning("[OutlineRendererFeature] Shaders not assigned — outlines disabled.", this);
                return;
            }

            _maskMaterial = CoreUtils.CreateEngineMaterial(_maskShader);
            _compositeMaterial = CoreUtils.CreateEngineMaterial(_compositeShader);
            _pass = new OutlinePass(this, _draws, fogged: false)
            {
                renderPassEvent = _passEvent,
                // Reading camera depth and blending into its color both need an intermediate target.
                requiresIntermediateTexture = true
            };
            _anomalyPass = new OutlinePass(this, _anomalyDraws, fogged: true)
            {
                renderPassEvent = (RenderPassEvent)_anomalyPassEventOrder,
                requiresIntermediateTexture = true
            };
        }

        protected override void Dispose(bool disposing) => DestroyMaterials();

        private void DestroyMaterials()
        {
            CoreUtils.Destroy(_maskMaterial);
            CoreUtils.Destroy(_compositeMaterial);
            _maskMaterial = null;
            _compositeMaterial = null;
            _pass = null;
            _anomalyPass = null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            _draws.Clear();
            _anomalyDraws.Clear();

            if (_pass == null || !Application.isPlaying) return;

            ref CameraData cameraData = ref renderingData.cameraData;
            if (cameraData.cameraType != CameraType.Game) return;

            // Mask and camera depth must match sample counts; MSAA is off project-wide and unsupported here.
            if (cameraData.cameraTargetDescriptor.msaaSamples > 1) return;

            // Both outlines carry gameplay info, so they are NOT disabled by the no-frills tier, only when
            // the shaders cannot actually run.
            if (!GraphicsFallback.IsMaterialUsable(_maskMaterial)) return;
            if (!GraphicsFallback.IsMaterialUsable(_compositeMaterial)) return;
            if (!ResolveMaskFormat()) return;

            Camera camera = cameraData.camera;
            int width = cameraData.cameraTargetDescriptor.width;
            int height = cameraData.cameraTargetDescriptor.height;

            GeometryUtility.CalculateFrustumPlanes(camera, _frustumPlanes);
            var bounds = new ScreenBounds(camera.projectionMatrix * camera.worldToCameraMatrix, width, height);

            var anomalyBounds = new ScreenBounds(camera.projectionMatrix * camera.worldToCameraMatrix, width, height);

            CollectMarkDraws(camera, ref bounds);
            // A ghost's anomalies stay in the main after-post pass (graded world, colors must stay readable).
            if (PlayerGhost.LocalIsGhost) CollectAnomalyDraws(camera, ref bounds, _draws);
            else CollectAnomalyDraws(camera, ref anomalyBounds, _anomalyDraws);

            if (_anomalyDraws.Count > 0)
            {
                RectInt anomalyRect = anomalyBounds.ToRect(_foggedAnomalyThickness + 2);
                if (anomalyRect.width > 0 && anomalyRect.height > 0)
                {
                    _anomalyPass.Setup(anomalyRect, width, height);
                    _anomalyPass.renderPassEvent = (RenderPassEvent)_anomalyPassEventOrder;
                    renderer.EnqueuePass(_anomalyPass);
                }
            }
            CollectCoffinDraws(camera, ref bounds);
            CollectAimDraws(ref bounds);
            CollectUseTargetDraws(ref bounds);

            if (_draws.Count == 0) return;

            // +1 for the anomaly outline's float (one pixel of wobble).
            RectInt screenRect = bounds.ToRect(Mathf.Max(Mathf.Max(_markThicknessPx, _aimThicknessPx), _anomalyThickness + 1) + 1);
            if (screenRect.width <= 0 || screenRect.height <= 0) return;

            _pass.Setup(screenRect, width, height);
            // A ghost's world is graded to grey (GhostScreenFX): outlines go after post so the coffin stays violet
            // and curse colors stay readable.
            _pass.renderPassEvent = PlayerGhost.LocalIsGhost ? RenderPassEvent.AfterRenderingPostProcessing : _passEvent;
            renderer.EnqueuePass(_pass);
        }

        private void CollectMarkDraws(Camera camera, ref ScreenBounds bounds)
        {
            if (_markIntensity <= 0f) return;

            WorldMarkDirector director = ResolveDirector();
            if (director == null) return;

            director.Tick(camera.transform.position, Time.deltaTime);

            WorldMarkDirector.ActiveMark[] marks = director.ActiveMarks;
            int count = director.ActiveMarkCount;

            for (int i = 0; i < count; i++)
            {
                float alpha = marks[i].Alpha;
                if (alpha <= 0.001f) continue;

                AddRenderers(marks[i].Item?.MarkRenderers, MarkMaskPass, alpha, ref bounds);
            }
        }

        // Cursed Remnants: always outlined in their curse color up to ~100 m, depth-tested (no see-through), no budget
        // needed (0-2 per leg). Their color slot is the curse type.
        private void CollectAnomalyDraws(Camera camera, ref ScreenBounds bounds, List<SilhouetteDraw> into)
        {
            _anomalyThickness = 0;
            _foggedAnomalyThickness = 0;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            IReadOnlyList<AnomalousRemnant> anomalies = AnomalyEffects.All(registry);
            if (anomalies.Count == 0) return;

            Vector3 viewer = camera.transform.position;
            for (int i = 0; i < anomalies.Count; i++)
            {
                AnomalousRemnant anomaly = anomalies[i];
                if (anomaly == null) continue;
                float alpha = anomaly.OutlineAlpha(viewer);
                if (alpha <= 0.001f) continue;
                int slot = Mathf.Clamp((int)anomaly.Type, 0, AnomalySlots - 1);
                _anomalyColors[slot] = anomaly.OutlineColor;
                int before = into.Count;
                AddRenderers(anomaly.OutlineRenderers, AnomalyMaskPass, alpha, ref bounds, slot, into);
                if (into.Count <= before) continue;
                int thickness = Mathf.Clamp(anomaly.OutlineThickness, 1, 3);
                if (into == _draws) _anomalyThickness = Mathf.Max(_anomalyThickness, thickness);
                else _foggedAnomalyThickness = Mathf.Max(_foggedAnomalyThickness, thickness);
            }
        }

        // Coffins borrow the anomaly channel's last color slot: bold violet, only for a local ghost, only while charged.
        private const int CoffinSlot = AnomalySlots - 1;

        private void CollectCoffinDraws(Camera camera, ref ScreenBounds bounds)
        {
            // GetAll allocates an enumerator: only reached by a ghost with a coffin installed.
            if (!PlayerGhost.LocalIsGhost || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)
                || registry.Count<CoffinMount>() == 0) return;
            Vector3 viewer = camera.transform.position;
            foreach (CoffinMount coffin in registry.GetAll<CoffinMount>())
            {
                if (coffin == null) continue;
                float alpha = coffin.GhostOutlineAlpha(viewer);
                if (alpha <= 0.001f) continue;
                _anomalyColors[CoffinSlot] = coffin.GhostOutlineColor;
                int before = _draws.Count;
                AddRenderers(coffin.OutlineRenderers, AnomalyMaskPass, alpha, ref bounds, CoffinSlot);
                if (_draws.Count > before) _anomalyThickness = Mathf.Max(_anomalyThickness, Mathf.Clamp(coffin.GhostOutlineThickness, 1, 3));
            }
        }

        // TryResolve, not Lazy<T>: the director lives in the Game scene and appears after the first frame,
        // so Lazy would cache the miss forever.
        private WorldMarkDirector ResolveDirector()
        {
            if (_director != null) return _director;

            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.TryGetFirst(out _director);

            return _director;
        }

        private void CollectAimDraws(ref ScreenBounds bounds)
        {
            TickAim();
            if (_aimAlpha <= 0.001f) return;

            AddRenderers(_aimRenderers, AimMaskPass, 1f, ref bounds);
        }

        // Held-item use targets (syringe -> teammate) are a separate channel from the E-target, drawn with the aim outline.
        private void CollectUseTargetDraws(ref ScreenBounds bounds)
        {
            _useTargetDrawn = false;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            int before = _draws.Count;
            foreach (IUseTargetPredictor item in registry.GetAll<IUseTargetPredictor>())
            {
                if (item is UnityEngine.Object unityObject && unityObject == null) continue;
                if (!item.CanPredictTarget) continue;
                AddRenderers(item.GetCurrentTargetRenderers(), AimMaskPass, 1f, ref bounds);
            }
            _useTargetDrawn = _draws.Count > before;
        }

        // MoveTowards instead of DOTween: the feature asset has no reliable way to kill a tween between
        // Play Mode sessions.
        private void TickAim()
        {
            if (_aimTickedOnFrame == Time.frameCount) return;
            _aimTickedOnFrame = Time.frameCount;

            IInteractionPredictor predictor = ResolvePredictor();
            PredictedInteraction current = predictor != null ? predictor.Current : PredictedInteraction.Empty;
            float dt = Time.unscaledDeltaTime;

            if (!current.IsSameTarget(_aimTarget))
            {
                _aimTarget = current;

                if (!current.IsEmpty)
                {
                    _aimRenderers = current.GetOutlineRenderers() ?? Array.Empty<Renderer>();

                    // Snap, not crossfade: a new target fades in from zero anyway, so it must have the right
                    // color on its first visible frame or it flashes white before going gray.
                    _aimBlocked = predictor.IsTargetBlocked ? 1f : 0f;
                }
                // Empty target: keep the old renderers until the outline finishes fading.
            }

            float targetAlpha = _aimTarget.IsEmpty ? 0f : 1f;
            _aimAlpha = Mathf.MoveTowards(_aimAlpha, targetAlpha, dt / _aimFadeDuration);

            if (!_aimTarget.IsEmpty)
            {
                float blocked = predictor.IsTargetBlocked ? 1f : 0f;
                _aimBlocked = Mathf.MoveTowards(_aimBlocked, blocked, dt / _aimBlockedFadeDuration);
            }

            if (_aimAlpha <= 0f && _aimTarget.IsEmpty)
                _aimRenderers = Array.Empty<Renderer>();
        }

        private IInteractionPredictor ResolvePredictor()
        {
            // Interface references bypass Unity's overloaded ==, so a destroyed predictor would look alive.
            if (_predictor is UnityEngine.Object unityObject && unityObject == null) _predictor = null;
            if (_predictor != null) return _predictor;

            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.TryGetFirst(out _predictor);

            return _predictor;
        }

        private void AddRenderers(Renderer[] renderers, int shaderPass, float alpha, ref ScreenBounds bounds, int slot = 0,
            List<SilhouetteDraw> into = null)
        {
            if (renderers == null) return;
            into ??= _draws;

            for (int r = 0; r < renderers.Length; r++)
            {
                Renderer silhouette = renderers[r];

                // isVisible is also true for shadow-map-only renderers; the frustum test rejects those,
                // since the command buffer does no culling itself.
                if (silhouette == null || !silhouette.enabled || !silhouette.isVisible) continue;

                Bounds aabb = silhouette.bounds;
                if (!GeometryUtility.TestPlanesAABB(_frustumPlanes, aabb)) continue;

                bounds.Grow(aabb);

                Material[] materials = silhouette.sharedMaterials;
                for (int sub = 0; sub < materials.Length; sub++)
                {
                    into.Add(new SilhouetteDraw
                    {
                        Renderer = silhouette,
                        SubMesh = sub,
                        ShaderPass = shaderPass,
                        Alpha = alpha,
                        Snap = SnapStrengthOf(materials[sub]),
                        // Slot center in the 8-bit A channel; the composite floors slot * 8.
                        Slot = (slot + 0.5f) / AnomalySlots,
                    });
                }
            }
        }

        private bool ResolveMaskFormat()
        {
            if (!_maskFormatResolved)
            {
                _maskFormatResolved = true;
                // RGBA: B/A carry the anomaly channel (alpha, color slot).
                _maskFormat = GraphicsFallback.ResolveRenderFormat(nameof(OutlineRendererFeature), GraphicsFormat.R8G8B8A8_UNorm);
            }

            return _maskFormat != GraphicsFormat.None;
        }

        private static float SnapStrengthOf(Material material)
            => material != null && material.HasFloat(ShaderIds.SnapStrength) ? material.GetFloat(ShaderIds.SnapStrength) : 0f;

        /// <summary>Union of silhouette screen bounds in target pixels, used for the composite scissor.</summary>
        private struct ScreenBounds
        {
            private readonly Matrix4x4 _viewProjection;
            private readonly int _width;
            private readonly int _height;
            private float _minX, _minY, _maxX, _maxY;

            public ScreenBounds(Matrix4x4 viewProjection, int width, int height)
            {
                _viewProjection = viewProjection;
                _width = width;
                _height = height;
                _minX = _minY = float.MaxValue;
                _maxX = _maxY = float.MinValue;
            }

            // Projects the 8 AABB corners. A corner behind the camera (w <= 0) projects inverted, so fall
            // back to the full screen; the object is right up close anyway.
            public void Grow(Bounds bounds)
            {
                Vector3 c = bounds.center;
                Vector3 e = bounds.extents;

                for (int corner = 0; corner < 8; corner++)
                {
                    var point = new Vector4(
                        c.x + ((corner & 1) == 0 ? -e.x : e.x),
                        c.y + ((corner & 2) == 0 ? -e.y : e.y),
                        c.z + ((corner & 4) == 0 ? -e.z : e.z),
                        1f);

                    Vector4 clip = _viewProjection * point;
                    if (clip.w <= 1e-4f)
                    {
                        _minX = 0f; _minY = 0f;
                        _maxX = _width; _maxY = _height;
                        return;
                    }

                    float x = (clip.x / clip.w * 0.5f + 0.5f) * _width;
                    float y = (clip.y / clip.w * 0.5f + 0.5f) * _height;
                    if (x < _minX) _minX = x;
                    if (x > _maxX) _maxX = x;
                    if (y < _minY) _minY = y;
                    if (y > _maxY) _maxY = y;
                }
            }

            // pad covers outline thickness plus one pixel for snapped-vertex rounding.
            public RectInt ToRect(int pad)
            {
                if (_minX > _maxX) return default;

                int x0 = Mathf.Clamp(Mathf.FloorToInt(_minX) - pad, 0, _width);
                int y0 = Mathf.Clamp(Mathf.FloorToInt(_minY) - pad, 0, _height);
                int x1 = Mathf.Clamp(Mathf.CeilToInt(_maxX) + pad, 0, _width);
                int y1 = Mathf.Clamp(Mathf.CeilToInt(_maxY) + pad, 0, _height);
                return new RectInt(x0, y0, x1 - x0, y1 - y0);
            }
        }

        private static class ShaderIds
        {
            public static readonly int SnapStrength = Shader.PropertyToID("_SnapStrength");
            public static readonly int MarkAlpha = Shader.PropertyToID("_IronMawMarkAlpha");
            public static readonly int MarkSnap = Shader.PropertyToID("_IronMawMarkSnap");
            public static readonly int MarkSlot = Shader.PropertyToID("_IronMawMarkSlot");
            public static readonly int AnomalyColors = Shader.PropertyToID("_IronMawAnomalyColors");
            public static readonly int OutlineMask = Shader.PropertyToID("_IronMawOutlineMask");
            public static readonly int SceneDepth = Shader.PropertyToID("_IronMawSceneDepth");
            public static readonly int OutlineParams = Shader.PropertyToID("_IronMawOutlineParams");
            public static readonly int OutlineThickness = Shader.PropertyToID("_IronMawOutlineThickness");
            public static readonly int MarkColor = Shader.PropertyToID("_IronMawMarkColor");
            public static readonly int AimColor = Shader.PropertyToID("_IronMawAimColor");
        }

        private class MaskPassData
        {
            public List<SilhouetteDraw> Draws;
            public Material Material;
        }

        private class CompositePassData
        {
            public TextureHandle Mask;
            public TextureHandle SceneDepth; // Fogged anomaly pass only; invalid = no occluder test.
            public Material Material;
            public int ShaderPass; // 0 = composite; 1/2 = ring depth into an R32 / depth-format copy.
            public MaterialPropertyBlock Properties;
            public Rect Scissor;
            public bool FullScreen;
        }

        private class OutlinePass : ScriptableRenderPass
        {
            private const string MaskPassName = "IRON MAW Outline Mask";
            private const string CompositePassName = "IRON MAW Outline Composite";
            private const string RingDepthPassName = "IRON MAW Anomaly Ring Depth";

            private readonly OutlineRendererFeature _feature;
            private readonly List<SilhouetteDraw> _draws;
            // True = the before-fog Anomalous Remnant instance: anomaly channel only, marks and aim off.
            private readonly bool _fogged;
            private readonly MaterialPropertyBlock _properties = new();
            private RectInt _screenRect;
            private int _width;
            private int _height;

            public OutlinePass(OutlineRendererFeature feature, List<SilhouetteDraw> draws, bool fogged)
            {
                _feature = feature;
                _draws = draws;
                _fogged = fogged;
                profilingSampler = new ProfilingSampler(fogged ? "IRON MAW Anomaly Outlines" : "IRON MAW Outlines");
            }

            public void Setup(RectInt screenRect, int width, int height)
            {
                _screenRect = screenRect;
                _width = width;
                _height = height;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();

                // Without an intermediate target depth may be unreadable and we must not bypass post; skip.
                if (resourceData.isActiveTargetBackBuffer) return;

                TextureHandle color = resourceData.activeColorTexture;
                // After post (ghost) the active depth may be the back buffer's, which holds nothing: use the scene's.
                TextureHandle depth = renderPassEvent >= RenderPassEvent.AfterRenderingPostProcessing && resourceData.cameraDepth.IsValid()
                    ? resourceData.cameraDepth : resourceData.activeDepthTexture;

                // Same size and scale mode as camera color (360p RT).
                TextureDesc desc = renderGraph.GetTextureDesc(color);
                desc.name = "_IronMawOutlineMask";
                desc.format = _feature._maskFormat;
                desc.msaaSamples = MSAASamples.None;
                desc.clearBuffer = true;
                desc.clearColor = Color.clear;
                desc.filterMode = FilterMode.Point;
                desc.wrapMode = TextureWrapMode.Clamp;
                TextureHandle mask = renderGraph.CreateTexture(desc);

                using (var builder = renderGraph.AddRasterRenderPass(MaskPassName, out MaskPassData data, profilingSampler))
                {
                    data.Draws = _draws;
                    data.Material = _feature._maskMaterial;

                    builder.SetRenderAttachment(mask, 0, AccessFlags.Write);
                    // Read only: both mask passes are ZWrite Off.
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);

                    builder.SetRenderFunc(static (MaskPassData d, RasterGraphContext context) =>
                    {
                        RasterCommandBuffer cmd = context.cmd;
                        List<SilhouetteDraw> draws = d.Draws;

                        for (int i = 0; i < draws.Count; i++)
                        {
                            SilhouetteDraw draw = draws[i];
                            // The renderer may have died between collect and execute (despawned in the furnace).
                            if (draw.Renderer == null) continue;

                            cmd.SetGlobalFloat(ShaderIds.MarkAlpha, draw.Alpha);
                            cmd.SetGlobalFloat(ShaderIds.MarkSnap, draw.Snap);
                            cmd.SetGlobalFloat(ShaderIds.MarkSlot, draw.Slot);
                            cmd.DrawRenderer(draw.Renderer, d.Material, draw.SubMesh, draw.ShaderPass);
                        }
                    });
                }

                using (var builder = renderGraph.AddRasterRenderPass(CompositePassName, out CompositePassData data, profilingSampler))
                {
                    // Fogged anomaly ring: fog uses the depth UNDER each ring pixel, so a ring drawn over a nearer
                    // bush gets that bush's thin fog and glows. The composite drops ring pixels whose scene is much
                    // nearer than the item, so they need the depth copy (opaques, already made before transparents).
                    bool occluderTest = _fogged && resourceData.cameraDepthTexture.IsValid();
                    SetCompositeProperties(desc, occluderTest);

                    data.Mask = mask;
                    data.SceneDepth = occluderTest ? resourceData.cameraDepthTexture : TextureHandle.nullHandle;
                    if (occluderTest) builder.UseTexture(data.SceneDepth, AccessFlags.Read);
                    data.Material = _feature._compositeMaterial;
                    data.Properties = _properties;
                    data.Scissor = new Rect(_screenRect.x, _screenRect.y, _screenRect.width, _screenRect.height);
                    data.FullScreen = _screenRect.width >= _width && _screenRect.height >= _height;

                    builder.UseTexture(mask, AccessFlags.Read);
                    // ReadWrite, not Write: we blend over the frame, and Write lets tiled GPUs skip loading it.
                    builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);

                    builder.SetRenderFunc(static (CompositePassData d, RasterGraphContext context) =>
                    {
                        RasterCommandBuffer cmd = context.cmd;
                        d.Properties.SetTexture(ShaderIds.OutlineMask, d.Mask);
                        if (d.SceneDepth.IsValid()) d.Properties.SetTexture(ShaderIds.SceneDepth, d.SceneDepth);

                        if (!d.FullScreen) cmd.EnableScissorRect(d.Scissor);
                        cmd.DrawProcedural(Matrix4x4.identity, d.Material, 0, MeshTopology.Triangles, 3, 1, d.Properties);
                        if (!d.FullScreen) cmd.DisableScissorRect();
                    });
                }

                if (_fogged) RecordRingDepth(renderGraph, resourceData, mask, depth);
            }

            // Ring pixels over a FARTHER background (sky, distant ground) would get that background's fog and vanish
            // while the item stays visible. Writing the item's depth under them into the depth copy makes VF2 fog
            // the ring like the item. The copy is R32 color (copied) or a depth format (prepass): pass 1 or 2.
            private void RecordRingDepth(RenderGraph renderGraph, UniversalResourceData resourceData, TextureHandle mask, TextureHandle sceneDepth)
            {
                TextureHandle depthCopy = resourceData.cameraDepthTexture;
                if (!depthCopy.IsValid() || !sceneDepth.IsValid()) return;
                bool depthFormat = GraphicsFormatUtility.IsDepthFormat(renderGraph.GetTextureDesc(depthCopy).format);

                using var builder = renderGraph.AddRasterRenderPass(RingDepthPassName, out CompositePassData data, profilingSampler);
                data.Mask = mask;
                // The camera depth attachment: holds the item's own depth (the copy is what we overwrite).
                data.SceneDepth = sceneDepth;
                data.Material = _feature._compositeMaterial;
                data.Properties = _properties; // Same values as the composite; draws copy them when recorded.
                data.Scissor = new Rect(_screenRect.x, _screenRect.y, _screenRect.width, _screenRect.height);
                data.FullScreen = _screenRect.width >= _width && _screenRect.height >= _height;
                data.ShaderPass = depthFormat ? 2 : 1;

                builder.UseTexture(mask, AccessFlags.Read);
                builder.UseTexture(sceneDepth, AccessFlags.Read);
                if (depthFormat) builder.SetRenderAttachmentDepth(depthCopy, AccessFlags.ReadWrite);
                else builder.SetRenderAttachment(depthCopy, 0, AccessFlags.ReadWrite);

                builder.SetRenderFunc(static (CompositePassData d, RasterGraphContext context) =>
                {
                    RasterCommandBuffer cmd = context.cmd;
                    d.Properties.SetTexture(ShaderIds.OutlineMask, d.Mask);
                    d.Properties.SetTexture(ShaderIds.SceneDepth, d.SceneDepth);

                    if (!d.FullScreen) cmd.EnableScissorRect(d.Scissor);
                    cmd.DrawProcedural(Matrix4x4.identity, d.Material, d.ShaderPass, MeshTopology.Triangles, 3, 1, d.Properties);
                    if (!d.FullScreen) cmd.DisableScissorRect();
                });
            }

            private void SetCompositeProperties(in TextureDesc desc, bool occluderTest)
            {
                OutlineRendererFeature f = _feature;

                // In Scale mode the descriptor's size fields are empty, so the mask matches the camera target.
                bool explicitSize = desc.sizeMode == TextureSizeMode.Explicit && desc.width > 0;
                float maskWidth = explicitSize ? desc.width : _width;
                float maskHeight = explicitSize ? desc.height : _height;

                // Zero thickness for an idle channel, so the composite loop skips its rings.
                int markThickness = !_fogged && f._markIntensity > 0f ? Mathf.Clamp(f._markThicknessPx, 1, 3) : 0;
                // The aim channel's fade belongs to the E-target; a drawn use target keeps it fully on.
                float aimAlpha = f._useTargetDrawn ? 1f : f._aimAlpha;
                float aimBlocked = f._useTargetDrawn ? 0f : f._aimBlocked;
                int aimThickness = !_fogged && aimAlpha > 0.001f ? Mathf.Clamp(f._aimThicknessPx, 1, 3) : 0;

                int anomalyThickness = _fogged ? f._foggedAnomalyThickness : f._anomalyThickness;
                _properties.SetVector(ShaderIds.OutlineParams, new Vector4(
                    1f / Mathf.Max(1f, maskWidth), 1f / Mathf.Max(1f, maskHeight),
                    f._diagonals ? 1f : 0f, Mathf.Max(markThickness, aimThickness)));
                _properties.SetVector(ShaderIds.OutlineThickness, new Vector4(markThickness, aimThickness, anomalyThickness, occluderTest ? 1f : 0f));
                _properties.SetVectorArray(ShaderIds.AnomalyColors, f._anomalyColors);

                Color mark = f._markColor;
                mark.a = Mathf.Clamp01(f._markIntensity);
                _properties.SetColor(ShaderIds.MarkColor, mark);

                Color aim = Color.Lerp(f._aimColor, f._aimBlockedColor, aimBlocked);
                aim.a = aimAlpha * Mathf.Lerp(1f, f._aimBlockedAlpha, aimBlocked);
                _properties.SetColor(ShaderIds.AimColor, aim);
            }
        }
    }
}
