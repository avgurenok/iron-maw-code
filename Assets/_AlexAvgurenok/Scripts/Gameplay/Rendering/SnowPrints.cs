using Avgurenok.API;
using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Footprints in snow (players and the TrailHunter) as ONE pooled mesh on the "IRON MAW/PSX Lit" material, so prints get
    /// the world's light steps, dither, vertex snap and 5-bit color on every platform. No URP DecalProjector: the Web
    /// renderer has no decal feature (Screen Space decals were smooth-lit outside the PSX look).
    ///
    /// Only real snow takes a print: the ray under the foot must hit a collider bound to Snow in GroundSurfaceMaterials
    /// (material or GroundSurfaceTag), facing up, without a Rigidbody (train, items), and off the track bed. Plinths,
    /// props and unbound geometry never get prints.
    ///
    /// Look: the material is PSX Lit with Decal + Alpha Clip + Vertex Color (+ Depth Offset -2/-2), the same keyword set as
    /// the cowcatcher IM_Decal, so no new shader variant. Vertex alpha is the print's fade: with _DecalVertexAlphaFade the
    /// forward pass clips it against a screen Bayer threshold, so an old print dissolves in dither steps. Like BloodDecals,
    /// a runtime material copy sits in the first transparent queue with ZWrite off: prints only test the scene depth, never
    /// each other, and don't feed the Ink Edges depth.
    ///
    /// Pool: a ring of _capacity quads; a new print replaces the oldest. Vertices live in this object's local space, so a
    /// floating-origin rebase (WorldOrigin shifts the RunSystems root) carries them along. Dies with RunSystems (restart).
    ///
    /// Network: purely visual. Every client prints locally from step events it already gets (player step RPC, hunter step RPC).
    /// Access: IRuntimeRegistry Slot&lt;SnowPrints&gt; (lives on RunSystems/Route; spawn order on clients is not guaranteed).
    /// </summary>
    public class SnowPrints : MonoBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue, Tooltip("PSX Lit: Decal + Alpha Clip + Vertex Color, Depth Offset -2/-2, " +
                                                "Decal Vertex Alpha Dissolve on. Built by IRON MAW/Run/Rebuild Run Systems.")]
        private Material _material;

        [SerializeField, RequiredValue, Tooltip("Snow test: only colliders bound to Snow here take prints.")]
        private GroundSurfaceMaterialsSO _surfaces;

        [SerializeField, Range(16, 1024), Tooltip("Prints alive at once (all players + hunter); the oldest is replaced.")]
        private int _capacity = 384;

        [SerializeField, Range(0f, 0.02f), Tooltip("Lift above the ground along its normal, m (plus the material depth offset).")]
        private float _surfaceOffset = 0.004f;

        [SerializeField, Range(0f, 1f), Tooltip("Minimum ground normal Y: steeper slopes take no print.")]
        private float _minNormalUp = 0.6f;

        [SerializeField, Min(0.1f), Tooltip("Ray start above the foot point, m.")]
        private float _rayUp = 0.6f;

        [SerializeField, Min(0.1f), Tooltip("Ray length down from its start, m.")]
        private float _rayLength = 1.6f;

        [Header("Track")]
        [Tooltip("No prints within this distance of the track axis, m (the track bed between the rails; " +
                 "same as PlayerGroundSurface's track rule).")]
        [SerializeField, Min(0f)] private float _trackHalfWidth = 1.5f;
        [SerializeField, Min(0f)] private float _trackMaxHeight = 0.75f;

        private const float CornerProbe = 0.25f;

        private readonly RaycastHit[] _hits = new RaycastHit[8];

        private Mesh _mesh;
        private Material _runtimeMaterial;
        private Transform _space;
        private Vector3[] _positions;
        private Vector3[] _normals;
        private Color32[] _colors;
        private float[] _bornAt;
        private float[] _lifetime;
        private float[] _fadeSeconds;
        private byte[] _alpha;
        private int _next;
        private int _alive;
        private bool _positionsDirty, _colorsDirty;
        private Bounds _bounds;

        private TrainPath _track;
        private IDisposable _trackSubscription;

        [NonSerialized] private bool _registered;

        private void Awake()
        {
            if (_material == null)
            {
                Debug.LogError($"[{nameof(SnowPrints)}] No material on '{name}': footprints are off.", this);
                enabled = false;
                return;
            }

            _runtimeMaterial = new Material(_material)
            {
                name = _material.name + " (runtime)",
                renderQueue = (int)RenderQueue.GeometryLast + 1,
            };
            _runtimeMaterial.SetFloat(ZWriteId, 0f);

            BuildMesh();

            var go = new GameObject("SnowPrintsMesh");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _runtimeMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            renderer.sortingOrder = -32000; // before every other transparent, as the blood decals
            _space = go.transform;

            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);
            _registered = true;
        }

        private void OnEnable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                _trackSubscription = registry.Slot<TrainPath>().Bind(track => { _track = track; return () => _track = null; });
        }

        private void OnDisable()
        {
            _trackSubscription?.Dispose();
            _trackSubscription = null;
        }

        private void OnDestroy()
        {
            // The locator is already torn down when exiting play mode (same guard as BloodDecals).
            if (_registered && ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
            if (_runtimeMaterial != null) Destroy(_runtimeMaterial);
            if (_mesh != null) Destroy(_mesh);
        }

        /// <summary>
        /// A print centered under <paramref name="foot"/> (any height within the ray), toe along <paramref name="forward"/>.
        /// <paramref name="length"/> = quad side, m (the texture is a square with the sole in the middle).
        /// False when the ground there is not real snow.
        /// </summary>
        public bool TrySpawn(Vector3 foot, Vector3 forward, float length, float lifetimeSeconds, float fadeSeconds)
        {
            if (!isActiveAndEnabled || _mesh == null) return false;
            if (!TryFindSnow(foot, out RaycastHit hit)) return false;

            Vector3 n = hit.normal;
            Vector3 f = Vector3.ProjectOnPlane(forward, n);
            if (f.sqrMagnitude < 1e-6f) return false;
            f = f.normalized * (length * 0.5f);
            Vector3 r = Vector3.Cross(n, f.normalized) * (length * 0.5f);

            int slot = _next;
            _next = (_next + 1) % _capacity;
            if (_bornAt[slot] < 0f) _alive++;

            int v = slot * 4;
            // Heel-left, heel-right, toe-right, toe-left (uv 00, 10, 11, 01).
            _positions[v + 0] = Corner(hit, hit.point - r - f, n);
            _positions[v + 1] = Corner(hit, hit.point + r - f, n);
            _positions[v + 2] = Corner(hit, hit.point + r + f, n);
            _positions[v + 3] = Corner(hit, hit.point - r + f, n);
            Vector3 localNormal = _space.InverseTransformDirection(n);
            for (int i = 0; i < 4; i++)
            {
                _normals[v + i] = localNormal;
                _colors[v + i] = new Color32(255, 255, 255, 255);
                if (_alive == 1 && i == 0) _bounds = new Bounds(_positions[v], Vector3.zero);
                else _bounds.Encapsulate(_positions[v + i]);
            }

            _bornAt[slot] = Time.time;
            _lifetime[slot] = Mathf.Max(0.1f, lifetimeSeconds);
            _fadeSeconds[slot] = Mathf.Clamp(fadeSeconds, 0.01f, _lifetime[slot]);
            _alpha[slot] = 255;
            _positionsDirty = _colorsDirty = true;
            return true;
        }

        private bool TryFindSnow(Vector3 foot, out RaycastHit result)
        {
            result = default;
            int count = Physics.RaycastNonAlloc(foot + Vector3.up * _rayUp, Vector3.down, _hits, _rayLength,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            int best = -1;
            for (int i = 0; i < count; i++)
            {
                if (_hits[i].collider is CharacterController) continue;
                if (best < 0 || _hits[i].distance < _hits[best].distance) best = i;
            }
            if (best < 0) return false;

            RaycastHit hit = _hits[best];
            if (hit.normal.y < _minNormalUp || hit.rigidbody != null) return false;
            if (!GroundSurfaceProbe.TryGetSurface(hit, _surfaces, out GroundSurface surface) || surface != GroundSurface.Snow)
                return false;
            if (_track != null && _track.TryGetAxisDistance(hit.point, out float distance, out float axisHeight)
                               && distance <= _trackHalfWidth && Mathf.Abs(hit.point.y - axisHeight) <= _trackMaxHeight)
                return false;

            result = hit;
            return true;
        }

        // Corner snapped onto the same collider (gentle drifts), else left on the center plane; then lifted, in mesh space.
        private Vector3 Corner(in RaycastHit center, Vector3 planePoint, Vector3 n)
        {
            Vector3 point = planePoint;
            var ray = new Ray(planePoint + n * CornerProbe, -n);
            if (center.collider.Raycast(ray, out RaycastHit hit, CornerProbe * 2f)) point = hit.point;
            return _space.InverseTransformPoint(point + n * _surfaceOffset);
        }

        private void Update()
        {
            if (_alive == 0) return;

            float now = Time.time;
            for (int slot = 0; slot < _capacity; slot++)
            {
                if (_bornAt[slot] < 0f) continue;

                float remaining = _lifetime[slot] - (now - _bornAt[slot]);
                byte alpha;
                if (remaining <= 0f)
                {
                    alpha = 0;
                    _bornAt[slot] = -1f;
                    _alive--;
                }
                else
                {
                    // 16 levels: the shader's Bayer threshold has 16 steps, finer changes are invisible.
                    float t = Mathf.Clamp01(remaining / _fadeSeconds[slot]);
                    alpha = (byte)(Mathf.CeilToInt(t * 16f) * 255 / 16);
                }
                if (alpha == _alpha[slot]) continue;

                _alpha[slot] = alpha;
                int v = slot * 4;
                for (int i = 0; i < 4; i++) _colors[v + i].a = alpha;
                _colorsDirty = true;
            }
        }

        private void LateUpdate()
        {
            if (_positionsDirty)
            {
                _mesh.SetVertices(_positions);
                _mesh.SetNormals(_normals);
                _mesh.bounds = _bounds;
                _positionsDirty = false;
            }
            if (_colorsDirty)
            {
                _mesh.SetColors(_colors);
                _colorsDirty = false;
            }
        }

        private void BuildMesh()
        {
            int vertices = _capacity * 4;
            _positions = new Vector3[vertices];
            _normals = new Vector3[vertices];
            _colors = new Color32[vertices];
            var uvs = new Vector2[vertices];
            var triangles = new int[_capacity * 6];
            for (int slot = 0; slot < _capacity; slot++)
            {
                int v = slot * 4, t = slot * 6;
                uvs[v + 0] = new Vector2(0f, 0f);
                uvs[v + 1] = new Vector2(1f, 0f);
                uvs[v + 2] = new Vector2(1f, 1f);
                uvs[v + 3] = new Vector2(0f, 1f);
                // Clockwise seen from the normal side (Unity front face).
                triangles[t + 0] = v; triangles[t + 1] = v + 3; triangles[t + 2] = v + 2;
                triangles[t + 3] = v; triangles[t + 4] = v + 2; triangles[t + 5] = v + 1;
                for (int i = 0; i < 4; i++) _normals[v + i] = Vector3.up;
            }

            _bornAt = new float[_capacity];
            _lifetime = new float[_capacity];
            _fadeSeconds = new float[_capacity];
            _alpha = new byte[_capacity];
            for (int slot = 0; slot < _capacity; slot++) _bornAt[slot] = -1f;

            _mesh = new Mesh { name = "SnowPrints" };
            _mesh.MarkDynamic();
            _mesh.SetVertices(_positions);
            _mesh.SetNormals(_normals);
            _mesh.SetColors(_colors);
            _mesh.SetUVs(0, uvs);
            _mesh.SetTriangles(triangles, 0);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one);
        }

        [NoAutoStaticsCleanup] private static readonly int ZWriteId = Shader.PropertyToID("_ZWrite");

#if UNITY_EDITOR
        /// <summary>Builder hook (RunSystemsBuilder).</summary>
        public void EditorSetup(Material material, GroundSurfaceMaterialsSO surfaces)
        {
            _material = material;
            _surfaces = surfaces;
        }
#endif
    }
}
