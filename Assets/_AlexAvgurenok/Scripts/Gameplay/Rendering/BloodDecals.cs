using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Blood on surfaces as pooled mesh decals. Each decal is a small grid with a splatter atlas cell on the
    /// "IRON MAW/PSX Lit" material, so it gets the same light steps, dither, vertex jitter and 5-bit color as the wall.
    ///
    /// Why not URP DecalProjector: on Web_RPAsset (WebGL) it falls back to Screen Space, drawn with smooth URP
    /// lighting outside the PSX look, and DBuffer is unavailable on GL/WebGL. Mesh decals use the world shader on
    /// every platform. Web_Renderer does NOT need (and must not have) the decal renderer feature.
    ///
    /// Sticking to surfaces:
    ///   - 3.5 mm offset plus Depth Offset -2/-2 in the material; the gap alone fails at grazing angles because
    ///     decal and wall vertices snap to the screen grid independently (see _DepthOffsetFactor in PSXLit.shader).
    ///   - Decal vs decal: overlapping pools are coplanar, so depth testing between them z-fights, and on the moving
    ///     train the fight pattern crawls in bands (world-space float precision changes every frame). So decals use
    ///     a runtime copy of the material in the FIRST transparent queue with ZWrite off and a rising sortingOrder:
    ///     they only test against the scene's depth, and the newest decal is drawn on top. Negative orders keep
    ///     them before all other transparents (snow, droplets, glass), which would otherwise be painted over.
    ///   - Vertices are written in the parent collider's local space with an identity decal transform, so the decal
    ///     rides the train and doesn't shear under a non-uniformly scaled parent.
    ///   - Each vertex is raycast onto the collider to wrap curved shells. If a corner hangs past an edge the decal
    ///     shrinks and retries; if it still doesn't fit it is skipped (floating blood is worse than none).
    ///   - Physics lags the visuals: autoSyncTransforms is off and the train syncs to PhysX only in FixedUpdate, so
    ///     Update raycasts see colliders up to 40 cm behind at 20 m/s. World points are first mapped from the
    ///     Rigidbody pose to the transform pose (StaleToCurrent).
    ///
    /// Pool: fixed size, created in Awake; new blood replaces the oldest, spawning allocates nothing. If a decal's
    /// parent is destroyed, the slot recreates its GameObject on next use; the mesh belongs to the pool.
    ///
    /// Network: purely visual, syncs nothing. Spawn is called locally on EVERY client from a hit event everyone
    /// already received (ClientRpc / NetworkVariable change). Rotation, size and atlas cell differ per client by design.
    ///
    /// Access: <c>ServiceLocator.Resolve&lt;IRuntimeRegistry&gt;().TryGetFirst(out BloodDecals blood)</c>.
    /// </summary>
    public partial class BloodDecals : MonoBehaviour, IRuntimable
    {
        [Header("Look")]
        [SerializeField, RequiredValue, Tooltip("PSX Lit: Alpha Clip, Depth Offset -2/-2, atlas in Base Map.")]
        private Material _material;

        [SerializeField, Tooltip("Multiplies the material's Base Color (runtime copy). Below white darkens the blood. " +
                                 "Read only in Awake.")]
        private Color _tint = new(0.62f, 0.62f, 0.62f, 1f);

        [SerializeField, Min(1), Tooltip("Atlas cells horizontally.")]
        private int _atlasColumns = 8;

        [SerializeField, Min(1), Tooltip("Atlas cells vertically.")]
        private int _atlasRows = 4;

        [SerializeField, Min(1), Tooltip("Filled cells, a prefix in index order (cell / columns = row from the " +
                                         "BOTTOM of the image). The rest of the atlas is empty.")]
        private int _atlasCellCount = 19;

        [SerializeField, Min(0), Tooltip("First cell of the vendor stains (SBS Horror_Stain); cells from here to " +
                                         "_atlasCellCount are picked with _vendorChance instead of by count.")]
        private int _vendorCellsFrom = 16;

        [SerializeField, Range(0f, 1f), Tooltip("Chance a decal uses a vendor stain (by count it would be 3/19 = 16 %).")]
        private float _vendorChance = 0.3f;

        [SerializeField, Tooltip("Quad side, m, random in this range. Atlas cell is 32 px, " +
                                 "so 0.5 m is ~64 px/m, matching the train texel density.")]
        private Vector2 _sizeRange = new(0.45f, 1.1f);

        [SerializeField, Range(0f, 0.02f), Tooltip("Lift above the surface, m. The material's " +
                                                   "Depth Offset does the rest.")]
        private float _surfaceOffset = 0.0035f;

        [SerializeField, Range(1, 4), Tooltip("Quad is split into NxN cells: less affine texture swim " +
                                              "and vertices to wrap curved surfaces. " +
                                              "Read only in Awake.")]
        private int _subdivisions = 2;

        [Header("Fit")]
        [SerializeField, Range(0, 4), Tooltip("How many times to shrink the decal if a corner hangs past an edge.")]
        private int _shrinkAttempts = 2;

        [SerializeField, Range(0.3f, 0.9f)]
        private float _shrinkFactor = 0.7f;

        [Header("Pool")]
        [SerializeField, Range(8, 256), Tooltip("Max decals alive at once. Read only in Awake.")]
        private int _poolSize = 64;

        [Header("Spray")]
        [SerializeField, Tooltip("Layers SpawnSpray rays hit. Do not include players or held items.")]
        private LayerMask _sprayMask = ~0;

        [Header("Pools around a body (SpawnPoolsAround)")]
        [SerializeField, Tooltip("Pools per wound.")]
        private Vector2Int _poolCount = new(3, 5);

        [SerializeField, Tooltip("Horizontal pool distance from the body, m.")]
        private Vector2 _poolRadius = new(0.15f, 1.0f);

        [SerializeField, Min(0.5f), Tooltip("Downward ray length from above the pool, m.")]
        private float _poolRayLength = 3f;

        [SerializeField, Range(0f, 1f), Tooltip("Pools only on floors: normal must be at least this upright (cos to vertical).")]
        private float _poolMinNormalUp = 0.55f;

        [SerializeField, Range(1, 5), Tooltip("Attempts per pool; near a ledge the decal may not fit, so another spot is tried.")]
        private int _poolAttempts = 3;

        [SerializeField, Min(0f), Tooltip("Wall splashes: wall may be at most this far beyond the pool, m.")]
        private float _wallReach = 0.6f;

        [SerializeField, Range(0f, 60f), Tooltip("Wall ray tilts down by a random angle up to this, degrees.")]
        private float _wallTiltDown = 30f;

        [SerializeField, Range(0.3f, 1.5f), Tooltip("Size multiplier of SpawnOnImpact stains (wall/ceiling hit).")]
        private float _impactSizeScale = 0.8f;

        [Header("Splatter (droplets with every SpawnPoolsAround)")]
        [SerializeField, Tooltip("IRON MAW/PSX Lit Particles without a texture: a droplet is a solid square. " +
                                 "Empty disables droplets.")]
        private Material _splatterMaterial;

        [SerializeField, Tooltip("Droplets per burst (times pool size).")]
        private Vector2Int _splatterCount = new(42, 70);

        [SerializeField, Tooltip("Droplet side, m. 2-4 cm is a couple of pixels at PSX resolution.")]
        private Vector2 _splatterSize = new(0.02f, 0.045f);

        [SerializeField, Tooltip("Launch speed, m/s.")]
        private Vector2 _splatterSpeed = new(1.2f, 3.5f);

        [SerializeField, Tooltip("Lifetime, s. Touching a surface kills a droplet earlier.")]
        private Vector2 _splatterLifetime = new(0.35f, 0.7f);

        /// <summary>Droplet palette (deep crimson), shared with the knife's hit/self-cut bursts. In code, not serialized, so scenes cannot override it.</summary>
        public static readonly Color DropletColorA = new(0.26f, 0f, 0.03f), DropletColorB = new(0.48f, 0.02f, 0.07f);

        private ParticleSystem _worldSplatter, _trainSplatter;
        private Transform _trainSplatterFloor;

        private readonly RaycastHit[] _poolHits = new RaycastHit[16];


        // Draw order among decals (see class doc). Renumbered from the oldest slot before it reaches -1.
        private const int FirstSortingOrder = -32000, LastSortingOrder = -1000;
        private int _sortingOrder = FirstSortingOrder;
        private Material _runtimeMaterial;

        private Mesh[] _meshes;
        private GameObject[] _objects;
        private MeshRenderer[] _renderers;
        private int _next;
        private uint _defaultRenderingLayers;

        // Scratch buffers shared by all slots (same topology); spawn fills them and copies into its mesh.
        // Separate indices for mirrored parents, see Commit.
        private int _grid;
        private Vector3[] _worldPositions;
        private Vector3[] _worldNormals;
        private bool[] _onSurface;
        private Vector3[] _positions;
        private Vector3[] _normals;
        private Vector2[] _uvs;
        private int[] _triangles;
        private int[] _trianglesMirrored;

        private int Corner0 => 0;
        private int Corner1 => _grid - 1;
        private int Corner2 => _grid * (_grid - 1);
        private int Corner3 => _grid * _grid - 1;


        private void Reset() => _sprayMask = LayerMask.GetMask("Default", "Train", "Railroad");

        private void Awake()
        {
            BuildTopology();

            // First transparent queue, no depth write: decals never depth-test each other (see class doc).
            _runtimeMaterial = new Material(_material)
            {
                name = _material.name + " (runtime)",
                renderQueue = (int)RenderQueue.GeometryLast + 1,
            };
            _runtimeMaterial.SetFloat(ZWriteId, 0f);
            _runtimeMaterial.SetColor(BaseColorId, _material.GetColor(BaseColorId) * _tint);

            _meshes = new Mesh[_poolSize];
            _objects = new GameObject[_poolSize];
            _renderers = new MeshRenderer[_poolSize];
            for (int i = 0; i < _poolSize; i++)
            {
                var mesh = new Mesh { name = "BloodDecal" };
                mesh.MarkDynamic();
                mesh.SetVertices(_positions);
                mesh.SetNormals(_normals);
                mesh.SetUVs(0, _uvs);
                mesh.SetTriangles(_triangles, 0);
                _meshes[i] = mesh;
                CreateSlotObject(i);
            }
            BuildWorldSplatter();

            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);
        }

        private void OnDestroy()
        {
            // Same guard as WorldMarkDirector: the locator is already torn down when exiting play mode.
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);

            if (_runtimeMaterial != null)
                Destroy(_runtimeMaterial);
            if (_meshes == null)
                return;
            for (int i = 0; i < _poolSize; i++)
            {
                // Decals parented elsewhere won't die with us and would be left as empty objects.
                if (_objects[i] != null)
                    Destroy(_objects[i]);
                Destroy(_meshes[i]);
            }
        }


        /// <summary>
        /// Blood at a raycast hit, riding the hit collider. Stale physics poses (Update raycast on a moving train) are handled.
        /// Returns false if the surface is too small for the decal.
        /// </summary>
        public bool Spawn(in RaycastHit hit) => hit.collider != null && Spawn(hit.point, hit.normal, hit.collider);

        /// <summary>
        /// Blood on <paramref name="surface"/>, wrapping its shape and riding its transform.
        /// </summary>
        public bool Spawn(Vector3 point, Vector3 normal, Collider surface)
        {
            if (surface == null)
                return Spawn(point, normal, (Transform)null);

            float size = RandomSize();
            for (int attempt = 0; attempt <= _shrinkAttempts; attempt++, size *= _shrinkFactor)
            {
                LayOut(point, normal, size, surface);
                if (_onSurface[Corner0] && _onSurface[Corner1] && _onSurface[Corner2] && _onSurface[Corner3])
                {
                    Commit(surface.transform, StaleToCurrent(surface));
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Flat blood without surface checks, for when there is no collider (animation point, navmesh).
        /// Null <paramref name="parent"/> means static in the world.
        /// </summary>
        public bool Spawn(Vector3 point, Vector3 normal, Transform parent)
        {
            LayOut(point, normal, RandomSize(), null);
            Commit(parent, Matrix4x4.identity);
            return true;
        }

        /// <summary>
        /// Wound spray: <paramref name="count"/> rays in a cone around <paramref name="direction"/>; each hit within
        /// <paramref name="maxDistance"/> m gets a decal. Rays starting inside the victim's collider ignore it,
        /// so origin can be inside the body. Returns the number of decals placed.
        /// </summary>
        public int SpawnSpray(Vector3 origin, Vector3 direction, int count = 3, float coneAngle = 30f,
                              float maxDistance = 2.5f)
        {
            Vector3 axis = direction.normalized;
            BuildBasis(axis, out Vector3 side, out Vector3 up);
            float spread = Mathf.Tan(Mathf.Clamp(coneAngle, 0f, 85f) * Mathf.Deg2Rad);
            // Origin is in the current pose but train colliders lag a physics step; sprays are rare,
            // so syncing is cheaper than correcting each ray (StaleToCurrent becomes identity).
            Physics.SyncTransforms();

            int spawned = 0;
            for (int i = 0; i < count; i++)
            {
                Vector2 disc = Random.insideUnitCircle * spread;
                Vector3 ray = (axis + side * disc.x + up * disc.y).normalized;
                if (Physics.Raycast(origin, ray, out RaycastHit hit, maxDistance, _sprayMask,
                                    QueryTriggerInteraction.Ignore) && Spawn(hit))
                    spawned++;
            }
            return spawned;
        }

        /// <summary>
        /// Pools around a wounded body, each in a random direction, raycast down from <paramref name="bodyCenter"/> height.
        /// Bodies and lying items are skipped so the pool goes under them. On the train it rides the car floor.
        /// Returns the number of pools placed.
        /// </summary>
        public int SpawnPoolsAround(Vector3 bodyCenter) => SpawnPoolsAround(bodyCenter, _poolCount, _poolRadius);

        /// <summary>Same with explicit pool count and spread, for small things like a dropped piece of meat.</summary>
        public int SpawnPoolsAround(Vector3 bodyCenter, Vector2Int poolCount, Vector2 poolRadius) =>
            SpawnPoolsAround(bodyCenter, poolCount, poolRadius, 1f);

        /// <summary>
        /// Same with pools <paramref name="sizeScale"/> times larger (butchered carcass).
        /// Decals that don't fit still shrink as usual (_shrinkAttempts).
        /// </summary>
        public int SpawnPoolsAround(Vector3 bodyCenter, Vector2Int poolCount, Vector2 poolRadius, float sizeScale)
        {
            _sizeScale = Mathf.Max(0.1f, sizeScale);
            EmitSplatter(bodyCenter, _sizeScale);
            try { return SpawnPoolsAroundScaled(bodyCenter, poolCount, poolRadius); }
            finally { _sizeScale = 1f; }
        }

        private int SpawnPoolsAroundScaled(Vector3 bodyCenter, Vector2Int poolCount, Vector2 poolRadius)
        {
            // Same reasoning as SpawnSpray: body in current pose, train colliders a step behind.
            Physics.SyncTransforms();

            int count = Random.Range(poolCount.x, poolCount.y + 1);
            float startAngle = Random.value * 360f;
            int spawned = 0;
            for (int i = 0; i < count; i++)
            for (int attempt = 0; attempt < _poolAttempts; attempt++)
            {
                // Directions spread around a circle with jitter so pools don't merge; retries move closer to the body.
                float angle = startAngle + i * (360f / count) + Random.Range(-25f, 25f);
                float distance = (i == 0 ? Random.Range(0f, poolRadius.x) : Random.Range(poolRadius.x, poolRadius.y))
                                 / (1 + attempt);
                Vector3 heading = Quaternion.Euler(0f, angle, 0f) * Vector3.forward;
                // A wall closer than the pool gets a splash; the pool is still tried since blood runs down the wall.
                if (attempt == 0 && TryFindWall(bodyCenter, heading, distance + _wallReach, out RaycastHit wall))
                    Spawn(wall);
                Vector3 origin = bodyCenter + heading * distance;
                if (!TryFindFloor(origin, out RaycastHit floor) || !Spawn(floor)) continue;
                spawned++;
                break;
            }
            return spawned;
        }

        /// <summary>
        /// Stain on the surface something bloody struck (wall, ceiling, steep slope). Floors are skipped: pools cover
        /// them. <paramref name="outward"/> points out of the surface toward the striking body; the hit is re-found by
        /// a short ray so the decal rides the struck collider. Returns true if a stain was placed.
        /// </summary>
        public bool SpawnOnImpact(Vector3 point, Vector3 outward)
        {
            Vector3 n = outward.sqrMagnitude > 1e-6f ? outward.normalized : Vector3.up;
            Physics.SyncTransforms(); // as in SpawnSpray: train colliders lag a physics step
            if (!TryNearestHit(point + n * ImpactProbe, -n, ImpactProbe * 2f, out RaycastHit hit)) return false;
            if (hit.normal.y >= _poolMinNormalUp) return false;
            _sizeScale = _impactSizeScale;
            try { return Spawn(hit); }
            finally { _sizeScale = 1f; }
        }

        private const float ImpactProbe = 0.2f;

        private bool TryFindWall(Vector3 origin, Vector3 heading, float reach, out RaycastHit wall)
        {
            // Tilt down: splashes arc, so the stain lands below wound height.
            Vector3 ray = Quaternion.AngleAxis(Random.Range(0f, _wallTiltDown), Vector3.Cross(Vector3.up, heading))
                          * heading;
            return TryNearestHit(origin, ray, reach, out wall) && Mathf.Abs(wall.normal.y) < _poolMinNormalUp;
        }

        private bool TryFindFloor(Vector3 origin, out RaycastHit floor) =>
            TryNearestHit(origin, Vector3.down, _poolRayLength, out floor) && floor.normal.y >= _poolMinNormalUp;

        /// <summary>
        /// Pools around <paramref name="worldCenter"/> after <paramref name="delay"/> s, no droplets (the caller's own
        /// particles fly first). <paramref name="space"/> (null = world) carries the center during the delay, so on the
        /// moving train the pool still lands under the spot. Dropped if <see cref="Clear"/> runs or space dies meanwhile.
        /// </summary>
        public void SpawnPoolsDelayed(Transform space, Vector3 worldCenter, Vector2Int poolCount, Vector2 poolRadius,
                                      float delay, float sizeScale = 1f)
        {
            Vector3 local = space != null ? space.InverseTransformPoint(worldCenter) : worldCenter;
            SpawnPoolsDelayedAsync(space, space != null, local, poolCount, poolRadius, delay, sizeScale, _clearGeneration)
                .Forget();
        }

        private int _clearGeneration;

        private async UniTaskVoid SpawnPoolsDelayedAsync(Transform space, bool hasSpace, Vector3 localCenter,
            Vector2Int poolCount, Vector2 poolRadius, float delay, float sizeScale, int generation)
        {
            if (delay > 0f &&
                await UniTask.Delay(System.TimeSpan.FromSeconds(delay), cancellationToken: destroyCancellationToken)
                             .SuppressCancellationThrow())
                return;
            if (generation != _clearGeneration || (hasSpace && space == null)) return;

            Vector3 center = hasSpace ? space.TransformPoint(localCenter) : localCenter;
            _sizeScale = Mathf.Max(0.1f, sizeScale);
            try { SpawnPoolsAroundScaled(center, poolCount, poolRadius); }
            catch (System.Exception e) { Debug.LogException(new System.Exception($"[{nameof(BloodDecals)}] Delayed pool at {center} failed.", e), this); }
            finally { _sizeScale = 1f; }
        }

        // Nearest hit, excluding players, held items and knife targets (bodies): pools go under them.
        private bool TryNearestHit(Vector3 origin, Vector3 direction, float length, out RaycastHit nearestHit)
        {
            int hits = Physics.RaycastNonAlloc(origin, direction, _poolHits, length, _sprayMask,
                                               QueryTriggerInteraction.Ignore);
            nearestHit = default;
            float nearest = float.MaxValue;
            for (int i = 0; i < hits; i++)
            {
                RaycastHit hit = _poolHits[i];
                if (hit.distance >= nearest) continue;
                if (PlayerComponentsContainer.Of(hit.collider) != null) continue;
                if (hit.collider.GetComponentInParent<HeldItemBase>() != null) continue;
                if (hit.collider.GetComponentInParent<IKnifeTarget>() != null) continue; // creatures, corpses
                nearest = hit.distance;
                nearestHit = hit;
            }
            return nearest < float.MaxValue;
        }

        [AutoStaticsCleanup]
        private static bool _warnedMissing;

        /// <summary>
        /// All machines: pools around a body. Without a pool in the scene, warns once per session
        /// (the Game.unity object was once lost on a scene resave and silence made it hard to diagnose).
        /// </summary>
        public static void TrySpawnPoolsAround(Vector3 bodyCenter) => TrySpawn(b => b.SpawnPoolsAround(bodyCenter));

        /// <summary>All machines: <paramref name="poolCount"/> pools within <paramref name="poolRadius"/> m (dropped meat, etc.).</summary>
        public static void TrySpawnPoolsAround(Vector3 center, Vector2Int poolCount, Vector2 poolRadius) =>
            TrySpawn(b => b.SpawnPoolsAround(center, poolCount, poolRadius));

        /// <summary>All machines: same with pools <paramref name="sizeScale"/> times larger (butchering).</summary>
        public static void TrySpawnPoolsAround(Vector3 center, Vector2Int poolCount, Vector2 poolRadius, float sizeScale) =>
            TrySpawn(b => b.SpawnPoolsAround(center, poolCount, poolRadius, sizeScale));

        /// <summary>All machines: delayed pools without droplets, see <see cref="SpawnPoolsDelayed"/>.</summary>
        public static void TrySpawnPoolsDelayed(Transform space, Vector3 worldCenter, Vector2Int poolCount,
                                                Vector2 poolRadius, float delay, float sizeScale = 1f) =>
            TrySpawn(b => b.SpawnPoolsDelayed(space, worldCenter, poolCount, poolRadius, delay, sizeScale));

        /// <summary>All machines: stain on a struck wall/ceiling, see <see cref="SpawnOnImpact"/>.</summary>
        public static void TrySpawnOnImpact(Vector3 point, Vector3 outward) =>
            TrySpawn(b => b.SpawnOnImpact(point, outward));

        /// <summary>All machines: droplets only, no pools (e.g. blood spat from the firebox).</summary>
        public static void TryEmitSplatter(Vector3 at, float amount = 1f, float speedScale = 1f, float lifetimeScale = 1f,
            float sizeScale = 1f) =>
            TrySpawn(b => b.EmitSplatter(at, amount, speedScale, lifetimeScale, sizeScale));

        private static void TrySpawn(System.Action<BloodDecals> spawn)
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out BloodDecals blood))
            {
                spawn(blood);
                return;
            }
            if (_warnedMissing) return;
            _warnedMissing = true;
            Debug.LogWarning($"[{nameof(BloodDecals)}] 🩸 No BloodDecals in the scene — blood is off. " +
                             "Add it to Game.unity (AgentScripts/SetupBloodDecals.cs).");
        }

        /// <summary>Removes all blood (route restart, etc.).</summary>
        public void Clear()
        {
            for (int i = 0; i < _poolSize; i++)
            {
                if (_objects[i] == null)
                    continue;
                _objects[i].SetActive(false);
                _objects[i].transform.SetParent(transform, false);
            }
            _next = 0;
            _sortingOrder = FirstSortingOrder;
            _clearGeneration++; // drop pending delayed pools
        }


        // Size multiplier for the duration of one SpawnPoolsAround (large butchering blood).
        private float _sizeScale = 1f;

        private float RandomSize() => Random.Range(_sizeRange.x, _sizeRange.y) * _sizeScale;

        /// <summary>
        /// Lays out the grid in world space: random spin around the normal, vertices projected onto
        /// <paramref name="surface"/> if any, and a random atlas cell in UVs.
        /// </summary>
        private void LayOut(Vector3 point, Vector3 normal, float size, Collider surface)
        {
            Vector3 n = normal.normalized;
            BuildBasis(n, out Vector3 t, out Vector3 b);
            float angle = Random.value * (2f * Mathf.PI);
            float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            Vector3 tangent = t * cos + b * sin;
            // With BuildTopology indices this yields clockwise winding (front face) seen from the normal side.
            Vector3 bitangent = Vector3.Cross(n, tangent);

            // Probe above/below the plane: on curves a corner deviates by h^2/2R (2 cm for 0.5 m on R = 1.5 m).
            // Kept short so the ray doesn't jump past an edge onto the next step.
            float probe = Mathf.Clamp(size * 0.25f, 0.03f, 0.15f);
            float step = size / (_grid - 1);
            float half = size * 0.5f;

            for (int y = 0; y < _grid; y++)
            for (int x = 0; x < _grid; x++)
            {
                int v = y * _grid + x;
                Vector3 onPlane = point + tangent * (x * step - half) + bitangent * (y * step - half);
                if (surface != null &&
                    surface.Raycast(new Ray(onPlane + n * probe, -n), out RaycastHit hit, probe * 2f) &&
                    Vector3.Dot(hit.normal, n) > 0.5f)
                {
                    _worldPositions[v] = hit.point + hit.normal * _surfaceOffset;
                    _worldNormals[v] = hit.normal;
                    _onSurface[v] = true;
                }
                else
                {
                    _worldPositions[v] = onPlane + n * _surfaceOffset;
                    _worldNormals[v] = n;
                    _onSurface[v] = surface == null;
                }
            }

            int cells = Mathf.Min(_atlasCellCount, _atlasColumns * _atlasRows);
            int vendorFrom = Mathf.Clamp(_vendorCellsFrom, 0, cells);
            int cell = vendorFrom > 0 && vendorFrom < cells
                ? Random.value < _vendorChance ? Random.Range(vendorFrom, cells) : Random.Range(0, vendorFrom)
                : Random.Range(0, cells);
            float cellW = 1f / _atlasColumns, cellH = 1f / _atlasRows;
            float u0 = cell % _atlasColumns * cellW, v0 = cell / _atlasColumns * cellH;
            // No half-texel inset needed: each atlas cell has a 1 px transparent border.
            for (int y = 0; y < _grid; y++)
            for (int x = 0; x < _grid; x++)
                _uvs[y * _grid + x] = new Vector2(u0 + cellW * x / (_grid - 1), v0 + cellH * y / (_grid - 1));
        }

        /// <summary>
        /// Converts the laid-out grid to parent-local space, writes it into the oldest slot's mesh,
        /// and parents the slot with an identity transform. staleToCurrent maps physics-pose points to the transform pose.
        /// </summary>
        private void Commit(Transform parent, Matrix4x4 staleToCurrent)
        {
            if (parent == null)
                parent = transform;

            int slot = _next;
            _next = (_next + 1) % _poolSize;
            if (_objects[slot] == null)
                CreateSlotObject(slot);

            Matrix4x4 toWorld = parent.localToWorldMatrix;
            Matrix4x4 toLocal = parent.worldToLocalMatrix * staleToCurrent;
            // Normals use the transpose so the shader's inverse-transpose restores them under non-uniform scale.
            Matrix4x4 normalToLocal = toWorld.transpose * staleToCurrent;
            for (int v = 0; v < _positions.Length; v++)
            {
                _positions[v] = toLocal.MultiplyPoint3x4(_worldPositions[v]);
                _normals[v] = normalToLocal.MultiplyVector(_worldNormals[v]).normalized;
            }

            Mesh mesh = _meshes[slot];
            mesh.SetVertices(_positions);
            mesh.SetNormals(_normals);
            mesh.SetUVs(0, _uvs);
            // Under a mirrored parent Unity flips culling; our vertices are already correct, so flip winding back.
            mesh.SetTriangles(toWorld.determinant < 0f ? _trianglesMirrored : _triangles, 0, false);
            mesh.RecalculateBounds();

            GameObject go = _objects[slot];
            Transform tr = go.transform;
            tr.SetParent(parent, false);
            tr.localPosition = Vector3.zero;
            tr.localRotation = Quaternion.identity;
            tr.localScale = Vector3.one;
            // Match the surface layer and rendering layers (held-item camera, light layers).
            go.layer = parent.gameObject.layer;
            _renderers[slot].renderingLayerMask = parent.TryGetComponent(out Renderer surfaceRenderer)
                ? surfaceRenderer.renderingLayerMask
                : _defaultRenderingLayers;
            if (_sortingOrder > LastSortingOrder)
                RenumberSortingOrders();
            _renderers[slot].sortingOrder = _sortingOrder++;
            go.SetActive(true);
        }

        // Ring order from _next is oldest-first, so renumbering keeps who covers whom.
        private void RenumberSortingOrders()
        {
            for (int k = 0; k < _poolSize; k++)
            {
                MeshRenderer slotRenderer = _renderers[(_next + k) % _poolSize];
                if (slotRenderer != null)
                    slotRenderer.sortingOrder = FirstSortingOrder + k;
            }
            _sortingOrder = FirstSortingOrder + _poolSize;
        }

        [NoAutoStaticsCleanup] private static readonly int ZWriteId = Shader.PropertyToID("_ZWrite");
        [NoAutoStaticsCleanup] private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");


        private void BuildTopology()
        {
            _grid = _subdivisions + 1;
            int vertexCount = _grid * _grid;
            _worldPositions = new Vector3[vertexCount];
            _worldNormals = new Vector3[vertexCount];
            _onSurface = new bool[vertexCount];
            _positions = new Vector3[vertexCount];
            _normals = new Vector3[vertexCount];
            _uvs = new Vector2[vertexCount];

            int quads = _subdivisions * _subdivisions;
            _triangles = new int[quads * 6];
            _trianglesMirrored = new int[quads * 6];
            int i = 0;
            for (int y = 0; y < _subdivisions; y++)
            for (int x = 0; x < _subdivisions; x++, i += 6)
            {
                int v00 = y * _grid + x, v10 = v00 + 1, v01 = v00 + _grid, v11 = v01 + 1;
                _triangles[i] = v00; _triangles[i + 1] = v10; _triangles[i + 2] = v11;
                _triangles[i + 3] = v00; _triangles[i + 4] = v11; _triangles[i + 5] = v01;
                _trianglesMirrored[i] = v00; _trianglesMirrored[i + 1] = v11; _trianglesMirrored[i + 2] = v10;
                _trianglesMirrored[i + 3] = v00; _trianglesMirrored[i + 4] = v01; _trianglesMirrored[i + 5] = v11;
            }
        }

        /// <summary>
        /// Droplets: square particles fanning out from the wound under gravity, dying on contact. Outside uses a world-space
        /// system; inside the train boarding zone a local-space system parented to the train. Train colliders lag the
        /// visuals (see StaleToCurrent), so the train system collides with a floor plane parented to the train instead.
        /// </summary>
        public void EmitSplatter(Vector3 at, float amount = 1f, float speedScale = 1f, float lifetimeScale = 1f,
            float sizeScale = 1f)
        {
            if (_splatterMaterial == null) return;
            ParticleSystem system = _worldSplatter;
            Transform space = null;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) &&
                registry.TryGetFirst(out TrainAuthority train) && train.IsInsideAnyBoardingZone(at))
            {
                space = train.transform;
                if (_trainSplatter == null || _trainSplatter.transform.parent != space)
                    BuildTrainSplatter(space);
                system = _trainSplatter;
                Physics.SyncTransforms(); // raycast the car floor in its current pose, as in SpawnSpray
                // Floor under the wound; if none, a plane 1 m below and droplets just expire.
                Vector3 floor = TryFindFloor(at, out RaycastHit hit) ? hit.point : at + Vector3.down;
                _trainSplatterFloor.SetPositionAndRotation(floor, space.rotation);
            }
            if (system == null) return;

            int count = Mathf.RoundToInt(Random.Range(_splatterCount.x, _splatterCount.y + 1) * amount);
            var p = new ParticleSystem.EmitParams();
            for (int i = 0; i < count; i++)
            {
                // Bias up and sideways so droplets fountain out.
                Vector3 dir = Random.onUnitSphere;
                dir.y = Mathf.Abs(dir.y) * 0.8f + 0.2f;
                Vector3 position = at + Random.insideUnitSphere * 0.05f;
                Vector3 velocity = dir.normalized * Random.Range(_splatterSpeed.x, _splatterSpeed.y) * speedScale;
                // Local simulation: EmitParams are in system space (train scale is 1).
                p.position = space != null ? space.InverseTransformPoint(position) : position;
                p.velocity = space != null ? space.InverseTransformDirection(velocity) : velocity;
                p.startSize = Random.Range(_splatterSize.x, _splatterSize.y) * sizeScale;
                p.startLifetime = Random.Range(_splatterLifetime.x, _splatterLifetime.y) * lifetimeScale;
                p.startColor = Color.Lerp(DropletColorA, DropletColorB, Random.value);
                system.Emit(p, 1);
            }
        }

        private void BuildWorldSplatter()
        {
            if (_splatterMaterial == null) return;
            _worldSplatter = CreateSplatterSystem(transform, ParticleSystemSimulationSpace.World);
            // Droplets die on contact; pools already place decals, no bounces needed.
            var collision = _worldSplatter.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision3D;
            collision.quality = ParticleSystemCollisionQuality.Medium;
            collision.collidesWith = _sprayMask;
            collision.lifetimeLoss = 1f;
            collision.bounce = 0f;
        }

        // Created lazily on first blood in the train; rebuilt if the train was recreated (restart).
        private void BuildTrainSplatter(Transform train)
        {
            if (_trainSplatter != null) Destroy(_trainSplatter.gameObject);
            _trainSplatter = CreateSplatterSystem(train, ParticleSystemSimulationSpace.Local);
            _trainSplatterFloor = new GameObject("BloodSplatterFloor").transform;
            _trainSplatterFloor.SetParent(_trainSplatter.transform, false);

            var collision = _trainSplatter.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.Planes;
            collision.SetPlane(0, _trainSplatterFloor);
            collision.lifetimeLoss = 1f;
            collision.bounce = 0f;
        }

        private ParticleSystem CreateSplatterSystem(Transform parent, ParticleSystemSimulationSpace space)
        {
            var go = new GameObject("BloodSplatter");
            go.transform.SetParent(parent, false);
            var system = go.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = system.main;
            main.playOnAwake = false;
            main.loop = true; // no emission; plays forever so Emit is always simulated
            main.simulationSpace = space;
            main.gravityModifier = 1.5f;
            main.maxParticles = 1024;

            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = false;

            var psRenderer = go.GetComponent<ParticleSystemRenderer>();
            psRenderer.sharedMaterial = _splatterMaterial;
            psRenderer.renderMode = ParticleSystemRenderMode.Billboard;
            psRenderer.shadowCastingMode = ShadowCastingMode.Off;
            psRenderer.receiveShadows = false;
            system.Play();
            return system;
        }

        private void CreateSlotObject(int slot)
        {
            var go = new GameObject("BloodDecal");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _meshes[slot];

            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = _runtimeMaterial;
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = true;
            _defaultRenderingLayers = meshRenderer.renderingLayerMask;

            _objects[slot] = go;
            _renderers[slot] = meshRenderer;
        }

        /// <summary>
        /// Matrix from the collider pose PhysX sees (rb.position/rotation) to its current transform pose.
        /// Identity after Physics.SyncTransforms or a physics step. Doesn't cover colliders moving without
        /// or relative to a Rigidbody (sub-frame, millimeters).
        /// </summary>
        private static Matrix4x4 StaleToCurrent(Collider surface)
        {
            Rigidbody body = surface.attachedRigidbody;
            if (body == null)
                return Matrix4x4.identity;
            Transform bodyTransform = body.transform;
            return Matrix4x4.TRS(bodyTransform.position, bodyTransform.rotation, Vector3.one) *
                   Matrix4x4.TRS(body.position, body.rotation, Vector3.one).inverse;
        }

        private static void BuildBasis(Vector3 n, out Vector3 t, out Vector3 b)
        {
            Vector3 reference = Mathf.Abs(n.y) < 0.99f ? Vector3.up : Vector3.forward;
            t = Vector3.Cross(reference, n).normalized;
            b = Vector3.Cross(n, t);
        }

#if UNITY_EDITOR
        [ContextMenu("Test: spray from Main Camera")]
        private void TestSprayFromCamera()
        {
            Camera cam = Camera.main;
            if (cam != null && Application.isPlaying)
                Debug.Log($"[BloodDecals] spray: {SpawnSpray(cam.transform.position, cam.transform.forward, 5, 15f, 20f)} decal(s).");
        }
#endif
    }
}
