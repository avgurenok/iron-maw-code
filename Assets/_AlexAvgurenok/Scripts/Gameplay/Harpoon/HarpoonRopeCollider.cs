using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// EXPERIMENTAL walkable rope (HarpoonRopeSettingsSO.WalkableRope). A row of thin box "planks" laid along the rope
    /// exactly as HarpoonRope drew it, top face turned up, so what players see is what they stand on.
    ///
    /// No netcode of its own: the rope is drawn from the synced harpoon state on every machine, so every machine
    /// lays the same planks locally (zero traffic, nothing to desync but the aim smoothing of a few centimeters).
    /// Built only while the harpoon is stuck in static geometry or the train (not in flight, not on a body, not while
    /// reeling), and rebuilt only when a rope point moved in the launcher's space, so a rope riding the train costs
    /// nothing per frame. The planks live under a separate root beside the launcher (not under it), so aiming at
    /// the rope never targets the launcher and the launcher's own checks don't ignore them.
    /// </summary>
    public class HarpoonRopeCollider : MonoBehaviour
    {
        private readonly List<BoxCollider> _planks = new();
        private readonly List<Vector3> _vertices = new();
        private readonly List<Vector3> _builtLocal = new();
        private Transform _root;
        private Transform _frame;
        private int _activeCount;
        private int _layer = -1;

        private const float MinHeadSize = 0.2f;

        private BoxCollider _head;
        private Vector3 _headLocalCenter;
        private Vector3 _headLocalSize;
        private bool _headBoundsReady;
        private Vector3 _builtHeadLocal;

        public int ActivePlanks => _activeCount;

        private void OnDestroy()
        {
            if (_root != null) Destroy(_root.gameObject);
        }

        /// <param name="frame">Launcher root: rebuild detection works in its space, so riding the train is free.</param>
        /// <param name="projectile">The stuck harpoon head; gets a box of its own so players can stand on it too.</param>
        public void Sync(bool walkable, ReadOnlySpan<Vector3> rope, Transform frame, Transform projectile, HarpoonRopeSettingsSO settings)
        {
            if (!walkable || settings == null || rope.Length < 2)
            {
                Clear();
                return;
            }

            _frame = frame;
            Subsample(rope, settings);
            Vector3 headLocal = projectile != null ? frame.InverseTransformPoint(projectile.position) : Vector3.zero;
            if (!NeedsRebuild(settings.RebuildThreshold, headLocal)) return;

            EnsureRoot(settings);
            int count = _vertices.Count - 1;
            for (int i = 0; i < count; i++) Place(GetPlank(i), _vertices[i], _vertices[i + 1], settings);
            for (int i = count; i < _activeCount; i++) _planks[i].gameObject.SetActive(false);
            _activeCount = count;
            PlaceHead(projectile);

            _builtLocal.Clear();
            foreach (Vector3 v in _vertices) _builtLocal.Add(frame.InverseTransformPoint(v));
            _builtHeadLocal = headLocal;
        }

        public void Clear()
        {
            for (int i = 0; i < _activeCount; i++) _planks[i].gameObject.SetActive(false);
            _activeCount = 0;
            _builtLocal.Clear();
            if (_head != null) _head.gameObject.SetActive(false);
        }

        /// <summary>One oriented box around the harpoon mesh, so the rope does not end in a hole at the head.</summary>
        private void PlaceHead(Transform projectile)
        {
            if (projectile == null) return;
            if (!_headBoundsReady && !TryMeasureHead(projectile)) return;

            if (_head == null)
            {
                var go = new GameObject("Head") { layer = _layer };
                go.transform.SetParent(_root, false);
                _head = go.AddComponent<BoxCollider>();
            }
            if (!_head.gameObject.activeSelf) _head.gameObject.SetActive(true);

            Vector3 scale = projectile.lossyScale;
            _head.transform.SetPositionAndRotation(projectile.TransformPoint(_headLocalCenter), projectile.rotation);
            _head.size = new Vector3(
                Mathf.Max(MinHeadSize, _headLocalSize.x * Mathf.Abs(scale.x)),
                Mathf.Max(MinHeadSize, _headLocalSize.y * Mathf.Abs(scale.y)),
                Mathf.Max(MinHeadSize, _headLocalSize.z * Mathf.Abs(scale.z)));
            _head.center = Vector3.zero;
        }

        /// <summary>Mesh bounds in the projectile's local space (measured once, the resting pose is not needed).</summary>
        private bool TryMeasureHead(Transform projectile)
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (MeshFilter filter in projectile.GetComponentsInChildren<MeshFilter>())
            {
                if (filter.sharedMesh == null) continue;
                Bounds mesh = filter.sharedMesh.bounds;
                Matrix4x4 toProjectile = projectile.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mesh.center + Vector3.Scale(mesh.extents,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = toProjectile.MultiplyPoint3x4(corner);
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            if (!any)
            {
                Debug.LogError($"[{nameof(HarpoonRopeCollider)}] Harpoon projectile has no mesh; head collider skipped.", this);
                return false;
            }
            _headLocalCenter = bounds.center;
            _headLocalSize = bounds.size;
            _headBoundsReady = true;
            return true;
        }

        /// <summary>Plank joints every SegmentLength along the drawn polyline (longer if MaxSegments would be exceeded).</summary>
        private void Subsample(ReadOnlySpan<Vector3> rope, HarpoonRopeSettingsSO settings)
        {
            float total = 0f;
            for (int i = 1; i < rope.Length; i++) total += Vector3.Distance(rope[i - 1], rope[i]);
            float step = Mathf.Max(settings.SegmentLength, total / settings.MaxSegments);

            _vertices.Clear();
            _vertices.Add(rope[0]);
            float sinceLast = 0f;
            for (int i = 1; i < rope.Length; i++)
            {
                Vector3 a = rope[i - 1], b = rope[i];
                float length = Vector3.Distance(a, b);
                float along = 0f;
                while (sinceLast + (length - along) >= step)
                {
                    along += step - sinceLast;
                    _vertices.Add(Vector3.Lerp(a, b, along / Mathf.Max(length, 1e-5f)));
                    sinceLast = 0f;
                }
                sinceLast += length - along;
            }
            if ((rope[rope.Length - 1] - _vertices[_vertices.Count - 1]).sqrMagnitude > 0.01f) _vertices.Add(rope[rope.Length - 1]);
            else _vertices[_vertices.Count - 1] = rope[rope.Length - 1];
        }

        private bool NeedsRebuild(float threshold, Vector3 headLocal)
        {
            if (_activeCount == 0 || _builtLocal.Count != _vertices.Count) return true;
            float sqr = threshold * threshold;
            if ((headLocal - _builtHeadLocal).sqrMagnitude > sqr) return true;
            for (int i = 0; i < _vertices.Count; i++)
                if ((_frame.InverseTransformPoint(_vertices[i]) - _builtLocal[i]).sqrMagnitude > sqr) return true;
            return false;
        }

        /// <summary>Planks sit beside the launcher (same parent: the car anchor or the world), never under it.</summary>
        private void EnsureRoot(HarpoonRopeSettingsSO settings)
        {
            if (_layer < 0)
            {
                _layer = LayerMask.NameToLayer(settings.LayerName);
                if (_layer < 0)
                {
                    Debug.LogError($"[{nameof(HarpoonRopeCollider)}] Layer '{settings.LayerName}' not found; planks use Default.", this);
                    _layer = 0;
                }
            }
            if (_root == null)
            {
                _root = new GameObject($"{_frame.name}_RopePlanks").transform;
                _root.gameObject.layer = _layer;
                // One kinematic compound body: a rope riding the train moves as a body, not as re-inserted statics.
                var body = _root.gameObject.AddComponent<Rigidbody>();
                body.isKinematic = true;
                body.interpolation = RigidbodyInterpolation.None;
            }
            if (_root.parent != _frame.parent) _root.SetParent(_frame.parent, false);
        }

        private BoxCollider GetPlank(int index)
        {
            while (_planks.Count <= index)
            {
                var go = new GameObject($"Plank_{_planks.Count}") { layer = _layer };
                go.transform.SetParent(_root, false);
                _planks.Add(go.AddComponent<BoxCollider>());
            }
            BoxCollider plank = _planks[index];
            if (!plank.gameObject.activeSelf) plank.gameObject.SetActive(true);
            return plank;
        }

        private static void Place(BoxCollider plank, Vector3 a, Vector3 b, HarpoonRopeSettingsSO settings)
        {
            Vector3 along = b - a;
            float length = along.magnitude;
            Vector3 forward = length > 1e-4f ? along / length : Vector3.forward;
            // Top face toward the sky however the rope runs (a vertical rope gets an arbitrary roll).
            Vector3 up = Vector3.ProjectOnPlane(Vector3.up, forward);
            if (up.sqrMagnitude < 1e-4f) up = Vector3.ProjectOnPlane(Vector3.right, forward);
            Quaternion rotation = Quaternion.LookRotation(forward, up.normalized);

            // Top face on the rope line; a little overlap so the joints have no gaps or lips.
            Transform t = plank.transform;
            t.SetPositionAndRotation((a + b) * 0.5f - rotation * Vector3.up * (settings.PlankThickness * 0.5f), rotation);
            plank.size = new Vector3(settings.PlankWidth, settings.PlankThickness, length + settings.PlankWidth * 0.5f);
            plank.center = Vector3.zero;
        }
    }
}
