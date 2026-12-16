using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws the "BlackHoleDistortion" pass of IRON MAW/Black Hole materials: the lensing halo
    /// around the black silhouette (the core is drawn by the material itself).
    /// A feature rather than a material pass because the lens needs frame color AFTER Volumetric Fog 2;
    /// URP's _CameraOpaqueTexture is copied before it, so the halo would show a clear window through the haze.
    /// Cost: one camera-resolution color copy every frame (empty RendererLists can't be detected at
    /// record time in Core RP 6000.5+) plus a full-screen R8 exclusion mask (stencil test, no samples).
    /// Materials in Black Hole's "Excluded Materials" set stencil bit 2 (PSX Lit, _BlackHoleStencil);
    /// it becomes _BlackHoleExcludeMask so the lens never distorts or smears those pixels.
    /// </summary>
    public class BlackHoleDistortionFeature : ScriptableRendererFeature
    {
        [Tooltip("Event AFTER which the halo is drawn (the pass runs at +1). Must not be earlier than " +
                 "Volumetric Fog 2's event, or the lens will show no fog.")]
        [SerializeField] private RenderPassEvent _afterEvent = RenderPassEvent.BeforeRenderingTransparents;

        [Tooltip("Also draw in Scene View, handy for tuning the material outside Play Mode.")]
        [SerializeField] private bool _applyInSceneView = true;

        [Tooltip("Hidden/IRON MAW/Black Hole Exclude Mask. The reference also pulls the shader into the build. " +
                 "Empty means exclusions are off and the lens distorts everything behind the hole.")]
        [SerializeField] private Shader _excludeMaskShader;

        private Material _excludeMaskMaterial;
        private DistortionPass _pass;

        public override void Create()
        {
            // Create() reruns on every inspector edit without Dispose(); see DitherRendererFeature.
            CoreUtils.Destroy(_excludeMaskMaterial);
            _excludeMaskMaterial = _excludeMaskShader != null ? CoreUtils.CreateEngineMaterial(_excludeMaskShader) : null;

            _pass = new DistortionPass(_excludeMaskMaterial)
            {
                // +1: on the same event the feature list order decides, and the fog may be listed below.
                renderPassEvent = _afterEvent + 1,
                // Reads camera color mid-frame; the back buffer can't be used for that.
                requiresIntermediateTexture = true
            };
            // Scene depth keeps the shader from distorting what stands in front of the hole.
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null) return;

            CameraType cameraType = renderingData.cameraData.cameraType;
            if (cameraType != CameraType.Game && !(cameraType == CameraType.SceneView && _applyInSceneView)) return;

            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_excludeMaskMaterial);
            _excludeMaskMaterial = null;
            _pass = null;
        }

        private class DistortionPass : ScriptableRenderPass
        {
            private const string CopyPassName = "IRON MAW Black Hole Grab";
            private const string MaskPassName = "IRON MAW Black Hole Exclude Mask";
            private const string DrawPassName = "IRON MAW Black Hole Distortion";

            private static readonly int GrabTextureId = Shader.PropertyToID("_BlackHoleGrabTexture");
            private static readonly int ExcludeMaskId = Shader.PropertyToID("_BlackHoleExcludeMask");
            [NoAutoStaticsCleanup]
            private static readonly List<ShaderTagId> ShaderTags = new() { new ShaderTagId("BlackHoleDistortion") };

            private readonly Material _excludeMaskMaterial;
            private bool _backBufferWarningLogged;

            private class CopyPassData
            {
                public TextureHandle Source;
            }

            private class MaskPassData
            {
                public Material Material;
            }

            private class DrawPassData
            {
                public RendererListHandle RendererList;
                public Material MarkerMaterial;
                public List<Vector4> Markers;
                public List<Vector2> MarkerHalfSize;
                public MaterialPropertyBlock Block;
            }

            // Pyramid silhouette as a fraction of the bounding-sphere radius (half width, half height), and the
            // smallest it may shrink to so it never rasterizes away: 1 px half height = 2 px on the 270p grid.
            private static readonly Vector2 PyramidHalfSize = new(0.55f, 0.8f);
            private const float MinMarkerHalfHeight = 1f;
            private static readonly int MarkerCenterRadiusId = Shader.PropertyToID("_MarkerCenterRadius");
            private static readonly int MarkerHalfSizeId = Shader.PropertyToID("_MarkerHalfSize");

            private readonly List<Vector4> _holes = new();
            private readonly List<Vector4> _markers = new();
            private readonly List<Vector2> _markerHalfSize = new();
            private readonly MaterialPropertyBlock _block = new();

            // Black holes entirely past the far plane, where the mesh is culled.
            private void CollectMarkers(Camera camera, int pixelHeight)
            {
                _markers.Clear();
                _markerHalfSize.Clear();
                BlackHoleMarkers.Collect(_holes, camera);
                if (_holes.Count == 0) return;

                Transform view = camera.transform;
                float projScale = Mathf.Abs(camera.projectionMatrix.m11) * 0.5f * pixelHeight;
                foreach (Vector4 hole in _holes)
                {
                    float depth = Vector3.Dot(new Vector3(hole.x, hole.y, hole.z) - view.position, view.forward);
                    if (depth <= camera.nearClipPlane) continue;

                    // Exactly one version at a time: the mesh while any of it can still be inside the frustum
                    // (its far-plane overshoot is clamped), the marker only once the whole hole is past far.
                    // Near-tier plane, not farClipPlane: the far tier pushes the plane out, the mesh's layer is still culled here.
                    if (depth - hole.w <= SphericalFarClip.NearTierFarPlane(camera)) continue;
                    float radiusPixels = hole.w * projScale / depth;

                    _markers.Add(hole);
                    float scale = Mathf.Max(radiusPixels, MinMarkerHalfHeight / PyramidHalfSize.y);
                    _markerHalfSize.Add(PyramidHalfSize * scale);
                }
            }

            public DistortionPass(Material excludeMaskMaterial)
            {
                _excludeMaskMaterial = excludeMaskMaterial;
                profilingSampler = new ProfilingSampler(DrawPassName);
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                if (resourceData.isActiveTargetBackBuffer)
                {
                    if (!_backBufferWarningLogged)
                    {
                        _backBufferWarningLogged = true;
                        Debug.LogWarning("[BlackHoleDistortionFeature] Active color target is the back buffer — distortion skipped.");
                    }
                    return;
                }

                UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                UniversalLightData lightData = frameData.Get<UniversalLightData>();

                TextureHandle cameraColor = resourceData.activeColorTexture;

                TextureDesc grabDesc = renderGraph.GetTextureDesc(cameraColor);
                grabDesc.name = "_BlackHoleGrabTexture";
                grabDesc.clearBuffer = false;
                grabDesc.msaaSamples = MSAASamples.None;
                TextureHandle grab = renderGraph.CreateTexture(grabDesc);

                using (var builder = renderGraph.AddRasterRenderPass<CopyPassData>(CopyPassName, out var passData, profilingSampler))
                {
                    passData.Source = cameraColor;
                    builder.UseTexture(cameraColor);
                    builder.SetRenderAttachment(grab, 0, AccessFlags.WriteAll);
                    builder.SetGlobalTextureAfterPass(grab, GrabTextureId);
                    builder.SetRenderFunc(static (CopyPassData data, RasterGraphContext context) =>
                        Blitter.BlitTexture(context.cmd, data.Source, new Vector4(1f, 1f, 0f, 0f), 0f, false));
                }

                // Stencil lives in the camera depth buffer, so it is the read-only depth attachment and
                // sets the mask size/MSAA. Without a material the pass still clears the mask to 0 ("no exclusions").
                TextureHandle depth = resourceData.activeDepthTexture;
                TextureDesc maskDesc = renderGraph.GetTextureDesc(depth.IsValid() ? depth : cameraColor);
                maskDesc.name = "_BlackHoleExcludeMask";
                maskDesc.format = GraphicsFormat.R8_UNorm;
                maskDesc.clearBuffer = true;
                maskDesc.clearColor = Color.clear;
                maskDesc.filterMode = FilterMode.Point;
                TextureHandle mask = renderGraph.CreateTexture(maskDesc);

                using (var builder = renderGraph.AddRasterRenderPass<MaskPassData>(MaskPassName, out var passData, profilingSampler))
                {
                    passData.Material = depth.IsValid() ? _excludeMaskMaterial : null;
                    builder.AllowPassCulling(false);
                    builder.SetRenderAttachment(mask, 0, AccessFlags.Write);
                    if (passData.Material != null)
                        builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
                    builder.SetGlobalTextureAfterPass(mask, ExcludeMaskId);
                    builder.SetRenderFunc(static (MaskPassData data, RasterGraphContext context) =>
                    {
                        if (data.Material != null)
                            Blitter.BlitTexture(context.cmd, new Vector4(1f, 1f, 0f, 0f), data.Material, 0);
                    });
                }

                var drawingSettings = RenderingUtils.CreateDrawingSettings(ShaderTags, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent);
                var filteringSettings = new FilteringSettings(RenderQueueRange.all);
                var listParams = new RendererListParams(renderingData.cullResults, drawingSettings, filteringSettings);

                CollectMarkers(cameraData.camera, cameraData.cameraTargetDescriptor.height);

                using (var builder = renderGraph.AddRasterRenderPass<DrawPassData>(DrawPassName, out var passData, profilingSampler))
                {
                    passData.RendererList = renderGraph.CreateRendererList(listParams);
                    passData.MarkerMaterial = _excludeMaskMaterial;
                    passData.Markers = _markers;
                    passData.MarkerHalfSize = _markerHalfSize;
                    passData.Block = _block;
                    builder.UseRendererList(passData.RendererList);
                    builder.UseTexture(mask);
                    builder.UseTexture(grab);
                    if (resourceData.cameraDepthTexture.IsValid())
                        builder.UseTexture(resourceData.cameraDepthTexture);
                    builder.SetRenderAttachment(cameraColor, 0);
                    builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext context) =>
                    {
                        context.cmd.DrawRendererList(data.RendererList);
                        if (data.MarkerMaterial == null) return;
                        for (int i = 0; i < data.Markers.Count; i++)
                        {
                            data.Block.SetVector(MarkerCenterRadiusId, data.Markers[i]);
                            data.Block.SetVector(MarkerHalfSizeId, data.MarkerHalfSize[i]);
                            context.cmd.DrawProcedural(Matrix4x4.identity, data.MarkerMaterial, 1, MeshTopology.Triangles, 3, 1, data.Block);
                        }
                    });
                }
            }
        }
    }
}
