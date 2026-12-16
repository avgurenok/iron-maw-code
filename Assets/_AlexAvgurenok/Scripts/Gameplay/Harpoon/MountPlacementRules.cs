using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Where a mountable item would stand, and whether it may. Built by MountPlacementRules.</summary>
    public struct MountPlacementCandidate
    {
        public bool HasSurface;
        public bool IsValid;
        public Vector3 Position;
        public Quaternion Rotation;

        /// <summary>Car the mount would be nailed to; null on static world geometry (a station).</summary>
        public TrainCarAnchor Anchor;
    }

    /// <summary>
    /// Shared placement rules for a mount (harpoon launcher): the owner previews with them every frame (hologram), the
    /// server re-runs Validate on the request, so both judge the same geometry. The mount stands upright in the frame
    /// of what carries it (the car on a train, the world elsewhere), turned to where the player faces.
    /// Rules: solid, static or kinematic support under the footprint, gentle slope, nothing in the footprint or in the
    /// cannon's box at the chosen heading. Loose items don't block (they get pushed), players do.
    /// </summary>
    [Serializable]
    public class MountPlacementRules
    {
        [Tooltip("Max distance from the eye to the aimed surface, meters.")]
        [SerializeField, Min(0.5f)] private float _reach = 3.4f;
        [Tooltip("Server: extra distance allowed between the requester and the mount (latency, train motion).")]
        [SerializeField, Min(0f)] private float _serverReachSlack = 1.5f;
        [Tooltip("Steepest support, degrees from the carrier's up.")]
        [SerializeField, Range(0f, 45f)] private float _maxSlopeDegrees = 15f;
        [Tooltip("Layers that can carry a mount.")]
        [SerializeField] private LayerMask _surfaceLayers;
        [Tooltip("Layers that may not overlap the mount's volume.")]
        [SerializeField] private LayerMask _blockingLayers;

        [Header("Volume (mount root space: y up from the support, z forward)")]
        [Tooltip("Base column: center and full size. Its bottom must clear the support.")]
        [SerializeField] private Vector3 _footprintCenter = new(0f, 0.55f, 0f);
        [SerializeField] private Vector3 _footprintSize = new(0.5f, 0.86f, 0.5f);
        [Tooltip("Cannon at rest pose: center and full size.")]
        [SerializeField] private Vector3 _cannonCenter = new(0f, 1.38f, 0.02f);
        [SerializeField] private Vector3 _cannonSize = new(0.34f, 0.5f, 1.34f);
        [Tooltip("How far below the root the support may sit, meters.")]
        [SerializeField, Min(0.02f)] private float _supportProbeDepth = 0.25f;
        [Tooltip("Valid only on a train car (the coffin): world ground shows red.")]
        [SerializeField] private bool _trainOnly;
        [Tooltip("Also probe support under the four footprint corners: a long mount (the coffin) may not hang over an edge.")]
        [SerializeField] private bool _probeCorners;
        [Tooltip("Corner probes sit this far inside the footprint edge, meters (a protruding handle or dial may overhang the support).")]
        [SerializeField, Min(0f)] private float _cornerInset = 0.05f;

        private readonly Collider[] _overlaps = new Collider[16];
        private readonly RaycastHit[] _hits = new RaycastHit[16];

        public float Reach => _reach;
        public float ServerReach => _reach + _serverReachSlack;

        /// <summary>Fills empty layer masks with the project defaults (fresh component, old prefab).</summary>
        public void EnsureLayerDefaults()
        {
            if (_surfaceLayers.value == 0)
                _surfaceLayers = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");
            if (_blockingLayers.value == 0)
                _blockingLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "Creature");
        }

        /// <summary>
        /// Owner preview: the surface under the crosshair and the mount pose there, facing <paramref name="facing"/>.
        /// <paramref name="ignoreRoot"/> (the placing player) never counts as support or obstacle.
        /// </summary>
        public MountPlacementCandidate Aim(Vector3 eye, Vector3 direction, Vector3 facing, Transform ignoreRoot)
        {
            var candidate = new MountPlacementCandidate();
            if (!TryNearestSurface(eye, direction, _reach, ignoreRoot, out RaycastHit hit)) return candidate;

            candidate.HasSurface = true;
            candidate.Anchor = ResolveAnchor(hit.collider, hit.point);
            Vector3 up = candidate.Anchor != null ? candidate.Anchor.transform.up : Vector3.up;
            candidate.Position = hit.point;
            candidate.Rotation = UprightFacing(facing, up);
            candidate.IsValid = Vector3.Angle(hit.normal, up) <= _maxSlopeDegrees
                             && Validate(candidate.Position, candidate.Rotation, ignoreRoot, out TrainCarAnchor anchor)
                             && anchor == candidate.Anchor;
            return candidate;
        }

        /// <summary>
        /// Full check of a pose: support right under it (solid, not a loose body, gentle), free volume.
        /// <paramref name="anchor"/> is the car the support belongs to (null on world geometry). Server and owner.
        /// </summary>
        public bool Validate(Vector3 position, Quaternion rotation, Transform ignoreRoot, out TrainCarAnchor anchor)
        {
            anchor = null;
            Vector3 up = rotation * Vector3.up;

            float probe = 0.3f + _supportProbeDepth;
            if (!TryNearestSurface(position + up * 0.3f, -up, probe, ignoreRoot, out RaycastHit support)) return false;
            if (Vector3.Angle(support.normal, up) > _maxSlopeDegrees) return false;

            Rigidbody body = support.collider.attachedRigidbody;
            if (body != null && !body.isKinematic) return false;
            if (support.collider.GetComponentInParent<HeldItemBase>() != null) return false;

            anchor = ResolveAnchor(support.collider, support.point);
            if (support.collider.GetComponentInParent<TrainAuthority>() != null && anchor == null) return false;
            if (_trainOnly && anchor == null) return false;
            if (_probeCorners && !CornersSupported(position, rotation, up, probe, ignoreRoot, anchor)) return false;

            return IsVolumeFree(position, rotation, _footprintCenter, _footprintSize, ignoreRoot)
                && IsVolumeFree(position, rotation, _cannonCenter, _cannonSize, ignoreRoot)
                && !InstallerInside(position, rotation, _footprintCenter, _footprintSize, ignoreRoot)
                && !InstallerInside(position, rotation, _cannonCenter, _cannonSize, ignoreRoot);
        }

        /// <summary>Every footprint corner (inset _cornerInset) has support within the probe, on the same carrier as the center.</summary>
        private bool CornersSupported(Vector3 position, Quaternion rotation, Vector3 up, float probe, Transform ignoreRoot, TrainCarAnchor anchor)
        {
            Vector3 half = new(Mathf.Max(0f, _footprintSize.x * 0.5f - _cornerInset), 0f, Mathf.Max(0f, _footprintSize.z * 0.5f - _cornerInset));
            for (int i = 0; i < 4; i++)
            {
                Vector3 local = new(_footprintCenter.x + ((i & 1) == 0 ? -half.x : half.x), 0f,
                                    _footprintCenter.z + ((i & 2) == 0 ? -half.z : half.z));
                Vector3 corner = position + rotation * local;
                if (!TryNearestSurface(corner + up * 0.3f, -up, probe, ignoreRoot, out RaycastHit hit)) return false;
                if (ResolveAnchor(hit.collider, hit.point) != anchor) return false;
            }
            return true;
        }

        private const float InstallerRadius = 0.3f;
        private const float InstallerHeight = 1.8f;

        /// <summary>
        /// The installer's colliders are skipped by the overlap (they'd block every aim), so their body is checked
        /// on its own as an upright capsule-ish box: no mount inside your own legs.
        /// </summary>
        private static bool InstallerInside(Vector3 position, Quaternion rotation, Vector3 localCenter, Vector3 size, Transform installer)
        {
            if (installer == null) return false;
            Vector3 local = Quaternion.Inverse(rotation) * (installer.position - position) - localCenter;
            Vector3 half = size * 0.5f;
            return Mathf.Abs(local.x) < half.x + InstallerRadius
                && Mathf.Abs(local.z) < half.z + InstallerRadius
                && local.y < half.y
                && local.y + InstallerHeight > -half.y;
        }

        /// <summary>Upright rotation in the carrier's frame, facing the horizontal part of <paramref name="facing"/>.</summary>
        public static Quaternion UprightFacing(Vector3 facing, Vector3 up)
        {
            Vector3 forward = Vector3.ProjectOnPlane(facing, up);
            if (forward.sqrMagnitude < 1e-6f) forward = Vector3.ProjectOnPlane(Vector3.forward, up);
            return Quaternion.LookRotation(forward.normalized, up);
        }

        private bool IsVolumeFree(Vector3 position, Quaternion rotation, Vector3 localCenter, Vector3 size, Transform ignoreRoot)
        {
            int count = Physics.OverlapBoxNonAlloc(position + rotation * localCenter, size * 0.5f, _overlaps, rotation,
                _blockingLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = _overlaps[i];
                if (ignoreRoot != null && c.transform.IsChildOf(ignoreRoot)) continue;
                if (c.GetComponentInParent<HeldItemBase>() != null) continue;
                return false;
            }
            return true;
        }

        private bool TryNearestSurface(Vector3 origin, Vector3 direction, float distance, Transform ignoreRoot, out RaycastHit nearest)
        {
            nearest = default;
            bool found = false;
            int count = Physics.RaycastNonAlloc(origin, direction, _hits, distance, _surfaceLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hits[i];
                if (ignoreRoot != null && hit.collider.transform.IsChildOf(ignoreRoot)) continue;
                if (found && hit.distance >= nearest.distance) continue;
                nearest = hit;
                found = true;
            }
            return found;
        }

        /// <summary>The car whose boarding zone holds the point, if the collider is part of a train.</summary>
        private static TrainCarAnchor ResolveAnchor(Collider surface, Vector3 point)
        {
            // An installed mount rides its anchor: stacking on it keeps that car (its top may stand above the boarding zone).
            if (surface.GetComponentInParent<IDeployedMount>() is Component mount)
            {
                TrainCarAnchor parentAnchor = mount.GetComponentInParent<TrainCarAnchor>();
                if (parentAnchor != null) return parentAnchor;
            }
            TrainAuthority train = surface.GetComponentInParent<TrainAuthority>();
            return train != null ? train.ResolveBestAnchorAt(point + train.transform.up * 0.3f) : null;
        }
    }
}
