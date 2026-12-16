using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The visible surface of a model, baked as triangles in this object's space (FBX meshes are not readable in
    /// a build). Box colliders only approximate a hull: the belly walls sit 1-12 cm off the visible wall, so a
    /// sheet stuck by the collider hit floats or sinks into it. PaperSheet refines its hit against this.
    /// Assumes unit scale on this transform.
    /// </summary>
    public class StickSurface : MonoBehaviour
    {
        [SerializeField] private StickSurfaceSO _surface;

        /// <summary>Nearest front-facing triangle along the world ray within <paramref name="maxDistance"/>.</summary>
        public bool Raycast(Ray ray, float maxDistance, out Vector3 point, out Vector3 normal, out float distance)
        {
            point = normal = default;
            distance = maxDistance;
            if (_surface == null) return false;

            Vector3 origin = transform.InverseTransformPoint(ray.origin);
            Vector3 direction = transform.InverseTransformDirection(ray.direction);
            Vector3[] v = _surface.Vertices;
            int[] t = _surface.Triangles;
            bool found = false;

            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                Vector3 e1 = b - a, e2 = c - a;
                Vector3 face = Vector3.Cross(e1, e2);
                if (Vector3.Dot(face, direction) >= 0f) continue; // back face: the inside of the wall

                // Möller–Trumbore.
                Vector3 p = Vector3.Cross(direction, e2);
                float det = Vector3.Dot(e1, p);
                if (Mathf.Abs(det) < 1e-9f) continue;
                float inv = 1f / det;
                Vector3 s = origin - a;
                float u = Vector3.Dot(s, p) * inv;
                if (u < 0f || u > 1f) continue;
                Vector3 q = Vector3.Cross(s, e1);
                float w = Vector3.Dot(direction, q) * inv;
                if (w < 0f || u + w > 1f) continue;
                float d = Vector3.Dot(e2, q) * inv;
                if (d <= 0f || d >= distance) continue;

                distance = d;
                normal = face;
                found = true;
            }

            if (!found) return false;
            point = ray.origin + ray.direction * distance;
            normal = transform.TransformDirection(normal).normalized;
            return true;
        }

#if UNITY_EDITOR
        public void EditorSetup(StickSurfaceSO surface) => _surface = surface;
#endif
    }
}
