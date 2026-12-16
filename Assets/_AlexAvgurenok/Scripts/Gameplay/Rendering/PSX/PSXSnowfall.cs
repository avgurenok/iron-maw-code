using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// GPU snowfall ("IRON MAW/PSX Snowfall"): one static mesh of camera-facing flakes that the shader wraps
    /// into a box around each rendering camera, so the field is world-anchored and endless with no CPU
    /// particles. Wind direction comes from PSXWeather, intensity from PSXWeather.Storm (Calm/Storm presets).
    /// Flakes inside train interiors (InteriorLightVolumes boxes) and station halls are hidden by the shader,
    /// so snow is still seen through windows and portals.
    /// Drift is integrated here rather than as velocity * time in the shader: a changing storm must not teleport flakes.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(PSXWeather))]
    public class PSXSnowfall : MonoBehaviour
    {
        [Serializable]
        public struct SnowPreset
        {
            [Tooltip("Flakes per cubic meter.")]
            public float Density;
            [Tooltip("Vertical fall speed, m/s.")]
            public float FallSpeed;
            [Tooltip("Horizontal drift along the PSXWeather wind, m/s.")]
            public float WindSpeed;
            [Tooltip("Side-to-side flutter amplitude, m.")]
            public float Flutter;
            [Tooltip("Average texture swaps per second per flake.")]
            public float FrameRate;
        }

        // Must match SNOW_MAX_SHELTERS in PSXSnowfallPass.hlsl.
        private const int MaxShelters = 4;
        private const int MaxMeshFlakes = 16000; // 4 verts each fits 16-bit indices
        // Drift wraps here so float precision holds; a wrap reshuffles the field once (minutes apart).
        private const double DriftWrap = 4096d;

        private static readonly int DriftId = Shader.PropertyToID("_SnowDrift");
        private static readonly int FieldId = Shader.PropertyToID("_SnowField");
        private static readonly int SheltersId = Shader.PropertyToID("_SnowShelters");
        private static readonly int ShelterCountId = Shader.PropertyToID("_SnowShelterCount");
        private readonly float[] _pickDist = new float[MaxShelters];
        private readonly StationSite[] _pickSite = new StationSite[MaxShelters];
        private static readonly Matrix4x4 OutsideEverything = Matrix4x4.Translate(new Vector3(2f, 2f, 2f)) * Matrix4x4.Scale(Vector3.zero);

        [SerializeField] private Material _material;

        [Header("Field")]
        [SerializeField, Range(8f, 48f), Tooltip("Edge of the snow box around the camera, m. Flakes fade out toward its edge.")]
        private float _boxSize = 24f;

        [SerializeField, Range(1000, MaxMeshFlakes), Tooltip("Hard cap on drawn flakes (mesh size).")]
        private int _maxFlakes = MaxMeshFlakes;

        [SerializeField, Range(0.01f, 0.2f), Tooltip("Flake size, m (the shader keeps far flakes at least Min Pixels wide).")]
        private float _flakeSize = 0.05f;

        [SerializeField, Range(0f, 0.9f), Tooltip("Per-flake speed spread, so the field never moves as one sheet.")]
        private float _speedVariance = 0.35f;

        [SerializeField, Range(1f, 4f), Tooltip("Wind speed follows Storm^this: flakes fly flat only in a strong storm.")]
        private float _windExponent = 2f;

        [SerializeField, Range(0f, 1f), Tooltip("Slow gusts on the horizontal wind, as a fraction of it.")]
        private float _gustiness = 0.35f;

        [Header("Calm (danger far)")]
        [SerializeField] private SnowPreset _calm = new()
        {
            Density = 0.12f, FallSpeed = 0.6f, WindSpeed = 0.08f, Flutter = 0.25f, FrameRate = 1.2f,
        };

        [Header("Storm (Void at the train)")]
        [SerializeField] private SnowPreset _storm = new()
        {
            Density = 0.9f, FallSpeed = 3f, WindSpeed = 11f, Flutter = 0.5f, FrameRate = 5f,
        };

        private PSXWeather _weather;
        private Mesh _mesh;
        private MaterialPropertyBlock _props;
        private readonly Matrix4x4[] _shelters = new Matrix4x4[MaxShelters];

        private double _driftX, _driftY, _driftZ, _animClock;
        private double _lastClock = -1d;
        private int _drawnFlakes = -1;

        private void OnEnable()
        {
            _weather = GetComponent<PSXWeather>();
            _props ??= new MaterialPropertyBlock();
            BuildMesh();
            RenderPipelineManager.beginContextRendering += OnBeginContext;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= OnBeginContext;
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            if (_mesh != null)
            {
                if (Application.isPlaying) Destroy(_mesh);
                else DestroyImmediate(_mesh);
            }
            _mesh = null;
            _drawnFlakes = -1;
            _lastClock = -1d;
        }

        private void OnValidate() => _drawnFlakes = -1;

        private void BuildMesh()
        {
            if (_mesh != null) return;

            var random = new System.Random(20261101);
            var positions = new List<Vector3>(MaxMeshFlakes * 4);
            var corners = new List<Vector4>(MaxMeshFlakes * 4);
            var extras = new List<Vector2>(MaxMeshFlakes * 4);
            var indices = new ushort[MaxMeshFlakes * 6];

            for (int i = 0; i < MaxMeshFlakes; i++)
            {
                // All four corners carry the same seed: the shader builds the quad around it.
                var seed = new Vector3((float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble());
                float speed = (float)random.NextDouble(), frame = (float)random.NextDouble();
                var extra = new Vector2((float)random.NextDouble(), random.NextDouble() < 0.5 ? 0f : 1f);
                for (int c = 0; c < 4; c++)
                {
                    positions.Add(seed);
                    corners.Add(new Vector4(c & 1, c >> 1, speed, frame));
                    extras.Add(extra);
                }

                int v = i * 4, n = i * 6;
                indices[n] = (ushort)v;
                indices[n + 1] = (ushort)(v + 2);
                indices[n + 2] = (ushort)(v + 1);
                indices[n + 3] = (ushort)(v + 1);
                indices[n + 4] = (ushort)(v + 2);
                indices[n + 5] = (ushort)(v + 3);
            }

            _mesh = new Mesh { name = "PSXSnowfall", hideFlags = HideFlags.HideAndDontSave };
            _mesh.SetVertices(positions);
            _mesh.SetUVs(0, corners);
            _mesh.SetUVs(1, extras);
            _mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt16);
            _mesh.SetIndexBufferData(indices, 0, 0, indices.Length, MeshUpdateFlags.DontValidateIndices);
            _mesh.subMeshCount = 1;
            _mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Length), MeshUpdateFlags.DontRecalculateBounds);
            // The shader moves every flake next to the camera; bounds only need to never cull.
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
        }

        // Once per frame for all cameras: advance the drift and fill the shared property block.
        private void OnBeginContext(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (_material == null || _mesh == null) return;

            double clock = Application.isPlaying ? Time.timeAsDouble : Time.realtimeSinceStartupAsDouble;
            float dt = _lastClock < 0d ? 0f : Mathf.Clamp((float)(clock - _lastClock), 0f, 0.1f);
            _lastClock = clock;

            float storm = _weather.Storm;
            SnowPreset p = Blend(storm);
            float gust = 1f + _gustiness * storm * (Mathf.PerlinNoise((float)(clock * 0.23 % 1000d), 0.37f) * 2f - 1f);
            Vector3 velocity = _weather.WindDirection * (p.WindSpeed * gust) + Vector3.down * p.FallSpeed;

            _driftX = (_driftX + velocity.x * dt) % DriftWrap;
            _driftY = (_driftY + velocity.y * dt) % DriftWrap;
            _driftZ = (_driftZ + velocity.z * dt) % DriftWrap;
            _animClock = (_animClock + p.FrameRate * dt) % DriftWrap;

            float density = p.Density * (1f + WeatherOverrides.SnowDensityBoost); // leg condition (hard frost)
            int flakes = Mathf.Min(_maxFlakes, MaxMeshFlakes, Mathf.RoundToInt(density * _boxSize * _boxSize * _boxSize));
            // Skip tiny changes: a submesh update per frame during storm transitions is wasted work.
            if (_drawnFlakes < 0 || Mathf.Abs(flakes - _drawnFlakes) >= 64 || (flakes == 0) != (_drawnFlakes == 0))
            {
                _drawnFlakes = flakes;
                _mesh.SetSubMesh(0, new SubMeshDescriptor(0, flakes * 6),
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            }

            _props.SetVector(DriftId, new Vector4((float)_driftX, (float)_driftY, (float)_driftZ, (float)_animClock));
            _props.SetVector(FieldId, new Vector4(_boxSize, _flakeSize, p.Flutter, _speedVariance));
            _props.SetFloat(ShelterCountId, CollectShelters());
            _props.SetMatrixArray(SheltersId, _shelters);
        }

        private void OnBeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (_material == null || _mesh == null || _drawnFlakes <= 0) return;
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;
            if ((camera.cullingMask & (1 << gameObject.layer)) == 0) return;

            // Queued before URP culls this camera, so it draws in this camera only.
            var rp = new RenderParams(_material)
            {
                camera = camera,
                layer = gameObject.layer,
                matProps = _props,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                lightProbeUsage = LightProbeUsage.Off,
                reflectionProbeUsage = ReflectionProbeUsage.Off,
                worldBounds = new Bounds(camera.transform.position, Vector3.one * (_boxSize * 2f)),
            };
            Graphics.RenderMesh(rp, _mesh, 0, Matrix4x4.identity);
        }

        private SnowPreset Blend(float storm)
        {
            float wind = Mathf.Pow(storm, _windExponent);
            return new SnowPreset
            {
                Density = Mathf.Lerp(_calm.Density, _storm.Density, storm),
                FallSpeed = Mathf.Lerp(_calm.FallSpeed, _storm.FallSpeed, storm),
                WindSpeed = Mathf.Lerp(_calm.WindSpeed, _storm.WindSpeed, wind),
                Flutter = Mathf.Lerp(_calm.Flutter, _storm.Flutter, storm),
                FrameRate = Mathf.Lerp(_calm.FrameRate, _storm.FrameRate, storm),
            };
        }

        // Halls of the built stations, nearest first; train interiors come from InteriorLightVolumes globals.
        // Reads the site registry directly: it must not depend on the train or StationDirector being spawned.
        private int CollectShelters()
        {
            int count = 0;
            if (Application.isPlaying)
            {
                Camera cam = Camera.main;
                Vector3 origin = cam != null ? cam.transform.position : Vector3.zero;
                IReadOnlyList<StationSite> sites = StationSite.ActiveSites;
                // Keep the nearest MaxShelters by distance to the site root (stations are hundreds of meters apart).
                for (int i = 0; i < sites.Count; i++)
                {
                    StationSite site = sites[i];
                    if (site == null || site.Plan == null) continue;
                    float d = (site.transform.position - origin).sqrMagnitude;
                    int slot;
                    if (count < MaxShelters) slot = count++;
                    else if (d < _pickDist[MaxShelters - 1]) slot = MaxShelters - 1;
                    else continue;
                    _pickDist[slot] = d;
                    _pickSite[slot] = site;
                    for (int k = slot; k > 0 && _pickDist[k] < _pickDist[k - 1]; k--)
                    {
                        (_pickDist[k], _pickDist[k - 1]) = (_pickDist[k - 1], _pickDist[k]);
                        (_pickSite[k], _pickSite[k - 1]) = (_pickSite[k - 1], _pickSite[k]);
                    }
                }
                for (int i = 0; i < count; i++) _shelters[i] = _pickSite[i].ContainsWorldToBox();
            }
            for (int i = count; i < MaxShelters; i++) _shelters[i] = OutsideEverything;
            return count;
        }
    }
}
