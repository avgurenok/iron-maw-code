using Unity.Scripting.LifecycleManagement;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Endless continuation of a station facade line, drawn per camera with Graphics.RenderMeshInstanced in the far tier
    /// (SphericalFarClip): the plain column (plus its inclined tower on the slots StationLayout.HasFacadeTower picks)
    /// within StationKitSO.FacadeDetailRange, the flat StationFacadeSlab beyond, out to the camera's far tier reach
    /// (SphericalFarClip Far Tier Radius). Both ranges are read live from the kit asset. 32 m segment slot m
    /// covers x in [32m - 16, 32m + 16] of this transform (the facade line frame); the real facade's slots are skipped.
    /// No GameObject per slot and no colliders: the endless shell barrier is separate (StationBuilder).
    /// </summary>
    [ExecuteAlways]
    public class StationFacadeExtension : MonoBehaviour
    {
        // Cameras without SphericalFarClip (scene view) draw this far at most.
        private const float DefaultReach = 1500f;

        [NoAutoStaticsCleanup] private static readonly Plane[] Planes = new Plane[6];

        /// <summary>One merged prototype (column, tower or slab) and its per-camera instance lists.</summary>
        private sealed class Proto
        {
            public readonly List<(Mesh Mesh, int SubMesh, Material Material, MeshRenderer Template)> Parts = new();
            public Bounds LocalBounds;
            public readonly Batch Shadowed = new();
            public readonly Batch Plain = new();

            public bool IsEmpty => Parts.Count == 0;

            public void Add(Mesh mesh, Material[] materials, MeshRenderer template)
            {
                for (int s = 0; s < Mathf.Min(mesh.subMeshCount, materials.Length); s++)
                    if (materials[s] != null) Parts.Add((mesh, s, materials[s], template));
                if (Parts.Count == 0) return;
                if (LocalBounds.size == Vector3.zero) LocalBounds = mesh.bounds;
                else LocalBounds.Encapsulate(mesh.bounds);
            }
        }

        private sealed class Batch
        {
            public readonly List<Matrix4x4> Matrices = new();
            public Bounds Bounds;

            public void Add(in Matrix4x4 m, in Bounds world)
            {
                if (Matrices.Count == 0) Bounds = world;
                else Bounds.Encapsulate(world);
                Matrices.Add(m);
            }
        }

        private readonly Proto _column = new();
        private readonly Proto _tower = new();
        private readonly Proto _slab = new();
        private readonly List<Material> _ownedMaterials = new();
        private Mesh _slabMesh;
        private StationStyle _style;
        private StationKitSO _kit;
        private int _realSlots;
        private int _layer = -1;
        private bool _ready;
        private bool _hidden;

        /// <param name="column">Merged plain column (StationMeshCombiner output under it); its slot origin is x = 0.</param>
        /// <param name="tower">Merged inclined tower in the same frame, or null.</param>
        /// <param name="slab">StationFacadeSlab mesh (owned from here on) and its materials, or null.</param>
        public void Setup(StationKitSO kit, Transform column, Transform tower, Mesh slab, Material[] slabMaterials, int realSegmentsPerSide, StationStyle style)
        {
            _kit = kit;
            _realSlots = realSegmentsPerSide;
            _style = style;
            _layer = LayerMask.NameToLayer(SphericalFarClip.FarTierLayerName);
            if (_layer < 0)
                Debug.LogError($"[StationFacadeExtension] Layer '{SphericalFarClip.FarTierLayerName}' is missing (Tags and Layers): {name} is not drawn.", this);
            Collect(column, _column);
            Collect(tower, _tower);
            _slabMesh = slab;
            _ready = _layer >= 0 && kit != null && !_column.IsEmpty;
            // Same render setup as the column; drawn without shadows (only ever past the detail range).
            if (slab != null && _ready) _slab.Add(slab, Instanced(slabMaterials), _column.Parts[0].Template);
        }

        /// <summary>Hidden: nothing is drawn.</summary>
        public void SetHidden(bool hidden) => _hidden = hidden;

        private void Collect(Transform root, Proto proto)
        {
            if (root == null) return;
            var shared = new List<Material>();
            foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!r.TryGetComponent(out RuntimeMeshOwner _) || !r.TryGetComponent(out MeshFilter mf) || mf.sharedMesh == null) continue;
                r.GetSharedMaterials(shared);
                proto.Add(mf.sharedMesh, Instanced(shared.ToArray()), r);
            }
        }

        /// <summary>RenderMeshInstanced needs GPU instancing on the material; a kit material without it gets an owned copy.</summary>
        private Material[] Instanced(Material[] materials)
        {
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || materials[i].enableInstancing) continue;
                int owned = _ownedMaterials.FindIndex(m => m.name == materials[i].name + " (Instanced)");
                if (owned < 0)
                {
                    _ownedMaterials.Add(new Material(materials[i]) { name = materials[i].name + " (Instanced)", enableInstancing = true });
                    owned = _ownedMaterials.Count - 1;
                }
                materials[i] = _ownedMaterials[owned];
            }
            return materials;
        }

        private void OnEnable() => RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        private void OnDisable() => RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;

        private void OnDestroy()
        {
            DestroyAny(_slabMesh);
            foreach (Material m in _ownedMaterials) DestroyAny(m);
            _ownedMaterials.Clear();
        }

        private static void DestroyAny(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (!_ready || _hidden || cam.cameraType is CameraType.Preview or CameraType.Reflection) return;
            if ((cam.cullingMask & (1 << _layer)) == 0) return;

            float reach = SphericalFarClip.TryGetFarTierReach(cam, out float r) ? r : Mathf.Min(cam.farClipPlane, DefaultReach);
            Vector3 eye = cam.transform.position;
            Vector3 local = transform.InverseTransformPoint(eye);
            Bounds lineBounds = _column.LocalBounds;
            if (!_slab.IsEmpty) lineBounds.Encapsulate(_slab.LocalBounds);
            float dz = Mathf.Max(0f, Mathf.Abs(local.z - lineBounds.center.z) - lineBounds.extents.z);
            if (dz >= reach) return;

            float segment = StationLayout.Segment;
            float reachX = Mathf.Sqrt(reach * reach - dz * dz);
            int min = Mathf.CeilToInt((local.x - reachX - segment * 0.5f) / segment);
            int max = Mathf.FloorToInt((local.x + reachX + segment * 0.5f) / segment);
            float detail = _kit.FacadeDetailRange, shadow = _kit.FacadeShadowRange;
            float reach2 = reach * reach, detail2 = detail * detail, shadow2 = shadow * shadow;
            GeometryUtility.CalculateFrustumPlanes(cam, Planes);
            Matrix4x4 line = transform.localToWorldMatrix;

            for (int m = min; m <= max; m++)
            {
                if (Mathf.Abs(m) <= _realSlots) continue;
                float x = segment * m + segment * 0.5f;
                Matrix4x4 slot = line * Matrix4x4.Translate(new Vector3(x, 0f, 0f));
                Bounds column = ToWorld(slot, _column.LocalBounds);
                float d2 = column.SqrDistance(eye);
                if (d2 > reach2) continue;

                if (d2 > detail2)
                {
                    if (_slab.IsEmpty) continue;
                    Bounds slab = ToWorld(slot, _slab.LocalBounds);
                    if (GeometryUtility.TestPlanesAABB(Planes, slab)) _slab.Plain.Add(slot, slab);
                    continue;
                }
                bool shadows = d2 <= shadow2;
                if (GeometryUtility.TestPlanesAABB(Planes, column)) (shadows ? _column.Shadowed : _column.Plain).Add(slot, column);

                if (_tower.IsEmpty) continue;
                // Station space = this line's parent (the station root).
                float stationX = transform.localPosition.x + (transform.localRotation * new Vector3(x, 0f, 0f)).x;
                if (!StationLayout.HasFacadeTower(_style, stationX)) continue;
                Bounds tower = ToWorld(slot, _tower.LocalBounds);
                if (GeometryUtility.TestPlanesAABB(Planes, tower)) (shadows ? _tower.Shadowed : _tower.Plain).Add(slot, tower);
            }

            Draw(cam, _column);
            Draw(cam, _tower);
            Draw(cam, _slab);
        }

        private void Draw(Camera cam, Proto proto)
        {
            Draw(cam, proto, proto.Shadowed, true);
            Draw(cam, proto, proto.Plain, false);
        }

        private void Draw(Camera cam, Proto proto, Batch batch, bool shadows)
        {
            if (batch.Matrices.Count == 0) return;
            foreach ((Mesh mesh, int subMesh, Material material, MeshRenderer template) in proto.Parts)
            {
                var rp = new RenderParams(material)
                {
                    camera = cam,
                    layer = _layer,
                    rendererShaderUserValue = SphericalFarClip.FarTierUserBit,
                    worldBounds = batch.Bounds,
                    shadowCastingMode = shadows ? template.shadowCastingMode : ShadowCastingMode.Off,
                    receiveShadows = template.receiveShadows,
                    renderingLayerMask = template.renderingLayerMask,
                    lightProbeUsage = template.lightProbeUsage == LightProbeUsage.BlendProbes ? LightProbeUsage.BlendProbes : LightProbeUsage.Off,
                    reflectionProbeUsage = template.reflectionProbeUsage,
                };
                Graphics.RenderMeshInstanced(rp, mesh, subMesh, batch.Matrices);
            }
            batch.Matrices.Clear();
        }

        /// <summary>World AABB of a local box under an affine matrix.</summary>
        private static Bounds ToWorld(in Matrix4x4 m, in Bounds local)
        {
            Vector3 e = local.extents;
            var extents = new Vector3(
                Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
            return new Bounds(m.MultiplyPoint3x4(local.center), extents * 2f);
        }
    }
}
