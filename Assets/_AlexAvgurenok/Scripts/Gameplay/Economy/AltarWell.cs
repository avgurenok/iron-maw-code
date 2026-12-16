using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>Forwards trigger messages from the shaft child; Unity sends them only to the collider's GameObject.</summary>
    internal sealed class AltarWellShaft : MonoBehaviour
    {
        public AltarWell Owner;
        private void OnTriggerEnter(Collider other) => Owner.OnShaftEnter(other);
        private void OnTriggerExit(Collider other) => Owner.OnShaftExit(other);
    }

    /// <summary>
    /// The receiving well of a station altar (Hall_PlatformAltar root, added by StationKitBuilder). Stations are local
    /// scenery on every machine; the networked half is AltarIntake on RunSystems/Economy.
    ///
    /// Hole: the land ground (y 0) and the lake ice (-2.5 m) cross the 240 m shaft. Physics: a trigger down the shaft
    /// makes every collider inside ignore their colliders (PlayerController's ground check honours that too).
    /// Visual: one stencil disc (GroundHoleMask shader) just above each of those surfaces, found by a probe under the
    /// mouth; ground materials skip marked pixels (PSX Lit "Ground Holes" = Cut). A disc right on top of its surface
    /// hides it from any camera above it, a falling one included; from below the surfaces are back faces.
    ///
    /// Intake: the item OWNER (the only peer simulating its Rigidbody, see FurnaceInteractable) watches its free items
    /// in the shaft. Once one sinks _depositDepth below the mouth it is reported to AltarIntake, which credits it on the
    /// server; the item keeps falling into the dark and is despawned only near the floor (DespawnY).
    /// </summary>
    [DisallowMultipleComponent]
    public class AltarWell : MonoBehaviour, IRuntimable
    {
        private const int DiscSegments = 32;
        private const int IgnoreRaycastLayer = 2;

        [Tooltip("Well socket of the module: centre of the mouth.")]
        [SerializeField, RequiredValue] private Transform _mouth;
        [Tooltip("GroundHoleMask material: writes the stencil bit the ground materials test.")]
        [SerializeField, RequiredValue] private Material _holeMaskMaterial;

        [Header("Geometry")]
        [Tooltip("Inner rim radius, m. The trigger is sized from it.")]
        [SerializeField, Min(0.5f)] private float _mouthRadius = 2.55f;
        [Tooltip("Shaft radius below the rim, m (wider than the mouth). Hole discs cover it with a margin.")]
        [SerializeField, Min(0.5f)] private float _shaftRadius = 2.8f;
        [Tooltip("Trigger top above the mouth socket, m: over the rim lip, so a throw is caught before it can touch the ground.")]
        [SerializeField, Min(0f)] private float _triggerAbove = 1.2f;
        [Tooltip("Trigger bottom below the mouth socket, m: down to the shaft floor.")]
        [SerializeField, Min(1f)] private float _shaftDepth = 240f;
        [Tooltip("Static colliders crossing the shaft this far below the mouth are holed (ground, lake ice).")]
        [SerializeField, Min(0.5f)] private float _groundProbeDepth = 6f;

        [Header("Intake")]
        [Tooltip("An item is credited once it sinks this far below the mouth, m (lit concrete ends at ~8 m).")]
        [SerializeField, Min(0.5f)] private float _depositDepth = 15f;
        [Tooltip("An item still in the shaft below the rim this long (s) after entering is deposited where it is, so nothing stays wedged.")]
        [SerializeField, Min(1f)] private float _stuckTimeout = 4f;
        [Tooltip("A credited item leaves the world this far above the shaft floor, m (the crew cage returns players there too).")]
        [SerializeField, Min(0f)] private float _despawnAboveFloor = 20f;

        [Header("Audio")]
        // Hum and fall sounds (clip, volume, reach): AudioTuning -> Station.wellHum / wellFall.
        [Tooltip("Local player this far below the mouth inside the shaft counts as falling: the hum turns 2D around them, m.")]
        [SerializeField, Min(0f)] private float _fallStartDepth = 1.5f;
        [Tooltip("2D fall hum fade-in, s. It stops instantly on leaving the shaft (climb out, respawn).")]
        [SerializeField, Min(0f)] private float _fallFadeIn = 0.5f;

        private const float HumRangeCheckInterval = 0.5f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly RaycastHit[] _probeHits = new RaycastHit[8];
        private readonly List<Collider> _blockers = new();
        private readonly HashSet<Collider> _inside = new();
        private readonly List<Collider> _staleScratch = new();
        private readonly List<HeldItemBase> _sinking = new();
        private readonly Dictionary<HeldItemBase, float> _sinkStart = new();
        private readonly List<float> _blockerTops = new();
        private readonly List<float> _maskHeights = new();
        private readonly List<float> _heightScratch = new();
        private readonly List<GameObject> _masks = new();
        private Mesh _discMesh;
        private float _nextMaskProbe;

        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private PlayerComponentsContainer _localPlayer;
        private bool _humPlaying;
        private SFXType _humSfx, _fallSfx; // the cues that started the loops, so Stop matches Play
        private float _nextHumCheck;
        private AudioSource _fallSource;
        private float _fallStartTime;

        private const float MaskLift = 0.03f;
        private const float MaskMargin = 0.25f;
        private const float MaskProbeInterval = 1f;

        public Vector3 MouthPosition => _mouth.position;
        public float MouthRadius => _mouthRadius;

        /// <summary>World height of the shaft floor.</summary>
        public float FloorY => MouthPosition.y - _shaftDepth;

        /// <summary>World height where AltarIntake despawns a credited item.</summary>
        public float DespawnY => FloorY + _despawnAboveFloor;

        /// <summary>Is a world point inside this shaft (horizontally within the mouth + tolerance, below its top)?</summary>
        public bool ContainsColumn(Vector3 point, float tolerance)
        {
            Vector3 mouth = MouthPosition;
            Vector2 d = new(point.x - mouth.x, point.z - mouth.z);
            float r = _mouthRadius + tolerance;
            return d.sqrMagnitude <= r * r && point.y <= mouth.y + _triggerAbove + tolerance && point.y >= mouth.y - _shaftDepth - tolerance;
        }

        private void Awake()
        {
            BuildShaftTrigger();
            _discMesh = BuildDisc(_shaftRadius + MaskMargin);
        }

        private void OnEnable() => _registry.Value.Register(this);

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            RestoreAll();
            StopHum();
            StopFallHum();
            _sinking.Clear();
            _sinkStart.Clear();
        }

        private void OnDestroy()
        {
            if (_discMesh != null) Destroy(_discMesh);
        }

        internal void OnShaftEnter(Collider other)
        {
            if (other.isTrigger || other.transform.IsChildOf(transform)) return;

            RefreshBlockers();
            RefreshMasks();
            for (int i = 0; i < _blockers.Count; i++) Physics.IgnoreCollision(other, _blockers[i], true);
            _inside.Add(other);

            HeldItemBase item = other.GetComponentInParent<HeldItemBase>();
            if (item != null && !_sinking.Contains(item))
            {
                _sinking.Add(item);
                _sinkStart[item] = Time.time;
            }
        }

        private void StopSinking(int index)
        {
            _sinkStart.Remove(_sinking[index]);
            _sinking.RemoveAt(index);
        }

        internal void OnShaftExit(Collider other)
        {
            if (other == null || !_inside.Remove(other)) return;
            for (int i = 0; i < _blockers.Count; i++)
                if (_blockers[i] != null) Physics.IgnoreCollision(other, _blockers[i], false);
        }

        private void Update()
        {
            // The ground and the lake may stream in after the module: keep probing until the masks exist.
            if (_masks.Count == 0 && Time.time >= _nextMaskProbe)
            {
                _nextMaskProbe = Time.time + MaskProbeInterval;
                RefreshBlockers();
                RefreshMasks();
            }

            UpdateAudio();

            if (_sinking.Count == 0) return;

            float depositY = MouthPosition.y - _depositDepth;
            for (int i = _sinking.Count - 1; i >= 0; i--)
            {
                HeldItemBase item = _sinking[i];
                if (item == null || !item.IsSpawned || item.IsSwallowedLocally || item.IsPouchedLocally
                    || !ContainsColumn(item.transform.position, 1f))
                {
                    StopSinking(i);
                    continue;
                }

                // Ownership can still move (pickup from the rim), so non-owners keep watching.
                if (!item.IsOwner || item.IsHeld.Value) continue;

                // Wedged on the wall or asleep below the rim (physics lag): treated as sunk after a timeout.
                float y = item.transform.position.y;
                bool stuck = y < MouthPosition.y - 1f && Time.time - _sinkStart[item] > _stuckTimeout;
                if (y > depositY && !stuck) continue;

                StopSinking(i);
                Deposit(item);
            }

            PruneDestroyed();
        }

        private void UpdateAudio()
        {
            PlayerComponentsContainer player = ResolveLocalPlayer();
            bool falling = false;
            if (player != null && !player.VoidExposure.IsBodyClaimed)
            {
                Vector3 p = player.Root.position;
                falling = ContainsColumn(p, 0.5f) && p.y < MouthPosition.y - _fallStartDepth;
            }

            if (falling)
            {
                if (_fallSource == null)
                {
                    _fallSfx = AudioTuningSO.Instance.Station.wellFall.sfx;
                    _fallSource = _fallSfx == SFXType.None ? null : _audio.Value.PlaySFXLoop(_fallSfx, SFXBus.Body, MouthPosition, 0f,
                        new SFXRolloff(1f, 500f, spatialBlend: 0f));
                    _fallStartTime = Time.time;
                }
                if (_fallSource != null)
                {
                    float t = _fallFadeIn > 0f ? Mathf.Clamp01((Time.time - _fallStartTime) / _fallFadeIn) : 1f;
                    _fallSource.volume = AudioTuningSO.Instance.Station.wellFall.tune.volume * t;
                }
            }
            else StopFallHum();

            if (Time.time < _nextHumCheck) return;
            _nextHumCheck = Time.time + HumRangeCheckInterval;
            SfxCue hum = AudioTuningSO.Instance.Station.wellHum;
            if (!hum.IsSet) return;
            SFXRolloff humRolloff = hum.tune.Rolloff();
            bool near = player != null && (player.Root.position - MouthPosition).sqrMagnitude <= humRolloff.MaxDistance * humRolloff.MaxDistance * 1.44f;
            if (near && !_humPlaying)
            {
                _humSfx = hum.sfx;
                _audio.Value.PlaySFXLoop(_humSfx, MouthPosition, hum.tune.volume, humRolloff);
                _humPlaying = true;
            }
            else if (!near) StopHum();
        }

        private void StopHum()
        {
            if (!_humPlaying) return;
            _humPlaying = false;
            if (ServiceLocator.TryResolve(out IAudioWriteService audio)) audio.StopSFXLoop(_humSfx);
        }

        private void StopFallHum()
        {
            if (_fallSource == null) return;
            _fallSource = null;
            if (ServiceLocator.TryResolve(out IAudioWriteService audio)) audio.StopSFXLoop(_fallSfx, SFXBus.Body);
        }

        private PlayerComponentsContainer ResolveLocalPlayer()
        {
            if (_localPlayer != null && _localPlayer.IsSpawned) return _localPlayer;
            _localPlayer = null;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && player.IsOwner)
                    return _localPlayer = player;
            return null;
        }

        private void Deposit(HeldItemBase item)
        {
            if (!_registry.Value.TryGetFirst(out AltarIntake intake))
            {
                Debug.LogWarning($"[{nameof(AltarWell)}] {item.name} fell into the well but no AltarIntake is spawned; it stays down there.", this);
                return;
            }

            intake.Owner_ReportDeposit(item);
        }

        /// <summary>Ground and ice colliders under the mouth. Re-probed on each entry: the world streams in after the module.</summary>
        private void RefreshBlockers()
        {
            _blockers.Clear();
            _blockerTops.Clear();
            Vector3 from = MouthPosition + Vector3.up * 0.5f;
            int count = Physics.RaycastNonAlloc(from, Vector3.down, _probeHits, _groundProbeDepth + 0.5f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider col = _probeHits[i].collider;
                if (col.attachedRigidbody != null || col.transform.IsChildOf(transform) || _blockers.Contains(col)) continue;
                _blockers.Add(col);
                _blockerTops.Add(_probeHits[i].point.y);
            }
        }

        private void RestoreAll()
        {
            foreach (Collider other in _inside)
            {
                if (other == null) continue;
                for (int i = 0; i < _blockers.Count; i++)
                    if (_blockers[i] != null) Physics.IgnoreCollision(other, _blockers[i], false);
            }
            _inside.Clear();
        }

        // Despawned items never send OnTriggerExit.
        private void PruneDestroyed()
        {
            if (_inside.Count == 0) return;
            _staleScratch.Clear();
            foreach (Collider c in _inside)
                if (c == null) _staleScratch.Add(c);
            for (int i = 0; i < _staleScratch.Count; i++) _inside.Remove(_staleScratch[i]);
        }

        private void BuildShaftTrigger()
        {
            var go = new GameObject("WellShaft_Trigger") { layer = IgnoreRaycastLayer };
            go.transform.SetParent(_mouth, false);
            float height = _triggerAbove + _shaftDepth;
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.isTrigger = true;
            capsule.direction = 1;
            capsule.radius = Mathf.Max(0.1f, _mouthRadius - 0.05f);
            capsule.height = height;
            capsule.center = new Vector3(0f, _triggerAbove - height * 0.5f, 0f);
            go.AddComponent<AltarWellShaft>().Owner = this;
        }

        /// <summary>One disc just above each holed surface; rebuilt only when the set of surface heights changes.</summary>
        private void RefreshMasks()
        {
            _heightScratch.Clear();
            foreach (float top in _blockerTops)
            {
                float h = Mathf.Round(top * 100f) / 100f;
                if (!_heightScratch.Contains(h)) _heightScratch.Add(h);
            }
            _heightScratch.Sort();
            if (SameHeights(_heightScratch, _maskHeights)) return;

            foreach (GameObject mask in _masks) Destroy(mask);
            _masks.Clear();
            _maskHeights.Clear();
            _maskHeights.AddRange(_heightScratch);

            Vector3 mouth = MouthPosition;
            foreach (float h in _maskHeights)
            {
                var go = new GameObject($"WellHoleMask_{h:F2}");
                go.transform.SetParent(transform, false);
                go.transform.SetPositionAndRotation(new Vector3(mouth.x, h + MaskLift, mouth.z), Quaternion.identity);
                go.AddComponent<MeshFilter>().sharedMesh = _discMesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = _holeMaskMaterial;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
                _masks.Add(go);
            }
        }

        private static bool SameHeights(List<float> a, List<float> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!Mathf.Approximately(a[i], b[i])) return false;
            return true;
        }

        /// <summary>Upward-facing disc in the local XZ plane.</summary>
        private static Mesh BuildDisc(float radius)
        {
            var vertices = new Vector3[DiscSegments + 1];
            var triangles = new int[DiscSegments * 3];
            vertices[0] = Vector3.zero;
            for (int i = 0; i < DiscSegments; i++)
            {
                float a = i * Mathf.PI * 2f / DiscSegments;
                vertices[i + 1] = new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
                triangles[i * 3] = 0;
                triangles[i * 3 + 1] = (i + 1) % DiscSegments + 1;
                triangles[i * 3 + 2] = i + 1;
            }

            var mesh = new Mesh { name = "AltarWell_HoleDisc" };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
