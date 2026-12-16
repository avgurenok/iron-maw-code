using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Owns the generated wire meshes of one line and destroys them with it (a destroyed GameObject keeps its new Mesh()).</summary>
    public class PowerLineMeshes : MonoBehaviour
    {
        private readonly List<Mesh> _meshes = new();

        public IReadOnlyList<Mesh> Meshes => _meshes;

        public void Add(Mesh mesh)
        {
            mesh.hideFlags = HideFlags.DontSave;
            _meshes.Add(mesh);
        }

        private void OnDestroy()
        {
            foreach (Mesh mesh in _meshes)
            {
                if (mesh == null) continue;
                if (Application.isPlaying) Destroy(mesh);
                else DestroyImmediate(mesh);
            }
            _meshes.Clear();
        }
    }
}
