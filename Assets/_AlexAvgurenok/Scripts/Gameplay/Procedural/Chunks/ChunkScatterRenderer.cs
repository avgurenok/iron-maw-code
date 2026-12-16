using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws every enabled ChunkScatterLayer per camera with Graphics.RenderMeshInstanced: cells are culled by frustum
    /// and draw distance (SphericalFarClip radius, else far clip), instances by sphere test and screen-size LOD
    /// (the prefab's own LODGroup thresholds and QualitySettings.lodBias). No GameObjects, no per-renderer culling.
    /// </summary>
    public static partial class ChunkScatterRenderer
    {
        /// <summary>Cap for cameras with huge far clips (Scene view).</summary>
        private const float MaxDrawDistance = 250f;
        /// <summary>Instances this far outside the frustum still draw: their shadows may fall into view.</summary>
        private const float ShadowMargin = 6f;
        /// <summary>Scatter draws on Default, like the prefabs it replaces.</summary>
        private const int DrawLayer = 0;

        [AutoStaticsCleanup] private static bool _subscribed;
        [AutoStaticsCleanup] private static int _drawnInstances;
        [AutoStaticsCleanup] private static int _drawCalls;
        [AutoStaticsCleanup] private static int _statsFrame = -1;
        [NoAutoStaticsCleanup] private static readonly Plane[] Planes = new Plane[6];
        [NoAutoStaticsCleanup] private static readonly List<ChunkScatterPart> Touched = new();
        [NoAutoStaticsCleanup] private static readonly HashSet<Material> TouchedMaterials = new();
        [AutoStaticsCleanup] private static int _materialSwitches;

        /// <summary>Instances / instanced draw calls submitted this frame, all cameras together.</summary>
        public static int DrawnInstances => _drawnInstances;
        public static int DrawCalls => _drawCalls;
        /// <summary>Distinct materials per camera this frame, summed over cameras (a floor for material switches).</summary>
        public static int MaterialCount => _materialSwitches;

        internal static void Refresh()
        {
            bool want = ChunkScatterLayer.Enabled.Count > 0;
            if (want == _subscribed) return;
            _subscribed = want;
            if (want) RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            else RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (cam.cameraType is CameraType.Preview or CameraType.Reflection) return;
            try
            {
                Draw(cam);
            }
            catch (System.Exception ex)
            {
                foreach (ChunkScatterPart part in Touched) part.Count = 0;
                Touched.Clear();
                Debug.LogError($"[{nameof(ChunkScatterRenderer)}] Draw for camera {cam.name} failed: {ex}");
            }
        }

        private static void Draw(Camera cam)
        {
            Vector3 eye = cam.transform.position;
            // SphericalFarClip pushes farClipPlane out to the frustum corner; PSX Lit discards past its radius anyway.
            float far = Mathf.Min(SphericalFarClip.TryGetRadius(cam, out float sphere) ? sphere : cam.farClipPlane, MaxDrawDistance);
            float shadowReach = QualitySettings.shadowDistance;
            if (GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urp) shadowReach = urp.shadowDistance;
            float far2 = far * far;
            GeometryUtility.CalculateFrustumPlanes(cam, Planes);
            // Screen-relative height = size * k / distance (Unity LODGroup math).
            float k = cam.orthographic ? 0f : QualitySettings.lodBias / (2f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
            int drawn = 0;

            foreach (ChunkScatterLayer layer in ChunkScatterLayer.Enabled)
            {
                if ((cam.cullingMask & (1 << layer.gameObject.layer)) == 0) continue;
                foreach (ChunkScatterLayer.Cell cell in layer.Cells)
                {
                    if (cell.Bounds.SqrDistance(eye) > far2 || !GeometryUtility.TestPlanesAABB(Planes, cell.Bounds)) continue;
                    foreach (ChunkScatterLayer.Instance item in cell.Items)
                    {
                        float d = Vector3.Distance(eye, item.Position);
                        if (d - item.Radius > far || !InFrustum(item.Position, item.Radius + (d < shadowReach ? ShadowMargin : 0f))) continue;

                        ChunkScatterLod[] lods = item.Proto.Lods;
                        ChunkScatterLod lod = null;
                        if (k <= 0f) lod = lods[0];
                        else
                        {
                            float relative = item.Size * k / Mathf.Max(d, 0.01f);
                            foreach (ChunkScatterLod level in lods)
                                if (relative >= level.MinRelativeHeight) { lod = level; break; }
                        }
                        if (lod == null) continue; // smaller than the last LOD: culled
                        foreach (ChunkScatterPart part in lod.Parts) Append(part, item);
                        drawn++;
                    }
                }
            }

            if (_statsFrame != Time.frameCount)
            {
                _statsFrame = Time.frameCount;
                _drawnInstances = _drawCalls = _materialSwitches = 0;
            }
            _drawCalls += Touched.Count;
            TouchedMaterials.Clear();
            foreach (ChunkScatterPart part in Touched) TouchedMaterials.Add(part.Material);
            _materialSwitches += TouchedMaterials.Count;
            foreach (ChunkScatterPart part in Touched)
            {
                var rp = new RenderParams(part.Material)
                {
                    camera = cam,
                    layer = DrawLayer,
                    shadowCastingMode = part.Shadows,
                    receiveShadows = true,
                    lightProbeUsage = LightProbeUsage.BlendProbes,
                    worldBounds = new Bounds((part.BoundsMin + part.BoundsMax) * 0.5f, part.BoundsMax - part.BoundsMin),
                };
                Graphics.RenderMeshInstanced(rp, part.Mesh, part.SubMesh, part.Buffer, part.Count);
                part.Count = 0;
            }
            Touched.Clear();
            _drawnInstances += drawn;
        }

        private static bool InFrustum(Vector3 center, float radius)
        {
            for (int i = 0; i < 6; i++)
                if (Planes[i].GetDistanceToPoint(center) < -radius) return false;
            return true;
        }

        private static void Append(ChunkScatterPart part, in ChunkScatterLayer.Instance item)
        {
            if (part.Count == 0)
            {
                Touched.Add(part);
                part.BoundsMin = item.Position - Vector3.one * item.Radius;
                part.BoundsMax = item.Position + Vector3.one * item.Radius;
            }
            else
            {
                part.BoundsMin = Vector3.Min(part.BoundsMin, item.Position - Vector3.one * item.Radius);
                part.BoundsMax = Vector3.Max(part.BoundsMax, item.Position + Vector3.one * item.Radius);
            }
            if (part.Count == part.Buffer.Length) System.Array.Resize(ref part.Buffer, part.Count * 2);
            part.Buffer[part.Count++] = part.LocalIsIdentity ? item.Matrix : item.Matrix * part.Local;
        }
    }
}
