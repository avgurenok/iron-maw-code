using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Material → surface bindings. To give new geometry its own footstep sound, add its material to a list here;
    /// no tags or code needed. Multi-material meshes resolve per submesh (MeshCollider hit triangle).
    /// </summary>
    [CreateAssetMenu(fileName = "GroundSurfaceMaterials", menuName = "IRON MAW/Audio/Ground Surface Materials")]
    public class GroundSurfaceMaterialsSO : ScriptableObject
    {
        [Serializable]
        private struct Binding
        {
            public GroundSurface Surface;
            public Material[] Materials;
        }

        [SerializeField] private Binding[] _bindings = Array.Empty<Binding>();

        [Header("Kit atlas: one material, surface per palette entry (written by KitAtlasBuilder)")]
        [SerializeField] private Material[] _atlasMaterials = Array.Empty<Material>();
        [Tooltip("Palette entry (vertex alpha of the hit triangle) -> GroundSurface, -1 = none.")]
        [SerializeField] private int[] _atlasEntrySurfaces = Array.Empty<int>();

        private Dictionary<Material, GroundSurface> _lookup;
        // Palette entry per triangle of each atlas mesh walked on (readable kit meshes), built on first contact.
        [NonSerialized] private Dictionary<Mesh, byte[]> _triangleEntries;

        /// <summary>Surface of a hit: atlas materials resolve per triangle through its palette entry, others per material.</summary>
        public bool TryGetSurface(Material material, Mesh mesh, int triangleIndex, out GroundSurface surface)
        {
            material = AtlasMaterialAliases.Resolve(material);
            if (material == null || Array.IndexOf(_atlasMaterials, material) < 0) return TryGetSurface(material, out surface);
            surface = default;
            int entry = EntryOf(mesh, triangleIndex);
            if (entry < 0 || entry >= _atlasEntrySurfaces.Length || _atlasEntrySurfaces[entry] < 0) return false;
            surface = (GroundSurface)_atlasEntrySurfaces[entry];
            return true;
        }

        private int EntryOf(Mesh mesh, int triangleIndex)
        {
            if (mesh == null || triangleIndex < 0) return -1;
            _triangleEntries ??= new Dictionary<Mesh, byte[]>();
            if (!_triangleEntries.TryGetValue(mesh, out byte[] entries))
            {
                entries = Array.Empty<byte>();
                if (mesh.isReadable)
                {
                    int[] triangles = mesh.triangles;
                    Color32[] colors = mesh.colors32;
                    if (colors.Length == mesh.vertexCount)
                    {
                        entries = new byte[triangles.Length / 3];
                        for (int t = 0; t < entries.Length; t++) entries[t] = colors[triangles[t * 3]].a;
                    }
                }
                if (entries.Length == 0) Debug.LogWarning($"[{name}] Atlas mesh {mesh.name} is not readable or has no vertex colors: no footstep surface.", this);
                _triangleEntries[mesh] = entries;
            }
            return triangleIndex < entries.Length ? entries[triangleIndex] : -1;
        }

#if UNITY_EDITOR
        public void EditorSetAtlas(Material[] materials, int[] entrySurfaces, ICollection<Material> absorbed)
        {
            _atlasMaterials = materials;
            _atlasEntrySurfaces = entrySurfaces;
            for (int i = 0; i < _bindings.Length; i++)
                if (_bindings[i].Materials != null)
                    _bindings[i].Materials = Array.FindAll(_bindings[i].Materials, m => m != null && !absorbed.Contains(m));
            _lookup = null;
            _triangleEntries = null;
        }
#endif

        public bool TryGetSurface(Material material, out GroundSurface surface)
        {
            surface = default;
            if (material == null) return false;
            _lookup ??= BuildLookup();
            return _lookup.TryGetValue(material, out surface);
        }

        private Dictionary<Material, GroundSurface> BuildLookup()
        {
            var lookup = new Dictionary<Material, GroundSurface>();
            foreach (Binding binding in _bindings)
            {
                if (binding.Materials == null) continue;
                foreach (Material material in binding.Materials)
                {
                    if (material == null) continue;
                    if (lookup.TryGetValue(material, out GroundSurface other) && other != binding.Surface)
                        Debug.LogWarning($"[{name}] {material.name} is bound to both {other} and {binding.Surface}; {other} wins.", this);
                    else
                        lookup[material] = binding.Surface;
                }
            }
            return lookup;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            _lookup = null;
            _triangleEntries = null;
        }
#endif
    }
}
