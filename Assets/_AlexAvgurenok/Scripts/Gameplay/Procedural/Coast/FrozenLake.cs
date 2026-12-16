using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Endless flat ice below track level. Visual: one grid patch that jumps after each rendering camera in whole
    /// texture periods (seamless, one draw call, nothing far away exists). Physics: one box in route space that grows
    /// with the generated world (RailroadGenerator calls Encapsulate) plus a wide margin, tagged as Ice.
    /// The patch is drawn after opaque geometry, so ice hidden under land costs no shading.
    /// </summary>
    [ExecuteAlways]
    public class FrozenLake : MonoBehaviour
    {
        private const float ColliderThickness = 4f;

        [SerializeField, RequiredValue] private Material _iceMaterial;
        [Tooltip("World size of one ice texture repeat, m.")]
        [SerializeField, Min(1f)] private float _textureMeters = 25f;
        [Tooltip("Grid cell of the visual patch, m; rounded to whole texture repeats.")]
        [SerializeField, Min(1f)] private float _cellMeters = 25f;
        [Tooltip("Half size of the visual patch around the camera, m. Keep at or past the camera far plane / fog end.")]
        [SerializeField, Min(50f)] private float _radiusMeters = 400f;
        [Tooltip("Ice collider margin around the generated world, m. Players walking farther fall through.")]
        [SerializeField, Min(0f)] private float _colliderMarginMeters = 3000f;

        private GameObject _visual;
        private Mesh _mesh;
        private float _snapStep;
        private bool _hasSurface;
        private float _surfaceY;
        private BoxCollider _collider;
        private Rect _routeRect;
        private bool _hasRect;

        public bool HasSurface => _hasSurface;
        public float SurfaceY => _surfaceY;

        private void OnEnable()
        {
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            EnsureVisual();
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            DestroyVisual();
        }

        /// <summary>Start a lake for a freshly generated world. routeRoot is the railroad grid frame; depth is below its origin.</summary>
        public void Setup(Transform routeRoot, float depth)
        {
            _surfaceY = routeRoot.position.y - depth;
            _hasSurface = true;
            _hasRect = false;

            var go = new GameObject("FrozenLake_Collider");
            go.transform.SetParent(routeRoot, false);
            go.transform.localPosition = new Vector3(0f, -depth - ColliderThickness * 0.5f, 0f);
            _collider = go.AddComponent<BoxCollider>();
            _collider.size = new Vector3(1f, ColliderThickness, 1f);
            go.AddComponent<GroundSurfaceTag>().Surface = GroundSurface.Ice;

            EnsureVisual();
        }

        /// <summary>Grow the collider to cover a route-space XZ rectangle (plus margin).</summary>
        public void Encapsulate(Rect routeRect)
        {
            if (_collider == null) return;
            if (!_hasRect)
            {
                _routeRect = routeRect;
                _hasRect = true;
            }
            else
            {
                _routeRect = Rect.MinMaxRect(Mathf.Min(_routeRect.xMin, routeRect.xMin), Mathf.Min(_routeRect.yMin, routeRect.yMin),
                    Mathf.Max(_routeRect.xMax, routeRect.xMax), Mathf.Max(_routeRect.yMax, routeRect.yMax));
            }

            Vector2 center = _routeRect.center;
            Vector3 local = _collider.transform.localPosition;
            _collider.transform.localPosition = new Vector3(center.x, local.y, center.y);
            _collider.size = new Vector3(_routeRect.width + _colliderMarginMeters * 2f, ColliderThickness,
                _routeRect.height + _colliderMarginMeters * 2f);
        }

        /// <summary>World torn down: the collider went with the route root; hide the ice until the next Setup.</summary>
        public void Clear()
        {
            _hasSurface = false;
            _hasRect = false;
            _collider = null;
            if (_visual != null) _visual.SetActive(false);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera cam)
        {
            if (!_hasSurface || _visual == null) return;
            if (!_visual.activeSelf) _visual.SetActive(true);

            Vector3 p = cam.transform.position;
            float x = Mathf.Round(p.x / _snapStep) * _snapStep;
            float z = Mathf.Round(p.z / _snapStep) * _snapStep;
            _visual.transform.SetPositionAndRotation(new Vector3(x, _surfaceY, z), Quaternion.identity);
        }

        private void EnsureVisual()
        {
            if (_visual != null || _iceMaterial == null) return;

            _snapStep = _textureMeters * Mathf.Max(1, Mathf.RoundToInt(_cellMeters / _textureMeters));
            _mesh = BuildPatch(_snapStep, Mathf.Max(1, Mathf.CeilToInt(_radiusMeters / _snapStep)), _textureMeters);

            _visual = new GameObject("FrozenLake_Ice") { hideFlags = HideFlags.DontSave };
            _visual.transform.SetParent(transform, false);
            _visual.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = _visual.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _iceMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            _visual.SetActive(_hasSurface);
        }

        private void DestroyVisual()
        {
            if (_visual != null)
            {
                if (Application.isPlaying) Destroy(_visual);
                else DestroyImmediate(_visual);
            }
            if (_mesh != null)
            {
                if (Application.isPlaying) Destroy(_mesh);
                else DestroyImmediate(_mesh);
            }
            _visual = null;
            _mesh = null;
        }

        /// <summary>Flat grid centered at origin; UV = position / texture size, so whole-step moves keep the pattern still.</summary>
        private static Mesh BuildPatch(float cell, int halfCells, float textureMeters)
        {
            int n = halfCells * 2;
            var vertices = new Vector3[(n + 1) * (n + 1)];
            var normals = new Vector3[vertices.Length];
            var uvs = new Vector2[vertices.Length];
            for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                {
                    int i = z * (n + 1) + x;
                    var p = new Vector3((x - halfCells) * cell, 0f, (z - halfCells) * cell);
                    vertices[i] = p;
                    normals[i] = Vector3.up;
                    uvs[i] = new Vector2(p.x, p.z) / textureMeters;
                }

            var triangles = new int[n * n * 6];
            for (int z = 0, t = 0; z < n; z++)
                for (int x = 0; x < n; x++, t += 6)
                {
                    int i = z * (n + 1) + x;
                    triangles[t] = i;
                    triangles[t + 1] = i + n + 1;
                    triangles[t + 2] = i + 1;
                    triangles[t + 3] = i + 1;
                    triangles[t + 4] = i + n + 1;
                    triangles[t + 5] = i + n + 2;
                }

            var mesh = new Mesh
            {
                name = "FrozenLake_Patch",
                hideFlags = HideFlags.DontSave,
                indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(n * cell, 1f, n * cell));
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
