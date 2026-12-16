using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws every visible PoiBeacon as an additive fullscreen glow (port of the HDRP BeaconGlowCustomPass).
    /// PoiBeacon decides whether a beacon shows (distance, blink, occlusion cast) and where on screen;
    /// this pass only turns that into pixels. No color copy: pure additive, one fullscreen triangle per visible beacon.
    /// Runs before post-processing so Bloom picks up the HDR glow.
    /// </summary>
    public class BeaconGlowFeature : ScriptableRendererFeature
    {
        [SerializeField] private RenderPassEvent _event = RenderPassEvent.BeforeRenderingPostProcessing;

        [Tooltip("Hidden/IRON MAW/Beacon Glow. The reference also pulls the shader into the build.")]
        [SerializeField] private Shader _shader;

        private Material _material;
        private GlowPass _pass;

        public override void Create()
        {
            // Create() reruns on every inspector edit without Dispose(); see DitherRendererFeature.
            CoreUtils.Destroy(_material);
            _material = _shader != null ? CoreUtils.CreateEngineMaterial(_shader) : null;
            _pass?.Dispose();
            _pass = new GlowPass(_material) { renderPassEvent = _event };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_material == null || !Application.isPlaying) return;
            if (renderingData.cameraData.cameraType != CameraType.Game) return;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
            CoreUtils.Destroy(_material);
            _material = null;
        }

        private class GlowPass : ScriptableRenderPass, IDisposable
        {
            private const string PassName = "IRON MAW Beacon Glow";

            private static readonly int ScreenPosId = Shader.PropertyToID("_BeaconScreenPos");
            private static readonly int ColorId = Shader.PropertyToID("_BeaconColor");
            private static readonly int GlowMapId = Shader.PropertyToID("_GlowMap");
            // Blit.hlsl Vert() reads it; raw DrawProcedural doesn't set it like Blitter does.
            private static readonly int BlitScaleBiasId = Shader.PropertyToID("_BlitScaleBias");

            private readonly Material _material;
            private readonly List<PoiBeacon> _beacons = new();
            private IDisposable _subscription;

            private class PassData
            {
                public Material Material;
                public List<PoiBeacon> Beacons;
                public Camera Camera;
                public MaterialPropertyBlock Block;
            }

            private readonly MaterialPropertyBlock _block = new();

            public GlowPass(Material material)
            {
                _material = material;
                profilingSampler = new ProfilingSampler(PassName);
            }

            public void Dispose()
            {
                _subscription?.Dispose();
                _subscription = null;
                _beacons.Clear();
            }

            // The registry lives in the game scene, so subscribe lazily once it exists.
            private bool HasAnyBeacon(Camera camera)
            {
                if (_subscription == null)
                {
                    if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return false;
                    _subscription = registry.Subscribe<PoiBeacon>(b => _beacons.Add(b), b => _beacons.Remove(b));
                }

                foreach (PoiBeacon beacon in _beacons)
                    if (ShouldDraw(beacon, camera)) return true;
                return false;
            }

            // Screen numbers belong to the beacon's player camera; any other camera (menu, loading) would
            // get the glow at a meaningless position.
            private static bool ShouldDraw(PoiBeacon beacon, Camera camera)
                => beacon != null && beacon.IsSignalVisible && beacon.GlowSprite != null && beacon.ViewCamera == camera;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                Camera camera = frameData.Get<UniversalCameraData>().camera;
                if (!HasAnyBeacon(camera)) return;

                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                using var builder = renderGraph.AddRasterRenderPass<PassData>(PassName, out var passData, profilingSampler);
                passData.Material = _material;
                passData.Beacons = _beacons;
                passData.Camera = camera;
                passData.Block = _block;
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    foreach (PoiBeacon beacon in data.Beacons)
                    {
                        if (!ShouldDraw(beacon, data.Camera)) continue;

                        // SetVector, not SetColor: EmissiveColor is already linear HDR.
                        data.Block.SetVector(ScreenPosId, new Vector4(
                            beacon.ScreenPosition.x, beacon.ScreenPosition.y, beacon.ScreenAspect, beacon.ScreenRadius));
                        data.Block.SetVector(ColorId, beacon.EmissiveColor);
                        data.Block.SetTexture(GlowMapId, beacon.GlowSprite);
                        data.Block.SetVector(BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                        context.cmd.DrawProcedural(Matrix4x4.identity, data.Material, 0, MeshTopology.Triangles, 3, 1, data.Block);
                    }
                });
            }
        }
    }
}
