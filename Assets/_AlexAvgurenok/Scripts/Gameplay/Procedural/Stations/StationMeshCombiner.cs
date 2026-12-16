using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Merges the static renderers of a built station part into a few meshes: one per spatial cell and render
    /// setup, one submesh per material. With the kit atlas almost everything shares IM_AtlasPixel, so a facade shell of
    /// ~200 module renderers becomes ~20 draws (and as many shadow draws). WebGL pays per draw call, not per vertex.
    /// Left alone (keep their own renderers): anything under a MonoBehaviour within the part (gates, altar, shop props,
    /// spinners, beacons: code moves or reads them), transparent materials, non-readable meshes.
    /// Colliders stay on the original objects (their renderers are only disabled), so footsteps and physics are unchanged.
    /// Sources keep their shader user value apart; one carrying SphericalFarClip.FarTierUserBit (StationBuilder tags the
    /// facades) yields a collider-free combined renderer that SphericalFarClip.MarkFarTier moves into the far tier.
    /// </summary>
    public static class StationMeshCombiner
    {
        /// <summary>Cell edge, m: big enough for few draws, small enough that frustum culling still drops most cells.</summary>
        public const float CellSize = 64f;
        private const int TransparentQueue = (int)RenderQueue.GeometryLast + 1;

        private readonly struct GroupKey
        {
            public readonly Vector2Int Cell;
            public readonly ShadowCastingMode Shadows;
            public readonly bool ReceiveShadows;
            public readonly int Layer;
            public readonly uint RenderingLayers;
            public readonly uint UserValue;

            public GroupKey(Vector2Int cell, MeshRenderer r)
            {
                Cell = cell;
                Shadows = r.shadowCastingMode;
                ReceiveShadows = r.receiveShadows;
                Layer = r.gameObject.layer;
                RenderingLayers = r.renderingLayerMask;
                UserValue = r.GetShaderUserValue();
            }
        }

        private sealed class Group
        {
            public readonly List<Material> Materials = new();
            public readonly List<List<CombineInstance>> Parts = new();
            public Renderer Template;

            public void Add(Material material, CombineInstance part)
            {
                int i = Materials.IndexOf(material);
                if (i < 0)
                {
                    Materials.Add(material);
                    Parts.Add(new List<CombineInstance>());
                    i = Materials.Count - 1;
                }
                Parts[i].Add(part);
            }
        }

        /// <summary>Combine everything combinable under <paramref name="root"/>, streamed within the budget.</summary>
        public static IEnumerator CombinePart(Transform root, StreamingBudget budget, float cellSize = CellSize)
        {
            Dictionary<GroupKey, Group> groups = Collect(root, root, cellSize, null, out List<MeshRenderer> sources);
            if (groups.Count == 0) yield break;
            if (budget.Exhausted) { yield return null; budget.BeginFrame(); }

            int index = 0;
            foreach (KeyValuePair<GroupKey, Group> pair in groups)
            {
                Build(root, pair.Key, pair.Value, $"Combined_{index++:000}");
                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }
            foreach (MeshRenderer r in sources) r.enabled = false;
        }

        /// <summary>One mesh per render setup for a small rigid group (a facade extension column); <paramref name="keep"/> stays separate.</summary>
        public static void CombineNow(Transform root, Transform keep = null)
        {
            Dictionary<GroupKey, Group> groups = Collect(root, root, float.PositiveInfinity, keep, out List<MeshRenderer> sources);
            int index = 0;
            foreach (KeyValuePair<GroupKey, Group> pair in groups)
                Build(root, pair.Key, pair.Value, $"Combined_{index++:000}");
            foreach (MeshRenderer r in sources) r.enabled = false;
        }

        private static Dictionary<GroupKey, Group> Collect(Transform root, Transform space, float cellSize, Transform keep,
            out List<MeshRenderer> sources)
        {
            var groups = new Dictionary<GroupKey, Group>();
            sources = new List<MeshRenderer>();
            Matrix4x4 toSpace = space.worldToLocalMatrix;
            var materials = new List<Material>();

            foreach (MeshRenderer r in root.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!r.enabled || (keep != null && r.transform.IsChildOf(keep)) || IsDriven(r.transform, root)) continue;
                if (!r.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Mesh mesh = filter.sharedMesh;
                r.GetSharedMaterials(materials);
                if (materials.Count == 0 || !AllOpaque(materials)) continue;

                Vector3 center = toSpace.MultiplyPoint3x4(r.bounds.center);
                var cell = float.IsInfinity(cellSize)
                    ? Vector2Int.zero
                    : new Vector2Int(Mathf.FloorToInt(center.x / cellSize), Mathf.FloorToInt(center.z / cellSize));
                var key = new GroupKey(cell, r);
                if (!groups.TryGetValue(key, out Group group)) groups[key] = group = new Group { Template = r };

                Matrix4x4 matrix = toSpace * r.localToWorldMatrix;
                int subMeshes = Mathf.Min(mesh.subMeshCount, materials.Count);
                for (int s = 0; s < subMeshes; s++)
                    group.Add(materials[s], new CombineInstance { mesh = mesh, subMeshIndex = s, transform = matrix });
                sources.Add(r);
            }
            return groups;
        }

        /// <summary>Under a MonoBehaviour between the renderer and the part root: code may move, swap or read it.</summary>
        private static bool IsDriven(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
                if (t.TryGetComponent(out MonoBehaviour _)) return true;
            return false;
        }

        private static bool AllOpaque(List<Material> materials)
        {
            foreach (Material m in materials)
                if (m == null || m.renderQueue >= TransparentQueue) return false;
            return true;
        }

        private static void Build(Transform root, GroupKey key, Group group, string name)
        {
            var perMaterial = new CombineInstance[group.Materials.Count];
            long vertices = 0;
            for (int i = 0; i < group.Materials.Count; i++)
            {
                var part = new Mesh { indexFormat = IndexFormat.UInt32 };
                part.CombineMeshes(group.Parts[i].ToArray(), true, true);
                vertices += part.vertexCount;
                perMaterial[i] = new CombineInstance { mesh = part, transform = Matrix4x4.identity };
            }

            var mesh = new Mesh
            {
                name = $"{root.name}_{name}",
                indexFormat = vertices > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.CombineMeshes(perMaterial, false, false);
            foreach (CombineInstance c in perMaterial) DestroyAny(c.mesh);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true); // GPU only: nothing reads it back (colliders keep the originals)

            var go = new GameObject(name) { layer = key.Layer };
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = group.Materials.ToArray();
            renderer.shadowCastingMode = key.Shadows;
            renderer.receiveShadows = key.ReceiveShadows;
            renderer.renderingLayerMask = key.RenderingLayers;
            renderer.lightProbeUsage = group.Template.lightProbeUsage;
            renderer.reflectionProbeUsage = group.Template.reflectionProbeUsage;
            renderer.SetShaderUserValue(key.UserValue);
            if ((key.UserValue & SphericalFarClip.FarTierUserBit) != 0) SphericalFarClip.MarkFarTier(renderer); // colliders stay on the sources
            go.AddComponent<RuntimeMeshOwner>().Own(mesh);
        }

        private static void DestroyAny(Object o)
        {
            if (Application.isPlaying) Object.Destroy(o);
            else Object.DestroyImmediate(o);
        }
    }
}
