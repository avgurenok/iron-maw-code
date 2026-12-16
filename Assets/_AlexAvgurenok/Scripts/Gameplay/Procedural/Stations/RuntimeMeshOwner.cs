using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Destroys a mesh created at runtime (combined station geometry) together with its GameObject; meshes are not GC'd.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class RuntimeMeshOwner : MonoBehaviour
    {
        [SerializeField] private Mesh _mesh;

        public void Own(Mesh mesh) => _mesh = mesh;

        private void OnDestroy()
        {
            if (_mesh == null) return;
            if (Application.isPlaying) Destroy(_mesh);
            else DestroyImmediate(_mesh);
        }
    }
}
