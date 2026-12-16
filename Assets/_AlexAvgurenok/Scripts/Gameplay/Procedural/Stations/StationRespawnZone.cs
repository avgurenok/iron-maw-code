using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The shared respawn zone of a station: up to <see cref="SlotCount"/> spots on the platform at the far end of the hall
    /// (opposite the train's entry, so respawned contributors run back to meet the arriving train), as close to the
    /// far corner by the platform-side wall as the built geometry allows. Every spot is probed against the real colliders:
    /// solid platform under it (no well mouth, edge or gap), free space around it, headroom above. Spots that fail are
    /// replaced by the next best place along the platform. Deterministic: static colliders only, so every machine
    /// computes the same list and a contributor's slot is its rank among the crew.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class StationRespawnZone
    {
        public const int SlotCount = 4;

        private const float GridStep = 0.5f;
        // Platform spans station x from the side wall to the coping; probe candidates keep this far inside both.
        private const float WallMargin = 1.0f;
        private const float EdgeMargin = 1.4f;
        private const float EndMargin = 1.0f;
        private const float MinSlotSpacing = 1.8f;
        private const float PlatformHeightTolerance = 0.2f;
        private const float MinGroundNormalY = 0.95f;
        private const float GroundProbeUp = 1.5f;
        private const float GroundProbeDown = 3f;
        private const float SpawnLift = 0.05f;
        private const float Headroom = 2.3f;
        // Free-space radii: roomy first, tight fallback so a crowded platform still yields spots.
        private static readonly float[] ClearRadii = { 0.95f, 0.65f };
        private const float ClearCenterHeight = 1.05f;
        private const int RingPoints = 8;
        private const int BufferSize = 32;

        private static readonly RaycastHit[] HitBuffer = new RaycastHit[BufferSize];
        private static readonly Collider[] OverlapBuffer = new Collider[BufferSize];

        /// <summary>Respawn spots (ground + lift), best first: the far corner by the wall, opposite the train's entry.</summary>
        public static List<Vector3> FindArrivalSlots(StationSite site)
        {
            if (site == null || site.Plan == null) return new List<Vector3>(SlotCount);
            return FindSlots(site, new Vector2(StationLayout.WallLeftX + WallMargin, site.Plan.Hall1 - EndMargin));
        }

        /// <summary>
        /// Game-start spawn spots, best first: around the parked train's free coal box (the altar-well return area, by the
        /// train's porch). A station without a coal box falls back to the arrival corner.
        /// </summary>
        public static List<Vector3> FindSpawnSlots(StationSite site)
        {
            if (site == null || site.Plan == null) return new List<Vector3>(SlotCount);
            StationPlan plan = site.Plan;
            if (plan.CoalBoxItem < 0) return FindArrivalSlots(site);
            Vector3 box = plan.Items[plan.CoalBoxItem].Pose.Position;
            return FindSlots(site, new Vector2(box.x, box.z));
        }

        /// <summary>World spawn points (ground + lift), best first; fewer than SlotCount when the platform has no more room.</summary>
        private static List<Vector3> FindSlots(StationSite site, Vector2 prefer)
        {
            var slots = new List<Vector3>(SlotCount);
            if (!site.HasParts(StationParts.Interior)) return slots;

            StationPlan plan = site.Plan;
            float xMin = StationLayout.WallLeftX + WallMargin;
            float xMax = -StationLayout.PlatformEdgeX - EdgeMargin;
            float zMax = plan.Hall1 - EndMargin;
            float zMin = plan.Hall0 + EndMargin;
            if (xMax <= xMin || zMax <= zMin) return slots;

            // A station built this very frame: colliders must be at their final poses before probing.
            Physics.SyncTransforms();

            // Closest to the preferred point first, then outward along the platform.
            var candidates = new List<Vector2>();
            for (float z = zMax; z >= zMin; z -= GridStep)
                for (float x = xMin; x <= xMax; x += GridStep)
                    candidates.Add(new Vector2(x, z));
            candidates.Sort((a, b) => (a - prefer).sqrMagnitude.CompareTo((b - prefer).sqrMagnitude));

            foreach (float radius in ClearRadii)
            {
                foreach (Vector2 c in candidates)
                {
                    if (slots.Count >= SlotCount) return slots;
                    if (!TryProbe(site, c, radius, out Vector3 point)) continue;
                    if (TooClose(slots, point)) continue;
                    slots.Add(point);
                }
                if (slots.Count >= SlotCount) break;
            }
            return slots;
        }

        private static bool TooClose(List<Vector3> slots, Vector3 point)
        {
            foreach (Vector3 s in slots)
                if ((s - point).sqrMagnitude < MinSlotSpacing * MinSlotSpacing) return true;
            return false;
        }

        private static bool TryProbe(StationSite site, Vector2 xz, float radius, out Vector3 point)
        {
            point = default;
            Transform t = site.transform;
            Vector3 up = t.up;

            if (!TryGround(t.TransformPoint(new Vector3(xz.x, StationLayout.PlatformTop, xz.y)), up, out Vector3 ground, out float normalY)) return false;
            if (normalY < MinGroundNormalY) return false;
            if (Mathf.Abs(t.InverseTransformPoint(ground).y - StationLayout.PlatformTop) > PlatformHeightTolerance) return false;

            // Solid platform all around the body: rules out the well mouth, the coping edge and gaps.
            for (int i = 0; i < RingPoints; i++)
            {
                float a = i * Mathf.PI * 2f / RingPoints;
                Vector3 ring = ground + t.TransformDirection(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a))) * radius;
                if (!TryGround(ring, up, out Vector3 g, out float n) || n < MinGroundNormalY) return false;
                if (Mathf.Abs(Vector3.Dot(g - ground, up)) > PlatformHeightTolerance) return false;
            }

            // Free space: nothing static within the radius around the body, and headroom above.
            Vector3 center = ground + up * ClearCenterHeight;
            int count = Physics.OverlapSphereNonAlloc(center, radius, OverlapBuffer, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (IsSolid(OverlapBuffer[i])) return false;
            if (HasSolidHit(ground + up * 0.1f, up, Headroom)) return false;

            point = ground + up * SpawnLift;
            return true;
        }

        /// <summary>Nearest static surface straight down from above <paramref name="around"/> (its height is ignored).</summary>
        private static bool TryGround(Vector3 around, Vector3 up, out Vector3 ground, out float normalY)
        {
            ground = default;
            normalY = 0f;
            Vector3 origin = around + up * GroundProbeUp;
            int count = Physics.RaycastNonAlloc(origin, -up, HitBuffer, GroundProbeUp + GroundProbeDown, ~0, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = HitBuffer[i];
                if (!IsSolid(hit.collider) || hit.distance >= best) continue;
                best = hit.distance;
                ground = hit.point;
                normalY = Vector3.Dot(hit.normal, up);
            }
            return !float.IsPositiveInfinity(best);
        }

        private static bool HasSolidHit(Vector3 origin, Vector3 dir, float distance)
        {
            int count = Physics.RaycastNonAlloc(origin, dir, HitBuffer, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (IsSolid(HitBuffer[i].collider)) return true;
            return false;
        }

        // Static world only: players, corpses, dropped items and the train are movable and must not change the answer.
        private static bool IsSolid(Collider col) =>
            col != null && !(col is CharacterController) && col.attachedRigidbody == null;
    }
}
