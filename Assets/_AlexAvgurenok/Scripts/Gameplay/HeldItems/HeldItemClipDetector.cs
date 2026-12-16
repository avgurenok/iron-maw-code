using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Switches the item's layer between the regular opaque pass and the overlay layer drawn by
    /// HeldItemOverlayRendererFeature (same mesh, no duplication). Clipping is detected from the item's
    /// own volume (colliders or renderer bounds) and works while colliders are disabled.
    /// </summary>
    [DisallowMultipleComponent]
    public partial class HeldItemClipDetector : MonoBehaviour
    {
        /// <summary>Cached item OBB in the local space of a specific Transform.</summary>
        private struct Probe
        {
            public Transform Space;
            public Vector3 LocalCenter;
            public Vector3 LocalExtents;
        }

        [Header("References")]
        [SerializeField] private Transform _cameraTransform;

        [Tooltip("Item renderers. The same set is drawn either by the regular pass or by " +
                 "HeldItemOverlayRendererFeature (while clipping); only the layer changes.")]
        [SerializeField, FormerlySerializedAs("_normalRenderers"), RequiredValue]
        private Renderer[] _renderers;

        [Header("Volume check (main)")]
        [Tooltip("Item colliders. Their shape is cached on start, so the check works " +
                 "while colliders are disabled (equipped item) and for triggers.")]
        [SerializeField] private Collider[] _checkColliders;

        [Tooltip("If no colliders are set, build the check volume from the local bounds of the renderers.")]
        [SerializeField] private bool _fallbackToRendererBounds = true;

        [Tooltip("Padding in meters around the item volume. Main knob: the larger it is, the earlier the item " +
                 "switches to overlay rendering, BEFORE visibly entering a wall. 0.05-0.12 is the working range.")]
        [SerializeField] private float _clipPadding = 0.07f;

        [Tooltip("Minimum half-extent of the check volume. Helps flat items (sheet, knife) " +
                 "with one near-zero axis.")]
        [SerializeField] private float _minProbeExtent = 0.02f;

        [Header("Check points (raycast, optional)")]
        [Tooltip("Extra points for camera→point rays. Empty uses the item itself.")]
        [SerializeField] private Transform[] _checkPoints;

        [Tooltip("Sphere radius around each check point. 0 = camera ray only.")]
        [SerializeField] private float _pointOverlapRadius = 0f;

        [Header("Filtering")]
        [SerializeField] private LayerMask _obstacleMask = ~0;

        [Tooltip("How much closer to the camera a ray hit must be to count as clipping (m).")]
        [SerializeField] private float _hitTolerance = 0.03f;

        [Tooltip("Overlap query buffer size. Player and item colliders are filtered out manually.")]
        [SerializeField] private int _maxOverlapHits = 12;

        [Header("Hysteresis")]
        [Tooltip("Consecutive 'in wall' checks required to switch to overlay rendering.")]
        [SerializeField] private int _framesToEnterClip = 1;
        [Tooltip("Consecutive 'free' checks required to return to regular rendering.")]
        [SerializeField] private int _framesToExitClip = 6;

        [Header("Performance")]
        [Tooltip("Check every N frames. 1 = every frame.")]
        [SerializeField] private int _checkEveryNFrames = 1;

        /// <summary>Number of items in the whole game currently clipping into geometry.
        /// HeldItemOverlayRendererFeature skips both its passes while this is 0 (almost every frame).</summary>
        [AutoStaticsCleanup]
        public static int ActiveOverlayCount { get; private set; }

        private bool _isClipping;
        public bool IsClipping
        {
            get => _isClipping;
            private set
            {
                if (_isClipping == value) return;
                _isClipping = value;
                ActiveOverlayCount += value ? 1 : -1;
            }
        }

        /// <summary>
        /// True while the item is in the local player's hand/pocket (enabled by HeldItemLayerAssigner).
        /// In every other state the component is disabled, so LateUpdate costs nothing.
        /// </summary>
        public bool IsActive => enabled;

        private int _normalLayer = -1;
        private int _overlayLayer = -1;

        private Probe[] _probes = Array.Empty<Probe>();
        private Collider[] _overlapBuffer = Array.Empty<Collider>();
        private Transform _ownerRoot;

        private int _clipStreak;
        private int _freeStreak;
        private int _frameCounter;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _sub;

        /// <summary>Sets the layer pair to switch between. Call before SetActive(true).</summary>
        public void Configure(int normalLayer, int overlayLayer)
        {
            _normalLayer = normalLayer;
            _overlayLayer = overlayLayer;
        }

        /// <summary>
        /// true: item is in hand/pocket and detection runs. false: item is in the world; hysteresis resets
        /// and renderer layers are left to HeldItemLayerAssigner.Unassign().
        /// </summary>
        public void SetActive(bool active)
        {
            enabled = active;
            _clipStreak = 0;
            _freeStreak = 0;
            _frameCounter = 0;

            if (active)
            {
                RebuildProbes();
                ApplyState(clipping: false, force: true);
                return;
            }

            IsClipping = false;
        }

        private void Subscribe(PlayerCameraController controller)
        {
            _cameraTransform = controller.Camera.transform;
            _ownerRoot = controller.transform.root;
        }

        private void Unsubscribe(PlayerCameraController controller)
        {
            _cameraTransform = null;
            _ownerRoot = null;
        }

        private void Awake()
        {
            if (_checkPoints == null || _checkPoints.Length == 0)
                _checkPoints = new[] { transform };

            _overlapBuffer = new Collider[Mathf.Max(1, _maxOverlapHits)];
            RebuildProbes();

            _sub = _runtimeRegistry.Value.Subscribe<PlayerCameraController>(Subscribe, Unsubscribe);

            enabled = false; // nobody holds the item until the first HeldItemLayerAssigner.Assign
        }

        private void OnDestroy()
        {
            IsClipping = false; // otherwise ActiveOverlayCount leaks if destroyed while clipping
            _sub?.Dispose();
            _sub = null;
        }

        // LateUpdate: camera and animation move the item, so read the pose after them.
        private void LateUpdate()
        {
            if (_cameraTransform == null) return;

            _frameCounter++;
            if (_frameCounter % Mathf.Max(1, _checkEveryNFrames) != 0) return;

            UpdateHysteresis(CheckClipping());
        }

        /// <summary>Rebuilds the OBB cache. Call after swapping colliders/meshes at runtime.</summary>
        public void RebuildProbes()
        {
            var probes = new List<Probe>(4);

            if (_checkColliders != null)
                foreach (Collider col in _checkColliders)
                    TryAddColliderProbe(col, probes);

            if (probes.Count == 0 && _fallbackToRendererBounds && _renderers != null)
            {
                foreach (Renderer renderer in _renderers)
                {
                    if (renderer == null) continue;
                    Bounds local = renderer.localBounds;
                    probes.Add(new Probe { Space = renderer.transform, LocalCenter = local.center, LocalExtents = local.extents });
                }
            }

            _probes = probes.ToArray();
        }

        private static void TryAddColliderProbe(Collider col, List<Probe> probes)
        {
            if (col == null) return;

            switch (col)
            {
                case BoxCollider box:
                    probes.Add(MakeProbe(col.transform, box.center, box.size * 0.5f));
                    break;
                case SphereCollider sphere:
                    probes.Add(MakeProbe(col.transform, sphere.center, Vector3.one * sphere.radius));
                    break;
                case CapsuleCollider capsule:
                    probes.Add(MakeProbe(col.transform, capsule.center, CapsuleExtents(capsule)));
                    break;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    Bounds local = mesh.sharedMesh.bounds;
                    probes.Add(MakeProbe(col.transform, local.center, local.extents));
                    break;
            }
        }

        private static Probe MakeProbe(Transform space, Vector3 center, Vector3 extents)
            => new() { Space = space, LocalCenter = center, LocalExtents = extents };

        private static Vector3 CapsuleExtents(CapsuleCollider capsule)
        {
            float half = Mathf.Max(capsule.height * 0.5f, capsule.radius);
            Vector3 extents = Vector3.one * capsule.radius;
            extents[Mathf.Clamp(capsule.direction, 0, 2)] = half;
            return extents;
        }

        private bool CheckClipping() => CheckClippingByVolumes() || CheckClippingByPointSpheres() || CheckClippingByRays();

        /// <summary>
        /// Main check: is there a wall where the item is. Works with disabled colliders since the shape
        /// is cached and the pose comes from the live Transform.
        /// </summary>
        private bool CheckClippingByVolumes()
        {
            for (int i = 0; i < _probes.Length; i++)
            {
                Probe probe = _probes[i];
                if (probe.Space == null) continue;

                Vector3 half = Vector3.Scale(probe.LocalExtents, AbsScale(probe.Space.lossyScale));
                half = Vector3.Max(half, Vector3.one * _minProbeExtent) + Vector3.one * Mathf.Max(0f, _clipPadding);

                Vector3 center = probe.Space.TransformPoint(probe.LocalCenter);
                int count = Physics.OverlapBoxNonAlloc(center, half, _overlapBuffer, probe.Space.rotation,
                                                       _obstacleMask, QueryTriggerInteraction.Ignore);

                if (HasForeignHit(count)) return true;
            }
            return false;
        }

        private bool CheckClippingByPointSpheres()
        {
            if (_pointOverlapRadius <= 0f || _checkPoints == null) return false;

            for (int i = 0; i < _checkPoints.Length; i++)
            {
                Transform point = _checkPoints[i];
                if (point == null) continue;

                int count = Physics.OverlapSphereNonAlloc(point.position, _pointOverlapRadius, _overlapBuffer,
                                                          _obstacleMask, QueryTriggerInteraction.Ignore);
                if (HasForeignHit(count)) return true;
            }
            return false;
        }

        private bool CheckClippingByRays()
        {
            if (_checkPoints == null) return false;

            for (int i = 0; i < _checkPoints.Length; i++)
            {
                Transform point = _checkPoints[i];
                if (point == null) continue;

                Vector3 origin = _cameraTransform.position;
                Vector3 direction = point.position - origin;
                float distance = direction.magnitude;
                if (distance <= 0.0001f) continue;

                float castDistance = distance - _hitTolerance;
                if (castDistance <= 0f) continue;

                if (Physics.Raycast(origin, direction / distance, out RaycastHit hit, castDistance,
                                    _obstacleMask, QueryTriggerInteraction.Ignore) && !IsOwnCollider(hit.collider))
                    return true;
            }
            return false;
        }

        /// <summary>Filters hits on the item itself and the owner's body, which padding would always catch.</summary>
        private bool HasForeignHit(int count)
        {
            for (int i = 0; i < count; i++)
                if (!IsOwnCollider(_overlapBuffer[i])) return true;
            return false;
        }

        private bool IsOwnCollider(Collider col)
        {
            if (col == null) return true;
            Transform t = col.transform;
            return t.IsChildOf(transform) || (_ownerRoot != null && t.IsChildOf(_ownerRoot));
        }

        private static Vector3 AbsScale(Vector3 scale)
            => new(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));

        private void UpdateHysteresis(bool clippedThisCheck)
        {
            if (clippedThisCheck)
            {
                _clipStreak++;
                _freeStreak = 0;
            }
            else
            {
                _freeStreak++;
                _clipStreak = 0;
            }

            if (!IsClipping && _clipStreak >= _framesToEnterClip)
                ApplyState(clipping: true);
            else if (IsClipping && _freeStreak >= _framesToExitClip)
                ApplyState(clipping: false);
        }

        private void ApplyState(bool clipping, bool force = false)
        {
            if (!force && IsClipping == clipping) return;

            IsClipping = clipping;

            // Configure() not called yet: keep the current layer rather than switch to an invalid one.
            if (_normalLayer < 0 || _overlayLayer < 0) return;

            SetRenderersLayer(_renderers, clipping ? _overlayLayer : _normalLayer);
        }

        private static void SetRenderersLayer(Renderer[] renderers, int layer)
        {
            if (renderers == null) return;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                    renderers[i].gameObject.layer = layer;
            }
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            if (!Application.isPlaying) RebuildProbes();

            Gizmos.color = IsClipping ? new Color(1f, 0.3f, 0.2f, 0.6f) : new Color(0.3f, 1f, 0.5f, 0.4f);
            foreach (Probe probe in _probes)
            {
                if (probe.Space == null) continue;

                Vector3 half = Vector3.Scale(probe.LocalExtents, AbsScale(probe.Space.lossyScale));
                half = Vector3.Max(half, Vector3.one * _minProbeExtent) + Vector3.one * Mathf.Max(0f, _clipPadding);

                Gizmos.matrix = Matrix4x4.TRS(probe.Space.TransformPoint(probe.LocalCenter), probe.Space.rotation, Vector3.one);
                Gizmos.DrawWireCube(Vector3.zero, half * 2f);
            }

            Gizmos.matrix = Matrix4x4.identity;
            if (_pointOverlapRadius <= 0f || _checkPoints == null) return;
            foreach (Transform point in _checkPoints)
                if (point != null) Gizmos.DrawWireSphere(point.position, _pointOverlapRadius);
        }
#endif
    }
}
