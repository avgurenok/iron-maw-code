using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>One instanced draw of a prototype: a mesh submesh with its material, relative to the prefab root.</summary>
    public sealed class ChunkScatterPart
    {
        public Mesh Mesh;
        public int SubMesh;
        public Material Material;
        public ShadowCastingMode Shadows;
        public Matrix4x4 Local;
        public bool LocalIsIdentity;

        // Per-camera batch, filled by ChunkScatterRenderer.
        internal Matrix4x4[] Buffer = new Matrix4x4[64];
        internal int Count;
        internal Vector3 BoundsMin, BoundsMax;
    }

    /// <summary>One LOD level: parts drawn while the screen-relative height stays above MinRelativeHeight.</summary>
    public sealed class ChunkScatterLod
    {
        public ChunkScatterPart[] Parts;
        public float MinRelativeHeight;
    }

    /// <summary>
    /// A prefab flattened for GPU instancing: LOD levels of mesh parts plus a collider-only template that the
    /// collider pool clones near physics anchors. Prefabs with MonoBehaviours must stay GameObjects (not prototypes).
    /// </summary>
    public sealed partial class ChunkScatterPrototype
    {
        [AutoStaticsCleanup] private static Dictionary<GameObject, ChunkScatterPrototype> _byPrefab = new();
        [AutoStaticsCleanup] private static Dictionary<Material, Material> _instancedCopies = new();
        [AutoStaticsCleanup] private static Transform _poolRoot;

        public readonly GameObject Prefab;
        public readonly ChunkScatterLod[] Lods;
        /// <summary>LODGroup size in prefab-root space (1 if no LODGroup): world size = Size * instance scale.</summary>
        public readonly float Size;
        /// <summary>Bounding sphere radius around the pivot in prefab-root space.</summary>
        public readonly float Radius;
        public readonly bool HasColliders;

        private GameObject _colliderTemplate;
        private readonly Stack<GameObject> _pool = new();

        public static ChunkScatterPrototype Get(GameObject prefab)
        {
            if (prefab == null) return null;
            if (_byPrefab.TryGetValue(prefab, out ChunkScatterPrototype proto)) return proto;
            proto = new ChunkScatterPrototype(prefab);
            _byPrefab.Add(prefab, proto);
            return proto;
        }

        private ChunkScatterPrototype(GameObject prefab)
        {
            Prefab = prefab;
            Transform root = prefab.transform;
            Matrix4x4 toRoot = root.worldToLocalMatrix;
            var bounds = new Bounds(Vector3.zero, Vector3.zero);
            var inLod = new HashSet<Renderer>();
            var lods = new List<ChunkScatterLod>();

            if (prefab.TryGetComponent(out LODGroup group) || (group = prefab.GetComponentInChildren<LODGroup>(true)) != null)
            {
                Size = group.size * MaxAxis(group.transform.lossyScale) / Mathf.Max(1e-4f, MaxAxis(root.lossyScale));
                foreach (LOD lod in group.GetLODs())
                {
                    var parts = new List<ChunkScatterPart>();
                    foreach (Renderer r in lod.renderers)
                        if (r != null && inLod.Add(r)) AddParts(r, toRoot, parts, ref bounds);
                    lods.Add(new ChunkScatterLod { Parts = parts.ToArray(), MinRelativeHeight = lod.screenRelativeTransitionHeight });
                }
            }
            else Size = 1f;

            // Renderers outside the LODGroup draw at every level; no LODGroup = one level, never culled by size.
            var always = new List<ChunkScatterPart>();
            foreach (Renderer r in prefab.GetComponentsInChildren<MeshRenderer>(true))
                if (r.enabled && !inLod.Contains(r)) AddParts(r, toRoot, always, ref bounds);
            if (lods.Count == 0) lods.Add(new ChunkScatterLod { Parts = always.ToArray(), MinRelativeHeight = 0f });
            else if (always.Count > 0)
                foreach (ChunkScatterLod lod in lods) lod.Parts = Concat(lod.Parts, always);

            Lods = lods.ToArray();
            // Gameplay prefabs (items, loot) keep their own LODs: hiding them early hurts players.
            if (group != null && prefab.GetComponentInChildren<MonoBehaviour>(true) == null) ChunkScatterLodPolicy.Apply(Lods, Size);
            Radius = bounds.size == Vector3.zero ? 1f : Mathf.Max(bounds.min.magnitude, bounds.max.magnitude);
            HasColliders = prefab.GetComponentInChildren<Collider>(true) != null;
        }

        private static void AddParts(Renderer r, Matrix4x4 toRoot, List<ChunkScatterPart> parts, ref Bounds bounds)
        {
            if (r is not MeshRenderer || !r.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) return;
            Mesh mesh = filter.sharedMesh;
            Matrix4x4 local = toRoot * r.transform.localToWorldMatrix;
            Material[] materials = r.sharedMaterials;
            for (int i = 0; i < mesh.subMeshCount && i < materials.Length; i++)
            {
                if (materials[i] == null) continue;
                parts.Add(new ChunkScatterPart
                {
                    Mesh = mesh, SubMesh = i, Material = Instanced(materials[i]), Shadows = r.shadowCastingMode,
                    Local = local, LocalIsIdentity = local.isIdentity,
                });
            }
            Bounds b = mesh.bounds;
            Vector3 c = b.center, e = b.extents;
            for (int k = 0; k < 8; k++)
                bounds.Encapsulate(local.MultiplyPoint3x4(c + Vector3.Scale(e, new Vector3(k & 1, (k >> 1) & 1, (k >> 2) & 1) * 2f - Vector3.one)));
        }

        private static Material Instanced(Material material)
        {
            if (material.enableInstancing) return material;
            if (_instancedCopies.TryGetValue(material, out Material copy)) return copy;
            Debug.LogWarning($"[{nameof(ChunkScatterPrototype)}] Material {material.name} has GPU instancing off; using a runtime copy. " +
                             "Enable it on the asset (Forest Kit builder does).", material);
            copy = new Material(material) { name = material.name + " (Instanced)", enableInstancing = true };
            _instancedCopies.Add(material, copy);
            return copy;
        }

        private static ChunkScatterPart[] Concat(ChunkScatterPart[] a, List<ChunkScatterPart> b)
        {
            var result = new ChunkScatterPart[a.Length + b.Count];
            a.CopyTo(result, 0);
            b.CopyTo(result, a.Length);
            return result;
        }

        private static float MaxAxis(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));

        /// <summary>Play Mode: an active collider clone at the pose, or null if the prefab has no colliders.</summary>
        internal GameObject RentColliders(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            if (!HasColliders) return null;
            GameObject go = null;
            while (go == null && _pool.Count > 0) go = _pool.Pop(); // skip clones destroyed from outside
            if (go == null)
            {
                if (_colliderTemplate == null) _colliderTemplate = BuildColliderTemplate();
                go = Object.Instantiate(_colliderTemplate, PoolRoot);
                go.name = Prefab.name + " (Colliders)";
            }
            go.transform.SetPositionAndRotation(position, rotation);
            go.transform.localScale = scale;
            go.SetActive(true);
            return go;
        }

        internal void ReturnColliders(GameObject go)
        {
            if (go == null) return;
            go.SetActive(false);
            _pool.Push(go);
        }

        private GameObject BuildColliderTemplate()
        {
            GameObject template = Object.Instantiate(Prefab, PoolRoot);
            template.SetActive(false);
            template.name = Prefab.name + " (Collider Template)";
            foreach (LODGroup lod in template.GetComponentsInChildren<LODGroup>(true)) Object.DestroyImmediate(lod);
            foreach (Renderer r in template.GetComponentsInChildren<Renderer>(true)) Object.DestroyImmediate(r);
            foreach (MeshFilter f in template.GetComponentsInChildren<MeshFilter>(true)) Object.DestroyImmediate(f);
            return template;
        }

        private static Transform PoolRoot
        {
            get
            {
                if (_poolRoot != null) return _poolRoot;
                var go = new GameObject("[ChunkScatter Collider Pool]");
                Object.DontDestroyOnLoad(go);
                _poolRoot = go.transform;
                return _poolRoot;
            }
        }
    }
}
