using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Baked triangles for <see cref="StickSurface"/>, in the owner's space. Built by the locomotive rig builder.</summary>
    public class StickSurfaceSO : ScriptableObject
    {
        [SerializeField, HideInInspector] private Vector3[] _vertices = System.Array.Empty<Vector3>();
        [SerializeField, HideInInspector] private int[] _triangles = System.Array.Empty<int>();

        public Vector3[] Vertices => _vertices;
        public int[] Triangles => _triangles;

#if UNITY_EDITOR
        public void EditorSetData(Vector3[] vertices, int[] triangles)
        {
            _vertices = vertices;
            _triangles = triangles;
        }
#endif
    }
}
